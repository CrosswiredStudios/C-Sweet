using System.Text.Json;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrationService
{
    // A publication alone never changes a running pin. Permit only the manager-approved
    // correction of a missing queue exit to the same destination and traversal budget.
    public async Task<Guid> RepairRetainedQueueAsync(Guid organizationId, Guid boardId, Guid executionId,
        Guid applicationUserId, RepairRetainedQueueRequest request, CancellationToken cancellationToken = default)
    {
        var manager = await RequireManagerAsync(organizationId, boardId, applicationUserId, cancellationToken);
        const string kind = "sprint.queue.repaired";
        var key = $"repair:{executionId:N}:{request.PinnedRevisionId:N}:{request.PublishedRevisionId:N}:{request.ExecutionRevision}";
        var receipt = await db.WorkOrchestrationEvents.AsNoTracking().SingleOrDefaultAsync(e =>
            e.OrganizationId == organizationId && e.BoardId == boardId && e.SprintExecutionId == executionId &&
            e.EventType == kind && e.IdempotencyKey == key, cancellationToken);
        if (receipt != null) return receipt.Id;
        var run = await db.WorkSprintExecutions.Include(e => e.Items).ThenInclude(i => i.WorkItem)
            .Include(e => e.Items).ThenInclude(i => i.Stages).ThenInclude(s => s.Attempts)
            .SingleOrDefaultAsync(e => e.Id == executionId && e.OrganizationId == organizationId && e.BoardId == boardId,
                cancellationToken) ?? throw new KeyNotFoundException();
        if (run.Status != WorkSprintExecutionStatus.Active || run.Revision != request.ExecutionRevision ||
            run.PolicyRevisionId != request.PinnedRevisionId) throw new DbUpdateConcurrencyException();
        var revisions = await db.WorkOrchestrationPolicyRevisions.AsNoTracking().Include(r => r.Stages).Include(r => r.Transitions)
            .Where(r => r.OrganizationId == organizationId && r.BoardId == boardId &&
                (r.Id == request.PinnedRevisionId || r.Id == request.PublishedRevisionId))
            .ToDictionaryAsync(r => r.Id, cancellationToken);
        if (!revisions.TryGetValue(run.PolicyRevisionId, out var previous) ||
            !revisions.TryGetValue(request.PublishedRevisionId, out var replacement) || !replacement.IsPublished ||
            replacement.PolicyId != previous.PolicyId || replacement.Revision <= previous.Revision ||
            !await db.WorkOrchestrationPolicies.AnyAsync(p => p.Id == previous.PolicyId && p.OrganizationId == organizationId &&
                p.BoardId == boardId && p.PublishedRevisionId == replacement.Id, cancellationToken) ||
            ValidateRevision(replacement, await ReadBoardColumnsAsync(boardId, cancellationToken)).Count != 0)
            throw new InvalidOperationException("A valid published revision of this workflow is required.");

        var faults = run.Items.Select(WorkOrchestrationBoardState.CurrentStage).Where(s =>
            s.StageType == WorkOrchestrationStageType.Queue && s.Status == WorkStageExecutionStatus.Blocked &&
            s.LastOutcomeCode == WorkOrchestrator.Faulted && s.Attempts.Count == 0).ToArray();
        var queues = faults.Select(s => s.StageKey).ToHashSet();
        var before = ToContract(previous);
        var after = ToContract(replacement);
        var repaired = previous.Transitions.Select(ToContract).Select(t => queues.Contains(t.FromStageKey)
            ? t with { OutcomeCode = PlatformStageOutcomes.Ready } : t);
        if (queues.Count == 0 || before.InitialStageKey != after.InitialStageKey || before.MergeMode != after.MergeMode ||
            before.Concurrency != after.Concurrency ||
            !previous.Stages.Select(ToContract).OrderBy(s => s.Key).SequenceEqual(replacement.Stages.Select(ToContract).OrderBy(s => s.Key)) ||
            queues.Any(k => previous.Transitions.Count(t => t.FromStageKey == k) != 1 ||
                previous.Transitions.Any(t => t.FromStageKey == k && t.OutcomeCode == PlatformStageOutcomes.Ready)) ||
            !repaired.OrderBy(t => t.FromStageKey).ThenBy(t => t.OutcomeCode)
                .SequenceEqual(replacement.Transitions.Select(ToContract).OrderBy(t => t.FromStageKey).ThenBy(t => t.OutcomeCode)))
            throw new InvalidOperationException("The proposed repair changes more than the faulted queue exit.");

        var now = timeProvider.GetUtcNow();
        foreach (var stage in faults)
        {
            var item = stage.ItemExecution!;
            var card = item.WorkItem!;
            stage.Status = WorkStageExecutionStatus.Pending;
            item.Status = WorkItemExecutionStatus.Pending;
            card.Status = WorkTaskStatus.Assigned;
            stage.LastOutcomeCode = stage.LastError = item.BlockedReason = card.BlockReason = null;
            card.UpdatedAt = item.UpdatedAt = stage.UpdatedAt = now;
            card.Revision++;
        }
        run.PolicyRevisionId = replacement.Id;
        run.PolicySnapshotJson = JsonSerializer.Serialize(after, JsonOptions);
        run.UpdatedAt = now;
        run.Revision++;
        var id = Guid.NewGuid();
        db.WorkOrchestrationEvents.Add(new()
        {
            Id = id, OrganizationId = organizationId, BoardId = boardId, SprintExecutionId = run.Id,
            EventType = kind, IdempotencyKey = key, OccurredAt = now,
            DataJson = JsonSerializer.Serialize(new { managerId = manager.Id, request, stages = faults.Select(s => s.Id) }, JsonOptions)
        });
        await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, run, now, cancellationToken);
        return id;
    }
}
