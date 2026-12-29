using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using WorkDeliveryScopeSnapshot = CSweet.WorkManagement.Contracts.WorkDeliveryScopeSnapshot;
using WorkDeliveryCorrection = CSweet.WorkManagement.Contracts.WorkDeliveryCorrection;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Links delivery reviews to their sprint without enrolling them in task execution or velocity.</summary>
public sealed class SprintAcceptance
{
    private readonly Dictionary<Guid, Guid> tickets = [];
    private readonly HashSet<Guid> pending = [];
    internal sealed record Repair(Guid PlanId, Guid CorrectionId, Guid TicketId, HashSet<Guid> Tasks);
    private readonly Dictionary<Guid, List<Repair>> repairs = [];
    public bool HasPendingCompletion { get; private set; }
    private readonly HashSet<Guid> restoring = [];
    public bool RestoringDependencies(Guid ticket) => restoring.Contains(ticket);
    private readonly Dictionary<Guid, string> computeWaits = [];

    public Guid? SprintFor(Guid ticket) => tickets.TryGetValue(ticket, out var sprint) ? sprint : null;
    public IEnumerable<Guid> TicketsFor(Guid sprint) => tickets.Where(t => t.Value == sprint).Select(t => t.Key);
    public bool Pending(Guid sprint) => pending.Contains(sprint);
    public bool HasAssignedCorrection(Guid sprint) => repairs.ContainsKey(sprint);
    public bool CanAttach(Guid sprint, Guid task) =>
        repairs.TryGetValue(sprint, out var entries) && entries.Count(r => r.Tasks.Contains(task)) == 1;
    internal Repair? Match(Guid sprint, IReadOnlySet<Guid> tasks) =>
        repairs.GetValueOrDefault(sprint)?.SingleOrDefault(r => r.Tasks.SetEquals(tasks));

    public string? ComputeWait(Guid ticket) => computeWaits.GetValueOrDefault(ticket);

    public static async Task RequireScopeChangeAsync(CSweetDbContext db, CSweet.Domain.Core.WorkTask item, Guid? target, CancellationToken ct)
    {
        if (item.BoardId is not Guid board) throw new InvalidOperationException("Sprint scope requires a board.");
        if (item.IsExecutable && item.SprintId != target &&
            await db.WorkSprintExecutions.AnyAsync(e => e.OrganizationId == item.OrganizationId && e.BoardId == board &&
                (e.SprintId == item.SprintId || e.SprintId == target) &&
                (e.Status == WorkSprintExecutionStatus.Active || e.Status == WorkSprintExecutionStatus.Paused), ct))
            throw new InvalidOperationException("Use an active sprint replan to change an executing sprint's prerequisites.");
        var status = await db.WorkSprints.Where(s => s.OrganizationId == item.OrganizationId && s.BoardId == board &&
            (s.Id == target || s.Id == item.SprintId)).ToDictionaryAsync(s => s.Id, s => s.Status, ct);
        if (item.SprintId is Guid previous && previous != target &&
            status.GetValueOrDefault(previous) == WorkSprintStatus.AwaitingAcceptance)
            throw new InvalidOperationException("Keep the original sprint scope while acceptance is pending.");
        if (target is not Guid id) return;
        if (!status.TryGetValue(id, out var state)) throw new ArgumentException("The requested sprint is unavailable.");
        if (state is WorkSprintStatus.Planned or WorkSprintStatus.Active) return;
        if (state == WorkSprintStatus.AwaitingAcceptance && item.SprintId is null && item.IsExecutable &&
            item.Status == CSweet.Domain.Core.WorkTaskStatus.Ready &&
            (await ReadAsync(db, item.OrganizationId, board, ct)).CanAttach(id, item.Id)) return;
        throw new ArgumentException("Only assigned repairs may enter a sprint awaiting acceptance.");
    }

    public static async Task<SprintAcceptance> ReadAsync(CSweetDbContext db, Guid organization, Guid board, CancellationToken ct,
        bool includeCards = false)
        => (await ReadBoardsAsync(db, organization, [board], ct, includeCards))[board];

    // The portfolio reads multiple boards at once. Keep each board's graph isolated, even when
    // a single delivery plan has scopes on several of the caller's readable boards.
    public static async Task<IReadOnlyDictionary<Guid, SprintAcceptance>> ReadBoardsAsync(
        CSweetDbContext db, Guid organization, Guid[] boards, CancellationToken ct, bool includeCards)
    {
        var results = boards.Distinct().ToDictionary(id => id, _ => new SprintAcceptance());
        if (results.Count == 0) return results;
        var plans = await db.WorkDeliveryPlans.AsNoTracking()
            .Where(p => p.OrganizationId == organization && p.Status != "Cancelled" && (includeCards || p.Status != "Completed") &&
                p.Executions.Any(e => boards.Contains(e.BoardId) && e.ScopeRevision == p.ScopeRevision))
            .Select(p => new { p.Id, p.WorkstreamId, p.Status, p.ManagerOrganizationUserId, p.CorrectionsJson, p.ScopesJson, Current = p.Executions
                .Where(e => boards.Contains(e.BoardId) && e.ScopeRevision == p.ScopeRevision)
                .Select(e => new { e.Id, e.BoardId, e.Scope, e.WorkItemId, e.Status, e.BlockedReason, e.CreatedAt,
                    Waiting = includeCards && e.Status == "WaitingForEvidence" && e.Stages
                        .Where(s => s.StageKey == e.CurrentStageKey).OrderByDescending(s => s.Traversal)
                        .Select(s => s.LastOutcomeCode).FirstOrDefault() == "awaiting-compute" }).ToList() })
            .ToListAsync(ct);
        if (plans.Count == 0) return results;
        if (includeCards)
            foreach (var restore in await DeliveryRestoreActivity.ReadAsync(db, organization, boards, ct))
            {
                var result = results[restore.Board];
                result.restoring.Add(restore.Ticket);
                result.computeWaits[restore.Ticket] = restore.Summary;
            }
        var tasks = await db.CoreWorkTasks.AsNoTracking()
            .Where(t => t.OrganizationId == organization && t.BoardId.HasValue && boards.Contains(t.BoardId.Value) &&
                t.IsExecutable && t.SprintId != null)
            .Select(t => new { t.Id, t.BoardId, t.SprintId })
            .ToDictionaryAsync(t => (t.BoardId!.Value, t.Id), t => t.SprintId!.Value, ct);
        var completed = await db.WorkSprints.AsNoTracking()
            .Where(s => s.OrganizationId == organization && boards.Contains(s.BoardId) &&
                (s.Status == WorkSprintStatus.Completed || s.Status == WorkSprintStatus.AwaitingAcceptance))
            .Select(s => new { s.Id, s.CompletedAt })
            .ToDictionaryAsync(s => s.Id, s => s.CompletedAt, ct);
        foreach (var plan in plans)
        foreach (var executions in plan.Current.GroupBy(e => e.BoardId))
        {
            var board = executions.Key;
            var result = results[board];
            var graph = WorkDeliveryService.Decode<WorkDeliveryScopeSnapshot[]>(plan.ScopesJson)
                .Where(s => s.BoardId == board && s.TicketWorkflow != null)
                .ToDictionary(s => s.TicketWorkflow!.TicketId);
            var resolved = new Dictionary<Guid, Guid?>();
            Guid? Resolve(Guid id)
            {
                if (tasks.TryGetValue((board, id), out var sprint)) return sprint;
                if (resolved.TryGetValue(id, out var known)) return known;
                if (!graph.TryGetValue(id, out var scope)) return null;
                resolved[id] = null;
                // A project-wide review spanning sprints must not hold the first
                // sprint open waiting for work which can only start in the next.
                var inputs = scope.PredecessorItemIds.Select(Resolve).Distinct().Take(2).ToArray();
                return resolved[id] = inputs.Length == 1 ? inputs[0] : null;
            }
            var current = executions.ToDictionary(e => (e.Scope, e.WorkItemId));
            foreach (var (ticket, scope) in graph)
            {
                if (!current.TryGetValue((scope.Scope, scope.ItemId), out var execution)) continue;
                if (execution.Waiting && execution.BlockedReason is { } reason)
                    result.computeWaits.TryAdd(ticket, reason);
                if (Resolve(ticket) is not Guid sprint) continue;
                result.tickets[ticket] = sprint;
                // Later follow-up plans must never reopen an accepted sprint.
                if (execution.Status is "Completed" or "Cancelled" or "Superseded" ||
                    completed.GetValueOrDefault(sprint) < execution.CreatedAt) continue;
                result.pending.Add(sprint);
                if (completed.ContainsKey(sprint))
                {
                    result.HasPendingCompletion = true;
                }
                if (execution.Status != "Blocked" || plan.Status != "Paused") continue;
                // Follow retained corrections across upgrades. Only an active leaf can
                // supply work, and only the still-open original sprint can admit it.
                var parent = plan;
                var rejected = execution;
                var visited = new HashSet<Guid>();
                while (visited.Add(parent.Id) && visited.Count <= 8)
                {
                    var links = WorkDeliveryService.Decode<WorkDeliveryCorrection[]>(parent.CorrectionsJson)
                        .Where(c => c.ExecutionId == rejected.Id && c.BoardId == board && c.FollowUpPlanId.HasValue &&
                            c.OwnerOrganizationUserId == plan.ManagerOrganizationUserId && c.Status != "Completed").ToArray();
                    if (links.Length != 1 || links[0].RemediationTaskIds is not { Count: > 0 } fixes) break;
                    var link = links[0];
                    var next = plans.SingleOrDefault(p => p.Id == link.FollowUpPlanId &&
                        p.WorkstreamId == plan.WorkstreamId && p.ManagerOrganizationUserId == plan.ManagerOrganizationUserId);
                    var successor = next?.Current.SingleOrDefault(e => e.BoardId == board && e.Scope == execution.Scope && e.WorkItemId == execution.WorkItemId);
                    if (successor is null || next is null) break;
                    if (next.Status == "Active" && link.Status == "Assigned")
                    {
                        if (!result.repairs.TryGetValue(sprint, out var entries)) result.repairs[sprint] = entries = [];
                        if (!entries.Any(r => r.PlanId == next.Id && r.CorrectionId == link.Id))
                            entries.Add(new(next.Id, link.Id, ticket, fixes.ToHashSet()));
                        break;
                    }
                    if (next.Status != "Paused" || successor.Status != "Blocked") break;
                    parent = next;
                    rejected = successor;
                }
            }
        }
        return results;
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
