using System.Text.Json;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkDeliveryService
{
    private const string ReviewCriteriaReturned = "stage.criteria.returned";
    private sealed record ReturnedChecks(Guid Manager, string Reason, IReadOnlyList<ReturnedCheck> Checks);
    private sealed record ReturnedCheck(Guid IssueId, long Revision, string Criterion, WorkApprovedSource Source);

    // ControlAsync owns the serializable transaction, actor-bound receipt and delivery outbox.
    private async Task<WorkSprintExecution> ReturnReviewCriteriaAsync(WorkDeliveryPlan plan, OrganizationUser manager,
        ControlWorkDeliveryPlanRequest request, CancellationToken ct)
    {
        if (request.ReturnCriteria is not { Owners.Count: > 0 and <= 100 } edit ||
            request.PlanningChanges != null || request.PreservedInputs != null || request.PreservedTaskAssignments != null ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 2000 ||
            edit.Owners.Any(o => o is null) || edit.Owners.DistinctBy(o => o.CriterionIndex).Count() != edit.Owners.Count ||
            edit.Owners.DistinctBy(o => o.IssueId).Count() != edit.Owners.Count)
            throw new ArgumentException("Identify each misplaced check and its open issue once. Explain the ownership correction.");
        var org = plan.OrganizationId;
        var scopes = Scopes(plan).ToArray();
        var scope = scopes.SingleOrDefault(s => s.ChildDeliveryDigests.ContainsKey(edit.ItemId))
            ?? throw new InvalidOperationException("The task is outside the pinned delivery inputs.");
        var board = await db.WorkBoards.SingleAsync(b => b.Id == scope.BoardId && b.OrganizationId == org, ct);
        if (board.ManagerOrganizationUserId != manager.Id || board.WorkstreamId != plan.WorkstreamId || board.ArchivedAt != null)
            throw new UnauthorizedAccessException("The current board and delivery manager must own this correction.");
        await AuthorizeProjectAsync(org, manager.Id, plan.WorkstreamId, WorkDeliveryCapabilities.Configure, ct);
        await AuthorizeBoardAsync(org, manager.Id, board.Id, WorkItemActions.RevisePlanning, ct);
        await AuthorizeBoardAsync(org, manager.Id, board.Id, WorkOrchestrationActions.Retry, ct);
        var aggregates = plan.Executions.Where(e => e.ScopeRevision == plan.ScopeRevision).ToArray();
        if (aggregates.Length != scopes.Length || aggregates.Any(e => e.Status != "WaitingForChildren" ||
            e.CandidateJson != null || e.Stages.Count != 0 || e.Promotions.Count != 0) || plan.Findings.Any(f => f.Status == "Open"))
            throw new InvalidOperationException("Correct document ownership before aggregate work begins.");
        await ValidateCurrentScopeAsync(plan, ct);
        var ticket = await db.CoreWorkTasks.Include(t => t.StageAssignments).Include(t => t.Approvals)
            .SingleAsync(t => t.Id == edit.ItemId && t.OrganizationId == org && t.BoardId == board.Id, ct);
        if (ticket.Status != WorkTaskStatus.Blocked || ticket.ArchivedAt != null || ticket.Revision != edit.ItemRevision ||
            ticket.PlanningRevision != edit.PlanningRevision || scope.ChildPlanningRevisions.GetValueOrDefault(ticket.Id) != edit.PlanningRevision ||
            ticket.Approvals.Count != 0 || ticket.PlanningSpecificationJson is null || ticket.DeliverySpecificationJson is null)
            throw new DbUpdateConcurrencyException("The blocked task changed or requires separate approval.");
        var planning = Decode<WorkItemPlanningSpecification>(ticket.PlanningSpecificationJson);
        var delivery = Decode<WorkItemDeliverySpecification>(ticket.DeliverySpecificationJson);
        if (delivery.DeliveryKind != "Artifact" || planning.DeliveryKind != "Artifact" || delivery.DeliveryPlanId != plan.Id ||
            delivery.RepositoryId != Guid.Empty || !string.IsNullOrEmpty(delivery.BaseBranch) ||
            planning.Verifications is { Count: > 0 } || !planning.AcceptanceCriteria.SequenceEqual(delivery.AcceptanceCriteria) ||
            !planning.Requirements.SequenceEqual(delivery.Requirements) || !(planning.Constraints ?? []).SequenceEqual(delivery.Constraints ?? []))
            throw new InvalidOperationException("Only matching document planning and delivery can be corrected here.");
        var item = await db.WorkItemExecutions.Include(i => i.SprintExecution).Include(i => i.Stages).ThenInclude(s => s.Attempts)
            .SingleAsync(i => i.WorkItemId == ticket.Id && i.SprintExecution!.OrganizationId == org &&
                i.SprintExecution.BoardId == board.Id && i.SprintExecution.SprintId == ticket.SprintId &&
                i.SprintExecution.Status == WorkSprintExecutionStatus.Active, ct);
        var run = item.SprintExecution!;
        var stage = WorkOrchestrationBoardState.CurrentStage(item);
        if (item.Status != WorkItemExecutionStatus.Blocked || stage.Id != edit.StageId || stage.StageKey != "quality" ||
            stage.Status != WorkStageExecutionStatus.Blocked || stage.AgentInstallationId is null ||
            !ticket.StageAssignments.Any(a => a.StageKey == stage.StageKey && a.AgentInstallationId == stage.AgentInstallationId &&
                a.OrganizationUserId == stage.OrganizationUserId) ||
            item.Stages.SelectMany(s => s.Attempts).Any(a => a.Status is WorkExecutionAttemptStatus.Pending or WorkExecutionAttemptStatus.Running) ||
            WorkReworkPolicy.CompletedOutcome(stage) is not { OutcomeCode: "changes_requested" or "failed" } verdict ||
            verdict.AttemptId != edit.AttemptId ||
            !await db.WorkOrchestrationEvents.AnyAsync(e => e.OrganizationId == org && e.StageExecutionId == stage.Id &&
                e.EventType == "stage.rework.stalled", ct))
            throw new InvalidOperationException("A current stalled document verdict is required.");
        var review = verdict.Output.Deserialize<WorkArtifactQualityResult>(Json);
        var author = item.Stages.SingleOrDefault(s => s.Traversal == item.Traversal &&
            s.StageKey is "specialist-execution" or "development" && s.Status == WorkStageExecutionStatus.Completed);
        if (author is null || author.OrganizationUserId == stage.OrganizationUserId || author.AgentInstallationId == stage.AgentInstallationId ||
            WorkReworkPolicy.CompletedOutcome(author) is not { OutcomeCode: "completed" or "artifact-delivered" } submitted ||
            !TryDocument(submitted.Output, out var documentId, out var revisionId, out var sha) ||
            review is not { Passed: false } || review.ArtifactId != documentId || review.RevisionId != revisionId || review.Sha256 != sha ||
            !await db.ArtifactRevisions.AnyAsync(r => r.OrganizationId == org && r.Id == revisionId && r.ArtifactId == documentId &&
                r.ContentSha256 == sha && r.Status == ArtifactRevisionStatus.Submitted &&
                r.CreatedByOrganizationUserId == author.OrganizationUserId && r.CreatedByAgentInstallationId == author.AgentInstallationId &&
                r.Artifact!.OriginWorkItemId == ticket.Id && r.Artifact.SubmittedRevisionId == r.Id &&
                r.Artifact.LatestRevisionId == r.Id && r.Artifact.ArchivedAt == null, ct))
            throw new InvalidOperationException("The reviewed document must still be the current submission.");
        var criteria = planning.AcceptanceCriteria;
        ValidateCriteria(criteria, review.Passed, review.Summary, review.Criteria, review.Findings);
        var results = review.Criteria.ToDictionary(x => x.Criterion, x => x.Satisfied, StringComparer.Ordinal);
        if (criteria.Count <= edit.Owners.Count || !results.Keys.ToHashSet().SetEquals(criteria) || results.Count != criteria.Count ||
            edit.Owners.Any(o => o.CriterionIndex < 0 || o.CriterionIndex >= criteria.Count || results[criteria[o.CriterionIndex]]))
            throw new ArgumentException("Only individual failed criteria may move. Retain the ticket's own checks.");
        var issues = new WorkIssueService(db, authorization, clock);
        var returned = new List<ReturnedCheck>();
        foreach (var owner in edit.Owners)
        {
            var issue = await db.WorkIssueCases.SingleOrDefaultAsync(x => x.OrganizationId == org && x.BoardId == board.Id &&
                x.WorkstreamId == plan.WorkstreamId && x.Id == owner.IssueId, ct);
            var criterion = criteria[owner.CriterionIndex];
            if (issue is not { Status: "Open", Phase: "AwaitingEvidence" } || issue.Revision != owner.IssueRevision ||
                issue.AccountableEmployeeId != manager.Id ||
                !CSweet.Agent.SDK.WorkObligation.Matches(Decode<WorkIssueLink[]>(issue.LinksJson), ticket.Id, criterion, issue.Detail))
                throw new InvalidOperationException("Keep each exact obligation on a linked open issue owned by the manager.");
            var source = Decode<WorkApprovedSource>(issue.SourceJson);
            if (planning.ArtifactPackageDigest?.Members.Any(m => m.ArtifactId == source.DocumentId &&
                m.AcceptedRevisionId == source.RevisionId && m.Sha256 == source.Digest) != true ||
                !await issues.CanReadSourceAsync(org, manager.Id, source, ct))
                throw new UnauthorizedAccessException("The issue must share the authorized ticket basis.");
            await issues.RequireSourceAsync(org, board, source, ct);
            returned.Add(new(issue.Id, issue.Revision, criterion, source));
        }

        // One review consumes one attempt. Never resubmit a partially corrected set of the same
        // manager's exact, open planning obligations. Unlinked author defects stay on the document.
        var open = await db.WorkIssueCases.AsNoTracking().Where(x => x.OrganizationId == org &&
            x.BoardId == board.Id && x.WorkstreamId == plan.WorkstreamId && x.AccountableEmployeeId == manager.Id &&
            x.Status == "Open" && x.Phase == "AwaitingEvidence")
            .Select(x => new { x.Id, x.Revision, x.SourceJson, x.LinksJson, x.Detail, x.ObligationKey }).ToListAsync(ct);
        var linked = new List<ReviewCriterionOwner>();
        foreach (var issue in open.Where(x => CSweet.Agent.SDK.WorkObligation.IsPlanningFollowUp(x.ObligationKey)))
        {
            var source = Decode<WorkApprovedSource>(issue.SourceJson);
            if (planning.ArtifactPackageDigest?.Members.Any(m => m.ArtifactId == source.DocumentId &&
                m.AcceptedRevisionId == source.RevisionId && m.Sha256 == source.Digest) != true) continue;
            var links = Decode<WorkIssueLink[]>(issue.LinksJson);
            for (var index = 0; index < criteria.Count; index++)
                if (!results[criteria[index]] && CSweet.Agent.SDK.WorkObligation.Matches(links, ticket.Id, criteria[index], issue.Detail))
                    linked.Add(new(index, issue.Id, issue.Revision));
        }
        if (!CSweet.Agent.SDK.WorkObligation.IsCompleteCorrection(edit.Owners, linked))
            throw new ArgumentException("Return the complete set of failed checks with unique, separately owned planning evidence or leave the review paused.");

        var policy = await db.WorkOrchestrationPolicyRevisions.Include(p => p.Stages).Include(p => p.Transitions)
            .SingleAsync(p => p.Id == run.PolicyRevisionId, ct);
        if (stage.Attempts.Count >= policy.Stages.Single(s => s.Key == WorkOrchestrator.PolicyKey(stage)).MaximumAttempts)
            throw new InvalidOperationException("The current review has exhausted its retry budget.");
        var remaining = criteria.Except(returned.Select(x => x.Criterion), StringComparer.Ordinal).ToArray();
        var now = clock.GetUtcNow();
        // Source annotations can repeat an approved criterion. Preserve them verbatim and
        // identify its current owner anywhere the reviewer reads the original obligation.
        var constraints = (planning.Constraints ?? []).Concat(returned.Select(c =>
            $"Evidence for the following obligation is owed on issue {c.IssueId:D} outside this document review. " +
            $"Retain any requirement to record it as pending here. Obligation: {c.Criterion}")).ToArray();
        ticket.PlanningSpecificationJson = Encode(planning with { AcceptanceCriteria = remaining, Constraints = constraints });
        ticket.DeliverySpecificationJson = Encode(delivery with { AcceptanceCriteria = remaining, Constraints = constraints });
        ticket.PlanningRevision++;
        ticket.AssignmentRevision++;
        var pins = scope.ChildPlanningRevisions.ToDictionary();
        pins[ticket.Id] = ticket.PlanningRevision;
        var digests = scope.ChildDeliveryDigests.ToDictionary();
        digests[ticket.Id] = TaskDeliveryDigest(ticket, ticket.StageAssignments.ToArray());
        scopes[Array.IndexOf(scopes, scope)] = scope with {
            ChildPlanningRevisions = pins, ChildDeliveryDigests = digests,
            ChildInputs = scope.ChildInputs?.Select(i => i.ItemId == ticket.Id ?
                i with { DeliverySpecificationJson = ticket.DeliverySpecificationJson } : i).ToArray()
        };
        plan.ScopesJson = Encode(scopes);
        plan.ScopeRevision++;
        foreach (var aggregate in aggregates) { aggregate.ScopeRevision = plan.ScopeRevision; aggregate.Revision++; aggregate.UpdatedAt = now; }
        // Keep the completed attempt, author submission and assignment. Only the reviewer gets a new attempt.
        stage.Status = WorkStageExecutionStatus.Pending;
        stage.LastError = stage.LastOutcomeCode = stage.LastSummary = null;
        stage.RetryAt = stage.UpdatedAt = now;
        item.Status = WorkItemExecutionStatus.Pending;
        item.BlockedReason = null;
        item.UpdatedAt = run.UpdatedAt = now;
        run.Revision++;
        ticket.ClaimEventId = ticket.WaitingOnOrganizationUserId = null;
        ticket.ClaimExpiresAt = ticket.NextReviewAt = null;
        ticket.WaitingDependencyJson = ticket.WaitingReason = null;
        WorkOrchestrationBoardState.SynchronizeAgentCard(policy, stage, now);
        db.WorkOrchestrationEvents.Add(new() {
            Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id, SprintExecutionId = run.Id,
            ItemExecutionId = item.Id, StageExecutionId = stage.Id, AttemptId = edit.AttemptId,
            EventType = ReviewCriteriaReturned, IdempotencyKey = $"returned:{edit.AttemptId:N}", OccurredAt = now,
            DataJson = Encode(new ReturnedChecks(manager.Id, request.Reason, returned))
        });
        return run;
    }

    private static async Task RequireReturnedCriteriaAsync(CSweetDbContext db, Guid org, Guid project, CancellationToken ct)
    {
        var records = await db.WorkOrchestrationEvents.AsNoTracking().Where(e => e.OrganizationId == org &&
            e.EventType == ReviewCriteriaReturned && db.WorkBoards.Any(b => b.Id == e.BoardId && b.WorkstreamId == project &&
                b.OrganizationId == org)).Select(e => e.DataJson).ToListAsync(ct);
        if (records.Count == 0) return;
        var checks = records.SelectMany(r => Decode<ReturnedChecks>(r).Checks).ToArray();
        var ids = checks.Select(c => c.IssueId).Distinct().ToArray();
        var issues = db.WorkIssueCases.AsNoTracking().Where(i => i.OrganizationId == org && i.WorkstreamId == project);
        // A reopened issue gets a fresh identity and revision counter. Follow its original
        // board and obligation through every episode so an old resolution cannot release the gate.
        var episodes = await issues.Where(i => issues.Any(first => ids.Contains(first.Id) &&
            first.BoardId == i.BoardId && first.ObligationKey == i.ObligationKey)).ToListAsync(ct);
        var latest = episodes.GroupBy(i => (i.BoardId, i.ObligationKey)).SelectMany(group => {
            var current = group.MaxBy(i => i.Episode)!;
            return group.Select(i => (i.Id, Latest: current));
        }).ToDictionary(x => x.Id, x => x.Latest);
        foreach (var check in checks)
        {
            if (!latest.TryGetValue(check.IssueId, out var issue) || issue.Status != "Resolved" ||
                (issue.Id == check.IssueId && issue.Revision <= check.Revision) ||
                string.IsNullOrWhiteSpace(issue.ResolutionEvidence) ||
                !issue.Detail.Contains(check.Criterion, StringComparison.Ordinal) || Decode<WorkApprovedSource>(issue.SourceJson) != check.Source)
                throw new InvalidOperationException("Resolve the returned review obligation with evidence before project completion.");
        }
    }
}
