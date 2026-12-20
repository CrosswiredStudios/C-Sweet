using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Contracts.Plugins;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Agents;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class HiringServiceTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("realtyleads.inheritance.search.v1")]
    [InlineData("realtyleads.inheritance.lookup.v1")]
    public async Task RemoteMcp_ProviderGrantWithoutItsBindingRequiresOwnerReviewOnReplay(string key)
    {
        // A retained installation grant alone cannot establish the reviewed provider binding.
        await using var db = CreateDb();
        var f = await AutonomyFixtureAsync(db, AgentCatalogSource.Installed, requireConfiguration: false);
        var candidate = await db.AgentInstallations.Include(x => x.Grant).SingleAsync(x => x.Id != f.Installation);
        candidate.Grant!.RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { key });
        await db.SaveChangesAsync();
        await f.Service.UpdatePolicyAsync(f.Organization, f.Installation, f.Application,
            new(HiringSelectionMode.Automatic, AutomaticHiringLevel.HighRisk), 0, "Owner risk limit");
        var plan = await AutonomyPlanAsync(db, f.Organization, f.Installation, f.Owner);
        var delivery = Guid.NewGuid();
        var payload = JsonSerializer.SerializeToElement(new { recommendationId = plan.Id });
        for (var attempt = 0; attempt < 2; attempt++)
        {
            db.ChangeTracker.Clear();
            var agent = new DelegatingHireAgent();
            var host = new AgentTestHost(agent, new AgentTestRuntime()
                .RegisterCapability<SubmitDelegatedHireRequest, DelegatedHireResponse>(HiringAutonomyCapabilities.Submit,
                    (request, ct) => f.Service.SubmitDelegatedAsync(f.Organization, f.Installation, request.RecommendationId, ct)),
                businessId: f.Organization.ToString("D"), installationId: f.Installation.ToString("D"));
            Assert.True((await host.DeliverEventAsync("test.hiring.recommendation-ready", payload, delivery)).Succeeded);
            Assert.Equal("NeedsReview", agent.Result?.Status);
        }

        var card = Assert.Single(await f.Service.ListRecommendationsAsync(f.Organization));
        Assert.False(card.AutomaticHiringEnabled);
        Assert.Contains("Owner review required", card.SelectionRationale);
        Assert.Empty(await db.HiringRecommendationFulfillments.ToListAsync());
        Assert.Empty(await db.StaffingActionProposals.ToListAsync());
    }

    [Fact]
    public void RemoteMcp_ConsumerAccessFollowsGrantedManifestDependencies()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "realtyleads-agent.json");
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(path), JsonSerializerOptions.Web)!;
        var expected = new AgentAccessAssessment(AgentAccessRisk.Unclassified, "Provider-bound access");
        Assert.Equal(expected, AgentAccessPolicy.Requested(manifest));
        Assert.Equal(AgentAccessRisk.Minimal, AgentAccessPolicy.Assess(manifest, [], [], []).Risk);

        // Even an otherwise known platform key needs review when bound to an external provider.
        var other = new PluginManifest { Requires = [new() { Name = "work.item.read", Dependency = "example" }] };
        Assert.Equal(expected, AgentAccessPolicy.Requested(other));
        Assert.Equal(AgentAccessRisk.Minimal, AgentAccessPolicy.Capability("work.item.read"));
    }
}
