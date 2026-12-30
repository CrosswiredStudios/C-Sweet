using CSweet.Compute.Contracts;
using System.Data;
using System.Text.Json;
using CSweet.Application.Compute;
using CSweet.Application.Setup;
using CSweet.Domain.Compute;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Compute;

/// <summary>Commits an exclusive, short-lived dispatch claim before returning signed provider authority.</summary>
public sealed class ComputeDispatchAuthorizer(CSweetDbContext db, ComputeBroker broker, IComputeDispatchSigner signer, TimeProvider clock)
{
    public Task<ComputeDispatchPacket?> ClaimAsync(Guid operationId, CancellationToken token) => ClaimCoreAsync(operationId, null, token);

    internal Task<ComputeDispatchPacket?> ClaimForNodeAsync(Guid operationId, ComputeProviderWorkRequest node, CancellationToken token) =>
        ClaimCoreAsync(operationId, node, token);

    public async Task<ComputeDispatchPacket?> ClaimOfficeWorkAsync(Guid officeId, IComputeDispatchSigner officeSigner, CancellationToken token)
    {
        var now = await db.LeaseTimeAsync(clock, token);
        var due = await (from operation in db.ComputeOperations.AsNoTracking()
                         join environment in db.ComputeEnvironments.AsNoTracking() on operation.EnvironmentId equals environment.Id
                         where environment.ProviderNodeId == officeId && OfficeComputePlacement.OfficeProviders.Contains(environment.ProviderId) &&
                             environment.OrganizationId == operation.OrganizationId && environment.Generation == operation.Generation &&
                             environment.TeardownConfirmedAt == null && operation.NextAttemptAt <= now &&
                             (operation.Status == "Pending" || operation.Status == "Dispatching" || operation.Status == "Reconciling") &&
                             (operation.DispatchLeaseExpiresAt == null || operation.DispatchLeaseExpiresAt <= now)
                         orderby operation.NextAttemptAt, operation.Id
                         select new { operation.Id, environment.OrganizationId, environment.ProviderId }).Take(8).ToArrayAsync(token);
        foreach (var item in due)
        {
            var scope = new ComputeProviderWorkRequest(item.OrganizationId, officeId, item.ProviderId,
                Guid.NewGuid(), now, now.AddMinutes(1), item.Id);
            var packet = await ClaimCoreAsync(item.Id, scope, token, officeSigner);
            if (packet is not null) return packet;
        }
        return null;
    }

    private async Task<ComputeDispatchPacket?> ClaimCoreAsync(Guid operationId, ComputeProviderWorkRequest? requestingNode,
        CancellationToken token, IComputeDispatchSigner? officeSigner = null)
    {
        try
        {
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token) : null;
            var now = await db.LeaseTimeAsync(clock, token);
            var operation = await db.ComputeOperations.SingleOrDefaultAsync(x => x.Id == operationId, token);
            if (operation is null || operation.Status is not ("Pending" or "Dispatching" or "Reconciling") ||
                operation.NextAttemptAt > now || operation.DispatchLeaseExpiresAt > now) return null;
            var environment = await db.ComputeEnvironments.SingleAsync(x => x.Id == operation.EnvironmentId, token);
            if ((OfficeComputePlacement.OfficeProviders.Contains(environment.ProviderId)) != (officeSigner is not null)) return null;
            if (requestingNode is not null && (environment.OrganizationId != requestingNode.OrganizationId ||
                environment.ProviderNodeId != requestingNode.NodeId || environment.ProviderId != requestingNode.ProviderId))
                throw new UnauthorizedAccessException("The operation belongs to another provider placement.");
            if (environment.Generation != operation.Generation || environment.TeardownConfirmedAt is not null) return null;
            var node = await db.ComputeNodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == environment.ProviderNodeId &&
                x.OrganizationId == environment.OrganizationId && x.ProviderId == environment.ProviderId && x.Enabled, token);
            if (node is null) return await BlockAsync("node-unavailable");
            ComputeSpecification spec;
            ComputeTemplate? template = null;
            ComputeWorkload? workload = null;
            var authority = new List<ComputeActionAuthorization>();
            var mode = operation.Attempts > 0 ? ComputeDispatchMode.Observe : ComputeDispatchMode.Execute;
            var expires = now.AddMinutes(1);
            try
            {
                spec = JsonSerializer.Deserialize<ComputeSpecification>(environment.SpecificationJson, ComputeBroker.Json)
                    ?? throw new UnauthorizedAccessException();
                if (!spec.IsValid || operation.OrganizationId != environment.OrganizationId || operation.InstallationId != environment.InstallationId)
                    throw new UnauthorizedAccessException();
                if (officeSigner is not null && mode == ComputeDispatchMode.Execute &&
                    operation.Action is not (InfrastructureActions.Stop or InfrastructureActions.Destroy) &&
                    await OfficeComputePlacement.FindAsync(db, environment.OrganizationId, now, token, spec.TemplateId, node.Id) is null)
                    return null;
                // Only immutable input transfer can resume physical effects in observation mode.
                // It rechecks every recorded grant and verifies existing bytes before continuing.
                var resumableInput = operation.WorkloadJson is not null &&
                    JsonSerializer.Deserialize<ComputeWorkload>(operation.WorkloadJson, ComputeBroker.Json)?.BuildArchive is not null;
                if (mode == ComputeDispatchMode.Execute || resumableInput)
                {
                    var workloadAction = operation.Action is InfrastructureActions.Execute or InfrastructureActions.PublishPort;
                    if (workloadAction) {
                        if (environment.LeaseExpiresAt <= now.AddSeconds(45) || operation.WorkloadJson is null || environment.ProviderResourceId is null) throw new UnauthorizedAccessException();
                        workload = JsonSerializer.Deserialize<ComputeWorkload>(operation.WorkloadJson, ComputeBroker.Json)?.Validate(spec.OperatingSystem) ?? throw new UnauthorizedAccessException();
                        if (!await RepositoryGuest.AuthorizedAsync(db, environment, operation, now, token))
                            throw new UnauthorizedAccessException();
                        if ((workload.EffectiveCommand is not null || workload.EvidenceArchive is not null || workload.BuildArchive is not null) != (operation.Action == InfrastructureActions.Execute)) throw new UnauthorizedAccessException();
                    }
                    var energizing = operation.Action is InfrastructureActions.Provision or InfrastructureActions.Start or InfrastructureActions.Restart;
                    if (energizing && environment.LeaseExpiresAt <= now) throw new UnauthorizedAccessException();
                    var required = energizing
                        ? ComputePolicy.RequiredProvisionActions(spec).Where(x => x != InfrastructureActions.Provision).Prepend(operation.Action).ToArray()
                        : workload is not null ? workload.RequiredActions.Concat(spec.NetworkPolicy.AllowOutbound ? [InfrastructureActions.Outbound] : Array.Empty<string>()).Distinct().ToArray() : new[] { operation.Action };
                    if (operation.Action is not (InfrastructureActions.Provision or InfrastructureActions.Start or InfrastructureActions.Restart or
                        InfrastructureActions.Stop or InfrastructureActions.Destroy or InfrastructureActions.Execute or InfrastructureActions.PublishPort)) throw new UnauthorizedAccessException();
                    var deletionAuthority = await broker.BusinessDeletionAuthorityAsync(environment.OrganizationId, operation.Action, token);
                    if (deletionAuthority is not null)
                    {
                        // The owner's persisted deletion intent covers all of this
                        // business's instances, even if employee grants disappeared
                        // after admission. Placement and generation were checked above.
                        authority.Add(deletionAuthority);
                    }
                    else
                    {
                        var recorded = JsonSerializer.Deserialize<ComputeActionAuthorization[]>(operation.AuthorityJson, ComputeBroker.Json)
                            ?? throw new UnauthorizedAccessException();
                        if (recorded.Length != required.Length || recorded.Select(x => x.Action).Distinct().Count() != required.Length)
                            throw new UnauthorizedAccessException();
                        var current = await broker.GrantsAsync(environment.OrganizationId, environment.InstallationId, environment.WorkstreamId, token);
                        var otherRunning = await ComputeBroker.RunningReservations(db, environment.OrganizationId, environment.InstallationId)
                            .CountAsync(x => x.Id != environment.Id, token);
                        foreach (var action in required)
                        {
                            await broker.RequireActorAsync(environment.OrganizationId, environment.InstallationId, environment.WorkstreamId, action, token, environment.Id);
                            var evidence = recorded.SingleOrDefault(x => x.Action == action) ?? throw new UnauthorizedAccessException();
                            var grant = current.SingleOrDefault(x => x.Id == evidence.GrantId && x.Revision == evidence.Revision &&
                                x.Action == action && x.ExpiresAt == evidence.ExpiresAt) ?? throw new UnauthorizedAccessException();
                            if (energizing && (grant.ExpiresAt < environment.LeaseExpiresAt ||
                                JsonSerializer.Deserialize<ComputeGrantConstraints>(grant.ConstraintsJson, ComputeBroker.Json)?.Allows(spec, otherRunning) != true))
                                throw new UnauthorizedAccessException();
                            if (workloadAction) {
                                var constraints = JsonSerializer.Deserialize<ComputeGrantConstraints>(grant.ConstraintsJson, ComputeBroker.Json);
                                // An instance-bound grant covers only its exact instance. Sibling
                                // reservations still count against project-wide grants.
                                var otherReservations = constraints?.EnvironmentId == environment.Id ? 0 : otherRunning;
                                if (constraints?.Allows(spec, otherReservations) != true ||
                                    !ComputeBroker.CoversWorkload(environment, spec, workload!, action, constraints, grant.ExpiresAt, now) ||
                                    constraints.EnvironmentId is { } target && target != environment.Id ||
                                    workload!.PublishPort is { } port && action is (InfrastructureActions.Inbound or InfrastructureActions.PublishPort) && constraints.AllowedPublishedPorts?.Contains(port) != true ||
                                    action == InfrastructureActions.Outbound && (!constraints.AllowOutbound ||
                                        (constraints.AllowedDependencyRegistries is not null && !constraints.AllowedDependencyRegistries.Contains(ComputeNodeDependencies.Registry)))) throw new UnauthorizedAccessException();
                            }
                            if (grant.ExpiresAt < expires) expires = grant.ExpiresAt!.Value;
                            authority.Add(evidence);
                        }
                    }
                    if (await ComputeSoftware.CheckAsync(db, environment, operation, now,
                        mode == ComputeDispatchMode.Execute, token, verified => workload = verified) is string reason)
                        return await BlockAsync(reason);
                    if (energizing)
                    {
                        if (environment.LeaseExpiresAt < expires) expires = environment.LeaseExpiresAt;
                        var approved = await db.ComputeTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == environment.OrganizationId &&
                            x.TemplateId == spec.TemplateId && x.Enabled, token) ?? throw new UnauthorizedAccessException();
                        if (!await db.ComputeTemplatePlacements.AsNoTracking().AnyAsync(x => x.TemplateRegistrationId == approved.Id &&
                            x.NodeId == node.Id && x.OrganizationId == environment.OrganizationId && x.Enabled, token)) throw new UnauthorizedAccessException();
                        if (operation.Action == InfrastructureActions.Provision)
                        {
                            if (approved.TemplateJson != operation.TemplateJson) throw new UnauthorizedAccessException();
                            template = JsonSerializer.Deserialize<ComputeTemplate>(operation.TemplateJson, ComputeBroker.Json);
                            if (template?.Matches(spec) != true) throw new UnauthorizedAccessException();
                            if (officeSigner is not null)
                                template = await OfficeComputePlacement.ForDispatchAsync(db, node.Id, template, token);
                        }
                        else if (environment.ProviderResourceId is null) throw new UnauthorizedAccessException();
                    }
                }
            }
            catch (Exception error) when (error is UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
            { return await BlockAsync("dispatch-authority-denied"); }

            var claimId = Guid.NewGuid();
            var authorization = new ComputeDispatchAuthorization(claimId, operation.Id, environment.Id, environment.OrganizationId,
                environment.InstallationId, node.Id, node.ProviderId, environment.Generation, operation.Action, mode,
                ComputeBroker.Digest(environment.SpecificationJson), template is null ? null : ComputeBroker.Digest(JsonSerializer.Serialize(template, ComputeBroker.Json)),
                environment.ProviderResourceId, now, expires, environment.LeaseExpiresAt, authority, workload is null ? null : ComputeBroker.Digest(JsonSerializer.Serialize(workload, ComputeBroker.Json)));
            var signed = await (officeSigner ?? signer).SignAsync(authorization, token);
            var dispatchLease = workload?.BuildArchive is not null ? now.AddMinutes(3) : workload?.NodeDependencies is null ? expires : now + ComputeBroker.DependencyDispatchWindow;
            // Teardown remains authorized after the resource lease expires. Keep
            // its exclusive dispatch claim live until the signed packet expires.
            if (operation.Action is not (InfrastructureActions.Stop or InfrastructureActions.Destroy) &&
                dispatchLease > environment.LeaseExpiresAt) dispatchLease = environment.LeaseExpiresAt;
            operation.DispatchLeaseId = claimId; operation.DispatchLeaseExpiresAt = dispatchLease;
            operation.Attempts++; operation.Revision++; operation.Status = "Dispatching"; operation.NextAttemptAt = dispatchLease;
            operation.FailureCode = null;
            environment.AttemptCount++; environment.LastAttemptAt = now; environment.NextAttemptAt = expires;
            environment.LastFailureCode = null; environment.UpdatedAt = now;
            QueueAudit("Authorized", null, mode);
            await db.SaveChangesAsync(token);
            if (transaction is not null) await transaction.CommitAsync(token);
            return new(signed, spec, template, workload);

            async Task<ComputeDispatchPacket?> BlockAsync(string code)
            {
                operation.Status = "Blocked"; operation.FailureCode = code; operation.Revision++;
                environment.LastFailureCode = code; environment.UpdatedAt = now;
                QueueAudit("Blocked", code, null);
                await db.SaveChangesAsync(token);
                if (transaction is not null) await transaction.CommitAsync(token);
                return null;
            }

            void QueueAudit(string outcome, string? code, ComputeDispatchMode? dispatchMode)
            {
                var id = Guid.NewGuid();
                var evidence = new AuditEventWriteRequest("compute.dispatch.v1", Category: "Infrastructure", Outcome: outcome,
                    OrganizationId: environment.OrganizationId, EntityType: "ComputeEnvironment", EntityId: environment.Id,
                    Actor: new("Platform"), OccurredAt: now, UseAmbientOrganization: false, EventId: id, ErrorCode: code,
                    MetadataJson: JsonSerializer.Serialize(new { operation.Id, operation.Action, operation.Generation, operation.DispatchLeaseId,
                        environment.InstallationId, environment.ProviderNodeId, dispatchMode, operation.AuthorityJson }));
                db.AuditOutbox.Add(new() { Id = id, CreatedAt = now, RequestJson = JsonSerializer.Serialize(evidence) });
            }
        }
        catch { db.ChangeTracker.Clear(); throw; }
    }
}
