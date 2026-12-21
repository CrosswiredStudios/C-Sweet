using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    internal static bool IsReviewResponseFailure(W.WorkExecutionOutcomeV1? outcome, bool legacy = false)
    {
        if (outcome is not { Disposition: W.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked",
                Evidence: [], Diagnostics: [string message], Output: { ValueKind: JsonValueKind.Object } output } ||
            string.IsNullOrWhiteSpace(message) || message == W.WorkExecutionDiagnostics.DecisionRequired ||
            !output.TryGetProperty("reviewProcessingError", out var cause) ||
            cause.ValueKind != JsonValueKind.String || !cause.ValueEquals(message)) return false;
        if (!legacy)
            return output.EnumerateObject().Count() == 2 &&
                output.TryGetProperty("reviewProcessingFailure", out var code) &&
                code.ValueKind == JsonValueKind.String && code.ValueEquals("invalid-review-response");

        // Backward compatibility only. Older reviewers had no typed failure category.
        // Only a replacement package may reopen their exhausted file-response correction.
        return output.EnumerateObject().Count() == 1 && outcome.Summary == message &&
            message.StartsWith("C-Sweet technical review response invalid at file ", StringComparison.Ordinal) &&
            message.Contains(" after 3 corrections (finish=stop, characters=", StringComparison.Ordinal) &&
            message.EndsWith("No technical review verdict was accepted. Escalate this review-processing issue to management for C-Sweet code correction; retained source evidence remains available.", StringComparison.Ordinal);
    }

    private async Task<bool> CanResumeReviewResponseAsync(WorkSprintExecution run, WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage, WorkExecutionAttempt last, CancellationToken ct)
    {
        if (stage is not { Status: WorkStageExecutionStatus.Blocked, StageType: WorkOrchestrationStageType.AgentExecution,
                ItemExecution: { Status: WorkItemExecutionStatus.Blocked, WorkItem: { Status: WorkTaskStatus.Blocked,
                    ArchivedAt: null, WaitingOnOrganizationUserId: null } ticket } item } ||
            WorkOrchestrationService.ReadCompletedOutcome(stage) is not { } outcome || outcome.AttemptId != last.Id ||
            stage.LastError != outcome.Summary || item.BlockedReason != outcome.Summary || ticket.BlockReason != outcome.Summary ||
            ticket.OrganizationId != run.OrganizationId || ticket.BoardId != run.BoardId || ticket.SprintId != run.SprintId ||
            RetryAttemptCount(stage) >= policy.Stages.Single(s => s.Key == stage.StageKey).MaximumAttempts) return false;
        try
        {
            if (JsonSerializer.Deserialize<W.WorkItemDeliverySpecification>(ticket.DeliverySpecificationJson ?? "null", JsonOptions)
                    is not { DeliveryKind: "Code", DeliveryPlanId: not null } delivery ||
                await ReadReviewAssignmentAsync(run, item, stage, outcome, delivery, ct) is not { } prior ||
                !await db.WorkItemStageAssignments.AnyAsync(a => a.WorkItemId == ticket.Id && a.StageKey == stage.StageKey &&
                    a.AgentInstallationId == stage.AgentInstallationId && a.OrganizationUserId == stage.OrganizationUserId, ct) ||
                !await db.WorkSprints.AnyAsync(s => s.Id == run.SprintId && s.Status == WorkSprintStatus.Active, ct)) return false;
            var (plan, branch) = await WorkDeliveryTaskAuthorization.RequireAsync(db, ticket, ct);
            var publication = await IntegratedCandidateResubmission.CurrentPublicationAsync(db, ticket, ct);
            return plan.ScopeRevision == prior.ScopeRevision && branch != null && publication != null &&
                publication.Status != SourceControlPublicationStatus.Merged && publication.RepositoryId == delivery.RepositoryId &&
                branch.RepositoryId == publication.RepositoryId && branch.SourceBranch == publication.TargetBranch &&
                publication.TargetBranch == delivery.BaseBranch && await LastMergeCheckAsync(stage, ct) is { } check &&
                check.PublicationId == publication.Id && check.Source == publication.CommitSha;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            logger.LogWarning(ex, "Cannot renew review after a response failure for {Item}", ticket.Id);
            return false;
        }
    }
}
