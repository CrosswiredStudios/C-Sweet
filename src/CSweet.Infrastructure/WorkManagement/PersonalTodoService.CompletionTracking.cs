using System.Text.Json;
using ManagerIncidentCoordinator = CSweet.Agent.SDK.ManagerIncidentCoordinator;
using CSweet.Infrastructure.Persistence;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkItemMutationEngine
{
    // A reference does not delegate review. Only an explicit observation of the terminal
    // task status may be discharged by that status. No inference from titles or numbers.
    internal async Task RetireCompletionTrackersAsync(DateTimeOffset now, CancellationToken token)
    {
        Guid? after = null;
        var retired = false;
        while (true)
        {
            var reminders = await db.CoreWorkTasks.Include(t => t.Board)!.ThenInclude(b => b!.Columns)
                .Where(t => t.ArchivedAt == null && t.Board != null && t.Board.Kind == WorkBoardKind.Personal &&
                    t.Board.ArchivedAt == null && t.Board.OrganizationId == t.OrganizationId &&
                    t.AssignedEmployeeId != null && t.AssignedEmployeeId == t.Board.OwnerOrganizationUserId &&
                    t.PersonalWorkContextJson != null && t.ClaimEventId == null && t.ClaimExpiresAt == null &&
                    !t.RequiresApproval && t.ParentWorkTaskId == null && !t.Dependencies.Any() &&
                    t.WaitingDependencyJson == null && t.WaitingOnOrganizationUserId == null &&
                    (t.Status == WorkTaskStatus.Blocked || t.Status == WorkTaskStatus.Failed) &&
                    (after == null || t.Id.CompareTo(after.Value) > 0))
                .OrderBy(t => t.Id).Take(64).ToListAsync(token);
            foreach (var reminder in reminders)
            {
                Wire.PersonalTodoWorkContext? link;
                try { link = JsonSerializer.Deserialize<Wire.PersonalTodoWorkContext>(reminder.PersonalWorkContextJson!, JsonOptions); }
                catch (JsonException) { continue; }
                if (link is not { Purpose: ManagerIncidentCoordinator.TrackCompletionPurpose, WorkItemId: Guid id,
                        WorkstreamId: Guid project, BoardId: Guid board, GateId: null, DecisionId: null,
                        CoordinationSessionId: null, IssueId: null, IssueCommissionId: null } ||
                    reminder.PlanningSpecificationJson != null || id == reminder.Id ||
                    await db.CoreWorkTasks.AnyAsync(t => t.ParentWorkTaskId == reminder.Id, token)) continue;
                var proof = await db.CoreWorkTasks.AsNoTracking().Where(t => t.Id == id && t.BoardId == board &&
                    t.OrganizationId == reminder.OrganizationId && t.ArchivedAt == null && t.Board != null &&
                    t.Board.OrganizationId == reminder.OrganizationId && t.Board.Kind == WorkBoardKind.Standard &&
                    t.Board.WorkstreamId == project && t.Board.ArchivedAt == null && t.Status == WorkTaskStatus.Completed)
                    .Select(t => new { t.Id, t.Revision, t.Status }).SingleOrDefaultAsync(token);
                if (proof == null) continue;
                retired = true;
                reminder.Status = WorkTaskStatus.Completed;
                reminder.ResultSummary = $"The linked work item is complete. Verified item {proof.Id:D} at revision {proof.Revision}.";
                reminder.BoardColumnId = ColumnForStatus(reminder.Board!, reminder.Status).Id;
                reminder.BlockReason = reminder.WaitingReason = null;
                reminder.NextReviewAt = null;
                reminder.UpdatedAt = now;
                reminder.Revision++;
                db.QueueAudit(new("personal-todo.tracking.completed", OrganizationId: reminder.OrganizationId,
                    EntityType: nameof(WorkTask), EntityId: reminder.Id, Summary: reminder.ResultSummary,
                    OccurredAt: now));
            }
            if (reminders.Count < 64) break;
            after = reminders[^1].Id;
        }
        if (retired) await SaveChangesWithRealtimeAsync(token);
    }
}
