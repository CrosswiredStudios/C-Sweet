using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CSweet.UnitTests;

public sealed partial class HiringServiceTests
{
    private static async Task<ResourceChangeRequestRecord> CarryRoleAsync(CSweetDbContext db, WorkforcePlan plan)
    {
        var source = await db.ResourceChangeRequests.Include(x => x.Roles)
            .SingleAsync(x => x.OrganizationId == plan.OrganizationId && x.Status == ResourceChangeRequestStatus.Approved);
        source.Status = ResourceChangeRequestStatus.Superseded;
        var role = source.Roles.Single();
        var next = new ResourceChangeRequestRecord
        {
            Id = Guid.NewGuid(), OrganizationId = plan.OrganizationId, SupersedesRequestId = source.Id,
            Status = ResourceChangeRequestStatus.Approved, ManagerOrganizationUserId = source.ManagerOrganizationUserId,
            DecidedAt = DateTimeOffset.UtcNow, Roles = [new ResourceChangeRoleRecord
            {
                Id = Guid.NewGuid(), RoleKey = role.RoleKey, Title = role.Title, Headcount = role.Headcount,
                ReportsToOrganizationUserId = role.ReportsToOrganizationUserId, ChangeKind = "Unchanged"
            }]
        };
        db.ResourceChangeRequests.Add(next);
        await db.SaveChangesAsync();
        return next;
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Carried_role_after_dependency_wait_hires_once_across_restart(bool manual)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var db = new CSweetDbContext(options);
        var preview = new RecoveringHiringPreview(new RecordingImportPreview(db, "https://github.com/example/product-manager"));
        var f = await AutonomyFixtureAsync(db, importPreviewOverride: preview);
        await f.Service.UpdatePolicyAsync(f.Organization, f.Installation, f.Application,
            new(HiringSelectionMode.Automatic, AutomaticHiringLevel.BroadDelegation), 0, "Hire automatically");
        var plan = await AutonomyPlanAsync(db, f.Organization, f.Installation, f.Owner);
        var sourceId = plan.SourceResourceChangeRequestId;
        var delivery = Guid.NewGuid();
        var payload = JsonSerializer.SerializeToElement(new { recommendationId = plan.Id });
        async Task<string?> Deliver(HiringService service)
        {
            var agent = new DelegatingHireAgent();
            var host = new AgentTestHost(agent, new AgentTestRuntime()
                .RegisterCapability<SubmitDelegatedHireRequest, DelegatedHireResponse>(HiringAutonomyCapabilities.Submit,
                    (request, ct) => service.SubmitDelegatedAsync(f.Organization, f.Installation, request.RecommendationId, ct)),
                businessId: f.Organization.ToString("D"), installationId: f.Installation.ToString("D"));
            Assert.True((await host.DeliverEventAsync("test.hiring.recommendation-ready", payload, delivery)).Succeeded);
            return agent.Result?.Status;
        }
        Assert.Equal("Queued", await Deliver(f.Service));
        await CarryRoleAsync(db, plan);
        await CarryRoleAsync(db, plan);
        preview.Fail = false;
        if (manual)
        {
            await f.Service.ChooseRoleManuallyAsync(f.Organization, plan.Id, f.Application);
            Assert.Equal("NeedsReview", await Deliver(f.Service));
            var review = await f.Service.PreviewMarketplaceHireAsync(f.Organization, f.Application,
                new("catalog:product-manager", plan.Title, "Selected hire", f.Owner, "owner-preview") { RecommendationId = plan.Id });
            Assert.Equal(f.Owner, review.ReportsToOrganizationUserId);
            Assert.Equal("Succeeded", (await f.Service.StartAsync(f.Organization, review.WorkflowId, f.Application, new("confirm")))!.Status);
        }
        else
        {
            var row = await db.PluginOperationalStates.SingleAsync(x => x.Kind == DependencyWaits.Kind);
            await DependencyWaits.SaveAsync(db, f.Organization, f.Installation, DependencyWaits.Read(row) with
                { RetryAt = DateTimeOffset.UtcNow.AddSeconds(-1) }, DateTimeOffset.UtcNow, default);
            await db.SaveChangesAsync();
            Assert.True(await f.Service.RecoverNextHiringDependencyAsync());
        }
        var accepted = await db.HiringRecommendationFulfillments.SingleAsync();
        Assert.Equal(plan.Id, accepted.WorkforcePlanId);
        await using var restarted = new CSweetDbContext(options);
        var service = new HiringService(restarted, new RecordingOrganizationUserService(restarted), new TestAuditEventWriter());
        Assert.Equal("Succeeded", await Deliver(service));
        Assert.False(await service.RecoverNextHiringDependencyAsync());
        Assert.Equal(accepted.Id, (await restarted.HiringRecommendationFulfillments.SingleAsync()).Id);
        Assert.Equal(sourceId, (await restarted.WorkforcePlans.SingleAsync()).SourceResourceChangeRequestId);
        Assert.Equal(plan.Id, (await restarted.StaffingActionProposals.SingleAsync()).WorkforcePlanId);
        Assert.Single(await restarted.AgentHireOperations.ToListAsync());
    }

    [Fact]
    public async Task Newer_automatic_policy_cannot_authorize_an_older_manual_position()
    {
        await using var db = CreateDb();
        var f = await AutonomyFixtureAsync(db, requireConfiguration: false);
        var plan = await AutonomyPlanAsync(db, f.Organization, f.Installation, f.Owner);
        (await db.ResourceChangeRequests.SingleAsync()).DecidedAt = DateTimeOffset.UtcNow.AddHours(-1);
        await db.SaveChangesAsync();
        await f.Service.UpdatePolicyAsync(f.Organization, f.Installation, f.Application,
            new(HiringSelectionMode.Automatic, AutomaticHiringLevel.BroadDelegation), 0, "Hire automatically");
        await CarryRoleAsync(db, plan);
        Assert.Equal("NeedsReview", (await f.Service.SubmitDelegatedAsync(f.Organization, f.Installation, plan.Id)).Status);
        Assert.False(Assert.Single(await f.Service.ListRecommendationsAsync(f.Organization)).AutomaticHiringEnabled);
        Assert.Empty(await db.StaffingActionProposals.ToListAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Marketplace_rechecks_the_role_when_approval_changes_after_preview(bool changed)
    {
        await using var db = CreateDb();
        var f = await AutonomyFixtureAsync(db, requireConfiguration: false);
        var plan = await AutonomyPlanAsync(db, f.Organization, f.Installation, f.Owner);
        var review = await f.Service.PreviewMarketplaceHireAsync(f.Organization, f.Application,
            new("catalog:product-manager", plan.Title, "Selected hire", f.Owner, "preview") { RecommendationId = plan.Id });
        var next = await CarryRoleAsync(db, plan);
        if (changed)
        {
            next.Roles.Single().RequiredCapabilitiesJson = """["new.requirement"]""";
            await db.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                f.Service.StartAsync(f.Organization, review.WorkflowId, f.Application, new("confirm")));
            Assert.Empty(await db.HiringRecommendationFulfillments.ToListAsync());
            return;
        }
        Assert.Equal("Succeeded", (await f.Service.StartAsync(f.Organization, review.WorkflowId, f.Application, new("confirm")))!.Status);
        Assert.Equal(plan.Id, (await db.HiringRecommendationFulfillments.SingleAsync()).WorkforcePlanId);
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("manager")]
    [InlineData("human")]
    [InlineData("filled")]
    [InlineData("scope")]
    public async Task Old_hiring_card_cannot_reuse_changed_or_filled_approval(string change)
    {
        await using var db = CreateDb();
        var f = await AutonomyFixtureAsync(db, requireConfiguration: false);
        var plan = await AutonomyPlanAsync(db, f.Organization, f.Installation, f.Owner);
        var next = await CarryRoleAsync(db, plan);
        var role = next.Roles.Single();
        switch (change)
        {
            case "removed": role.IsDesired = false; break;
            case "manager": role.ReportsToOrganizationUserId = Guid.NewGuid(); break;
            case "human": role.HumanRequired = true; break;
            case "scope": next.WorkstreamId = Guid.NewGuid(); break;
            case "filled":
                db.WorkforcePlans.Add(new WorkforcePlan { Id = Guid.NewGuid(), OrganizationId = f.Organization,
                    SourceResourceChangeRequestId = next.Id, RoleKey = plan.RoleKey, Headcount = 1,
                    FulfilledHeadcount = 1, Status = ProposalStatus.Approved });
                break;
        }
        await db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Service.PreviewMarketplaceHireAsync(f.Organization, f.Application,
                new("catalog:product-manager", plan.Title, "Selected hire", f.Owner, "owner-preview") { RecommendationId = plan.Id }));
        Assert.Contains("position changed or was filled", error.Message);
        Assert.Empty(await db.StaffingActionProposals.ToListAsync());
    }
}
