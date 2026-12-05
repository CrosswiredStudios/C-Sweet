using System.ClientModel.Primitives;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.UnitTests;

public sealed partial class PlatformLlmCapabilityHandlerTests
{
    // The browser walkthrough drives the very same stopped work as the AgentTestHost regression.
    public sealed class FirstSpendFixture(bool localUnavailable = false, DeepSeekAgentPricing? agentPricing = null) : IDisposable
    {
        private readonly InMemoryDatabaseRoot root = new();
        private readonly string database = Guid.NewGuid().ToString("N");
        private readonly EphemeralDataProtectionProvider protection = new();
        private readonly InferenceBudgetTests.Wire wire = new() { RejectionHost = "office.invalid", Rejection = localUnavailable ? System.Net.HttpStatusCode.BadRequest : null };
        private readonly InMemoryLlmProviderSecretStore keys = new();
        private readonly Guid installation = Guid.NewGuid();
        private readonly Guid runtime = Guid.NewGuid();
        private readonly Guid tick = Guid.NewGuid();
        private readonly Guid employee = Guid.NewGuid();
        public Guid Business { get; } = Guid.NewGuid();
        public Guid User { get; } = Guid.NewGuid();
        public Guid Ceo { get; } = Guid.NewGuid();
        public Guid Project { get; } = Guid.NewGuid();
        public LlmProviderProfile Paid { get; } = InferenceBudgetTests.Provider();
        public LlmProviderProfile Local { get; } = new() { Id = Guid.NewGuid(), Name = "Office", BaseUrl = "http://office.invalid/v1/",
            DefaultChatModel = "office-local", IsEnabled = true, ProviderType = LlmProviderType.Ollama };
        public ModelPriceVersion Price { get; } = InferenceBudgetTests.Price();
        public IConfigurationRoot Config { get; private set; } = null!;
        public IReadOnlyList<string> Hosts => wire.Hosts.ToArray();
        public IReadOnlyList<Uri> Requests => wire.Requests.ToArray();
        public void Configure(DbContextOptionsBuilder options) => options.UseInMemoryDatabase(database, root)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));
        public CSweetDbContext Open()
        {
            var options = new DbContextOptionsBuilder<CSweetDbContext>();
            Configure(options);
            return new(options.Options);
        }
        private AgentSession Session => new(User.ToString(), "test.finance-worker", installation.ToString(), Business.ToString(),
            runtime.ToString(), tick.ToString(), new(new HashSet<string>(), new HashSet<string>(), new HashSet<string>([PlatformCapabilities.LlmChatStream]), 1));
        private McpAgentSession LeaseSession => new() { Id = User, AgentInstallationId = installation, RuntimeInstanceId = runtime,
            TickId = tick, OrganizationId = Business.ToString() };
        public async Task InitializeAsync(bool verified = true, bool explicitZeroLimits = true, bool chiefOfStaff = false)
        {
            var now = DateTimeOffset.UtcNow;
            Paid.Name = "Studio paid account";
            var prefix = $"CSweet:InferenceBudgets:ProviderLimits:{Paid.Id:D}";
            Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
                ["CSweet:InferenceBudgets:OwnedEndpoints:0"] = Local.BaseUrl, [$"{prefix}:Endpoint"] = Paid.BaseUrl,
                [$"{prefix}:SecretName"] = Paid.ApiKeySecretName, [$"{prefix}:Models:0:Model"] = Paid.DefaultChatModel,
                [$"{prefix}:Models:0:MaximumUsd"] = verified ? "2" : null,
                [$"{prefix}:Models:0:ValidUntil"] = now.AddDays(7).ToString("O"), [$"{prefix}:Models:0:VerifiedTariff"] = Price.Id.ToString()
            }).Build();
            await using var db = Open();
            db.AddRange(Paid, Local, Price, new ModelPriceRefresh { Provider = Price.Provider, CheckedAt = now },
                new Organization { Id = Business, Name = "Studio", InferenceBudgetRevision = explicitZeroLimits ? 1 : 0 },
                new Workstream { Id = Project, OrganizationId = Business, Name = "Launch", InferenceBudgetRevision = explicitZeroLimits ? 1 : 0 },
                new OrganizationUser { Id = employee, OrganizationId = Business, EmployeeType = EmployeeType.Agent, DisplayName = "Daniel Kim", AgentInstallationId = installation },
                new OrganizationUser { Id = Ceo, OrganizationId = Business, ApplicationUserId = User, DisplayName = "Studio CEO", PermissionLevel = OrganizationPermissionLevel.Owner },
                new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = Business, OrganizationUserId = Ceo, PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = now.AddDays(-1) });
            if (chiefOfStaff)
                db.Add(new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = Business, OrganizationUserId = employee,
                    PositionKey = LeadershipPositionKeys.ChiefOfStaff, StartsAt = now.AddDays(-1) });
            await SeedDispatchAuthorityAsync(db, Session);
            await keys.StoreAsync(Paid.ApiKeySecretName!, "synthetic-fixture");
        }
        public async Task<Guid> StartAsync(string title)
        {
            await using var db = Open();
            var task = new WorkTask { Id = Guid.NewGuid(), OrganizationId = Business, AssignedEmployeeId = employee, Title = title };
            var coordination = new CSweet.Domain.Communications.AgentCoordinationSession { Id = Guid.NewGuid(), OrganizationId = Business,
                WorkstreamId = Project, SourceWorkItemId = task.Id, InitiatorInstallationId = installation, CreatedAt = DateTimeOffset.UtcNow };
            db.AddRange(task, coordination);
            await db.SaveChangesAsync();
            var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
            var work = await inbox.EnqueueAsync(Business.ToString(), installation, CSweet.Domain.Setup.AgentWorkKind.Event, title,
                JsonSerializer.SerializeToElement(new { }), coordination.Id.ToString(), DateTimeOffset.UtcNow.AddHours(1),
                correlationId: coordination.Id.ToString(), sourceType: "agent-coordination", sourceId: coordination.Id.ToString(), maximumAttempts: 1);
            await RunNextAsync();
            return work.Id;
        }
        public async Task<Guid?> RunNextAsync()
        {
            await using var db = Open();
            var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
            var lease = await inbox.ClaimAsync(LeaseSession, default);
            if (lease == null) return null;
            using var http = new HttpClient(wire, false);
            await using var dispatch = Open();
            var factory = new OpenAiCompatibleLlmProviderFactory(dispatch, keys, NullLogger<OpenAiCompatibleLlmProviderFactory>.Instance, Config, agentPricing)
                { TransportOverride = new HttpClientPipelineTransport(http) };
            var broker = new PlatformLlmCapabilityHandler(dispatch, factory, new AgentEmployeeIdentityResolver(dispatch),
                new AgentInstallationConfigurationService(dispatch, new TestAuditEventWriter()), [], new TestMediaAssetService(),
                NullLogger<PlatformLlmCapabilityHandler>.Instance, configuration: Config);
            var platform = new AgentTestRuntime().RegisterCapability<JsonElement,JsonElement>(PlatformCapabilities.LlmChatStream, async (payload, ct) =>
            {
                using var identity = new InferenceExecutionAttribution(lease.WorkId, Guid.NewGuid(), lease.Attempt).Enter();
                var request = new RequestCapability { RequestId = Guid.NewGuid().ToString(), Capability = PlatformCapabilities.LlmChatStream, Payload = JsonPayload.From(payload) };
                var reply = "";
                await foreach (var part in broker.StreamAsync(Session, request, ct))
                {
                    if (!part.Succeeded) throw new InvalidOperationException(part.Error);
                    if (part.Payload.ToElement().TryGetProperty("text", out var fragment)) reply += fragment.GetString();
                }
                return JsonSerializer.SerializeToElement(new { text = reply, role = "assistant" });
            });
            var host = new AgentTestHost(new FinanceWorker(Paid.Id), platform, businessId: Business.ToString(), installationId: installation.ToString());
            try
            {
                var result = await host.DeliverEventAsync(lease.Name, lease.Payload, lease.WorkId);
                Assert.True(result.Succeeded);
                await inbox.CompleteAsync(LeaseSession, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, JsonSerializer.SerializeToElement(new {}), null), default);
            }
            catch (InvalidOperationException)
            {
                await using var check = Open();
                if (!await check.AgentWorkItems.AnyAsync(x => x.Id == lease.WorkId && x.Status == AgentWorkStatus.WaitingForBudget)) throw;
            }
            return lease.WorkId;
        }
        public void Dispose() => wire.Dispose();
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task RecognizingOriginalLocalProviderResumesLeadershipAtZeroOnOneFreshLease()
    {
        using var fixture = new FirstSpendFixture();
        var primary = fixture.Paid;
        primary.ProviderType = LlmProviderType.Custom;
        primary.BaseUrl = "http://localhost:8888/v1";
        await fixture.InitializeAsync(verified: false, chiefOfStaff: true);
        var job = await fixture.StartAsync("Set up business leadership");
        await using var db = fixture.Open();
        var card = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.CreationIdempotencyKey == $"chief-work:delivery:{job:N}");
        Assert.Equal(WorkTaskStatus.WaitingForApproval, card.Status);
        Assert.Null(card.ClaimExpiresAt);
        var finance = new InferenceBudgetService(db, fixture.Config);
        Assert.Single((await finance.WaitingRequestsAsync(fixture.Business, fixture.Ceo, 0, job, default)).Items);
        await finance.RecoverProviderWaitsAsync(primary.Id, DateTimeOffset.UtcNow, default);
        Assert.Null(await fixture.RunNextAsync());
        Assert.Empty(fixture.Hosts);

        var saved = await db.LlmProviderProfiles.SingleAsync(p => p.Id == primary.Id);
        saved.ProviderType = LlmProviderType.UnslothStudio;
        await db.SaveChangesAsync();
        await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var restarted = fixture.Open();
            await new InferenceBudgetService(restarted, fixture.Config).RecoverProviderWaitsAsync(primary.Id, DateTimeOffset.UtcNow, default);
        }));
        var queued = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == card.Id);
        Assert.Equal(WorkTaskStatus.Ready, queued.Status);
        Assert.Null(queued.ClaimExpiresAt);
        Assert.Equal(job, await fixture.RunNextAsync());
        Assert.Null(await fixture.RunNextAsync());
        Assert.Single(fixture.Hosts);
        Assert.Equal(AgentWorkStatus.Completed, (await db.AgentWorkItems.AsNoTracking().SingleAsync(w => w.Id == job)).Status);
        Assert.Equal(WorkTaskStatus.Completed, (await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == card.Id)).Status);
        Assert.Equal(2, await db.AgentWorkAttempts.CountAsync(a => a.AgentWorkItemId == job));
        Assert.Equal(1, await db.AgentPlatformEventOutbox.CountAsync(e => e.EventType == "finance.inference-budget.changed"));
        Assert.Equal(0m, (await db.CoreOrganizations.SingleAsync()).InferenceBudgetUsd);
        Assert.Empty(await db.InferenceSpends.ToListAsync());
        Assert.Empty(await db.InferenceRequestDecisions.ToListAsync());
        var receipt = await db.AgentRunLogs.SingleAsync(r => r.AgentWorkItemId == job && r.Status == "Completed");
        Assert.Equal(primary.Id, receipt.ProviderProfileId);
        Assert.Equal(100L, receipt.ReportedInputTokens);
        Assert.Equal(0m, receipt.EstimatedCostHighUsd);
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task RemovingLastProviderCapResumesUnpricedWork()
    {
        using var fixture = new FirstSpendFixture();
        await fixture.InitializeAsync(verified: false, explicitZeroLimits: false);
        await using var db = fixture.Open();
        var finance = new InferenceBudgetService(db, fixture.Config);
        await finance.SetFinanceScopeAsync(fixture.Business, fixture.Ceo, new("Provider", fixture.Paid.Id, 5m, 0), default);
        var job = await fixture.StartAsync("Set up business leadership");
        Assert.Empty(fixture.Hosts);
        await finance.SetFinanceScopeAsync(fixture.Business, fixture.Ceo, new("Provider", fixture.Paid.Id, null, 1), default);
        Assert.Equal(job, await fixture.RunNextAsync());
        Assert.Null(await fixture.RunNextAsync());
        Assert.Single(fixture.Hosts);
        Assert.Equal(2, await db.AgentWorkAttempts.CountAsync(x => x.AgentWorkItemId == job));
        Assert.Equal(AgentWorkStatus.Completed, (await db.AgentWorkItems.AsNoTracking().SingleAsync(x => x.Id == job)).Status);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task NewBusinessStartsLeadershipWithoutBudgetApproval(bool local, bool listedPrice)
    {
        using var fixture = new FirstSpendFixture();
        if (local)
        {
            fixture.Paid.ProviderType = LlmProviderType.UnslothStudio;
            fixture.Paid.BaseUrl = "http://localhost:8888/v1";
        }
        if (!listedPrice) fixture.Price.TariffJson = null;
        await fixture.InitializeAsync(verified: false, explicitZeroLimits: false);
        var job = await fixture.StartAsync("Set up business leadership");
        await using var db = fixture.Open();
        Assert.Single(fixture.Hosts);
        Assert.Equal(AgentWorkStatus.Completed, (await db.AgentWorkItems.SingleAsync(w => w.Id == job)).Status);
        var dashboard = await InferenceBudgetService.ReadDashboardBudgetAsync(db, fixture.Business, fixture.Ceo, default);
        Assert.Equal(0, dashboard.Pending);
        Assert.NotNull(dashboard.Budget);
        Assert.Null(dashboard.Budget.LimitUsd);
        Assert.All((await new InferenceBudgetService(db).ReadAsync(fixture.Business, fixture.Ceo, default)).Scopes,
            s => Assert.False(s.HasLimit));
        var call = await db.AgentRunLogs.SingleAsync(x => x.AgentWorkItemId == job && x.Status == "Completed");
        Assert.Equal(100L, call.ReportedInputTokens);
        if (local) Assert.Equal(0m, call.EstimatedCostHighUsd);
        else if (listedPrice) Assert.Equal(fixture.Price.Id, call.ModelPriceVersionId);
        else Assert.Null(call.EstimatedCostHighUsd);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedRateRequiresFreshReviewBeforeAnyProviderSend(bool alreadyApproved)
    {
        using var fixture = new FirstSpendFixture();
        await fixture.InitializeAsync();
        var job = await fixture.StartAsync("Review the invoice");
        await using var db = fixture.Open();
        var finance = new InferenceBudgetService(db, fixture.Config);
        async Task<SpendingRequest> Review() => Assert.Single((await finance.WaitingRequestsAsync(fixture.Business, fixture.Ceo, 0, job, default)).Items);
        var before = await Review();
        var once = new SpendingChoice("Once", before.ReviewKey);
        if (alreadyApproved) await finance.DecideRequestAsync(fixture.Business, fixture.Ceo, before.ReceiptId, once, default);
        db.Add(new ModelPriceVersion { Id = Guid.NewGuid(), Model = fixture.Price.Model, Provider = fixture.Price.Provider,
            ObservedAt = DateTimeOffset.UtcNow, TariffJson = null });
        await db.SaveChangesAsync();
        if (alreadyApproved)
        {
            Assert.Equal(job, await fixture.RunNextAsync());
            Assert.Single(await db.UserNotifications.Where(x => x.DeduplicationKey == $"changed:{before.ReceiptId:N}").ToListAsync());
        }
        else await Assert.ThrowsAsync<InvalidOperationException>(() => finance.DecideRequestAsync(fixture.Business, fixture.Ceo, before.ReceiptId, once, default));
        var after = await Review();
        Assert.False(after.CanFundOnce);
        Assert.False(after.CanPlan);
        Assert.Contains("price", after.Issue);
        Assert.Empty(fixture.Hosts);
        var local = Assert.Single(after.LocalModels);
        await finance.DecideRequestAsync(fixture.Business, fixture.Ceo, after.ReceiptId, new("Local", after.ReviewKey, local.Id, local.Identity), default);
        Assert.Equal(job, await fixture.RunNextAsync());
        Assert.Equal("office.invalid", Assert.Single(fixture.Hosts));
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task FailedLocalJobCanResumeWithANewOneTimeApproval()
    {
        using var fixture = new FirstSpendFixture(localUnavailable: true);
        await fixture.InitializeAsync();
        var job = await fixture.StartAsync("Prepare an estimate");
        await using var db = fixture.Open();
        var finance = new InferenceBudgetService(db, fixture.Config);
        async Task<SpendingRequest> Review() => Assert.Single((await finance.WaitingRequestsAsync(fixture.Business, fixture.Ceo, 0, job, default)).Items);
        var first = await Review();
        var local = Assert.Single(first.LocalModels);
        await finance.DecideRequestAsync(fixture.Business, fixture.Ceo, first.ReceiptId, new("Local", first.ReviewKey, local.Id, local.Identity), default);
        Assert.Equal(job, await fixture.RunNextAsync());
        var afterFailure = await Review();
        Assert.True(afterFailure.CanFundOnce);
        Assert.NotEqual(first.ReceiptId, afterFailure.ReceiptId);
        Assert.Empty(await db.InferenceSpends.ToListAsync());
        await finance.DecideRequestAsync(fixture.Business, fixture.Ceo, afterFailure.ReceiptId, new("Once", afterFailure.ReviewKey), default);
        Assert.Equal(job, await fixture.RunNextAsync());
        Assert.Equal(new[] { "office.invalid", "api.deepseek.com" }, fixture.Hosts);
        Assert.Null(await fixture.RunNextAsync());
        Assert.Equal(.00014m, (await db.InferenceSpends.SingleAsync()).SettledUsd);
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task SmallerPlanKeepsJobWaitingAndConcurrentOneTimeReviewsWakeItOnce()
    {
        using var fixture = new FirstSpendFixture();
        await fixture.InitializeAsync();
        var job = await fixture.StartAsync("Write the release note");
        await using var db = fixture.Open();
        var finance = new InferenceBudgetService(db, fixture.Config);
        async Task<SpendingRequest> Review() => Assert.Single((await finance.WaitingRequestsAsync(fixture.Business, fixture.Ceo, 0, job, default)).Items);
        var original = await Review();
        var plan = new SpendingChoice("Plan", original.ReviewKey, BusinessUsd: 4m, ProjectUsd: 1m);
        var decision = await finance.DecideRequestAsync(fixture.Business, fixture.Ceo, original.ReceiptId, plan, default);
        Assert.Equal("WaitingForBudget", decision.WorkStatus);
        Assert.Null(await fixture.RunNextAsync());
        var fresh = await Review();
        Assert.Equal(1m, fresh.Project!.Available);
        Assert.NotEqual(original.ReviewKey, fresh.ReviewKey);
        var once = new SpendingChoice("Once", fresh.ReviewKey);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var other = fixture.Open();
            var outcome = await new InferenceBudgetService(other, fixture.Config).DecideRequestAsync(fixture.Business, fixture.Ceo, fresh.ReceiptId, once, default);
            Assert.Equal("Pending", outcome.WorkStatus);
        }));
        Assert.Equal(job, await fixture.RunNextAsync());
        Assert.Null(await fixture.RunNextAsync());
        Assert.Single(fixture.Hosts);
        Assert.Equal(2, await db.InferenceRequestDecisions.CountAsync());
        Assert.Single(await db.AgentPlatformEventOutbox.Where(x => x.EventType == "finance.inference-budget.changed").ToListAsync());
        Assert.Equal(original.PlanEndsAt, (await db.CoreOrganizations.SingleAsync()).InferenceBudgetEndsAt);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("Once", true)]
    [InlineData("Local", true)]
    [InlineData("Local", false)]
    [InlineData("Plan", true)]
    public async Task ReviewedFirstSpendResumesOriginalAssignmentOnce(string mode, bool verified)
    {
        using var fixture = new FirstSpendFixture();
        await fixture.InitializeAsync(verified);
        var job = await fixture.StartAsync("Draft launch brief");
        await using var db = fixture.Open();
        var service = new InferenceBudgetService(db, fixture.Config);
        var card = Assert.Single((await service.WaitingRequestsAsync(fixture.Business, fixture.Ceo, 0, job, default)).Items);
        Assert.Equal(1, (await InferenceBudgetService.ReadDashboardBudgetAsync(db, fixture.Business, fixture.Ceo, default)).Pending);
        Assert.Equal(verified, card.CanFundOnce);
        Assert.Equal(0, card.Business.Available);
        Assert.Equal(0, card.Project!.Available);
        Assert.Empty(fixture.Hosts);
        var local = Assert.Single(card.LocalModels);
        var choice = new SpendingChoice(mode, card.ReviewKey, mode == "Local" ? local.Id : null, mode == "Local" ? local.Identity : null,
            mode == "Plan" ? 2m : null, mode == "Plan" ? 2m : null);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.DecideRequestAsync(fixture.Business, Guid.NewGuid(), card.ReceiptId, choice, default));
        foreach (var _ in Enumerable.Range(0,2))
        {
            await using var restarted = fixture.Open();
            var result = await new InferenceBudgetService(restarted, fixture.Config).DecideRequestAsync(fixture.Business, fixture.Ceo, card.ReceiptId, choice, default);
            Assert.Equal("Pending", result.WorkStatus);
        }
        Assert.Equal(job, await fixture.RunNextAsync());
        Assert.Null(await fixture.RunNextAsync());
        Assert.Equal(mode == "Local" ? "office.invalid" : "api.deepseek.com", Assert.Single(fixture.Hosts));
        Assert.Equal(0, (await InferenceBudgetService.ReadDashboardBudgetAsync(db, fixture.Business, fixture.Ceo, default)).Pending);
        Assert.Equal(2, await db.AgentWorkAttempts.CountAsync(x => x.AgentWorkItemId == job));
        Assert.Equal(AgentWorkStatus.Completed, (await db.AgentWorkItems.AsNoTracking().SingleAsync(x => x.Id == job)).Status);
        Assert.Single(await db.InferenceRequestDecisions.ToListAsync());
        Assert.Empty(await db.InferenceFallbackPreferences.ToListAsync());
        var receipt = await db.AgentRunLogs.SingleAsync(x => x.AgentWorkItemId == job && x.Status == "Completed");
        Assert.Equal(100L, receipt.ReportedInputTokens);
        Assert.Equal(20L, receipt.ReportedOutputTokens);
        if (mode == "Local")
        {
            Assert.Equal(0m, receipt.EstimatedCostHighUsd);
            Assert.Equal(card.ReceiptId, receipt.FallbackPreferenceId);
            Assert.Empty(await db.InferenceSpends.ToListAsync());
        }
        else
        {
            var charge = await db.InferenceSpends.SingleAsync();
            Assert.Equal(2m, charge.MaximumUsd);
            Assert.Equal(.00014m, charge.SettledUsd);
            Assert.Equal(fixture.Price.Id, charge.PriceVersionId);
            Assert.Equal(mode == "Once" ? card.ReceiptId : (Guid?)null, charge.OneTimeDecisionId);
            var overview = await service.ReadAsync(fixture.Business, fixture.Ceo, default);
            Assert.All(overview.Scopes.Where(x => x.EmployeeId == null), s => Assert.Equal(mode == "Once" ? 0 : 1.99986m,
                s.CeilingUsd + s.FundedOnceUsd - s.SettledUsd - s.HeldUsd));
        }
    }
}
