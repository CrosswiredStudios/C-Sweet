using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Application.Setup;
using CSweet.Application.WorkManagement;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Notifications;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator(
    CSweetDbContext db,
    AgentWorkInbox inbox,
    IAgentAttentionInvalidationService attention,
    IAgentRuntimeManager runtimes,
    IEnumerable<ITrustedWorkActionExecutor> trustedActions,
    TimeProvider timeProvider,
    ILogger<WorkOrchestrator> logger,
    CSweet.Application.SourceControl.ITrustedSourceControlHostClient? repositoryInputs = null) : IWorkOrchestrator
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private const int PageSize = 64;

    public async Task PulseAsync(CancellationToken cancellationToken = default)
    {
        Guid? after = null;
        while (true)
        {
            var executions = await db.WorkSprintExecutions.AsNoTracking()
                .Where(x => (x.Status == WorkSprintExecutionStatus.Active || x.Status == WorkSprintExecutionStatus.AwaitingAcceptance)
                    && (after == null || x.Id.CompareTo(after.Value) > 0))
                .OrderBy(x => x.Id).Select(x => x.Id).Take(PageSize).ToArrayAsync(cancellationToken);
            foreach (var id in executions)
            {
                try
                {
                    await ReconcileExecutionAsync(id, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (DbUpdateConcurrencyException)
                {
                    await ObserveWinnerAsync(id, cancellationToken);
                }
                catch (Exception error)
                {
                    logger.LogError(error, "Board orchestration reconciliation failed for sprint execution {ExecutionId}.", id);
                }
                finally { db.ChangeTracker.Clear(); }
            }
            if (executions.Length < PageSize) return;
            after = executions[^1];
        }
    }

    internal static async Task QueueSprintWakeAsync(CSweetDbContext db, WorkSprintExecution execution, CSweet.Domain.WorkManagement.WorkSprint sprint,
        string action, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var board = await db.WorkBoards.AsNoTracking().SingleAsync(x => x.Id == execution.BoardId && x.OrganizationId == execution.OrganizationId, cancellationToken);
        if (board.WorkstreamId is { } projectId)
        {
            Guid? recipient = null;
            if (action == "started")
            {
                recipient = await db.CoreOrganizationUsers.AsNoTracking().Where(u => u.OrganizationId == execution.OrganizationId &&
                    u.Id == board.ManagerOrganizationUserId && u.EmployeeType == EmployeeType.Agent)
                    .Select(u => u.AgentInstallationId).SingleOrDefaultAsync(cancellationToken);
                if (recipient is null) return;
            }
            var wake = new Shared.GenericResourceEvent(Guid.NewGuid(), now,
                new(execution.OrganizationId, projectId, board.TeamId, board.Id, null, null, null, execution.Id, null, null),
                "Sprint", sprint.Id, sprint.Revision, "work-sprint", action,
                JsonSerializer.SerializeToElement(new { executionId = execution.Id }, JsonOptions));
            db.AgentPlatformEventOutbox.Add(new() { Id = Guid.NewGuid(), OrganizationId = execution.OrganizationId,
                TargetInstallationId = recipient, EventType = Shared.WorkstreamEventNames.SprintChangedV1, DataJson = JsonSerializer.Serialize(wake, JsonOptions),
                IdempotencyKey = $"sprint-{action}:{sprint.Id:N}:{sprint.Revision}", OccurredAt = now, NextAttemptAt = now });
        }
    }

    // Each pass sees committed results from the preceding pass. A newly created stage
    // never enters the set currently being enumerated.
    private enum Step { Recover, Accept, Advance, Trusted, Readiness, Dispatch }

    private async Task ReconcileExecutionAsync(Guid executionId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        // Wake checks compare committed timestamps. PostgreSQL stores microseconds.
        if (db.Database.IsNpgsql()) now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        var initial = await ReadExecutionAsync(executionId, cancellationToken);
        if (initial is null) return;
        if (initial.Status == WorkSprintExecutionStatus.AwaitingAcceptance &&
            initial.Items.Any(x => x.Status is not (WorkItemExecutionStatus.Completed or WorkItemExecutionStatus.Cancelled)))
            throw new InvalidOperationException("A sprint awaiting corrective acceptance contains unfinished execution.");
        var policy = await db.WorkOrchestrationPolicyRevisions.AsNoTracking()
            .Include(x => x.Stages).Include(x => x.Transitions)
            .SingleAsync(x => x.Id == initial.PolicyRevisionId, cancellationToken);
        var deferred = new HashSet<Guid>();
        if (initial.Status == WorkSprintExecutionStatus.Active)
        {
            foreach (var step in new[] { Step.Recover, Step.Accept, Step.Advance, Step.Trusted, Step.Readiness })
            {
                await foreach (var id in CandidatesAsync(executionId, step, cancellationToken))
                {
                    if (!deferred.Contains(id) &&
                        !await TryStepAsync(executionId, policy, id, step, now, cancellationToken))
                        deferred.Add(id);
                }
            }
        }

        var execution = await ReadExecutionAsync(executionId, cancellationToken);
        if (execution is null || execution.PolicyRevisionId != policy.Id) return;
        if (execution.Items.All(x => x.Status is WorkItemExecutionStatus.Completed or WorkItemExecutionStatus.Cancelled))
        {
            // Serialize just the join, after every independent transition has committed.
            await using var join = db.Database.IsNpgsql() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
            if (join != null)
            {
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({"sprint-join:" + executionId}, 0))", cancellationToken);
                execution = await ReadExecutionAsync(executionId, cancellationToken);
                if (execution == null || execution.PolicyRevisionId != policy.Id ||
                    execution.Items.Any(i => i.Status is not (WorkItemExecutionStatus.Completed or WorkItemExecutionStatus.Cancelled))) return;
            }
            var sprint = await db.WorkSprints.SingleAsync(x => x.Id == execution.SprintId, cancellationToken);
            var acceptance = await SprintAcceptance.ReadAsync(db, execution.OrganizationId, execution.BoardId, cancellationToken);
            if (acceptance.Pending(sprint.Id))
            {
                if (execution.Status == WorkSprintExecutionStatus.AwaitingAcceptance) return;
                if (execution.Status == WorkSprintExecutionStatus.Active && acceptance.HasAssignedCorrection(sprint.Id))
                {
                    execution.Status = WorkSprintExecutionStatus.AwaitingAcceptance;
                    execution.UpdatedAt = now;
                    execution.Revision++;
                    sprint.Status = WorkSprintStatus.AwaitingAcceptance;
                    sprint.UpdatedAt = now;
                    sprint.Revision++;
                    AddEvent(execution, null, null, null, "sprint.correction.assigned", new { execution.SprintId });
                    await WorkOrchestrationBoardState.QueueSprintChangedAsync(db, sprint, "sprint.correction.assigned", now, cancellationToken);
                    await QueueSprintWakeAsync(db, execution, sprint, "correction-assigned", now, cancellationToken);
                }
                else if (!await db.WorkOrchestrationEvents.AnyAsync(e => e.SprintExecutionId == execution.Id &&
                    e.EventType == "sprint.awaiting-acceptance", cancellationToken))
                {
                    execution.Revision++;
                    sprint.UpdatedAt = now;
                    sprint.Revision++;
                    AddEvent(execution, null, null, null, "sprint.awaiting-acceptance", new { execution.SprintId });
                    await WorkOrchestrationBoardState.QueueSprintChangedAsync(db, sprint, "sprint.awaiting-acceptance", now, cancellationToken);
                }
                await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
                if (join != null) await join.CommitAsync(cancellationToken);
                return;
            }
            execution.Status = WorkSprintExecutionStatus.Completed;
            execution.CompletedAt = now; execution.UpdatedAt = now; execution.Revision++;
            sprint.Status = WorkSprintStatus.Completed; sprint.CompletedAt = now; sprint.UpdatedAt = now; sprint.Revision++;
            await WorkSprintSnapshotFactory.EnsureAsync(db, sprint, cancellationToken);
            AddEvent(execution, null, null, null, "sprint.execution.completed", new { execution.SprintId });
            await WorkOrchestrationBoardState.QueueSprintChangedAsync(db, sprint, "sprint.completed", now, cancellationToken);
            await QueueSprintWakeAsync(db, execution, sprint, "completed", now, cancellationToken);
            await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
            if (join != null) await join.CommitAsync(cancellationToken);
            return;
        }

        if (execution.Status != WorkSprintExecutionStatus.Active) return;
        var candidates = OrderReadyWork(execution, execution.Items
            .Where(item => !deferred.Contains(item.Id) && item.Status == WorkItemExecutionStatus.Pending &&
                DependenciesComplete(item, execution.Items))
            .Select(item => FindStage(item)).OfType<WorkStageExecution>().Where(IsDispatchable));
        var scopes = candidates.Any(s => s.StageKey is "specialist-execution" or "development")
            ? await WorkChangeScopes.ReadAsync(db, execution, cancellationToken) : new WorkChangeScopes();
        foreach (var stage in scopes.PreferIndependent(candidates))
            await TryStepAsync(executionId, policy, stage.ItemExecutionId!.Value, Step.Dispatch, now, cancellationToken, stage.Id);

        execution = await ReadExecutionAsync(executionId, cancellationToken);
        if (execution is null || execution.Status != WorkSprintExecutionStatus.Active || execution.PolicyRevisionId != policy.Id) return;
        foreach (var stage in execution.Items.SelectMany(x => x.Stages).Where(x =>
                     x.UpdatedAt == now &&
                     x.StageKey.Contains("development", StringComparison.OrdinalIgnoreCase) &&
                     x.Status is WorkStageExecutionStatus.Blocked or WorkStageExecutionStatus.Failed))
            await InvalidateArchitectsAsync(
                execution, "work.development-blocked", stage.Id, cancellationToken);
        foreach (var item in execution.Items.Where(x =>
                     x.Stages.Count(s => s.StageKey.Contains("quality", StringComparison.OrdinalIgnoreCase)) >= 2 &&
                     x.Stages.Any(s => s.CreatedAt == now &&
                         s.StageKey.Contains("quality", StringComparison.OrdinalIgnoreCase))))
            await InvalidateArchitectsAsync(
                execution, "work.qa-rework-repeated", item.Id, cancellationToken);
        await WakeDecisionMakersAsync(execution, now, cancellationToken);

        // Act only on committed outcomes. Re-reading the stopped cursor also handles
        // a restart after the QA result committed but before the defect was filed.
        if (execution.Items.Any(i => i.Status == WorkItemExecutionStatus.Blocked) &&
            execution.Items.All(i => i.Status is WorkItemExecutionStatus.Completed or WorkItemExecutionStatus.Blocked
                or WorkItemExecutionStatus.Failed or WorkItemExecutionStatus.Cancelled))
        {
            var service = new WorkOrchestrationService(db, timeProvider,
                new Security.ScopedActionAuthorizationService(db), repositoryInputs);
            foreach (var item in execution.Items.Where(i => i.Status == WorkItemExecutionStatus.Blocked && FindStage(i) is { LastOutcomeCode: not Faulted }).ToArray())
                if (await service.RecoverQaDefectAsync(execution, item, inbox, cancellationToken) != null)
                    break;
        }
    }

    /// <summary>
    /// Work that just stopped on an agent's decision wakes that agent now instead of waiting for its next
    /// periodic attention review (five minutes by default), so a finished ticket reaches review, and the
    /// tickets that depend on it reach their owners, without idle gaps. Stopped work uses NotifyOwnerAsync.
    /// </summary>
    private async Task WakeDecisionMakersAsync(
        WorkSprintExecution execution, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var stages = execution.Items.SelectMany(x => x.Stages).ToList();
        var approvers = stages.Where(x => x.CreatedAt == now &&
                x.StageType == WorkOrchestrationStageType.ManagerApproval && x.OrganizationUserId.HasValue)
            .Select(x => (UserId: x.OrganizationUserId!.Value, StageId: x.Id)).ToList();
        if (approvers.Count == 0) return;
        var wakes = approvers.Select(x => (x.UserId, Category: "work.approval-requested", Correlation: x.StageId)).ToList();
        var userIds = wakes.Select(x => x.UserId).Distinct().ToList();
        var installations = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => userIds.Contains(x.Id) && x.OrganizationId == execution.OrganizationId &&
                x.IsActive && x.AgentInstallationId != null)
            .ToDictionaryAsync(x => x.Id, x => x.AgentInstallationId!.Value, cancellationToken);
        foreach (var wake in wakes.Where(x => installations.ContainsKey(x.UserId))
                     .DistinctBy(x => (x.UserId, x.Category)))
            await attention.InvalidateAsync([installations[wake.UserId]], wake.Category, wake.Correlation, cancellationToken);
    }

    private async Task InvalidateArchitectsAsync(
        WorkSprintExecution execution,
        string category,
        Guid correlationId,
        CancellationToken cancellationToken)
    {
        var teamId = await db.WorkBoards.AsNoTracking().Where(x =>
                x.Id == execution.BoardId && x.OrganizationId == execution.OrganizationId)
            .Select(x => x.TeamId).SingleOrDefaultAsync(cancellationToken);
        if (!teamId.HasValue)
            return;
        var installations = await db.TeamMemberships.AsNoTracking().Where(x =>
                x.OrganizationId == execution.OrganizationId && x.TeamId == teamId && x.EndedAt == null &&
                x.OrganizationUser!.IsActive && x.OrganizationUser.AgentInstallationId != null &&
                x.OrganizationUser.Role != null && x.OrganizationUser.Role.Name.Contains("Architect"))
            .Select(x => x.OrganizationUser!.AgentInstallationId!.Value)
            .Distinct().ToListAsync(cancellationToken);
        if (installations.Count > 0)
            await attention.InvalidateAsync(installations, category, correlationId, cancellationToken);
    }

    private async Task ReconcileAttemptAsync(
        WorkSprintExecution execution,
        WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var attempt = stage.Attempts.Single(x => x.Status is WorkExecutionAttemptStatus.Pending or WorkExecutionAttemptStatus.Running);
        if (!attempt.AgentWorkItemId.HasValue) return;
        var state = await inbox.ReadStateAsync(attempt.AgentWorkItemId.Value, cancellationToken);
        if (state.Status == AgentWorkStatus.WaitingForBudget) return;
        if (state.Status == AgentWorkStatus.Leased)
        {
            // Reconcile retries claimed before the recovery-feedback update as well.
            // Keep historical failure evidence on the previous attempt and comment.
            if (stage.LastError is not null || stage.RetryAt is not null)
            {
                if (stage.AgentInstallationId is { } recoveringInstallationId)
                    await AgentTicketFeedback.RecordRecoveryAsync(db, stage.ItemExecution!.WorkItem!, recoveringInstallationId,
                        attempt.AgentWorkItemId.Value, now, cancellationToken);
                stage.LastError = null; stage.RetryAt = null; stage.UpdatedAt = now;
            }
            attempt.Status = WorkExecutionAttemptStatus.Running;
            attempt.StartedAt ??= now; stage.Status = WorkStageExecutionStatus.Running;
            stage.ItemExecution!.Status = WorkItemExecutionStatus.Running;
            return;
        }
        if (state.Status == AgentWorkStatus.Pending)
        {
            attempt.Status = WorkExecutionAttemptStatus.Pending;
            stage.Status = WorkStageExecutionStatus.Dispatching;
            stage.ItemExecution!.Status = WorkItemExecutionStatus.Pending;
            return;
        }
        if (state.Status == AgentWorkStatus.Cancelled)
        {
            attempt.Status = WorkExecutionAttemptStatus.Cancelled; attempt.CompletedAt = now;
            return;
        }
        if (state.Status == AgentWorkStatus.DeadLetter)
        {
            await RevokeAttemptGrantsAsync(execution, stage, now, cancellationToken);
            attempt.Status = WorkExecutionAttemptStatus.Failed; attempt.ErrorCategory = "infrastructure";
            attempt.ErrorMessage = state.Error; attempt.CompletedAt = now;
            ScheduleRetryOrFail(execution, policy, stage, state.Error ?? "Agent work was dead-lettered.", now);
            return;
        }
        if (state.Completion is { Succeeded: false, FailureCode: Shared.WorkResultContract.RejectionCode } rejected)
        {
            attempt.Status = WorkExecutionAttemptStatus.Failed;
            attempt.ErrorCategory = "validation";
            attempt.ErrorMessage = rejected.Error ?? "Invalid execution result.";
            attempt.CompletedAt = now;
            await RevokeAttemptGrantsAsync(execution, stage, now, cancellationToken);
            await RecordInvalidResultAsync(stage, attempt, attempt.ErrorMessage, now, cancellationToken);
            return;
        }
        if (state.Completion?.Succeeded != true || state.Completion.Value is not { } value)
        {
            await RevokeAttemptGrantsAsync(execution, stage, now, cancellationToken);
            attempt.Status = WorkExecutionAttemptStatus.Failed; attempt.ErrorCategory = "infrastructure";
            attempt.ErrorMessage = state.Error ?? state.Completion?.Error ?? "Agent returned no result."; attempt.CompletedAt = now;
            ScheduleRetryOrFail(execution, policy, stage, attempt.ErrorMessage, now); return;
        }
        Shared.WorkExecutionOutcomeV1? outcome;
        try { outcome = value.Deserialize<Shared.WorkExecutionOutcomeV1>(JsonOptions); }
        catch (JsonException exception)
        {
            attempt.Status = WorkExecutionAttemptStatus.Failed;
            attempt.ErrorCategory = "validation";
            attempt.ErrorMessage = $"Invalid execution result: {exception.Message}";
            attempt.CompletedAt = now;
            await RevokeAttemptGrantsAsync(execution, stage, now, cancellationToken);
            await RecordInvalidResultAsync(stage, attempt, attempt.ErrorMessage, now, cancellationToken); return;
        }
        string? error;
        if (outcome?.OutcomeCode == CSweet.Agent.SDK.WorkInputRequest.OutcomeCode)
        {
            error = await RegisterInputAsync(execution, stage, attempt, outcome, now, cancellationToken);
            if (error is null)
            {
                await RevokeAttemptGrantsAsync(execution, stage, now, cancellationToken);
                return;
            }
        }
        else if (outcome?.OutcomeCode == "awaiting-compute")
        {
            error = await AcceptComputeWaitAsync(execution, stage, attempt, outcome, now, cancellationToken);
            if (error is null) return;
        }
        else if (outcome?.OutcomeCode == ComputePreparationWait)
        {
            error = AcceptComputePreparationWait(execution, stage, attempt, outcome, now);
            if (error is null)
            {
                await RevokeAttemptGrantsAsync(execution, stage, now, cancellationToken);
                return;
            }
        }
        else if (stage.StageKey == Shared.ReviewVerification.Stage && outcome is { Disposition: Shared.WorkExecutionDispositions.Completed })
        {
            error = await AcceptMeasurementAsync(execution, policy, stage, attempt, outcome, now, cancellationToken);
            if (error is null) return;
        }
        else error = ValidateOutcome(policy, stage, attempt, outcome);
        if (error is null && outcome!.Disposition == Shared.WorkExecutionDispositions.Completed &&
            (outcome.OutcomeCode == "artifact-delivered" ||
             stage.StageKey is "development" or "specialist-execution" &&
             stage.ItemExecution!.WorkItem!.DeliverySpecificationJson is { } spec &&
             JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(spec, JsonOptions)?.DeliveryKind == "Artifact"))
            error = await WorkArtifactProof.ValidateAsync(db, execution.OrganizationId, execution.BoardId, stage,
                outcome.Output, cancellationToken);
        if (error is null)
            error = await RecordQualityValidationAsync(
                execution, stage, outcome!, now, cancellationToken);
        IntegratedCandidateResponse? resubmission = null;
        if (error is null && outcome!.Output.ValueKind == JsonValueKind.Object &&
            (outcome.Output.TryGetProperty("resubmitsIntegratedCandidate", out var resubmitFlag) ||
             outcome.Output.TryGetProperty("ResubmitsIntegratedCandidate", out resubmitFlag)) && resubmitFlag.ValueKind == JsonValueKind.True)
        {
            try { resubmission = await ValidateIntegratedResubmissionAsync(stage, outcome, cancellationToken); }
            catch (Exception exception) when (exception is InvalidOperationException or UnauthorizedAccessException or ArgumentException or JsonException)
            { error = exception.Message; }
        }
        if (error is not null)
        {
            attempt.Status = WorkExecutionAttemptStatus.Failed;
            attempt.ErrorCategory = "validation";
            attempt.ErrorMessage = error;
            attempt.CompletedAt = now;
            await RevokeAttemptGrantsAsync(execution, stage, now, cancellationToken);
            await RecordInvalidResultAsync(stage, attempt, error, now, cancellationToken); return;
        }
        attempt.Status = WorkExecutionAttemptStatus.Completed; attempt.CompletedAt = now;
        attempt.ResultJson = JsonSerializer.Serialize(outcome, JsonOptions);
        await WorkItemDiscussion.RecordSeparateFindingsAsync(db, execution, stage, attempt, outcome!, now, cancellationToken);
        if (stage.StageKey is "technical-review" or "quality" or "merge-decision" &&
            outcome!.Disposition == Shared.WorkExecutionDispositions.Completed)
            await RecordReviewDiscussionAsync(execution, policy, stage, attempt, outcome, now, cancellationToken);
        await RevokeAttemptGrantsAsync(execution, stage, now, cancellationToken);
        stage.LastOutcomeCode = outcome!.OutcomeCode; stage.LastSummary = outcome.Summary; stage.UpdatedAt = now;
        stage.LastError = outcome.Disposition is Shared.WorkExecutionDispositions.Blocked or Shared.WorkExecutionDispositions.Failed
            ? outcome.Summary : null;
        // A failed structured response contains no product judgment. Resume through normal
        // dispatch with a fresh model exchange and the reviewer's accepted section receipts.
        if (stage.StageKey == "technical-review" && IsReviewResponseFailure(outcome) &&
            RetryAttemptCount(stage) < policy.Stages.Single(s => s.Key == stage.StageKey).MaximumAttempts)
        {
            ScheduleRetryOrFail(execution, policy, stage, "The review response was invalid. Retry the unfinished review.", now);
            stage.LastOutcomeCode = "review-response-invalid";
            AddEvent(execution, stage.ItemExecutionId, stage.Id, attempt.Id, "review.response.retry-scheduled",
                new { stage.RetryAt, attempt.Attempt });
            return;
        }
        var busyOperation = await BusyQaInspectionAsync(execution, stage, attempt, outcome, cancellationToken) ? CSweet.Agent.SDK.GitWorkspaceCapabilities.Inspect :
            (await BusyReviewCallAsync(execution, stage, attempt, outcome, cancellationToken))?.Capability ??
            await BusyAuthorInspectionAsync(execution, stage, attempt, outcome, cancellationToken);
        if (busyOperation != null &&
            RetryAttemptCount(stage) < policy.Stages.Single(s => s.Key == PolicyKey(stage)).MaximumAttempts)
        {
            ScheduleRetryOrFail(execution, policy, stage, outcome.Summary, now);
            stage.LastOutcomeCode = "repository-busy";
            AddEvent(execution, stage.ItemExecutionId, stage.Id, attempt.Id, "stage.repository-busy.retry-scheduled",
                new { stage.RetryAt, operation = busyOperation });
            return;
        }
        // Resolve new measurement requests before emitting a manager incident. A retained
        // stop is reconsidered by the same checks on every subsequent reconciliation.
        if (stage.StageKey == "technical-review" && outcome.Disposition == Shared.WorkExecutionDispositions.Blocked &&
            outcome.Output.ValueKind == JsonValueKind.Object && outcome.Output.TryGetProperty("verificationRequest", out _))
        {
            Block(stage, outcome.Summary, now);
            await RecoverVerificationsAsync(execution, policy, now, cancellationToken, stage.ItemExecutionId);
            if (stage.ItemExecution!.CurrentStageKey == Shared.ReviewVerification.Stage)
            {
                AddEvent(execution, stage.ItemExecutionId, stage.Id, attempt.Id,
                    "attempt.result.accepted", new { outcome.Disposition, outcome.OutcomeCode, outcome.Summary });
                return;
            }
        }
        if (outcome.Disposition is Shared.WorkExecutionDispositions.Blocked or Shared.WorkExecutionDispositions.Failed &&
            stage.AgentInstallationId is { } installationId &&
            await AgentTicketFeedback.RecordFailureAsync(db, stage.ItemExecution!.WorkItem!, installationId,
                $"outcome:{attempt.Id:N}", "reported:" + outcome.Summary, false, now, cancellationToken,
                // A Blocked stage is never retried automatically (spec section 8), so its manager must hear now.
                awaitingManager: outcome.Disposition == Shared.WorkExecutionDispositions.Blocked,
                decisionRequired: (outcome.Diagnostics ?? []).Contains(
                    AgentTicketFeedback.DecisionRequiredDiagnostic, StringComparer.Ordinal)))
        {
            ScheduleRetryOrFail(execution, policy, stage, AgentTicketFeedback.RepeatedIssueError, now);
            return;
        }
        switch (outcome.Disposition)
        {
            case Shared.WorkExecutionDispositions.Blocked:
                stage.Status = WorkStageExecutionStatus.Blocked;
                stage.ItemExecution!.Status = WorkItemExecutionStatus.Blocked;
                stage.ItemExecution.BlockedReason = outcome.Summary;
                stage.ItemExecution.WorkItem!.Status = WorkTaskStatus.Blocked;
                stage.ItemExecution.WorkItem.BlockReason = outcome.Summary;
                break;
            case Shared.WorkExecutionDispositions.Failed:
                FailStage(stage, outcome.Summary, now); break;
            default:
                if (resubmission is not null)
                {
                    try
                    {
                        await IntegratedCandidateResubmission.QueueQaAsync(db, stage, resubmission,
                            stage.OrganizationUserId ?? stage.AgentInstallationId ?? execution.StartedByOrganizationUserId, $"resubmit:{attempt.Id:N}", outcome.Summary, now, cancellationToken);
                    }
                    catch (Exception exception) when (exception is InvalidOperationException or UnauthorizedAccessException)
                    {
                        attempt.Status = WorkExecutionAttemptStatus.Failed; attempt.ErrorCategory = "validation"; attempt.ErrorMessage = exception.Message;
                        await RecordInvalidResultAsync(stage, attempt, exception.Message, now, cancellationToken); return;
                    }
                }
                else await AdvanceAsync(execution, policy, stage, outcome.OutcomeCode, outcome.Summary,
                    outcome.Output.GetRawText(), now, cancellationToken);
                break;
        }
        AddEvent(execution, stage.ItemExecutionId, stage.Id, attempt.Id,
            "attempt.result.accepted", new { outcome.Disposition, outcome.OutcomeCode, outcome.Summary });
    }

    private async Task RecordReviewDiscussionAsync(WorkSprintExecution execution, WorkOrchestrationPolicyRevision policy, WorkStageExecution stage,
        WorkExecutionAttempt attempt, Shared.WorkExecutionOutcomeV1 outcome, DateTimeOffset now, CancellationToken token)
    {
        var integrationRework = stage.StageKey == "task-integration" &&
            stage.PlatformAction == TaskIntegrationWorkActionExecutor.ActionName && outcome.OutcomeCode == "integration_conflicts";
        if (stage.AgentInstallationId is null && !integrationRework) return;
        var author = stage.AgentInstallationId ?? stage.Id;
        var authorKind = integrationRework ? GrantSubjectKind.AutomationIdentity : GrantSubjectKind.AgentInstallation;
        var key = $"review-result:{attempt.Id:N}";
        if (await db.WorkItemComments.AnyAsync(c => c.WorkItemId == stage.ItemExecution!.WorkItemId && c.IdempotencyKey == key, token)) return;
        static string Preview(string value, int limit) => value.Length <= limit ? value :
            value[..(char.IsHighSurrogate(value[limit - 1]) ? limit - 1 : limit)].TrimEnd() + "…";
        var heading = (stage.StageKey, outcome.OutcomeCode) switch
        {
            ("technical-review", "rejected" or "changes_requested" or "failed") => "Technical review requested changes",
            ("quality", "failed") => "QA failed",
            ("quality", "rejected" or "changes_requested") => "QA requested changes",
            _ => $"{stage.StageKey}: {outcome.OutcomeCode}"
        };
        var body = $"{heading}\n\n{Preview(outcome.Summary, 500)}";
        if (integrationRework && outcome.Output.TryGetProperty("origins", out var origins) &&
            origins.Deserialize<CSweet.Contracts.SourceControl.DeliveryConflictOrigin[]>(JsonOptions) is { Length: > 0 } lines)
        {
            var excerpts = lines.OrderBy(x => x.Hunk).ThenBy(x => x.StartLine).Take(4).Select(o =>
                $"{Preview(o.Path, 80)} ({o.Side} line {o.StartLine}, {o.CommitSha[..8]}) {Preview(o.Subject, 100)}");
            body += "\n\nGit blame excerpts from the original inputs (untrusted commit subjects)\n" + string.Join("\n", excerpts);
        }
        if (stage.StageKey == "technical-review" && await LastMergeCheckAsync(stage, token) is { Resolution: { } scope } check &&
            outcome.Evidence?.Any(e => e.Kind == "commit" && e.Value == check.Source) == true &&
            outcome.Evidence.Any(e => e.Kind == "target-commit" && e.Value == check.Target))
            body += $"\n\nSuggested {scope.Level} review for conflict resolution ({check.Source[..8]} against {check.Target[..8]}). {scope.Guidance}";
        if (stage.StageKey is "technical-review" or "quality" &&
            outcome.OutcomeCode is "failed" or "rejected" or "changes_requested" &&
            TaskIntegrationRework.Transition(policy, stage, outcome.OutcomeCode) is { } transition)
        {
            var decision = WorkReworkPolicy.Evaluate(stage, transition, outcome.OutcomeCode, outcome.Output);
            var next = policy.Stages.FirstOrDefault(s => s.Key == transition.ToStageKey)?.Name;
            body += decision.Allowed
                ? $"\n\nThe next workflow stage is {Preview(string.IsNullOrWhiteSpace(next) ? transition.ToStageKey : next, 120)}."
                : $"\n\n{decision.Reason}";
        }
        if (stage.StageKey == "technical-review" && outcome.Output.ValueKind == JsonValueKind.Object &&
            outcome.Output.TryGetProperty("resolutions", out var resolutions) && resolutions.ValueKind == JsonValueKind.Array)
            foreach (var resolution in resolutions.EnumerateArray())
                if (resolution.ValueKind == JsonValueKind.Object && resolution.TryGetProperty("disposition", out var disposition) &&
                    disposition.ValueKind == JsonValueKind.String && disposition.GetString() == "resolved" &&
                    resolution.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String &&
                    resolution.TryGetProperty("findingId", out var id) && id.ValueKind == JsonValueKind.String)
                    if (body.Length < 950) body += $"\n\nResolved {Preview(id.GetString()!, 32)}: {Preview(reason.GetString()!, 180)}";
        var findings = outcome.Diagnostics ?? [];
        if (outcome.Output.ValueKind == JsonValueKind.Object && outcome.Output.TryGetProperty("findings", out var entries) && entries.ValueKind == JsonValueKind.Array)
        {
            var details = entries.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!).Where(f => !string.IsNullOrWhiteSpace(f)).ToArray();
            if (details.Length > 0) findings = details;
        }
        if (findings.Count > 0) body += "\n\n" + string.Join("\n", findings.Take(3).Select((f, index) => $"{index + 1}. {Preview(f, 300)}"));
        if (findings.Count > 3 || findings.Any(f => f.Length > 300) || outcome.Summary.Length > 500)
            body += "\n\nFull findings are retained in this ticket's execution history.";
        if (stage.StageKey == "technical-review" && outcome.Output.ValueKind == JsonValueKind.Object &&
            outcome.Output.TryGetProperty("advisories", out var advice) && advice.ValueKind == JsonValueKind.Array)
            foreach (var note in advice.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Take(2))
                body += $"\n\nAdvisory (no rework requested): {Preview(note.GetString()!, 220)}";
        var comment = new WorkItemComment { Id = Guid.NewGuid(), OrganizationId = execution.OrganizationId,
            WorkItemId = stage.ItemExecution!.WorkItemId, AuthorKind = authorKind,
            AuthorSubjectId = author, AuthorDisplayName = integrationRework ? "C-Sweet integration" : await db.CoreOrganizationUsers.Where(u => u.AgentInstallationId == author &&
                u.OrganizationId == execution.OrganizationId).Select(u => u.DisplayName).FirstOrDefaultAsync(token) ?? "Reviewer",
            Body = body, Kind = "review.result", CausationId = attempt.Id.ToString("D"), IdempotencyKey = key, CreatedAt = now };
        await PublishDiscussionAsync(execution, comment, attempt.Id, token);
    }

    private Task PublishDiscussionAsync(WorkSprintExecution execution, WorkItemComment comment,
        Guid? attemptId, CancellationToken token) => WorkItemDiscussion.PublishAsync(db, execution, comment, attemptId, token);

    /// <summary>
    /// Manager directions given when retrying this exact stage. A worker must hear why it is being asked to try again,
    /// just as a teammate would; directions are project data for the worker, never authority beyond its grants.
    /// </summary>
    private async Task<Shared.WorkExecutionEvidence?> TimeoutEvidenceAsync(WorkStageExecution stage, Guid organizationId,
        Guid itemId, long assignmentRevision, Guid installationId, CancellationToken cancellationToken)
    {
        if (stage.StageType != WorkOrchestrationStageType.AgentExecution) return null;
        var prior = stage.Attempts.Where(a => a.Status == WorkExecutionAttemptStatus.Failed).OrderByDescending(a => a.Attempt).ToArray();
        if (prior.Length == 0) return null;
        var workIds = prior.Select(a => a.AgentWorkItemId).OfType<Guid>().ToArray();
        var failures = await db.AgentWorkAttempts.AsNoTracking().Where(a => workIds.Contains(a.AgentWorkItemId) &&
                a.AgentWorkItem!.AgentInstallationId == installationId && a.AgentWorkItem.OrganizationId == organizationId.ToString())
            .Select(a => new { a.AgentWorkItemId, a.Attempt, a.Error }).ToListAsync(cancellationToken);
        var repair = prior.Select(a => failures.Where(f => f.AgentWorkItemId == a.AgentWorkItemId).OrderByDescending(f => f.Attempt)
                .Select(f => AgentWorkFailure.TimeoutRepair(f.Error)).FirstOrDefault(r => r.HasValue) ?? AgentWorkFailure.TimeoutRepair(a.ErrorMessage))
            .FirstOrDefault(r => r.HasValue);
        if (repair is not { } timedOut) return null;
        var workspace = await db.SourceControlWorkspaces.AsNoTracking().Where(w => w.OrganizationId == organizationId &&
                w.WorkItemId == itemId && w.AgentInstallationId == installationId && w.AssignmentRevision == assignmentRevision &&
                w.CheckpointDigest == timedOut.Checkpoint && w.Status == SourceControlWorkspaceStatus.Ready)
            .Select(w => new { w.Id, w.CheckpointSummaryJson }).FirstOrDefaultAsync(cancellationToken);
        if (workspace is null) return null;
        string? fingerprint = null;
        if (!string.IsNullOrWhiteSpace(workspace.CheckpointSummaryJson))
        {
            try
            {
                using var json = JsonDocument.Parse(workspace.CheckpointSummaryJson);
                if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("sourceFingerprint", out var value)
                    && value.ValueKind == JsonValueKind.String) fingerprint = value.GetString();
            }
            catch (JsonException) { /* Older checkpoints can lack readable optional metadata. */ }
        }
        return new("workspace-command-timeout", timedOut.Command,
            JsonSerializer.Serialize(new { workspaceId = workspace.Id, checkpoint = timedOut.Checkpoint, sourceFingerprint = fingerprint }, JsonOptions));
    }

    internal async Task<IReadOnlyList<Shared.WorkExecutionEvidence>> ManagerDirectionsAsync(
        Guid stageExecutionId, Guid? managerOrganizationUserId, CancellationToken cancellationToken)
    {
        if (managerOrganizationUserId is not { } managerId) return [];
        // Retry events are few (bounded by the attempt budget); order in memory for provider portability.
        var events = (await db.WorkOrchestrationEvents.AsNoTracking()
                .Where(x => x.StageExecutionId == stageExecutionId && (x.EventType == "stage.retry.requested" ||
                    x.EventType == "item.defect.created" || x.EventType == "stage.build.repair"))
                .Select(x => new { x.OccurredAt, x.DataJson, x.OrganizationId }).ToListAsync(cancellationToken))
            .OrderByDescending(x => x.OccurredAt).ToList();
        var directions = new List<Shared.WorkExecutionEvidence>();
        foreach (var data in events)
        {
            try
            {
                using var document = JsonDocument.Parse(data.DataJson);
                // Retry authorization has already been checked by the service. Preserve a
                // human operator's reason too; an agent assignee cannot direct its own verdict.
                if (!(document.RootElement.TryGetProperty("id", out var actor) || document.RootElement.TryGetProperty("Id", out actor)) ||
                    actor.ValueKind != JsonValueKind.String || !actor.TryGetGuid(out var actorId))
                    continue;
                if (actorId != managerId && !await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                    x.Id == actorId && x.OrganizationId == data.OrganizationId && x.IsActive && x.ArchivedAt == null &&
                    x.EmployeeType == EmployeeType.Human, cancellationToken)) continue;
                if (!document.RootElement.TryGetProperty("Reason", out var reason) &&
                    !document.RootElement.TryGetProperty("reason", out reason) || reason.ValueKind != JsonValueKind.String)
                    continue;
                var text = reason.GetString()!.Trim();
                if (text.Length == 0) continue;
                directions.Add(new Shared.WorkExecutionEvidence("manager-direction", "Authorized retry direction",
                    text));
            }
            catch (JsonException) { }
        }
        directions.Reverse();
        return directions;
    }

    private async Task RecordInvalidResultAsync(WorkStageExecution stage, WorkExecutionAttempt attempt,
        string error, DateTimeOffset now, CancellationToken token)
    {
        var repeated = stage.AgentInstallationId is { } installationId &&
            await AgentTicketFeedback.RecordFailureAsync(db, stage.ItemExecution!.WorkItem!, installationId,
                $"validation:{attempt.Id:N}", "reported:" + error, false, now, token);
        if (repeated)
        {
            stage.Status = WorkStageExecutionStatus.Blocked; stage.RetryAt = null;
            stage.ItemExecution!.Status = WorkItemExecutionStatus.Blocked;
            stage.ItemExecution.BlockedReason = stage.ItemExecution.WorkItem!.BlockReason;
            stage.LastError = AgentTicketFeedback.RepeatedIssueError; stage.UpdatedAt = now;
        }
        else FailStage(stage, error, now);
    }

    internal async Task<string?> RecordQualityValidationAsync(
        WorkSprintExecution execution,
        WorkStageExecution stage,
        Shared.WorkExecutionOutcomeV1 outcome,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(stage.StageKey, "quality", StringComparison.Ordinal) ||
            outcome.Disposition != Shared.WorkExecutionDispositions.Completed)
            return null;
        if (outcome.OutcomeCode is not ("passed" or "changes_requested" or "failed"))
            return "The quality stage returned an unsupported source-control outcome.";
        if (!stage.AgentInstallationId.HasValue)
            return "The quality stage has no validator installation.";

        var taskDelivery = string.IsNullOrWhiteSpace(stage.ItemExecution!.WorkItem!.DeliverySpecificationJson) ? null :
            JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(stage.ItemExecution.WorkItem.DeliverySpecificationJson, JsonOptions);
        if (taskDelivery?.DeliveryKind == "Artifact")
            return await RecordArtifactQualityAsync(execution, stage, outcome, cancellationToken);

        if (taskDelivery?.DeliveryPlanId.HasValue == true && stage.ItemExecution.WorkItem.MergeCommitSha == null &&
            await db.WorkOrchestrationEvents.AnyAsync(e => e.StageExecutionId == stage.Id && e.EventType == RetainedCorrection.Event, cancellationToken))
        {
            try { return await RetainedVerification.ValidateAsync(db, stage.ItemExecution.WorkItem, stage, outcome, cancellationToken); }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or InvalidDataException or JsonException)
            { return error.Message; }
        }
        var commitEvidence = outcome.Evidence
            .Where(x => string.Equals(x.Kind, "commit", StringComparison.Ordinal))
            .Select(x => x.Value?.Trim().ToLowerInvariant())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (commitEvidence.Length != 1 ||
            commitEvidence[0]!.Length is not (40 or 64) ||
            commitEvidence[0]!.Any(x => !Uri.IsHexDigit(x)))
            return "QA must identify exactly one valid source commit SHA.";

        var item = stage.ItemExecution!.WorkItem!;
        var publication = await (
            from candidate in db.SourceControlPublications
            join workspace in db.SourceControlWorkspaces.AsNoTracking()
                on new { candidate.OrganizationId, Id = candidate.WorkspaceId }
                equals new { workspace.OrganizationId, workspace.Id }
            where candidate.OrganizationId == execution.OrganizationId &&
                  workspace.WorkItemId == item.Id &&
                  workspace.AssignmentRevision == item.AssignmentRevision &&
                  candidate.Status != SourceControlPublicationStatus.Superseded
            orderby candidate.CreatedAt descending
            select candidate)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);
        publication ??= taskDelivery?.DeliveryPlanId.HasValue == true
            ? await IntegratedCandidateResubmission.CurrentPublicationAsync(db, item, cancellationToken) : null;
        if (publication is null)
            return "QA evidence has no current source publication for this assignment revision.";
        var testedCommit = publication.CommitSha;
        if (taskDelivery?.DeliveryPlanId.HasValue == true)
            testedCommit = await db.WorkTaskIntegrationReceipts.AsNoTracking().Where(x => x.PublicationId == publication.Id && x.Status == "Completed")
                .Select(x => x.CandidateCommitSha).SingleOrDefaultAsync(cancellationToken)
                ?? "";
        if (!string.Equals(testedCommit, commitEvidence[0], StringComparison.OrdinalIgnoreCase))
            return "QA evidence does not match the exact current publication SHA.";
        if (outcome.OutcomeCode == "passed" && !await ProjectPipelines.ValidReceiptAsync(db, stage.Id, outcome.AttemptId, testedCommit, cancellationToken))
            return "QA did not retrieve the assigned deployment for this attempt.";
        var browserError = await ValidateBrowserEvidenceAsync(execution, stage, outcome, testedCommit, cancellationToken);
        if (browserError is not null) return browserError;
        if (taskDelivery?.DeliveryPlanId.HasValue == true)
        {
            var authors = stage.ItemExecution.Stages.Where(x => x.StageKey is "development" or "specialist-execution").ToArray();
            if (authors.Any(x => x.OrganizationUserId == stage.OrganizationUserId || x.AgentInstallationId.HasValue && x.AgentInstallationId == stage.AgentInstallationId))
                return "Task QA requires an independent reviewer.";
            try
            {
                var quality = outcome.Output.Deserialize<Shared.WorkDeliveryReviewResult>(JsonOptions)
                    ?? throw new InvalidOperationException("Task QA needs criterion-level evidence.");
                if (quality.Approved != (outcome.OutcomeCode == "passed") || quality.CandidateDigest != testedCommit)
                    return "The task QA verdict or candidate differs from its exact integrated commit.";
                WorkDeliveryService.ValidateCriteria(taskDelivery.AcceptanceCriteria, quality.Approved, quality.Summary, quality.Criteria, quality.Findings);
                WorkDeliveryService.ValidateQualityEvidence(new(testedCommit, 1,
                    [new(publication.RepositoryId, publication.TicketBranch, publication.TargetBranch, publication.CommitSha, testedCommit, testedCommit)], []), quality);
            }
            catch (Exception error) when (error is InvalidOperationException or JsonException) { return error.Message; }
        }

        var stale = await (
            from validation in db.SourceControlValidations
            join candidate in db.SourceControlPublications.AsNoTracking()
                on new { validation.OrganizationId, Id = validation.PublicationId }
                equals new { candidate.OrganizationId, candidate.Id }
            join workspace in db.SourceControlWorkspaces.AsNoTracking()
                on new { candidate.OrganizationId, Id = candidate.WorkspaceId }
                equals new { workspace.OrganizationId, workspace.Id }
            where validation.OrganizationId == execution.OrganizationId &&
                  workspace.WorkItemId == item.Id &&
                  workspace.AssignmentRevision == item.AssignmentRevision &&
                  validation.PublicationId != publication.Id &&
                  validation.Status != SourceControlValidationStatus.Superseded
            select validation)
            .AsTracking()
            .ToListAsync(cancellationToken);
        foreach (var validation in stale)
        {
            validation.Status = SourceControlValidationStatus.Superseded;
            validation.SupersededAt = now;
            validation.UpdatedAt = now;
        }

        var record = await db.SourceControlValidations.SingleOrDefaultAsync(x =>
            x.OrganizationId == execution.OrganizationId &&
            x.PublicationId == publication.Id &&
            x.ValidatorAgentInstallationId == stage.AgentInstallationId.Value &&
            x.CommitSha == testedCommit,
            cancellationToken);
        if (record is null)
        {
            record = new SourceControlValidation
            {
                Id = Guid.NewGuid(),
                OrganizationId = execution.OrganizationId,
                PublicationId = publication.Id,
                ValidatorAgentInstallationId = stage.AgentInstallationId.Value,
                CommitSha = testedCommit,
                CreatedAt = now
            };
            db.SourceControlValidations.Add(record);
        }
        record.Status = outcome.OutcomeCode == "passed"
            ? SourceControlValidationStatus.Passed
            : SourceControlValidationStatus.Failed;
        record.ResultsJson = outcome.Output.GetRawText();
        record.FailureMessage = record.Status == SourceControlValidationStatus.Failed
            ? outcome.Summary
            : null;
        record.UpdatedAt = now;
        record.CompletedAt = now;
        record.SupersededAt = null;

        if (taskDelivery?.DeliveryPlanId.HasValue != true && publication.Status != SourceControlPublicationStatus.BranchPublishedExternalMerge)
        {
            publication.Status = record.Status == SourceControlValidationStatus.Passed
                ? SourceControlPublicationStatus.AwaitingLeadAuthorization
                : SourceControlPublicationStatus.AwaitingValidation;
            publication.UpdatedAt = now;
            publication.Revision++;
        }
        return null;
    }

    internal Task DispatchAsync(WorkSprintExecution execution, WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage, DateTimeOffset now, CancellationToken cancellationToken, WorkChangeScopes? scopes = null) =>
        DispatchOrCheckAsync(execution, policy, stage, now, cancellationToken, ReviewIntegration(policy, stage), true, scopes);

    private async Task DispatchOrCheckAsync(
        WorkSprintExecution execution,
        WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage,
        DateTimeOffset now,
        CancellationToken cancellationToken, TaskIntegrationWorkActionExecutor? integration, bool capacity,
        WorkChangeScopes? scopes = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Compete with manager assignment edits on the same concurrency token.
        // A stale dispatch rolls back its inbox work and grants with the transaction.
        execution.Revision++;
        var definition = policy.Stages.Single(x => x.Key == PolicyKey(stage));
        var installationId = stage.AgentInstallationId
            ?? throw new InvalidOperationException("Agent stage lacks an exact installation assignment.");
        var attemptNumber = stage.Attempts.Count + 1;
        var key = $"orchestration:{execution.Id:N}:{stage.ItemExecutionId:N}:{stage.StageKey}:{stage.Traversal}:{attemptNumber}";
        if (await RecoverDetachedAttemptAsync(execution, stage, installationId, attemptNumber, key, cancellationToken))
        {
            await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }
        // A previously approved sprint may outlive the profile or its grant. Preserve existing
        // attempts above and check current authority before creating any new work or review.
        var executor = await WorkOrchestrationService.ReadExecutorAsync(db, execution.OrganizationId, installationId, cancellationToken);
        if (WorkOrchestrationService.ExecutionGap(executor) is { } permissionError)
        {
            execution.Revision--;
            await HoldPrerequisiteAsync(execution, stage, now, permissionError, cancellationToken);
            await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }
        TaskIntegrationWorkActionExecutor.CheckedPair? checkPair = null;
        if (integration is not null)
        {
            checkPair = await CheckBeforeReviewAsync(execution, policy, stage, integration, now, cancellationToken);
            if (!capacity || stage.Status != WorkStageExecutionStatus.Pending)
            {
                await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
        }
        var attempt = new WorkExecutionAttempt
        {
            Id = Guid.NewGuid(), StageExecutionId = stage.Id, Attempt = attemptNumber,
            IdempotencyKey = key,
            Status = WorkExecutionAttemptStatus.Pending, CreatedAt = now
        };
        var item = stage.ItemExecution!.WorkItem!;
        // Canonical board assignment does not pass through the legacy development assigner.
        // Keep its revision stable through review and merge stages.
        if (item.AssignmentRevision == 0) item.AssignmentRevision = 1;
        var projectPolicy = new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, timeProvider);
        if (await projectPolicy.RequiresProjectAsync(execution.OrganizationId, installationId, cancellationToken) && !await db.LegacyDevelopmentAuthorizations.AnyAsync(x => x.OrganizationId == execution.OrganizationId && x.WorkItemId == item.Id, cancellationToken))
        {
            var employeeId = await db.CoreOrganizationUsers.Where(x => x.OrganizationId == execution.OrganizationId && x.AgentInstallationId == installationId && x.IsActive).Select(x => x.Id).SingleAsync(cancellationToken);
            await projectPolicy.RequireAsync(execution.OrganizationId, employeeId, execution.BoardId, cancellationToken);
        }
        var board = await db.WorkBoards.AsNoTracking().SingleAsync(x =>
            x.Id == execution.BoardId && x.OrganizationId == execution.OrganizationId, cancellationToken);
        Shared.WorkItemPlanningSpecification? planning;
        Shared.WorkItemDeliverySpecification? deliverySpecification;
        IReadOnlyList<Shared.WorkExecutionEvidence> evidence;
        try
        {
            planning = string.IsNullOrWhiteSpace(item.PlanningSpecificationJson) ? null :
                JsonSerializer.Deserialize<Shared.WorkItemPlanningSpecification>(item.PlanningSpecificationJson, JsonOptions);
            deliverySpecification = string.IsNullOrWhiteSpace(item.DeliverySpecificationJson) ? null :
                JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(item.DeliverySpecificationJson, JsonOptions);
            evidence = await ReadPrerequisitesAsync(db, board, planning,
                item.Dependencies.Select(d => d.DependsOnWorkItemId).Distinct().Order().ToArray(),
                stage.StageKey == "specialist-execution" && (deliverySpecification?.DeliveryKind ?? planning?.DeliveryKind) == "Artifact",
                cancellationToken);
        }
        catch (Exception error) when (error is InvalidOperationException or JsonException or ArgumentException)
        {
            var reason = error is InvalidOperationException ? error.Message : "Check the planning and prerequisite records.";
            execution.Revision--; // No lease. Only advance the run when its hold changes.
            await HoldPrerequisiteAsync(execution, stage, now, reason, cancellationToken);
            await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }
        evidence = [.. evidence, .. await ManagerDirectionsAsync(stage.Id, board.ManagerOrganizationUserId, cancellationToken)];
        if (scopes is not null && await scopes.DescribeAsync(db, execution, stage, installationId, cancellationToken) is { } related)
            evidence = [.. evidence, related];
        if (stage.StageKey is "specialist-execution" or "development" or "technical-review" &&
            board.WorkstreamId is Guid project && deliverySpecification is { DeliveryKind: "Code", DeliveryPlanId: not null } &&
            ProjectPipelines.BrowserReview(planning) &&
            Shared.WorkItemVerifications.VerificationGap(planning) == null)
        {
            // Re-read for retained plans too. Evidence conveys an output requirement, never execution authority.
            var binding = await db.Set<ProjectPipeline>().AsNoTracking().SingleOrDefaultAsync(p =>
                p.OrganizationId == execution.OrganizationId && p.WorkstreamId == project &&
                p.RepositoryId == deliverySpecification.RepositoryId && p.Engine == ProjectPipelines.RepositoryEngine &&
                p.Status == "Active" && p.ApprovedBy != null && p.WebRoot != null, cancellationToken);
            if (binding != null && (!ProjectPipelines.IndependentTask(planning) ||
                await ProjectPipelines.RequiresDeclarationAsync(db, binding, execution, item.Id, cancellationToken)) &&
                await PipelineAuthority.SprintGapAsync(db, execution.OrganizationId, project,
                    deliverySpecification.RepositoryId, now, cancellationToken) == null)
            {
                var guests = await RepositoryPipelineReview.GuestsAsync(db, binding, cancellationToken);
                evidence = [.. evidence, new Shared.WorkExecutionEvidence("repository-pipeline",
                    ProjectPipelines.Definition(binding).Execution!.Path, binding.WebRoot!),
                    new Shared.WorkExecutionEvidence(CSweet.Agent.SDK.RepositoryPipelinePreflight.InventoryEvidence,
                        "Verified guest options", JsonSerializer.Serialize(guests, JsonOptions))];
            }
        }
        if (await TimeoutEvidenceAsync(stage, execution.OrganizationId, item.Id, item.AssignmentRevision, installationId, cancellationToken) is { } timeout)
            evidence = [.. evidence, timeout];
        var assignmentSnapshot = JsonSerializer.Deserialize<List<AssignmentSnapshot>>(
                execution.AssignmentSnapshotJson, JsonOptions)?.SingleOrDefault(x =>
                x.WorkItemId == item.Id && x.StageKey == PolicyKey(stage))
            ?? throw new InvalidOperationException("The exact stage assignment snapshot is unavailable.");
        var assignmentRequirements = string.IsNullOrWhiteSpace(assignmentSnapshot.RequirementsJson)
            ? null
            : JsonSerializer.Deserialize<Shared.WorkAssignmentRequirements>(
                assignmentSnapshot.RequirementsJson, JsonOptions);
        var assignmentSelection = string.IsNullOrWhiteSpace(assignmentSnapshot.SelectionEvidenceJson)
            ? null
            : JsonSerializer.Deserialize<Shared.WorkAssignmentSelectionEvidence>(
                assignmentSnapshot.SelectionEvidenceJson, JsonOptions);
        var assignment = new Shared.WorkExecutionAssignment(
            stage.ItemExecutionId!.Value, stage.Id, attempt.Id, execution.OrganizationId,
            board.WorkstreamId ?? Guid.Empty, execution.BoardId, item.Id, Shared.WorkExecutionScopes.Task,
            null, 0, execution.Id, execution.SprintId, item.AssignmentRevision, item.Identifier!,
            execution.PolicyRevisionId, stage.StageKey, stage.Traversal, attemptNumber,
            now.AddSeconds(definition.TimeoutSeconds), definition.Instructions, JsonSerializer.SerializeToElement(new
            {
                item.Id, item.Identifier, item.Title, item.Description,
                kind = item.Kind.ToString(), priority = item.Priority.ToString(),
                item.TypeKey, item.PlanningRevision, planning,
                item.DevelopmentBriefJson, item.DeliverySpecificationJson, item.QualityBriefJson
            }, JsonOptions), JsonSerializer.SerializeToElement(new Shared.WorkExecutionInputV1(
                board.WorkstreamId, board.TeamId, item.PlanningRevision, planning)
            {
                AllowedOutcomeCodes = policy.Transitions.Where(x => x.FromStageKey == PolicyKey(stage))
                    .Select(x => x.OutcomeCode).Distinct(StringComparer.Ordinal).ToArray(),
                AssignmentRequirements = assignmentRequirements,
                AssignmentSelection = assignmentSelection
            }, JsonOptions), AssignmentOutcomes(stage), evidence)
        {
            OrganizationUserId = stage.OrganizationUserId ?? Guid.Empty,
            AgentInstallationId = installationId,
            PlanningRevision = item.PlanningRevision,
            ResultContract = stage.StageKey == Shared.ReviewVerification.Stage ? null :
                new Shared.WorkResultContract(definition.OutputSchemaJson)
                {
                    RequiresArtifactDelivery = deliverySpecification?.DeliveryKind == "Artifact" &&
                        stage.StageKey is "development" or "specialist-execution"
                },
            PermittedOutcomes = policy.Transitions.Where(x => x.FromStageKey == PolicyKey(stage))
                .Select(x => x.OutcomeCode).Distinct().ToArray()
        };
        if (stage.StageKey == Shared.ReviewVerification.Stage)
        {
            var check = await MeasurementAsync(execution, stage, cancellationToken);
            if (check == null || !await SupportsMeasurementAsync(execution.OrganizationId, installationId,
                Shared.ReviewVerification.VerifierSkill, cancellationToken))
            {
                Block(stage, "The verification assignment, publication or authority changed. Reconcile the current review.", now);
                await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            assignment = assignment with { Verification = check, PermittedOutcomes = [Shared.ReviewVerification.Measured],
                Input = JsonSerializer.SerializeToElement(assignment.Input.Deserialize<Shared.WorkExecutionInputV1>(JsonOptions)! with
                    { AllowedOutcomeCodes = [Shared.ReviewVerification.Measured] }, JsonOptions),
                Instructions = "Measure the requested criterion independently on the exact pre-integration source. Return evidence only." };
        }
        if (assignment.ResultContract != null &&
            Shared.WorkSchema.Check(definition.InputSchemaJson, assignment.Input, "input") is { } inputError)
        {
            Block(stage, inputError.ToString(), now);
            await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }
        if (stage.StageKey == "technical-review")
            assignment = assignment with { Evidence = [.. assignment.Evidence, .. await ReviewContextAsync(stage, checkPair, cancellationToken)] };
        if (deliverySpecification?.DeliveryPlanId.HasValue == true)
        {
            var (deliveryPlan, _) = await WorkDeliveryTaskAuthorization.RequireAsync(db, item, cancellationToken);
            assignment = assignment with { WorkstreamId = deliveryPlan.WorkstreamId,
                DeliveryPlanId = deliveryPlan.Id, ScopeRevision = deliveryPlan.ScopeRevision };
            if (stage.StageKey is "development" or "specialist-execution" && stage.Traversal > 0)
            {
                var correction = await CorrectionDirectionAsync(execution, stage, deliveryPlan.WorkstreamId, deliverySpecification, cancellationToken);
                if (!correction.Current)
                {
                    Block(stage, "The authorized correction or its candidate changed before dispatch. Reconcile the current direction.", now);
                    await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return;
                }
                if (correction.Evidence != null)
                    assignment = assignment with { Evidence = [.. assignment.Evidence, correction.Evidence] };
            }
            if (stage.StageKey == "technical-review" && !assignment.Evidence.Any(e => e.Kind == "manager-direction"))
            {
                var direction = await PendingDirectionAsync(execution, stage, deliveryPlan.WorkstreamId, deliverySpecification, cancellationToken);
                if (!direction.Current)
                {
                    Block(stage, "The review decision or its supporting evidence changed before dispatch. Reconcile the current direction.", now);
                    await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return;
                }
                var routing = direction.Evidence ?? await EarlierRoutingAsync(execution, stage, deliveryPlan, deliverySpecification, cancellationToken);
                if (routing != null)
                    assignment = assignment with { Evidence = [.. assignment.Evidence, routing] };
            }
            if (deliverySpecification.DeliveryKind == "Artifact" && stage.StageKey is "specialist-execution" or "development" &&
                await DocumentGuidanceAsync(db, board, deliveryPlan, item, cancellationToken) is { } proposal)
                assignment = assignment with { Evidence = [.. assignment.Evidence, proposal] };
            if (deliverySpecification.DeliveryKind == "Code" && stage.StageKey == "quality" && item.MergeCommitSha == null &&
                await db.WorkOrchestrationEvents.AnyAsync(e => e.StageExecutionId == stage.Id && e.EventType == RetainedCorrection.Event, cancellationToken))
            {
                try { assignment = await RetainedVerification.PinAsync(db, item, stage, assignment, cancellationToken); }
                catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or InvalidDataException)
                {
                    execution.Revision--;
                    await HoldPrerequisiteAsync(execution, stage, now, error.Message, cancellationToken);
                    await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return;
                }
            }
            if (deliverySpecification.DeliveryKind == "Artifact" && stage.StageKey == "specialist-execution")
            {
                try
                {
                    assignment = await WorkArtifactRepositoryInput.PinAsync(db, repositoryInputs, item, assignment, cancellationToken);
                    await WorkOrchestrationService.RequireIntegratedRetestAsync(db, assignment, cancellationToken);
                }
                catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException)
                {
                    execution.Revision--;
                    await HoldPrerequisiteAsync(execution, stage, now, error.Message, cancellationToken);
                    await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return;
                }
            }
        }
        if (stage.StageKey == "quality" && deliverySpecification is { DeliveryKind: "Code", DeliveryPlanId: not null } &&
            item.MergeCommitSha is { Length: 40 } sha)
        {
            (Shared.QaDeployment? Deployment, string? Wait) reservation = default;
            if (Shared.WorkItemVerifications.VerificationGap(planning) is string gap)
                reservation = (null, gap);
            else if (ProjectPipelines.IndependentTask(planning) &&
                !await db.Set<QualityReservation>().AnyAsync(q => q.StageId == stage.Id && q.Status == "Reviewing", cancellationToken))
                await RestoreIndependentQaAsync(execution, stage, assignment.WorkstreamId, installationId, sha, now, cancellationToken);
            else
                reservation = await ProjectPipelines.ReserveAsync(db, execution.OrganizationId, assignment.WorkstreamId,
                    deliverySpecification.RepositoryId, sha, sha, stage, installationId, now, cancellationToken,
                    ProjectPipelines.BrowserReview(planning));
            if (reservation.Wait is { } reason)
            {
                execution.Revision--;
                // ReserveAsync loads the exact candidate only after QA grants and verification checks.
                Guid? wake = null;
                var reserved = db.Set<QualityReservation>().Local.SingleOrDefault(q => q.StageId == stage.Id &&
                    q.Status == "Queued" && q.InstallationId == installationId && q.Digest == sha);
                if (reserved != null && Shared.WorkItemVerifications.VerificationGap(planning) == null &&
                    db.Set<PipelineRun>().Local.SingleOrDefault(r => r.Id == reserved.RunId &&
                    r.Status == "Failed" && r.CommitSha == sha && r.RepositoryId == deliverySpecification.RepositoryId) is { } failed)
                    (reason, wake) = await RecoverBuildAsync(execution, policy, board, stage, reserved, failed, reason, now, cancellationToken);
                if (stage.Status != WorkStageExecutionStatus.Cancelled)
                    await HoldPrerequisiteAsync(execution, stage, now, reason, cancellationToken);
                await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                if (wake is { } responder)
                    await runtimes.EnsureRuntimeQueuedAsync(responder, "QA build recovery", cancellationToken: cancellationToken);
                return;
            }
            var measurementRecovery = assignment.PriorOutcomes.Any(o => o.StageExecutionId == stage.Id) &&
                await db.WorkOrchestrationEvents.AnyAsync(e => e.OrganizationId == execution.OrganizationId &&
                    e.StageExecutionId == stage.Id && e.IdempotencyKey == $"qa-measurement:{stage.Id:N}:{sha}", cancellationToken);
            assignment = WithJourneyRequirements(assignment with { QualityDeployment = reservation.Deployment }, planning, measurementRecovery);
            if (await CurrentSoftwareEvidenceAsync(stage, assignment, sha, deliverySpecification.RepositoryId,
                cancellationToken) is { } approval)
                assignment = assignment with { Evidence = [.. assignment.Evidence, approval] };
        }
        if (deliverySpecification is { DeliveryKind: "Code", DeliveryPlanId: not null } &&
            TaskIntegrationWorkActionExecutor.PreviousConflict(stage) is { } conflict)
            assignment = await IncludeConflictContextAsync(stage, conflict, assignment, checkPair, cancellationToken);
        if (stage.LastOutcomeCode == PrerequisiteHold)
        {
            stage.LastOutcomeCode = stage.LastSummary = item.WaitingReason = null;
            item.Revision++;
            item.UpdatedAt = now;
            AddEvent(execution, stage.ItemExecutionId, stage.Id, null, "stage.prerequisite.restored", new { item.Id });
        }
        assignment = assignment with { Evidence = assignment.Evidence.Concat(await QaRecoveryEvidenceAsync(assignment, board, cancellationToken)).ToArray() };
        assignment = assignment with { Evidence = assignment.Evidence.Concat(await IntegratedCandidateResubmission.QaEvidenceAsync(db, stage, cancellationToken)).ToArray() };
        if (stage.LastOutcomeCode == CSweet.Agent.SDK.WorkInputRequest.OutcomeCode &&
            ReadInput(item) is { } wait)
        {
            var input = await InspectInputAsync(execution, stage, wait, cancellationToken);
            if (input.Error is not null || input.Evidence is null)
            {
                StopInput(execution, stage, wait, input.Error ?? "The input changed before dispatch. Check the request.", now);
                await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            IReadOnlyList<Shared.WorkExecutionEvidence> products = [];
            if (wait.Request.WaitForCompletion && wait.Request.SourceItemId is { } source &&
                !item.Dependencies.Any(edge => edge.DependsOnWorkItemId == source))
            {
                try
                {
                    products = await ReadDependencyEvidenceAsync(db, execution.OrganizationId, board, [source], cancellationToken,
                        includeCode: (deliverySpecification?.DeliveryKind ?? planning?.DeliveryKind) == "Artifact");
                }
                catch (Exception error) when (error is InvalidOperationException or JsonException)
                {
                    StopInput(execution, stage, wait, "The prerequisite result could not be verified. Review the source task.", now);
                    await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return;
                }
            }
            assignment = assignment with { Evidence = [.. assignment.Evidence, input.Evidence, .. products] };
            ClearInput(item);
            stage.LastOutcomeCode = null;
        }
        var workerId = await db.CoreOrganizationUsers.AsNoTracking().Where(u => u.OrganizationId == execution.OrganizationId &&
                u.IsActive && u.AgentInstallationId == installationId).Select(u => (Guid?)u.Id).SingleOrDefaultAsync(cancellationToken);
        if (workerId.HasValue)
        {
            // Installation assignments can omit the employee field. Bind the active employee
            // deterministically so the recipient can validate the lease against its own identity.
            if (assignment.OrganizationUserId == Guid.Empty)
                assignment = assignment with { OrganizationUserId = workerId.Value };
            var history = await ProjectWorkflowHistory.ReadAsync(db, board, workerId.Value, installationId,
                stage.StageKey, item.TypeKey, cancellationToken);
            if (history.Count > 0)
                assignment = assignment with { Evidence = [.. assignment.Evidence, ProjectWorkflowHistory.Evidence(history)] };
        }
        if (db.Database.IsNpgsql())
        {
            // Capacity includes other boards. Recheck it in the short reservation window,
            // after provider work and immediately before writing the inbox and attempt.
            await db.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock(hashtextextended('work-stage-capacity', 0))", cancellationToken);
            if (!await HasCapacityAsync(execution, policy, stage, cancellationToken))
            {
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return;
            }
        }
        var work = await inbox.EnqueueAssignmentAsync(assignment, attempt.IdempotencyKey, cancellationToken);
        attempt.AgentWorkItemId = work.Id;
        stage.Attempts.Add(attempt); db.Entry(attempt).State = EntityState.Added; stage.Status = WorkStageExecutionStatus.Dispatching;
        stage.UpdatedAt = now; stage.ItemExecution.Status = WorkItemExecutionStatus.Pending;
        stage.ItemExecution.UpdatedAt = now; WorkOrchestrationBoardState.SynchronizeAgentCard(policy, stage, now);
        var workspaceActions = Array.Empty<string>();
        var stagePolicy = PolicyKey(stage);
        var hasDelivery = !string.IsNullOrWhiteSpace(item.DeliverySpecificationJson);
        if (hasDelivery || stagePolicy is "development" or "technical-review" or "quality")
        {
            var approvedJson = await db.AgentInstallationGrants.AsNoTracking()
                .Where(x => x.AgentInstallationId == installationId)
                .Select(x => x.RequiredCapabilitiesJson).SingleOrDefaultAsync(cancellationToken);
            var delivery = hasDelivery ? JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(item.DeliverySpecificationJson!, JsonOptions) : null;
            var approved = JsonSerializer.Deserialize<string[]>(approvedJson ?? "[]", JsonOptions) ?? [];
            workspaceActions = FinalizedWorkspaceActions(delivery, approved);
            // Brief-based tickets also get a read grant. The broker still requires the exact source assignment.
            if (workspaceActions.Length == 0 && stagePolicy is "development" or "technical-review" or "quality" &&
                approved.Contains(CSweet.Agent.SDK.GitWorkspaceCapabilities.History))
                workspaceActions = [CSweet.Agent.SDK.GitWorkspaceCapabilities.History];
        }
        EnsureAttemptGrants(
            execution, item.Id, installationId, attempt.Id, stagePolicy, now, workspaceActions);
        AddEvent(execution, stage.ItemExecutionId, stage.Id, attempt.Id,
            "attempt.dispatched", new { workId = work.Id, installationId, attempt = attemptNumber });
        await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await runtimes.EnsureRuntimeQueuedAsync(installationId,
            $"Board orchestration {item.Identifier} stage {stage.StageKey}", cancellationToken: cancellationToken);
    }

    private static async Task<IReadOnlyList<Shared.WorkExecutionEvidence>> ValidatePlanningPackageAsync(
        CSweetDbContext db, Guid organizationId,
        WorkBoard board,
        Shared.ArtifactPackageDigest? expected,
        CancellationToken token)
    {
        if (expected is null) return [];
        var package = await db.ArtifactPackages.AsNoTracking().Include(x => x.Members)
            .SingleOrDefaultAsync(x => x.Id == expected.PackageId && x.OrganizationId == organizationId, token)
            ?? throw new InvalidOperationException("The approved planning artifact package no longer exists.");
        if (package.Status != ArtifactDocumentStatus.Approved || package.ArchivedAt.HasValue ||
            package.Version != expected.Version || !package.AcceptedAt.HasValue)
            throw new InvalidOperationException("The planning artifact package is not the approved version.");
        if (package.WorkstreamId.HasValue && package.WorkstreamId != board.WorkstreamId)
            throw new InvalidOperationException("The planning artifact package belongs to another workstream.");
        if (package.TeamId.HasValue && package.TeamId != board.TeamId)
            throw new InvalidOperationException("The planning artifact package belongs to another team.");
        if (expected.Members is null || expected.Members.Any(m => m is null))
            throw new InvalidOperationException("The approved planning package has missing members.");
        var expectedByRevision = expected.Members.ToDictionary(x => x.AcceptedRevisionId);
        if (package.Members.Count != expectedByRevision.Count || package.Members.Any(x =>
                !x.AcceptedRevisionId.HasValue || !expectedByRevision.ContainsKey(x.AcceptedRevisionId.Value)))
            throw new InvalidOperationException("The planning artifact package membership changed.");
        var revisionIds = expectedByRevision.Keys.ToList();
        var revisions = await db.ArtifactRevisions.AsNoTracking().Include(x => x.Artifact)
            .Where(x => revisionIds.Contains(x.Id) && x.OrganizationId == organizationId)
            .ToListAsync(token);
        if (revisions.Count != revisionIds.Count) throw new InvalidOperationException("A planning artifact revision is missing.");
        foreach (var revision in revisions)
        {
            var member = expectedByRevision[revision.Id];
            if (revision.Status != ArtifactRevisionStatus.Accepted || revision.ArtifactId != member.ArtifactId ||
                !string.Equals(revision.ContentSha256, member.Sha256, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(revision.Artifact?.DocumentType, member.TypeKey, StringComparison.Ordinal))
                throw new InvalidOperationException("A planning artifact revision no longer matches its approved digest.");
        }
        var digest = Shared.ArtifactPackageDigestCalculator.Calculate(package.Id, package.Version, expected.Members);
        if (!string.Equals(digest, expected.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The planning artifact package digest is invalid.");
        return expected.Members.Select(member => new Shared.WorkExecutionEvidence(
            "artifact-revision", member.TypeKey,
            JsonSerializer.Serialize(new
            {
                member.ArtifactId,
                revisionId = member.AcceptedRevisionId,
                sha256 = member.Sha256
            }, JsonOptions), "application/json")).ToList();
    }

    internal async Task ExecuteTrustedActionAsync(
        WorkSprintExecution execution, WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var action = trustedActions.SingleOrDefault(x => x.Action == stage.PlatformAction);
        if (action is null)
        {
            Block(stage, $"Trusted platform action '{stage.PlatformAction}' is not registered.", now); return;
        }
        stage.Status = WorkStageExecutionStatus.Running; stage.ItemExecution!.Status = WorkItemExecutionStatus.Running;
        var result = await action.ExecuteAsync(new(
            execution.OrganizationId, execution.BoardId, execution.Id, stage.ItemExecutionId!.Value,
            stage.Id, stage.ItemExecution.WorkItemId, stage.ItemExecution.ItemIdentifier,
            stage.PlatformAction!, JsonSerializer.SerializeToElement(new { }, JsonOptions)), cancellationToken);
        await RecordTrustedResultAsync(execution, policy, stage, result, now, cancellationToken);
    }

    private async Task RecordTrustedResultAsync(WorkSprintExecution execution, WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage, TrustedWorkActionResult result, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (result.OutcomeCode == "published_external_merge" &&
            !policy.Transitions.Any(t => t.FromStageKey == stage.StageKey && t.OutcomeCode == result.OutcomeCode))
            result = result with { Disposition = Shared.WorkExecutionDispositions.Blocked,
                Summary = "The branch is published. Confirm the external merge before continuing." };
        if (result.OutcomeCode is "integration_conflicts" or "target_changed" &&
            TaskIntegrationRework.Transition(policy, stage, result.OutcomeCode) is null)
            result = new(Shared.WorkExecutionDispositions.Blocked, "blocked",
                "The pinned workflow has no safe integration recovery path to its author or technical reviewer. A manager must correct the workflow.",
                result.Output, result.Diagnostics);
        var attempt = new WorkExecutionAttempt
        {
            Id = Guid.NewGuid(), StageExecutionId = stage.Id, Attempt = stage.Attempts.Count + 1,
            IdempotencyKey = $"trusted-action:{stage.Id:N}:{stage.Attempts.Count + 1}",
            Status = WorkExecutionAttemptStatus.Completed, CreatedAt = now, CompletedAt = timeProvider.GetUtcNow()
        };
        attempt.ResultJson = JsonSerializer.Serialize(new Shared.WorkExecutionOutcomeV1(stage.Id, attempt.Id,
            result.Disposition, result.OutcomeCode, result.Summary, result.Output, [], result.Diagnostics), JsonOptions);
        db.WorkExecutionAttempts.Add(attempt);
        if (result.OutcomeCode == "integration_conflicts")
            await RecordReviewDiscussionAsync(execution, policy, stage, attempt,
                JsonSerializer.Deserialize<Shared.WorkExecutionOutcomeV1>(attempt.ResultJson!, JsonOptions)!, now, cancellationToken);
        stage.LastOutcomeCode = result.OutcomeCode; stage.LastSummary = result.Summary;
        if (result.Disposition == Shared.WorkExecutionDispositions.Blocked)
            Block(stage, result.Summary, now);
        else if (result.Disposition == Shared.WorkExecutionDispositions.Failed)
            FailStage(stage, result.Summary, now);
        else
            await AdvanceAsync(execution, policy, stage, result.OutcomeCode, result.Summary, result.Output.GetRawText(), now, cancellationToken);
    }

    private static void CompleteTerminal(
        WorkSprintExecution execution, WorkStageExecution stage,
        WorkOrchestrationStage definition, DateTimeOffset now)
    {
        stage.Status = WorkStageExecutionStatus.Completed; stage.CompletedAt = now; stage.UpdatedAt = now;
        stage.ItemExecution!.Status = definition.IsSuccessfulTerminal
            ? WorkItemExecutionStatus.Completed : WorkItemExecutionStatus.Cancelled;
        stage.ItemExecution.CompletedAt = now; stage.ItemExecution.UpdatedAt = now;
        stage.ItemExecution.WorkItem!.Status = definition.IsSuccessfulTerminal
            ? WorkTaskStatus.Completed : WorkTaskStatus.Cancelled;
        stage.ItemExecution.WorkItem.UpdatedAt = now; stage.ItemExecution.WorkItem.Revision++;
        if (definition.ColumnId.HasValue) stage.ItemExecution.WorkItem.BoardColumnId = definition.ColumnId;
        execution.UpdatedAt = now; execution.Revision++;
    }

    private async Task AdvanceAsync(
        WorkSprintExecution execution, WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage, string outcomeCode, string summary, string outputJson, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var transition = TaskIntegrationRework.Transition(policy, stage, outcomeCode)
            ?? throw new InvalidOperationException($"Outcome '{outcomeCode}' is not valid for stage '{stage.StageKey}'.");
        var item = stage.ItemExecution!;
        var nextTraversal = item.Traversal + (transition.MaximumTraversals.HasValue ? 1 : 0);
        var rework = WorkReworkPolicy.Evaluate(stage, transition, outcomeCode, JsonSerializer.Deserialize<JsonElement>(outputJson));
        if (!rework.Allowed)
        {
            if (rework.ReviewRework)
            {
                Block(stage, rework.Reason!, now);
                await WorkReworkPolicy.QueueEscalationAsync(db, stage, rework, now, cancellationToken);
            }
            else FailStage(stage, rework.Reason!, now);
            return;
        }
        stage.Status = WorkStageExecutionStatus.Completed; stage.CompletedAt = now;
        stage.LastOutcomeCode = outcomeCode; stage.LastSummary = summary; stage.UpdatedAt = now;
        await StartTransitionAsync(execution, policy, stage, transition, nextTraversal, outputJson, now, cancellationToken);
    }

    private async Task StartTransitionAsync(WorkSprintExecution execution, WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage, WorkOrchestrationTransition transition, int nextTraversal,
        string outputJson, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var item = stage.ItemExecution!;
        item.Traversal = nextTraversal; item.UpdatedAt = now;
        if (transition.MaximumTraversals.HasValue && transition.ToStageKey is "development" or "specialist-execution" &&
            item.WorkItem!.DeliverySpecificationJson is { } deliveryJson &&
            JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(deliveryJson, JsonOptions)?.DeliveryPlanId.HasValue == true)
        {
            // A new task revision retains the prior candidate until integration; the
            // workspace broker then uses the story for post-integration fixes.
            // Keep older merged publications and QA evidence as historical records.
            item.WorkItem.AssignmentRevision++;
        }
        var snapshot = JsonSerializer.Deserialize<List<AssignmentSnapshot>>(execution.AssignmentSnapshotJson, JsonOptions) ?? [];
        var assignments = snapshot.Where(x => x.WorkItemId == item.WorkItemId).Select(x => new WorkItemStageAssignment
        {
            StageKey = x.StageKey, PrincipalKind = x.PrincipalKind,
            OrganizationUserId = x.OrganizationUserId, AgentInstallationId = x.AgentInstallationId,
            PlatformAction = x.PlatformAction
        }).ToList();
        var next = policy.Stages.Single(x => x.Key == transition.ToStageKey);
        var nextExecution = WorkOrchestrationService.CreateStageExecution(
            item, next, assignments, execution.StartedByOrganizationUserId, now);
        db.WorkStageExecutions.Add(nextExecution);
        try
        {
            if (await IntegratedCandidateResubmission.ResumeCarriedCandidateAsync(db, repositoryInputs,
                nextExecution, execution.StartedByOrganizationUserId, now, cancellationToken)) return;
        }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException)
        {
            FailStage(nextExecution, "The retained integrated candidate needs reconciliation before fresh QA: " + error.Message, now);
            return;
        }
        await TaskIntegrationRework.SeedWorkspaceAsync(db, stage, nextExecution, outputJson, now, cancellationToken);
        if (next.ColumnId.HasValue) item.WorkItem!.BoardColumnId = next.ColumnId;
        item.WorkItem!.Status = item.Status == WorkItemExecutionStatus.Blocked
            ? WorkTaskStatus.Blocked
            : next.Type switch
        {
            WorkOrchestrationStageType.ManagerApproval => WorkTaskStatus.WaitingForApproval,
            WorkOrchestrationStageType.Terminal when next.IsSuccessfulTerminal => WorkTaskStatus.Completed,
            _ => WorkTaskStatus.Assigned
        };
        item.WorkItem.UpdatedAt = now; item.WorkItem.Revision++;
        WorkOrchestrationBoardState.SynchronizeAgentCard(policy, nextExecution, now);
        execution.UpdatedAt = now; execution.Revision++;
        _ = outputJson;
    }

    // Installed QA agents forward capability failures in this envelope. Match the service's error
    // code at its documented position, never incidental words in a report, summary, or user input.
    internal static bool IsBusyQaInspection(WorkStageExecution stage, Shared.WorkExecutionOutcomeV1 outcome, bool legacy = false)
    {
        const string prefix = "QA could not invoke git.workspace.inspect.v2 (Conflict): ";
        if (PolicyKey(stage) != "quality" || stage.StageType != WorkOrchestrationStageType.AgentExecution ||
            stage.PrincipalKind != WorkOrchestrationPrincipalKind.AgentInstallation || stage.AgentInstallationId is null ||
            outcome is not { Disposition: Shared.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked" } ||
            outcome.Output.ValueKind != JsonValueKind.Object || !outcome.Output.TryGetProperty("qaProcessingError", out var reason) ||
            reason.ValueKind != JsonValueKind.String || reason.GetString() != outcome.Summary ||
            !outcome.Summary.StartsWith(prefix, StringComparison.Ordinal)) return false;
        try
        {
            using var body = JsonDocument.Parse(outcome.Summary[prefix.Length..]);
            var root = body.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("code", out var code) &&
                code.ValueKind == JsonValueKind.String && code.GetString() == "Conflict" &&
                root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String &&
                error.GetString()!.StartsWith(legacy
                    ? "workspace.operation_failed: Another trusted integration is using this repository; retry after it completes. Next step:"
                    : CSweet.TrustedServices.WorkspaceOperationErrors.RepositoryBusyCode + ": ", StringComparison.Ordinal);
        }
        catch (JsonException) { return false; }
    }

    private static void ScheduleRetryOrFail(
        WorkSprintExecution execution, WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage, string error, DateTimeOffset now)
    {
        if (error == AgentTicketFeedback.RepeatedIssueError || CSweet.Infrastructure.Setup.AgentWorkFailure.IsNonRetryable(error))
        {
            if (error != AgentTicketFeedback.RepeatedIssueError && stage.ItemExecution?.WorkItem is { } ticket)
            {
                ticket.Status = WorkTaskStatus.Blocked;
                ticket.BlockReason = CSweet.Infrastructure.Setup.AgentWorkFailure.DescribeBlocker(error);
                ticket.WaitingReason = null; ticket.WaitingDependencyJson = null; ticket.NextReviewAt = null;
                ticket.UpdatedAt = now; ticket.Revision++;
            }
            stage.Status = WorkStageExecutionStatus.Blocked; stage.RetryAt = null;
            stage.LastError = error; stage.UpdatedAt = now;
            stage.ItemExecution!.Status = WorkItemExecutionStatus.Blocked;
            stage.ItemExecution.BlockedReason = stage.ItemExecution.WorkItem!.BlockReason;
            execution.UpdatedAt = now; execution.Revision++;
            return;
        }
        var definition = policy.Stages.Single(x => x.Key == PolicyKey(stage));
        var retryAttempts = RetryAttemptCount(stage);
        if (retryAttempts >= definition.MaximumAttempts)
        {
            FailStage(stage, error, now); return;
        }
        var exponent = Math.Max(0, retryAttempts - 1);
        var seconds = Math.Min(definition.InitialRetryDelaySeconds * Math.Pow(2, exponent), definition.MaximumRetryDelaySeconds);
        var jitter = Math.Abs(stage.Id.GetHashCode()) % Math.Max(1, (int)Math.Ceiling(seconds * .2));
        stage.Status = WorkStageExecutionStatus.Backoff; stage.RetryAt = now.AddSeconds(seconds + jitter);
        stage.LastError = error; stage.UpdatedAt = now; stage.ItemExecution!.Status = WorkItemExecutionStatus.Pending;
        execution.UpdatedAt = now; execution.Revision++;
    }

    private static string? ValidateOutcome(
        WorkOrchestrationPolicyRevision policy, WorkStageExecution stage,
        WorkExecutionAttempt attempt, Shared.WorkExecutionOutcomeV1? outcome)
    {
        if (outcome is null) return "The execution result was empty.";
        if (outcome.StageExecutionId != stage.Id || outcome.AttemptId != attempt.Id)
            return "The execution result identifiers do not match the assigned attempt.";
        if (outcome.Disposition is not (Shared.WorkExecutionDispositions.Completed or
            Shared.WorkExecutionDispositions.Blocked or Shared.WorkExecutionDispositions.Failed))
            return $"Unknown disposition '{outcome.Disposition}'.";
        if (outcome.OutcomeCode is null || !TokenRegex().IsMatch(outcome.OutcomeCode)) return "The outcome code is invalid.";
        if (outcome.Disposition == Shared.WorkExecutionDispositions.Completed &&
            !policy.Transitions.Any(x => x.FromStageKey == stage.StageKey && x.OutcomeCode == outcome.OutcomeCode))
            return $"Unknown outcome '{outcome.OutcomeCode}' for stage '{stage.StageKey}'.";
        var schema = policy.Stages.Single(x => x.Key == PolicyKey(stage)).OutputSchemaJson;
        return outcome.Disposition == Shared.WorkExecutionDispositions.Completed
            ? Shared.WorkSchema.Check(schema, outcome.Output)?.ToString() : null;
    }

    internal async Task<bool> HasCapacityAsync(
        WorkSprintExecution execution, WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage, CancellationToken cancellationToken)
    {
        var active = new[] { WorkStageExecutionStatus.Dispatching, WorkStageExecutionStatus.Running };
        if (await db.WorkStageExecutions.CountAsync(x => active.Contains(x.Status), cancellationToken) >= policy.GlobalConcurrencyLimit) return false;
        if (await db.WorkStageExecutions.CountAsync(x => active.Contains(x.Status) &&
                (x.ItemExecution!.SprintExecution!.OrganizationId == execution.OrganizationId || x.DeliveryExecution!.Plan!.OrganizationId == execution.OrganizationId), cancellationToken) >= policy.OrganizationConcurrencyLimit) return false;
        if (await db.WorkStageExecutions.CountAsync(x => active.Contains(x.Status) &&
                (x.ItemExecution!.SprintExecution!.BoardId == execution.BoardId || x.DeliveryExecution!.BoardId == execution.BoardId), cancellationToken) >= policy.BoardConcurrencyLimit) return false;
        var definition = policy.Stages.Single(x => x.Key == PolicyKey(stage));
        var stageLimit = definition.ConcurrencyLimit ?? policy.DefaultStageConcurrencyLimit;
        if (await db.WorkStageExecutions.CountAsync(x => active.Contains(x.Status) && (x.StageKey == definition.Key || definition.Key == "quality" && x.StageKey == Shared.ReviewVerification.Stage) &&
                (x.ItemExecution!.SprintExecution!.BoardId == execution.BoardId || x.DeliveryExecution!.BoardId == execution.BoardId), cancellationToken) >= stageLimit) return false;
        if (definition.ColumnId.HasValue)
        {
            var column = await db.WorkBoardColumns.AsNoTracking().SingleAsync(
                x => x.Id == definition.ColumnId.Value, cancellationToken);
            if (column.WipPolicy == WorkBoardWipPolicy.HardLimit && column.WipLimit.HasValue)
            {
                var columnStageKeys = policy.Stages.Where(x => x.ColumnId == column.Id).Select(x => x.Key).ToArray();
                var inColumn = await db.WorkItemExecutions.CountAsync(x =>
                    x.SprintExecution!.BoardId == execution.BoardId &&
                    (x.WorkItem!.BoardColumnId == column.Id ||
                     x.Stages.Any(s => s.Status == WorkStageExecutionStatus.Dispatching && columnStageKeys.Contains(s.StageKey))) &&
                    x.Id != stage.ItemExecutionId &&
                    x.Status != WorkItemExecutionStatus.Completed &&
                    x.Status != WorkItemExecutionStatus.Cancelled,
                    cancellationToken);
                if (inColumn >= column.WipLimit.Value) return false;
            }
        }
        if (!stage.AgentInstallationId.HasValue) return true;
        var installationLimit = await InstallationConcurrencyLimitAsync(
            stage.AgentInstallationId.Value, cancellationToken);
        var assigneeLimit = Math.Min(policy.DefaultAssigneeConcurrencyLimit, installationLimit);
        return await db.WorkStageExecutions.CountAsync(x =>
            x.Id != stage.Id && x.AgentInstallationId == stage.AgentInstallationId &&
            (active.Contains(x.Status) || x.LastOutcomeCode == "awaiting-compute" &&
                (x.Status == WorkStageExecutionStatus.Backoff || x.Status == WorkStageExecutionStatus.Pending)),
            cancellationToken) < assigneeLimit;
    }

    private async Task<int> InstallationConcurrencyLimitAsync(
        Guid installationId, CancellationToken cancellationToken)
    {
        var manifest = await db.AgentInstallations.AsNoTracking()
            .Where(x => x.Id == installationId)
            .Select(x => x.PackageVersion!.ManifestJson)
            .SingleAsync(cancellationToken);
        try
        {
            using var document = JsonDocument.Parse(manifest);
            if (document.RootElement.TryGetProperty("runtime", out var runtime) &&
                runtime.TryGetProperty("maximumConcurrentJobs", out var maximum) &&
                maximum.TryGetInt32(out var value) && value > 0)
                return value;
        }
        catch (JsonException)
        {
            // Preflight will block installations with invalid manifests. Keep this
            // scheduler pass conservative if persisted data is damaged.
        }
        return 1;
    }

    private static bool DependenciesComplete(WorkItemExecution item, IEnumerable<WorkItemExecution> sprintItems)
    {
        var executions = sprintItems.ToDictionary(x => x.WorkItemId);
        return item.WorkItem!.Dependencies.All(dependency =>
            executions.TryGetValue(dependency.DependsOnWorkItemId, out var execution)
                ? execution.Status == WorkItemExecutionStatus.Completed
                // External prerequisites are checked from the database inside dispatch.
                : true);
    }

    internal static string[] FinalizedWorkspaceActions(
        Shared.WorkItemDeliverySpecification? delivery, IReadOnlyList<string> approvedCapabilities)
    {
        if (delivery is null || delivery.RepositoryId == Guid.Empty || string.IsNullOrWhiteSpace(delivery.BaseBranch)) return [];
        // Finalized custom-profile tickets use the same assignment-scoped Git path as software tickets.
        // Never infer publish or merge authority from a role name or a manifest declaration alone.
        var workspaceActions = new[]
        {
            CSweet.Agent.SDK.GitWorkspaceCapabilities.Prepare,
            CSweet.Agent.SDK.GitWorkspaceCapabilities.Refresh,
            CSweet.Agent.SDK.GitWorkspaceCapabilities.Inspect,
            CSweet.Agent.SDK.GitWorkspaceCapabilities.History,
            CSweet.Agent.SDK.GitWorkspaceCapabilities.Publish,
            CSweet.Agent.SDK.GitWorkspaceCapabilities.Cleanup
        };
        return workspaceActions.Where(x => approvedCapabilities.Contains(x, StringComparer.Ordinal)).ToArray();
    }

    private void EnsureAttemptGrants(
        WorkSprintExecution execution,
        Guid workItemId,
        Guid installationId,
        Guid attemptId,
        string stageKey,
        DateTimeOffset now,
        IReadOnlyList<string> finalizedWorkspaceActions)
    {
        var actions = new HashSet<string>(StringComparer.Ordinal)
        {
            WorkItemActions.Read,
            WorkItemActions.Comment
        };
        if (string.Equals(stageKey, "development", StringComparison.Ordinal))
        {
            actions.UnionWith([
                CSweet.Agent.SDK.GitWorkspaceCapabilities.Prepare,
                CSweet.Agent.SDK.GitWorkspaceCapabilities.Refresh,
                CSweet.Agent.SDK.GitWorkspaceCapabilities.Inspect,
                CSweet.Agent.SDK.GitWorkspaceCapabilities.Publish,
                CSweet.Agent.SDK.GitWorkspaceCapabilities.Cleanup
            ]);
        }
        else if (string.Equals(stageKey, "quality", StringComparison.Ordinal))
        {
            actions.Add(CSweet.Agent.SDK.GitMergeCapabilities.Review);
            actions.UnionWith([
                CSweet.Agent.SDK.GitWorkspaceCapabilities.Prepare,
                CSweet.Agent.SDK.GitWorkspaceCapabilities.Inspect,
                CSweet.Agent.SDK.GitWorkspaceCapabilities.Cleanup
            ]);
        }
        else if (string.Equals(stageKey, "technical-review", StringComparison.Ordinal))
        {
            actions.Add(CSweet.Agent.SDK.GitMergeCapabilities.Review);
        }
        else if (string.Equals(stageKey, "merge-decision", StringComparison.Ordinal))
        {
            actions.UnionWith([
                CSweet.Agent.SDK.GitMergeCapabilities.Review,
                CSweet.Agent.SDK.GitMergeCapabilities.Authorize
            ]);
        }

        if (stageKey is "development" or "specialist-execution") actions.UnionWith(finalizedWorkspaceActions);
        if (stageKey is "quality" or "technical-review" && finalizedWorkspaceActions.Contains(CSweet.Agent.SDK.GitWorkspaceCapabilities.History))
            actions.Add(CSweet.Agent.SDK.GitWorkspaceCapabilities.History);
        foreach (var action in actions)
            db.ScopedActionGrants.Add(new ScopedActionGrant
            {
                Id = Guid.NewGuid(), OrganizationId = execution.OrganizationId,
                SubjectKind = GrantSubjectKind.AgentInstallation, SubjectId = installationId,
                Action = action, ScopeKind = GrantScopeKind.WorkItem, ScopeId = workItemId,
                CanDelegate = false, GrantedBySubjectKind = GrantSubjectKind.AutomationIdentity,
                GrantedBySubjectId = execution.Id, GrantedAt = now, ExpiresAt = now.AddDays(1)
            });
        _ = attemptId;
    }

    private async Task RevokeAttemptGrantsAsync(
        WorkSprintExecution execution, WorkStageExecution stage, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!stage.AgentInstallationId.HasValue) return;
        var grants = await db.ScopedActionGrants.Where(x =>
            x.OrganizationId == execution.OrganizationId &&
            x.SubjectKind == GrantSubjectKind.AgentInstallation &&
            x.SubjectId == stage.AgentInstallationId.Value &&
            x.ScopeKind == GrantScopeKind.WorkItem &&
            x.ScopeId == stage.ItemExecution!.WorkItemId &&
            x.GrantedBySubjectKind == GrantSubjectKind.AutomationIdentity &&
            x.GrantedBySubjectId == execution.Id && x.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var grant in grants)
        {
            grant.RevokedAt = now;
            grant.Revision++;
        }
    }

    private static void Block(WorkStageExecution stage, string reason, DateTimeOffset now)
    {
        stage.Status = WorkStageExecutionStatus.Blocked; stage.LastError = reason; stage.UpdatedAt = now;
        stage.ItemExecution!.Status = WorkItemExecutionStatus.Blocked;
        stage.ItemExecution.BlockedReason = reason; stage.ItemExecution.UpdatedAt = now;
        stage.ItemExecution.WorkItem!.Status = WorkTaskStatus.Blocked;
        stage.ItemExecution.WorkItem.BlockReason = reason;
    }

    private static void FailStage(WorkStageExecution stage, string error, DateTimeOffset now)
    {
        stage.Status = WorkStageExecutionStatus.Failed; stage.LastError = error; stage.UpdatedAt = now;
        stage.ItemExecution!.Status = WorkItemExecutionStatus.Failed;
        stage.ItemExecution.BlockedReason = error; stage.ItemExecution.UpdatedAt = now;
        stage.ItemExecution.WorkItem!.Status = WorkTaskStatus.Failed;
        stage.ItemExecution.WorkItem.UpdatedAt = now; stage.ItemExecution.WorkItem.Revision++;
    }

    private void AddEvent(
        WorkSprintExecution execution, Guid? itemId, Guid? stageId, Guid? attemptId,
        string eventType, object data) => db.WorkOrchestrationEvents.Add(new WorkOrchestrationEvent
        {
            Id = Guid.NewGuid(), OrganizationId = execution.OrganizationId, BoardId = execution.BoardId,
            SprintExecutionId = execution.Id, ItemExecutionId = itemId, StageExecutionId = stageId,
            AttemptId = attemptId, EventType = eventType,
            DataJson = JsonSerializer.Serialize(data, JsonOptions), OccurredAt = timeProvider.GetUtcNow()
        });

    private sealed record AssignmentSnapshot(
        Guid WorkItemId, string StageKey, WorkOrchestrationPrincipalKind PrincipalKind,
        Guid? OrganizationUserId, Guid? AgentInstallationId, string? PlatformAction,
        string? RequirementsJson, string? SelectionEvidenceJson);

    [GeneratedRegex("^[a-z][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();
}
