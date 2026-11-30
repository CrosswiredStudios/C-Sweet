using System.Data;
using System.Text.Json;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.AgentHost.Broker;

public sealed partial class WorkManagementCapabilityHandler
{
    private sealed record ChangeSetReceipt(string Digest, Wire.PlanningChangeSetResult Result);

    private async Task<Wire.PlanningChangeSetResult> ApplyPlanningChangeSetAsync(AgentSession session, Guid organizationId,
        AgentInstallation installation, Wire.ApplyPlanningChangeSet input, CancellationToken token)
    {
        ValidateIdempotencyKey(input.IdempotencyKey);
        ArgumentNullException.ThrowIfNull(input.Revisions);
        ArgumentNullException.ThrowIfNull(input.Retirements);
        var targets = input.Revisions.Select(r => (r.BoardId, r.ItemId, r.ExpectedRevision, Action: WorkItemActions.RevisePlanning))
            .Concat(input.Retirements.Select(r => (r.BoardId, r.ItemId, r.ExpectedRevision, Action: WorkItemActions.Cancel))).ToArray();
        if (targets.Length is 0 or > 250 || targets.Select(t => t.ItemId).Distinct().Count() != targets.Length)
            throw new ArgumentException("A planning change set needs between one and 250 distinct tickets.");
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token) : null;
        foreach (var boardId in targets.Select(t => t.BoardId).Distinct())
        {
            await RequireAsync(organizationId, installation.Id, WorkItemActions.ApplyChangeSet, boardId, token);
            if (!await db.WorkBoards.AnyAsync(b => b.Id == boardId && b.WorkstreamId == input.WorkstreamId && b.OrganizationId == organizationId &&
                b.ArchivedAt == null && db.CoreOrganizationUsers.Any(u => u.Id == b.ManagerOrganizationUserId && u.OrganizationId == organizationId &&
                    u.AgentInstallationId == installation.Id && u.IsActive && u.ArchivedAt == null), token))
                throw new UnauthorizedAccessException("The current accountable manager must own every affected board.");
        }
        foreach (var target in targets)
            await RequireForItemAsync(organizationId, installation.Id, target.Action, target.BoardId, target.ItemId, token);
        var digest = CSweet.Infrastructure.Persistence.MutationContent.Digest(input);
        var previous = await ReplayAsync<ChangeSetReceipt>(installation.Id, WorkItemActions.ApplyChangeSet, input.IdempotencyKey, token);
        if (previous != null)
            return previous.Digest == digest ? previous.Result : throw new InvalidOperationException("This change-set key already binds different operations.");
        var itemIds = targets.Select(t => t.ItemId).ToHashSet();
        var frozen = await db.WorkDeliveryPlans.AsNoTracking().Where(p => p.OrganizationId == organizationId &&
            p.WorkstreamId == input.WorkstreamId && (p.Status == "Active" || p.Status == "Paused" || p.Status == "Promoting"))
            .Select(p => p.ScopesJson).ToListAsync(token);
        if (frozen.SelectMany(json => JsonSerializer.Deserialize<Wire.WorkDeliveryScopeSnapshot[]>(json, JsonOptions) ?? [])
            .Any(scope => scope.ItemId is Guid id && itemIds.Contains(id) || scope.ChildIds.Any(itemIds.Contains) ||
                scope.PredecessorItemIds.Any(itemIds.Contains) || scope.TicketWorkflow != null && itemIds.Contains(scope.TicketWorkflow.TicketId)))
            throw new InvalidOperationException("Reconcile the activated delivery plan before changing its declared tickets.");
        await ValidateReplacementDependenciesAsync(input, organizationId, token);
        // Check all current writers before releasing even one surviving dependency.
        foreach (var target in targets)
        {
            var item = await db.CoreWorkTasks.SingleAsync(t => t.Id == target.ItemId && t.BoardId == target.BoardId && t.OrganizationId == organizationId, token);
            if (item.Revision != target.ExpectedRevision) throw new DbUpdateConcurrencyException($"Ticket {item.Identifier} changed during planning.");
            if (item.ArchivedAt.HasValue || item.Status is WorkTaskStatus.Completed or WorkTaskStatus.Cancelled)
                throw new InvalidOperationException("Completed and retired work keeps its original planning history.");
            if (target.Action == WorkItemActions.Cancel && item.SprintId.HasValue)
                await RetireSprintAssignmentAsync(item, organizationId, token, validateOnly: true);
        }
        foreach (var r in input.Revisions)
            await ReviseItemPlanningAsync(session, organizationId, installation, r with { IdempotencyKey = OperationKey(r.ItemId) }, token);
        foreach (var r in input.Retirements)
            await CancelBoardItemAsync(session, organizationId, installation, r with { IdempotencyKey = OperationKey(r.ItemId) }, token);
        var result = new Wire.PlanningChangeSetResult(input.WorkstreamId, input.Revisions.Select(r => r.ItemId).ToArray(),
            input.Retirements.Select(r => r.ItemId).ToArray());
        AddReceipt(organizationId, installation.Id, WorkItemActions.ApplyChangeSet, input.IdempotencyKey, input.WorkstreamId, new ChangeSetReceipt(digest, result));
        await db.SaveChangesAsync(token);
        if (transaction != null) await transaction.CommitAsync(token);
        return result;

        string OperationKey(Guid item) => $"change-set:{digest}:{item:N}";
    }

    private async Task ValidateReplacementDependenciesAsync(Wire.ApplyPlanningChangeSet input, Guid organizationId, CancellationToken token)
    {
        if (input.Revisions.Count == 0) return;
        var boards = input.Revisions.Select(r => r.BoardId).Distinct().ToArray();
        var items = await db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == organizationId && t.BoardId.HasValue &&
            boards.Contains(t.BoardId.Value)).Select(t => new { t.Id, Parents = t.Dependencies.Select(d => d.DependsOnWorkItemId).ToArray() }).ToListAsync(token);
        var graph = items.ToDictionary(t => t.Id, t => t.Parents);
        var retired = input.Retirements.Select(r => r.ItemId).ToHashSet();
        foreach (var r in input.Revisions) graph[r.ItemId] = r.Planning.DependencyItemIds.Distinct().ToArray();
        foreach (var r in input.Revisions)
        {
            var visited = new HashSet<Guid>();
            var remaining = new Stack<Guid>(graph[r.ItemId]);
            while (remaining.TryPop(out var id))
            {
                if (id == r.ItemId || retired.Contains(id))
                    throw new InvalidOperationException("The revised work would depend on itself or a retiring prerequisite.");
                if (visited.Add(id) && graph.TryGetValue(id, out var parents))
                    foreach (var parent in parents) remaining.Push(parent);
            }
        }
    }
}
