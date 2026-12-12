using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Notifications;
using CSweet.Domain.Communications;
using CSweet.Infrastructure.Setup;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    // One escalation per stage, attempt and cause. A reminder never changes the authorized respondent.
    private async Task NotifyOwnerAsync(WorkSprintExecution run, WorkStageExecution stage, string cause,
        DateTimeOffset now, CancellationToken ct)
    {
        var attempt = stage.Attempts.MaxBy(a => a.Attempt)?.Id;
        var key = $"workflow:{stage.Id:N}:{attempt:N}:{cause}";
        if (db.WorkOrchestrationEvents.Local.Any(e => e.IdempotencyKey == key) ||
            await db.WorkOrchestrationEvents.AnyAsync(e => e.OrganizationId == run.OrganizationId && e.IdempotencyKey == key, ct))
            return;
        var ticket = stage.ItemExecution!.WorkItem!;
        var board = await db.WorkBoards.SingleOrDefaultAsync(b => b.OrganizationId == run.OrganizationId && b.Id == run.BoardId, ct);
        if (board is null || board.ArchivedAt.HasValue || board.OwnerOrganizationUserId.HasValue || board.Kind == WorkBoardKind.Personal) return;
        var manager = board.ManagerOrganizationUserId;
        var waitingOn = ticket.WaitingOnOrganizationUserId;
        var supervisor = await db.CoreOrganizationUsers.Where(u => u.OrganizationId == run.OrganizationId && u.Id == waitingOn)
            .Select(u => u.ReportsToOrganizationUserId).SingleOrDefaultAsync(ct);
        var ids = new[] { manager, supervisor, ticket.AccountableOrganizationUserId }.OfType<Guid>().Distinct().ToList();
        var people = await db.CoreOrganizationUsers.AsNoTracking().Where(u => u.OrganizationId == run.OrganizationId &&
            u.IsActive && u.ArchivedAt == null && (ids.Contains(u.Id) ||
            u.EmployeeType == EmployeeType.Human && u.PermissionLevel == OrganizationPermissionLevel.Owner))
            .ToListAsync(ct);
        var candidates = people.Where(u => u.AgentInstallationId == null || u.AgentInstallationId != stage.AgentInstallationId)
            .OrderBy(u => u.Id == waitingOn).ThenBy(u => ids.Contains(u.Id) ? ids.IndexOf(u.Id) : ids.Count).ThenBy(u => u.Id);
        foreach (var person in candidates)
        {
            var kind = person.AgentInstallationId.HasValue ? GrantSubjectKind.AgentInstallation : GrantSubjectKind.OrganizationUser;
            if (!await InputAccessAsync(board, ticket.Id, kind, person.AgentInstallationId ?? person.Id, WorkItemActions.Read, ct)) continue;
            if (person.AgentInstallationId is { } installation)
            {
                var category = cause switch
                {
                    "overdue" => "work.input-overdue",
                    "prerequisite" => "work.prerequisite-missing",
                    _ => "work.stage-stopped"
                };
                if (!await AgentAttentionInvalidationService.QueueAsync(db, [installation], category, stage.Id, now, ct))
                    continue;
            }
            else
            {
                db.UserNotifications.Add(new UserNotification
                {
                    Id = Guid.NewGuid(), OrganizationId = run.OrganizationId, RecipientOrganizationUserId = person.Id,
                    Severity = NotificationSeverity.Important, Category = "WorkInput",
                    Title = $"{ticket.Identifier} needs attention",
                    Body = cause == "overdue" ? "An input is overdue. Check the question and coordinate with its owner." :
                        "Work cannot continue. Review the prerequisite or failure on the ticket.",
                    ActionUri = $"/organizations/{run.OrganizationId:D}/work/boards/{run.BoardId:D}?item={ticket.Id:D}",
                    DeduplicationKey = key, CreatedAt = now
                });
            }
            db.WorkOrchestrationEvents.Add(new()
            {
                Id = Guid.NewGuid(), OrganizationId = run.OrganizationId, BoardId = run.BoardId,
                SprintExecutionId = run.Id, ItemExecutionId = stage.ItemExecutionId, StageExecutionId = stage.Id,
                AttemptId = attempt, IdempotencyKey = key, EventType = "work.owner.alerted", OccurredAt = now,
                DataJson = System.Text.Json.JsonSerializer.Serialize(new { cause, recipient = person.Id }, JsonOptions)
            });
            run.Revision++;
            return;
        }
    }
}
