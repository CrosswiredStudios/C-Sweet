using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public static class WorkCorrectionProgressReader
{
    // Callers supply only readable board items. A correction belongs to a specific
    // rejected execution. An unrelated active task says nothing about its progress.
    public static async Task<Dictionary<Guid, WorkCorrectionProgress>> ReadAsync(CSweetDbContext db, Guid org,
        Guid viewer, IReadOnlyDictionary<Guid, Guid> ticketBoards, CancellationToken ct)
    {
        if (ticketBoards.Count == 0) return [];
        var boards = ticketBoards.Values.Distinct().ToArray();
        var now = DateTimeOffset.UtcNow;
        var grants = db.ScopedActionGrants.Where(g => g.OrganizationId == org &&
            g.SubjectKind == GrantSubjectKind.OrganizationUser && g.SubjectId == viewer &&
            g.RevokedAt == null && (g.ExpiresAt == null || g.ExpiresAt > now) && g.Action == WorkDeliveryCapabilities.Read);
        var parents = await db.WorkDeliveryPlans.AsNoTracking()
            .Where(p => p.OrganizationId == org && (p.Status == "Paused" || p.Status == "Active") &&
                grants.Any(g => g.ScopeKind == GrantScopeKind.Organization ||
                    g.ScopeKind == GrantScopeKind.Workstream && g.ScopeId == p.WorkstreamId) &&
                p.Executions.Any(e => boards.Contains(e.BoardId) && e.Status == "Blocked" && e.ScopeRevision == p.ScopeRevision))
            .Include(p => p.Executions.Where(e => e.Status == "Blocked")).ToListAsync(ct);
        var links = new Dictionary<Guid, (WorkDeliveryPlan Parent, WorkDeliveryCorrection Link)>();
        foreach (var parent in parents)
        {
            var scopes = WorkDeliveryService.Scopes(parent);
            if (scopes.Any(s => !boards.Contains(s.BoardId))) continue;
            foreach (var link in WorkDeliveryService.Corrections(parent))
            {
                if (link.Status == "Completed" || link.FollowUpPlanId is null || link.RemediationTaskIds is not { Count: > 0 }) continue;
                var execution = parent.Executions.SingleOrDefault(e => e.Id == link.ExecutionId &&
                    e.ScopeRevision == parent.ScopeRevision && e.BoardId == link.BoardId);
                if (execution is null) continue;
                var ticket = scopes.SingleOrDefault(s => s.BoardId == link.BoardId && s.Scope == execution.Scope &&
                    s.ItemId == execution.WorkItemId)?.TicketWorkflow?.TicketId;
                if (ticket.HasValue && ticketBoards.GetValueOrDefault(ticket.Value) == link.BoardId)
                    links[ticket.Value] = (parent, link);
            }
        }
        if (links.Count == 0) return [];
        var planIds = links.Values.Select(x => x.Link.FollowUpPlanId!.Value).Distinct().ToArray();
        var tasks = links.Values.SelectMany(x => x.Link.RemediationTaskIds!).Distinct().ToArray();
        var plans = await (from p in db.WorkDeliveryPlans.AsNoTracking()
            join u in db.CoreOrganizationUsers on p.ManagerOrganizationUserId equals u.Id
            where p.OrganizationId == org && u.OrganizationId == org && planIds.Contains(p.Id)
            select new { p.Id, p.Status, p.ManagerOrganizationUserId, p.WorkstreamId, u.DisplayName, p.ScopesJson })
            .ToDictionaryAsync(x => x.Id, ct);
        var items = await db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == org && tasks.Contains(t.Id) &&
                t.BoardId.HasValue && boards.Contains(t.BoardId.Value) && t.ArchivedAt == null && t.Board!.ArchivedAt == null)
            .Select(t => new { t.Id, t.BoardId, t.Identifier, t.Title, t.Status,
                Assignee = t.AssignedEmployee!.OrganizationId == org ? t.AssignedEmployee.DisplayName : null,
                PlannedAuthor = (from a in db.WorkItemStageAssignments
                    join u in db.CoreOrganizationUsers on a.OrganizationUserId equals u.Id
                    where a.WorkItemId == t.Id && a.BoardId == t.BoardId && a.OrganizationId == org &&
                        u.OrganizationId == org && u.IsActive && u.ArchivedAt == null &&
                        (a.StageKey == "development" || a.StageKey == "specialist-execution")
                    orderby a.Id select u.DisplayName).FirstOrDefault() })
            .ToDictionaryAsync(t => t.Id, ct);
        var result = new Dictionary<Guid, WorkCorrectionProgress>();
        foreach (var (ticket, (parent, link)) in links)
        {
            if (!plans.TryGetValue(link.FollowUpPlanId!.Value, out var plan) || plan.WorkstreamId != parent.WorkstreamId ||
                plan.ManagerOrganizationUserId != link.OwnerOrganizationUserId) continue;
            var scopes = WorkDeliveryService.Decode<WorkDeliveryScopeSnapshot[]>(plan.ScopesJson);
            if (scopes.Any(s => !boards.Contains(s.BoardId))) continue;
            var sources = link.SourceItemIds ?? (link.SourceItemId is { } source ? [source] : []);
            var visible = link.RemediationTaskIds!.Where(id => items.GetValueOrDefault(id)?.BoardId == link.BoardId)
                .Select(id => items[id]).Select(t => new WorkCorrectionTicket(t.Id, t.Identifier ?? t.Title,
                    t.Status.ToString(), t.Assignee, t.PlannedAuthor)).ToArray();
            if (visible.Length > 0) result[ticket] = new(plan.DisplayName, plan.Status, visible)
            {
                DraftIncludesReplacedInput = plan.Status == "Draft" && scopes.Any(s =>
                    s.BoardId == link.BoardId && s.ChildIds.Intersect(sources).Any(s.PredecessorItemIds.Contains))
            };
        }
        return result;
    }
}
