using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using WorkItemActions = CSweet.Contracts.WorkManagement.WorkItemActions;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkDeliveryService
{
    // The release manager interprets the decision. It can only withdraw a redundant repair
    // and request a new check. No product finding, acceptance or publication can be waived.
    private async Task RetireUnchangedRestoreAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution,
        OrganizationUser manager, RecoverWorkDeliveryRequest request, CancellationToken ct)
    {
        var resolution = request.Resolutions.Single();
        var org = plan.OrganizationId;
        if (request.ExpectedRevision != execution.Revision || execution.AcceptanceJson != null ||
            execution.BlockedReason != FailedManagedFetch || string.IsNullOrWhiteSpace(request.Reason) ||
            resolution.RemediationTaskIds is not [var repairId] ||
            resolution.Evidence.Split(':') is not ["decision", var id, var revision] ||
            !Guid.TryParseExact(id, "D", out var decisionId) || !long.TryParse(revision, out var decisionRevision) ||
            Corrections(plan).Where(c => c.Status != "Completed").ToArray() is not
                [{ Status: "Assigned", FollowUpPlanId: Guid nextId, RemediationTaskIds: [var boundId], FindingIds: [var findingId] } link] ||
            link.OwnerOrganizationUserId != manager.Id || link.ExecutionId != execution.Id || link.BoardId != execution.BoardId ||
            boundId != repairId || findingId != resolution.FindingId || link.CandidateDigest != Candidate(execution)?.Digest ||
            plan.Findings.Where(f => f.Status == "Open").ToArray() is not [var finding] || finding.Id != findingId ||
            !await IsInterruptedManagedRestoreAsync(plan, execution, ct))
            throw new InvalidOperationException("Recovery requires the current failed package transfer and its sole assigned repair.");

        await AuthorizeProjectAsync(org, manager.Id, plan.WorkstreamId, WorkDeliveryCapabilities.Correct, ct);
        await AuthorizeBoardAsync(org, manager.Id, link.BoardId, WorkItemActions.Cancel, ct);
        var next = await GetAuthorizedAsync(org, manager.Id, nextId, WorkDeliveryCapabilities.Control, ct);
        var scopes = Scopes(next);
        var reviews = scopes.Select(s => s.TicketWorkflow!.TicketId).ToHashSet();
        var retiring = reviews.Append(repairId).ToArray();
        var otherPlans = await db.WorkDeliveryPlans.AsNoTracking().Where(p => p.OrganizationId == org &&
            p.WorkstreamId == plan.WorkstreamId && p.Id != next.Id && p.Status != "Cancelled" && p.Status != "Completed")
            .Select(p => p.ScopesJson).ToListAsync(ct);
        if (next.WorkstreamId != plan.WorkstreamId || next.ManagerOrganizationUserId != manager.Id ||
            next.Status != "Active" || next.Findings.Count != 0 || Corrections(next).Count != 0 ||
            scopes.Count == 0 || scopes.Any(s => s.BoardId != link.BoardId) ||
            !scopes.Any(s => s.ChildIds.Contains(repairId)) ||
            scopes.SelectMany(s => s.ChildIds).Except(Scopes(plan).SelectMany(s => s.ChildIds))
                .Any(i => !retiring.Contains(i)) ||
            otherPlans.SelectMany(json => Decode<WorkDeliveryScopeSnapshot[]>(json)).Any(s =>
                s.TicketWorkflow != null && retiring.Contains(s.TicketWorkflow.TicketId) ||
                s.ChildIds.Concat(s.PredecessorItemIds).Any(retiring.Contains)) ||
            next.Executions.Count != scopes.Count || next.Executions.Any(e => e.Status != "WaitingForChildren" ||
                e.Stages.Count != 0 || e.CandidateJson != null || e.Promotions.Count != 0) ||
            await db.WorkItemDependencies.AnyAsync(d => retiring.Contains(d.DependsOnWorkItemId) && !retiring.Contains(d.WorkItemId), ct) ||
            await db.CoreWorkTasks.AnyAsync(t => t.ParentWorkTaskId.HasValue && retiring.Contains(t.ParentWorkTaskId.Value) &&
                !retiring.Contains(t.Id) && t.ArchivedAt == null, ct) ||
            await db.WorkItemApprovals.AnyAsync(a => retiring.Contains(a.WorkItemId), ct) ||
            await db.WorkTaskIntegrationReceipts.AnyAsync(r => r.WorkItemId == repairId, ct) ||
            await (from w in db.SourceControlWorkspaces join p in db.SourceControlPublications on w.Id equals p.WorkspaceId
                   where w.WorkItemId == repairId select p.Id).AnyAsync(ct))
            throw new InvalidOperationException("Preserve changed, shared, published or independently reviewed corrective work.");

        var tickets = await db.CoreWorkTasks.Where(t => t.OrganizationId == org && t.BoardId == link.BoardId &&
            retiring.Contains(t.Id) && t.ArchivedAt == null).ToListAsync(ct);
        var repair = tickets.Single(t => t.Id == repairId);
        if (tickets.Count != retiring.Length || tickets.Any(t => t.Id != repairId && (t.IsExecutable || t.Status != WorkTaskStatus.Backlog)) ||
            !repair.IsExecutable || repair.Status != WorkTaskStatus.Blocked || repair.SprintId is not Guid sprintId ||
            repair.MergeCommitSha != null || Decode<WorkItemDeliverySpecification>(repair.DeliverySpecificationJson!).DeliveryPlanId != next.Id)
            throw new InvalidOperationException("The corrective tickets changed.");

        var run = await db.WorkItemExecutions.Include(i => i.SprintExecution).Include(i => i.Stages).ThenInclude(s => s.Attempts)
            .SingleAsync(i => i.WorkItemId == repairId && i.SprintExecution!.SprintId == sprintId &&
                i.SprintExecution.OrganizationId == org && i.SprintExecution.BoardId == link.BoardId &&
                i.SprintExecution.Status == WorkSprintExecutionStatus.Active, ct);
        var stage = WorkOrchestrationBoardState.CurrentStage(run);
        var sprint = await db.WorkSprints.SingleAsync(s => s.Id == sprintId && s.OrganizationId == org &&
            s.BoardId == link.BoardId && s.Status == WorkSprintStatus.Active, ct);
        var attempt = stage.Attempts.MaxBy(a => a.Attempt);
        var decision = await db.WorkstreamDecisions.SingleOrDefaultAsync(d => d.Id == decisionId && d.Revision == decisionRevision &&
            d.OrganizationId == org && d.WorkstreamId == plan.WorkstreamId && d.RequestedByOrganizationUserId == manager.Id &&
            d.DecidedByOrganizationUserId != null && d.SelectedOptionId != null && d.Status == "Decided" &&
            d.SupersededByDecisionId == null, ct);
        if (run.Status != WorkItemExecutionStatus.Blocked || stage.Status != WorkStageExecutionStatus.Blocked ||
            run.Stages.SelectMany(s => s.Attempts).Any(a => a.Status is WorkExecutionAttemptStatus.Pending or WorkExecutionAttemptStatus.Running) ||
            attempt is not { Status: WorkExecutionAttemptStatus.Completed, ResultJson: { } result } ||
            Decode<WorkExecutionOutcomeV1>(result) is not { Disposition: WorkExecutionDispositions.Blocked } outcome ||
            outcome.StageExecutionId != stage.Id || outcome.AttemptId != attempt.Id ||
            outcome.Diagnostics?.Contains(WorkExecutionDiagnostics.DecisionRequired) != true ||
            decision?.TypeDataJson is not { } data || !Decode<JsonElement>(data).TryGetProperty("facts", out var facts) ||
            facts.Deserialize<StoppedRepairFacts>(Json) is not { } target || target.BoardId != link.BoardId ||
            target.WorkItemId != repair.Id || target.StageId != stage.Id || target.LatestOutcome?.AttemptId != attempt.Id)
            throw new InvalidOperationException("The current management decision must cover this exact blocked repair attempt.");

        await ValidateCurrentScopeAsync(plan, ct);
        await ValidateCurrentScopeAsync(next, ct);
        var column = await db.WorkBoardColumns.Where(c => c.BoardId == link.BoardId &&
            (c.Category == WorkBoardColumnCategory.Cancelled || c.Category == WorkBoardColumnCategory.Done))
            .OrderByDescending(c => c.Category == WorkBoardColumnCategory.Cancelled).Select(c => c.Id).FirstAsync(ct);
        var now = clock.GetUtcNow();
        var reason = $"Decision {decisionId:D} revision {decisionRevision} retired the unchanged repair. Release validation must run again.";
        await RetryStoppedValidationAsync(plan, execution, manager, reason, ct);
        db.WorkItemComments.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, WorkItemId = repair.Id,
            AuthorKind = GrantSubjectKind.AutomationIdentity, AuthorSubjectId = execution.Id, AuthorDisplayName = "Delivery orchestration",
            Kind = "delivery-remediation", ArtifactDigest = link.CandidateDigest, IdempotencyKey = $"repair-retired:{link.Id:N}",
            Body = reason, CreatedAt = now });
        foreach (var ticket in tickets)
        {
            ticket.Status = WorkTaskStatus.Cancelled;
            ticket.BoardColumnId = column;
            ticket.BlockReason = ticket.WaitingReason = null;
            ticket.ResultSummary = reason;
            ticket.Revision++;
            ticket.UpdatedAt = now;
            db.WorkItemActivities.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, BoardId = link.BoardId,
                WorkItemId = ticket.Id, Action = WorkItemActions.Cancel, EventType = "work.item.cancelled",
                ActorKind = GrantSubjectKind.OrganizationUser, ActorSubjectId = manager.Id, ActorDisplayName = manager.DisplayName,
                OccurredAt = now, DataJson = Encode(new { decisionId, decisionRevision, link.Id, attemptId = attempt.Id }) });
        }
        stage.Status = WorkStageExecutionStatus.Cancelled;
        stage.CompletedAt = stage.UpdatedAt = now;
        stage.RetryAt = null;
        run.Status = WorkItemExecutionStatus.Cancelled;
        run.CompletedAt = run.UpdatedAt = now;
        run.BlockedReason = null;
        run.SprintExecution!.Revision++;
        run.SprintExecution.UpdatedAt = now;
        sprint.Revision++;
        sprint.UpdatedAt = now;
        await WorkOrchestrationBoardState.QueueSprintChangedAsync(db, sprint, "correction.retired", now, ct);
        // The sprint orchestrator closes only when all items and remaining acceptance gates allow it.
        foreach (var review in next.Executions)
        {
            review.Status = "Cancelled";
            review.UpdatedAt = now;
            review.Revision++;
        }
        next.Status = "Cancelled";
        next.Revision++;
        next.UpdatedAt = now;
        await RevokeTaskArtifactGrantsAsync(next, ct);
        Queue(next, "correction.retired");

        plan.CorrectionsJson = Encode(Corrections(plan).Select(c => c.Id == link.Id
            ? c with { Status = "Completed", Revision = c.Revision + 1, WaitingReason = reason } : c));
        plan.Status = "Active";
        await SynchronizeTicketAsync(plan, execution, ct);
        plan.UpdatedAt = now;
        plan.Revision++;
        Queue(plan, "recovery.requested");
    }

    private sealed record StoppedRepairFacts(Guid BoardId, Guid WorkItemId, Guid StageId, WorkExecutionOutcomeV1? LatestOutcome);
}
