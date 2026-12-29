using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    private const string CheckpointRecovery = "stage.checkpoint.recovered";
    private const string DirectionRecovery = "stage.review.direction-received";
    private const string BusyReviewRecovery = "stage.review.lock-recovered";
    private sealed record RecoveryProof(Guid RecordId, long Revision, string Source);

    // Retain the current stage and its attempt budget. Rebuild authority from
    // the protected assignment and current plan before the ordinary scheduler can lease it.
    private async Task RecoverStoppedAssignmentsAsync(WorkSprintExecution run, WorkOrchestrationPolicyRevision policy,
        DateTimeOffset now, CancellationToken ct)
    {
        if (run.Status != WorkSprintExecutionStatus.Active) return;
        foreach (var item in run.Items.Where(i => i.Status == WorkItemExecutionStatus.Blocked &&
                     i.CurrentStageKey is "technical-review" or "specialist-execution" or "development"))
        {
            var stage = WorkOrchestrationBoardState.CurrentStage(item);
            if (stage is not { Status: WorkStageExecutionStatus.Blocked, StageType: WorkOrchestrationStageType.AgentExecution,
                    PrincipalKind: WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId: { } installation,
                    OrganizationUserId: { } user, LastError: { } error } ||
                item.WorkItem is not { Status: WorkTaskStatus.Blocked, ArchivedAt: null, WaitingDependencyJson: null,
                    WaitingOnOrganizationUserId: null, DeliverySpecificationJson: { } spec } ticket ||
                ticket.BoardId != run.BoardId || ticket.SprintId != run.SprintId || ticket.OrganizationId != run.OrganizationId ||
                ticket.BlockReason != error || item.BlockedReason != error || item.Traversal != stage.Traversal ||
                WorkOrchestrationService.ReadCompletedOutcome(stage) is not
                    { Disposition: W.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked" } stop ||
                stop.Summary != error || RetryAttemptCount(stage) >= policy.Stages.Single(s => s.Key == stage.StageKey).MaximumAttempts)
                continue;

            var kind = stage.StageKey switch
            {
                "technical-review" when InterruptedReview(stop) => BusyReviewRecovery,
                "technical-review" when ReviewProcessingStop(stop) => InferenceRecovery,
                "technical-review" when OwnerReview(stop) => DirectionRecovery,
                "specialist-execution" or "development" when CheckpointStop(stop) => CheckpointRecovery,
                _ => null
            };
            if (kind == null) continue;
            var last = stage.Attempts.Single(a => a.Id == stop.AttemptId);
            PublishedRecovery? published = null;
            Direction? direction = null;
            try
            {
                var call = kind == CheckpointRecovery ? await LastBusyCallAsync(run, installation, last, ct) : null;
                if (call?.Capability == GitWorkspaceCapabilities.Cleanup) kind = PublicationRecovery;
                var key = $"{kind}:{stage.Id:N}";
                if (await db.WorkOrchestrationEvents.AnyAsync(e => e.OrganizationId == run.OrganizationId && e.IdempotencyKey == key, ct) ||
                    JsonSerializer.Deserialize<W.WorkItemDeliverySpecification>(spec, JsonOptions) is not
                        { DeliveryKind: "Code", DeliveryPlanId: not null } delivery ||
                    await ReadReviewAssignmentAsync(run, item, stage, stop, delivery, ct) is not { Scope: W.WorkExecutionScopes.Task } prior ||
                    prior.OrganizationUserId != user ||
                    !await CurrentRepositoryAssignmentAsync(run, prior, installation, delivery.RepositoryId, ct) ||
                    !await db.WorkItemStageAssignments.AnyAsync(a => a.WorkItemId == ticket.Id && a.StageKey == stage.StageKey &&
                        a.AgentInstallationId == installation && a.OrganizationUserId == user, ct)) continue;
                var (plan, _) = await WorkDeliveryTaskAuthorization.RequireAsync(db, ticket, ct);
                if (plan.WorkstreamId != prior.WorkstreamId || plan.ScopeRevision != prior.ScopeRevision) continue;

                if (kind == PublicationRecovery)
                    published = await PublishedBeforeCleanupAsync(policy, stage, last, stop, delivery, call!, ct);
                if (kind == DirectionRecovery)
                    direction = await ReviewDirectionProofAsync(run, ticket, prior, delivery, stop, last, ct);
                object? proof = kind switch
                {
                    BusyReviewRecovery => await BusyReviewProofAsync(run, stage, last, stop, delivery, ct),
                    InferenceRecovery => await RecoveredInferenceAsync(run, stage, last, delivery, ct),
                    DirectionRecovery => direction?.Proof,
                    CheckpointRecovery => await BusyCheckpointAsync(run, ticket, installation, delivery.RepositoryId, stop, call, ct),
                    PublicationRecovery => published,
                    _ => null
                };
                if (proof == null) continue;
                if (direction?.RelayId == null)
                    db.WorkOrchestrationEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = run.OrganizationId,
                    BoardId = run.BoardId, SprintExecutionId = run.Id, ItemExecutionId = item.Id, StageExecutionId = stage.Id,
                    AttemptId = last.Id, EventType = kind, IdempotencyKey = key, OccurredAt = now,
                    DataJson = JsonSerializer.Serialize(proof, JsonOptions) });
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or UnauthorizedAccessException or
                                       ArgumentException or System.Security.Cryptography.CryptographicException)
            {
                logger.LogWarning(ex, "Cannot validate recovery evidence for {Stage}", stage.Id);
                continue;
            }
            if (direction?.RelayId is Guid relay)
            {
                await RouteReviewCorrectionAsync(run, policy, stage, stop, direction.Proof, relay, now, ct);
                continue;
            }
            ResumeBlockedStage(run, stage, now);
            if (published is null) continue;

            // Preserve the raw worker reply in the inbox and the original stop in
            // the recovery event. Project the author's submission for downstream reads.
            var outcome = published.Submission;
            last.ResultJson = JsonSerializer.Serialize(outcome, JsonOptions);
            stage.RetryAt = null;
            await AdvanceAsync(run, policy, stage, outcome.OutcomeCode, outcome.Summary, outcome.Output.GetRawText(), now, ct);
        }
    }

    // Older developers collapsed all preservation errors into the same empty result.
    // Only the final, identity-verified broker call can establish a transient lock.
    private static bool CheckpointStop(W.WorkExecutionOutcomeV1 stop) =>
        stop.Diagnostics is [var diagnostic] && diagnostic == stop.Summary && stop.Evidence is [] &&
        stop.Output.ValueKind == JsonValueKind.Object && !stop.Output.EnumerateObject().Any();

    private sealed record WorkspaceRead(Guid WorkspaceId, long AssignmentRevision, string? Direction, string? PushedCommitSha);
    private sealed record WorkspaceAudit(WorkspaceRead? Arguments, JsonElement Result);
    private sealed record ToolMetadata(string Capability);

    private sealed record BusyCall(Guid Id, string Capability, string Payload, string Error, Guid RuntimeInstanceId,
        DateTimeOffset ClaimedAt, DateTimeOffset OccurredAt);

    private async Task<BusyCall?> LastBusyCallAsync(WorkSprintExecution run, Guid installation,
        WorkExecutionAttempt last, CancellationToken ct)
    {
        if (last.AgentWorkItemId is not Guid work || last.CompletedAt is not { } completed ||
            await db.AgentWorkAttempts.AsNoTracking().SingleOrDefaultAsync(a => a.AgentWorkItemId == work &&
                a.Attempt == a.AgentWorkItem!.AttemptCount && a.WorkSucceeded == true && a.FinishedAt <= completed, ct) is not
                { FinishedAt: { } end } lease) return null;
        var audit = await db.AuditEvents.AsNoTracking().Where(e => e.OrganizationId == run.OrganizationId &&
                e.ActorInstallationId == installation && e.ActorRuntimeInstanceId == lease.RuntimeInstanceId &&
                e.EventType == "agent.capability.executed" && e.OccurredAt >= lease.ClaimedAt && e.OccurredAt <= end)
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Sequence).FirstOrDefaultAsync(ct);
        if (audit is not { Outcome: "Failed", IdentityVerified: true, PayloadTruncated: false, PayloadPreview: { } payload,
                MetadataJson: { } metadata, ErrorMessage: { } message } ||
            !CSweet.TrustedServices.WorkspaceOperationErrors.IsRepositoryBusyDiagnostic(message) ||
            JsonSerializer.Deserialize<ToolMetadata>(metadata, JsonOptions) is not { } tool) return null;
        return new(audit.Id, tool.Capability, payload, message, lease.RuntimeInstanceId, lease.ClaimedAt, audit.OccurredAt);
    }

    private async Task<string?> BusyAuthorInspectionAsync(WorkSprintExecution run, WorkStageExecution stage,
        WorkExecutionAttempt last, W.WorkExecutionOutcomeV1 stop, CancellationToken ct)
    {
        if (stage is not { StageKey: "specialist-execution" or "development", StageType: WorkOrchestrationStageType.AgentExecution,
                PrincipalKind: WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId: { } installation,
                ItemExecution.WorkItem: { DeliverySpecificationJson: { } spec } ticket } ||
            stop is not { Disposition: W.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked" } || !CheckpointStop(stop)) return null;
        try
        {
            if (await LastBusyCallAsync(run, installation, last, ct) is not { Capability: GitWorkspaceCapabilities.Inspect } call ||
                JsonSerializer.Deserialize<W.WorkItemDeliverySpecification>(spec, JsonOptions) is not
                    { DeliveryKind: "Code", DeliveryPlanId: not null } delivery) return null;
            return await BusyCheckpointAsync(run, ticket, installation, delivery.RepositoryId, stop, call, ct) is null
                ? null : call.Capability;
        }
        catch (JsonException) { return null; }
    }

    private async Task<RecoveryProof?> BusyCheckpointAsync(WorkSprintExecution run, WorkTask ticket, Guid installation,
        Guid repository, W.WorkExecutionOutcomeV1 stop, BusyCall? audit, CancellationToken ct)
    {
        if (audit is not { Capability: GitWorkspaceCapabilities.Sync or GitWorkspaceCapabilities.Inspect } ||
            JsonSerializer.Deserialize<WorkspaceAudit>(audit.Payload, JsonOptions) is not { Arguments: { } request } call ||
            request.AssignmentRevision != ticket.AssignmentRevision) return null;

        var inspect = audit.Capability == GitWorkspaceCapabilities.Inspect;
        if (inspect)
        {
            if (request.Direction != null || call.Result.ValueKind != JsonValueKind.Object ||
                !call.Result.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.String ||
                !error.ValueEquals(audit.Error) || !JsonElement.DeepEquals(call.Result, JsonSerializer.Deserialize<JsonElement>(stop.Summary)) ||
                !await ProjectPipelines.GrantedAsync(db, installation, run.OrganizationId, GitWorkspaceCapabilities.Inspect, ct)) return null;
        }
        else if (request.Direction != "checkpoint" || request.PushedCommitSha == null) return null;

        // A snapshot inspection has no commit argument. Only a completed push from this
        // lease can supply its SHA-256. Git inspections must name the exact retained tip.
        var digest = await db.SourceControlWorkspaces.AsNoTracking().Where(w => w.Id == request.WorkspaceId &&
                w.OrganizationId == run.OrganizationId && w.WorkItemId == ticket.Id && w.RepositoryId == repository &&
                w.AssignmentRevision == ticket.AssignmentRevision && w.AgentInstallationId == installation &&
                w.Status == SourceControlWorkspaceStatus.Ready && w.CheckpointRuntimeId == audit.RuntimeInstanceId &&
                w.CheckpointAt >= audit.ClaimedAt && w.CheckpointAt <= audit.OccurredAt &&
                !db.SourceControlPublications.Any(p => p.WorkspaceId == w.Id))
            .Select(w => w.CheckpointDigest).SingleOrDefaultAsync(ct);
        if (digest == null || !digest.All(Uri.IsHexDigit) ||
            (request.PushedCommitSha is { } sha ? digest.Length != 40 || sha != digest : digest.Length != 64) ||
            !await ProjectPipelines.GrantedAsync(db, installation, run.OrganizationId, GitWorkspaceCapabilities.Prepare, ct) ||
            !await ProjectPipelines.GrantedAsync(db, installation, run.OrganizationId, GitWorkspaceCapabilities.Publish, ct) ||
            !await ProjectPipelines.GrantedAsync(db, installation, run.OrganizationId, GitWorkspaceCapabilities.Sync, ct)) return null;
        return new(audit.Id, ticket.AssignmentRevision, digest);
    }
}
