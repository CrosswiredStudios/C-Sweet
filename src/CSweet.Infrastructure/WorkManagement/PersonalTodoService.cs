using CSweet.Infrastructure.Setup;
using System.Text.Json;
using System.Diagnostics.Metrics;
using CSweet.Application.WorkManagement;
using CSweet.Contracts.Communications;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkItemMutationEngine(CSweetDbContext db, TimeProvider clock,
    CSweet.Application.Communications.IAgentCoordinationService? coordination = null,
    Func<CSweet.Application.Communications.IAgentCoordinationService>? coordinationFactory = null) : IWorkItemMutationEngine
{
    private CSweet.Application.Communications.IAgentCoordinationService? Coordination =>
        coordination ?? coordinationFactory?.Invoke();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan ClaimDuration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AgentFailureRecoveryWindow = TimeSpan.FromHours(24);
    private static readonly TimeSpan MaximumAgentFailureRecoveryDelay = TimeSpan.FromMinutes(15);
    private const int SoftOpenItemLimit = 100;
    private const int HardOpenItemLimit = 250;
    private static readonly Meter Meter = new("CSweet.Application.PersonalWork");
    private static readonly Counter<long> SoftLimitWarnings = Meter.CreateCounter<long>("csweet.personal_work.soft_limit_warnings");
    private static readonly Counter<long> HardLimitRejections = Meter.CreateCounter<long>("csweet.personal_work.hard_limit_rejections");
    private static readonly IReadOnlySet<string> OwnerActions = new HashSet<string>(
        [PersonalTodoActions.CreatePlan, PersonalTodoActions.ReportPlanTask,
         PersonalTodoActions.Read, PersonalTodoActions.Add, PersonalTodoActions.Reorder, PersonalTodoActions.Requeue,
         PersonalTodoActions.Activate,
         PersonalTodoActions.Claim, PersonalTodoActions.Complete, PersonalTodoActions.Block,
         PersonalTodoActions.Release, PersonalTodoActions.Defer, PersonalTodoActions.Update,
         PersonalTodoActions.Archive, PersonalTodoActions.Restore, PersonalTodoActions.Cancel], StringComparer.Ordinal);
    // Comment authority is granted to human owners only. The agent protocol routes personal boards
    // exclusively through personal-todo actions, so an agent-subject work.item.* grant here would
    // never be exercisable.
    private static readonly IReadOnlySet<string> HumanOwnerActions = new HashSet<string>(
        [PersonalTodoActions.Read, PersonalTodoActions.Add, PersonalTodoActions.Reorder,
         PersonalTodoActions.Activate,
         PersonalTodoActions.Requeue, PersonalTodoActions.Complete, PersonalTodoActions.Block,
         PersonalTodoActions.Release, PersonalTodoActions.Defer, PersonalTodoActions.Update,
         PersonalTodoActions.Archive, PersonalTodoActions.Restore, PersonalTodoActions.Cancel,
         WorkItemActions.Comment, WorkItemActions.ReadComments,
         WorkItemActions.UpdateComment, WorkItemActions.DeleteComment], StringComparer.Ordinal);
    // Managers keep their existing reporting access. They deliberately do not receive comment
    // authority, so a manager cannot post on another person's or an agent's personal tickets.
    private static readonly IReadOnlySet<string> ManagerActions = new HashSet<string>(
        [PersonalTodoActions.Read, PersonalTodoActions.Add, PersonalTodoActions.Reorder,
         PersonalTodoActions.Activate,
         PersonalTodoActions.Requeue], StringComparer.Ordinal);
    /// <summary>
    /// Every action a personal board may carry. Grant reconciliation is scoped by this set, so a new
    /// personal-board action must be added here or the next reconcile pass will revoke it.
    /// </summary>
    // Use an array so membership queries translate to SQL; IReadOnlySet.Contains does not.
    private static readonly string[] PersonalBoardActions =
        PersonalTodoActions.All
            .Append(WorkItemActions.Transfer)
            .Append(WorkItemActions.Comment)
            .Append(WorkItemActions.ReadComments)
            .Append(WorkItemActions.UpdateComment)
            .Append(WorkItemActions.DeleteComment)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    public async Task ReconcileAsync(CancellationToken cancellationToken = default)
    {
        var activeOwners = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.IsActive)
            .Select(x => new { x.OrganizationId, x.Id })
            .ToListAsync(cancellationToken);
        foreach (var owner in activeOwners)
            await EnsureBoardAsync(owner.OrganizationId, owner.Id, cancellationToken);

        await RetainUnstartedProjectRequestsAsync(cancellationToken);
        var activeOwnerIds = activeOwners.Select(x => x.Id).ToHashSet();
        var inactiveBoardIds = await db.WorkBoards.AsNoTracking()
            .Where(x => x.Kind == WorkBoardKind.Personal &&
                (!x.OwnerOrganizationUserId.HasValue ||
                 !activeOwnerIds.Contains(x.OwnerOrganizationUserId.Value)))
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        await CoalesceAvailableDeliveriesAsync(now, cancellationToken);
        await ReconcileRequirementInvestigationsAsync(now, cancellationToken);
        await WakeResolvedManagerReviewsAsync(now, cancellationToken);
        await RecoverBlockedCoordinationCommitmentsAsync(now, cancellationToken);
        await RetireCompletionTrackersAsync(now, cancellationToken);
        await RecoverAgentUpdatedBlockedWorkAsync(now, cancellationToken);
        await RecoverProviderBlockedWorkAsync(now, cancellationToken);
        await RecoverAgentFailureWithBackoffAsync(now, cancellationToken);
        await RecoverRejectedPipelineWaitsAsync(now, cancellationToken);
        await RecoverCoordinationWaitsAsync(cancellationToken);
        await RecoverDependencyWaitsAsync(cancellationToken);
        var dueReviews = await db.CoreWorkTasks
            .Include(x => x.Board)
            .Where(x => x.Board != null && (x.Board.Kind == WorkBoardKind.Personal || x.Board.WorkstreamId != null && x.PersonalWorkContextJson != null) &&
                x.Status == WorkTaskStatus.Running && x.ClaimEventId == null && x.ClaimExpiresAt == null && x.NextReviewAt != null &&
                x.NextReviewAt <= now)
            .ToListAsync(cancellationToken);
        var replacementWakeItemIds = new HashSet<Guid>();
        foreach (var item in dueReviews)
        {
            if (item.Status != WorkTaskStatus.Running || item.ClaimEventId is not null || item.ClaimExpiresAt is not null)
                continue;
            var owner = await db.CoreOrganizationUsers.SingleOrDefaultAsync(x =>
                x.Id == item.AssignedEmployeeId && x.IsActive &&
                x.AgentInstallationId != null, cancellationToken);
            if (owner is null) continue;
            var todoColumnId = await db.WorkBoardColumns.AsNoTracking()
                .Where(x => x.BoardId == item.BoardId && x.Category == WorkBoardColumnCategory.ToDo)
                .Select(x => x.Id).SingleAsync(cancellationToken);
            item.Status = WorkTaskStatus.Ready;
            item.BoardColumnId = todoColumnId;
            item.NextReviewAt = null;
            item.WaitingReason = null; item.WaitingDependencyJson = null;
            item.WaitingOnOrganizationUserId = null;
            item.Revision++;
            item.UpdatedAt = now;
            await QueueAvailableAsync(item.OrganizationId, owner, item.BoardId!.Value, item.Id, now,
                cancellationToken);
            replacementWakeItemIds.Add(item.Id);
        }

        if (inactiveBoardIds.Count > 0)
        {
            var inactiveGrants = await db.ScopedActionGrants.Where(x =>
                x.ScopeKind == GrantScopeKind.Board && x.ScopeId.HasValue &&
                inactiveBoardIds.Contains(x.ScopeId.Value) && x.RevokedAt == null &&
                PersonalBoardActions.Contains(x.Action))
                .ToListAsync(cancellationToken);
            foreach (var grant in inactiveGrants)
            {
                grant.RevokedAt = now;
                grant.Revision++;
            }
        }

        var expired = await db.CoreWorkTasks
            .Include(x => x.Board)
            .Where(x => x.Board != null && (x.Board.Kind == WorkBoardKind.Personal || x.Board.WorkstreamId != null && x.PersonalWorkContextJson != null) &&
                x.Status == WorkTaskStatus.Running && x.ClaimExpiresAt != null &&
                x.ClaimExpiresAt < now)
            .ToListAsync(cancellationToken);
        foreach (var item in expired)
        {
            if (!item.IsExecutable && item.CreationIdempotencyKey?.StartsWith(ChiefWorkCards.Prefix, StringComparison.Ordinal) == true)
            {
                await SetChiefAuditCardStateAsync(item, WorkTaskStatus.Blocked,
                    "The execution claim expired. Review the recorded attempt before retrying.", now, cancellationToken);
                continue;
            }
            var owner = await db.CoreOrganizationUsers.SingleOrDefaultAsync(x =>
                x.Id == item.AssignedEmployeeId && x.IsActive &&
                x.AgentInstallationId != null, cancellationToken);
            if (owner is null)
                continue;
            var todoColumnId = await db.WorkBoardColumns.AsNoTracking()
                .Where(x => x.BoardId == item.BoardId && x.Category == WorkBoardColumnCategory.ToDo)
                .Select(x => x.Id).SingleAsync(cancellationToken);
            item.Status = WorkTaskStatus.Ready;
            item.BoardColumnId = todoColumnId;
            item.ClaimEventId = null;
            item.ClaimExpiresAt = null;
            item.NextReviewAt = null;
            item.WaitingReason = null; item.WaitingDependencyJson = null;
            item.WaitingOnOrganizationUserId = null;
            item.Revision++;
            item.UpdatedAt = now;
            await QueueAvailableAsync(item.OrganizationId, owner, item.BoardId!.Value, item.Id, now,
                cancellationToken);
            replacementWakeItemIds.Add(item.Id);
        }

        var strandedReady = await db.CoreWorkTasks.AsNoTracking()
            .Where(x => x.Board != null && (x.Board.Kind == WorkBoardKind.Personal || x.Board.WorkstreamId != null && x.PersonalWorkContextJson != null) &&
                x.AssignedEmployeeId.HasValue && x.ArchivedAt == null &&
                x.Status == WorkTaskStatus.Ready && x.IsExecutable)
            .Select(x => new
            {
                x.Id,
                x.OrganizationId,
                x.BoardId,
                OwnerId = x.AssignedEmployeeId!.Value
            })
            .ToListAsync(cancellationToken);
        foreach (var ready in strandedReady.Where(x => !replacementWakeItemIds.Contains(x.Id)))
        {
            var owner = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == ready.OwnerId && x.IsActive && x.EmployeeType == EmployeeType.Agent &&
                x.AgentInstallationId != null, cancellationToken);
            if (owner is null) continue;
            var prefix = $"personal-todo-available:{ready.Id:N}:";
            var hasPendingWake = await db.AgentPlatformEventOutbox.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == ready.OrganizationId &&
                x.EventType == Wire.PersonalTodoEvents.Available &&
                x.Status == AgentPlatformEventOutboxStatus.Pending &&
                x.IdempotencyKey.StartsWith(prefix), cancellationToken);
            if (hasPendingWake) continue;
            // SDK failures release a claim before reporting the failed delivery. Dead-lettered
            // deliveries have exhausted recovery (or failed permanently); reconciliation must
            // not reset their attempt budget by creating a fresh availability event.
            var lastDelivery = await db.AgentWorkItems.AsNoTracking().Where(x =>
                    x.AgentInstallationId == owner.AgentInstallationId && x.IdempotencyKey.StartsWith(prefix))
                .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(cancellationToken);
            if (lastDelivery?.Status == AgentWorkStatus.DeadLetter)
            {
                var task = await db.CoreWorkTasks.SingleAsync(x => x.Id == ready.Id, cancellationToken);
                if (task.Status == WorkTaskStatus.Ready && task.ClaimEventId == null)
                {
                    var board = await db.WorkBoards.Include(x => x.Columns).SingleAsync(x => x.Id == ready.BoardId, cancellationToken);
                    task.Status = WorkTaskStatus.Blocked;
                    task.BoardColumnId = ColumnForStatus(board, WorkTaskStatus.Blocked).Id;
                    task.BlockReason = await DescribeDeliveryFailureAsync(lastDelivery.Id, lastDelivery.LastError, cancellationToken);
                    if (AgentWorkFailure.IsRecoverableAtAttentionReview(lastDelivery.LastError))
                    {
                        var recentFailureCount = await CountRecentRecoverableDeliveryFailuresAsync(
                            owner.AgentInstallationId!.Value, prefix, now, cancellationToken);
                        task.NextReviewAt = AgentFailureRetryAt(lastDelivery.CompletedAt ?? lastDelivery.CreatedAt,
                            recentFailureCount);
                        task.WaitingReason = "Waiting for automatic agent-run recovery.";
                    }
                    await BlockRunningPlanChildrenAsync(task, task.BlockReason, cancellationToken);
                    await AddBlockedNotificationsAsync(task, board, task.BlockReason, now, cancellationToken);
                    task.Revision++;
                    task.UpdatedAt = now;
                }
                continue;
            }
            var lastWake = await db.AgentPlatformEventOutbox.AsNoTracking()
                .Where(x => x.OrganizationId == ready.OrganizationId &&
                    x.EventType == Wire.PersonalTodoEvents.Available &&
                    x.IdempotencyKey.StartsWith(prefix))
                .MaxAsync(x => (DateTimeOffset?)x.OccurredAt, cancellationToken);
            if (lastWake.HasValue && lastWake.Value > now.AddMinutes(-1)) continue;
            await QueueAvailableAsync(ready.OrganizationId, owner, ready.BoardId!.Value, ready.Id, now,
                cancellationToken);
        }
        if (db.ChangeTracker.HasChanges())
            await SaveChangesWithRealtimeAsync(cancellationToken);
    }

    private async Task RecoverProviderBlockedWorkAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var blocked = await db.CoreWorkTasks
            .Include(x => x.Board)
            .Where(x => x.Board != null && (x.Board.Kind == WorkBoardKind.Personal || x.Board.WorkstreamId != null && x.PersonalWorkContextJson != null) &&
                x.AssignedEmployeeId.HasValue && x.ArchivedAt == null &&
                x.IsExecutable && x.Status == WorkTaskStatus.Blocked)
            .ToListAsync(cancellationToken);
        foreach (var item in blocked.Where(x => x.BlockReason?.StartsWith(AgentTicketFeedback.RepeatedIssuePrefix, StringComparison.Ordinal) != true && AgentWorkFailure.IsLlmProviderBlocker(x.BlockReason)))
        {
            var owner = await db.CoreOrganizationUsers.SingleOrDefaultAsync(x =>
                x.Id == item.AssignedEmployeeId && x.IsActive &&
                x.EmployeeType == EmployeeType.Agent && x.AgentInstallationId != null,
                cancellationToken);
            if (owner is null) continue;
            var failedProviderId = await db.AgentRunLogs.AsNoTracking()
                .Where(x => x.AgentInstallationId == owner.AgentInstallationId &&
                    x.Status == "Failed" && x.StartedAt <= item.UpdatedAt)
                .OrderByDescending(x => x.StartedAt)
                .Select(x => (Guid?)x.ProviderProfileId)
                .FirstOrDefaultAsync(cancellationToken);
            if (!failedProviderId.HasValue) continue;
            var providerRecovered = await db.LlmProviderProfiles.AsNoTracking().AnyAsync(x =>
                x.Id == failedProviderId.Value && x.IsEnabled &&
                (x.UpdatedAt > item.UpdatedAt || x.LastSuccessfulConnectionAt > item.UpdatedAt),
                cancellationToken);
            if (!providerRecovered) continue;
            var board = await db.WorkBoards.Include(x => x.Columns)
                .SingleAsync(x => x.Id == item.BoardId, cancellationToken);
            item.Status = WorkTaskStatus.Ready;
            item.BoardColumnId = ColumnForStatus(board, WorkTaskStatus.Ready).Id;
            item.BlockReason = null;
            item.ClaimEventId = null;
            item.ClaimExpiresAt = null;
            item.NextReviewAt = null;
            item.WaitingReason = null; item.WaitingDependencyJson = null;
            item.WaitingOnOrganizationUserId = null;
            item.Revision++;
            item.UpdatedAt = now;
            await ReopenBlockedPlanChildrenAsync(item, cancellationToken);
            await QueueAvailableAsync(item.OrganizationId, owner, board.Id, item.Id, now,
                cancellationToken);
        }
    }

    private async Task RecoverAgentUpdatedBlockedWorkAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var blocked = await db.CoreWorkTasks
            .Include(x => x.Board)
            .Where(x => x.Board != null && (x.Board.Kind == WorkBoardKind.Personal || x.Board.WorkstreamId != null && x.PersonalWorkContextJson != null) &&
                x.AssignedEmployeeId.HasValue && x.ArchivedAt == null &&
                x.IsExecutable && x.Status == WorkTaskStatus.Blocked)
            .ToListAsync(cancellationToken);
        foreach (var item in blocked.Where(x => AgentWorkFailure.IsDevelopmentBlocker(x.BlockReason)))
        {
            var owner = await db.CoreOrganizationUsers.SingleOrDefaultAsync(x =>
                x.Id == item.AssignedEmployeeId && x.IsActive &&
                x.EmployeeType == EmployeeType.Agent && x.AgentInstallationId != null,
                cancellationToken);
            if (owner?.AgentInstallationId is not { } installationId ||
                item.AssignedAgentInstallationId != installationId)
                continue;
            var installationUpdatedAt = await db.AgentInstallations.AsNoTracking()
                .Where(x => x.Id == installationId && x.IsEnabled &&
                    x.RevisionStatus == PluginRevisionStatus.Active)
                .Select(x => (DateTimeOffset?)x.UpdatedAt)
                .SingleOrDefaultAsync(cancellationToken);
            if (installationUpdatedAt is null || installationUpdatedAt <= item.UpdatedAt)
                continue;

            var board = await db.WorkBoards.Include(x => x.Columns)
                .SingleAsync(x => x.Id == item.BoardId, cancellationToken);
            item.Status = WorkTaskStatus.Ready;
            item.BoardColumnId = ColumnForStatus(board, WorkTaskStatus.Ready).Id;
            item.BlockReason = null;
            item.ClaimEventId = null;
            item.ClaimExpiresAt = null;
            item.NextReviewAt = null;
            item.WaitingReason = null; item.WaitingDependencyJson = null;
            item.WaitingOnOrganizationUserId = null;
            item.Revision++;
            item.UpdatedAt = now;
            await ReopenBlockedPlanChildrenAsync(item, cancellationToken);
            await QueueAvailableAsync(item.OrganizationId, owner, board.Id, item.Id, now,
                cancellationToken);
        }
    }

    private async Task RecoverAgentFailureWithBackoffAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var blocked = await db.CoreWorkTasks
            .Include(x => x.Board)
            .Where(x => x.Board != null && (x.Board.Kind == WorkBoardKind.Personal || x.Board.WorkstreamId != null && x.PersonalWorkContextJson != null) &&
                x.AssignedEmployeeId.HasValue && x.ArchivedAt == null &&
                x.IsExecutable && x.Status == WorkTaskStatus.Blocked)
            .ToListAsync(cancellationToken);
        foreach (var item in blocked)
        {
            if (item.BlockReason?.StartsWith(AgentTicketFeedback.RepeatedIssuePrefix, StringComparison.Ordinal) == true) continue;
            var owner = await db.CoreOrganizationUsers.SingleOrDefaultAsync(x =>
                x.Id == item.AssignedEmployeeId && x.IsActive &&
                x.EmployeeType == EmployeeType.Agent && x.AgentInstallationId != null,
                cancellationToken);
            if (owner?.AgentInstallationId is not { } installationId ||
                item.AssignedAgentInstallationId != installationId)
                continue;

            var prefix = $"personal-todo-available:{item.Id:N}:";
            var failedDelivery = await db.AgentWorkItems.AsNoTracking()
                .Where(x => x.AgentInstallationId == installationId &&
                    x.IdempotencyKey.StartsWith(prefix))
                .OrderByDescending(x => x.CreatedAt)
                .Select(x => new { x.Id, x.Status, x.LastError, x.CompletedAt, x.CreatedAt })
                .FirstOrDefaultAsync(cancellationToken);
            // A newer completed callback may deliberately block on a different cause.
            // Historical dead letters must not reopen that decision on every heartbeat.
            if (failedDelivery is null || failedDelivery.Status != AgentWorkStatus.DeadLetter ||
                !AgentWorkFailure.IsRecoverableAtAttentionReview(failedDelivery.LastError))
                continue;

            var recentFailureCount = await CountRecentRecoverableDeliveryFailuresAsync(
                installationId, prefix, now, cancellationToken);
            var retryAt = AgentFailureRetryAt(
                failedDelivery.CompletedAt ?? failedDelivery.CreatedAt, recentFailureCount);
            item.BlockReason = await DescribeDeliveryFailureAsync(failedDelivery.Id, failedDelivery.LastError, cancellationToken);
            item.NextReviewAt = retryAt;
            item.WaitingReason = "Waiting for automatic agent-run recovery.";
            if (retryAt > now)
                continue;

            var board = await db.WorkBoards.Include(x => x.Columns)
                .SingleAsync(x => x.Id == item.BoardId, cancellationToken);
            item.Status = WorkTaskStatus.Ready;
            item.BoardColumnId = ColumnForStatus(board, WorkTaskStatus.Ready).Id;
            item.BlockReason = null;
            item.ClaimEventId = null;
            item.ClaimExpiresAt = null;
            item.NextReviewAt = null;
            item.WaitingReason = null; item.WaitingDependencyJson = null;
            item.WaitingOnOrganizationUserId = null;
            item.Revision++;
            item.UpdatedAt = now;
            await ReopenBlockedPlanChildrenAsync(item, cancellationToken);
            await QueueAvailableAsync(item.OrganizationId, owner, board.Id, item.Id, now,
                cancellationToken);
        }
    }

    private async Task<int> CountRecentRecoverableDeliveryFailuresAsync(
        Guid installationId,
        string idempotencyPrefix,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var since = now.Subtract(AgentFailureRecoveryWindow);
        var errors = await db.AgentWorkItems.AsNoTracking()
            .Where(x => x.AgentInstallationId == installationId &&
                x.IdempotencyKey.StartsWith(idempotencyPrefix) &&
                x.Status == AgentWorkStatus.DeadLetter && x.CreatedAt >= since)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => x.LastError)
            .Take(32)
            .ToListAsync(cancellationToken);
        return Math.Max(1, errors.Count(AgentWorkFailure.IsRecoverableAtAttentionReview));
    }

    private static DateTimeOffset AgentFailureRetryAt(DateTimeOffset failedAt, int recentFailureCount)
    {
        var exponent = Math.Clamp(recentFailureCount - 1, 0, 4);
        var delay = TimeSpan.FromMinutes(Math.Pow(2, exponent));
        if (delay > MaximumAgentFailureRecoveryDelay)
            delay = MaximumAgentFailureRecoveryDelay;
        return failedAt.Add(delay);
    }

    private async Task CoalesceAvailableDeliveriesAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var active = await db.AgentWorkItems
            .Where(x => x.Kind == AgentWorkKind.Event &&
                x.Name == Wire.PersonalTodoEvents.Available &&
                (x.Status == AgentWorkStatus.Pending || x.Status == AgentWorkStatus.Leased || x.Status == AgentWorkStatus.WaitingForBudget) &&
                x.IdempotencyKey.StartsWith("personal-todo-available:"))
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var deliveries = active
            .Select(x => new { Work = x, ItemId = ReadAvailableItemId(x.IdempotencyKey) })
            .Where(x => x.ItemId.HasValue)
            .GroupBy(x => new { x.Work.AgentInstallationId, ItemId = x.ItemId!.Value,
                Generation = x.Work.IdempotencyKey.Split(':') is [_, _, var generation, ..] &&
                    generation.StartsWith("dependency-", StringComparison.Ordinal) ? generation : null });
        foreach (var delivery in deliveries)
        {
            var hasLeasedDelivery = delivery.Any(x => x.Work.Status == AgentWorkStatus.Leased);
            var pending = delivery.Where(x => x.Work.Status == AgentWorkStatus.Pending).ToList();
            var redundant = hasLeasedDelivery ? pending : pending.Skip(1);
            foreach (var duplicate in redundant)
            {
                duplicate.Work.Status = AgentWorkStatus.Cancelled;
                duplicate.Work.CompletedAt = now;
                duplicate.Work.LastError = "Superseded by another active personal-work availability delivery.";
            }
        }
    }

    private static Guid? ReadAvailableItemId(string idempotencyKey)
    {
        const string prefix = "personal-todo-available:";
        if (!idempotencyKey.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        var end = idempotencyKey.IndexOf(':', prefix.Length);
        var value = end < 0
            ? idempotencyKey[prefix.Length..]
            : idempotencyKey[prefix.Length..end];
        return Guid.TryParseExact(value, "N", out var itemId) ? itemId : null;
    }

    public async Task EnsureBoardAsync(Guid organizationId, Guid ownerOrganizationUserId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var owner = await db.CoreOrganizationUsers
            .SingleOrDefaultAsync(x => x.Id == ownerOrganizationUserId &&
                x.OrganizationId == organizationId && x.IsActive,
                cancellationToken)
            ?? throw new ArgumentException("The personal-board owner must be an active employee.");
        var board = await db.WorkBoards.Include(x => x.Columns)
            .SingleOrDefaultAsync(x => x.OwnerOrganizationUserId == owner.Id,
                cancellationToken);
        var now = clock.GetUtcNow();
        if (board is null)
        {
            board = new WorkBoard
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId,
                OwnerOrganizationUserId = owner.Id, Kind = WorkBoardKind.Personal,
                ManagerOrganizationUserId = owner.ReportsToOrganizationUserId,
                Key = PersonalKey(owner.Id), Name = PersonalName(owner.DisplayName),
                Description = "Protected personal work queue.", CreatedAt = now, UpdatedAt = now,
                Columns =
                [
                    NewColumn("To Do", WorkBoardColumnCategory.ToDo, 0),
                    NewColumn("Doing", WorkBoardColumnCategory.InProgress, 1),
                    NewColumn("Testing", WorkBoardColumnCategory.Testing, 2),
                    NewColumn("Blocked", WorkBoardColumnCategory.Blocked, 3),
                    NewColumn("Done", WorkBoardColumnCategory.Done, 4),
                    NewColumn("Cancelled", WorkBoardColumnCategory.Cancelled, 5)
                ]
            };
            db.WorkBoards.Add(board);
        }
        else
        {
            board.Kind = WorkBoardKind.Personal;
            if (!board.Columns.Any(x => x.Category == WorkBoardColumnCategory.Testing))
                AddMissingColumn("Testing", WorkBoardColumnCategory.Testing);
            if (!board.Columns.Any(x => x.Category == WorkBoardColumnCategory.Blocked))
                AddMissingColumn("Blocked", WorkBoardColumnCategory.Blocked);
            if (!board.Columns.Any(x => x.Category == WorkBoardColumnCategory.Cancelled))
                AddMissingColumn("Cancelled", WorkBoardColumnCategory.Cancelled);

            void AddMissingColumn(string name, WorkBoardColumnCategory category)
            {
                var column = NewColumn(name, category,
                    board.Columns.Select(x => x.Position).DefaultIfEmpty(-1).Max() + 1);
                column.BoardId = board.Id;
                // These columns have assigned GUIDs. Navigation discovery on a loaded
                // board otherwise treats them as existing rows and issues an UPDATE.
                board.Columns.Add(column);
                db.WorkBoardColumns.Add(column);
            }
            var expectedName = PersonalName(owner.DisplayName);
            if (board.ManagerOrganizationUserId != owner.ReportsToOrganizationUserId ||
                board.Name != expectedName)
            {
                board.ManagerOrganizationUserId = owner.ReportsToOrganizationUserId;
                board.Name = expectedName;
                board.Revision++;
                board.UpdatedAt = now;
            }
        }

        await SaveChangesWithRealtimeAsync(cancellationToken);
        await ReconcileGrantsAsync(board, owner, cancellationToken);
        if (transaction is not null)
            await transaction.CommitAsync(cancellationToken);
    }

    public async Task<Wire.PersonalTodoDirectory> ListAsync(
        Guid organizationId, PersonalTodoActor actor, bool includeArchived = false,
        CancellationToken cancellationToken = default)
    {
        await EnsureActorAsync(organizationId, actor, cancellationToken);
        var owners = (await AccessibleOwnerIdsAsync(organizationId, actor.OrganizationUserId,
            cancellationToken)).ToList();
        foreach (var ownerId in owners)
            await EnsureBoardAsync(organizationId, ownerId, cancellationToken);

        var boards = await db.WorkBoards.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Kind == WorkBoardKind.Personal &&
                x.OwnerOrganizationUserId.HasValue && owners.Contains(x.OwnerOrganizationUserId.Value))
            .Include(x => x.Columns)
            .OrderBy(x => x.Name)
            .ToListAsync(cancellationToken);
        var results = new List<Wire.PersonalTodoBoard>();
        foreach (var board in boards)
        {
            await RequireGrantAsync(organizationId, board.Id, actor, PersonalTodoActions.Read, cancellationToken);
            results.Add(await MapBoardAsync(board, includeArchived, cancellationToken));
        }
        var subject = actor.AgentInstallationId ?? actor.OrganizationUserId;
        var projectBoards = await db.WorkBoards.AsNoTracking().Where(x => x.OrganizationId == organizationId && x.WorkstreamId != null && x.ArchivedAt == null &&
            db.ScopedActionGrants.Any(g => g.OrganizationId == organizationId && g.SubjectId == subject && g.ScopeKind == GrantScopeKind.Board && g.ScopeId == x.Id && g.Action == PersonalTodoActions.Read && g.RevokedAt == null && (g.ExpiresAt == null || g.ExpiresAt > clock.GetUtcNow())))
            .ToListAsync(cancellationToken);
        foreach (var projectBoard in projectBoards)
            foreach (var ownerId in owners)
                if (await db.CoreWorkTasks.AnyAsync(x => x.BoardId == projectBoard.Id && x.AssignedEmployeeId == ownerId, cancellationToken))
                    results.Add(await MapBoardAsync(projectBoard, includeArchived, cancellationToken, ownerId));
        // Employee views reference the canonical project tickets alongside reminders. One view per
        // employee preserves the directory contract; each item retains its actual project BoardId.
        var views = results.GroupBy(x => x.OwnerOrganizationUserId).Select(group => group.First() with {
            Items = group.SelectMany(x => x.Items).DistinctBy(x => x.Id).OrderBy(x => x.Rank).ToArray()
        }).ToArray();
        return new Wire.PersonalTodoDirectory(views, actor.OrganizationUserId);
    }

    public async Task<Wire.PersonalTodoItem> AddAsync(
        Guid organizationId, PersonalTodoActor actor, Wire.AddPersonalTodoItemRequest request,
        CancellationToken cancellationToken = default)
    {
        var actorUser = await EnsureActorAsync(organizationId, actor, cancellationToken);
        var ownerId = request.TargetOrganizationUserId ?? actor.OrganizationUserId;
        var owner = await db.CoreOrganizationUsers.SingleOrDefaultAsync(x =>
            x.Id == ownerId && x.OrganizationId == organizationId && x.IsActive, cancellationToken)
            ?? throw new ArgumentException("The personal-board target is not an active employee.");
        var accessibleOwners = await AccessibleOwnerIdsAsync(organizationId,
            actor.OrganizationUserId, cancellationToken);
        if (!accessibleOwners.Contains(owner.Id))
            throw new UnauthorizedAccessException("Personal work may only be added for yourself or a reporting descendant.");
        if (owner.AgentInstallationId is { } installation &&
            (request.Description?.Contains("csweet-direct-development-v1", StringComparison.Ordinal) == true || request.WorkContext?.WorkstreamId != null) &&
            await new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, clock).RequiresProjectAsync(organizationId, installation, cancellationToken))
            throw new InvalidOperationException("project.required: Retain this development request through project intake. Delivery tickets must be created on the assigned project's board.");
        await EnsureBoardAsync(organizationId, owner.Id, cancellationToken);
        var board = await PersonalBoardAsync(organizationId, owner.Id, cancellationToken);
        await RequireGrantAsync(organizationId, board.Id, actor, PersonalTodoActions.Add, cancellationToken);
        ValidateAdd(request);
        await ValidateWorkContextAsync(organizationId, request.WorkContext, cancellationToken);

        var key = request.IdempotencyKey.Trim();
        var existing = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(x =>
            x.CreatedByOrganizationUserId == actor.OrganizationUserId &&
            x.CreationIdempotencyKey == key, cancellationToken);
        if (existing is not null) return await MapItemAsync(existing, cancellationToken);
        if (!string.IsNullOrWhiteSpace(request.CorrelationId))
        {
            existing = await db.CoreWorkTasks.AsNoTracking().FirstOrDefaultAsync(x =>
                x.BoardId == board.Id && x.CreatedByOrganizationUserId == actor.OrganizationUserId &&
                x.CorrelationId == request.CorrelationId.Trim(), cancellationToken);
            if (existing is not null) return await MapItemAsync(existing, cancellationToken);
        }

        var openCount = await db.CoreWorkTasks.AsNoTracking().CountAsync(x =>
            x.BoardId == board.Id && x.ArchivedAt == null &&
            x.Status != WorkTaskStatus.Completed && x.Status != WorkTaskStatus.Cancelled,
            cancellationToken);
        if (openCount >= HardOpenItemLimit)
        {
            HardLimitRejections.Add(1, new KeyValuePair<string, object?>("organization.id", organizationId));
            throw new InvalidOperationException($"This personal board has reached its limit of {HardOpenItemLimit} open tasks.");
        }
        if (openCount >= SoftOpenItemLimit)
        {
            SoftLimitWarnings.Add(1, new KeyValuePair<string, object?>("organization.id", organizationId));
            await AddOpenLimitNotificationsAsync(owner, openCount + 1, cancellationToken);
        }

        if (request.SourceMessageId.HasValue || request.SourceConversationId.HasValue)
            await ValidateSourceAsync(organizationId, owner.Id, request, cancellationToken);
        var normalized = await WorkItemMentionCodec.NormalizeAndValidateAsync(
            db, organizationId, request.Title, request.Description, request.Mentions,
            cancellationToken);
        var todoColumn = board.Columns.Single(x => x.Category == WorkBoardColumnCategory.ToDo);
        var now = clock.GetUtcNow();
        var item = new WorkTask
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, BoardId = board.Id,
            BoardColumnId = todoColumn.Id, AssignedEmployeeId = owner.Id,
            AssignedAgentInstallationId = owner.AgentInstallationId,
            CreatedByOrganizationUserId = actorUser.Id,
            SourceConversationId = request.SourceConversationId,
            SourceMessageId = request.SourceMessageId,
            CorrelationId = request.CorrelationId?.Trim(),
            CausationId = request.CausationId?.Trim(),
            PersonalWorkContextJson = request.WorkContext is null
                ? null
                : JsonSerializer.Serialize(request.WorkContext, JsonOptions),
            CreationIdempotencyKey = key,
            Title = normalized.Title, Description = normalized.Description,
            StructuredMentionsJson = normalized.MentionsJson,
            Kind = WorkItemKind.Task,
            Status = request.StartInBacklog ? WorkTaskStatus.Backlog : WorkTaskStatus.Ready,
            Priority = Enum.Parse<WorkTaskPriority>(CanonicalPriority(request.Priority), true),
            DueDate = request.DueDate,
            BoardRank = (await db.CoreWorkTasks.Where(x => x.BoardId == board.Id)
                .Select(x => (long?)x.BoardRank).MaxAsync(cancellationToken) ?? 0) + 1024,
            CreatedAt = now, UpdatedAt = now
        };
        db.CoreWorkTasks.Add(item);
        if (item.Status == WorkTaskStatus.Ready)
            await QueueAvailableAsync(organizationId, owner, board.Id, item.Id, now, cancellationToken);
        await AddManagerCreatedNotificationAsync(actorUser, owner, item, cancellationToken);
        await SaveChangesWithRealtimeAsync(cancellationToken);
        return await MapItemAsync(item, cancellationToken);
    }

    public async Task<Wire.PersonalTodoItem> ReorderAsync(
        Guid organizationId, PersonalTodoActor actor, Wire.ReorderPersonalTodoItemRequest request,
        CancellationToken cancellationToken = default)
    {
        var item = await LoadPersonalItemAsync(organizationId, request.ItemId, actor, cancellationToken);
        await RequireGrantAsync(organizationId, item.BoardId!.Value, actor, PersonalTodoActions.Reorder, cancellationToken);
        if (item.Status != WorkTaskStatus.Ready)
            throw new InvalidOperationException("Only ready personal work can be reordered.");
        RequireRevision(item, request.ExpectedRevision);
        var ready = await db.CoreWorkTasks.Where(x => x.BoardId == item.BoardId && x.ArchivedAt == null &&
                x.Status == WorkTaskStatus.Ready && x.Id != item.Id)
            .OrderBy(x => x.BoardRank).ToListAsync(cancellationToken);
        var index = request.BeforeItemId.HasValue
            ? ready.FindIndex(x => x.Id == request.BeforeItemId.Value)
            : ready.Count;
        if (index < 0) throw new ArgumentException("The before item is not ready on this personal board.");
        ready.Insert(index, item);
        for (var i = 0; i < ready.Count; i++) ready[i].BoardRank = (i + 1L) * 1024;
        item.Revision++; item.UpdatedAt = clock.GetUtcNow();
        await SaveChangesWithRealtimeAsync(cancellationToken);
        return await MapItemAsync(item, cancellationToken);
    }

    public async Task<Wire.PersonalTodoItem> RequeueAsync(
        Guid organizationId, PersonalTodoActor actor, Wire.RequeuePersonalTodoItemRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = db.Database.CurrentTransaction is null && db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var item = await LoadPersonalItemAsync(organizationId, request.ItemId, actor, cancellationToken);
        RequireIndependentExecution(item);
        await RequireGrantAsync(organizationId, item.BoardId!.Value, actor, PersonalTodoActions.Requeue, cancellationToken);
        var isWaitingInProgress = item.Status == WorkTaskStatus.Running &&
            !item.ClaimEventId.HasValue && !item.ClaimExpiresAt.HasValue;
        if (item.Status != WorkTaskStatus.Blocked && !isWaitingInProgress)
            throw new InvalidOperationException(
                "Only blocked or unclaimed in-progress personal work can be requeued.");
        RequireRevision(item, request.ExpectedRevision);
        // A routine agent wake cannot undo the platform's repeated-failure stop.
        // The reporting manager (or human owner) may explicitly retry after review.
        if (actor.AgentInstallationId.HasValue && actor.AgentInstallationId == item.AssignedAgentInstallationId &&
            item.Status == WorkTaskStatus.Blocked &&
            item.BlockReason?.StartsWith(AgentTicketFeedback.RepeatedIssuePrefix, StringComparison.Ordinal) == true)
            return await MapItemAsync(item, cancellationToken);
        if (!request.ReconcileOnly)
            await ResumeBlockedCommitmentCoordinationAsync(item, request.IdempotencyKey, cancellationToken);
        var board = await db.WorkBoards.Include(x => x.Columns).SingleAsync(x => x.Id == item.BoardId, cancellationToken);
        item.Status = WorkTaskStatus.Ready;
        item.BoardColumnId = board.Columns.Single(x => x.Category == WorkBoardColumnCategory.ToDo).Id;
        item.BlockReason = null; item.ClaimEventId = null;
        item.ClaimExpiresAt = null; item.NextReviewAt = null; item.WaitingReason = null; item.WaitingDependencyJson = null;
        item.WaitingOnOrganizationUserId = null; item.Revision++; item.UpdatedAt = clock.GetUtcNow();
        await ReopenBlockedPlanChildrenAsync(item, cancellationToken);
        var owner = await OwnerAsync(board, item, cancellationToken);
        await QueueAvailableAsync(organizationId, owner, board.Id, item.Id, item.UpdatedAt,
            cancellationToken);
        await SaveChangesWithRealtimeAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return await MapItemAsync(item, cancellationToken);
    }

    public async Task<Wire.PersonalTodoItem> ActivateAsync(
        Guid organizationId, PersonalTodoActor actor,
        Wire.ActivatePersonalTodoItemRequest request,
        CancellationToken cancellationToken = default)
    {
        var item = await LoadPersonalItemAsync(organizationId, request.ItemId, actor, cancellationToken);
        RequireIndependentExecution(item);
        await RequireGrantAsync(organizationId, item.BoardId!.Value, actor,
            PersonalTodoActions.Activate, cancellationToken);
        if (item.ArchivedAt.HasValue)
            throw new InvalidOperationException("Restore this personal task before activating it.");
        if (item.Status != WorkTaskStatus.Backlog)
            throw new InvalidOperationException("Only backlog personal work can be activated.");
        RequireRevision(item, request.ExpectedRevision);
        var board = await db.WorkBoards.Include(x => x.Columns)
            .SingleAsync(x => x.Id == item.BoardId, cancellationToken);
        item.Status = WorkTaskStatus.Ready;
        item.BoardColumnId = board.Columns.Single(x =>
            x.Category == WorkBoardColumnCategory.ToDo).Id;
        item.Revision++;
        item.UpdatedAt = clock.GetUtcNow();
        await QueueAvailableAsync(organizationId, await OwnerAsync(board, item, cancellationToken),
            board.Id, item.Id, item.UpdatedAt, cancellationToken);
        await SaveChangesWithRealtimeAsync(cancellationToken);
        return await MapItemAsync(item, cancellationToken);
    }

    public async Task<Wire.PersonalTodoItem> UpdateAsync(
        Guid organizationId, PersonalTodoActor actor, Wire.UpdatePersonalTodoItemRequest request,
        CancellationToken cancellationToken = default)
    {
        var item = await LoadPersonalItemAsync(organizationId, request.ItemId, actor, cancellationToken);
        await RequireGrantAsync(organizationId, item.BoardId!.Value, actor,
            PersonalTodoActions.Update, cancellationToken);
        RequireRevision(item, request.ExpectedRevision);
        ValidateEditableFields(request.Title, request.Description, request.Priority);
        if (item.ArchivedAt.HasValue)
            throw new InvalidOperationException("Restore this personal task before editing it.");
        var normalized = await WorkItemMentionCodec.NormalizeAndValidateAsync(
            db, organizationId, request.Title, request.Description, request.Mentions,
            cancellationToken);
        item.Title = normalized.Title;
        item.Description = normalized.Description;
        item.StructuredMentionsJson = normalized.MentionsJson;
        item.Priority = Enum.Parse<WorkTaskPriority>(CanonicalPriority(request.Priority), true);
        item.DueDate = request.DueDate;
        if (request.WorkContext is not null)
        {
            await ValidateWorkContextAsync(organizationId, request.WorkContext, cancellationToken);
            item.PersonalWorkContextJson = JsonSerializer.Serialize(request.WorkContext, JsonOptions);
        }
        item.Revision++;
        item.UpdatedAt = clock.GetUtcNow();
        await SaveChangesWithRealtimeAsync(cancellationToken);
        return await MapItemAsync(item, cancellationToken);
    }

    public async Task<Wire.PersonalTodoItem> ArchiveAsync(
        Guid organizationId, PersonalTodoActor actor, Wire.ArchivePersonalTodoItemRequest request,
        CancellationToken cancellationToken = default)
    {
        var item = await LoadPersonalItemAsync(organizationId, request.ItemId, actor, cancellationToken);
        await RequireGrantAsync(organizationId, item.BoardId!.Value, actor,
            PersonalTodoActions.Archive, cancellationToken);
        RequireRevision(item, request.ExpectedRevision);
        if (item.ArchivedAt.HasValue)
            return await MapItemAsync(item, cancellationToken);
        item.ArchivedAt = clock.GetUtcNow();
        item.ClaimEventId = null;
        item.ClaimExpiresAt = null;
        item.Revision++;
        item.UpdatedAt = item.ArchivedAt.Value;
        await SaveChangesWithRealtimeAsync(cancellationToken);
        return await MapItemAsync(item, cancellationToken);
    }

    public async Task<Wire.PersonalTodoItem> RestoreAsync(
        Guid organizationId, PersonalTodoActor actor, Wire.RestorePersonalTodoItemRequest request,
        CancellationToken cancellationToken = default)
    {
        var item = await LoadPersonalItemAsync(organizationId, request.ItemId, actor, cancellationToken);
        await RequireGrantAsync(organizationId, item.BoardId!.Value, actor,
            PersonalTodoActions.Restore, cancellationToken);
        RequireRevision(item, request.ExpectedRevision);
        if (!item.ArchivedAt.HasValue)
            return await MapItemAsync(item, cancellationToken);
        item.ArchivedAt = null;
        item.Revision++;
        item.UpdatedAt = clock.GetUtcNow();
        await SaveChangesWithRealtimeAsync(cancellationToken);
        return await MapItemAsync(item, cancellationToken);
    }

    public async Task<Wire.PersonalTodoItem> SetHumanStatusAsync(
        Guid organizationId, PersonalTodoActor actor, Wire.SetHumanPersonalTodoStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        if (actor.AgentInstallationId.HasValue)
            throw new UnauthorizedAccessException("Agent installations must use claim-based transitions.");
        var actorUser = await EnsureActorAsync(organizationId, actor, cancellationToken);
        if (actorUser.EmployeeType != EmployeeType.Human)
            throw new UnauthorizedAccessException("Human board transitions require a human employee owner.");
        var item = await LoadPersonalItemAsync(organizationId, request.ItemId, actor, cancellationToken);
        if ((item.Board!.OwnerOrganizationUserId ?? item.AssignedEmployeeId) != actorUser.Id)
            throw new UnauthorizedAccessException("Managers cannot impersonate an employee's execution state.");
        if (item.ArchivedAt.HasValue)
            throw new InvalidOperationException("Restore this personal task before changing its status.");
        if (!Enum.TryParse<WorkTaskStatus>(request.Status, true, out var status) ||
            status is not (WorkTaskStatus.Backlog or WorkTaskStatus.Ready or WorkTaskStatus.Running or
                WorkTaskStatus.Blocked or WorkTaskStatus.Completed or WorkTaskStatus.Cancelled))
            throw new ArgumentException("The requested personal task status is invalid.");
        if (status == WorkTaskStatus.Blocked && string.IsNullOrWhiteSpace(request.Reason))
            throw new ArgumentException("A block reason is required.");
        RequireRevision(item, request.ExpectedRevision);
        var action = status switch
        {
            WorkTaskStatus.Completed => PersonalTodoActions.Complete,
            WorkTaskStatus.Blocked => PersonalTodoActions.Block,
            WorkTaskStatus.Cancelled => PersonalTodoActions.Cancel,
            _ => PersonalTodoActions.Release
        };
        await RequireGrantAsync(organizationId, item.BoardId!.Value, actor, action, cancellationToken);
        var board = await db.WorkBoards.Include(x => x.Columns)
            .SingleAsync(x => x.Id == item.BoardId, cancellationToken);
        var now = clock.GetUtcNow();
        item.Status = status;
        item.BoardColumnId = ColumnForStatus(board, status).Id;
        item.ResultSummary = status == WorkTaskStatus.Completed ? request.Summary?.Trim() : null;
        item.BlockReason = status == WorkTaskStatus.Blocked ? request.Reason?.Trim() : null;
        item.ClaimEventId = null;
        item.ClaimExpiresAt = null;
        item.Revision++;
        item.UpdatedAt = now;
        if (status == WorkTaskStatus.Blocked)
            await AddBlockedNotificationsAsync(item, board, item.BlockReason!, now, cancellationToken);
        await SaveChangesWithRealtimeAsync(cancellationToken);
        return await MapItemAsync(item, cancellationToken);
    }

    public async Task<Wire.PersonalTodoClaim> ClaimAsync(
        Guid organizationId, PersonalTodoActor actor, Wire.ClaimPersonalTodoItemRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!actor.AgentInstallationId.HasValue)
            throw new UnauthorizedAccessException("Personal work may only be claimed by an agent installation.");
        if (request.ItemId.HasValue != request.ExpectedRevision.HasValue || request.ExpectedRevision is < 1)
            throw new ArgumentException("An exact personal-work claim requires both an item and its positive expected revision.");
        var owner = await EnsureActorAsync(organizationId, actor, cancellationToken);
        if (owner.EmployeeType != EmployeeType.Agent || owner.AgentInstallationId != actor.AgentInstallationId)
            throw new UnauthorizedAccessException("An installation may claim only its own personal work.");
        await EnsureBoardAsync(organizationId, owner.Id, cancellationToken);
        var board = request.ItemId is { } requestedId
            ? await db.WorkBoards.Include(x => x.Columns).SingleAsync(x => x.OrganizationId == organizationId && db.CoreWorkTasks.Any(t => t.Id == requestedId && t.BoardId == x.Id && t.AssignedEmployeeId == owner.Id && t.AssignedAgentInstallationId == actor.AgentInstallationId), cancellationToken)
            : await PersonalBoardAsync(organizationId, owner.Id, cancellationToken);
        await RequireGrantAsync(organizationId, board.Id, actor, PersonalTodoActions.Claim, cancellationToken);
        var isPersonalBoard = board.Kind == WorkBoardKind.Personal;
        var now = clock.GetUtcNow();
        var columns = board.Columns.ToDictionary(x => x.Category);
        var expired = await db.CoreWorkTasks.Where(x => x.BoardId == board.Id && x.AssignedEmployeeId == owner.Id && x.AssignedAgentInstallationId == actor.AgentInstallationId &&
            (isPersonalBoard || x.PersonalWorkContextJson != null) && x.Status == WorkTaskStatus.Running &&
            x.ClaimExpiresAt < now).ToListAsync(cancellationToken);
        foreach (var stale in expired)
        {
            stale.Status = WorkTaskStatus.Ready; stale.BoardColumnId = columns[WorkBoardColumnCategory.ToDo].Id;
            stale.ClaimEventId = null; stale.ClaimExpiresAt = null;
            stale.NextReviewAt = null; stale.WaitingReason = null; stale.WaitingDependencyJson = null;
            stale.WaitingOnOrganizationUserId = null;
            stale.Revision++; stale.UpdatedAt = now;
        }
        if (expired.Count > 0)
        {
            await SaveChangesWithRealtimeAsync(cancellationToken);
            foreach (var stale in expired)
                db.Entry(stale).State = EntityState.Detached;
        }
        var item = await db.CoreWorkTasks.FirstOrDefaultAsync(x => x.BoardId == board.Id && x.AssignedEmployeeId == owner.Id && x.AssignedAgentInstallationId == actor.AgentInstallationId &&
            (isPersonalBoard || x.PersonalWorkContextJson != null) &&
            x.Status == WorkTaskStatus.Running && x.ClaimEventId == request.EventId &&
            (!request.ItemId.HasValue || x.Id == request.ItemId.Value),
            cancellationToken);
        var bound = false;
        while (item is null)
        {
            var candidate = await db.CoreWorkTasks.AsNoTracking()
                .Where(x => x.BoardId == board.Id && x.AssignedEmployeeId == owner.Id && x.AssignedAgentInstallationId == actor.AgentInstallationId && x.ArchivedAt == null &&
                    (isPersonalBoard || x.PersonalWorkContextJson != null) &&
                    x.Status == WorkTaskStatus.Ready && x.IsExecutable &&
                    (!request.ItemId.HasValue || x.Id == request.ItemId.Value) &&
                    (!request.ExpectedRevision.HasValue || x.Revision == request.ExpectedRevision.Value))
                .OrderBy(x => x.BoardRank).ThenBy(x => x.CreatedAt)
                .Select(x => new { x.Id, x.Revision })
                .FirstOrDefaultAsync(cancellationToken);
            if (candidate is null)
                break;
            await using var claimTransaction = db.Database.CurrentTransaction is null && db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
            var claimedTask = await db.CoreWorkTasks.AsNoTracking().SingleAsync(x => x.Id == candidate.Id, cancellationToken);
            await new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, clock).RequireIfConfiguredAsync(claimedTask, cancellationToken);
            var updated = await db.CoreWorkTasks
                .Where(x => x.Id == candidate.Id && x.Status == WorkTaskStatus.Ready &&
                    (isPersonalBoard || x.PersonalWorkContextJson != null) &&
                    x.Revision == candidate.Revision)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, WorkTaskStatus.Running)
                    .SetProperty(x => x.BoardColumnId,
                        columns[WorkBoardColumnCategory.InProgress].Id)
                    .SetProperty(x => x.ClaimEventId, request.EventId)
                    .SetProperty(x => x.ClaimExpiresAt, now.Add(ClaimDuration))
                    .SetProperty(x => x.NextReviewAt, (DateTimeOffset?)null)
                    .SetProperty(x => x.WaitingReason, (string?)null)
                    .SetProperty(x => x.WaitingOnOrganizationUserId, (Guid?)null)
                    .SetProperty(x => x.Revision, x => x.Revision + 1)
                    .SetProperty(x => x.UpdatedAt, now), cancellationToken);
            if (updated == 1)
            {
                item = await db.CoreWorkTasks.SingleAsync(x => x.Id == candidate.Id,
                    cancellationToken);
                await db.Entry(item).ReloadAsync(cancellationToken);
                db.AddLifecycle(organizationId, item.Id, "WorkItem", "Ready", "Running", item.Revision, now);
                AgentTicketFeedback.RecordClaim(db, item, actor.AgentInstallationId!.Value, request.EventId, now);
                if (actor.WorkAttemptId is { } attemptId)
                {
                    await Analytics.PersonalWorkAttribution.BindClaimAsync(db, item, actor.AgentInstallationId.Value, attemptId, now, cancellationToken);
                    bound = true;
                }
                await QueuePersonalRealtimeAsync(item, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
            }
            if (claimTransaction is not null) await claimTransaction.CommitAsync(cancellationToken);
        }
        if (item is null)
            return new Wire.PersonalTodoClaim(null);
        if (!bound && actor.WorkAttemptId is { } currentAttempt)
        {
            await Analytics.PersonalWorkAttribution.BindClaimAsync(db, item, actor.AgentInstallationId.Value, currentAttempt, now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
        return new Wire.PersonalTodoClaim(await MapItemAsync(item, cancellationToken));
    }

    public Task<Wire.PersonalTodoItem> CompleteAsync(Guid organizationId, PersonalTodoActor actor,
        Wire.CompletePersonalTodoItemRequest request, CancellationToken cancellationToken = default) =>
        FinishAsync(organizationId, actor, request.ItemId, request.EventId, request.ExpectedRevision,
            WorkTaskStatus.Completed, request.Summary, null, PersonalTodoActions.Complete, cancellationToken);

    public Task<Wire.PersonalTodoItem> BlockAsync(Guid organizationId, PersonalTodoActor actor,
        Wire.BlockPersonalTodoItemRequest request, CancellationToken cancellationToken = default) =>
        FinishAsync(organizationId, actor, request.ItemId, request.EventId, request.ExpectedRevision,
            WorkTaskStatus.Blocked, null, request.Reason, PersonalTodoActions.Block, cancellationToken);

    public Task<Wire.PersonalTodoItem> ReleaseAsync(Guid organizationId, PersonalTodoActor actor,
        Wire.ReleasePersonalTodoItemRequest request, CancellationToken cancellationToken = default) =>
        FinishAsync(organizationId, actor, request.ItemId, request.EventId, request.ExpectedRevision,
            request.KeepInProgress ? WorkTaskStatus.Running : WorkTaskStatus.Ready,
            null, null, PersonalTodoActions.Release, cancellationToken);

    public async Task<Wire.PersonalTodoItem> DeferAsync(
        Guid organizationId,
        PersonalTodoActor actor,
        Wire.DeferPersonalTodoItemRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!actor.AgentInstallationId.HasValue)
            throw new UnauthorizedAccessException("Only the owning installation may defer claimed personal work.");
        if (request.NextReviewAt <= clock.GetUtcNow() ||
            request.NextReviewAt > clock.GetUtcNow().AddDays(30))
            throw new ArgumentException("The next personal-work review must be within the next 30 days.");
        var reason = CSweet.Application.Common.AuthoredText.Required(request.Reason, "Waiting reason");
        var fulfillmentWait = request.Dependency?.Kind == CSweet.Agent.SDK.ResourceCapabilities.Changed;
        var scopedWait = request.Dependency?.Kind is CSweet.Agent.SDK.WorkforceEvents.Changed or Wire.WorkstreamEventNames.DecisionDecidedV1
            or Wire.ProjectPipelineCapabilities.Changed;
        await using var transaction = (fulfillmentWait || scopedWait) && db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        if (fulfillmentWait)
            await CSweet.Infrastructure.Core.ResourceFulfillmentService.LockAsync(db, organizationId, cancellationToken);
        var item = await LoadPersonalItemAsync(organizationId, request.ItemId, actor, cancellationToken);
        await RequireGrantAsync(organizationId, item.BoardId!.Value,
            actor, PersonalTodoActions.Defer, cancellationToken);
        if (request.Dependency?.Kind == Wire.ProjectPipelineCapabilities.Changed &&
            (item.AssignedEmployeeId != actor.OrganizationUserId || item.AssignedAgentInstallationId != actor.AgentInstallationId))
            throw new UnauthorizedAccessException("Only the assigned employee may subscribe this task to a pipeline.");
        if (item.Status != WorkTaskStatus.Running || item.ClaimEventId != request.EventId)
            throw new InvalidOperationException("The personal work item is not claimed by this event.");
        RequireRevision(item, request.ExpectedRevision);
        if (request.WaitingOnOrganizationUserId.HasValue &&
            !await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                x.Id == request.WaitingOnOrganizationUserId &&
                x.OrganizationId == organizationId && x.IsActive, cancellationToken))
            throw new ArgumentException("The waiting-on employee is not active in this organization.");
        if (request.Dependency is { } dependency)
        {
            _ = await ReadDependencyVersionAsync(item, dependency, cancellationToken);
            if (scopedWait)
                await db.LockPersonalWaitSourceAsync(organizationId, dependency.Kind, dependency.ResourceId, cancellationToken);
            if (dependency.Kind == Wire.WorkstreamEventNames.DecisionDecidedV1)
            {
                var context = JsonSerializer.Deserialize<Wire.PersonalTodoWorkContext>(item.PersonalWorkContextJson!, JsonOptions)!;
                item.PersonalWorkContextJson = JsonSerializer.Serialize(context with { DecisionId = dependency.ResourceId }, JsonOptions);
            }
        }
        item.ClaimEventId = null;
        item.ClaimExpiresAt = null;
        item.NextReviewAt = request.NextReviewAt;
        item.WaitingReason = reason;
        item.WaitingOnOrganizationUserId = request.WaitingOnOrganizationUserId;
        item.WaitingDependencyJson = request.Dependency is null ? null : JsonSerializer.Serialize(request.Dependency, JsonOptions);
        item.Revision++;
        item.UpdatedAt = clock.GetUtcNow();
        await RecoverCoordinationWaitsAsync(cancellationToken, item);
        await RecoverDependencyWaitsAsync(cancellationToken, item, organizationId, request.Dependency is { } source ? (source.Kind, source.ResourceId) : null);
        await SaveChangesWithRealtimeAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return await MapItemAsync(item, cancellationToken);
    }

    private async Task<Wire.PersonalTodoItem> FinishAsync(
        Guid organizationId, PersonalTodoActor actor, Guid itemId, Guid eventId, long expectedRevision,
        WorkTaskStatus status, string? summary, string? reason, string action,
        CancellationToken cancellationToken)
    {
        if (!actor.AgentInstallationId.HasValue)
            throw new UnauthorizedAccessException("Only the owning installation may transition claimed personal work.");
        var item = await LoadPersonalItemAsync(organizationId, itemId, actor, cancellationToken);
        await RequireGrantAsync(organizationId, item.BoardId!.Value, actor, action, cancellationToken);
        if (item.Status != WorkTaskStatus.Running || item.ClaimEventId != eventId)
            throw new InvalidOperationException("The personal work item is not claimed by this event.");
        RequireRevision(item, expectedRevision);
        if (status == WorkTaskStatus.Completed && ReadPlanSpecification(item)?.PersonalPlan?.Execution == "Coordinator")
        {
            var boardItems = await db.CoreWorkTasks.Where(x => x.BoardId == item.BoardId).ToListAsync(cancellationToken);
            if (boardItems.Any(x => x.Kind == WorkItemKind.Task && ReadPlanSpecification(x)?.PersonalPlan?.RootItemId == item.Id &&
                (x.Status != WorkTaskStatus.Completed || x.ArchivedAt != null)))
                throw new InvalidOperationException("All planned tasks, including verified deployment, must finish before the epic can complete.");
        }
        var board = await db.WorkBoards.Include(x => x.Columns).SingleAsync(x => x.Id == item.BoardId, cancellationToken);
        var now = clock.GetUtcNow();
        item.Status = status; item.ResultSummary = summary?.Trim();
        item.BlockReason = reason?.Trim(); item.ClaimEventId = null;
        item.ClaimExpiresAt = null; item.NextReviewAt = null; item.WaitingReason = null; item.WaitingDependencyJson = null;
        item.WaitingOnOrganizationUserId = null; item.Revision++; item.UpdatedAt = now;
        item.BoardColumnId = ColumnForStatus(board, status).Id;
        if (status == WorkTaskStatus.Blocked)
        {
            var repeated = actor.AgentInstallationId is { } installationId &&
                await AgentTicketFeedback.RecordFailureAsync(db, item, installationId,
                    $"reported:{eventId:N}:{item.Revision}", "reported:" + reason!, false, now, cancellationToken, queueRealtime: false);
            await BlockRunningPlanChildrenAsync(item, item.BlockReason!, cancellationToken);
            if (!repeated) await AddBlockedNotificationsAsync(item, board, reason!, now, cancellationToken);
        }
        if (status == WorkTaskStatus.Ready)
            await QueueAvailableAsync(organizationId, await OwnerAsync(board, item, cancellationToken),
                board.Id, item.Id, now, cancellationToken);
        await SaveChangesWithRealtimeAsync(cancellationToken);
        return await MapItemAsync(item, cancellationToken);
    }

    private async Task ReconcileGrantsAsync(WorkBoard board, OrganizationUser owner, CancellationToken token)
    {
        var desired = new HashSet<(GrantSubjectKind Kind, Guid Id, string Action)>();
        if (owner.EmployeeType == EmployeeType.Agent && owner.AgentInstallationId.HasValue)
        {
            foreach (var action in OwnerActions)
                desired.Add((GrantSubjectKind.AgentInstallation, owner.AgentInstallationId.Value, action));
            desired.Add((GrantSubjectKind.AgentInstallation, owner.AgentInstallationId.Value,
                WorkItemActions.Transfer));
        }
        if (owner.EmployeeType == EmployeeType.Human || owner.ApplicationUserId.HasValue)
        {
            foreach (var action in HumanOwnerActions)
                desired.Add((GrantSubjectKind.OrganizationUser, owner.Id, action));
            desired.Add((GrantSubjectKind.OrganizationUser, owner.Id, WorkItemActions.Transfer));
        }

        var organizationUsers = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.OrganizationId == board.OrganizationId && x.IsActive)
            .Select(x => new { x.Id, x.ReportsToOrganizationUserId, x.AgentInstallationId, x.PermissionLevel })
            .ToListAsync(token);
        foreach (var ceo in organizationUsers.Where(x => x.PermissionLevel == OrganizationPermissionLevel.Owner))
        {
            foreach (var action in ManagerActions)
            {
                desired.Add((GrantSubjectKind.OrganizationUser, ceo.Id, action));
                if (ceo.AgentInstallationId.HasValue)
                    desired.Add((GrantSubjectKind.AgentInstallation, ceo.AgentInstallationId.Value, action));
            }
        }
        var byId = organizationUsers.ToDictionary(x => x.Id);
        var managerId = owner.ReportsToOrganizationUserId;
        var visited = new HashSet<Guid> { owner.Id };
        while (managerId.HasValue && visited.Add(managerId.Value) &&
            byId.TryGetValue(managerId.Value, out var manager))
        {
            foreach (var action in ManagerActions)
                desired.Add((GrantSubjectKind.OrganizationUser, manager.Id, action));
            if (manager.AgentInstallationId.HasValue)
                foreach (var action in ManagerActions)
                    desired.Add((GrantSubjectKind.AgentInstallation, manager.AgentInstallationId.Value, action));
            managerId = manager.ReportsToOrganizationUserId;
        }
        var active = await db.ScopedActionGrants.Where(x => x.OrganizationId == board.OrganizationId &&
            x.ScopeKind == GrantScopeKind.Board && x.ScopeId == board.Id && x.RevokedAt == null &&
            PersonalBoardActions.Contains(x.Action)).ToListAsync(token);
        var now = clock.GetUtcNow();
        foreach (var grant in active.Where(x => !desired.Contains((x.SubjectKind, x.SubjectId, x.Action))))
        {
            grant.RevokedAt = now; grant.Revision++;
        }
        foreach (var grant in desired.Where(x => !active.Any(y => y.SubjectKind == x.Kind && y.SubjectId == x.Id && y.Action == x.Action)))
        {
            db.ScopedActionGrants.Add(new ScopedActionGrant
            {
                Id = Guid.NewGuid(), OrganizationId = board.OrganizationId, SubjectKind = grant.Kind,
                SubjectId = grant.Id, Action = grant.Action, ScopeKind = GrantScopeKind.Board,
                ScopeId = board.Id, CanDelegate = false, GrantedBySubjectKind = GrantSubjectKind.OrganizationUser,
                GrantedBySubjectId = owner.Id, GrantedAt = now
            });
        }
        if (db.ChangeTracker.HasChanges()) await SaveChangesWithRealtimeAsync(token);
    }

    private async Task RequireGrantAsync(Guid organizationId, Guid boardId, PersonalTodoActor actor,
        string action, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var kind = actor.AgentInstallationId.HasValue ? GrantSubjectKind.AgentInstallation : GrantSubjectKind.OrganizationUser;
        var id = actor.AgentInstallationId ?? actor.OrganizationUserId;
        if (!await db.ScopedActionGrants.AsNoTracking().AnyAsync(x => x.OrganizationId == organizationId &&
            x.SubjectKind == kind && x.SubjectId == id && x.Action == action &&
            x.ScopeKind == GrantScopeKind.Board && x.ScopeId == boardId && x.RevokedAt == null &&
            (!x.ExpiresAt.HasValue || x.ExpiresAt > now), token))
            throw new UnauthorizedAccessException($"The personal to-do action '{action}' is not granted.");
    }

    private async Task<OrganizationUser> EnsureActorAsync(Guid organizationId, PersonalTodoActor actor, CancellationToken token)
    {
        var user = await db.CoreOrganizationUsers.SingleOrDefaultAsync(x => x.Id == actor.OrganizationUserId &&
            x.OrganizationId == organizationId && x.IsActive, token)
            ?? throw new UnauthorizedAccessException("The personal to-do actor is not active in this organization.");
        if (actor.AgentInstallationId.HasValue && user.AgentInstallationId != actor.AgentInstallationId)
            throw new UnauthorizedAccessException("The installation is not linked to the personal to-do actor.");
        return user;
    }

    private async Task<HashSet<Guid>> AccessibleOwnerIdsAsync(Guid organizationId, Guid actorId,
        CancellationToken token)
    {
        var employees = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.IsActive)
            .Select(x => new { x.Id, x.ReportsToOrganizationUserId })
            .ToListAsync(token);
        if (!employees.Any(x => x.Id == actorId))
            throw new UnauthorizedAccessException("The employee is not active in this organization.");
        if (await db.CoreOrganizationUsers.AnyAsync(x => x.Id == actorId && x.OrganizationId == organizationId &&
            x.IsActive && x.PermissionLevel == OrganizationPermissionLevel.Owner, token))
            return employees.Select(x => x.Id).ToHashSet();
        var children = employees.Where(x => x.ReportsToOrganizationUserId.HasValue)
            .GroupBy(x => x.ReportsToOrganizationUserId!.Value)
            .ToDictionary(x => x.Key, x => x.Select(y => y.Id).ToArray());
        var result = new HashSet<Guid>();
        var pending = new Queue<Guid>();
        pending.Enqueue(actorId);
        while (pending.TryDequeue(out var current))
        {
            if (!result.Add(current))
                return [];
            if (children.TryGetValue(current, out var directReports))
                foreach (var child in directReports)
                    pending.Enqueue(child);
        }
        return result;
    }

    private Task<WorkBoard> PersonalBoardAsync(Guid organizationId, Guid ownerId, CancellationToken token) =>
        db.WorkBoards.Include(x => x.Columns).SingleAsync(x => x.OrganizationId == organizationId &&
            x.Kind == WorkBoardKind.Personal && x.OwnerOrganizationUserId == ownerId, token);

    private async Task<WorkTask> LoadPersonalItemAsync(Guid organizationId, Guid itemId, PersonalTodoActor actor, CancellationToken token)
    {
        var item = await db.CoreWorkTasks.Include(x => x.Board).SingleOrDefaultAsync(x => x.Id == itemId &&
            x.OrganizationId == organizationId && x.Board != null && (x.Board.Kind == WorkBoardKind.Personal || x.Board.WorkstreamId != null), token)
            ?? throw new KeyNotFoundException("The personal work item was not found.");
        if (item.Board!.WorkstreamId.HasValue && actor.AgentInstallationId.HasValue &&
            (item.AssignedAgentInstallationId != actor.AgentInstallationId || item.AssignedEmployeeId != actor.OrganizationUserId))
            throw new UnauthorizedAccessException("Only the assigned agent may mutate a project task through the personal-work API.");
        return item;
    }

    private Task<OrganizationUser> OwnerAsync(WorkBoard board, WorkTask item, CancellationToken token) =>
        db.CoreOrganizationUsers.SingleAsync(x => x.Id == (board.OwnerOrganizationUserId ?? item.AssignedEmployeeId), token);

    private async Task ValidateSourceAsync(Guid organizationId, Guid ownerId,
        Wire.AddPersonalTodoItemRequest request, CancellationToken token)
    {
        if (!request.SourceMessageId.HasValue || !request.SourceConversationId.HasValue)
            throw new ArgumentException("Source conversation and message IDs must be supplied together.");
        if (!await db.ChatTurns.AsNoTracking().AnyAsync(x => x.OrganizationId == organizationId &&
            x.ConversationId == request.SourceConversationId && x.UserMessageId == request.SourceMessageId &&
            x.TargetAgentOrganizationUserId == ownerId, token))
            throw new UnauthorizedAccessException("The source message was not addressed to the target agent.");
    }

    // Older agent packages use Normal for the standard Medium priority.
    private static string CanonicalPriority(string priority) =>
        string.Equals(priority, "Normal", StringComparison.OrdinalIgnoreCase) ? "Medium" : priority;

    private static void ValidateAdd(Wire.AddPersonalTodoItemRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
            throw new ArgumentException("A personal to-do title is required.");
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Trim().Length > 160)
            throw new ArgumentException("A personal to-do idempotency key is required.");
        if (!Enum.TryParse<WorkTaskPriority>(CanonicalPriority(request.Priority), true, out _))
            throw new ArgumentException("The personal to-do priority is invalid.");
        if ((request.CorrelationId?.Trim().Length ?? 0) > 160 ||
            (request.CausationId?.Trim().Length ?? 0) > 160)
            throw new ArgumentException("Correlation and causation IDs cannot exceed 160 characters.");
    }

    private static void ValidateEditableFields(string title, string? description, string priority)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("A personal task title is required.");
        if (!Enum.TryParse<WorkTaskPriority>(CanonicalPriority(priority), true, out _))
            throw new ArgumentException("The personal task priority is invalid.");
    }

    private async Task QueueAvailableAsync(
        Guid organizationId,
        OrganizationUser owner,
        Guid boardId,
        Guid itemId,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        long? dependencyRevision = null)
    {
        if (!owner.AgentInstallationId.HasValue)
            return;
        var prefix = $"personal-todo-available:{itemId:N}:";
        // A leased callback that just deferred cannot consume its own successor wake.
        if (dependencyRevision.HasValue) prefix += $"dependency-{dependencyRevision}:";
        var hasTrackedWake = db.AgentPlatformEventOutbox.Local.Any(x =>
            x.OrganizationId == organizationId &&
            x.TargetInstallationId == owner.AgentInstallationId &&
            x.EventType == Wire.PersonalTodoEvents.Available &&
            x.Status == AgentPlatformEventOutboxStatus.Pending &&
            x.IdempotencyKey.StartsWith(prefix, StringComparison.Ordinal));
        if (hasTrackedWake)
            return;
        var hasPendingWake = await db.AgentPlatformEventOutbox.AsNoTracking().AnyAsync(x =>
            x.OrganizationId == organizationId &&
            x.TargetInstallationId == owner.AgentInstallationId &&
            x.EventType == Wire.PersonalTodoEvents.Available &&
            x.Status == AgentPlatformEventOutboxStatus.Pending &&
            x.IdempotencyKey.StartsWith(prefix), cancellationToken);
        if (hasPendingWake)
            return;
        var hasActiveDelivery = await db.AgentWorkItems.AsNoTracking().AnyAsync(x =>
            x.AgentInstallationId == owner.AgentInstallationId &&
            x.Name == Wire.PersonalTodoEvents.Available &&
            (x.Status == AgentWorkStatus.Pending || x.Status == AgentWorkStatus.Leased || x.Status == AgentWorkStatus.WaitingForBudget) &&
            x.IdempotencyKey.StartsWith(prefix), cancellationToken);
        if (hasActiveDelivery)
            return;

        var eventId = Guid.NewGuid();
        db.AgentPlatformEventOutbox.Add(new AgentPlatformEventOutboxItem
        {
            Id = eventId, OrganizationId = organizationId, TargetInstallationId = owner.AgentInstallationId,
            EventType = Wire.PersonalTodoEvents.Available,
            DataJson = JsonSerializer.Serialize(new Wire.PersonalTodoAvailableEvent(owner.Id, boardId, itemId)),
            IdempotencyKey = $"{prefix}{eventId:N}",
            Status = AgentPlatformEventOutboxStatus.Pending, NextAttemptAt = now, OccurredAt = now
        });
    }

    private async Task AddManagerCreatedNotificationAsync(OrganizationUser actor,
        OrganizationUser owner, WorkTask item, CancellationToken token)
    {
        if (actor.Id == owner.Id || owner.EmployeeType != EmployeeType.Human)
            return;
        if (await db.UserNotifications.AsNoTracking().AnyAsync(x =>
            x.OrganizationId == item.OrganizationId &&
            x.RecipientOrganizationUserId == owner.Id &&
            x.DeduplicationKey == $"personal-task-added:{item.Id:N}", token))
            return;
        db.UserNotifications.Add(new UserNotification
        {
            Id = Guid.NewGuid(), OrganizationId = item.OrganizationId,
            RecipientOrganizationUserId = owner.Id, Severity = NotificationSeverity.Routine,
            Category = "PersonalTaskAdded", Title = $"{actor.DisplayName} added personal work",
            Body = item.Title, ActionUri = $"/organizations/{item.OrganizationId:D}/employees/{owner.Id:D}",
            DeduplicationKey = $"personal-task-added:{item.Id:N}", CreatedAt = item.CreatedAt
        });
    }

    private async Task AddOpenLimitNotificationsAsync(OrganizationUser owner, int openCount,
        CancellationToken token)
    {
        var recipientIds = new HashSet<Guid>();
        if (owner.EmployeeType == EmployeeType.Human)
            recipientIds.Add(owner.Id);
        var managerId = owner.ReportsToOrganizationUserId;
        var visited = new HashSet<Guid>();
        while (managerId.HasValue && visited.Add(managerId.Value))
        {
            var manager = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == managerId.Value && x.OrganizationId == owner.OrganizationId && x.IsActive, token);
            if (manager is null) break;
            if (manager.EmployeeType == EmployeeType.Human) recipientIds.Add(manager.Id);
            managerId = manager.ReportsToOrganizationUserId;
        }
        var thresholdBucket = openCount / 25;
        foreach (var recipientId in recipientIds)
        {
            var deduplicationKey = $"personal-task-soft-limit:{owner.Id:N}:{thresholdBucket}";
            if (await db.UserNotifications.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == owner.OrganizationId &&
                x.RecipientOrganizationUserId == recipientId &&
                x.DeduplicationKey == deduplicationKey, token))
                continue;
            db.UserNotifications.Add(new UserNotification
            {
                Id = Guid.NewGuid(), OrganizationId = owner.OrganizationId,
                RecipientOrganizationUserId = recipientId, Severity = NotificationSeverity.Important,
                Category = "PersonalTaskLimit", Title = $"{owner.DisplayName}'s personal board is growing",
                Body = $"The board now has {openCount} open tasks. The creation limit is {HardOpenItemLimit}.",
                ActionUri = $"/organizations/{owner.OrganizationId:D}/employees/{owner.Id:D}",
                DeduplicationKey = deduplicationKey, CreatedAt = clock.GetUtcNow()
            });
        }
    }

    private async Task<string> DescribeDeliveryFailureAsync(Guid workId, string? error, CancellationToken token)
    {
        var runtime = await db.AgentWorkItems.AsNoTracking().Where(x => x.Id == workId)
            .SelectMany(x => x.Attempts).OrderByDescending(x => x.ClaimedAt)
            .Select(x => x.RuntimeInstance).FirstOrDefaultAsync(token);
        var log = runtime?.LogExcerpt;
        if (runtime?.IsolationProviderId == "execution-fleet" && Guid.TryParse(runtime.ProviderInstanceId, out var assignmentId))
        {
            var executionLog = await db.ExecutionWorkloadAssignments.AsNoTracking()
                .Where(x => x.Id == assignmentId).Select(x => x.ResultLogExcerpt).SingleOrDefaultAsync(token);
            if (!string.IsNullOrWhiteSpace(executionLog)) log = executionLog;
        }
        return AgentWorkFailure.DescribeBlocker(error, log);
    }

    private async Task AddBlockedNotificationsAsync(WorkTask item, WorkBoard board, string reason,
        DateTimeOffset now, CancellationToken token)
    {
        var recipients = new HashSet<Guid>();
        if (item.CreatedByOrganizationUserId.HasValue) recipients.Add(item.CreatedByOrganizationUserId.Value);
        if (board.ManagerOrganizationUserId.HasValue) recipients.Add(board.ManagerOrganizationUserId.Value);
        var humans = await db.CoreOrganizationUsers.AsNoTracking().Where(x => recipients.Contains(x.Id) &&
            x.IsActive && x.EmployeeType == EmployeeType.Human).Select(x => x.Id).ToListAsync(token);
        foreach (var recipient in humans)
        {
            db.UserNotifications.Add(new UserNotification
            {
                Id = Guid.NewGuid(), OrganizationId = item.OrganizationId,
                RecipientOrganizationUserId = recipient, Severity = NotificationSeverity.Important,
                Category = "PersonalTodoBlocked", Title = board.WorkstreamId.HasValue ? "Project task blocked" : "Personal task blocked",
                OriginatingAgentOrganizationUserId = board.OwnerOrganizationUserId ?? item.AssignedEmployeeId,
                Body = $"{item.Title}\n\n{reason}",
                ActionUri = board.WorkstreamId.HasValue
                    ? $"/organizations/{item.OrganizationId:D}/projects/{board.WorkstreamId.Value:D}"
                    : $"/organizations/{item.OrganizationId:D}/employees/{board.OwnerOrganizationUserId!.Value:D}",
                DeduplicationKey = $"personal-todo-blocked:{item.Id:N}:{item.Revision + 1}", CreatedAt = now
            });
        }
    }

    private async Task<Wire.PersonalTodoBoard> MapBoardAsync(WorkBoard board, bool includeArchived,
        CancellationToken token, Guid? viewOwner = null)
    {
        var ownerId = viewOwner ?? board.OwnerOrganizationUserId!.Value;
        var names = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.Id == ownerId || x.Id == board.ManagerOrganizationUserId)
            .ToDictionaryAsync(x => x.Id, x => x.DisplayName, token);
        var items = await db.CoreWorkTasks.AsNoTracking().Where(x =>
                x.BoardId == board.Id && (viewOwner == null || x.AssignedEmployeeId == viewOwner) && (includeArchived || x.ArchivedAt == null))
            .OrderBy(x => x.BoardRank).ToListAsync(token);
        var mapped = new List<Wire.PersonalTodoItem>();
        foreach (var item in items) mapped.Add(await MapItemAsync(item, token));
        return new Wire.PersonalTodoBoard(board.Id, ownerId, names[ownerId], board.ManagerOrganizationUserId,
            board.ManagerOrganizationUserId.HasValue && names.TryGetValue(board.ManagerOrganizationUserId.Value, out var manager)
                ? manager : null, board.Revision, mapped);
    }

    private async Task<Wire.PersonalTodoItem> MapItemAsync(WorkTask item, CancellationToken token)
    {
        var creator = item.CreatedByOrganizationUserId.HasValue
            ? await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.Id == item.CreatedByOrganizationUserId)
                .Select(x => x.DisplayName).SingleOrDefaultAsync(token)
            : null;
        var sourceMentions = item.SourceMessageId.HasValue
            ? await db.ConversationMessageMentions.AsNoTracking()
                .Where(x => x.MessageId == item.SourceMessageId)
                .Include(x => x.MentionedOrganizationUser)
                .OrderBy(x => x.Offset)
                .Select(x => new Wire.PersonalTodoMention(x.MentionedOrganizationUserId,
                    x.MentionedOrganizationUser!.DisplayName, x.MentionedOrganizationUser.EmployeeType.ToString()))
                .ToListAsync(token)
            : [];
        var mentionSpans = WorkItemMentionCodec.Deserialize(item.StructuredMentionsJson);
        var mentions = sourceMentions.Concat(mentionSpans.Select(x =>
                new Wire.PersonalTodoMention(x.OrganizationUserId, x.DisplayName, x.EmployeeType)))
            .GroupBy(x => x.OrganizationUserId)
            .Select(x => x.First())
            .ToList();
        return new Wire.PersonalTodoItem(item.Id, item.BoardId!.Value, item.AssignedEmployeeId!.Value,
            item.CreatedByOrganizationUserId ?? item.AssignedEmployeeId.Value, creator ?? "Unknown",
            item.Title, item.Description, item.Status.ToString(), item.Priority.ToString(), item.BoardRank,
            item.Revision, item.DueDate, item.SourceConversationId, item.SourceMessageId, mentions,
            item.ResultSummary, item.BlockReason, item.CreatedAt, item.UpdatedAt, item.ArchivedAt)
        {
            IsExecutable = item.IsExecutable,
            Kind = item.Kind.ToString(),
            ParentItemId = item.ParentWorkTaskId,
            PlanRootId = ReadPlanSpecification(item)?.PersonalPlan?.RootItemId,
            PlanExecution = ReadPlanSpecification(item)?.PersonalPlan?.Execution,
            AcceptanceCriteria = ReadPlanSpecification(item)?.AcceptanceCriteria ?? [],
            MentionSpans = mentionSpans,
            CorrelationId = item.CorrelationId,
            WorkContext = DeserializeWorkContext(item.PersonalWorkContextJson),
            Wait = item.NextReviewAt.HasValue && !string.IsNullOrWhiteSpace(item.WaitingReason)
                ? new Wire.PersonalTodoWaitState(
                    item.NextReviewAt.Value, item.WaitingReason, item.WaitingOnOrganizationUserId)
                    { Dependency = item.WaitingDependencyJson is null ? null : JsonSerializer.Deserialize<Wire.PersonalTodoDependency>(item.WaitingDependencyJson, JsonOptions) }
                : null
        };
    }

    private static Wire.PersonalTodoWorkContext? DeserializeWorkContext(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<Wire.PersonalTodoWorkContext>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }

    private async Task ValidateWorkContextAsync(
        Guid organizationId,
        Wire.PersonalTodoWorkContext? context,
        CancellationToken token)
    {
        if (context is null) return;
        if ((context.SourceFingerprint?.Length ?? 0) > 128)
            throw new ArgumentException("Personal work source fingerprints cannot exceed 128 characters.");
        if (context.WorkstreamId.HasValue && !await db.Workstreams.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.Id == context.WorkstreamId, token))
            throw new ArgumentException("The personal work context references an unavailable Workstream.");
        if (context.TeamId.HasValue && !await db.OrganizationTeams.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.Id == context.TeamId && x.ArchivedAt == null, token))
            throw new ArgumentException("The personal work context references an unavailable team.");
        if (context.BoardId.HasValue && !await db.WorkBoards.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.Id == context.BoardId && x.Kind == WorkBoardKind.Standard, token))
            throw new ArgumentException("The personal work context references an unavailable team board.");
        if (context.WorkItemId.HasValue && !await db.CoreWorkTasks.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.Id == context.WorkItemId &&
                (!context.BoardId.HasValue || x.BoardId == context.BoardId), token))
            throw new ArgumentException("The personal work context references an unavailable work item.");
        if (context.SprintId.HasValue && !await db.WorkSprints.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.Id == context.SprintId &&
                (!context.BoardId.HasValue || x.BoardId == context.BoardId), token))
            throw new ArgumentException("The personal work context references an unavailable sprint.");
        if (context.GateId.HasValue && !await db.WorkstreamGates.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.Id == context.GateId &&
                (!context.WorkstreamId.HasValue || x.WorkstreamId == context.WorkstreamId), token))
            throw new ArgumentException("The personal work context references an unavailable gate.");
        if (context.DecisionId.HasValue && !await db.WorkstreamDecisions.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.Id == context.DecisionId &&
                (!context.WorkstreamId.HasValue || x.WorkstreamId == context.WorkstreamId), token))
            throw new ArgumentException("The personal work context references an unavailable decision.");
        if (context.CoordinationSessionId.HasValue && !await db.AgentCoordinationSessions.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.Id == context.CoordinationSessionId, token))
            throw new ArgumentException("The personal work context references an unavailable coordination session.");
    }

    private static WorkBoardColumn NewColumn(string name, WorkBoardColumnCategory category, int position) =>
        new() { Id = Guid.NewGuid(), Name = name, Category = category, Position = position,
            WipPolicy = WorkBoardWipPolicy.Disabled };

    private static WorkBoardColumn ColumnForStatus(WorkBoard board, WorkTaskStatus status) => status switch
    {
        WorkTaskStatus.Backlog => board.Columns.Single(x => x.Category == WorkBoardColumnCategory.ToDo),
        WorkTaskStatus.Completed => board.Columns.Single(x => x.Category == WorkBoardColumnCategory.Done),
        WorkTaskStatus.Ready => board.Columns.Single(x => x.Category == WorkBoardColumnCategory.ToDo),
        WorkTaskStatus.Blocked => board.Columns.Single(x => x.Category == WorkBoardColumnCategory.Blocked),
        WorkTaskStatus.WaitingForApproval => board.Columns.Single(x => x.Category == WorkBoardColumnCategory.Testing),
        WorkTaskStatus.Running => board.Columns.Single(x => x.Category == WorkBoardColumnCategory.InProgress),
        WorkTaskStatus.Cancelled => board.Columns.Single(x => x.Category == WorkBoardColumnCategory.Cancelled),
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unsupported personal task status.")
    };

    private static string PersonalKey(Guid ownerId) => $"TD{ownerId:N}"[..12].ToUpperInvariant();

    private static string PersonalName(string displayName) =>
        $"{displayName[..Math.Min(displayName.Length, 152)]}'s To Do";

    private static void RequireRevision(WorkTask item, long expected)
    {
        if (item.Revision != expected) throw new DbUpdateConcurrencyException("The personal work item changed since it was loaded.");
    }
}
