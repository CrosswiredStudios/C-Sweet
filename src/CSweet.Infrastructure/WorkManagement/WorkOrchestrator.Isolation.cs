using System.Runtime.CompilerServices;
using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    internal const string Faulted = "orchestration-fault";

    private async IAsyncEnumerable<Guid> CandidatesAsync(Guid executionId, Step step,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var query = db.WorkItemExecutions.AsNoTracking().Where(i => i.SprintExecutionId == executionId &&
            i.Status != WorkItemExecutionStatus.Completed && i.Status != WorkItemExecutionStatus.Cancelled &&
            (step == Step.Accept && i.CurrentStageKey == Shared.ReviewVerification.Stage ||
             !i.Stages.Any(s => s.StageKey == i.CurrentStageKey && s.Traversal == i.Traversal && s.LastOutcomeCode == Faulted)));
        query = step switch
        {
            Step.Recover => query.Where(i => i.Status == WorkItemExecutionStatus.Blocked ||
                i.Status == WorkItemExecutionStatus.Failed || i.Stages.Any(s => s.LastOutcomeCode == "build-repair")),
            Step.Accept => query.Where(i => i.Stages.Any(s => s.Attempts.Any(a =>
                a.Status == WorkExecutionAttemptStatus.Pending || a.Status == WorkExecutionAttemptStatus.Running))),
            Step.Advance => query.Where(i => i.Status == WorkItemExecutionStatus.Pending &&
                i.Stages.Any(s => s.StageKey == i.CurrentStageKey && s.Traversal == i.Traversal &&
                    (s.Status == WorkStageExecutionStatus.Backoff && s.RetryAt != null ||
                     s.Status == WorkStageExecutionStatus.Pending &&
                     (s.StageType == WorkOrchestrationStageType.Queue || s.StageType == WorkOrchestrationStageType.Terminal) &&
                     // A stopped prerequisite cannot advance this cursor. Leave the
                     // independent readiness pass to record or clear the wait.
                     !i.WorkItem!.Dependencies.Any(link => db.WorkItemExecutions.Any(source =>
                         source.SprintExecutionId == executionId && source.WorkItemId == link.DependsOnWorkItemId &&
                         (source.Status == WorkItemExecutionStatus.Cancelled || source.Status == WorkItemExecutionStatus.Failed)))))),
            Step.Trusted => query.Where(i => i.Stages.Any(s => s.StageKey == i.CurrentStageKey &&
                s.Traversal == i.Traversal && s.StageType == WorkOrchestrationStageType.TrustedPlatformAction)),
            _ => query
        };

        Guid? after = null;
        while (true)
        {
            var page = await query.Where(i => after == null || i.Id.CompareTo(after.Value) > 0)
                .OrderBy(i => i.Id).Select(i => i.Id).Take(PageSize).ToArrayAsync(ct);
            foreach (var id in page) yield return id;
            if (page.Length < PageSize) yield break;
            after = page[^1];
        }
    }

    // Use the scoped context shared by the inbox and trusted executors, with a fresh
    // identity map for every unit. Never reuse tracked state after a rollback.
    private Task<WorkSprintExecution?> ReadExecutionAsync(Guid id, CancellationToken ct, Guid? only = null)
    {
        db.ChangeTracker.Clear();
        return db.WorkSprintExecutions
            .Include(e => e.Items.Where(i => only == null || i.Id == only)).ThenInclude(i => i.WorkItem)!.ThenInclude(t => t!.Dependencies)
            .Include(e => e.Items.Where(i => only == null || i.Id == only)).ThenInclude(i => i.Stages).ThenInclude(s => s.Attempts)
            .SingleOrDefaultAsync(e => e.Id == id && (e.Status == WorkSprintExecutionStatus.Active ||
                e.Status == WorkSprintExecutionStatus.AwaitingAcceptance), ct);
    }

    private async Task ObserveWinnerAsync(Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var winner = await db.WorkSprintExecutions.AsNoTracking().Where(e => e.Id == id)
            .Select(e => new { e.Status, e.Revision }).SingleOrDefaultAsync(ct);
        logger.LogDebug("Concurrent sprint update {ExecutionId} now at {Revision} ({Status}).", id, winner?.Revision, winner?.Status);
    }

    private static WorkStageExecution? FindStage(WorkItemExecution item) =>
        item.Stages.SingleOrDefault(s => s.StageKey == item.CurrentStageKey && s.Traversal == item.Traversal);

    private static bool IsDispatchable(WorkStageExecution stage) =>
        stage.Status == WorkStageExecutionStatus.Pending &&
        (stage.StageType == WorkOrchestrationStageType.AgentExecution ||
         stage.StageType == WorkOrchestrationStageType.MemberExecution &&
         stage.PrincipalKind == WorkOrchestrationPrincipalKind.AgentInstallation);

    // An outbox or tracking update can hit its unique index before EF writes the
    // execution revision. Provider calls can outlive a transaction. Workers must
    // claim the item before reading its cursor, including integration preflight.
    private sealed class ItemClaim(CSweet.Infrastructure.Persistence.CSweetDbContext context, string key) : IAsyncDisposable
    {
        public static async Task<ItemClaim?> TryAcquireAsync(CSweet.Infrastructure.Persistence.CSweetDbContext context,
            Guid item, CancellationToken ct)
        {
            var key = "sprint-item:" + item.ToString("N");
            await context.Database.OpenConnectionAsync(ct);
            try
            {
                if (await context.Database.SqlQuery<bool>(
                    $"SELECT pg_try_advisory_lock(hashtextextended({key}, 0)) AS \"Value\"").SingleAsync(ct))
                    return new(context, key);
            }
            catch
            {
                await context.Database.CloseConnectionAsync();
                throw;
            }
            await context.Database.CloseConnectionAsync();
            return null;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await context.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_unlock(hashtextextended({key}, 0))", CancellationToken.None);
            }
            finally { await context.Database.CloseConnectionAsync(); }
        }
    }

    private sealed record Cursor(long RunRevision, Guid Policy, Guid Item, long TicketRevision, Guid? Stage,
        string Key, int Traversal, DateTimeOffset? Updated, WorkStageExecutionStatus? Status, Guid? Attempt)
    {
        internal static Cursor Read(WorkSprintExecution run, WorkItemExecution item, WorkStageExecution? stage) =>
            new(run.Revision, run.PolicyRevisionId, item.Id, item.WorkItem!.Revision, stage?.Id, item.CurrentStageKey,
                item.Traversal, stage?.UpdatedAt, stage?.Status, stage?.Attempts.MaxBy(a => a.Attempt)?.Id);
    }

    private async Task<bool> TryStepAsync(Guid id, WorkOrchestrationPolicyRevision policy, Guid itemId, Step step,
        DateTimeOffset now, CancellationToken ct, Guid? expectedStage = null)
    {
        Cursor? cursor = null;
        try
        {
            var claimRequired = db.Database.IsNpgsql();
            await using var claim = claimRequired ? await ItemClaim.TryAcquireAsync(db, itemId, ct) : null;
            if (claimRequired && claim == null) return false;
            var limited = step is Step.Recover or Step.Advance or Step.Readiness;
            var run = await ReadExecutionAsync(id, ct, limited ? itemId : null);
            if (run is not { Status: WorkSprintExecutionStatus.Active } || run.PolicyRevisionId != policy.Id ||
                run.Items.SingleOrDefault(i => i.Id == itemId) is not { } item ||
                item.Status is WorkItemExecutionStatus.Completed or WorkItemExecutionStatus.Cancelled) return false;
            var stage = FindStage(item);
            cursor = Cursor.Read(run, item, stage);
            if (step is Step.Advance or Step.Readiness)
            {
                var sources = item.WorkItem!.Dependencies.Select(d => d.DependsOnWorkItemId).ToHashSet();
                // Both a question and a completion wait need the source for an access check.
                // Only a completion wait is a scheduling dependency (CurrentInputSource).
                if (stage?.LastOutcomeCode == CSweet.Agent.SDK.WorkInputRequest.OutcomeCode &&
                    ReadInput(item.WorkItem!)?.Request.SourceItemId is { } input) sources.Add(input);
                if (sources.Count != 0)
                    await db.WorkItemExecutions.Where(i => i.SprintExecutionId == id && sources.Contains(i.WorkItemId))
                        .Include(i => i.WorkItem).LoadAsync(ct);
            }
            if (stage == null && item.Status == WorkItemExecutionStatus.Blocked &&
                await db.WorkOrchestrationEvents.AnyAsync(e => e.SprintExecutionId == id && e.ItemExecutionId == itemId &&
                    e.StageExecutionId == null && e.EventType == "stage.faulted", ct)) return false;
            if (expectedStage.HasValue && expectedStage != stage?.Id) return false;
            if (stage is null) throw new InvalidOperationException("No stage matches the current work cursor.");
            if (stage.LastOutcomeCode == Faulted && (step != Step.Accept ||
                !await RestoreExpiredVerificationAsync(run, policy, item, stage, now, ct))) return false;
            await ApplyStepAsync(step, run, policy, item, stage, now, ct);
            var current = WorkOrchestrationBoardState.CurrentStage(item);
            if (step == Step.Readiness)
            {
                WorkOrchestrationBoardState.SynchronizeAgentCard(policy, current, now);
                await WorkOrchestrationBoardState.ParkBlockedCardsAsync(db, run, now, ct, item.Id);
            }
            if (current.UpdatedAt == now && current.Status is WorkStageExecutionStatus.Blocked or WorkStageExecutionStatus.Failed)
                await NotifyOwnerAsync(run, current, current.LastError == TimeoutDiagnosis ? "timeout-diagnosis" : "stopped", now, ct);
            if (db.ChangeTracker.HasChanges())
            {
                if (run.Revision == cursor.RunRevision) run.Revision++;
                cursor = null; // Persistence errors are operational, never a reason to quarantine this stage.
                await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, run, now, ct);
            }
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is DbUpdateConcurrencyException || WorkCapacity.ConcurrentWriter(error))
        {
            await ObserveWinnerAsync(id, ct);
        }
        catch (Exception error) when (error is InvalidOperationException or JsonException or FormatException or ArgumentException &&
            cursor != null)
        {
            logger.LogError(error, "Isolated orchestration failure at {Step} on item {ItemId} in {ExecutionId}.", step, itemId, id);
            try { await RecordFaultAsync(id, cursor, step, error, now, ct); }
            catch (DbUpdateConcurrencyException) { await ObserveWinnerAsync(id, ct); }
            catch (Exception saveError) when (!ct.IsCancellationRequested)
            {
                logger.LogError(saveError, "Cannot persist fault for {ItemId}. Retaining the committed cursor.", itemId);
            }
        }
        catch (Exception error)
        {
            // Storage, provider and network failures must not turn into policy faults.
            logger.LogError(error, "Could not commit {Step} for {ItemId}. Resume from durable state on the next pulse.", step, itemId);
        }
        finally { db.ChangeTracker.Clear(); }
        return false;
    }

    private async Task ApplyStepAsync(Step step, WorkSprintExecution run, WorkOrchestrationPolicyRevision policy,
        WorkItemExecution item, WorkStageExecution stage, DateTimeOffset now, CancellationToken ct)
    {
        switch (step)
        {
            case Step.Recover:
                await RecoverReviewReadsAsync(run, policy, now, ct);
                await RecoverReviewSchemaAsync(run, policy, now, ct);
                await RecoverQaSourceAsync(run, policy, now, ct);
                await RecoverStoppedAssignmentsAsync(run, policy, now, ct);
                await RestoreBuildDiscussionAsync(run, now, ct);
                await RestoreSoftwareDiscussionAsync(run, now, ct);
                await RestoreCorrectionDiscussionAsync(run, now, ct);
                await RecoverUpdatedExecutorsAsync(run, policy, now, ct);
                await RecoverVerificationsAsync(run, policy, now, ct, item.Id);
                await RecoverTimeoutDiagnosticsAsync(run, now, ct);
                break;
            case Step.Accept:
                if (stage.Attempts.Any(a => a.Status is WorkExecutionAttemptStatus.Pending or WorkExecutionAttemptStatus.Running))
                    await ReconcileAttemptAsync(run, policy, stage, now, ct);
                break;
            case Step.Advance:
                if (stage.Status == WorkStageExecutionStatus.Backoff && stage.RetryAt <= now)
                {
                    if (stage.LastOutcomeCode == "awaiting-compute")
                    {
                        var observed = await OperationReconciliation.SprintComputeAsync(db, run, stage, ct);
                        if (observed is (Shared.WorkOperationFacts.Uncertain, null))
                        {
                            Block(stage, "The original compute request or its workspace changed. Verify its result before continuing.", now);
                            AddEvent(run, item.Id, stage.Id, null, "stage.compute.reconciliation-required", new { stage.Traversal });
                            break;
                        }
                        if (observed.Id != null && observed.State is not (Shared.WorkOperationFacts.Confirmed or Shared.WorkOperationFacts.Failed))
                        {
                            // Provider results wake this stage earlier. A missed event only costs another read.
                            stage.RetryAt = now.AddMinutes(1);
                            stage.UpdatedAt = now;
                            break;
                        }
                    }
                    stage.Status = WorkStageExecutionStatus.Pending;
                    stage.UpdatedAt = now;
                }
                if (stage.Status != WorkStageExecutionStatus.Pending || !DependenciesComplete(item, run.Items)) break;
                if (stage.StageType == WorkOrchestrationStageType.Terminal)
                    CompleteTerminal(run, stage, policy.Stages.Single(s => s.Key == PolicyKey(stage)), now);
                else if (stage.StageType == WorkOrchestrationStageType.Queue)
                    await AdvanceAsync(run, policy, stage, PlatformStageOutcomes.Ready, "Queue eligibility satisfied.", "{}", now, ct);
                break;
            case Step.Trusted:
                if (stage.StageType != WorkOrchestrationStageType.TrustedPlatformAction || !DependenciesComplete(item, run.Items)) break;
                if (TaskIntegrationWorkActionExecutor.CanRecheckBinding(stage))
                {
                    stage.LastError = item.BlockedReason = item.WorkItem!.BlockReason = null;
                    AddEvent(run, item.Id, stage.Id, stage.Attempts.Single().Id, "stage.integration.review-rechecked", new { stage.Traversal });
                }
                else if (stage.Status != WorkStageExecutionStatus.Pending) break;
                await ExecuteTrustedActionAsync(run, policy, stage, now, ct);
                break;
            case Step.Readiness:
                await ReconcileInputsAsync(run, policy, now, ct, item.Id);
                await RefreshPrerequisitesAsync(run, policy, item, stage, now, ct);
                break;
            case Step.Dispatch:
                if (!IsDispatchable(stage) || item.Status != WorkItemExecutionStatus.Pending || !DependenciesComplete(item, run.Items)) break;
                var blockers = await ProjectAssignmentBlockersAsync(run, [stage], ct);
                if (blockers.TryGetValue(stage.Id, out var blocker))
                {
                    Block(stage, blocker, now);
                    AddEvent(run, item.Id, stage.Id, null, "stage.dispatch.blocked", new { reason = blocker });
                }
                else if (await HasCapacityAsync(run, policy, stage, ct))
                {
                    var scopes = stage.StageKey is "specialist-execution" or "development"
                        ? await WorkChangeScopes.ReadAsync(db, run, ct) : new WorkChangeScopes();
                    await DispatchAsync(run, policy, stage, now, ct, scopes);
                }
                else if (stage.Attempts.Count == 0 && ReviewIntegration(policy, stage) is { } integration &&
                    !await db.WorkOrchestrationEvents.AnyAsync(e => e.StageExecutionId == stage.Id &&
                        (e.EventType == MergeCheckEvent || e.EventType == MergeCheckDeferred), ct))
                    await DispatchOrCheckAsync(run, policy, stage, now, ct, integration, false);
                break;
        }
    }

    private async Task RecordFaultAsync(Guid id, Cursor cursor, Step step, Exception error, DateTimeOffset now, CancellationToken ct)
    {
        await using var claim = db.Database.IsNpgsql() ? await ItemClaim.TryAcquireAsync(db, cursor.Item, ct) : null;
        if (db.Database.IsNpgsql() && claim == null) return;
        var run = await ReadExecutionAsync(id, ct, cursor.Item);
        if (run is not { Status: WorkSprintExecutionStatus.Active } || run.Items.SingleOrDefault() is not { } item) return;
        var stage = FindStage(item);
        if (Cursor.Read(run, item, stage) != cursor) return;
        var ticket = item.WorkItem!;
        var cause = $"{step}.{error.GetType().Name}";
        var key = $"fault:{cursor.Stage ?? cursor.Item:N}:{cursor.Policy:N}:{cursor.TicketRevision}:{cause}";
        if (await db.WorkOrchestrationEvents.AnyAsync(e => e.OrganizationId == run.OrganizationId &&
                e.EventType == "stage.faulted" && e.IdempotencyKey == key, ct)) return;
        var manager = await db.WorkBoards.Where(b => b.Id == run.BoardId && b.OrganizationId == run.OrganizationId)
            .Select(b => b.ManagerOrganizationUserId).SingleOrDefaultAsync(ct);
        var faultId = Guid.NewGuid();
        var message = "This task stopped because a workflow step could not be processed. The board manager can review the workflow. Other independent tasks can continue.";
        db.WorkOrchestrationEvents.Add(new()
        {
            Id = faultId, OrganizationId = run.OrganizationId, BoardId = run.BoardId, SprintExecutionId = id,
            ItemExecutionId = item.Id, StageExecutionId = stage?.Id, AttemptId = cursor.Attempt,
            EventType = "stage.faulted", IdempotencyKey = key, OccurredAt = now,
            DataJson = JsonSerializer.Serialize(new { cursor, cause, diagnostic = faultId, owner = manager,
                remediation = "Review the pinned workflow and approve a compatible repair.", ticket.AssignmentRevision }, JsonOptions)
        });
        if (stage != null)
        {
            stage.LastOutcomeCode = Faulted;
            Block(stage, message, now);
            await NotifyOwnerAsync(run, stage, "workflow-fault", now, ct);
        }
        else
        {
            item.Status = WorkItemExecutionStatus.Blocked;
            item.BlockedReason = ticket.BlockReason = message;
            ticket.Status = WorkTaskStatus.Blocked;
        }
        ticket.Revision++;
        ticket.UpdatedAt = item.UpdatedAt = run.UpdatedAt = now;
        run.Revision++;
        await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, run, now, ct);
        logger.LogWarning("Recorded isolated workflow fault {Diagnostic} for item {ItemId}.", faultId, item.Id);
    }
}
