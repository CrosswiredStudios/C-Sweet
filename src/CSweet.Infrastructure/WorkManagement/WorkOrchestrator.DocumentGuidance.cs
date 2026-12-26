using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    // An advisory note can travel with an already authorized assignment. It cannot
    // change the task, supply a verdict or authorize access to any sibling.
    internal static async Task<Shared.WorkExecutionEvidence?> DocumentGuidanceAsync(CSweetDbContext db,
        WorkBoard board, WorkDeliveryPlan plan, WorkTask task, CancellationToken ct)
    {
        const string kind = "delivery.draft-guidance.v1";
        if (board.ManagerOrganizationUserId != plan.ManagerOrganizationUserId ||
            board.OrganizationId != plan.OrganizationId || board.WorkstreamId != plan.WorkstreamId ||
            task.OrganizationId != board.OrganizationId || task.BoardId != board.Id || plan.Status != "Active") return null;
        var binding = $"{plan.Id:N}:{plan.ScopeRevision}:{task.PlanningRevision}";
        var notes = await db.WorkItemComments.AsNoTracking().Where(c => c.OrganizationId == board.OrganizationId &&
            c.WorkItemId == task.Id && c.Kind == kind && c.CausationId == binding && c.DeletedAt == null &&
            c.AuthorKind == GrantSubjectKind.AgentInstallation && db.CoreOrganizationUsers.Any(u =>
                u.Id == plan.ManagerOrganizationUserId && u.OrganizationId == board.OrganizationId &&
                u.IsActive && u.AgentInstallationId == c.AuthorSubjectId))
            .OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id)
            .Select(c => new { c.Id, c.Revision, c.Body }).Take(1).ToArrayAsync(ct);
        return notes is [{ Revision: 1, Body.Length: > 0 and <= 4000 } note]
            ? new(kind, $"Manager proposal {note.Id:D} for this draft only", note.Body, "text/plain")
            : null;
    }
}
