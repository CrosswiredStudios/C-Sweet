using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    private sealed record ReviewDecisionData(string Contract, ReviewDecisionFacts? Facts);
    private sealed record ReviewDecisionFacts(Guid BoardId, Guid WorkItemId, Guid StageId, W.WorkExecutionOutcomeV1? LatestOutcome);
    private sealed record Direction(RecoveryProof Proof, W.WorkExecutionEvidence Evidence, Guid? RelayId = null);
    private sealed record DirectionScope(bool HistoryOnly);

    private static bool OwnerReview(W.WorkExecutionOutcomeV1 stop) =>
        stop.Diagnostics?.Contains(W.WorkExecutionDiagnostics.DecisionRequired) == true &&
        !stop.Diagnostics.Contains(W.WorkExecutionDiagnostics.AgentDefect) &&
        stop.Output.ValueKind == JsonValueKind.Object &&
        stop.Output.TryGetProperty("ownerFindings", out var owners) && owners is { ValueKind: JsonValueKind.Array } &&
        owners.GetArrayLength() > 0 && stop.Output.TryGetProperty("approved", out var approved) &&
        approved.ValueKind == JsonValueKind.False;

    private async Task<Direction?> ReviewDirectionProofAsync(WorkSprintExecution run, WorkTask ticket,
        W.WorkExecutionAssignment prior, W.WorkItemDeliverySpecification delivery, W.WorkExecutionOutcomeV1 stop,
        WorkExecutionAttempt last, CancellationToken ct)
    {
        if (prior.AgentInstallationId is not Guid reviewer ||
            !await ProjectPipelines.GrantedAsync(db, reviewer, run.OrganizationId, GitMergeCapabilities.Review, ct) ||
            prior.Evidence.Any(e => e.Kind == "manager-direction" && (e.ContentType != "application/json" ||
                JsonSerializer.Deserialize<DirectionScope>(e.Value, JsonOptions)?.HistoryOnly != true))) return null;
        return await ReviewDirectionAsync(run, ticket, prior.WorkstreamId, delivery, stop, last, ct);
    }

    private async Task<Direction?> ReviewDirectionAsync(WorkSprintExecution run, WorkTask ticket, Guid project,
        W.WorkItemDeliverySpecification delivery, W.WorkExecutionOutcomeV1 stop, WorkExecutionAttempt last, CancellationToken ct,
        bool historyOnly = false, long? correctionRevision = null)
    {
        if (last.CompletedAt is not { } completed ||
            stop.Output.Deserialize<ReviewOutput>(JsonOptions) is not { Criteria: { Length: > 0 } checks } report ||
            checks.Any(c => c == null || c.Satisfied == null) ||
            !checks.Select(c => c.CriterionText).SequenceEqual(delivery.AcceptanceCriteria) ||
            stop.Evidence is not [{ Kind: "commit" } source, { Kind: "target-commit" } target] ||
            source.Value != report.SourceCommitSha || target.Value != report.TargetCommitSha) return null;

        // A project-history reference is not a direction for this review. Match the decision
        // to the manager, supervisor, board, stage and the exact retained result it answered.
        var records = await (from decision in db.WorkstreamDecisions.AsNoTracking()
            join manager in db.CoreOrganizationUsers on decision.RequestedByOrganizationUserId equals manager.Id
            join supervisor in db.CoreOrganizationUsers on decision.DecidedByOrganizationUserId equals supervisor.Id
            where decision.OrganizationId == run.OrganizationId && decision.WorkstreamId == project &&
                decision.CreatedAt >= completed && decision.SupersededByDecisionId == null && decision.TypeDataJson != null &&
                manager.OrganizationId == run.OrganizationId && manager.IsActive && manager.ArchivedAt == null &&
                manager.AgentInstallationId != null && decision.RequestedByInstallationId == manager.AgentInstallationId &&
                manager.ReportsToOrganizationUserId == supervisor.Id && supervisor.OrganizationId == run.OrganizationId &&
                supervisor.IsActive && supervisor.ArchivedAt == null &&
                db.WorkBoards.Any(b => b.Id == run.BoardId && b.OrganizationId == run.OrganizationId &&
                    b.WorkstreamId == project && b.ArchivedAt == null && b.ManagerOrganizationUserId == manager.Id)
            orderby decision.CreatedAt descending, decision.Id
            select decision).Take(32).ToListAsync(ct);
        foreach (var decision in records)
        {
            if (JsonSerializer.Deserialize<ReviewDecisionData>(decision.TypeDataJson!, JsonOptions) is not
                    { Contract: RequirementDecisions.Contract, Facts: { LatestOutcome: { } observed } facts } ||
                facts.BoardId != run.BoardId || facts.WorkItemId != ticket.Id || facts.StageId != stop.StageExecutionId ||
                observed.StageExecutionId != stop.StageExecutionId || observed.AttemptId != stop.AttemptId) continue;
            if (decision.Status != W.DecisionStatuses.Decided || observed.OutcomeCode != stop.OutcomeCode ||
                observed.Disposition != stop.Disposition || observed.Summary != stop.Summary ||
                !JsonElement.DeepEquals(observed.Output, stop.Output) ||
                JsonSerializer.Deserialize<W.DecisionOption[]>(decision.OptionsJson, JsonOptions)?
                    .SingleOrDefault(o => o.Id == decision.SelectedOptionId) is not { } option) return null;

            // Legacy follow-through recorded the same decision ID on the review and
            // the separately owned work. Use only references for correlation. The reviewer
            // decides what the direction means and whether the separate finding is covered.
            var reference = decision.Id.ToString("D");
            var actions = await (from note in db.WorkItemComments.AsNoTracking()
                join task in db.CoreWorkTasks on note.WorkItemId equals task.Id
                where note.OrganizationId == run.OrganizationId && task.OrganizationId == run.OrganizationId &&
                    task.BoardId == run.BoardId && task.ArchivedAt == null &&
                    note.AuthorKind == GrantSubjectKind.AgentInstallation && note.AuthorSubjectId == decision.RequestedByInstallationId &&
                    note.CreatedAt >= decision.UpdatedAt && note.DeletedAt == null && note.Revision == 1 &&
                    note.IdempotencyKey.StartsWith("requirement-action:v1:") && note.Body.Contains(reference)
                orderby note.CreatedAt, note.Id
                select new { task.Id, task.Identifier, task.Status, task.SprintId, task.MergeCommitSha, note.Kind, NoteId = note.Id, note.Body })
                .Take(10).ToListAsync(ct);
            if (!actions.Any(a => a.Id == ticket.Id)) return null;
            // Both relay kinds carry the manager's direction for the reviewed candidate.
            // Only the independent in-scope finding opens rework. Acceptance stays gated.
            var relay = actions is [{ Kind: "decision-relay" or "management-direction" } action] && !historyOnly &&
                report.VerificationRequest == null && HasCandidateCorrection(stop.Output) ? action.NoteId : (Guid?)null;
            if (relay == null && !actions.Any(a => a.Id != ticket.Id))
            {
                // The manager may create a new backlog item instead of commenting
                // on an existing sibling. Require both links and the creation receipt.
                var origin = ticket.Id.ToString("D");
                var candidates = await db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == run.OrganizationId &&
                    t.BoardId == run.BoardId && t.Id != ticket.Id && t.ArchivedAt == null && t.SprintId == null &&
                    t.AccountableOrganizationUserId != null && t.CreatedAt >= decision.UpdatedAt &&
                    t.Description != null && t.Description.Contains(reference) && t.Description.Contains(origin) &&
                    db.WorkItemActivities.Any(a => a.OrganizationId == run.OrganizationId && a.BoardId == run.BoardId &&
                        a.WorkItemId == t.Id && a.EventType == "item.created" && a.ActorKind == GrantSubjectKind.AgentInstallation &&
                        a.ActorSubjectId == decision.RequestedByInstallationId && a.OccurredAt >= decision.UpdatedAt))
                    .OrderBy(t => t.Id).Select(t => new { t.Id, t.Identifier, t.Status, t.SprintId, t.MergeCommitSha })
                    .Take(10).ToListAsync(ct);
                var notes = actions.ToArray();
                foreach (var related in candidates)
                {
                    var link = related.Id.ToString("D");
                    var note = notes.FirstOrDefault(c => c.Body.Contains(link, StringComparison.OrdinalIgnoreCase));
                    if (note != null) actions.Add(new { related.Id, related.Identifier, related.Status, related.SprintId,
                        related.MergeCommitSha, note.Kind, note.NoteId, note.Body });
                }
                if (!actions.Any(a => a.Id != ticket.Id)) return null;
            }

            // A sequencing instruction is a wait. Require the sibling's actual completed
            // integration on this plan before reassessing any unresolved in-scope check.
            var dependencies = actions.Where(a => a.Id != ticket.Id && a.Kind == "sequencing").ToArray();
            // Ownership resolves only the separate finding. A mixed verdict still needs
            // independent reassessment of each outstanding observation on this candidate.
            var unresolved = checks.Where(c => c.Satisfied == false).ToArray();
            if (dependencies.Length == 0 && unresolved.Any(c => string.IsNullOrWhiteSpace(c.Evidence))) return null;
            foreach (var dependency in dependencies)
            {
                if (dependency.SprintId != run.SprintId || dependency.Status != WorkTaskStatus.Completed ||
                    dependency.MergeCommitSha is not { Length: 40 } integrated ||
                    !await db.WorkTaskIntegrationReceipts.AnyAsync(r => r.OrganizationId == run.OrganizationId &&
                        r.PlanId == delivery.DeliveryPlanId && r.RepositoryId == delivery.RepositoryId &&
                        r.WorkItemId == dependency.Id && r.Status == "Completed" && r.CandidateCommitSha == integrated, ct))
                    return null;
            }
            if (!historyOnly && (await IntegratedCandidateResubmission.CurrentPublicationAsync(db, ticket, ct,
                    relay.HasValue ? correctionRevision ?? ticket.AssignmentRevision : null) is not { } publication ||
                publication.CommitSha != report.SourceCommitSha || publication.Status == SourceControlPublicationStatus.Merged ||
                publication.RepositoryId != delivery.RepositoryId || publication.TargetBranch != delivery.BaseBranch)) return null;
            var evidence = new W.WorkExecutionEvidence("manager-direction",
                historyOnly ? "Separate ownership recorded on an earlier candidate" : "Recorded decision for this review",
                JsonSerializer.Serialize(new { decision.Id, decision.Revision, decision.Summary, selected = option,
                    decision.Rationale, stop.AttemptId, report.SourceCommitSha, report.TargetCommitSha,
                    relatedWork = actions.Where(a => a.Id != ticket.Id).Select(a =>
                        new { a.Id, a.Identifier, a.Status, a.SprintId, a.MergeCommitSha, a.Kind }), unresolved, historyOnly,
                    scope = "Determine whether the separate assignment still covers this finding. Reassess all in-scope observations on the current source and target. No prior verdict or waiver carries forward." },
                    JsonOptions), "application/json");
            return new(new(decision.Id, decision.Revision, report.SourceCommitSha), evidence, relay);
        }
        return null;
    }

    // Rework (including conflict resolution) creates a new publication. Prior routing
    // is context for an independently scheduled review, never a grant to resume one.
    private async Task<W.WorkExecutionEvidence?> EarlierRoutingAsync(WorkSprintExecution run, WorkStageExecution stage,
        WorkDeliveryPlan plan, W.WorkItemDeliverySpecification delivery, CancellationToken ct)
    {
        var item = stage.ItemExecution!;
        if (stage.Traversal == 0) return null;
        var record = await db.WorkOrchestrationEvents.AsNoTracking()
            .Where(e => e.SprintExecutionId == run.Id && e.ItemExecutionId == item.Id &&
                e.StageExecutionId != stage.Id && e.EventType == DirectionRecovery)
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id).FirstOrDefaultAsync(ct);
        if (record == null || item.Stages.SingleOrDefault(s => s.Id == record.StageExecutionId &&
                s.StageKey == stage.StageKey && s.Traversal < stage.Traversal) is not { } earlier ||
            earlier.Attempts.SingleOrDefault(a => a.Id == record.AttemptId) is not
                { Status: WorkExecutionAttemptStatus.Completed, ResultJson: { } json } last) return null;
        try
        {
            if (JsonSerializer.Deserialize<W.WorkExecutionOutcomeV1>(json, JsonOptions) is not
                    { Disposition: W.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked" } stop ||
                stop.StageExecutionId != earlier.Id || stop.AttemptId != last.Id || !OwnerReview(stop) ||
                await ReadReviewAssignmentAsync(run, item, earlier, stop, delivery, ct, historyOnly: true) is not { } prior ||
                prior.WorkstreamId != plan.WorkstreamId || prior.ScopeRevision != plan.ScopeRevision) return null;
            var direction = await ReviewDirectionAsync(run, item.WorkItem!, plan.WorkstreamId, delivery, stop, last, ct, historyOnly: true);
            return direction != null && direction.Proof == JsonSerializer.Deserialize<RecoveryProof>(record.DataJson, JsonOptions)
                ? direction.Evidence : null;
        }
        catch (Exception ex) when (ex is JsonException or System.Security.Cryptography.CryptographicException)
        {
            logger.LogWarning(ex, "Cannot verify earlier review ownership for {Stage}", stage.Id);
            return null;
        }
    }

    private async Task<(bool Current, W.WorkExecutionEvidence? Evidence)> PendingDirectionAsync(
        WorkSprintExecution run, WorkStageExecution stage, Guid project, W.WorkItemDeliverySpecification delivery, CancellationToken ct)
    {
        if (stage.LastOutcomeCode != "repository-busy" &&
            (WorkOrchestrationService.ReadCompletedOutcome(stage) is not { } latest ||
             !OwnerReview(latest) && !ReviewProcessingStop(latest))) return (true, null);
        // A failed read can be the newest attempt. The decision still answers the
        // original owner finding. Revalidate that exact result instead of losing it.
        var record = await db.WorkOrchestrationEvents.AsNoTracking().SingleOrDefaultAsync(e => e.SprintExecutionId == run.Id &&
            e.StageExecutionId == stage.Id && e.EventType == DirectionRecovery, ct);
        if (record == null) return (true, null);
        if (stage.Attempts.SingleOrDefault(a => a.Id == record.AttemptId) is not
                { Status: WorkExecutionAttemptStatus.Completed, ResultJson: { } json } original ||
            JsonSerializer.Deserialize<W.WorkExecutionOutcomeV1>(json, JsonOptions) is not { } stop ||
            stop.AttemptId != original.Id || stop.StageExecutionId != stage.Id || !OwnerReview(stop)) return (false, null);
        var direction = await ReviewDirectionAsync(run, stage.ItemExecution!.WorkItem!, project, delivery, stop, original, ct);
        return direction != null && direction.Proof == JsonSerializer.Deserialize<RecoveryProof>(record.DataJson, JsonOptions)
            ? (true, direction.Evidence) : (false, null);
    }
}
