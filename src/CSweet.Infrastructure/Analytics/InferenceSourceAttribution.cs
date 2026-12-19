using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using ProjectHealthEvents = CSweet.Agent.SDK.ProjectHealthEvents;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Analytics;

/// <summary>Accounting ownership only. These links never authorize execution or a source read.</summary>
public static class InferenceSourceAttribution
{
    internal static readonly string[] StaffingEvents =
    [
        WorkforceEvents.Changed, HiringEvents.RecommendationFulfilled,
        ResourceChangeEvents.Requested, ResourceChangeEvents.Decided,
        StaffingReplenishmentEvents.Requested, StaffingReplenishmentEvents.Decided
    ];

    public static async Task CaptureAsync(CSweetDbContext db, AgentRunLog log, Guid? workId,
        bool historical, CancellationToken ct = default)
    {
        if (log.MemoryErasedAt is not null || log.OrganizationId is not { } org || log.WorkItemId.HasValue || log.WorkstreamId.HasValue) return;
        var at = log.ProviderStartedAt ?? log.StartedAt;
        var work = workId.HasValue ? await db.AgentWorkItems.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == workId && x.OrganizationId == org.ToString() && x.AgentInstallationId == log.AgentInstallationId, ct) : null;
        Guid? itemId = null, projectId = null;
        var kind = "Unknown";

        if (historical && log.AgentWorkAttemptId is { } attemptId && work is not null &&
            await db.AgentWorkAttempts.AnyAsync(x => x.Id == attemptId && x.AgentWorkItemId == work.Id, ct))
        {
            var intervals = await db.WorkExecutionIntervals.AsNoTracking().Where(x => x.OrganizationId == org &&
                x.AgentWorkAttemptId == attemptId && x.StartedAt <= at && x.ConfirmedThrough >= at &&
                (x.EndedAt == null || x.EndedAt > at)).Take(2).ToListAsync(ct);
            if (intervals.Count == 1 && (intervals[0].WorkItemId.HasValue || intervals[0].WorkstreamId.HasValue))
            {
                log.WorkItemId = intervals[0].WorkItemId;
                log.WorkstreamId = intervals[0].WorkstreamId;
                log.AncestorWorkItemIdsJson = intervals[0].AncestorWorkItemIdsJson;
                log.AttributionKind = "ExecutionBackfill";
                return;
            }
        }
        if (work?.SourceType == "agent-coordination")
        {
            // Historical turns keep the exact delivery link after CurrentAgentWorkItemId advances.
            // CorrelationId is server-owned and also covers retained/retried deliveries.
            var sessions = await db.AgentCoordinationSessions.AsNoTracking().Where(x => x.OrganizationId == org &&
                (x.CurrentAgentWorkItemId == work.Id || x.Turns.Any(t => t.AgentWorkItemId == work.Id) ||
                    x.Id.ToString() == work.CorrelationId) &&
                (x.InitiatorInstallationId == work.AgentInstallationId || x.TargetInstallationId == work.AgentInstallationId) &&
                x.CreatedAt <= at).Take(2).ToListAsync(ct);
            if (sessions.Count == 1)
            {
                itemId = sessions[0].SourceWorkItemId;
                projectId = sessions[0].WorkstreamId;
                kind = "Coordination";
                if (itemId is null)
                {
                    var session = sessions[0];
                    var binding = PersonalWorkAttribution.CoordinationBinding(session.Id);
                    var bindings = await db.WorkItemActivities.AsNoTracking().Where(x => x.OrganizationId == org &&
                        x.ActorKind == Domain.Security.GrantSubjectKind.AgentInstallation &&
                        x.ActorSubjectId == session.InitiatorInstallationId && x.EventType == "agent.ticket.coordination.bound" &&
                        x.DataJson == binding && x.OccurredAt <= at).Select(x => x.WorkItemId).Distinct().Take(2).ToListAsync(ct);
                    if (bindings.Count == 1) itemId = bindings[0];
                    // A board can exist before its project. Never downgrade a missing,
                    // ambiguous or project-bound task to business overhead.
                    if (!historical && bindings.Count == 0 && projectId is null &&
                        session is { SourceKind: "Board", SourceBoardId: { } board, TeamId: { } team,
                            SourceChatTurnId: null, SourceStageExecutionId: null, SourceSprintExecutionId: null } &&
                        work.Kind == AgentWorkKind.Event && work.Name == Agent.SDK.AgentCoordinationEvents.TurnRequested &&
                        work.MemoryErasedAt is null && work.CorrelationId == session.Id.ToString("D") &&
                        await db.WorkBoards.AnyAsync(b => b.Id == board && b.OrganizationId == org &&
                            b.TeamId == team && b.WorkstreamId == null && b.ArchivedAt == null, ct))
                        kind = "BusinessOverhead";
                }
                if (!historical && itemId is null && sessions[0].SourceChatTurnId is { } sourceTurn)
                    itemId = await ChatTaskAsync(db, org, sourceTurn, at, ct);
            }
        }
        else if (work?.SourceType == "chat-turn" && Guid.TryParse(work.SourceId, out var turnId))
        {
            // Ignore caller-supplied telemetry IDs; use the authenticated inbox source.
            var conversation = await db.ChatTurns.AsNoTracking().Where(x => x.Id == turnId && x.OrganizationId == org &&
                db.CoreOrganizationUsers.Any(u => u.Id == x.TargetAgentOrganizationUserId && u.OrganizationId == org &&
                    u.AgentInstallationId == work.AgentInstallationId))
                .Select(x => x.Conversation).SingleOrDefaultAsync(ct);
            if (conversation?.OrganizationId == org && (!historical || conversation.UpdatedAt <= at))
            { projectId = conversation.WorkstreamId; kind = projectId.HasValue ? "Conversation" : "BusinessConversation"; }
            if (!historical && conversation is not null)
            {
                itemId = await ChatTaskAsync(db, org, turnId, at, ct);
                if (itemId.HasValue) kind = "ChatTask";
            }
        }
        if (work?.SourceType == "WorkDeliveryStage" && Guid.TryParse(work.SourceId, out var deliveryStage))
        {
            var delivery = await db.WorkStageExecutions.AsNoTracking().Where(x => x.Id == deliveryStage &&
                x.AgentInstallationId == work.AgentInstallationId && x.Attempts.Any(a => a.AgentWorkItemId == work.Id) &&
                x.DeliveryExecution!.Plan!.OrganizationId == org)
                .Select(x => new { x.DeliveryExecution!.WorkItemId, x.DeliveryExecution.Plan!.WorkstreamId }).SingleOrDefaultAsync(ct);
            if (delivery is not null)
            {
                itemId = delivery.WorkItemId; projectId = delivery.WorkstreamId; kind = "DeliveryStage";
            }
        }
        if (itemId is null && work?.SourceType == "WorkStageExecution" && Guid.TryParse(work.SourceId, out var stageId))
        {
            itemId = await db.WorkStageExecutions.Where(x => x.Id == stageId &&
                x.AgentInstallationId == work.AgentInstallationId && x.Attempts.Any(a => a.AgentWorkItemId == work.Id) &&
                x.ItemExecution!.SprintExecution!.OrganizationId == org)
                .Select(x => (Guid?)x.ItemExecution!.WorkItemId).SingleOrDefaultAsync(ct);
            kind = "Stage";
        }
        if (itemId is null && work?.SourceType == "platform-event" && Guid.TryParse(work.SourceId, out var eventId))
        {
            var prefix = $"agent-ticket-claim:{eventId:N}:";
            var claimed = await db.WorkItemActivities.AsNoTracking().Where(x => x.OrganizationId == org &&
                x.ActorSubjectId == work.AgentInstallationId && x.ActorKind == Domain.Security.GrantSubjectKind.AgentInstallation &&
                x.EventType == "agent.ticket.claimed" && x.OccurredAt <= at && x.IdempotencyKey != null &&
                x.IdempotencyKey.StartsWith(prefix)).Select(x => x.WorkItemId).Distinct().Take(2).ToListAsync(ct);
            if (claimed.Count == 1)
            {
                var root = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == claimed[0] && x.OrganizationId == org, ct);
                // Without a dispatch snapshot, a plan's child focus is ambiguous. A simple
                // claimed commitment has an exact source even when it is now blocked/completed.
                if (root is not null && CSweetDbContext.PlanRoot(root) is null)
                { itemId = root.Id; kind = "Claim"; }
            }
            else if (!historical && claimed.Count == 0 && work.Kind == AgentWorkKind.Event && work.MemoryErasedAt is null)
            {
                (kind, projectId) = await EventOwnerAsync(db, org, work, eventId, at, ct);
            }
        }
        if (itemId is null && log.TaskRunId is { } taskRun)
        {
            itemId = await db.CoreTaskRuns.Where(x => x.Id == taskRun && x.Task!.OrganizationId == org)
                .Select(x => (Guid?)x.TaskId).SingleOrDefaultAsync(ct);
            kind = "TaskRun";
        }
        if (itemId is { } id)
        {
            var item = await db.CoreWorkTasks.AsNoTracking().Include(x => x.Board)
                .SingleOrDefaultAsync(x => x.Id == id && x.OrganizationId == org && x.CreatedAt <= at, ct);
            if (item is not null)
            {
                log.WorkItemId = item.Id;
                // A changed historical hierarchy is not a trustworthy ancestry/project snapshot.
                if (!historical || item.UpdatedAt <= at)
                {
                    projectId ??= await db.ExecutionProjectAsync(org, item, ct);
                    var ancestors = new List<Guid>(); var seen = new HashSet<Guid> { item.Id };
                    var parent = item.ParentWorkTaskId;
                    while (parent is { } p && seen.Add(p) && ancestors.Count < 64)
                    {
                        var row = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == p && x.OrganizationId == org, ct);
                        if (row is null || historical && row.UpdatedAt > at) break;
                        ancestors.Add(row.Id); parent = row.ParentWorkTaskId;
                    }
                    log.AncestorWorkItemIdsJson = JsonSerializer.Serialize(ancestors);
                }
            }
        }
        if (projectId is { } project && await db.Workstreams.AnyAsync(x => x.Id == project && x.OrganizationId == org, ct))
            log.WorkstreamId = project;
        if (log.WorkItemId.HasValue || log.WorkstreamId.HasValue || kind is "BusinessConversation" or "BusinessOverhead")
            log.AttributionKind = historical ? kind + "Historical" : kind;
    }

    private static async Task<(string Kind, Guid? Project)> EventOwnerAsync(CSweetDbContext db, Guid org,
        AgentWorkItem work, Guid eventId, DateTimeOffset at, CancellationToken ct)
    {
        // Attention is published directly by the scheduler. A claimed task above
        // takes priority over this installation-wide portfolio review.
        var installation = work.AgentInstallationId;
        if (work.Name == Agent.SDK.AgentAttentionEvents.ReviewDue &&
            work.CorrelationId.StartsWith($"agent-attention:{installation:N}:", StringComparison.Ordinal) &&
            AgentWorkRouter.AttentionEventId(work.CorrelationId) == eventId &&
            AgentWorkRouter.DeliveryKey(work.CorrelationId, installation) == work.IdempotencyKey &&
            await db.AgentSchedules.AnyAsync(s => s.AgentInstallationId == installation &&
                s.AgentInstallation!.BusinessId == work.OrganizationId, ct))
            return ("BusinessOverhead", null);

        if (!StaffingEvents.Contains(work.Name) && work.Name is not (ProjectHealthEvents.ReviewDue or
            ProjectHealthEvents.IncidentChanged or ProjectHealthEvents.OwnerReportRequested)) return ("Unknown", null);
        var source = await db.AgentPlatformEventOutbox.AsNoTracking().SingleOrDefaultAsync(e =>
            e.Id == eventId && e.OrganizationId == org && e.EventType == work.Name &&
            (e.TargetInstallationId == null || e.TargetInstallationId == installation) && e.OccurredAt <= at, ct);
        if (source == null || work.IdempotencyKey != AgentWorkRouter.DeliveryKey(source.IdempotencyKey, installation))
            return ("Unknown", null);
        try
        {
            T? Read<T>() => JsonSerializer.Deserialize<T>(source.DataJson, JsonSerializerOptions.Web);
            switch (work.Name)
            {
                case WorkforceEvents.Changed when Read<WorkforceChangedEvent>() is { } change &&
                    change.OrganizationId == org && change.OrganizationUserId != Guid.Empty:
                    return ("BusinessOverhead", null);
                case HiringEvents.RecommendationFulfilled when Read<HiringRecommendationFulfilledEvent>() is { } hire &&
                    hire.OrganizationId == org && hire.RecommendationId != Guid.Empty:
                    return (hire.WorkstreamId.HasValue ? "Hiring" : "BusinessOverhead", hire.WorkstreamId);
                case ResourceChangeEvents.Requested or ResourceChangeEvents.Decided:
                case StaffingReplenishmentEvents.Requested or StaffingReplenishmentEvents.Decided:
                    // Both envelopes identify a request. Follow its persisted project,
                    // including replenishments which omit the project from the hint.
                    if (Read<ResourceChangeDecisionEvent>() is not { } hint || hint.OrganizationId != org) break;
                    var resourceId = hint.RequestId;
                    if (work.Name is StaffingReplenishmentEvents.Requested or StaffingReplenishmentEvents.Decided)
                    {
                        var refill = await db.StaffingReplenishmentRequests.AsNoTracking().SingleOrDefaultAsync(r =>
                            r.Id == hint.RequestId && r.OrganizationId == org && r.ManagerOrganizationUserId == hint.ManagerOrganizationUserId &&
                            r.RequesterOrganizationUserId == hint.RequesterOrganizationUserId, ct);
                        if (refill == null || work.Name == StaffingReplenishmentEvents.Requested &&
                            refill.Status != Domain.Core.StaffingReplenishmentRequestStatus.Pending) break;
                        resourceId = refill.SourceResourceChangeRequestId;
                    }
                    var request = await db.ResourceChangeRequests.AsNoTracking().SingleOrDefaultAsync(r =>
                        r.Id == resourceId && r.OrganizationId == org, ct);
                    if (request == null || hint.WorkstreamId.HasValue && hint.WorkstreamId != request.WorkstreamId) break;
                    if (work.Name == ResourceChangeEvents.Requested &&
                        (request.Status != Domain.Core.ResourceChangeRequestStatus.Pending ||
                         request.ManagerOrganizationUserId != hint.ManagerOrganizationUserId ||
                         request.RequesterOrganizationUserId != hint.RequesterOrganizationUserId)) break;
                    if (work.Name is ResourceChangeEvents.Requested or StaffingReplenishmentEvents.Requested &&
                        !await db.CoreOrganizationUsers.AnyAsync(u => u.Id == hint.ManagerOrganizationUserId &&
                            u.OrganizationId == org && u.AgentInstallationId == installation && u.IsActive, ct)) break;
                    return (request.WorkstreamId.HasValue ? "Staffing" : "BusinessOverhead", request.WorkstreamId);
                case ProjectHealthEvents.ReviewDue or ProjectHealthEvents.IncidentChanged or ProjectHealthEvents.OwnerReportRequested:
                    if (Read<Agent.SDK.ProjectHealthHint>() is { } health &&
                        await db.ProjectIncidents.AnyAsync(i => i.Id == health.IncidentId && i.OrganizationId == org &&
                            i.WorkstreamId == health.WorkstreamId, ct))
                        return ("ProjectHealth", health.WorkstreamId);
                    break;
            }
        }
        catch (JsonException) { /* Malformed evidence cannot establish billing ownership. */ }
        return ("Unknown", null);
    }

    // A task explicitly created for this addressed message is accounting evidence.
    // Never select an arbitrary task from the conversation or reconstruct old ownership.
    private static async Task<Guid?> ChatTaskAsync(CSweetDbContext db, Guid organization,
        Guid turnId, DateTimeOffset at, CancellationToken ct)
    {
        var ids = await (from turn in db.ChatTurns.AsNoTracking()
            join item in db.CoreWorkTasks.AsNoTracking() on turn.ConversationId equals item.SourceConversationId
            where turn.Id == turnId && turn.OrganizationId == organization && item.OrganizationId == organization &&
                item.SourceMessageId == turn.UserMessageId && item.AssignedEmployeeId == turn.TargetAgentOrganizationUserId &&
                item.CreatedAt <= at && item.ArchivedAt == null &&
                item.Status != Domain.Core.WorkTaskStatus.Completed && item.Status != Domain.Core.WorkTaskStatus.Cancelled
            select item.Id).Take(2).ToListAsync(ct);
        return ids.Count == 1 ? ids[0] : null;
    }

    /// <summary>Completed receipts only: never race an active stream's final receipt write.</summary>
    public static async Task<int> BackfillAsync(CSweetDbContext db, Guid? organizationId = null, CancellationToken ct = default)
    {
        var changed = 0;
        Guid? after = null;
        while (true)
        {
            var rows = await db.AgentRunLogs.ProviderCalls().Where(x => x.CompletedAt != null &&
                x.WorkItemId == null && x.WorkstreamId == null && x.MemoryErasedAt == null &&
                (!organizationId.HasValue || x.OrganizationId == organizationId) &&
                (!after.HasValue || x.Id.CompareTo(after.Value) > 0))
                .OrderBy(x => x.Id).Take(256).ToListAsync(ct);
            if (rows.Count == 0) return changed;
            foreach (var row in rows)
            {
                await CaptureAsync(db, row, row.AgentWorkItemId, historical: true, ct);
                if (row.WorkItemId.HasValue || row.WorkstreamId.HasValue) changed++;
            }
            await db.SaveChangesAsync(ct);
            after = rows[^1].Id;
            foreach (var row in rows) db.Entry(row).State = EntityState.Detached;
        }
    }
}
