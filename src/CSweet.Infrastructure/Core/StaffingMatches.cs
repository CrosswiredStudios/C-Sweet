using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Core;

// The request is the agent's durable expression of need. A match is a current-state
// projection, never an additional roster member or authorization to dispatch work.
internal sealed class StaffingMatches(CSweetDbContext db, Guid org)
{
    internal const string Kind = "StaffingMatch";
    internal static string Key(Guid role, Guid employee) => $"placement:{role:N}:{employee:N}";

    internal async Task<IReadOnlyList<StaffingMatch>> ReadAsync(OrganizationUser? viewer,
        Guid[]? sources, CancellationToken ct)
    {
        var requests = db.ResourceChangeRequests.AsNoTracking().Where(r => r.OrganizationId == org &&
            r.Status == ResourceChangeRequestStatus.Approved && r.TeamId != null &&
            db.TeamMemberships.Any(m => m.OrganizationId == org && m.TeamId == r.TeamId &&
                m.OrganizationUserId == r.RequesterOrganizationUserId && m.EndedAt == null));
        if (sources != null) requests = requests.Where(r => sources.Contains(r.Id));
        if (viewer != null && viewer.PermissionLevel != OrganizationPermissionLevel.Owner)
        {
            var id = viewer.Id;
            var agentRead = viewer.EmployeeType == EmployeeType.Agent;
            requests = requests.Where(r => r.ManagerOrganizationUserId == id ||
                agentRead && r.RequesterOrganizationUserId == id);
        }
        var positions = await (from r in requests
            join team in db.OrganizationTeams on r.TeamId equals team.Id
            join author in db.CoreOrganizationUsers on r.RequesterOrganizationUserId equals author.Id
            where team.OrganizationId == org && team.ArchivedAt == null && author.OrganizationId == org &&
                author.IsActive && author.ArchivedAt == null && author.AgentInstallationId == r.RequesterInstallationId
            from role in r.Roles
            where role.TeamId == team.Id && role.IsDesired && role.Headcount > 0 && !role.HumanRequired &&
                !db.StaffingCorrections.Any(c => c.OrganizationId == org && c.SourceRequestId == r.Id &&
                    c.RoleKey == role.RoleKey && c.Status == "Pending")
            orderby r.CreatedAt descending, role.Priority, role.Id
            select new { Request = r.Id, Role = role, Team = team, Author = author, r.WorkstreamId })
            .Take(200).ToListAsync(ct);
        if (positions.Count == 0) return [];
        var available = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(u => u.OrganizationId == org && u.EmployeeType == EmployeeType.Agent && u.IsActive &&
                u.ArchivedAt == null && u.AgentInstallationId.HasValue &&
                !db.AgentWorkItems.Any(w => w.AgentInstallationId == u.AgentInstallationId &&
                    w.Kind == AgentWorkKind.Capability && (w.Status == AgentWorkStatus.Leased || w.Status == AgentWorkStatus.Pending)) &&
                !db.TeamMemberships.Any(m => m.OrganizationUserId == u.Id) &&
                !db.LeadershipAssignments.Any(a => a.OrganizationUserId == u.Id && a.EndsAt == null) &&
                !db.ProjectParticipants.Any(p => p.OrganizationUserId == u.Id && p.RemovedAt == null &&
                    db.Workstreams.Any(w => w.Id == p.WorkstreamId && w.Status != WorkstreamStatus.Completed &&
                        w.Status != WorkstreamStatus.Cancelled)) &&
                !db.CoreWorkTasks.Any(w => w.OrganizationId == org && w.BoardId != null &&
                    (w.AssignedEmployeeId == u.Id || w.AssignedAgentInstallationId == u.AgentInstallationId) &&
                    w.Status != WorkTaskStatus.Cancelled && w.Status != WorkTaskStatus.Completed) &&
                !db.WorkItemStageAssignments.Any(a => a.AgentInstallationId == u.AgentInstallationId &&
                    a.WorkItem != null && a.WorkItem.Status != WorkTaskStatus.Cancelled && a.WorkItem.Status != WorkTaskStatus.Completed))
            .OrderBy(u => u.CreatedAt).ThenBy(u => u.Id).Take(100).ToListAsync(ct);
        if (available.Count == 0) return [];
        var teamIds = positions.Select(x => x.Team.Id).Distinct().ToArray();
        var members = await db.TeamMemberships.AsNoTracking().Where(m => m.OrganizationId == org &&
            teamIds.Contains(m.TeamId) && m.EndedAt == null && m.OrganizationUser!.IsActive)
            .Select(m => new { m.TeamId, m.OrganizationUser!.AgentInstallationId }).ToListAsync(ct);
        var ids = members.Select(m => m.AgentInstallationId).Concat(available.Select(u => u.AgentInstallationId))
            .OfType<Guid>().Distinct().ToArray();
        var business = org.ToString("D");
        var installations = await db.AgentInstallations.AsNoTracking().Where(i => ids.Contains(i.Id) &&
            i.BusinessId == business && i.Scope == PluginInstallationScope.Organization && i.RevisionStatus == PluginRevisionStatus.Active && i.IsEnabled &&
            i.SetupState == PluginSetupState.Ready && i.Schedule != null && i.Schedule.IsEnabled && i.Grant != null)
            .Select(i => new { i.Id, i.PackageVersion!.ManifestJson, i.Grant!.ProvidedCapabilitiesJson,
                i.Grant.RequiredCapabilitiesJson }).ToListAsync(ct);
        var profiles = installations.ToDictionary(i => i.Id,
            i => Profile.Read(i.ManifestJson, i.ProvidedCapabilitiesJson, i.RequiredCapabilitiesJson));
        var projects = await (from a in db.WorkstreamTeamAssignments.AsNoTracking()
            join w in db.Workstreams on a.WorkstreamId equals w.Id
            where a.OrganizationId == org && w.OrganizationId == org && teamIds.Contains(a.TeamId) && a.EndsAt == null &&
                (w.Status == WorkstreamStatus.Approved || w.Status == WorkstreamStatus.Active)
            select new { a.TeamId, w.Id, w.Name }).ToListAsync(ct);
        var candidatesIds = available.Select(u => u.Id).ToArray();
        var removed = await db.ProjectParticipants.AsNoTracking().Where(p => p.OrganizationId == org && p.RemovedAt != null && candidatesIds.Contains(p.OrganizationUserId))
            .Select(p => new { p.OrganizationUserId, p.WorkstreamId }).ToListAsync(ct);
        var decisions = (await db.BusinessSuggestions.AsNoTracking().Where(s => s.OrganizationId == org && s.Kind == Kind)
            .Select(s => s.Key).ToListAsync(ct)).ToHashSet();
        var lineage = new ApprovedStaffingLineage(db, org);
        var result = new List<StaffingMatch>();
        foreach (var p in positions)
        {
            if (viewer is not null && viewer.PermissionLevel != OrganizationPermissionLevel.Owner &&
                viewer.Id != p.Author.ReportsToOrganizationUserId && viewer.Id != p.Author.Id) continue;
            var linked = projects.Where(x => x.TeamId == p.Team.Id).ToList();
            var project = linked.Count == 1 ? linked[0] : null;
            if (linked.Count > 1 || p.WorkstreamId.HasValue && p.WorkstreamId != project?.Id) continue;
            var role = p.Role;
            bool Fits(Guid? id) => id is Guid key && profiles.GetValueOrDefault(key)?.Matches(role) == true;
            if (members.Count(m => m.TeamId == p.Team.Id && Fits(m.AgentInstallationId)) >= role.Headcount) continue;
            var candidates = available.Where(u => Fits(u.AgentInstallationId) && !decisions.Contains(Key(role.Id, u.Id)) &&
                !removed.Any(r => r.WorkstreamId == project?.Id && r.OrganizationUserId == u.Id)).ToList();
            if (candidates.Count == 0 || await lineage.ResolveAsync(p.Request, role.RoleKey, ct) is null) continue;
            foreach (var u in candidates)
                result.Add(new(p.Request, role.Id, role.RoleKey, role.Title, p.Author.Id, p.Author.DisplayName,
                    p.Team.Id, p.Team.Name, p.Team.Revision, project?.Id, project?.Name, u.Id, u.DisplayName, u.AgentInstallationId!.Value));
        }
        return result;
    }

    private sealed record Profile(string[] Roles, HashSet<string> Capabilities)
    {
        public static Profile? Read(string? manifest, string provided, string required)
        {
            try
            {
                using var doc = JsonDocument.Parse(manifest ?? "{}");
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !doc.RootElement.TryGetProperty("rolePolicy", out var policy) || policy.ValueKind != JsonValueKind.Object ||
                    !policy.TryGetProperty("declaredRoleKeys", out var roles)) return null;
                return new(roles.Deserialize<string[]>() ?? [],
                    (JsonSerializer.Deserialize<string[]>(provided) ?? []).Concat(JsonSerializer.Deserialize<string[]>(required) ?? [])
                    .ToHashSet(StringComparer.Ordinal));
            }
            catch (JsonException) { return null; }
        }

        public bool Matches(ResourceChangeRoleRecord role)
        {
            if (!Roles.Contains(role.RoleKey, StringComparer.Ordinal)) return false;
            try { return JsonSerializer.Deserialize<string[]>(role.RequiredCapabilitiesJson) is { } required && required.All(Capabilities.Contains); }
            catch (JsonException) { return false; }
        }
    }
}
