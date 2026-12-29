using System.Text.Json;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Packages;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Compute;

/// <summary>Fresh node proof plus current ownership, installation and exact recorded grants before public package ingress.</summary>
public sealed class ComputeDependencyAccess(CSweetDbContext db, ComputeProviderWorkRequestVerifier verifier, ComputeBroker broker, TimeProvider clock)
{
    public async Task<ComputePublicationPermission> AuthorizeAsync(SignedComputeProviderWorkRequest envelope, CancellationToken token)
    {
        var proof = await verifier.VerifyAsync(envelope, token);
        if (proof.OperationId is not { } id || proof.AfterOperationId is not null || proof.ResultSequence is not null || proof.ResultDigest is not null)
            throw new UnauthorizedAccessException("An exact dependency operation is required.");
        return await CheckCurrentAsync(id, proof.OrganizationId, proof.NodeId, proof.ProviderId, token);
    }

    public async Task<ComputePublicationPermission> ReportProgressAsync(SignedComputeProviderWorkRequest envelope, CancellationToken token)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token) : null;
        var fence = await ComputeDispatchFence.AuthorizeAsync(db, verifier, broker, clock, envelope, evidencePart: false, token);
        var operation = fence.Operation;
        if (fence.Workload.NodeDependencies is null || fence.Offset <= 0 || fence.Offset > ComputeNodeDependencies.MaximumTotalBytes ||
            operation.Attempts != 1 || !(await CheckCurrentAsync(operation.Id, operation.OrganizationId,
                fence.Proof.NodeId, fence.Proof.ProviderId, token)).Allowed) throw ComputeDispatchFence.Denied();
        if (fence.Offset > (operation.DependencyVerifiedBytes ?? 0))
        {
            var now = clock.GetUtcNow();
            if (operation.DispatchLeaseExpiresAt <= now) throw ComputeDispatchFence.Denied();
            var grants = JsonSerializer.Deserialize<ComputeActionAuthorization[]>(operation.AuthorityJson, ComputeProtocol.Json)!;
            var until = new[] { now + ComputeBroker.DependencyDispatchWindow, fence.Environment.LeaseExpiresAt, grants.Min(g => g.ExpiresAt) }.Min();
            if (until <= now) throw ComputeDispatchFence.Denied();
            var tracked = await db.ComputeOperations.SingleAsync(o => o.Id == operation.Id, token);
            if (tracked.Revision != operation.Revision || tracked.DispatchLeaseId != fence.DispatchId) throw ComputeDispatchFence.Denied();
            var previous = tracked.DependencyProgressAt ?? fence.Environment.LastAttemptAt;
            if (previous.HasValue && (now - previous.Value).TotalSeconds >= 0.1)
                tracked.DependencyBytesPerSecond = (long)((fence.Offset - (tracked.DependencyVerifiedBytes ?? 0)) /
                    (now - previous.Value).TotalSeconds);
            tracked.DependencyProgressAt = now;
            tracked.DependencyVerifiedBytes = fence.Offset;
            tracked.NextAttemptAt = until;
            tracked.DispatchLeaseExpiresAt = until;
            tracked.Revision++;
            await db.SaveChangesAsync(token);
        }
        if (transaction != null) await transaction.CommitAsync(token);
        return new(operation.Id, true);
    }

    // Caller verifies the Office signature and pool. A progress renewal can extend
    // the original dispatch lease, but a replacement dispatch invalidates its receipt.
    public Task<byte[]?> FetchPackageAsync(ComputeDispatchAuthorization claim, string key,
        Func<CancellationToken, Task<bool>> officeAllowed, CancellationToken ct) =>
        FetchPackageAsync(claim, key, officeAllowed, VerifiedPackageService.Shared, ct);

    internal async Task<byte[]?> FetchPackageAsync(ComputeDispatchAuthorization claim, string key,
        Func<CancellationToken, Task<bool>> officeAllowed, VerifiedPackageService packages, CancellationToken ct)
    {
        if (claim.Mode != ComputeDispatchMode.Execute || claim.Action != InfrastructureActions.Execute ||
            key.Length != 64 || claim.WorkloadDigest == null) return null;
        async Task<ComputeNodeDependencies?> CurrentAsync(CancellationToken token)
        {
            if (!await officeAllowed(token)) return null;
            return await CurrentDependenciesAsync(claim.OperationId, claim.OrganizationId, claim.NodeId, claim.ProviderId, claim, token);
        }
        var pins = await CurrentAsync(ct);
        if (pins == null) return null;
        var pin = pins.Packages.SingleOrDefault(p => ComputeNodeDependencies.FileName(p) == key + ".tgz");
        if (pin == null) return null;
        return await packages.FetchAsync(pins, pin, ComputeNodeDependencies.MaximumPackageBytes,
            async token => await CurrentAsync(token) != null, ct);
    }

    public async Task<ComputePublicationPermission> CheckOfficeAsync(ComputeDispatchAuthorization claim, CancellationToken token) =>
        new(claim.OperationId, await CurrentDependenciesAsync(claim.OperationId, claim.OrganizationId, claim.NodeId,
            claim.ProviderId, claim, token) != null);

    public async Task<ComputePublicationPermission> CheckCurrentAsync(Guid id, Guid organizationId, Guid nodeId, string providerId, CancellationToken token) =>
        new(id, await CurrentDependenciesAsync(id, organizationId, nodeId, providerId, null, token) != null);

    private async Task<ComputeNodeDependencies?> CurrentDependenciesAsync(Guid id, Guid organizationId, Guid nodeId,
        string providerId, ComputeDispatchAuthorization? claim, CancellationToken token)
    {
        var active = await (from op in db.ComputeOperations.AsNoTracking()
                            join env in db.ComputeEnvironments.AsNoTracking() on op.EnvironmentId equals env.Id
                            where op.Id == id && op.OrganizationId == organizationId && env.OrganizationId == organizationId &&
                                op.Action == InfrastructureActions.Execute && op.Status == "Dispatching"
                            select new { Operation = op, Environment = env }).SingleOrDefaultAsync(token);
        if (active == null) return null;
        var operation = active.Operation;
        var environment = active.Environment;
        if (claim != null && (claim.Mode != ComputeDispatchMode.Execute || claim.Action != operation.Action ||
            operation.EnvironmentId != claim.EnvironmentId || operation.InstallationId != claim.InstallationId ||
            operation.Generation != claim.Generation || operation.DispatchLeaseId != claim.DispatchId ||
            claim.EnvironmentLeaseExpiresAt <= clock.GetUtcNow() || claim.WorkloadDigest == null)) return null;
        if (environment.ProviderNodeId != nodeId || environment.ProviderId != providerId ||
            environment.Generation != operation.Generation || environment.InstallationId != operation.InstallationId ||
            environment.LeaseExpiresAt <= clock.GetUtcNow() || environment.DesiredState != ComputeDesiredState.Running ||
            environment.State != ComputeLifecycleState.Busy || environment.TeardownConfirmedAt is not null) return null;
        try
        {
            var specification = JsonSerializer.Deserialize<ComputeSpecification>(environment.SpecificationJson, ComputeProtocol.Json)!;
            var workload = JsonSerializer.Deserialize<ComputeWorkload>(operation.WorkloadJson!, ComputeProtocol.Json)!.Validate(specification.OperatingSystem);
            if (workload.NodeDependencies is null) return null;
            // Permissions cover the original recipe. The signature covers the exact dispatch,
            // including any tool preflight produced by the same verifier used when signing.
            var dispatched = workload;
            if (await ComputeSoftware.CheckAsync(db, environment, operation, clock.GetUtcNow(), false, token,
                claim == null ? null : verified => dispatched = verified) != null) return null;
            if (claim != null && ComputeBroker.Digest(JsonSerializer.Serialize(dispatched, ComputeBroker.Json)) != claim.WorkloadDigest)
                return null;
            var evidence = JsonSerializer.Deserialize<ComputeActionAuthorization[]>(operation.AuthorityJson, ComputeProtocol.Json)!;
            if (evidence.Length != 2 || !evidence.Select(x => x.Action).ToHashSet().SetEquals(workload.RequiredActions)) return null;
            var current = await broker.GrantsAsync(environment.OrganizationId, environment.InstallationId, environment.WorkstreamId, token);
            await broker.RequireActorActionsAsync(environment.OrganizationId, environment.InstallationId, environment.WorkstreamId,
                workload.RequiredActions, token, environment.Id);
            foreach (var grant in evidence)
            {
                var value = current.SingleOrDefault(x => x.Id == grant.GrantId && x.Revision == grant.Revision && x.Action == grant.Action && x.ExpiresAt == grant.ExpiresAt);
                var constraints = value is null ? null : JsonSerializer.Deserialize<ComputeGrantConstraints>(value.ConstraintsJson, ComputeProtocol.Json);
                if (constraints?.Allows(specification, 0) != true || value!.ExpiresAt <= clock.GetUtcNow() ||
                    constraints.EnvironmentId is { } target && target != environment.Id || grant.Action == InfrastructureActions.Outbound &&
                    (!constraints.AllowOutbound || !constraints.AllowsRestore(workload) ||
                     (constraints.AllowedDependencyRegistries is not null && !constraints.AllowedDependencyRegistries.Contains(ComputeNodeDependencies.Registry)))) return null;
            }
            if (claim != null)
            {
                var now = clock.GetUtcNow();
                if (!await db.ComputeOperations.AsNoTracking().AnyAsync(o => o.Id == id && o.OrganizationId == organizationId &&
                    o.EnvironmentId == claim.EnvironmentId && o.InstallationId == claim.InstallationId && o.Generation == claim.Generation &&
                    o.Status == "Dispatching" && o.DispatchLeaseId == claim.DispatchId && o.DispatchLeaseExpiresAt > now &&
                    o.WorkloadJson == operation.WorkloadJson, token)) return null;
            }
            return workload.NodeDependencies;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException) { return null; }
    }
}
