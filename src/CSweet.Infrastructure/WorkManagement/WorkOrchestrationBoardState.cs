using System.Text.Json;
using CSweet.Contracts.Realtime;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Notifications;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using CSweet.Infrastructure.Persistence;
using CSweet.Domain.Setup;

namespace CSweet.Infrastructure.WorkManagement;

internal static partial class WorkOrchestrationBoardState
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    // Multiple stages may be created in one reconciliation with the same timestamp.
    // The persisted cursor, including its rework traversal, is authoritative.
    internal static WorkStageExecution CurrentStage(WorkItemExecution item) =>
        item.Stages.Single(x => x.StageKey == item.CurrentStageKey && x.Traversal == item.Traversal);
    // Called inside the inbox lease transaction, before the worker receives its payload.
    // Execution authorization must not wait for the next scheduler reconciliation.
    internal static async Task RecordClaimAsync(CSweetDbContext db, AgentWorkItem work,
        DateTimeOffset now, CancellationToken token)
    {
        if (work.SourceType == "WorkDeliveryStage")
        {
            var deliveryAttempt = await db.WorkExecutionAttempts.Include(x => x.StageExecution)!
                .ThenInclude(x => x!.DeliveryExecution)!.ThenInclude(x => x!.Plan)
                .SingleOrDefaultAsync(x => x.AgentWorkItemId == work.Id, token);
            var deliveryStage = deliveryAttempt?.StageExecution;
            var delivery = deliveryStage?.DeliveryExecution;
            if (delivery?.Plan is not { Status: "Active" } plan || plan.OrganizationId.ToString() != work.OrganizationId ||
                delivery.ScopeRevision != plan.ScopeRevision || delivery.CurrentStageKey != deliveryStage!.StageKey ||
                deliveryStage.AgentInstallationId != work.AgentInstallationId || delivery.Status != "Running" ||
                deliveryStage.Status is not (WorkStageExecutionStatus.Dispatching or WorkStageExecutionStatus.Running))
                throw new UnauthorizedAccessException("The delivery plan or authoritative review assignment is no longer active.");
            deliveryAttempt!.Status = WorkExecutionAttemptStatus.Running; deliveryAttempt.StartedAt ??= now;
            deliveryStage.Status = WorkStageExecutionStatus.Running; deliveryStage.UpdatedAt = now;
            await db.SaveChangesAsync(token);
            return;
        }
        if (work.SourceType != "WorkStageExecution") return;
        var attempt = await db.WorkExecutionAttempts
            .Include(x => x.StageExecution)!.ThenInclude(x => x!.ItemExecution)!.ThenInclude(x => x!.WorkItem)
            .Include(x => x.StageExecution)!.ThenInclude(x => x!.ItemExecution)!.ThenInclude(x => x!.SprintExecution)
            .SingleOrDefaultAsync(x => x.AgentWorkItemId == work.Id, token);
        if (attempt?.StageExecution is not { } stage) return;
        var execution = stage.ItemExecution!.SprintExecution!;
        if (execution.OrganizationId.ToString() != work.OrganizationId ||
            execution.Status != WorkSprintExecutionStatus.Active || stage.AgentInstallationId != work.AgentInstallationId ||
            stage.StageKey != stage.ItemExecution.CurrentStageKey ||
            stage.Status is not (WorkStageExecutionStatus.Dispatching or WorkStageExecutionStatus.Running)) return;
        attempt.Status = WorkExecutionAttemptStatus.Running;
        attempt.StartedAt ??= now;
        stage.Status = WorkStageExecutionStatus.Running;
        stage.LastError = null;
        stage.RetryAt = null;
        stage.UpdatedAt = now;
        stage.ItemExecution.Status = WorkItemExecutionStatus.Running;
        stage.ItemExecution.UpdatedAt = now;
        var policy = await db.WorkOrchestrationPolicyRevisions.AsNoTracking()
            .Include(x => x.Stages).Include(x => x.Transitions)
            .SingleAsync(x => x.Id == execution.PolicyRevisionId, token);
        SynchronizeAgentCard(policy, stage, now);
        await AgentTicketFeedback.RecordRecoveryAsync(db, stage.ItemExecution.WorkItem!, work.AgentInstallationId, work.Id, now, token);
        await SaveBoardChangesAsync(db, execution, now, token);
    }

    internal static void SynchronizeAgentCard(
        WorkOrchestrationPolicyRevision policy, WorkStageExecution stage, DateTimeOffset now)
    {
        if (stage.StageType != WorkOrchestrationStageType.AgentExecution &&
            !(stage.StageType == WorkOrchestrationStageType.MemberExecution &&
              stage.PrincipalKind == WorkOrchestrationPrincipalKind.AgentInstallation)) return;
        if (stage.Status is not (WorkStageExecutionStatus.Pending or WorkStageExecutionStatus.Dispatching or
            WorkStageExecutionStatus.Backoff or WorkStageExecutionStatus.Running)) return;

        var item = stage.ItemExecution!.WorkItem!;
        var definition = policy.Stages.Single(x => x.Key == WorkOrchestrator.PolicyKey(stage));
        if (stage.LastOutcomeCode == WorkOrchestrator.ReplanWait) return;
        var preparationWait = stage.LastOutcomeCode == WorkOrchestrator.ComputePreparationWait && stage.LastError is null;
        var computeContinuation = (stage.LastOutcomeCode == "awaiting-compute" || preparationWait) && stage.LastError is null;
        var running = stage.Status == WorkStageExecutionStatus.Running || computeContinuation;
        var waitingReason = stage.LastOutcomeCode == "prerequisite-unavailable" ? stage.LastSummary :
            stage.LastOutcomeCode == CSweet.Agent.SDK.WorkInputRequest.OutcomeCode &&
            item.WaitingDependencyJson is not null ? item.WaitingReason : computeContinuation && stage.Status != WorkStageExecutionStatus.Running
            ? stage.Status == WorkStageExecutionStatus.Backoff
                ? preparationWait ? "Waiting for browser compute preparation" : "Waiting for browser compute"
                : "Continuing QA after browser compute"
            : stage is { Status: WorkStageExecutionStatus.Backoff, LastOutcomeCode: "repository-busy" }
                ? "Waiting to retry QA inspection of the busy repository" : null;
        var column = (running ? definition.ColumnId : QueuedColumn(policy, stage) ?? definition.ColumnId) ?? item.BoardColumnId;
        var status = running ? WorkTaskStatus.Running : WorkTaskStatus.Ready;
        if (item.BoardColumnId == column && item.Status == status && item.BlockReason is null && item.WaitingReason == waitingReason) return;
        item.BoardColumnId = column;
        item.Status = status;
        item.BlockReason = null;
        item.WaitingReason = waitingReason;
        item.UpdatedAt = now;
        item.Revision++;
    }

    // Queue successors stay queued until claimed. Later review stages retain their own columns.
    private static Guid? QueuedColumn(WorkOrchestrationPolicyRevision policy, WorkStageExecution stage) =>
        policy.Stages.Where(x => x.Type == WorkOrchestrationStageType.Queue && x.ColumnId.HasValue &&
                policy.Transitions.Any(t => t.FromStageKey == x.Key && t.ToStageKey == stage.StageKey))
            .OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.ColumnId).FirstOrDefault();

    internal static bool HasBlocker(WorkTask ticket) =>
        WorkDependencyStatus.Hold(ticket.Status.ToString(), ticket.BlockReason, false) == WorkTicketHold.Blocked;

    // The stage owns the wait. Only a stopped prerequisite needs a board manager.
    // Callers commit the ticket revision with the readiness, replan or retest operation.
    internal static async Task<bool> WaitForPrerequisitesAsync(CSweetDbContext db, WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage, IReadOnlyCollection<WorkItemExecution> remaining, CancellationToken token,
        bool replaceBlocker = false)
    {
        var ticket = stage.ItemExecution!.WorkItem!;
        var stopped = remaining.Any(i => i.Status is WorkItemExecutionStatus.Cancelled or WorkItemExecutionStatus.Failed);
        var identifiers = remaining.Select(i => string.IsNullOrEmpty(i.ItemIdentifier) ? i.WorkItem!.Identifier : i.ItemIdentifier);
        var reason = "Waiting for " + string.Join(", ", identifiers.Distinct().Order(StringComparer.Ordinal));
        if (stopped) reason += ". The board manager must replace the prerequisite, change scope or cancel this work.";
        var blocker = stopped ? reason : null;
        var wait = stopped ? null : reason;
        var waiting = stage is { Status: WorkStageExecutionStatus.Backoff, LastOutcomeCode: WorkOrchestrator.ReplanWait };
        if (waiting && stage.LastSummary == reason && ticket.Status == WorkTaskStatus.Ready &&
            ticket.BlockReason == blocker && ticket.WaitingReason == wait) return false;

        stage.Status = WorkStageExecutionStatus.Backoff;
        stage.LastOutcomeCode = WorkOrchestrator.ReplanWait;
        stage.LastSummary = reason;
        stage.RetryAt = null;
        // Initial scheduling can defer dispatch but cannot lift an unrelated hold.
        if (!waiting && !replaceBlocker && HasBlocker(ticket)) return true;

        // An accepted replan or automatic retest can still be parked in the old Blocked column.
        if (ticket.Status == WorkTaskStatus.Blocked)
            ticket.BoardColumnId = QueuedColumn(policy, stage)
                ?? policy.Stages.Single(s => s.Key == WorkOrchestrator.PolicyKey(stage)).ColumnId
                ?? await db.WorkBoardColumns.Where(c => c.BoardId == ticket.BoardId && c.Category == WorkBoardColumnCategory.ToDo)
                    .OrderByDescending(c => c.Position).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(token)
                ?? ticket.BoardColumnId;
        ticket.Status = WorkTaskStatus.Ready;
        ticket.BlockReason = blocker;
        ticket.WaitingReason = wait;
        return true;
    }

    /// <summary>
    /// A stage that needs a person (Blocked, or Failed with its automatic retries spent) parks its card in the
    /// board's Blocked column, creating the column when the board has none. The board then shows what the
    /// ticket needs, and moving the card back to a ready column retries it.
    /// </summary>
    internal static async Task ParkBlockedCardsAsync(
        CSweetDbContext db, WorkSprintExecution execution, DateTimeOffset now, CancellationToken token, Guid? onlyItem = null)
    {
        var parked = execution.Items.Where(x => (onlyItem == null || x.Id == onlyItem) && x.WorkItem is not null &&
                CurrentStage(x) is
                    { Status: WorkStageExecutionStatus.Blocked or WorkStageExecutionStatus.Failed })
            .ToList();
        if (parked.Count == 0) return;
        var column = await WorkBoardBlockedColumn.EnsureAsync(db, execution.BoardId, now, token);
        foreach (var item in parked)
        {
            var card = item.WorkItem!;
            if (card.BoardColumnId == column.Id) continue;
            card.BoardColumnId = column.Id;
            if (card.Status is not (WorkTaskStatus.Blocked or WorkTaskStatus.Failed)) card.Status = WorkTaskStatus.Blocked;
            card.BlockReason ??= item.BlockedReason;
            card.UpdatedAt = now;
            card.Revision++;
        }
    }

    internal static async Task SaveBoardChangesAsync(CSweetDbContext db, WorkSprintExecution execution, DateTimeOffset now,
        CancellationToken token, WorkDeliveryPlan? amendedPlan = null)
    {
        await SynchronizeTaskArtifactGrantsAsync(db, execution, now, token, amendedPlan);
        db.ChangeTracker.DetectChanges();
        var completedDeliveryStages = db.ChangeTracker.Entries<WorkStageExecution>().Where(x =>
            x.Entity.ItemExecution?.SprintExecutionId == execution.Id && x.Entity.Status == WorkStageExecutionStatus.Completed &&
            (x.State == EntityState.Added || x.Property(s => s.Status).IsModified)).Select(x => x.Entity).ToList();
        foreach (var stage in completedDeliveryStages)
        {
            var task = stage.ItemExecution!.WorkItem!;
            if (task.DeliverySpecificationJson is not { } deliveryJson ||
                JsonSerializer.Deserialize<CSweet.WorkManagement.Contracts.WorkItemDeliverySpecification>(deliveryJson, JsonOptions)?.DeliveryPlanId is not { } planId) continue;
            var plan = await db.WorkDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(x => x.Id == planId && x.OrganizationId == execution.OrganizationId, token);
            if (plan is null) continue;
            var wake = new CSweet.WorkManagement.Contracts.GenericResourceEvent(Guid.NewGuid(), now,
                new(execution.OrganizationId, plan.WorkstreamId, null, execution.BoardId, task.Id, null, null, execution.Id, null, null),
                "WorkDeliveryPlan", planId, plan.Revision, "project-delivery", $"task.{stage.StageKey}.{stage.LastOutcomeCode}",
                JsonSerializer.SerializeToElement(new { stageId = stage.Id, itemId = task.Id, scopeRevision = plan.ScopeRevision }, JsonOptions));
            db.AgentPlatformEventOutbox.Add(new() { Id = Guid.NewGuid(), OrganizationId = execution.OrganizationId,
                EventType = CSweet.WorkManagement.Contracts.WorkDeliveryCapabilities.Changed, DataJson = JsonSerializer.Serialize(wake, JsonOptions),
                IdempotencyKey = $"delivery-task-stage:{stage.Id:N}:{stage.Attempts.Count}:{stage.UpdatedAt.UtcTicks}", OccurredAt = now, NextAttemptAt = now });
        }
        var stopped = db.ChangeTracker.Entries<WorkStageExecution>().Where(x =>
            x.Entity.ItemExecution?.SprintExecutionId == execution.Id &&
            x.Entity.Status is WorkStageExecutionStatus.Blocked or WorkStageExecutionStatus.Failed &&
            (x.State == EntityState.Added || x.Property(s => s.Status).IsModified)).Select(x => x.Entity).ToList();
        if (stopped.Count > 0)
        {
            var board = await db.WorkBoards.AsNoTracking().SingleAsync(x => x.Id == execution.BoardId, token);
            foreach (var stage in stopped)
            {
                if (board.WorkstreamId is not { } projectId) continue;
                var wake = new CSweet.WorkManagement.Contracts.GenericResourceEvent(Guid.NewGuid(), now,
                    new(execution.OrganizationId, projectId, board.TeamId, board.Id,
                        stage.ItemExecution!.WorkItemId, null, null, execution.Id, null, null),
                    "WorkItem", stage.ItemExecution.WorkItemId, stage.ItemExecution.WorkItem!.Revision,
                    stage.ItemExecution.WorkItem.TypeKey, "stage.recovery-required",
                    JsonSerializer.SerializeToElement(new { stageId = stage.Id, stage.StageKey, stage.LastError }, JsonOptions));
                db.AgentPlatformEventOutbox.Add(new()
                {
                    Id = Guid.NewGuid(), OrganizationId = execution.OrganizationId,
                    EventType = CSweet.WorkManagement.Contracts.WorkstreamEventNames.WorkItemChangedV1,
                    DataJson = JsonSerializer.Serialize(wake, JsonOptions),
                    IdempotencyKey = $"stage-recovery:{stage.Id:N}:{stage.Attempts.Count}:{stage.UpdatedAt.UtcTicks}",
                    OccurredAt = now, NextAttemptAt = now
                });
            }
        }
        var changed = db.ChangeTracker.Entries<WorkTask>().Where(x =>
            x.Entity.BoardId == execution.BoardId && x.State == EntityState.Modified &&
            (x.Property(p => p.Status).IsModified || x.Property(p => p.BoardColumnId).IsModified || x.Property(p => p.Revision).IsModified))
            .Select(x => x.Entity).ToList();
        if (changed.Count > 0)
        {
            var recipients = await ResolveRealtimeRecipientsAsync(db, execution.OrganizationId, execution.BoardId, now, token);
            foreach (var item in changed)
                db.ApplicationRealtimeOutbox.Add(new ApplicationRealtimeOutboxItem
                {
                    Id = Guid.NewGuid(), OrganizationId = execution.OrganizationId,
                    RecipientOrganizationUserIdsJson = JsonSerializer.Serialize(recipients, JsonOptions),
                    EventType = AppRealtimeEvents.WorkBoardChanged,
                    Subject = $"organizations/{execution.OrganizationId:D}/work/boards/{execution.BoardId:D}",
                    DataJson = JsonSerializer.Serialize(new { boardId = execution.BoardId, itemId = item.Id,
                        changeType = "item.updated", revision = item.Revision }, JsonOptions),
                    Status = ApplicationRealtimeOutboxStatus.Pending, NextAttemptAt = now, OccurredAt = now
                });
        }
        await db.SaveChangesAsync(token);
    }

    // Enqueue before the caller saves, so lifecycle state and its refresh hint commit together.
    internal static async Task QueueSprintChangedAsync(CSweetDbContext db, WorkSprint sprint,
        string changeType, DateTimeOffset now, CancellationToken token)
    {
        var recipients = await ResolveRealtimeRecipientsAsync(db, sprint.OrganizationId, sprint.BoardId, now, token, includeSprintReaders: true);
        db.ApplicationRealtimeOutbox.Add(new ApplicationRealtimeOutboxItem
        {
            Id = Guid.NewGuid(), OrganizationId = sprint.OrganizationId,
            RecipientOrganizationUserIdsJson = JsonSerializer.Serialize(recipients, JsonOptions),
            EventType = AppRealtimeEvents.WorkBoardChanged,
            Subject = $"organizations/{sprint.OrganizationId:D}/work/boards/{sprint.BoardId:D}",
            DataJson = JsonSerializer.Serialize(new { boardId = sprint.BoardId, sprintId = sprint.Id,
                changeType, revision = sprint.Revision }, JsonOptions),
            Status = ApplicationRealtimeOutboxStatus.Pending, NextAttemptAt = now, OccurredAt = now
        });
    }

    private static async Task<List<Guid>> ResolveRealtimeRecipientsAsync(CSweetDbContext db,
        Guid organizationId, Guid boardId, DateTimeOffset now, CancellationToken token, bool includeSprintReaders = false)
    {
        var grants = await db.ScopedActionGrants.AsNoTracking().Where(x =>
            x.OrganizationId == organizationId && x.SubjectKind == GrantSubjectKind.OrganizationUser &&
            x.RevokedAt == null &&
            (x.ScopeKind == GrantScopeKind.Organization || (x.ScopeKind == GrantScopeKind.Board && x.ScopeId == boardId)) &&
            (x.Action == WorkBoardActions.Read || x.Action == WorkItemActions.Read ||
             (includeSprintReaders && x.Action == WorkSprintActions.Read)))
            .Select(x => new { x.SubjectId, x.Action, x.ExpiresAt }).ToListAsync(token);
        grants = grants.Where(x => !x.ExpiresAt.HasValue || x.ExpiresAt > now).ToList();
        var readers = grants.Where(x => x.Action == WorkBoardActions.Read).Select(x => x.SubjectId)
            .Intersect(grants.Where(x => x.Action == WorkItemActions.Read ||
                (includeSprintReaders && x.Action == WorkSprintActions.Read)).Select(x => x.SubjectId)).ToList();
        return await db.CoreOrganizationUsers.AsNoTracking().Where(x =>
            readers.Contains(x.Id) && x.OrganizationId == organizationId &&
            x.EmployeeType == EmployeeType.Human && x.IsActive).Select(x => x.Id).ToListAsync(token);
    }
}
