using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CSweet.UnitTests;

public sealed partial class HiringServiceTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public async Task First_party_hire_imports_once_with_general_imports_disabled()
    {
        await using var db = CreateDb();
        db.AgentRuntimeGlobalSettings.Add(new() { Id = Guid.NewGuid(), EnableImportedAgents = false });
        var definitions = new RecordingDefinitionService();
        var fixture = await AutonomyFixtureAsync(db, definitions: definitions, requireConfiguration: false);
        await fixture.Service.UpdatePolicyAsync(fixture.Organization, fixture.Installation, fixture.Application,
            new HiringPolicySettings(HiringSelectionMode.Automatic, AutomaticHiringLevel.WithinLimits,
                Publishers: HiringPublisherPreference.FirstPartyOnly, MaximumHireCost: 0, MaximumTotalCost: 0,
                Currency: "USD", AllowedCapabilities: ["platform.llm.chat-stream.v1", "platform.business-profile.read.v1"],
                AllowedNetworkAccess: []), 0, "Allow first-party hires");
        var plan = await AutonomyPlanAsync(db, fixture.Organization, fixture.Installation, fixture.Owner);
        var deliveryId = Guid.NewGuid();
        var payload = JsonSerializer.SerializeToElement(new { recommendationId = plan.Id });
        for (var i = 0; i < 2; i++)
        {
            var agent = new DelegatingHireAgent();
            var host = new AgentTestHost(agent, new AgentTestRuntime()
                .RegisterCapability<SubmitDelegatedHireRequest, DelegatedHireResponse>(HiringAutonomyCapabilities.Submit,
                    (request, ct) => fixture.Service.SubmitDelegatedAsync(fixture.Organization, fixture.Installation, request.RecommendationId, ct)),
                businessId: fixture.Organization.ToString("D"), installationId: fixture.Installation.ToString("D"));
            Assert.True((await host.DeliverEventAsync("test.hiring.recommendation-ready", payload, deliveryId)).Succeeded);
            Assert.True(agent.Result?.Status == "Succeeded", agent.Result?.Message);
        }
        Assert.Equal(1, definitions.ImportCount);
        Assert.Equal(plan.Id, (await db.HiringRecommendationFulfillments.SingleAsync()).WorkforcePlanId);
        Assert.False((await db.AgentRuntimeGlobalSettings.SingleAsync()).EnableImportedAgents);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("legacy-interrupted")]
    [InlineData("failed-build")]
    [InlineData("revoked")]
    [InlineData("new-access")]
    public async Task Delegated_hire_recovers_on_ready_replacement_package_once(string scenario)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        await ExerciseReplacementRecoveryAsync(options, scenario);
    }

    [HiringAutonomyPostgresFact, Trait("Category", "AgentHarness")]
    public async Task Delegated_hire_recovers_on_ready_replacement_package_in_Postgres()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CSWEET_HIRING_TEST_POSTGRES"));
        Assert.Contains(connection.Host, new[] { "localhost", "127.0.0.1", "::1" });
        connection.Database = "hiring_package_test_" + Guid.NewGuid().ToString("N");
        connection.Pooling = false;
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using var setup = new CSweetDbContext(options);
        await setup.Database.EnsureCreatedAsync();
        try { await ExerciseReplacementRecoveryAsync(options, "legacy-interrupted"); }
        finally { await setup.Database.EnsureDeletedAsync(); }
    }

    private static async Task ExerciseReplacementRecoveryAsync(DbContextOptions<CSweetDbContext> options, string scenario)
    {
        await using var db = new CSweetDbContext(options);
        var definitions = new RecordingDefinitionService { IsAvailableForHire = false, BuildFailed = true };
        var fixture = await AutonomyFixtureAsync(db, definitions: definitions, requireConfiguration: false);
        var policy = new HiringPolicySettings(HiringSelectionMode.Automatic, AutomaticHiringLevel.WithinLimits,
            MaximumHireCost: 0, MaximumTotalCost: 0, Currency: "USD", AllowedCapabilities: [], AllowedNetworkAccess: []);
        await fixture.Service.UpdatePolicyAsync(fixture.Organization, fixture.Installation, fixture.Application, policy, 0, "Hire automatically");
        var plan = await AutonomyPlanAsync(db, fixture.Organization, fixture.Installation, fixture.Owner);
        var deliveryId = Guid.NewGuid();
        var payload = JsonSerializer.SerializeToElement(new { recommendationId = plan.Id });

        var source = new AgentPackageSource { Id = Guid.NewGuid(), RepositoryUrl = "https://github.com/example/product-manager" };
        var oldPackage = Package("6.15.40", AgentPackageVersionStatus.Failed, 'a');
        var nextPackage = Package("6.15.41", AgentPackageVersionStatus.Built, 'b');
        var definition = new AgentDefinition
        {
            Id = definitions.DefinitionId, AgentId = oldPackage.AgentId, PackageSource = source, PackageSourceId = source.Id,
            PackageVersion = oldPackage, PackageVersionId = oldPackage.Id, Status = AgentDefinitionStatus.BuildFailed,
            DefaultProvidedCapabilitiesJson = "[\"product.strategy\"]"
        };
        db.AddRange(source, oldPackage, nextPackage, definition);
        definitions.SeedExisting(oldPackage.Id);
        await db.SaveChangesAsync();

        AgentTestHost Host(HiringService service, DelegatingHireAgent agent) => new(agent,
            new AgentTestRuntime().RegisterCapability<SubmitDelegatedHireRequest, DelegatedHireResponse>(HiringAutonomyCapabilities.Submit,
                (request, ct) => service.SubmitDelegatedAsync(fixture.Organization, fixture.Installation, request.RecommendationId, ct)),
            businessId: fixture.Organization.ToString("D"), installationId: fixture.Installation.ToString("D"));

        var chief = new DelegatingHireAgent();
        Assert.True((await Host(fixture.Service, chief).DeliverEventAsync("test.hiring.recommendation-ready", payload, deliveryId)).Succeeded);
        Assert.Equal("NeedsReview", chief.Result?.Status);
        Assert.Contains("build did not complete", chief.Result?.Message);
        var prior = await db.StaffingActionProposals.SingleAsync();
        var priorOperation = await db.AgentHireOperations.SingleAsync();
        Assert.Equal(AgentHireOperationStatus.Failed, priorOperation.Status);
        if (scenario == "legacy-interrupted") priorOperation.Status = AgentHireOperationStatus.AwaitingConfirmation;
        var oldSnapshot = prior.PayloadJson;
        Assert.Equal(oldPackage.Id, ReviewedPackage(oldSnapshot));
        Assert.False(await fixture.Service.RecoverNextUpdatedHireAsync());

        if (scenario == "revoked")
            await fixture.Service.UpdatePolicyAsync(fixture.Organization, fixture.Installation, fixture.Application,
                new(HiringSelectionMode.RecommendCandidates), 1, "Owner review required");
        if (scenario == "new-access") definition.DefaultNetworkAccessJson = "[\"all-public\"]";
        definition.PackageVersion = nextPackage;
        definition.PackageVersionId = nextPackage.Id;
        definition.Status = AgentDefinitionStatus.Available;
        definition.IsAvailableForHire = true;
        definition.UpdatedAt = DateTimeOffset.UtcNow;
        definitions.CompleteBuild();
        definitions.SeedExisting(nextPackage.Id);
        await db.SaveChangesAsync();

        await using var resumed = new CSweetDbContext(options);
        var candidate = JsonSerializer.Deserialize<AvailableAgent>(plan.SelectedCatalogAgentJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var hires = new RecordingOrganizationUserService(resumed) { PersistSuccessfulCreate = true };
        var recovery = new HiringService(resumed, hires, new TestAuditEventWriter(), agentCatalog: new RecordingAgentCatalog(candidate),
            agentDefinitions: definitions);
        Assert.True(await recovery.RecoverNextUpdatedHireAsync());
        Assert.False(await recovery.RecoverNextUpdatedHireAsync());
        var restartedChief = new DelegatingHireAgent();
        Assert.True((await Host(recovery, restartedChief).DeliverEventAsync("test.hiring.recommendation-ready", payload, deliveryId)).Succeeded);
        var workflows = await resumed.StaffingActionProposals.OrderBy(x => x.CreatedAt).ToListAsync();
        Assert.Equal(oldSnapshot, workflows[0].PayloadJson);
        if (scenario is "revoked" or "new-access")
        {
            Assert.Equal(0, hires.CreateCount);
            Assert.Equal(0, (await resumed.WorkforcePlans.SingleAsync()).FulfilledHeadcount);
            Assert.DoesNotContain(workflows, x => x.Status == ProposalStatus.Approved);
            return;
        }
        var settled = await resumed.WorkforcePlans.SingleAsync();
        Assert.True(hires.CreateCount == 1, $"Expected one hire, observed {hires.CreateCount}. {settled.SelectionRationale} {restartedChief.Result?.Message}");
        Assert.Equal(1, settled.FulfilledHeadcount);
        Assert.Equal(2, workflows.Count);
        Assert.Equal(ProposalStatus.Cancelled, workflows[0].Status);
        Assert.Equal(ProposalStatus.Approved, workflows[1].Status);
        Assert.Equal(nextPackage.Id, ReviewedPackage(workflows[1].PayloadJson));
        var employee = await resumed.CoreOrganizationUsers.SingleAsync(x => x.Id == workflows[1].ResultOrganizationUserId);
        Assert.Equal(nextPackage.Id, (await resumed.AgentInstallations.SingleAsync(x => x.Id == employee.AgentInstallationId)).PackageVersionId);
        Assert.Single(await resumed.AgentHireOperations.Where(x => x.Status == AgentHireOperationStatus.Succeeded).ToListAsync());

        AgentPackageVersion Package(string version, AgentPackageVersionStatus status, char digest) => new()
        {
            Id = Guid.NewGuid(), PackageSource = source, PackageSourceId = source.Id, AgentId = "com.example.product-manager",
            AgentName = "Product Manager", PublisherId = "example", PublisherName = "C-Sweet", Version = version,
            CommitSha = new string(digest, 40), ManifestDigest = new string(digest, 64), PackageDigest = new string(digest, 64),
            ArtifactSignature = "signed", RuntimeType = "dotnet-project", Status = status,
            ManifestJson = JsonSerializer.Serialize(new
            {
                id = "com.example.product-manager", name = "Product Manager", version,
                publisher = new { id = "example", name = "C-Sweet" }, runtime = new { supportsMultipleInstallations = true }
            })
        };
    }

    private static Guid ReviewedPackage(string snapshot)
    {
        using var value = JsonDocument.Parse(snapshot);
        return value.RootElement.GetProperty("embeddedAgent").GetProperty("importId").GetGuid();
    }

    private sealed class DelegatingHireAgent : CSweetAgentBase
    {
        public override string AgentId => "com.example.hiring-chief";
        public override string Version => "1.0.0";
        public DelegatedHireResponse? Result { get; private set; }

        public override async Task HandleEventAsync(AgentEventEnvelope envelope, AgentRuntimeContext context, CancellationToken ct)
        {
            var request = new SubmitDelegatedHireRequest(envelope.Payload.GetProperty("recommendationId").GetGuid());
            Result = await context.Platform.InvokeAsync<SubmitDelegatedHireRequest, DelegatedHireResponse>(HiringAutonomyCapabilities.Submit, request, ct);
        }
    }
}
