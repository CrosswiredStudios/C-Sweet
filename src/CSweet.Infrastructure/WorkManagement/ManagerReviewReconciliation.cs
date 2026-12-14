using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkItemMutationEngine
{
    // A manager may have escalated before the source recovered independently. Older SDKs
    // observe waiting reviews but never revisit a blocked one once its source leaves Blocked.
    // Wake just the review. The normal manager callback rechecks ownership and current status
    // and closes its own receipt. Never grant a retry or mark the source complete here.
    private async Task WakeResolvedManagerReviewsAsync(DateTimeOffset now, CancellationToken ct)
    {
        var reviews = await db.CoreWorkTasks
            .Where(t => t.ArchivedAt == null && t.IsExecutable && t.Status == WorkTaskStatus.Blocked &&
                t.Board != null && t.Board.Kind == WorkBoardKind.Personal &&
                t.AssignedEmployeeId != null && t.Board.OwnerOrganizationUserId == t.AssignedEmployeeId &&
                t.CreatedByOrganizationUserId == t.AssignedEmployeeId &&
                t.CorrelationId != null && t.CorrelationId.StartsWith(ManagerWorkRecovery.Prefix) &&
                t.CreationIdempotencyKey == t.CorrelationId && t.PersonalWorkContextJson != null)
            .Include(t => t.Board).ThenInclude(b => b!.Columns)
            .ToListAsync(ct);
        if (reviews.Count == 0) return;

        var candidates = new List<(WorkTask Review, Guid Source)>();
        foreach (var review in reviews)
        {
            if (review.BlockReason?.StartsWith(AgentTicketFeedback.RepeatedIssuePrefix, StringComparison.Ordinal) == true)
                continue;
            var context = DeserializeWorkContext(review.PersonalWorkContextJson);
            if (context is not { WorkItemId: Guid id, DecisionId: null, CoordinationSessionId: null,
                IssueId: null, IssueCommissionId: null } || context.SourceFingerprint != review.CorrelationId) continue;
            var prefix = $"{ManagerWorkRecovery.Prefix}{id:N}:";
            if (!review.CorrelationId!.StartsWith(prefix, StringComparison.Ordinal) ||
                !long.TryParse(review.CorrelationId.AsSpan(prefix.Length), out var episode) || episode < 1) continue;
            candidates.Add((review, id));
        }
        if (candidates.Count == 0) return;

        var ids = candidates.Select(c => c.Source).Distinct().ToArray();
        var sources = await db.CoreWorkTasks.AsNoTracking().Where(t => ids.Contains(t.Id) &&
                (t.Status != WorkTaskStatus.Blocked || t.ArchivedAt != null))
            .Select(t => new { t.Id, t.OrganizationId, t.Revision, t.AssignedEmployeeId })
            .ToDictionaryAsync(t => t.Id, ct);
        if (sources.Count == 0) return;
        var employees = candidates.Select(c => c.Review.AssignedEmployeeId)
            .Concat(sources.Values.Select(s => s.AssignedEmployeeId)).Distinct().ToArray();
        var active = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(u => employees.Contains(u.Id) && u.IsActive && u.ArchivedAt == null)
            .ToDictionaryAsync(u => u.Id, ct);
        foreach (var (review, id) in candidates)
        {
            if (!sources.TryGetValue(id, out var source) || source.OrganizationId != review.OrganizationId ||
                source.AssignedEmployeeId is not Guid owner || !active.TryGetValue(owner, out var report) ||
                report.OrganizationId != review.OrganizationId || report.ReportsToOrganizationUserId != review.AssignedEmployeeId ||
                !active.TryGetValue(review.AssignedEmployeeId!.Value, out var manager) ||
                manager.OrganizationId != review.OrganizationId || manager.EmployeeType != EmployeeType.Agent ||
                manager.AgentInstallationId == null || manager.AgentInstallationId != review.AssignedAgentInstallationId) continue;

            // A failed observation must not create an unlimited retry loop on the same source revision.
            var key = $"personal-todo-available:{review.Id:N}:dependency-{source.Revision}:";
            if (await db.AgentPlatformEventOutbox.AsNoTracking().AnyAsync(e => e.OrganizationId == review.OrganizationId &&
                    e.IdempotencyKey.StartsWith(key), ct)) continue;

            review.Status = WorkTaskStatus.Ready;
            review.BoardColumnId = ColumnForStatus(review.Board!, WorkTaskStatus.Ready).Id;
            review.BlockReason = null;
            review.Revision++;
            review.UpdatedAt = now;
            await QueueAvailableAsync(review.OrganizationId, manager, review.Board!.Id, review.Id, now, ct, source.Revision);
        }
    }
}
