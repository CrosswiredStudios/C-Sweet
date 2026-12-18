using System.Data;
using System.Text.Json;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Compute;

public sealed partial class ComputeBroker
{
    internal static readonly TimeSpan DependencyDispatchWindow = TimeSpan.FromMinutes(8);

    public static bool WasDeniedBeforeDispatch(ComputeOperation operation) =>
        operation is { Status: "Blocked", FailureCode: "dispatch-authority-denied", Attempts: 0,
            DispatchLeaseId: null, DispatchLeaseExpiresAt: null, CompletedAt: null, ResultJson: null,
            LastResultSequence: 0, LastResultDigest: null };

    internal static bool CoversWorkload(ComputeEnvironment environment, ComputeSpecification spec, ComputeWorkload workload,
        string action, ComputeGrantConstraints constraints, DateTimeOffset? grantExpiry, DateTimeOffset now)
    {
        if (constraints.DependencyManifestDigest is not null &&
            (action != InfrastructureActions.Outbound || !constraints.AllowsRestore(workload))) return false;
        var requiredUntil = environment.LeaseExpiresAt;
        // The Office fetches pinned packages for one command. The offline VM can outlive that permission.
        if (action == InfrastructureActions.Outbound && workload.NodeDependencies is not null &&
            !spec.NetworkPolicy.AllowOutbound && !spec.NetworkPolicy.PublicEndpoint &&
            constraints.EnvironmentId == environment.Id && constraints.AllowedDependencyRegistries?.SetEquals([ComputeNodeDependencies.Registry]) == true)
        {
            var dispatchEnd = now + DependencyDispatchWindow;
            if (requiredUntil > dispatchEnd) requiredUntil = dispatchEnd;
        }
        return grantExpiry >= requiredUntil;
    }

    public Task<ComputeOperationView> SubmitWorkloadAsync(Guid organizationId, Guid installationId,
        RequestComputeWorkload request, CancellationToken token) =>
        SubmitCoreAsync(organizationId, installationId, request, false, token);

    internal Task<ComputeOperationView> SubmitProjectJobAsync(Guid organizationId, Guid installationId,
        RequestComputeWorkload request, CancellationToken token) =>
        SubmitCoreAsync(organizationId, installationId, request, true, token);

    private async Task<ComputeOperationView> SubmitCoreAsync(Guid organizationId, Guid installationId,
        RequestComputeWorkload request, bool projectJob, CancellationToken token)
    {
        try
        {
            if (request.EnvironmentId == Guid.Empty || request.ExpectedGeneration < 1 || !Key(request.IdempotencyKey) || request.Workload is null)
                throw new ArgumentException("A workload, current generation and stable key are required.");
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token) : null;
            var environment = await db.ComputeEnvironments.SingleOrDefaultAsync(x => x.Id == request.EnvironmentId &&
                x.OrganizationId == organizationId && x.InstallationId == installationId, token)
                ?? throw new UnauthorizedAccessException("Environment unavailable.");
            var spec = JsonSerializer.Deserialize<ComputeSpecification>(environment.SpecificationJson, Json)!;
            var workload = request.Workload.Validate(spec.OperatingSystem);
            if (projectJob != request.IdempotencyKey.StartsWith(RepositoryGuest.Prefix, StringComparison.Ordinal))
                throw new UnauthorizedAccessException("Reserved project job key.");
            if (!projectJob && await RepositoryGuest.ReservedAsync(db, environment, token))
                throw new UnauthorizedAccessException("Repository build guests accept approved project operations only.");
            var digest = Digest(JsonSerializer.Serialize(new { request.EnvironmentId, request.ExpectedGeneration, workload }, Json));
            var prior = await db.ComputeOperations.SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
                x.InstallationId == installationId && x.IdempotencyKey == request.IdempotencyKey, token);
            if (prior is { Status: "Completed" } && workload.NodeDependencies is not null)
            {
                // A consumed restore permission cannot execute again. An authorized reader can still recover its receipt.
                if (prior.RequestDigest != digest) throw new InvalidOperationException("Request key already has different terms.");
                if (transaction is not null) await transaction.CommitAsync(token);
                return await ReadOperationAsync(organizationId, installationId, prior.Id, token);
            }
            var action = workload.PublishPort.HasValue ? InfrastructureActions.PublishPort : InfrastructureActions.Execute;
            if (workload.BrowserTest is not null || workload.EvidenceArchive is not null || workload.BuildArchive is not null)
            {
                var provision = await db.ComputeOperations.AsNoTracking().SingleOrDefaultAsync(operation => operation.EnvironmentId == environment.Id &&
                    operation.OrganizationId == organizationId && operation.InstallationId == installationId &&
                    operation.Action == InfrastructureActions.Provision && operation.Status == "Completed", token);
                var template = provision is null ? null : JsonSerializer.Deserialize<ComputeTemplate>(provision.TemplateJson, Json);
                if (template?.Matches(spec) != true || !template.Enabled || !template.Features.Contains(ComputeBrowserTest.Feature))
                    throw new InvalidOperationException("This compute image has no verified browser-testing workload.");
            }
            var actions = workload.RequiredActions.Concat(spec.NetworkPolicy.AllowOutbound ? [InfrastructureActions.Outbound] : Array.Empty<string>()).Distinct().ToArray();
            if (action == InfrastructureActions.PublishPort)
            {
                foreach (var required in actions)
                    await RequireActorAsync(organizationId, installationId, environment.WorkstreamId, required, token, environment.Id);
                if (await EnsureLocalLinksAsync(environment, token)) await db.SaveChangesAsync(token);
            }
            var grants = await GrantsAsync(organizationId, installationId, environment.WorkstreamId, token);
            var now = clock.GetUtcNow();
            var authority = new List<ComputeActionAuthorization>();
            var needsRestoreApproval = false;
            var operationId = prior?.Id ?? Guid.NewGuid();
            foreach (var required in actions)
            {
                await RequireActorAsync(organizationId, installationId, environment.WorkstreamId, required, token, environment.Id);
                // Hold an offline restore for its first owner grant. An existing
                // grant with incompatible constraints still fails admission.
                if ((prior is null || WasDeniedBeforeDispatch(prior)) && required == InfrastructureActions.Outbound &&
                    !grants.Any(g => g.Action == required && Match(g.ConstraintsJson, required, g.ExpiresAt) != null) &&
                    workload is { NodeDependencies: not null, Command: not null } &&
                    spec.NetworkPolicy.Mode == ComputeNetworkMode.None && spec.OperatingSystem == "linux" &&
                    spec.Persistence != ComputePersistence.Persistent)
                {
                    var policy = await db.ComputeProjectPackages.AsNoTracking().SingleOrDefaultAsync(p =>
                        p.OrganizationId == organizationId && p.WorkstreamId == environment.WorkstreamId, token);
                    var pins = JsonSerializer.Deserialize<ComputeNodePackage[]>(policy?.PinsJson ?? "[]", Json)!;
                    if (policy == null || workload.NodeDependencies.Packages.Count == 0 ||
                        workload.NodeDependencies.Packages.Except(pins).Any() ||
                        await db.ScopedActionGrants.AnyAsync(g => g.Id == operationId, token))
                    {
                        if (prior != null || grants.Any(g => g.Action == required &&
                            JsonSerializer.Deserialize<ComputeGrantConstraints>(g.ConstraintsJson, Json)?.IsRestoreScope != true))
                            throw new UnauthorizedAccessException("Workload exceeds current grants.");
                        needsRestoreApproval = true;
                        continue;
                    }
                    // Materialize the same single-operation authority as a one-time approval.
                    // The project record alone is never dispatch authority.
                    var constraints = ComputeGrantConstraints.ForRestore(spec, environment.Id, workload);
                    if (!constraints.Allows(spec, 0)) throw new UnauthorizedAccessException();
                    var scoped = new CSweet.Domain.Security.ScopedActionGrant
                    {
                        Id = operationId, SubjectId = installationId, OrganizationId = organizationId,
                        SubjectKind = CSweet.Domain.Security.GrantSubjectKind.AgentInstallation,
                        ScopeKind = CSweet.Domain.Security.GrantScopeKind.Workstream, ScopeId = environment.WorkstreamId,
                        GrantedBySubjectKind = CSweet.Domain.Security.GrantSubjectKind.OrganizationUser,
                        GrantedBySubjectId = policy.ApprovedBy, Action = required, GrantedAt = now,
                        ExpiresAt = environment.LeaseExpiresAt,
                        ConstraintsJson = JsonSerializer.Serialize(constraints with { FromProjectPackages = true }, Json)
                    };
                    db.ScopedActionGrants.Add(scoped);
                    grants.Add(scoped);
                }
                RequireAction(grants, required, now);
                var grant = grants.Where(g => g.Action == required && g.Id != Guid.Empty && g.Revision > 0)
                    .Select(g => (Grant: g, Scope: Match(g.ConstraintsJson, required, g.ExpiresAt)))
                    .Where(match => match.Scope != null).OrderByDescending(match => match.Scope!.IsRestoreScope)
                    .Select(match => match.Grant).FirstOrDefault()
                    ?? throw new UnauthorizedAccessException("Workload exceeds current grants.");
                authority.Add(new(grant.Id, grant.Revision, required, grant.ExpiresAt!.Value));
            }
            if (workload.BuildArchive is { } inputArchive)
                await ComputeBuildInputStore.VerifyAsync(db, organizationId, installationId, inputArchive, token);
            var json = JsonSerializer.Serialize(workload, Json);
            if (prior is not null)
            {
                if (prior.RequestDigest != digest) throw new InvalidOperationException("Request key already has different terms.");
                // Reconsider only work denied before any signed dispatch. Unknown or
                // physically attempted effects retain their execution fence.
                if (WasDeniedBeforeDispatch(prior) &&
                    environment.Generation == prior.Generation && environment.State == ComputeLifecycleState.Busy &&
                    environment.DesiredState == ComputeDesiredState.Running && environment.TeardownConfirmedAt is null &&
                    environment.LeaseExpiresAt > now.AddSeconds(45) && environment.ProviderResourceId is not null)
                {
                    prior.Status = "Pending"; prior.FailureCode = null; prior.Revision++; prior.NextAttemptAt = now;
                    prior.AuthorityJson = JsonSerializer.Serialize(authority, Json);
                    environment.LastFailureCode = null; environment.UpdatedAt = now;
                    if (!projectJob) await ComputeSoftware.HoldAsync(db, environment, prior, now, token);
                    var wake = await db.ComputeProviderWakes.SingleAsync(x => x.Id == prior.Id, token);
                    wake.PublishedAt = null; wake.NextAttemptAt = now; wake.Revision++;
                    QueueAudit(environment, "ReconsideredUndispatched", authority, action);
                    await db.SaveChangesAsync(token);
                    if (transaction is not null) await transaction.CommitAsync(token);
                }
                if (prior.ResultJson != null) await RequireResultAccessAsync(prior, token);
                return OperationView(prior);
            }
            if (environment.Generation != request.ExpectedGeneration || environment.State != ComputeLifecycleState.Ready ||
                environment.DesiredState != ComputeDesiredState.Running || environment.LeaseExpiresAt <= now.AddSeconds(45) ||
                environment.TeardownConfirmedAt is not null || environment.ProviderResourceId is null)
                throw new InvalidOperationException("A ready, leased environment and its current generation are required.");
            if (await db.ComputeOperations.AnyAsync(x => x.EnvironmentId == environment.Id &&
                (x.Status == "Pending" || x.Status == "Dispatching" || x.Status == "Reconciling" || x.Status == "Blocked"), token))
                throw new InvalidOperationException("Environment has outstanding work.");
            environment.Generation = checked(environment.Generation + 1);
            environment.State = ComputeLifecycleState.Busy; environment.UpdatedAt = now; environment.NextAttemptAt = now;
            var operation = new ComputeOperation { Id = operationId, OrganizationId = organizationId, InstallationId = installationId,
                EnvironmentId = environment.Id, Generation = environment.Generation, Action = action, IdempotencyKey = request.IdempotencyKey,
                RequestDigest = digest, WorkloadJson = json, AuthorityJson = JsonSerializer.Serialize(authority, Json), CreatedAt = now, NextAttemptAt = now };
            if (needsRestoreApproval)
            {
                operation.Status = "Blocked";
                operation.FailureCode = "dispatch-authority-denied";
            }
            db.ComputeOperations.Add(operation);
            if (!projectJob)
            {
                if (needsRestoreApproval)
                    await ComputeSoftware.CheckAsync(db, environment, operation, now, true, token);
                else
                    await ComputeSoftware.HoldAsync(db, environment, operation, now, token);
            }
            QueueAudit(environment, operation.Status == "Blocked" ? "Blocked" : "Accepted", authority, action);
            await db.SaveChangesAsync(token);
            if (transaction is not null) await transaction.CommitAsync(token);
            // The SDK retains the original request on denial. Returning an operation
            // would switch it to read-only receipt recovery and prevent resubmission.
            if (needsRestoreApproval)
                throw new UnauthorizedAccessException("Package restore requires owner approval.");
            return OperationView(operation);

            ComputeGrantConstraints? Match(string constraintsJson, string required, DateTimeOffset? grantExpiry)
            {
                try
                {
                    var constraints = JsonSerializer.Deserialize<ComputeGrantConstraints>(constraintsJson, Json);
                    return constraints?.Allows(spec, 0) == true && CoversWorkload(environment, spec, workload, required, constraints, grantExpiry, now) &&
                        (required != InfrastructureActions.Outbound || constraints.AllowOutbound &&
                            (constraints.AllowedDependencyRegistries is null || constraints.AllowedDependencyRegistries.Contains(ComputeNodeDependencies.Registry))) &&
                        (constraints.EnvironmentId is null || constraints.EnvironmentId == environment.Id) &&
                        (workload.PublishPort is null || required is not (InfrastructureActions.Inbound or InfrastructureActions.PublishPort) ||
                            constraints.AllowedPublishedPorts?.Contains(workload.PublishPort.Value) == true) ? constraints : null;
                }
                catch (JsonException) { return null; }
            }
        }
        catch { db.ChangeTracker.Clear(); throw; }
    }

    public async Task<ComputeOperationView> ReadOperationAsync(Guid organizationId, Guid installationId, Guid operationId, CancellationToken token)
    {
        var operation = await db.ComputeOperations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == operationId &&
            x.OrganizationId == organizationId && x.InstallationId == installationId, token)
            ?? throw new UnauthorizedAccessException("Operation unavailable.");
        await ReadAsync(organizationId, installationId, operation.EnvironmentId, token);
        if (operation.WorkloadJson != null && operation.ResultJson != null)
            await RequireResultAccessAsync(operation, token);
        return OperationView(operation);
    }

    private async Task RequireResultAccessAsync(ComputeOperation operation, CancellationToken token)
    {
        var env = await db.ComputeEnvironments.AsNoTracking().SingleAsync(x => x.Id == operation.EnvironmentId, token);
        if (await ComputeSoftware.CheckAsync(db, env, operation, clock.GetUtcNow(), false, token) != null)
            throw new UnauthorizedAccessException("Software approval for this result changed.");
    }

    private static readonly Microsoft.Extensions.Caching.Memory.MemoryCache EvidenceCache = new(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = 16 * 1024 * 1024 });

    public async Task<ComputeEvidencePage> ReadEvidencePageAsync(Guid organizationId, Guid installationId,
        Guid artifactId, int offset, CancellationToken token)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        // Reauthorize every page, including cache hits. Do not fetch the multi-MiB JSON for every page.
        var operation = await db.ComputeOperations.AsNoTracking().Where(x => x.Id == artifactId &&
            x.OrganizationId == organizationId && x.InstallationId == installationId)
            .Select(x => new ComputeOperation { Id = x.Id, OrganizationId = x.OrganizationId,
                InstallationId = x.InstallationId, EnvironmentId = x.EnvironmentId, Generation = x.Generation,
                Status = x.Status, WorkloadJson = x.WorkloadJson, IdempotencyKey = x.IdempotencyKey, Action = x.Action })
            .SingleOrDefaultAsync(token)
            ?? throw new UnauthorizedAccessException("Evidence unavailable.");
        await ReadAsync(organizationId, installationId, operation.EnvironmentId, token);
        if (operation.Status != "Completed") throw new InvalidOperationException("Evidence archive is not retained.");
        await RequireResultAccessAsync(operation, token);
        if (!EvidenceCache.TryGetValue(artifactId, out var cached))
        {
            var json = await db.ComputeOperations.AsNoTracking().Where(x => x.Id == artifactId &&
                x.OrganizationId == organizationId && x.InstallationId == installationId).Select(x => x.ResultJson).SingleAsync(token);
            var retained = json is null ? null : JsonSerializer.Deserialize<ComputeWorkloadResult>(json, Json)?.Artifact;
            if (retained is null || retained.Length < 1 || !ComputeEvidenceArchive.Hash(retained.Sha256) || retained.Content is { } inline &&
                (inline.Length != retained.Length || Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(inline)) != retained.Sha256))
                throw new InvalidOperationException("Evidence archive is not retained or failed integrity validation.");
            using var entry = EvidenceCache.CreateEntry(artifactId);
            // Staged archives cache only their identity here; their parts are cached separately, one part at a time.
            entry.Value = retained; entry.Size = Math.Max(1, retained.Content?.Length ?? 1);
            entry.SlidingExpiration = TimeSpan.FromMinutes(2); entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
            cached = retained;
        }
        var artifact = (ComputeEvidenceArtifact)cached!;
        if (offset > artifact.Length) throw new ArgumentOutOfRangeException(nameof(offset));
        var count = Math.Min(ComputeEvidenceArchive.PageBytes, artifact.Length - offset);
        if (artifact.Content is { } content)
            return new(artifactId, artifact.Sha256, artifact.Length, offset, content.AsSpan(offset, count).ToArray());
        // Staged archive: copy the page from the part(s) that hold it. A page never spans more than two parts.
        var page = new byte[count];
        for (var filled = 0; filled < count;)
        {
            var at = offset + filled;
            var partOffset = at - at % ComputeEvidenceArchive.PartBytes;
            var part = await EvidencePartAsync(artifactId, partOffset, token);
            var from = at - partOffset;
            if (from >= part.Length) throw new InvalidOperationException("Evidence archive is not retained or failed integrity validation.");
            var take = Math.Min(count - filled, part.Length - from);
            Buffer.BlockCopy(part, from, page, filled, take); filled += take;
        }
        return new(artifactId, artifact.Sha256, artifact.Length, offset, page);
    }

    private async Task<byte[]> EvidencePartAsync(Guid artifactId, int partOffset, CancellationToken token)
    {
        var key = (artifactId, partOffset);
        if (EvidenceCache.TryGetValue(key, out var value) && value is byte[] cached) return cached;
        var part = await ComputeEvidenceParts.ReadPartAsync(db, artifactId, partOffset, token);
        using var entry = EvidenceCache.CreateEntry(key);
        entry.Value = part; entry.Size = Math.Max(1, part.Length);
        entry.SlidingExpiration = TimeSpan.FromMinutes(2); entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
        return part;
    }

    private static ComputeOperationView OperationView(ComputeOperation operation)
    {
        var result = operation.ResultJson is null ? null : JsonSerializer.Deserialize<ComputeWorkloadResult>(operation.ResultJson, Json);
        if (result?.Artifact is { } artifact) result = result with { Artifact = artifact with { Content = null } };
        return new(operation.Id, operation.EnvironmentId, operation.Generation, operation.Status, operation.FailureCode, result);
    }
}
