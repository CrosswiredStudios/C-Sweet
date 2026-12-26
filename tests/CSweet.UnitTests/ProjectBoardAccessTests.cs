using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.WorkManagement;
using DeliveryContracts = CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

/// <summary>
/// A Producer that manages a project but doesn't lead its team creates the project board directly. The board must
/// come with the manager's project delivery access, or every delivery read is denied and staffing never starts
/// (Prism Break, 2026-10-08).
/// </summary>
public sealed class ProjectBoardAccessTests
{
    private sealed record Seeded(CSweetDbContext Db, Guid Org, OrganizationTeam Team, Workstream Project, OrganizationUser Producer,
        OrganizationUser Developer)
    {
        public ProjectWorkPolicy Policy => new(Db, TimeProvider.System);
        public ProjectSetupService Setup => new(Db, TimeProvider.System, Policy);
        public WorkDeliveryService Delivery => new(Db, new ScopedActionAuthorizationService(Db), null!, TimeProvider.System);

        public async Task<WorkBoard> CreateBoardAsync()
        {
            var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = Org, WorkstreamId = Project.Id, TeamId = Team.Id,
                ManagerOrganizationUserId = Producer.Id, Name = "Game", Key = "VGGAME" };
            Db.WorkBoards.Add(board);
            await Setup.ReconcileProjectBoardAccessAsync(board, default);
            await Db.SaveChangesAsync();
            return board;
        }

        public IEnumerable<string> Actions(OrganizationUser person, GrantScopeKind scope, Guid scopeId) =>
            Db.ScopedActionGrants.Where(x => x.SubjectId == person.AgentInstallationId && x.ScopeKind == scope && x.ScopeId == scopeId &&
                x.RevokedAt == null).Select(x => x.Action).ToList();
    }

    private static async Task<Seeded> SeedAsync()
    {
        var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid();
        OrganizationUser Agent(string name) => new() { Id = Guid.NewGuid(), OrganizationId = org, EmployeeType = EmployeeType.Agent,
            AgentInstallationId = Guid.NewGuid(), IsActive = true, DisplayName = name };
        var producer = Agent("Gabriel");
        var director = Agent("Naomi");
        var developer = Agent("Daniel");
        var team = new OrganizationTeam { Id = Guid.NewGuid(), OrganizationId = org, LeadOrganizationUserId = director.Id, Name = "Video Game Team", TeamKey = "video-game-team" };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = org, AccountableManagerOrganizationUserId = producer.Id,
            Name = "Prism Break", Outcome = "Ship it", Status = WorkstreamStatus.Approved };
        db.AddRange(producer, director, developer, team, project);
        db.WorkstreamTeamAssignments.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project.Id, TeamId = team.Id, StartsAt = DateTimeOffset.UtcNow });
        foreach (var person in new[] { producer, director, developer })
            db.TeamMemberships.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team.Id, OrganizationUserId = person.Id, SourceType = "HiringWorkflow" });
        // Hired before the board existed: the participation is recorded, the board grants come later.
        db.ProjectParticipants.Add(new() { OrganizationId = org, WorkstreamId = project.Id, OrganizationUserId = developer.Id,
            AddedByOrganizationUserId = producer.Id, JoinedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        return new(db, org, team, project, producer, developer);
    }

    [Fact]
    public async Task The_accountable_manager_who_creates_the_board_can_run_delivery_on_it()
    {
        var s = await SeedAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            s.Delivery.ReadAsync(s.Org, s.Producer.AgentInstallationId!.Value, new DeliveryContracts.ReadWorkDeliveryPlansRequest(s.Project.Id)));

        var board = await s.CreateBoardAsync();

        Assert.Contains(s.Db.ProjectParticipants, x => x.OrganizationUserId == s.Producer.Id && x.WorkstreamId == s.Project.Id && x.RemovedAt == null);
        Assert.Equal(DeliveryContracts.WorkDeliveryCapabilities.All.Order(), s.Actions(s.Producer, GrantScopeKind.Workstream, s.Project.Id).Order());
        Assert.Contains(WorkBoardActions.Configure, s.Actions(s.Producer, GrantScopeKind.Board, board.Id));
        Assert.Empty(await s.Delivery.ReadAsync(s.Org, s.Producer.AgentInstallationId!.Value, new DeliveryContracts.ReadWorkDeliveryPlansRequest(s.Project.Id)));
    }

    [Fact]
    public async Task Participants_enrolled_before_the_board_get_board_and_delivery_access_with_it()
    {
        var s = await SeedAsync();
        var board = await s.CreateBoardAsync();

        await s.Policy.RequireAsync(s.Org, s.Developer.Id, board.Id, default);
        Assert.Equal(new[] { DeliveryContracts.WorkDeliveryCapabilities.Evidence, DeliveryContracts.WorkDeliveryCapabilities.Read, DeliveryContracts.WorkDeliveryCapabilities.Review }.Order(),
            s.Actions(s.Developer, GrantScopeKind.Workstream, s.Project.Id).Order());
        Assert.DoesNotContain(WorkBoardActions.Configure, s.Actions(s.Developer, GrantScopeKind.Board, board.Id));
        Assert.Empty(await s.Delivery.ReadAsync(s.Org, s.Developer.AgentInstallationId!.Value, new DeliveryContracts.ReadWorkDeliveryPlansRequest(s.Project.Id)));
    }

    [Fact]
    public async Task Reconciling_again_adds_nothing_and_never_restores_a_revoked_grant()
    {
        var s = await SeedAsync();
        var board = await s.CreateBoardAsync();
        var grant = s.Db.ScopedActionGrants.Single(x => x.SubjectId == s.Developer.AgentInstallationId &&
            x.ScopeKind == GrantScopeKind.Workstream && x.Action == DeliveryContracts.WorkDeliveryCapabilities.Review);
        grant.RevokedAt = DateTimeOffset.UtcNow;
        await s.Db.SaveChangesAsync();
        var count = s.Db.ScopedActionGrants.Count();

        Assert.Empty(await s.Setup.ReconcileProjectBoardAccessAsync(board, default));
        await s.Db.SaveChangesAsync();

        Assert.Equal(count, s.Db.ScopedActionGrants.Count());
        Assert.Single(s.Db.ProjectParticipants, x => x.OrganizationUserId == s.Producer.Id);
        Assert.NotNull(s.Db.ScopedActionGrants.Single(x => x.Id == grant.Id).RevokedAt);
    }

    [Fact]
    public async Task A_manager_a_human_removed_from_the_project_stays_removed()
    {
        var s = await SeedAsync();
        s.Db.ProjectParticipants.Add(new() { OrganizationId = s.Org, WorkstreamId = s.Project.Id, OrganizationUserId = s.Producer.Id,
            AddedByOrganizationUserId = s.Producer.Id, JoinedAt = DateTimeOffset.UtcNow, RemovedAt = DateTimeOffset.UtcNow });
        await s.Db.SaveChangesAsync();

        await s.CreateBoardAsync();

        Assert.NotNull(s.Db.ProjectParticipants.Single(x => x.OrganizationUserId == s.Producer.Id).RemovedAt);
        Assert.Empty(s.Actions(s.Producer, GrantScopeKind.Workstream, s.Project.Id));
    }

    [Fact]
    public async Task A_manager_working_on_another_active_project_is_left_for_a_decision()
    {
        var s = await SeedAsync();
        var elsewhere = new Workstream { Id = Guid.NewGuid(), OrganizationId = s.Org, Name = "Other", Outcome = "Other", Status = WorkstreamStatus.Active };
        s.Db.Workstreams.Add(elsewhere);
        s.Db.ProjectParticipants.Add(new() { OrganizationId = s.Org, WorkstreamId = elsewhere.Id, OrganizationUserId = s.Producer.Id,
            AddedByOrganizationUserId = s.Producer.Id, JoinedAt = DateTimeOffset.UtcNow });
        await s.Db.SaveChangesAsync();

        await s.CreateBoardAsync();

        Assert.DoesNotContain(s.Db.ProjectParticipants, x => x.OrganizationUserId == s.Producer.Id && x.WorkstreamId == s.Project.Id);
        Assert.Empty(s.Actions(s.Producer, GrantScopeKind.Workstream, s.Project.Id));
    }

    [Theory]
    [InlineData(7, true, true, true)]
    [InlineData(7, true, true, false, "third-party.v1")]
    [InlineData(6, true, true, false)]
    [InlineData(7, false, true, false)]
    [InlineData(7, true, false, false)]
    public async Task Only_an_approved_shared_studio_authorizes_a_producer_on_multiple_games(
        int version, bool directorEnabled, bool member, bool expected, string profile = "video-game-production.v2")
    {
        var s = await SeedAsync();
        s.Project.ProfileKey = profile;
        s.Project.ProfileVersion = version;
        var director = s.Db.CoreOrganizationUsers.Single(x => x.Id == s.Team.LeadOrganizationUserId);
        s.Db.AgentInstallations.Add(new() { Id = director.AgentInstallationId!.Value,
            BusinessId = s.Org.ToString("D"), IsEnabled = directorEnabled,
            RevisionStatus = CSweet.Domain.Setup.PluginRevisionStatus.Active,
            PackageVersion = new() { Id = Guid.NewGuid(), ManifestJson = """{"rolePolicy":{"declaredRoleKeys":["game-director"]}}""" } });
        s.Db.WorkstreamSupervisionAssignments.Add(new() { Id = Guid.NewGuid(), OrganizationId = s.Org,
            WorkstreamId = s.Project.Id, SupervisorOrganizationUserId = director.Id, RoleKey = "game-director",
            StartsAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
        if (!member) s.Db.TeamMemberships.Single(x => x.OrganizationUserId == s.Producer.Id).EndedAt = DateTimeOffset.UtcNow;
        var other = new Workstream { Id = Guid.NewGuid(), OrganizationId = s.Org, Name = "Other game",
            Outcome = "Other", Status = WorkstreamStatus.Active };
        s.Db.Workstreams.Add(other);
        s.Db.ProjectParticipants.Add(new() { OrganizationId = s.Org, WorkstreamId = other.Id,
            OrganizationUserId = s.Producer.Id, AddedByOrganizationUserId = director.Id, JoinedAt = DateTimeOffset.UtcNow });
        await s.Db.SaveChangesAsync();
        await s.CreateBoardAsync();
        Assert.Equal(expected, s.Db.ProjectParticipants.Any(x => x.WorkstreamId == s.Project.Id && x.OrganizationUserId == s.Producer.Id));
        Assert.Equal(expected, s.Actions(s.Producer, GrantScopeKind.Workstream, s.Project.Id).Any());
    }

    [Theory]
    [InlineData("current", true)]
    [InlineData("revoked", true)]
    [InlineData("removed", false)]
    [InlineData("manual", false)]
    [InlineData("ended", false)]
    [InlineData("unapproved", false)]
    [InlineData("different-role", false)]
    [InlineData("no-supervisor", false)]
    [InlineData("other-team", false)]
    [InlineData("other-project", false)]
    [InlineData("old-profile", false)]
    public async Task Only_a_named_approved_shared_hire_joins_during_planning(string scope, bool enroll)
    {
        var s = await SeedAsync();
        var db = s.Db;
        s.Project.ProfileKey = "video-game-production.v2";
        s.Project.ProfileVersion = scope == "old-profile" ? 6 : 8;
        var board = await s.CreateBoardAsync();
        var supervisor = db.CoreOrganizationUsers.Single(x => x.Id == s.Team.LeadOrganizationUserId);
        var hire = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = s.Org, AgentInstallationId = Guid.NewGuid(),
            EmployeeType = EmployeeType.Agent, DisplayName = "Specialist", IsActive = true };
        db.CoreOrganizationUsers.Add(hire);
        db.TeamMemberships.Add(new() { Id = Guid.NewGuid(), OrganizationId = s.Org, TeamId = s.Team.Id,
            OrganizationUserId = hire.Id, SourceType = scope == "manual" ? "Manual" : "HiringWorkflow" });
        foreach (var (employee, role) in new[] { (supervisor, "game-director"), (hire, "creative-director") })
        {
            db.AgentInstallations.Add(new() { Id = employee.AgentInstallationId!.Value, BusinessId = s.Org.ToString("D"),
                IsEnabled = employee == hire || scope != "no-supervisor", RevisionStatus = CSweet.Domain.Setup.PluginRevisionStatus.Active,
                PackageVersion = new() { Id = Guid.NewGuid(), ManifestJson = System.Text.Json.JsonSerializer.Serialize(
                    new { rolePolicy = new { declaredRoleKeys = new[] { role } } }) } });
            db.WorkstreamSupervisionAssignments.Add(new() { Id = Guid.NewGuid(), OrganizationId = s.Org,
                WorkstreamId = s.Project.Id, SupervisorOrganizationUserId = employee.Id, RoleKey = role,
                StartsAt = DateTimeOffset.UtcNow.AddHours(-1),
                EndsAt = employee == hire && scope == "ended" ? DateTimeOffset.UtcNow.AddMinutes(-1) : null });
        }
        db.ResourceChangeRequests.Add(new() { Id = Guid.NewGuid(), OrganizationId = s.Org,
            TeamId = scope == "other-team" ? Guid.NewGuid() : s.Team.Id,
            WorkstreamId = scope == "other-project" ? Guid.NewGuid() : s.Project.Id,
            RequesterOrganizationUserId = s.Producer.Id, ManagerOrganizationUserId = supervisor.Id,
            Status = scope == "unapproved" ? ResourceChangeRequestStatus.RevisionRequested : ResourceChangeRequestStatus.Approved,
            Roles = [new() { Id = Guid.NewGuid(), IsDesired = true, Headcount = 1,
                RoleKey = scope == "different-role" ? "game-designer" : "creative-director" }] });
        if (scope == "removed") db.ProjectParticipants.Add(new() { OrganizationId = s.Org, WorkstreamId = s.Project.Id,
            OrganizationUserId = hire.Id, RemovedAt = DateTimeOffset.UtcNow });
        if (scope == "revoked") db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = s.Org,
            SubjectKind = GrantSubjectKind.AgentInstallation, SubjectId = hire.AgentInstallationId!.Value,
            ScopeKind = GrantScopeKind.Board, ScopeId = board.Id, Action = WorkBoardActions.Read, RevokedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        for (var pass = 0; pass < 2; pass++)
        {
            db.ChangeTracker.Clear();
            var added = await s.Setup.ReconcileProjectBoardAccessAsync(board, default);
            Assert.Equal(enroll && pass == 0, added.Any(x => x.Id == hire.Id));
            await db.SaveChangesAsync();
            Assert.Equal(enroll, await db.ProjectParticipants.AnyAsync(p => p.OrganizationUserId == hire.Id && p.RemovedAt == null));
            Assert.Equal(enroll ? 1 : 0, await db.AgentPlatformEventOutbox.CountAsync(o => o.TargetInstallationId == hire.AgentInstallationId));
            Assert.False(await db.ProjectParticipants.AnyAsync(p => p.OrganizationUserId == supervisor.Id));
        }
        if (scope == "revoked")
            Assert.NotNull((await db.ScopedActionGrants.SingleAsync(g => g.SubjectId == hire.AgentInstallationId &&
                g.ScopeId == board.Id && g.Action == WorkBoardActions.Read)).RevokedAt);
    }

    [Fact]
    public async Task A_board_for_an_inactive_project_or_no_project_changes_nothing()
    {
        var s = await SeedAsync();
        s.Project.Status = WorkstreamStatus.Completed;
        await s.Db.SaveChangesAsync();
        await s.CreateBoardAsync();
        var team = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = s.Org, TeamId = s.Team.Id, ManagerOrganizationUserId = s.Producer.Id, Name = "Team", Key = "TEAM" };
        Assert.Empty(await s.Setup.ReconcileProjectBoardAccessAsync(team, default));

        Assert.Single(s.Db.ProjectParticipants);
        Assert.Empty(s.Db.ScopedActionGrants);
    }
}
