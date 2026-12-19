using System.Data;
using System.Text.Json;
using CSweet.Application.WorkManagement;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrationService
{
    private sealed record ActiveAdmission(Guid Policy, HashSet<Guid> Retained, HashSet<Guid> Completed,
        Guid[] Additions, HashSet<Guid> Membership, List<WorkItemDependency> Edges, decimal? Capacity);

    public async Task<Wire.WorkSprintExecutionResponse> ReplanAsync(Guid organizationId, Guid applicationUserId,
        Wire.ReplanWorkSprintRequest request, CancellationToken cancellationToken = default)
    {
        ValidateIdempotencyKey(request.IdempotencyKey);
        var ct = cancellationToken;
        var board = request.BoardId;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var manager = await RequireManagerAsync(organizationId, board, applicationUserId, ct);
        var run = await LoadExecutionAsync(organizationId, board, request.SprintId, ct)
            ?? throw new KeyNotFoundException("Sprint execution not found.");
        const string eventType = "sprint.execution.replanned";
        var receipt = new { manager.Id, request };
        var prior = await db.WorkOrchestrationEvents.AsNoTracking().SingleOrDefaultAsync(e =>
            e.OrganizationId == organizationId && e.EventType == eventType && e.IdempotencyKey == request.IdempotencyKey, ct);
        if (prior != null)
        {
            if (prior.SprintExecutionId != run.Id || !JsonElement.DeepEquals(JsonSerializer.SerializeToElement(receipt, JsonOptions),
                    JsonSerializer.Deserialize<JsonElement>(prior.DataJson)))
                throw new DbUpdateConcurrencyException("This replan key already identifies another command.");
            return ToResponse(run);
        }

        var sprint = await db.WorkSprints.SingleAsync(s => s.Id == run.SprintId && s.BoardId == board && s.OrganizationId == organizationId, ct);
        if (run.Status != WorkSprintExecutionStatus.Active || sprint.Status != WorkSprintStatus.Active ||
            run.Id != request.ExecutionId || run.Revision != request.ExpectedExecutionRevision ||
            sprint.Revision != request.ExpectedSprintRevision)
            throw new DbUpdateConcurrencyException("Refresh the active sprint and its execution before replanning.");
        if (request.Inputs is not { Count: > 0 } || request.Inputs.Any(e => e == null || e.ConsumerId == e.SourceId) ||
            request.Inputs.DistinctBy(e => (e.ConsumerId, e.SourceId)).Count() != request.Inputs.Count)
            throw new ArgumentException("Supply distinct dependencies between different tickets.");
        var current = run.Items.ToDictionary(i => i.WorkItemId);
        if (!current.TryGetValue(request.BlockedItemId, out var stopped) ||
            stopped.Status != WorkItemExecutionStatus.Blocked || stopped.WorkItem?.Status != WorkTaskStatus.Blocked)
            throw new InvalidOperationException("Replan the current blocked ticket in this sprint.");
        var policy = await db.WorkOrchestrationPolicyRevisions.AsNoTracking().Include(p => p.Stages)
            .Include(p => p.Transitions).SingleAsync(p => p.Id == run.PolicyRevisionId, ct);
        var stage = WorkOrchestrationBoardState.CurrentStage(stopped);
        var last = stage.Attempts.MaxBy(a => a.Attempt);
        if (stage.StageType != WorkOrchestrationStageType.AgentExecution || stage.Status != WorkStageExecutionStatus.Blocked ||
            last == null || last.Id != request.ExpectedAttemptId || last.Status != WorkExecutionAttemptStatus.Completed ||
            stage.Attempts.Count >= policy.Stages.Single(s => s.Key == WorkOrchestrator.PolicyKey(stage)).MaximumAttempts ||
            stage.LastOutcomeCode != "blocked" || last.ResultJson is null ||
            JsonSerializer.Deserialize<Wire.WorkExecutionOutcomeV1>(last.ResultJson, JsonOptions) is not
                { Disposition: Wire.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked" } outcome ||
            outcome.StageExecutionId != stage.Id || outcome.AttemptId != last.Id ||
            outcome.Diagnostics?.Contains(Wire.WorkExecutionDiagnostics.DecisionRequired) == true ||
            stopped.WorkItem.WaitingDependencyJson != null ||
            stopped.Stages.Any(s => s != stage && s.StageType != WorkOrchestrationStageType.Queue))
            throw new InvalidOperationException("Replanning needs the original blocked worker attempt with retries remaining.");

        var ids = request.Inputs.SelectMany(e => new[] { e.ConsumerId, e.SourceId }).Concat(current.Keys).Distinct().ToArray();
        var tickets = await db.CoreWorkTasks.Include(t => t.Dependencies).Include(t => t.StageAssignments)
            .Where(t => ids.Contains(t.Id) && t.OrganizationId == organizationId && t.BoardId == board &&
                t.IsExecutable && t.ArchivedAt == null).ToDictionaryAsync(t => t.Id, ct);
        if (tickets.Count != ids.Length || current.Values.Any(i => tickets[i.WorkItemId].SprintId != sprint.Id ||
            i.Status == WorkItemExecutionStatus.Cancelled ||
            (i.Status == WorkItemExecutionStatus.Completed) != (tickets[i.WorkItemId].Status == WorkTaskStatus.Completed)))
            throw new InvalidOperationException("The tickets no longer match this board and execution.");
        var additions = tickets.Values.Where(t => !current.ContainsKey(t.Id) && t.Status != WorkTaskStatus.Completed).ToArray();
        if (additions.Any(t => t.Kind is not (WorkItemKind.Task or WorkItemKind.Bug) ||
            t.Status != WorkTaskStatus.Ready || t.SprintId != null && t.SprintId != sprint.Id ||
            t.IsQaTrackingDefect || t.ClaimEventId.HasValue || t.WaitingDependencyJson != null))
            throw new InvalidOperationException("Use ready, unclaimed prerequisite tasks or bugs from this board.");
        var added = additions.Select(t => t.Id).ToArray();
        if (await db.WorkItemExecutions.AnyAsync(i => added.Contains(i.WorkItemId) &&
            (i.SprintExecution!.Status == WorkSprintExecutionStatus.Active || i.SprintExecution.Status == WorkSprintExecutionStatus.Paused), ct))
            throw new InvalidOperationException("A prerequisite already belongs to a live execution.");

        static bool CanLinkPending(WorkItemExecution node)
        {
            if (node.Status != WorkItemExecutionStatus.Pending) return false;
            var waiting = WorkOrchestrationBoardState.CurrentStage(node);
            return waiting.Status == WorkStageExecutionStatus.Pending && waiting.Attempts.Count == 0 ||
                waiting.Status == WorkStageExecutionStatus.Backoff &&
                waiting.LastOutcomeCode == CSweet.Agent.SDK.WorkInputRequest.OutcomeCode;
        }

        var edges = new List<WorkItemDependency>();
        foreach (var input in request.Inputs)
        {
            var consumer = tickets[input.ConsumerId];
            var source = tickets[input.SourceId];
            if (consumer.Revision != input.ConsumerRevision || source.Revision != input.SourceRevision)
                throw new DbUpdateConcurrencyException("Refresh the changed dependency before replanning.");
            if (consumer.Status == WorkTaskStatus.Completed ||
                current.TryGetValue(consumer.Id, out var node) && node != stopped && !CanLinkPending(node))
                throw new InvalidOperationException("Cannot change dependencies on started or completed work.");
            if (!consumer.Dependencies.Any(d => d.DependsOnWorkItemId == source.Id))
                edges.Add(new() { WorkItemId = consumer.Id, DependsOnWorkItemId = source.Id });
        }
        var graph = tickets.Values.SelectMany(t => t.Dependencies).Concat(edges)
            .Where(e => tickets[e.WorkItemId].Status != WorkTaskStatus.Completed).ToList();
        foreach (var item in run.Items)
            if (WorkOrchestrator.CurrentInputSource(item) is Guid source)
                graph.Add(new() { WorkItemId = item.WorkItemId, DependsOnWorkItemId = source });
        var members = current.Keys.Concat(added).ToHashSet();
        if (HasDependencyCycle(members, graph)) throw new InvalidOperationException("The replan would create a dependency cycle.");
        var required = new HashSet<Guid> { stopped.WorkItemId };
        while (true)
        {
            var count = required.Count;
            required.UnionWith(graph.Where(e => required.Contains(e.WorkItemId)).Select(e => e.DependsOnWorkItemId).ToList());
            if (count == required.Count) break;
        }
        if (edges.Any(e => !required.Contains(e.WorkItemId) && !required.Contains(e.DependsOnWorkItemId)) ||
            added.Any(id => !required.Contains(id)) ||
            !edges.Any(e => e.WorkItemId == stopped.WorkItemId && tickets[e.DependsOnWorkItemId].Status != WorkTaskStatus.Completed))
            throw new InvalidOperationException("Add an unfinished prerequisite of the blocked ticket, not unrelated scope.");
        if (request.RevisedCapacityPoints.HasValue && manager.AgentInstallationId is Guid installation)
        {
            // An agent may extend its own recorded scope total only. A later capacity edit takes precedence.
            var result = await db.WorkSprintMutationReceipts.AsNoTracking().Where(r =>
                r.OrganizationId == organizationId && r.ResourceId == sprint.Id &&
                r.ActorKind == CSweet.Domain.Security.GrantSubjectKind.AgentInstallation &&
                r.ActorSubjectId == installation && r.Action == WorkSprintActions.ManageCapacity &&
                r.IdempotencyKey == request.PreviousCapacityKey).Select(r => r.ResultJson).SingleOrDefaultAsync(ct);
            if (result == null || JsonSerializer.Deserialize<Wire.WorkSprint>(result, JsonOptions) is not { } previous ||
                previous.Status != "Planned" || previous.Revision + 1 != sprint.Revision ||
                previous.CapacityPoints != sprint.CapacityPoints || previous.PlannedPoints != sprint.CapacityPoints)
                throw new InvalidOperationException("Review the current capacity with the board manager before increasing it.");
        }
        if (request.RevisedCapacityPoints is decimal capacity &&
            (capacity is <= 0 or > 999999.99m || capacity != members.Sum(id => tickets[id].EstimatePoints ?? 0) || capacity <= sprint.CapacityPoints))
            throw new InvalidOperationException("A capacity increase must match the reviewed sprint total.");
        if ((request.RevisedCapacityPoints ?? sprint.CapacityPoints) > 0 && additions.Any(t => t.EstimatePoints is null))
            throw new InvalidOperationException("Estimate new prerequisites before changing a capacity-bound sprint.");
        var admission = new ActiveAdmission(policy.Id, current.Keys.ToHashSet(),
            current.Values.Where(i => i.Status == WorkItemExecutionStatus.Completed).Select(i => i.WorkItemId).ToHashSet(),
            added, members, edges, request.RevisedCapacityPoints);
        var check = await PreflightCoreAsync(organizationId, board, sprint.Id, manager.Id, ct, admission);
        if (!check.IsValid) throw new WorkOrchestrationValidationException(check.Errors);

        var now = timeProvider.GetUtcNow();
        db.WorkItemDependencies.AddRange(edges);
        foreach (var ticket in additions) ticket.SprintId = sprint.Id;
        foreach (var id in added.Concat(edges.Select(e => e.WorkItemId)).Distinct())
        {
            tickets[id].Revision++;
            tickets[id].UpdatedAt = now;
        }
        AdmitItems(run, policy, additions, manager.Id, now, true);
        // Keep the original attempt and stage. Only dependency completion opens the next attempt.
        stopped.Status = WorkItemExecutionStatus.Pending;
        stopped.BlockedReason = null;
        stopped.UpdatedAt = now;
        stage.Status = WorkStageExecutionStatus.Backoff;
        stage.LastOutcomeCode = WorkOrchestrator.ReplanWait;
        stage.LastError = null;
        stage.RetryAt = null;
        stage.UpdatedAt = now;
        stopped.WorkItem.BlockReason = stage.LastSummary = "Waiting for " + string.Join(", ",
            graph.Where(e => e.WorkItemId == stopped.WorkItemId && members.Contains(e.DependsOnWorkItemId) &&
                tickets[e.DependsOnWorkItemId].Status != WorkTaskStatus.Completed)
            .Select(e => tickets[e.DependsOnWorkItemId].Identifier).Distinct().Order());
        sprint.CapacityPoints = request.RevisedCapacityPoints ?? sprint.CapacityPoints;
        sprint.UpdatedAt = run.UpdatedAt = now;
        sprint.Revision++;
        run.Revision++;
        AddEvent(organizationId, board, run.Id, stopped.Id, stage.Id, last.Id, eventType, receipt, request.IdempotencyKey);
        await WorkOrchestrationBoardState.QueueSprintChangedAsync(db, sprint, eventType, now, ct);
        await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, run, now, ct);
        await tx.CommitAsync(ct);
        WorkItemDiscussion.SignalOrchestration();
        return ToResponse(run);
    }
}
