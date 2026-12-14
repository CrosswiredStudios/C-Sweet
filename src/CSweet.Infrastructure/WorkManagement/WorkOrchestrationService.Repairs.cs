using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrationService
{
    // Called under the same serializable transaction as preflight, assignment
    // snapshots, stage creation, sprint wake and the manager's admission event.
    private async Task AttachRepairsAsync(WorkSprint sprint, WorkSprintExecution execution, IReadOnlyList<WorkTask> items,
        DateTimeOffset now, CancellationToken ct)
    {
        var acceptance = await SprintAcceptance.ReadAsync(db, execution.OrganizationId, execution.BoardId, ct);
        var repair = acceptance.Match(sprint.Id, items.Select(t => t.Id).ToHashSet())
            ?? throw new InvalidOperationException("Corrective scope changed during admission.");
        var plan = await db.WorkDeliveryPlans.Include(p => p.Executions).SingleAsync(p => p.Id == repair.PlanId &&
            p.OrganizationId == sprint.OrganizationId && p.Status == "Active", ct);
        var scope = WorkDeliveryService.Scopes(plan).Single(s => s.BoardId == sprint.BoardId && s.TicketWorkflow!.TicketId == repair.TicketId);
        var review = plan.Executions.Single(e => e.ScopeRevision == plan.ScopeRevision && e.BoardId == sprint.BoardId &&
            e.Scope == scope.Scope && e.WorkItemId == scope.ItemId &&
            (e.Status is "WaitingForRepairs" or "WaitingForDependencies"));
        var ticket = await db.CoreWorkTasks.Include(t => t.Dependencies).SingleAsync(t => t.Id == repair.TicketId &&
            t.BoardId == sprint.BoardId && t.OrganizationId == sprint.OrganizationId && t.ArchivedAt == null, ct);
        var key = $"repair-ready:{review.Id:N}";
        if (review.Status == "WaitingForDependencies") return;
        if (ticket.Status != WorkTaskStatus.Blocked || ticket.PlanningRevision != scope.TicketPlanningRevision ||
            items.Any(t => t.SprintId != sprint.Id || t.Status != WorkTaskStatus.Ready || t.ArchivedAt != null ||
                !scope.PredecessorItemIds.Contains(t.Id) || !execution.Items.Any(e => e.WorkItemId == t.Id) ||
                WorkDeliveryService.Decode<Shared.WorkItemDeliverySpecification>(t.DeliverySpecificationJson!).DeliveryPlanId != plan.Id))
            throw new InvalidOperationException("The review and its assigned repair tasks must still match the approved plan.");
        var previous = ticket.Dependencies.Select(d => d.DependsOnWorkItemId).ToHashSet();
        foreach (var id in scope.PredecessorItemIds.Where(id => !previous.Contains(id)))
            db.WorkItemDependencies.Add(new() { WorkItemId = ticket.Id, DependsOnWorkItemId = id });
        review.Status = "WaitingForDependencies";
        review.UpdatedAt = now;
        review.Revision++;
        ticket.Status = WorkTaskStatus.Ready;
        ticket.BlockReason = null;
        ticket.WaitingReason = "Waiting for predecessor tickets";
        ticket.BoardColumnId = await db.WorkBoardColumns.Where(c => c.BoardId == sprint.BoardId && c.Category == WorkBoardColumnCategory.ToDo)
            .OrderByDescending(c => c.Name == "Ready").Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct) ?? ticket.BoardColumnId;
        ticket.UpdatedAt = now;
        ticket.Revision++;
        var names = string.Join(", ", items.OrderBy(t => t.IdentifierSequence).Take(20)
            .Select(t => t.Identifier ?? t.Id.ToString("D")));
        var count = items.Count > 20 ? $" and {items.Count - 20} more" : "";
        var comment = new WorkItemComment { Id = Guid.NewGuid(), OrganizationId = sprint.OrganizationId,
            WorkItemId = ticket.Id, AuthorKind = GrantSubjectKind.AutomationIdentity, AuthorSubjectId = review.Id,
            AuthorDisplayName = "Delivery orchestration", Kind = "correction.ready", IdempotencyKey = key,
            CausationId = repair.CorrectionId.ToString("D"), CreatedAt = now,
            Body = $"Corrective review for {ticket.Identifier ?? ticket.Id.ToString()}. Repairs in this sprint include {names}{count}. " +
                "Wait for every prerequisite, including source preparation. When assigned, check each prior finding against the new candidate " +
                "and the current acceptance criteria. Verify fresh evidence and record any remaining gaps. " +
                $"Repair completion does not imply acceptance. Prior findings are recorded under correction {repair.CorrectionId:D}." };
        db.WorkItemComments.Add(comment);
        db.WorkItemActivities.Add(new() { Id = Guid.NewGuid(), OrganizationId = sprint.OrganizationId, BoardId = sprint.BoardId,
            WorkItemId = ticket.Id, Action = WorkItemActions.Comment, EventType = "comment.created",
            ActorKind = comment.AuthorKind, ActorSubjectId = review.Id, ActorDisplayName = comment.AuthorDisplayName,
            IdempotencyKey = key, OccurredAt = now, DataJson = WorkDeliveryService.Encode(new { comment.Id, repair.CorrectionId, repair.Tasks }) });
    }
}
