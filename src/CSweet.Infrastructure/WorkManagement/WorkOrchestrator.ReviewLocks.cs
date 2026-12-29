using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    // A processing stop contains no verdict. The authenticated broker call, not
    // text supplied by a reviewer, establishes whether a lock interrupted the read.
    private static bool InterruptedReview(W.WorkExecutionOutcomeV1 outcome) =>
        ReviewProcessingStop(outcome) &&
        outcome.Summary.Contains(CSweet.TrustedServices.WorkspaceOperationErrors.RepositoryBusyCode + ":", StringComparison.Ordinal);

    private static bool ReviewProcessingStop(W.WorkExecutionOutcomeV1 outcome) =>
        outcome is { Disposition: W.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked",
            Diagnostics: [var reason], Evidence: [], Output: { ValueKind: JsonValueKind.Object } output } &&
        reason == outcome.Summary && !string.IsNullOrWhiteSpace(reason) && reason != W.WorkExecutionDiagnostics.DecisionRequired &&
        output.EnumerateObject().Count() == 1 &&
        output.TryGetProperty("reviewProcessingError", out var error) && error.ValueKind == JsonValueKind.String &&
        error.ValueEquals(reason);

    private sealed record ReviewRead(Guid WorkItemId, long AssignmentRevision, ReviewRead? Assignment);
    private sealed record ReviewCall(ReviewRead Arguments);

    private async Task<BusyCall?> BusyReviewCallAsync(WorkSprintExecution run, WorkStageExecution stage,
        WorkExecutionAttempt last, W.WorkExecutionOutcomeV1 outcome, CancellationToken ct)
    {
        if (stage is not { StageKey: "technical-review", StageType: WorkOrchestrationStageType.AgentExecution,
                PrincipalKind: WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId: { } installation,
                ItemExecution.WorkItem: { } ticket } || !ReviewProcessingStop(outcome)) return null;
        try
        {
            if (await LastBusyCallAsync(run, installation, last, ct) is not
                    { Capability: GitMergeCapabilities.Review or GitWorkspaceCapabilities.History } call ||
                (!call.Structured && (!InterruptedReview(outcome) || !outcome.Summary.Contains(call.Error, StringComparison.Ordinal))) ||
                !await ProjectPipelines.GrantedAsync(db, installation, run.OrganizationId, call.Capability, ct) ||
                JsonSerializer.Deserialize<ReviewCall>(call.Payload, JsonOptions)?.Arguments is not { } args) return null;
            var scope = call.Capability == GitWorkspaceCapabilities.History ? args.Assignment : args;
            return scope?.WorkItemId == ticket.Id && scope.AssignmentRevision == ticket.AssignmentRevision ? call : null;
        }
        catch (JsonException) { return null; }
    }

    // Older workers stopped the ticket before scheduling backoff. Require the
    // original checked publication and current authorization before releasing it.
    private async Task<RecoveryProof?> BusyReviewProofAsync(WorkSprintExecution run, WorkStageExecution stage,
        WorkExecutionAttempt last, W.WorkExecutionOutcomeV1 outcome, W.WorkItemDeliverySpecification delivery, CancellationToken ct)
    {
        if (await BusyReviewCallAsync(run, stage, last, outcome, ct) is not { } call) return null;
        return await CurrentReviewProofAsync(run, stage, delivery, call.Id, ct);
    }

    private async Task<RecoveryProof?> CurrentReviewProofAsync(WorkSprintExecution run, WorkStageExecution stage,
        W.WorkItemDeliverySpecification delivery, Guid receipt, CancellationToken ct)
    {
        var ticket = stage.ItemExecution!.WorkItem!;
        if (!await ProjectPipelines.GrantedAsync(db, stage.AgentInstallationId!.Value, run.OrganizationId, GitMergeCapabilities.Review, ct) ||
            await LastMergeCheckAsync(stage, ct) is not { } pair ||
            await IntegratedCandidateResubmission.CurrentPublicationAsync(db, ticket, ct) is not { } publication ||
            publication.Status == SourceControlPublicationStatus.Merged || publication.Id != pair.PublicationId ||
            publication.CommitSha != pair.Source || publication.RepositoryId != delivery.RepositoryId ||
            publication.TargetBranch != delivery.BaseBranch) return null;
        return new(receipt, ticket.AssignmentRevision, pair.Source);
    }
}
