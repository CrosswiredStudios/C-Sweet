using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using C = CSweet.Contracts.Core;

namespace CSweet.UnitTests;

public sealed partial class HiringServiceTests
{
    private sealed class StaffingReader : CSweetAgentBase
    {
        public override string AgentId => "com.example.staffing-reader";
        public override string Version => "1.0.0";
        public ResourceChangeReadResponse? Read { get; private set; }
        public HiringRecommendationResponse? Saved { get; private set; }
        public override async Task HandleEventAsync(AgentEventEnvelope envelope, AgentRuntimeContext context, CancellationToken ct)
        {
            if (envelope.Payload.TryGetProperty("project", out var project))
                Saved = await context.Platform.UpsertHiringRecommendationAsync(new("game-engineer", "Build the first playable slice",
                    project.GetGuid(), [], null, "renewed-recommendation"), ct);
            else Read = await context.Platform.ReadResourceChangesAsync(new(Statuses: ["Approved"]), ct);
        }
    }

    private static T Wire<T>(object value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    private static async Task<StaffingReader> StaffingCallback(CSweetDbContext db, Guid org, Guid installation, Guid delivery, Guid? project = null)
    {
        var agent = new StaffingReader();
        var hiring = StaffingHiring(db);
        var resource = new ResourceChangeService(db, new TestAuditEventWriter());
        var host = new AgentTestHost(agent, new AgentTestRuntime()
            .RegisterCapability<ResourceChangeReadRequest, ResourceChangeReadResponse>(PlatformCapabilities.ResourceChangeRead,
                async (request, ct) => Wire<ResourceChangeReadResponse>(await resource.ReadForInstallationAsync(org, installation, Wire<C.ResourceChangeReadRequest>(request), ct)))
            .RegisterCapability<UpsertHiringRecommendationRequest, HiringRecommendationResponse>(PlatformCapabilities.HiringRecommendationUpsert,
                async (request, ct) => Wire<HiringRecommendationResponse>(await hiring.UpsertRecommendationAsync(org, installation, Wire<C.UpsertHiringRecommendationRequest>(request), ct))),
            businessId: org.ToString("D"), installationId: installation.ToString("D"));
        var result = await host.DeliverEventAsync("test.staffing.review", project.HasValue ?
            JsonSerializer.SerializeToElement(new { project }) : JsonSerializer.SerializeToElement(new { }), delivery);
        Assert.True(result.Succeeded, result.ToString());
        return agent;
    }

    private static HiringService StaffingHiring(CSweetDbContext db) => new(db, new RecordingOrganizationUserService(db),
        new TestAuditEventWriter(), teams: new TeamService(db, new TestAuditEventWriter(), TimeProvider.System));

    private static async Task<(Guid Org, Guid Application, Guid Chief, Guid Author, Guid Project, Guid Team, Guid Request, Guid Employee)>
        StaffingSetup(CSweetDbContext db, bool available)
    {
        var f = await AutonomyFixtureAsync(db);
        var author = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = f.Organization, AgentInstallationId = Guid.NewGuid(),
            EmployeeType = EmployeeType.Agent, DisplayName = "Producer", ReportsToOrganizationUserId = f.Owner };
        var team = new OrganizationTeam { Id = Guid.NewGuid(), OrganizationId = f.Organization, Name = "Delivery", LeadOrganizationUserId = author.Id };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = f.Organization, Name = "Demo", Status = WorkstreamStatus.Active,
            AccountableManagerOrganizationUserId = author.Id };
        ResourceChangeRequestRecord Plan() => new()
        {
            Id = Guid.NewGuid(), OrganizationId = f.Organization, TeamId = team.Id, WorkstreamId = project.Id,
            RequesterOrganizationUserId = author.Id, ManagerOrganizationUserId = f.Owner, RequesterInstallationId = author.AgentInstallationId.Value,
            Status = ResourceChangeRequestStatus.Approved, ProductGoal = "Deliver the game", Roles = [
                new() { Id = Guid.NewGuid(), RoleKey = "game-engineer", Title = "Game Engineer", Purpose = "Implement the slice",
                    Headcount = 1, TeamId = team.Id, RequiredCapabilitiesJson = """["work.execution.run"]""" }]
        };
        var previous = Plan();
        previous.Status = ResourceChangeRequestStatus.Superseded;
        var approved = Plan();
        approved.SupersedesRequestId = previous.Id;
        approved.CorrectionId = Guid.NewGuid();
        var stopped = new WorkforcePlan { Id = Guid.NewGuid(), OrganizationId = f.Organization, RequestingInstallationId = f.Installation,
            TeamId = team.Id, RoleKey = "game-engineer", SourceResourceChangeRequestId = previous.Id, Status = ProposalStatus.Cancelled };
        db.AddRange(author, team, project, previous, approved, stopped,
            new TeamMembership { Id = Guid.NewGuid(), OrganizationId = f.Organization, TeamId = team.Id, OrganizationUserId = author.Id },
            new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = f.Organization, TeamId = team.Id, WorkstreamId = project.Id },
            new StaffingCorrection { Id = approved.CorrectionId.Value, OrganizationId = f.Organization, SourceRequestId = previous.Id,
                ReplacementRequestId = approved.Id, RoleKey = stopped.RoleKey, RecommendationId = stopped.Id, Status = "Completed" });
        var employee = Guid.NewGuid();
        if (available)
        {
            var installation = new AgentInstallation { Id = Guid.NewGuid(), BusinessId = f.Organization.ToString("D"), IsEnabled = true,
                PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(), ManifestJson = """{"rolePolicy":{"declaredRoleKeys":["game-engineer"]}}""" },
                Grant = new AgentInstallationGrant { Id = Guid.NewGuid(), ProvidedCapabilitiesJson = """["work.execution.run"]""" },
                Schedule = new AgentSchedule { Id = Guid.NewGuid(), IsEnabled = true } };
            db.AddRange(installation, new OrganizationUser { Id = employee, OrganizationId = f.Organization,
                EmployeeType = EmployeeType.Agent, AgentInstallationId = installation.Id, DisplayName = "Available engineer" });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (f.Organization, f.Application, f.Installation, author.AgentInstallationId.Value, project.Id, team.Id, approved.Id, employee);
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Corrected_project_recommendation_retains_the_approved_slot_on_replay()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new CSweetDbContext(options);
        var f = await StaffingSetup(db, false);
        var delivery = Guid.NewGuid();
        var first = (await StaffingCallback(db, f.Org, f.Chief, delivery, f.Project)).Saved!;
        Assert.Equal(f.Team, first.TeamId);
        Assert.Equal(f.Request, first.SourceResourceChangeRequestId);
        Assert.Equal("game-engineer", first.RoleKey);
        await using var restarted = new CSweetDbContext(options);
        Assert.Equal(first.Id, (await StaffingCallback(restarted, f.Org, f.Chief, delivery, f.Project)).Saved!.Id);
        var same = await StaffingHiring(restarted).UpsertRecommendationAsync(f.Org, f.Chief,
            new("Game Engineer", "Deliver", null, [], null, "alternate-key") { RoleKey = first.RoleKey, SourceResourceChangeRequestId = f.Request });
        Assert.Equal(first.Id, same.Id);
        Assert.Single(await restarted.WorkforcePlans.Where(x => x.Status == ProposalStatus.Pending).ToListAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => StaffingHiring(restarted).UpsertRecommendationAsync(f.Org, f.Chief,
            new("Other", "Other", null, [], null, "renewed-recommendation") { TeamId = Guid.NewGuid() }));
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Staffing_read_surfaces_unassigned_employee_until_reviewed_once(bool approve)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new CSweetDbContext(options);
        var f = await StaffingSetup(db, true);
        var delivery = Guid.NewGuid();
        var read = (await StaffingCallback(db, f.Org, f.Author, delivery)).Read!;
        Assert.Contains(Assert.Single(read.Requests).Evidence, x => x.Kind == "available-employee" && x.Summary.Contains("Available engineer"));
        var hiring = StaffingHiring(db);
        var match = Assert.Single(await hiring.ListStaffingMatchesAsync(f.Org, f.Application, default));
        Assert.Equal(f.Employee, match.EmployeeId);
        Assert.Empty(await db.TeamMemberships.Where(x => x.OrganizationUserId == f.Employee).ToListAsync());
        var choice = new C.DecideStaffingMatch(match.RequestId, match.RoleId, match.TeamId, match.TeamRevision, match.ProjectId,
            match.EmployeeId, match.InstallationId, approve);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => hiring.DecideMatchAsync(f.Org, Guid.NewGuid(), choice, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => hiring.DecideMatchAsync(f.Org, f.Application, choice with { TeamRevision = 99 }, default));
        await hiring.DecideMatchAsync(f.Org, f.Application, choice, default);
        await using var restarted = new CSweetDbContext(options);
        await StaffingHiring(restarted).DecideMatchAsync(f.Org, f.Application, choice, default);
        var replay = (await StaffingCallback(restarted, f.Org, f.Author, delivery)).Read!;
        Assert.DoesNotContain(Assert.Single(replay.Requests).Evidence, x => x.Kind == "available-employee");
        Assert.Empty(await StaffingHiring(restarted).ListStaffingMatchesAsync(f.Org, f.Application, default));
        Assert.Single(await restarted.BusinessSuggestions.Where(x => x.Kind == "StaffingMatch").ToListAsync());
        Assert.Equal(approve ? 1 : 0, await restarted.TeamMemberships.CountAsync(x => x.OrganizationUserId == f.Employee && x.TeamId == f.Team));
        Assert.Equal(approve ? 1 : 0, await restarted.ProjectParticipants.CountAsync(x => x.OrganizationUserId == f.Employee && x.WorkstreamId == f.Project));
        Assert.Equal(approve ? 1 : 0, await restarted.HiringRecommendationFulfillments.CountAsync(x => x.ResultOrganizationUserId == f.Employee));
        Assert.Equal(approve ? 1 : 0, await restarted.AgentPlatformEventOutbox.CountAsync(x =>
            x.TargetInstallationId == f.Author && x.EventType == C.WorkforceEvents.Changed));
        Assert.Empty(await restarted.AgentHireOperations.ToListAsync());
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Existing_employee_approval_retires_the_competing_hire_and_its_retry_on_replay()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new CSweetDbContext(options);
        var f = await StaffingSetup(db, true);
        var delivery = Guid.NewGuid();
        var pending = (await StaffingCallback(db, f.Org, f.Chief, delivery, f.Project)).Saved!;
        var owner = await db.CoreOrganizationUsers.SingleAsync(x => x.ApplicationUserId == f.Application);
        var review = new StaffingActionProposal { Id = Guid.NewGuid(), OrganizationId = f.Org,
            WorkforcePlanId = pending.Id, Status = ProposalStatus.Pending };
        var failed = new AgentHireOperation { Id = Guid.NewGuid(), WorkflowId = review.Id, OrganizationId = f.Org,
            InitiatedByOrganizationUserId = owner.Id, Status = AgentHireOperationStatus.Failed };
        db.AddRange(review, failed);
        await db.SaveChangesAsync();
        var hiring = StaffingHiring(db);
        var m = Assert.Single(await hiring.ListStaffingMatchesAsync(f.Org, f.Application, default));
        var decision = new C.DecideStaffingMatch(m.RequestId, m.RoleId, m.TeamId, m.TeamRevision, m.ProjectId,
            m.EmployeeId, m.InstallationId, true);
        await hiring.DecideMatchAsync(f.Org, f.Application, decision, default);
        await using var restarted = new CSweetDbContext(options);
        await StaffingHiring(restarted).DecideMatchAsync(f.Org, f.Application, decision, default);
        var replay = (await StaffingCallback(restarted, f.Org, f.Chief, delivery, f.Project)).Saved!;
        Assert.Equal(pending.Id, replay.Id);
        Assert.Equal(0, replay.RemainingHeadcount);
        Assert.Equal(ProposalStatus.Cancelled, (await restarted.StaffingActionProposals.SingleAsync()).Status);
        Assert.NotNull((await restarted.AgentHireOperations.SingleAsync()).DismissedAt);
        Assert.Empty(await StaffingHiring(restarted).ListForUserAsync(f.Application));
        Assert.Single(await restarted.ApplicationRealtimeOutbox.Where(x =>
            x.EventType == CSweet.Contracts.Realtime.AppRealtimeEvents.AgentHireOperationChanged &&
            x.RecipientOrganizationUserId == owner.Id).ToListAsync());
        Assert.Equal(f.Employee, (await restarted.HiringRecommendationFulfillments.SingleAsync()).ResultOrganizationUserId);
    }

    [Fact]
    public async Task Cancelling_interrupted_marketplace_review_invalidates_other_tabs_once()
    {
        await using var db = CreateDb();
        var f = await AutonomyFixtureAsync(db, requireConfiguration: false);
        var preview = await f.Service.PreviewMarketplaceHireAsync(f.Organization, f.Application,
            new("catalog:product-manager", "Product Manager", "New hire", f.Owner, "preview"));
        db.AgentHireOperations.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Organization,
            WorkflowId = preview.WorkflowId, InitiatedByOrganizationUserId = f.Owner,
            Status = AgentHireOperationStatus.AwaitingConfirmation });
        await db.SaveChangesAsync();
        await f.Service.CancelMarketplacePreviewAsync(f.Organization, preview.WorkflowId, f.Application);
        await f.Service.CancelMarketplacePreviewAsync(f.Organization, preview.WorkflowId, f.Application);
        Assert.Empty(await f.Service.ListForUserAsync(f.Application));
        Assert.Single(await db.ApplicationRealtimeOutbox.Where(x =>
            x.EventType == CSweet.Contracts.Realtime.AppRealtimeEvents.AgentHireOperationChanged &&
            x.RecipientOrganizationUserId == f.Owner).ToListAsync());
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("revoked")]
    [InlineData("mismatch")]
    [InlineData("removed")]
    [InlineData("staffed")]
    [InlineData("superseded")]
    public async Task Staffing_decision_rechecks_the_specific_approved_opening(string change)
    {
        await using var db = CreateDb();
        var f = await StaffingSetup(db, true);
        var hiring = StaffingHiring(db);
        var match = Assert.Single(await hiring.ListStaffingMatchesAsync(f.Org, f.Application, default));
        var installation = await db.AgentInstallations.Include(x => x.Grant).Include(x => x.PackageVersion)
            .SingleAsync(x => x.Id == match.InstallationId);
        switch (change)
        {
            case "disabled": installation.IsEnabled = false; break;
            case "revoked": installation.Grant!.ProvidedCapabilitiesJson = "[]"; break;
            case "mismatch": installation.PackageVersion!.ManifestJson = """{"rolePolicy":{"declaredRoleKeys":["another-role"]}}"""; break;
            case "removed": db.TeamMemberships.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org,
                TeamId = f.Team, OrganizationUserId = f.Employee, EndedAt = DateTimeOffset.UtcNow }); break;
            case "staffed": db.WorkforcePlans.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org,
                TeamId = f.Team, RoleKey = match.RoleKey, SourceResourceChangeRequestId = f.Request, Headcount = 1,
                FulfilledHeadcount = 1, Status = ProposalStatus.Approved }); break;
            case "superseded": (await db.ResourceChangeRequests.SingleAsync(x => x.Id == f.Request)).Status = ResourceChangeRequestStatus.Superseded; break;
        }
        await db.SaveChangesAsync();
        Assert.Empty(await hiring.ListStaffingMatchesAsync(f.Org, f.Application, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => hiring.DecideMatchAsync(f.Org, f.Application,
            new(match.RequestId, match.RoleId, match.TeamId, match.TeamRevision, match.ProjectId, match.EmployeeId, match.InstallationId, true), default));
        Assert.Empty(await db.HiringRecommendationFulfillments.ToListAsync());
    }
}
