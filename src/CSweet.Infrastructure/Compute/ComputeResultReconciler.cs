using CSweet.Compute.Contracts;
using System.Data;
using System.Text.Json;
using CSweet.Application.Compute;
using CSweet.Application.Setup;
using CSweet.Domain.Compute;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Compute;

/// <summary>Consumes enrolled-provider evidence. This service is never an agent capability.</summary>
public sealed class ComputeResultReconciler(CSweetDbContext db, ComputeProviderResultVerifier verifier,
    TimeProvider clock, IAuditEventWriter audit)
{
    public async Task<bool> ApplyAsync(SignedComputeProviderResult envelope, CancellationToken token)
    {
        try { return await ApplyCoreAsync(envelope, token); }
        catch (UnauthorizedAccessException)
        {
            await audit.AppendAsync(new("compute.provider-result.rejected.v1", Category: "Infrastructure", Outcome: "Rejected",
                Actor: new("ComputeProvider", IdentityVerified: false), ErrorCode: "invalid_provider_evidence",
                UseAmbientOrganization: false), token);
            throw;
        }
    }

    private async Task<bool> ApplyCoreAsync(SignedComputeProviderResult envelope, CancellationToken token)
    {
        var result = await verifier.VerifyAsync(envelope, token);
        var digest = ComputeBroker.Digest(envelope.PayloadJson);
        try
        {
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token) : null;
            var operation = await db.ComputeOperations.SingleOrDefaultAsync(x => x.Id == result.OperationId, token)
                ?? throw new UnauthorizedAccessException("Compute operation is unavailable.");
            var environment = await db.ComputeEnvironments.SingleAsync(x => x.Id == operation.EnvironmentId, token);
            if (result.EnvironmentId != environment.Id || result.OrganizationId != environment.OrganizationId ||
                result.InstallationId != environment.InstallationId || operation.OrganizationId != result.OrganizationId ||
                operation.InstallationId != result.InstallationId || result.ProviderId != environment.ProviderId ||
                result.NodeId != environment.ProviderNodeId || result.Action != operation.Action ||
                result.Generation != operation.Generation || result.SpecificationDigest != ComputeBroker.Digest(environment.SpecificationJson))
                throw new UnauthorizedAccessException("Compute evidence does not match its recorded operation and placement.");
            if (environment.Generation != result.Generation || operation.Status == "Superseded") return false;
            if (result.Sequence < operation.LastResultSequence) return false;
            if (result.Sequence == operation.LastResultSequence)
            {
                if (digest != operation.LastResultDigest) throw new UnauthorizedAccessException("Compute result sequence has conflicting evidence.");
                return false;
            }
            if (operation.Status == "Completed") return false;
            if (operation.Status is not ("Dispatching" or "Reconciling") || result.ObservedAt < operation.CreatedAt ||
                !AllowedState(operation.Action, result.State) ||
                result.TeardownConfirmed != (result.State == ComputeLifecycleState.Destroyed) ||
                result.TeardownConfirmed && operation.Action != InfrastructureActions.Destroy ||
                result.ResourceId is { } resource && (resource.Length is < 1 or > 256 || resource.Any(char.IsControl)) ||
                environment.ProviderResourceId is { } known && result.ResourceId != known ||
                result.State is ComputeLifecycleState.Ready or ComputeLifecycleState.Busy or ComputeLifecycleState.Stopped && result.ResourceId is null ||
                result.FailureCode is { } failure && !ComputeSpecification.Identifier(failure))
                throw new UnauthorizedAccessException("Compute result state is invalid for this operation.");
            if (operation.Action is InfrastructureActions.Execute or InfrastructureActions.PublishPort)
            {
                var workload = operation.WorkloadJson is null ? null : JsonSerializer.Deserialize<ComputeWorkload>(operation.WorkloadJson, ComputeProtocol.Json);
                var output = result.Workload ?? throw new UnauthorizedAccessException("Workload evidence is missing.");
                if (output.ErrorCode is not (null or "outcome-unknown" or "guest-unavailable" or "dependency-authority-denied" or "dependency-fetch-failed" or "dependency-size-limit" or "dependency-cache-failed" or "dependency-integrity-failed" or "workload-unsupported") ||
                    output.ErrorCode is not null && (output.Command is not null || output.Url is not null || output.UrlExpiresAt is not null || output.Artifact is not null || output.BuildArchive is not null))
                    throw new UnauthorizedAccessException("Workload evidence has conflicting terms.");
                if (output.ErrorCode?.StartsWith("dependency-", StringComparison.Ordinal) == true && workload?.NodeDependencies is null)
                    throw new UnauthorizedAccessException("Dependency evidence requires a dependency workload.");
                if (output.BuildArchive is not null && workload?.BuildArchive is null)
                    throw new UnauthorizedAccessException("Unexpected build transfer receipt.");
                if (output.ErrorCode is null && workload?.BuildArchive is { } build)
                {
                    if (output.BuildArchive is not { } receipt || receipt.SourceCommitSha != build.SourceCommitSha ||
                        receipt.BuildSha256 != build.BuildSha256 || receipt.Length != build.Length ||
                        output.Command is not null || output.Artifact is not null || output.Url is not null || output.UrlExpiresAt is not null)
                        throw new UnauthorizedAccessException("Build transfer receipt differs from its request.");
                }
                else if (output.ErrorCode is null && workload?.EvidenceArchive is { } archive)
                {
                    if (output.Artifact is null || output.Command is not null || output.Url is not null || output.UrlExpiresAt is not null)
                        throw new UnauthorizedAccessException("Conflicting archive evidence.");
                    try
                    {
                        // Legacy providers carry the archive inline; current providers stage parts under the dispatch first.
                        if (output.Artifact.Content is not null) archive.Verify(output.Artifact);
                        else
                        {
                            archive.VerifyIdentity(output.Artifact);
                            await ComputeEvidenceParts.VerifyAsync(db, operation.Id, archive, token);
                        }
                    }
                    catch (Exception error) when (error is ArgumentException or InvalidDataException)
                    { throw new UnauthorizedAccessException("Archive evidence differs from its request.", error); }
                }
                else if (output.ErrorCode is null && operation.Action == InfrastructureActions.Execute)
                {
                    var command = output.Command;
                    if (workload?.EffectiveCommand is not { } requested || command is null || command.RequestId != requested.RequestId ||
                        command.StandardOutput is null || command.StandardError is null ||
                        (long)command.StandardOutput.Length + command.StandardError.Length > requested.MaximumOutputBytes ||
                        output.Url is not null || output.UrlExpiresAt is not null || output.Artifact is not null)
                        throw new UnauthorizedAccessException("Command evidence exceeds the recorded request.");
                    if (workload.NodeDependencies is not null && result.State == ComputeLifecycleState.Ready && result.FailureCode is null &&
                        command is { ExitCode: 0, TimedOut: false, ErrorCode: null })
                        await ConsumeRestoreGrantAsync(operation, environment, workload, token);
                }
                if (output.ErrorCode is null && operation.Action == InfrastructureActions.PublishPort &&
                    (workload?.PublishPort is null || output.Artifact is not null || output.Command is not null || output.UrlExpiresAt is null ||
                     output.UrlExpiresAt > environment.LeaseExpiresAt || !Uri.TryCreate(output.Url, UriKind.Absolute, out var url) ||
                     url.Scheme != "http" || url.Host != "127.0.0.1" || url.Port < 1024 || url.AbsolutePath != "/" ||
                     url.Query != "" || url.Fragment != "" || url.UserInfo != ""))
                    throw new UnauthorizedAccessException("Publication evidence is invalid.");
            }
            else if (result.Workload is not null) throw new UnauthorizedAccessException("Unexpected workload evidence.");
            var now = clock.GetUtcNow();
            operation.LastResultSequence = result.Sequence; operation.LastResultDigest = digest; operation.Revision++;
            environment.ProviderResourceId ??= result.ResourceId;
            operation.ResultJson = result.Workload is null ? null : JsonSerializer.Serialize(result.Workload, ComputeBroker.Json);
            environment.State = result.State; environment.LastFailureCode = result.FailureCode;
            environment.UpdatedAt = now;
            var completed = result.State is ComputeLifecycleState.Ready or ComputeLifecycleState.Busy or
                ComputeLifecycleState.Stopped or ComputeLifecycleState.Destroyed || operation.Action is InfrastructureActions.Execute or InfrastructureActions.PublishPort;
            operation.Status = completed ? "Completed" : "Reconciling";
            operation.FailureCode = result.FailureCode;
            operation.NextAttemptAt = now.AddSeconds(30);
            environment.NextAttemptAt = completed ? null : operation.NextAttemptAt;
            if (completed) operation.CompletedAt = now;
            if (completed)
            {
                var waiting = await db.WorkStageExecutions.Include(stage => stage.Attempts).Where(stage =>
                    stage.AgentInstallationId == environment.InstallationId && stage.ItemExecution != null &&
                    stage.ItemExecution.SprintExecution!.OrganizationId == environment.OrganizationId &&
                    stage.Status == CSweet.Domain.WorkManagement.WorkStageExecutionStatus.Backoff && stage.LastOutcomeCode == "awaiting-compute")
                    .Take(100).ToListAsync(token);
                foreach (var stage in waiting)
                {
                    var retained = stage.Attempts.MaxBy(attempt => attempt.Attempt)?.ResultJson;
                    if (retained is null) continue;
                    var outcome = JsonSerializer.Deserialize<CSweet.WorkManagement.Contracts.WorkExecutionOutcomeV1>(retained, ComputeBroker.Json);
                    if (outcome?.Output.TryGetProperty("environmentId", out var identity) == true &&
                        identity.TryGetGuid(out var waitingEnvironment) && waitingEnvironment == environment.Id)
                        stage.RetryAt = now;
                }
            }
            // Only explicit evidence from the current destroy operation releases physical capacity.
            if (result.TeardownConfirmed) environment.TeardownConfirmedAt = now;
            var id = Guid.NewGuid();
            var evidence = new AuditEventWriteRequest("compute.provider-result.v1", Category: "Infrastructure",
                Outcome: completed ? "Completed" : "Observed", OrganizationId: environment.OrganizationId,
                EntityType: "ComputeEnvironment", EntityId: environment.Id, Actor: new("ComputeProvider"),
                OccurredAt: now, UseAmbientOrganization: false, EventId: id,
                MetadataJson: JsonSerializer.Serialize(new { operation.Id, operation.Action, operation.Generation,
                    environment.InstallationId, environment.ProviderId, environment.ProviderNodeId,
                    result.Sequence, result.State, result.TeardownConfirmed, operation.AuthorityJson }));
            db.AuditOutbox.Add(new() { Id = id, CreatedAt = now, RequestJson = JsonSerializer.Serialize(evidence) });
            await db.SaveChangesAsync(token);
            if (transaction is not null) await transaction.CommitAsync(token);
            return true;
        }
        catch { db.ChangeTracker.Clear(); throw; }
    }

    private async Task ConsumeRestoreGrantAsync(ComputeOperation operation, ComputeEnvironment environment, ComputeWorkload workload, CancellationToken token)
    {
        var authority = JsonSerializer.Deserialize<ComputeActionAuthorization[]>(operation.AuthorityJson, ComputeProtocol.Json);
        var outbound = authority?.SingleOrDefault(g => g.Action == InfrastructureActions.Outbound);
        if (outbound is null) return;
        var grant = await db.ScopedActionGrants.SingleOrDefaultAsync(g => g.Id == outbound.GrantId && g.Revision == outbound.Revision &&
            g.OrganizationId == environment.OrganizationId && g.SubjectId == environment.InstallationId && g.ScopeId == environment.WorkstreamId &&
            g.Action == InfrastructureActions.Outbound && g.RevokedAt == null, token);
        if (grant is null || JsonSerializer.Deserialize<ComputeGrantConstraints>(grant.ConstraintsJson, ComputeProtocol.Json) is not { IsRestoreScope: true } scope ||
            scope.EnvironmentId != environment.Id || !scope.AllowsRestore(workload)) return;
        var now = clock.GetUtcNow();
        grant.RevokedAt = now;
        grant.Revision++;
        var eventId = Guid.NewGuid();
        var closure = new AuditEventWriteRequest("compute.restore-grant.consumed.v1", Category: "Infrastructure", Outcome: "Completed",
            OrganizationId: environment.OrganizationId, EntityType: "ScopedActionGrant", EntityId: grant.Id,
            Actor: new("Application"), EventId: eventId, OccurredAt: now, UseAmbientOrganization: false,
            MetadataJson: JsonSerializer.Serialize(new { operation.Id, operation.EnvironmentId, scope.DependencyManifestDigest }));
        db.AuditOutbox.Add(new() { Id = eventId, CreatedAt = now, RequestJson = JsonSerializer.Serialize(closure) });
    }

    private static bool AllowedState(string action, ComputeLifecycleState state) => action switch
    {
        InfrastructureActions.Provision or InfrastructureActions.Start or InfrastructureActions.Restart => state is
            ComputeLifecycleState.Provisioning or ComputeLifecycleState.Bootstrapping or ComputeLifecycleState.Ready or
            ComputeLifecycleState.Busy or ComputeLifecycleState.Failed,
        InfrastructureActions.Execute or InfrastructureActions.PublishPort => state is ComputeLifecycleState.Ready or ComputeLifecycleState.Failed,
        InfrastructureActions.Stop => state is ComputeLifecycleState.Stopping or ComputeLifecycleState.Stopped or ComputeLifecycleState.Failed,
        InfrastructureActions.Destroy => state is ComputeLifecycleState.Destroying or ComputeLifecycleState.Destroyed or ComputeLifecycleState.Failed,
        _ => false
    };
}
