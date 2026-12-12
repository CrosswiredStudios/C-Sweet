using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using WorkDeliveryScopeSnapshot = CSweet.WorkManagement.Contracts.WorkDeliveryScopeSnapshot;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Links delivery reviews to their sprint without enrolling them in task execution or velocity.</summary>
public sealed class SprintAcceptance
{
    private readonly Dictionary<Guid, Guid> tickets = [];
    private readonly HashSet<Guid> pending = [];
    public bool HasPendingCompletion { get; private set; }
    private readonly Dictionary<Guid, string> computeWaits = [];

    public Guid? SprintFor(Guid ticket) => tickets.TryGetValue(ticket, out var sprint) ? sprint : null;
    public bool Pending(Guid sprint) => pending.Contains(sprint);
    public string? ComputeWait(Guid ticket) => computeWaits.GetValueOrDefault(ticket);

    public static async Task<SprintAcceptance> ReadAsync(CSweetDbContext db, Guid organization, Guid board, CancellationToken ct,
        bool includeCards = false)
    {
        var result = new SprintAcceptance();
        var plans = await db.WorkDeliveryPlans.AsNoTracking()
            .Where(p => p.OrganizationId == organization && p.Status != "Cancelled" && (includeCards || p.Status != "Completed") &&
                p.Executions.Any(e => e.BoardId == board && e.ScopeRevision == p.ScopeRevision))
            .Select(p => new { p.ScopesJson, Current = p.Executions
                .Where(e => e.BoardId == board && e.ScopeRevision == p.ScopeRevision)
                .Select(e => new { e.Scope, e.WorkItemId, e.Status, e.BlockedReason, e.CreatedAt,
                    Waiting = includeCards && e.Status == "WaitingForEvidence" && e.Stages
                        .Where(s => s.StageKey == e.CurrentStageKey).OrderByDescending(s => s.Traversal)
                        .Select(s => s.LastOutcomeCode).FirstOrDefault() == "awaiting-compute" }).ToList() })
            .ToListAsync(ct);
        if (plans.Count == 0) return result;
        var tasks = await db.CoreWorkTasks.AsNoTracking()
            .Where(t => t.OrganizationId == organization && t.BoardId == board && t.IsExecutable && t.SprintId != null)
            .ToDictionaryAsync(t => t.Id, t => t.SprintId!.Value, ct);
        var completed = await db.WorkSprints.AsNoTracking()
            .Where(s => s.OrganizationId == organization && s.BoardId == board && s.Status == WorkSprintStatus.Completed)
            .ToDictionaryAsync(s => s.Id, s => s.CompletedAt, ct);
        foreach (var plan in plans)
        {
            var graph = WorkDeliveryService.Decode<WorkDeliveryScopeSnapshot[]>(plan.ScopesJson)
                .Where(s => s.BoardId == board && s.TicketWorkflow != null)
                .ToDictionary(s => s.TicketWorkflow!.TicketId);
            var resolved = new Dictionary<Guid, Guid?>();
            Guid? Resolve(Guid id)
            {
                if (tasks.TryGetValue(id, out var sprint)) return sprint;
                if (resolved.TryGetValue(id, out var known)) return known;
                if (!graph.TryGetValue(id, out var scope)) return null;
                resolved[id] = null;
                // A project-wide review spanning sprints must not hold the first
                // sprint open waiting for work which can only start in the next.
                var inputs = scope.PredecessorItemIds.Select(Resolve).Distinct().Take(2).ToArray();
                return resolved[id] = inputs.Length == 1 ? inputs[0] : null;
            }
            var current = plan.Current.ToDictionary(e => (e.Scope, e.WorkItemId));
            foreach (var (ticket, scope) in graph)
            {
                if (!current.TryGetValue((scope.Scope, scope.ItemId), out var execution)) continue;
                if (execution.Waiting && execution.BlockedReason is { } reason)
                    result.computeWaits[ticket] = reason;
                if (Resolve(ticket) is not Guid sprint) continue;
                result.tickets[ticket] = sprint;
                // Later follow-up plans must never reopen an accepted sprint.
                if (execution.Status is "Completed" or "Cancelled" or "Superseded" ||
                    completed.GetValueOrDefault(sprint) < execution.CreatedAt) continue;
                result.pending.Add(sprint);
                if (completed.ContainsKey(sprint)) result.HasPendingCompletion = true;
            }
        }
        return result;
    }

    public static async Task<bool> HasPendingCompletionAsync(CSweetDbContext db, Guid organization, Guid board, CancellationToken ct)
    {
        return (await ReadAsync(db, organization, board, ct)).HasPendingCompletion;
    }

    public static async Task RequireAcceptedAsync(CSweetDbContext db, WorkSprint sprint, CancellationToken ct)
    {
        if ((await ReadAsync(db, sprint.OrganizationId, sprint.BoardId, ct)).Pending(sprint.Id))
            throw new InvalidOperationException("The sprint is awaiting delivery acceptance.");
    }
}
