using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    private const string CorrectionDirected = "stage.review.correction-directed";
    private sealed record CorrectionBinding(RecoveryProof Decision, Guid RelayId, Guid ReviewId, Guid AttemptId,
        long Revision, Guid AuthorId);

    // Older reviewers put both kinds of findings into findings, and only the
    // out-of-scope subset into ownerFindings. Don't infer scope from prose.
    private static bool HasCandidateCorrection(JsonElement output)
    {
        if (!output.TryGetProperty("findings", out var list) ||
            list.Deserialize<string[]>(JsonOptions) is not { Length: > 0 } findings ||
            output.GetProperty("ownerFindings").Deserialize<string[]>(JsonOptions) is not { Length: > 0 } owners ||
            findings.Any(string.IsNullOrWhiteSpace) || owners.Any(string.IsNullOrWhiteSpace)) return false;
        return !owners.Except(findings).Any() && findings.Except(owners).Any();
    }

    private async Task RouteReviewCorrectionAsync(WorkSprintExecution run, WorkOrchestrationPolicyRevision policy,
        WorkStageExecution review, W.WorkExecutionOutcomeV1 stop, RecoveryProof decision, Guid relay,
        DateTimeOffset now, CancellationToken ct)
    {
        var item = review.ItemExecution!;
        var ticket = item.WorkItem!;
        var key = $"{CorrectionDirected}:{review.Id:N}";
        if (TaskIntegrationRework.Transition(policy, review, "rejected") is not
                { ToStageKey: "specialist-execution" or "development", MaximumTraversals: not null } transition ||
            !WorkReworkPolicy.Evaluate(review, transition, "rejected", stop.Output).Allowed ||
            await db.WorkOrchestrationEvents.AnyAsync(e => e.OrganizationId == run.OrganizationId && e.IdempotencyKey == key, ct) ||
            await db.WorkItemStageAssignments.SingleOrDefaultAsync(a => a.WorkItemId == ticket.Id &&
                a.StageKey == transition.ToStageKey && a.OrganizationId == run.OrganizationId, ct) is not
                { AgentInstallationId: { } author, OrganizationUserId: { } user } ||
            author == review.AgentInstallationId || user == review.OrganizationUserId ||
            !await ProjectPipelines.GrantedAsync(db, author, run.OrganizationId, GitWorkspaceCapabilities.Publish, ct) ||
            JsonSerializer.Deserialize<AssignmentSnapshot[]>(run.AssignmentSnapshotJson, JsonOptions)?.Any(a =>
                a.WorkItemId == ticket.Id && a.StageKey == transition.ToStageKey && a.AgentInstallationId == author &&
                a.OrganizationUserId == user && a.PrincipalKind == WorkOrchestrationPrincipalKind.AgentInstallation) != true)
            return;

        // Use the existing rework edge and its traversal budget. The original blocked
        // review remains intact. Only a fresh review can accept the new candidate.
        var binding = new CorrectionBinding(decision, relay, review.Id, stop.AttemptId, ticket.AssignmentRevision, author);
        await WorkItemDiscussion.RecordSeparateFindingsAsync(db, run, review, review.Attempts.Single(a => a.Id == stop.AttemptId), stop, now, ct);
        ResumeBlockedStage(run, review, now);
        review.Status = WorkStageExecutionStatus.Completed;
        review.CompletedAt = now;
        review.RetryAt = null;
        await StartTransitionAsync(run, policy, review, transition, item.Traversal + 1, stop.Output.GetRawText(), now, ct);
        var next = WorkOrchestrationBoardState.CurrentStage(item);
        db.WorkOrchestrationEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = run.OrganizationId,
            BoardId = run.BoardId, SprintExecutionId = run.Id, ItemExecutionId = item.Id, StageExecutionId = next.Id,
            EventType = CorrectionDirected, IdempotencyKey = key, OccurredAt = now,
            DataJson = JsonSerializer.Serialize(binding, JsonOptions) });
    }

    private async Task<(bool Current, W.WorkExecutionEvidence? Evidence)> CorrectionDirectionAsync(
        WorkSprintExecution run, WorkStageExecution author, Guid project, W.WorkItemDeliverySpecification delivery, CancellationToken ct)
    {
        var record = await db.WorkOrchestrationEvents.AsNoTracking().SingleOrDefaultAsync(e =>
            e.OrganizationId == run.OrganizationId && e.SprintExecutionId == run.Id &&
            e.StageExecutionId == author.Id && e.EventType == CorrectionDirected, ct);
        if (record == null) return (true, null);
        var item = author.ItemExecution!;
        var ticket = item.WorkItem!;
        if (JsonSerializer.Deserialize<CorrectionBinding>(record.DataJson, JsonOptions) is not { } binding ||
            author.AgentInstallationId != binding.AuthorId || ticket.AssignmentRevision != binding.Revision + 1 ||
            item.Stages.SingleOrDefault(s => s.Id == binding.ReviewId && s.StageKey == "technical-review" &&
                s.Traversal + 1 == author.Traversal) is not { } review ||
            WorkOrchestrationService.ReadCompletedOutcome(review) is not { } stop || stop.AttemptId != binding.AttemptId ||
            !OwnerReview(stop) || !HasCandidateCorrection(stop.Output) ||
            await ReviewDirectionAsync(run, ticket, project, delivery, stop,
                review.Attempts.Single(a => a.Id == binding.AttemptId), ct, correctionRevision: binding.Revision) is not { } current ||
            current.Proof != binding.Decision || current.RelayId != binding.RelayId) return (false, null);
        var note = await db.WorkItemComments.AsNoTracking().SingleAsync(c => c.Id == binding.RelayId, ct);
        return (true, new("manager-direction", "Authorized correction on the reviewed candidate", note.Body));
    }
}
