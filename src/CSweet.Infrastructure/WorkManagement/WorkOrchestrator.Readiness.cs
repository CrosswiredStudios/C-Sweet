using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    // Fill one slot per available worker before queuing another lease for the same worker.
    // A high-priority task still wins. Break ties in favor of work that releases other tasks.
    internal static Dictionary<Guid, int> DownstreamCounts(WorkSprintExecution run)
    {
        var downstream = new Dictionary<Guid, int>();
        foreach (var item in run.Items.Where(i => i.Status is WorkItemExecutionStatus.Pending or WorkItemExecutionStatus.Running))
        {
            var sources = item.WorkItem!.Dependencies.Select(d => d.DependsOnWorkItemId).ToHashSet();
            if (CurrentInputSource(item) is { } runtime) sources.Add(runtime);
            foreach (var source in sources)
                downstream[source] = downstream.GetValueOrDefault(source) + 1;
        }
        return downstream;
    }

    internal static List<WorkStageExecution> OrderReadyWork(WorkSprintExecution run,
        IEnumerable<WorkStageExecution> ready, DateTimeOffset? now = null)
    {
        var downstream = DownstreamCounts(run);
        var active = run.Items.SelectMany(i => i.Stages).Where(s => s.AgentInstallationId.HasValue &&
            s.Status is WorkStageExecutionStatus.Dispatching or WorkStageExecutionStatus.Running)
            .GroupBy(s => s.AgentInstallationId!.Value).ToDictionary(g => g.Key, g => g.Count());
        // An overdue cursor moves ahead of every fresh arrival. Only the
        // overdue band uses strict age, so peers retain worker distribution,
        // downstream impact and repair preference.
        DateTimeOffset? Deadline(WorkStageExecution s)
        {
            var since = s.CreatedAt == default ? s.ItemExecution!.WorkItem!.CreatedAt : s.CreatedAt;
            if (!now.HasValue || since == default) return null;
            return since <= now.Value.AddMinutes(-5) ? since : null;
        }
        var queues = ready.GroupBy(s => new { Aged = Deadline(s), s.ItemExecution!.WorkItem!.Priority, s.AgentInstallationId });
        // Reduce the window for another target advance when priority, load and
        // dependency impact are tied. Never hold a worker idle for a repair.
        static bool Repair(WorkStageExecution s) =>
            s.StageKey is "development" or "specialist-execution" or "technical-review" &&
            TaskIntegrationWorkActionExecutor.PreviousConflict(s) is not null;
        return queues.SelectMany(group => group
            .OrderByDescending(s => downstream.GetValueOrDefault(s.ItemExecution!.WorkItemId))
            .ThenByDescending(Repair)
            .ThenBy(s => s.ItemExecution!.WorkItem!.BoardRank)
            .ThenBy(s => s.ItemExecution!.WorkItem!.CreatedAt)
            .ThenBy(s => s.ItemExecution!.ItemIdentifier, StringComparer.Ordinal)
            .Select((stage, index) => new { stage, group.Key.Aged, group.Key.Priority,
                load = index + active.GetValueOrDefault(group.Key.AgentInstallationId.GetValueOrDefault()),
                unlocks = downstream.GetValueOrDefault(stage.ItemExecution!.WorkItemId) }))
            .OrderByDescending(x => x.Aged.HasValue).ThenBy(x => x.Aged)
            .ThenByDescending(x => x.Priority).ThenBy(x => x.load).ThenByDescending(x => x.unlocks)
            .ThenByDescending(x => Repair(x.stage))
            .ThenBy(x => x.stage.ItemExecution!.WorkItem!.BoardRank)
            .ThenBy(x => x.stage.ItemExecution!.WorkItem!.CreatedAt)
            .ThenBy(x => x.stage.ItemExecution!.ItemIdentifier, StringComparer.Ordinal)
            .Select(x => x.stage).ToList();
    }

    internal const string ReplanWait = "waiting-for-prerequisites";

    private void RefreshPrerequisites(WorkSprintExecution run, WorkItemExecution item, WorkStageExecution stage, DateTimeOffset now)
    {
        if (item.Status != WorkItemExecutionStatus.Pending) return;
        var waiting = stage.LastOutcomeCode == ReplanWait && stage.Status == WorkStageExecutionStatus.Backoff;
        if (!waiting && (stage.Status != WorkStageExecutionStatus.Pending || stage.LastOutcomeCode != null ||
                stage.Attempts.Count != 0 || item.WorkItem!.WaitingDependencyJson != null)) return;
        var ticket = item.WorkItem!;
        var remaining = run.Items.Where(other => other.Status != WorkItemExecutionStatus.Completed &&
            ticket.Dependencies.Any(d => d.DependsOnWorkItemId == other.WorkItemId))
            .OrderBy(other => other.WorkItem!.Identifier).ToList();
        if (remaining.Count > 0)
        {
            var reason = "Waiting for " + string.Join(", ", remaining.Select(i =>
                string.IsNullOrEmpty(i.ItemIdentifier) ? i.WorkItem!.Identifier : i.ItemIdentifier));
            if (remaining.Any(i => i.Status is WorkItemExecutionStatus.Cancelled or WorkItemExecutionStatus.Failed))
                reason += ". The board manager must replace the prerequisite, change scope or cancel this work.";
            if (waiting && reason == ticket.BlockReason) return;
            stage.LastOutcomeCode = ReplanWait;
            stage.Status = WorkStageExecutionStatus.Backoff;
            stage.LastSummary = ticket.BlockReason = reason;
        }
        else
        {
            if (!waiting) return;
            stage.Status = WorkStageExecutionStatus.Pending;
            stage.LastOutcomeCode = stage.LastSummary = ticket.BlockReason = null;
            AddEvent(run, item.Id, stage.Id, null, "stage.prerequisites.completed", new { item.WorkItemId });
        }
        stage.UpdatedAt = item.UpdatedAt = ticket.UpdatedAt = now;
        ticket.Revision++;
        run.Revision++;
    }

    internal static Guid? CurrentInputSource(WorkItemExecution item) =>
        item.Stages.Any(s => s.StageKey == item.CurrentStageKey && s.Traversal == item.Traversal &&
            s.LastOutcomeCode == CSweet.Agent.SDK.WorkInputRequest.OutcomeCode) &&
        ReadInput(item.WorkItem!) is { Request: { WaitForCompletion: true } request } ? request.SourceItemId : null;

    // Re-read the same source evidence at start and immediately before creating a lease.
    internal static async Task<IReadOnlyList<Shared.WorkExecutionEvidence>> ReadPrerequisitesAsync(
        CSweetDbContext db, WorkBoard board, Shared.WorkItemPlanningSpecification? planning, Guid[] sources, bool includeCode, CancellationToken ct)
    {
        var plan = await ValidatePlanningPackageAsync(db, board.OrganizationId, board, planning?.ArtifactPackageDigest, ct);
        var inputs = await ReadDependencyEvidenceAsync(db, board.OrganizationId, board, sources, ct, includeCode, includeQualityReceipts: true);
        return [.. plan, .. inputs];
    }

    private const string PrerequisiteHold = "prerequisite-unavailable";

    private async Task HoldPrerequisiteAsync(WorkSprintExecution run, WorkStageExecution stage, DateTimeOffset now,
        string reason, CancellationToken ct)
    {
        var item = stage.ItemExecution!;
        var ticket = item.WorkItem!;
        if (stage.LastOutcomeCode == PrerequisiteHold && stage.LastSummary == reason) return;
        // A missing source must not overwrite a pending reply or compute continuation.
        if (stage.LastOutcomeCode is CSweet.Agent.SDK.WorkInputRequest.OutcomeCode or "awaiting-compute" or ComputePreparationWait)
        {
            if (stage.LastOutcomeCode == CSweet.Agent.SDK.WorkInputRequest.OutcomeCode && ReadInput(ticket) is { } input)
                StopInput(run, stage, input, reason, now);
            else Block(stage, reason, now);
            return;
        }
        stage.LastOutcomeCode = PrerequisiteHold;
        stage.LastSummary = ticket.WaitingReason = reason;
        stage.UpdatedAt = item.UpdatedAt = ticket.UpdatedAt = now;
        ticket.Revision++;
        run.Revision++;
        AddEvent(run, item.Id, stage.Id, null, "stage.prerequisite.missing", new { reason });
        await NotifyOwnerAsync(run, stage, "prerequisite", now, ct);
    }
}
