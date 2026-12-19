using System.Text.Json;
using CSweet.Application.WorkManagement;
using PersonalTodoActions = CSweet.Contracts.WorkManagement.PersonalTodoActions;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkItemMutationEngine
{
    // The old manager-only guard rejected the defer before the dependency could be persisted.
    // A generic capability denial or a task title is insufficient evidence to retry a stopped task.
    private const string LegacyPipelineWaitDenial = "The waiting employee must manage this project's delivery plan.";
    private const string PipelineWaitRestored = "platform.pipeline-wait.restored";

    // A rolling upgrade can run just the same wait reconciliation without starting a second host.
    // Use a dedicated scope so a preview cannot flush changes from any other operation.
    public async Task<int> ReconcileProjectPipelineWaitsAsync(Guid organization, Guid project, bool preview, CancellationToken ct)
    {
        if (db.ChangeTracker.Entries().Any()) throw new InvalidOperationException("A fresh reconciliation scope is required.");
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            if (!preview) await db.LockPersonalWaitSourceAsync(organization, Wire.ProjectPipelineCapabilities.Changed, project, ct);
            await RecoverRejectedPipelineWaitsAsync(clock.GetUtcNow(), ct, organization, project);
            await RecoverDependencyWaitsAsync(ct, organizationId: organization, changed: (Wire.ProjectPipelineCapabilities.Changed, project));
            var count = db.ChangeTracker.Entries<WorkTask>().Count(e => e.State == EntityState.Modified);
            if (count > 0 && !preview)
            {
                await SaveChangesWithRealtimeAsync(ct);
                if (transaction != null) await transaction.CommitAsync(ct);
            }
            return count;
        }
        finally { db.ChangeTracker.Clear(); }
    }

    private async Task RecoverRejectedPipelineWaitsAsync(DateTimeOffset now, CancellationToken ct,
        Guid? organization = null, Guid? project = null)
    {
        var candidates = db.CoreWorkTasks.AsTracking().Include(t => t.Board)
            .Where(t => (!organization.HasValue || t.OrganizationId == organization) &&
                t.Status == WorkTaskStatus.Blocked && t.IsExecutable && t.ArchivedAt == null &&
                t.Board != null && t.Board.Kind == WorkBoardKind.Personal && t.Board.ArchivedAt == null &&
                t.Board.OrganizationId == t.OrganizationId && t.Board.OwnerOrganizationUserId == t.AssignedEmployeeId &&
                t.AssignedEmployeeId != null && t.AssignedAgentInstallationId != null && t.PersonalWorkContextJson != null &&
                t.ClaimEventId == null && t.ClaimExpiresAt == null && t.WaitingDependencyJson == null &&
                t.BlockReason != null && t.BlockReason.StartsWith(AgentTicketFeedback.RepeatedIssuePrefix) &&
                db.WorkItemActivities.Any(a => a.WorkItemId == t.Id && a.EventType == "agent.ticket.failed" &&
                    a.OccurredAt == t.UpdatedAt && a.ActorSubjectId == t.AssignedAgentInstallationId));

        for (var offset = 0; ; offset += HardOpenItemLimit)
        {
            var batch = await candidates.OrderBy(t => t.Id).Skip(offset).Take(HardOpenItemLimit).ToListAsync(ct);
            foreach (var item in batch)
            {
                if (item.Status != WorkTaskStatus.Blocked || db.Entry(item).State != EntityState.Unchanged) continue;
                try
                {
                    await RecoverPipelineWaitAsync(item, now, project, ct);
                }
                catch (Exception ex) when (item.Status == WorkTaskStatus.Blocked &&
                    ex is UnauthorizedAccessException or ArgumentException or JsonException)
                {
                    // Stale permissions or incomplete historical evidence leave the original stop in force.
                }
            }
            if (batch.Count < HardOpenItemLimit) break;
        }
    }

    private async Task RecoverPipelineWaitAsync(WorkTask item, DateTimeOffset now, Guid? project, CancellationToken ct)
    {
        var org = item.OrganizationId;
        var boardId = item.BoardId!.Value;
        var installation = item.AssignedAgentInstallationId!.Value;
        var actor = new PersonalTodoActor(item.AssignedEmployeeId!.Value, installation);
        var activities = db.WorkItemActivities.AsNoTracking().Where(a => a.OrganizationId == org && a.BoardId == boardId &&
            a.WorkItemId == item.Id && a.ActorKind == GrantSubjectKind.AgentInstallation && a.ActorSubjectId == installation);
        var failure = await activities.Where(a => a.EventType == "agent.ticket.failed" && a.Action == "platform.ticket-feedback" &&
            a.OccurredAt == item.UpdatedAt).OrderByDescending(a => a.Id).FirstOrDefaultAsync(ct);
        if (failure == null || JsonSerializer.Deserialize<BlockedDefer>(failure.DataJson, JsonOptions) is not
            { Repeated: true, FailureCode: "platform.capability.denied", FailedCapability: PersonalTodoActions.Defer } blocked ||
            blocked.BlockedRevision != item.Revision) return;

        var claim = await activities.Where(a => a.EventType == "agent.ticket.claimed" && a.OccurredAt <= failure.OccurredAt)
            .OrderByDescending(a => a.OccurredAt).FirstOrDefaultAsync(ct);
        if (claim == null) return;
        var audit = await db.AuditEvents.AsNoTracking().Where(a => a.OrganizationId == org && a.ActorInstallationId == installation &&
            a.IdentityVerified && a.EventType == "agent.capability.executed" && a.Outcome == "Failed" &&
            a.ErrorMessage == LegacyPipelineWaitDenial && !a.PayloadTruncated &&
            a.OccurredAt >= claim.OccurredAt && a.OccurredAt <= failure.OccurredAt)
            .OrderByDescending(a => a.OccurredAt).Select(a => new { a.Id, a.PayloadPreview }).FirstOrDefaultAsync(ct);
        if (audit?.PayloadPreview == null || JsonSerializer.Deserialize<RejectedDefer>(audit.PayloadPreview, JsonOptions)?.Arguments
            is not { Dependency: { Kind: Wire.ProjectPipelineCapabilities.Changed } dependency, WaitingOnOrganizationUserId: null } request ||
            project.HasValue && dependency.ResourceId != project ||
            request.ItemId != item.Id || request.ExpectedRevision != item.Revision - 1 ||
            claim.IdempotencyKey != $"agent-ticket-claim:{request.EventId:N}:{item.Id:N}:{request.ExpectedRevision}" ||
            string.IsNullOrWhiteSpace(request.Reason) || request.NextReviewAt <= claim.OccurredAt ||
            request.NextReviewAt > failure.OccurredAt.AddDays(30)) return;

        var owner = await EnsureActorAsync(org, actor, ct);
        if (owner.EmployeeType != EmployeeType.Agent ||
            !await db.HasRequiredCapabilityAsync(org, installation, PersonalTodoActions.Defer, ct) ||
            !await db.HasRequiredCapabilityAsync(org, installation, PersonalTodoActions.Claim, ct)) return;
        await RequireGrantAsync(org, boardId, actor, PersonalTodoActions.Defer, ct);
        await RequireGrantAsync(org, boardId, actor, PersonalTodoActions.Claim, ct);
        var current = await ReadDependencyVersionAsync(item, dependency, ct);
        var due = current != dependency.ObservedVersion || request.NextReviewAt <= now;
        // A later, separately claimed review on an older host can need a new future wait.
        // Never turn repeated rejections into a loop of immediate retries.
        var previousRecovery = await db.WorkItemActivities.AsNoTracking()
            .Where(a => a.OrganizationId == org && a.WorkItemId == item.Id && a.EventType == PipelineWaitRestored)
            .MaxAsync(a => (DateTimeOffset?)a.OccurredAt, ct);
        if (previousRecovery.HasValue && (due || previousRecovery >= claim.OccurredAt)) return;
        var category = due ? WorkBoardColumnCategory.ToDo : WorkBoardColumnCategory.InProgress;
        var column = await db.WorkBoardColumns.Where(c => c.BoardId == boardId && c.Category == category)
            .Select(c => (Guid?)c.Id).SingleOrDefaultAsync(ct);
        if (column == null) return;

        // The first failure and the repeat generate separate notices. Preserve messages and decisions.
        const string prefix = "ticket-failure:";
        if (failure.IdempotencyKey is { } key && key.StartsWith(prefix, StringComparison.Ordinal))
        {
            var repeatKey = "ticket-repeat:" + key[prefix.Length..];
            var previous = await activities.Where(a => a.EventType == "agent.ticket.failed" &&
                a.Action == "platform.ticket-feedback" && a.OccurredAt < failure.OccurredAt)
                .OrderByDescending(a => a.OccurredAt).FirstOrDefaultAsync(ct);
            string? firstKey = null;
            if (previous?.IdempotencyKey is { } first && first.StartsWith(prefix, StringComparison.Ordinal) &&
                blocked.Fingerprint != null && JsonSerializer.Deserialize<BlockedDefer>(previous.DataJson, JsonOptions) is
                    { Repeated: false } prior && prior.Fingerprint == blocked.Fingerprint)
                firstKey = "ticket-blocked:" + first[prefix.Length..];
            foreach (var notice in await db.UserNotifications.Where(n => n.OrganizationId == org &&
                n.OriginatingAgentOrganizationUserId == owner.Id && n.DismissedAt == null &&
                (n.Category == "AgentTicketRepeatedFailure" && n.DeduplicationKey == repeatKey ||
                 firstKey != null && n.Category == "AgentTicketBlocked" && n.DeduplicationKey == firstKey)).ToListAsync(ct))
                notice.DismissedAt = now;
        }

        // Retain the agent's original deadline. Re-read immediately if it expired or the project moved on.
        item.Status = due ? WorkTaskStatus.Ready : WorkTaskStatus.Running;
        item.BoardColumnId = column;
        item.BlockReason = null;
        item.NextReviewAt = due ? null : request.NextReviewAt;
        item.WaitingReason = due ? null : request.Reason;
        item.WaitingDependencyJson = due ? null : JsonSerializer.Serialize(dependency, JsonOptions);
        item.Revision++;
        item.UpdatedAt = now;
        db.WorkItemActivities.Add(new WorkItemActivity
        {
            Id = Guid.NewGuid(), OrganizationId = org, WorkItemId = item.Id, BoardId = boardId,
            EventType = PipelineWaitRestored, Action = PersonalTodoActions.Defer, OccurredAt = now,
            ActorKind = GrantSubjectKind.AutomationIdentity, ActorDisplayName = "C-Sweet",
            IdempotencyKey = $"pipeline-wait-restored:{item.Id:N}:{failure.Id:N}",
            DataJson = JsonSerializer.Serialize(new { failureId = failure.Id, auditId = audit.Id, due, revision = item.Revision })
        });
        if (due) await QueueAvailableAsync(org, owner, boardId, item.Id, now, ct, item.Revision);
    }

    private sealed record BlockedDefer(bool Repeated, string? FailureCode, string? FailedCapability, long? BlockedRevision, string? Fingerprint);
    private sealed record RejectedDefer(Wire.DeferPersonalTodoItemRequest? Arguments);
}
