using CSweet.Domain.Core;
using CSweet.Infrastructure.Profiles;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Core;

public sealed partial class ProjectSetupService
{
    // Sharing requires a profile opt-in, authorized supervisor and current assignment to this team.
    private async Task<bool> IsSharedTeamParticipantAsync(Workstream project, OrganizationUser person, CancellationToken ct)
    {
        var supervisorRole = BuiltInProfiles.SharedTeamSupervisor(project.ProfileKey, project.ProfileVersion);
        if (string.IsNullOrWhiteSpace(supervisorRole) ||
            project.Status is not (WorkstreamStatus.Approved or WorkstreamStatus.Active) ||
            person.OrganizationId != project.OrganizationId || !person.IsActive || person.ArchivedAt is not null)
            return false;
        var now = clock.GetUtcNow();
        var supervisors = await db.WorkstreamSupervisionAssignments.Where(x => x.OrganizationId == project.OrganizationId &&
            x.WorkstreamId == project.Id && x.RoleKey == supervisorRole && x.StartsAt <= now &&
            (x.EndsAt == null || x.EndsAt > now)).Select(x => x.SupervisorOrganizationUserId).ToListAsync(ct);
        var candidates = await db.CoreOrganizationUsers.Where(x => x.OrganizationId == project.OrganizationId &&
            supervisors.Contains(x.Id) && x.IsActive && x.ArchivedAt == null).ToListAsync(ct);
        var validSupervisor = false;
        foreach (var candidate in candidates)
            validSupervisor |= await HasRoleAsync(candidate, supervisorRole, ct);
        if (!validSupervisor) return false;
        return await (from assignment in db.WorkstreamTeamAssignments
                      join membership in db.TeamMemberships on assignment.TeamId equals membership.TeamId
                      join team in db.OrganizationTeams on assignment.TeamId equals team.Id
                      where assignment.OrganizationId == project.OrganizationId && assignment.WorkstreamId == project.Id &&
                            assignment.StartsAt <= now && (assignment.EndsAt == null || assignment.EndsAt > now) &&
                            team.ArchivedAt == null && membership.OrganizationId == project.OrganizationId &&
                            membership.OrganizationUserId == person.Id && membership.JoinedAt <= now && membership.EndedAt == null
                      select membership.Id).AnyAsync(ct);
    }
}
