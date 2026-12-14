using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkDeliveryService
{
    // The manager declares the new evidence graph in a draft. Transfer its review
    // to the original ticket before activation, leaving previous executions immutable.
    private async Task<Guid?> BindRepairTicketAsync(WorkDeliveryPlan plan, Guid actor, CancellationToken ct)
    {
        var parents = await db.WorkDeliveryPlans.Include(p => p.Executions).Where(p => p.OrganizationId == plan.OrganizationId &&
            p.WorkstreamId == plan.WorkstreamId && p.ManagerOrganizationUserId == plan.ManagerOrganizationUserId &&
            p.Status == "Paused").ToListAsync(ct);
        var links = parents.SelectMany(p => Corrections(p).Where(c => c.FollowUpPlanId.HasValue && c.Status != "Completed")
            .Select(c => (Parent: p, Link: c))).ToLookup(x => x.Link.FollowUpPlanId!.Value);
        if (!links.Contains(plan.Id)) return null;
        var (parent, link) = links[plan.Id].Single();
        if (link.Status != "Assigned" || link.RemediationTaskIds is not { Count: > 0 } repairs)
            throw new InvalidOperationException("Reconfirm the retained corrective assignments before activation.");
        var owner = parent;
        var current = link;
        var seen = new HashSet<Guid>();
        WorkDeliveryScopeSnapshot original;
        while (true)
        {
            if (!seen.Add(owner.Id) || seen.Count > 8 || current.BoardId != link.BoardId ||
                current.OwnerOrganizationUserId != plan.ManagerOrganizationUserId)
                throw new InvalidOperationException("The retained correction chain must have one board and one manager.");
            var rejected = owner.Executions.Single(e => e.Id == current.ExecutionId && e.Status == "Blocked" &&
                e.ScopeRevision == owner.ScopeRevision && e.BoardId == link.BoardId);
            if (Candidate(rejected)?.Digest != current.CandidateDigest)
                throw new InvalidOperationException("The rejected candidate changed.");
            original = ScopeFor(owner, rejected);
            if (!links.Contains(owner.Id)) break;
            (owner, current) = links[owner.Id].Single();
        }
        var ticketId = original.TicketWorkflow!.TicketId;
        var acceptance = await SprintAcceptance.ReadAsync(db, plan.OrganizationId, link.BoardId, ct);
        if (acceptance.SprintFor(ticketId) is not Guid sprintId ||
            !await db.WorkSprints.AnyAsync(s => s.Id == sprintId && s.BoardId == link.BoardId &&
                (s.Status == WorkSprintStatus.Active || s.Status == WorkSprintStatus.AwaitingAcceptance), ct)) return null;
        var scopes = Scopes(plan).ToArray();
        var index = Array.FindIndex(scopes, s => s.BoardId == link.BoardId &&
            s.Scope == original.Scope && s.ItemId == original.ItemId);
        if (index < 0) throw new InvalidOperationException("The correction must preserve the original review scope.");
        var next = scopes[index];
        var draftId = next.TicketWorkflow!.TicketId;
        if (draftId == ticketId || scopes.Any(s => s.ChildIds.Contains(draftId) || s.PredecessorItemIds.Contains(draftId)) ||
            !next.Planning.Requirements.SequenceEqual(original.Planning.Requirements) ||
            !next.Planning.AcceptanceCriteria.SequenceEqual(original.Planning.AcceptanceCriteria) ||
            !repairs.All(id => scopes.Any(s => s.ChildIds.Contains(id))))
            throw new InvalidOperationException("The correction must retain the original criteria and bind every repair.");
        await AuthorizeBoardAsync(plan.OrganizationId, actor, link.BoardId, CSweet.Contracts.WorkManagement.WorkBoardActions.Configure, ct);
        var ticket = await db.CoreWorkTasks.SingleAsync(t => t.Id == ticketId && t.BoardId == link.BoardId &&
            t.OrganizationId == plan.OrganizationId && t.ArchivedAt == null && t.Status == WorkTaskStatus.Blocked, ct);
        var draft = await db.CoreWorkTasks.SingleAsync(t => t.Id == draftId && t.BoardId == link.BoardId &&
            t.OrganizationId == plan.OrganizationId && t.ArchivedAt == null && !t.IsExecutable, ct);
        if (await db.WorkItemApprovals.AnyAsync(a => a.WorkItemId == ticketId || a.WorkItemId == draftId, ct) ||
            await db.WorkItemDependencies.AnyAsync(d => d.DependsOnWorkItemId == draftId, ct))
            throw new InvalidOperationException("Reconcile explicit approvals and dependents before replacing a draft review.");
        var previous = Decode<WorkItemPlanningSpecification>(ticket.PlanningSpecificationJson!);
        if (!previous.Requirements.SequenceEqual(original.Planning.Requirements) ||
            !previous.AcceptanceCriteria.SequenceEqual(original.Planning.AcceptanceCriteria) ||
            !previous.DependencyItemIds.All(next.PredecessorItemIds.Concat(repairs).Contains))
            throw new InvalidOperationException("The original review changed. Reconcile it before admitting corrective work.");

        // A superseded report is still a prerequisite. It must not be pinned as
        // fresh output from the repair plan or submitted as the new report.
        var sources = link.SourceItemIds ?? (link.SourceItemId is Guid source ? [source] : []);
        var history = next.ChildIds.Intersect(sources).ToHashSet();
        foreach (var id in history)
        {
            var prior = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == id && t.BoardId == link.BoardId &&
                t.OrganizationId == plan.OrganizationId && t.Status == WorkTaskStatus.Completed && t.ArchivedAt == null, ct);
            if (!next.PredecessorItemIds.Contains(id) ||
                Decode<WorkItemDeliverySpecification>(prior.DeliverySpecificationJson!).DeliveryPlanId != parent.Id)
                throw new InvalidOperationException("Only completed inputs of the rejected plan may be replaced.");
        }
        var evidence = next.ChildIds.Except(history).ToArray();
        var workflow = next.TicketWorkflow with { TicketId = ticketId, EvidenceItemIds = evidence };
        var dependencies = next.PredecessorItemIds.Concat(repairs).Distinct().ToArray();
        var planning = next.Planning with { Workflow = workflow.Definition(), DependencyItemIds = dependencies };
        ticket.PlanningSpecificationJson = Encode(planning);
        ticket.PlanningRevision++;
        ticket.Revision++;
        ticket.UpdatedAt = clock.GetUtcNow();
        scopes[index] = next with { Planning = planning, TicketWorkflow = workflow, TicketPlanningRevision = ticket.PlanningRevision,
            PlanningRevision = next.ItemId is null ? ticket.PlanningRevision : next.PlanningRevision,
            ChildIds = evidence, PredecessorItemIds = dependencies,
            ChildPlanningRevisions = next.ChildPlanningRevisions.Where(e => !history.Contains(e.Key)).ToDictionary() };
        ValidateTicketGraph(scopes);
        plan.ScopesJson = Encode(scopes);
        draft.Status = WorkTaskStatus.Cancelled;
        draft.BlockReason = $"Review continues on {ticket.Identifier ?? ticket.Id.ToString()}.";
        draft.UpdatedAt = ticket.UpdatedAt;
        draft.Revision++;
        db.WorkItemActivities.Add(new() { Id = Guid.NewGuid(), OrganizationId = plan.OrganizationId, BoardId = link.BoardId,
            WorkItemId = draft.Id, Action = "workflow.rebound", EventType = "work.item.workflow.rebound",
            ActorKind = GrantSubjectKind.AutomationIdentity, ActorSubjectId = link.Id, ActorDisplayName = "Delivery orchestration",
            OccurredAt = ticket.UpdatedAt, DataJson = Encode(new { ticketId, draftId, plan.Id, repairs }) });
        return ticketId;
    }
}
