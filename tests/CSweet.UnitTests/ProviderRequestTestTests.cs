using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Contracts.Llm;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Fixture = CSweet.UnitTests.PlatformLlmCapabilityHandlerTests.FirstSpendFixture;

namespace CSweet.UnitTests;

public sealed class ProviderRequestTestTests
{
    private const string Catalog = """{"text":{"input":{"price":0.15,"cache":{"read":0.003}},"output":{"price":0.6,"reasoning":0.6}},"multipliers":[{"when":{"utc_days":{"in":["mon","tue","wed","thu","fri"]},"any":[{"all":[{"utc_hours":{"gte":"01:00"}},{"utc_hours":{"lt":"04:00"}}]},{"all":[{"utc_hours":{"gte":"06:00"}},{"utc_hours":{"lt":"10:00"}}]}],"not":{"holiday":{"equals":"CN"}}},"factor":2}]}""";
    private const string Model = InferenceBudgetTests.Model;

    [Theory]
    [InlineData("2026-12-03T06:03:28Z", "0.003526968")]
    [InlineData("2026-10-01T06:03:28Z", "0.001763484")]
    [InlineData("2027-09-15T06:03:28Z", "0.001763484")]
    [InlineData("2027-09-16T06:03:28Z", "0.003526968")]
    [InlineData("2026-12-05T06:03:28Z", "0.001763484")]
    public void SupplierPeakTariffPricesThePilotsRecordedUsage(string time, string amount)
    {
        var usage = new AgentRunLog { ProviderStartedAt = DateTimeOffset.Parse(time, System.Globalization.CultureInfo.InvariantCulture),
            ReportedInputTokens = 346, ReportedOutputTokens = 2884, TokenCachedInputCount = 128, TokenReasoningCount = 2551 };
        var expected = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);
        var charge = ModelsDevTariff.Read(Catalog)!.Estimate(usage);
        Assert.Equal(expected, charge.Low);
        Assert.Equal(expected, charge.High);
    }
    // Synthetic supplier table with the same row/column relationships as the published tariff.
    private static string Page => $"""
        <table><tr><th>MODEL</th><th>{Model}</th></tr><tr><td>CONTEXT LENGTH</td><td>1M</td></tr>
        <tr><td>MAX OUTPUT</td><td>MAXIMUM: 384K</td></tr>
        <tr><td>PRICING</td><td>1M INPUT TOKENS (CACHE HIT)</td><td>OFF-PEAK</td><td>$0.003</td></tr><tr><td>PEAK</td><td>$0.006</td></tr>
        <tr><td>1M INPUT TOKENS (CACHE MISS)</td><td>OFF-PEAK</td><td>$0.15</td></tr><tr><td>PEAK</td><td>$0.30</td></tr>
        <tr><td>1M OUTPUT TOKENS</td><td>OFF-PEAK</td><td>$0.60</td></tr><tr><td>PEAK</td><td>$1.20</td></tr></table>
        01:00 - 04:00 and 06:00 - 10:00 UTC, Monday through Friday, excluding Chinese public holidays
        """;

    [Fact]
    public void AutomaticMaximumRoundsUpUsingFullContextAndPeakPrices()
    {
        Assert.Equal(.32m, DeepSeekTestTariff.Maximum(Model, Catalog, Page));
        Assert.Equal(.79m, DeepSeekTestTariff.Maximum(Model, Catalog, Page, true));
        Assert.Throws<InvalidOperationException>(() => DeepSeekTestTariff.Maximum(Model, Catalog, Page.Replace("384K", "512K"), true));
        Assert.Equal(.53m, DeepSeekTestTariff.Maximum(Model, Catalog.Replace("0.15", "0.25"), Page.Replace("$0.15", "$0.25").Replace("$0.30", "$0.50")));
        Assert.Throws<InvalidOperationException>(() => DeepSeekTestTariff.Maximum(Model, Catalog, Page.Replace("</table>", "<tr><td>REQUEST FEE</td><td>$1</td></tr></table>")));
        Assert.Throws<InvalidOperationException>(() => DeepSeekTestTariff.Maximum(Model, null, Page));
        Assert.Throws<InvalidOperationException>(() => DeepSeekTestTariff.Maximum(Model, Catalog, Page.Replace("$0.30", "$0.31")));
        Assert.Throws<InvalidOperationException>(() => DeepSeekTestTariff.Maximum(Model, Catalog, Page.Replace(">1M<", ">2M<")));
        Assert.Throws<InvalidOperationException>(() => DeepSeekTestTariff.Maximum("other", Catalog, Page));
        Assert.Throws<InvalidOperationException>(() => DeepSeekTestTariff.Maximum(Model, Catalog.Replace("\"factor\":2", "\"fee\":1,\"factor\":2"), Page));
        var provider = InferenceBudgetTests.Provider();
        foreach (var address in new[] { "http://api.deepseek.com", "https://account.invalid/v1", "https://api.deepseek.com/other" })
        {
            provider.BaseUrl = address;
            Assert.False(DeepSeekTestTariff.Direct(provider));
        }
    }

    private sealed class Transport : HttpMessageHandler
    {
        public ConcurrentQueue<string> Destinations { get; } = new();
        public bool Incomplete { get; set; }
        public TaskCompletionSource? Release { get; init; }
        public TaskCompletionSource Sent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal(DeepSeekTestTariff.PricingUrl, request.RequestUri!.AbsoluteUri);
                return new(HttpStatusCode.OK) { Content = new StringContent(Page) };
            }
            var uri = request.RequestUri!;
            Assert.Equal("/v1/chat/completions", uri.AbsolutePath);
            var paid = uri.Host == "api.deepseek.com";
            Assert.Equal(paid, request.Headers.Authorization != null);
            var payload = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal(32, payload.GetProperty("max_tokens").GetInt32());
            Assert.Equal(DeepSeekTestTariff.Prompt, Assert.Single(payload.GetProperty("messages").EnumerateArray()).GetProperty("content").GetString());
            Assert.False(payload.TryGetProperty("tools", out _));
            if (paid) Assert.Equal("disabled", payload.GetProperty("thinking").GetProperty("type").GetString());
            Destinations.Enqueue(uri.Host);
            Sent.TrySetResult();
            if (Release != null) await Release.Task.WaitAsync(ct);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = Guid.NewGuid().ToString(), model = payload.GetProperty("model").GetString(),
                usage = new { prompt_tokens = 11, completion_tokens = 1, prompt_cache_hit_tokens = 0, prompt_cache_miss_tokens = Incomplete ? 9 : 11 } }) };
        }
    }

    [Theory]
    [InlineData("""{"messages":[{"role":"user","content":[{"type":"text","text":"review"}]}],"stream":true,"stream_options":{"include_usage":true}}""", true)]
    [InlineData("""{"messages":[{"role":"user","content":"review"}],"tools":[{"type":"function","function":{"name":"list_receipts","parameters":{"type":"object"}}}]}""", true)]
    [InlineData("""{"messages":[{"role":"user","content":[{"type":"file","file_id":"example"}]}]}""", false)]
    [InlineData("""{"messages":[{"role":"user","content":"review"}],"n":2}""", false)]
    [InlineData("""{"messages":[{"role":"user","content":"review"}],"tools":[{"type":"web_search"}]}""", false)]
    [InlineData("""{"messages":[{"role":"assistant","content":"","server_tool_calls":[]}]}""", false)]
    [InlineData("""{"messages":[{"role":"user","content":"review"}],"new_billing_option":true}""", false)]
    public void AgentMaximumAppliesOnlyToSingleTextCompletions(string json, bool eligible)
    {
        using var payload = JsonDocument.Parse(json);
        Assert.Equal(eligible, DeepSeekAgentPricing.Covers(payload.RootElement));
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task EmployeeUsesLocalThenPaidAfterCeoFundsTheProjectWithPublishedDeepSeekTerms()
    {
        using var http = new HttpClient(new Transport());
        var pricing = new DeepSeekAgentPricing(http);
        using var pilot = new Fixture(agentPricing: pricing);
        pilot.Price.TariffJson = Catalog;
        await pilot.InitializeAsync(verified: false);
        await using var db = pilot.Open();
        var finance = new InferenceBudgetService(db, pilot.Config, pricing);
        var cfo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = pilot.Business, EmployeeType = EmployeeType.Agent, DisplayName = "CFO" };
        db.Add(cfo);
        db.Add(new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = pilot.Business, OrganizationUserId = cfo.Id,
            PositionKey = LeadershipPositionKeys.ChiefFinancialOfficer, StartsAt = DateTimeOffset.UtcNow.AddDays(-1) });
        await db.SaveChangesAsync();
        var employee = await db.CoreOrganizationUsers.SingleAsync(x => x.AgentInstallationId != null);
        await finance.SaveFallbackAsync(pilot.Business, pilot.Ceo, new(employee.Id, "Local", pilot.Local.Id, true, 0), default);
        async Task Approve(Guid? project, decimal limit)
        {
            var proposal = await finance.ProposeAsync(pilot.Business, cfo.Id, new(Guid.NewGuid(), project, limit, 0, "Fund receipt review"), default);
            await finance.DecideAsync(pilot.Business, pilot.Ceo, proposal.Id, true, default);
        }
        await Approve(null, .99m);
        await pilot.StartAsync("Review an unfunded project");
        Assert.Equal("office.invalid", Assert.Single(pilot.Hosts));
        var local = await db.AgentRunLogs.SingleAsync(x => x.FallbackFromReceiptId != null);
        Assert.Equal(employee.Id, local.EmployeeId);
        Assert.Equal(pilot.Project, local.WorkstreamId);
        Assert.Empty(await db.InferenceSpends.ToListAsync());
        var recommendation = await db.InferenceBudgetProposals.SingleAsync(p => p.ProjectId == pilot.Project && p.Status == ProposalStatus.Pending);
        Assert.Equal(cfo.Id, recommendation.ProposedBy);
        Assert.Equal(.79m, recommendation.ProposedUsd);
        await finance.DecideAsync(pilot.Business, pilot.Ceo, recommendation.Id, true, default);
        await pilot.StartAsync("Continue the review");
        Assert.Equal(new[] { "office.invalid", "api.deepseek.com" }, pilot.Hosts);
        var hold = await db.InferenceSpends.SingleAsync();
        Assert.Equal(.79m, hold.MaximumUsd);
        Assert.Equal(employee.Id, hold.EmployeeId);
        Assert.Equal(pilot.Project, hold.ProjectId);
        Assert.Equal(pilot.Price.Id, hold.PriceVersionId);
        var receipt = await db.AgentRunLogs.SingleAsync(x => x.Id == hold.RunLogId);
        Assert.Equal((100L, 20L), ((long)receipt.ReportedInputTokens!, (long)receipt.ReportedOutputTokens!));
        Assert.Equal(pilot.Price.Id, receipt.ModelPriceVersionId);
        db.Add(new ModelPriceVersion { Id = Guid.NewGuid(), Provider = pilot.Price.Provider, Model = Model, ObservedAt = DateTimeOffset.UtcNow,
            TariffJson = Catalog.Replace("0.15", "0.25") });
        await db.SaveChangesAsync();
        Assert.Null(await pricing.QuoteAsync(db, pilot.Paid, Model, default));
        db.Add(new ModelPriceVersion { Id = Guid.NewGuid(), Provider = pilot.Price.Provider, Model = Model, ObservedAt = DateTimeOffset.UtcNow, TariffJson = null });
        await db.SaveChangesAsync();
        Assert.Null(await pricing.QuoteAsync(db, pilot.Paid, Model, default));
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task ResumedEmployeeAssignmentGetsPaidDispatchBeforeBackgroundMemory()
    {
        using var supplier = new HttpClient(new Transport());
        var pricing = new DeepSeekAgentPricing(supplier);
        using var pilot = new Fixture(agentPricing: pricing);
        pilot.Price.TariffJson = Catalog;
        await pilot.InitializeAsync(verified: false);
        var job = await pilot.StartAsync("Answer the CEO");
        await using var db = pilot.Open();
        var service = new InferenceBudgetService(db, pilot.Config, pricing);
        var card = Assert.Single((await service.WaitingRequestsAsync(pilot.Business, pilot.Ceo, 0, job, default)).Items);
        await service.DecideRequestAsync(pilot.Business, pilot.Ceo, card.ReceiptId, new("Plan", card.ReviewKey,
            BusinessUsd: .99m, ProjectUsd: .99m), default);
        var employee = await db.CoreOrganizationUsers.SingleAsync(x => x.AgentInstallationId != null);
        var overhead = InferenceBudgetTests.Log(pilot.Business, null, pilot.Paid.Id);
        overhead.InvocationKind = "memory-enrichment";
        overhead.EmployeeId = employee.Id;
        overhead.AgentInstallationId = employee.AgentInstallationId;
        db.Add(overhead);
        await db.SaveChangesAsync();
        var terms = await pricing.QuoteAsync(db, pilot.Paid, Model, default);
        var denied = await Assert.ThrowsAsync<InferenceBudgetException>(() =>
            service.ReserveAsync(overhead.Id, pilot.Paid, Model, terms, default));
        Assert.Contains("resume interrupted work", denied.Message);
        Assert.Empty(await db.InferenceSpends.ToListAsync());
        Assert.Equal(job, await pilot.RunNextAsync());
        Assert.Equal("api.deepseek.com", Assert.Single(pilot.Hosts));
        var hold = Assert.Single(await db.InferenceSpends.ToListAsync());
        Assert.Equal(job, (await db.AgentRunLogs.FindAsync(hold.RunLogId))!.AgentWorkItemId);
    }

    private sealed class Pilot(Transport transport) : IDisposable
    {
        public Fixture Fixture { get; } = new();
        private readonly HttpClient http = new(transport);
        private readonly InMemoryLlmProviderSecretStore secrets = new();
        public async Task InitializeAsync()
        {
            Fixture.Price.TariffJson = Catalog;
            await Fixture.InitializeAsync(verified: false);
            await secrets.StoreAsync(Fixture.Paid.ApiKeySecretName!, "synthetic-test");
        }
        public ProviderRequestTestService Service(CSweetDbContext db) => new(db, http, secrets, Fixture.Config);
        public async Task<ProviderTestQuote> Quote()
        {
            await using var db = Fixture.Open();
            return await Service(db).QuoteAsync(Fixture.Business, Fixture.Ceo, Fixture.Project, Fixture.Paid.Id, default);
        }
        public async Task Fund(decimal project)
        {
            var review = await Quote();
            await using var db = Fixture.Open();
            await Service(db).PlanAsync(Fixture.Business, Fixture.Ceo, Fixture.Project, Fixture.Paid.Id, new(review.ReviewKey, 1, project), default);
        }
        public async Task<ProviderTestResult> Run(ProviderTestApproval approval)
        {
            await using var db = Fixture.Open();
            return await Service(db).RunAsync(Fixture.Business, Fixture.Ceo, Fixture.Project, Fixture.Paid.Id, approval, default);
        }
        public async Task<ProviderTestResult> RunFresh() => await Run(new(Guid.NewGuid(), (await Quote()).ReviewKey));
        public void Dispose() { http.Dispose(); Fixture.Dispose(); }
    }

    [Fact, Trait("Category","AgentHarness")]
    public async Task CeoDiagnosticResumesOnPaidRouteWithoutGrantingUnboundedAgentSpend()
    {
        var wire = new Transport();
        using var pilot = new Pilot(wire);
        await pilot.InitializeAsync();
        var f = pilot.Fixture;
        await using var db = f.Open();
        Assert.Equal("WaitingForBudget", (await pilot.RunFresh()).Status);
        Assert.Empty(wire.Destinations);
        await pilot.Fund(.32m);
        var first = await pilot.RunFresh();
        Assert.Equal("Completed", first.Status);
        var ledger = new InferenceBudgetService(db, f.Config);
        await ledger.SaveFallbackAsync(f.Business, f.Ceo, new(null, "Local", f.Local.Id, true, 0), default);
        var local = await pilot.RunFresh();
        Assert.Equal("Completed", local.Status);
        var localCall = await db.AgentRunLogs.SingleAsync(x => x.Id == local.ReceiptId);
        Assert.NotNull(localCall.FallbackFromReceiptId);
        Assert.Equal(f.Local.Id, localCall.ProviderProfileId);
        Assert.False(await db.InferenceSpends.AnyAsync(x => x.RunLogId == local.ReceiptId));
        var localReview = await pilot.Quote();
        await pilot.Fund(.65m);
        await Assert.ThrowsAsync<InvalidOperationException>(() => pilot.Run(new(Guid.NewGuid(), localReview.ReviewKey)));
        Assert.Equal("Completed", (await pilot.RunFresh()).Status);
        Assert.Equal(new[] { "api.deepseek.com", "office.invalid", "api.deepseek.com" }, wire.Destinations.ToArray());
        var receipts = await db.InferenceSupplierReceipts.ToListAsync();
        Assert.Equal(2, receipts.Count);
        Assert.All(receipts, x => { Assert.Equal(11, x.InputTokens); Assert.Equal(1, x.OutputTokens); Assert.NotEmpty(x.SupplierReference); });
        Assert.All(await db.InferenceSpends.ToListAsync(), x => { Assert.Equal(f.Price.Id, x.PriceVersionId); Assert.Equal(.32m, x.MaximumUsd); });
        Assert.All(await db.AuditEvents.Where(x => x.EventType == "finance.provider-test.plan-approved").ToListAsync(), x => Assert.Equal(f.Ceo, x.ActorOrganizationUserId));
        var work = await f.StartAsync("Draft the finance update");
        Assert.Equal(AgentWorkStatus.WaitingForBudget, (await db.AgentWorkItems.SingleAsync(x => x.Id == work)).Status);
        Assert.Empty(f.Hosts);
    }

    [Fact]
    public async Task ConcurrentApprovalAndRetrySendOnlyOnceAndRetainUnconfirmedCharge()
    {
        var wire = new Transport { Release = new(TaskCreationOptions.RunContinuationsAsynchronously), Incomplete = true };
        using var pilot = new Pilot(wire);
        await pilot.InitializeAsync();
        await pilot.Fund(.32m);
        var approval = new ProviderTestApproval(Guid.NewGuid(), (await pilot.Quote()).ReviewKey);
        var first = pilot.Run(approval);
        try
        {
            await wire.Sent.Task.WaitAsync(TimeSpan.FromSeconds(12));
            Assert.Equal(approval.RequestId, (await pilot.Run(approval)).ReceiptId);
            await Assert.ThrowsAsync<InvalidOperationException>(() => pilot.Run(approval with { RequestId = Guid.NewGuid() }));
            Assert.Single(wire.Destinations);
        }
        finally { wire.Release.SetResult(); }
        Assert.Equal("NeedsReview", (await first).Status);
        await using var db = pilot.Fixture.Open();
        var hold = Assert.Single(await db.InferenceSpends.ToListAsync());
        Assert.Equal(.32m, hold.MaximumUsd);
        Assert.Null(hold.SettledUsd);
        Assert.Empty(await db.InferenceSupplierReceipts.ToListAsync());
        Assert.Equal(0, (await pilot.Quote()).ProjectAvailable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CatalogImportBetweenReservationAndTelemetryKeepsTheApprovedPrice(bool employeeReceipt)
    {
        using var pilot = new Pilot(new Transport());
        await pilot.InitializeAsync();
        await pilot.Fund(.32m);
        var f = pilot.Fixture;
        var quote = await pilot.Quote();
        var approval = new ProviderTestApproval(Guid.NewGuid(), quote.ReviewKey);
        await using var db = f.Open();
        var finance = new InferenceBudgetService(db, f.Config);
        Assert.True(await finance.StartTestAsync(f.Business, f.Ceo, f.Project, f.Paid, f.Price, quote.MaximumUsd, approval, default));
        await finance.ReserveAsync(approval.RequestId, f.Paid, Model,
            new(quote.MaximumUsd, f.Price.Id, DateTimeOffset.UtcNow.AddMinutes(1)) { RequireCurrentTariff = true }, default);
        var changed = new ModelPriceVersion { Id = Guid.NewGuid(), Model = Model, Provider = "deepseek",
            ObservedAt = DateTimeOffset.UtcNow, TariffJson = Catalog.Replace("0.15", "0.25") };
        db.ModelPrices.Add(changed);
        await db.SaveChangesAsync();
        var call = await db.AgentRunLogs.SingleAsync(x => x.Id == approval.RequestId);
        if (employeeReceipt) call.InvocationKind = "chat-complete";
        call.ProviderStartedAt = changed.ObservedAt.AddMilliseconds(1);
        call.Status = "Running";
        await db.SaveChangesAsync();
        Assert.True(call.PricingCaptured);
        Assert.Equal(f.Price.Id, call.ModelPriceVersionId);
        Assert.Equal(f.Price.Id, (await db.InferenceSpends.SingleAsync()).PriceVersionId);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("changed")]
    [InlineData("stale")]
    [InlineData("ceo")]
    [InlineData("other project")]
    public async Task IneligibleOrChangedReviewCannotSend(string change)
    {
        var wire = new Transport();
        using var pilot = new Pilot(wire);
        await pilot.InitializeAsync();
        await pilot.Fund(.32m);
        var quote = await pilot.Quote();
        var f = pilot.Fixture;
        var actor = f.Ceo;
        var project = f.Project;
        await using var db = f.Open();
        switch (change)
        {
            case "stale": (await db.ModelPriceRefreshes.SingleAsync()).CheckedAt = DateTimeOffset.UtcNow.AddDays(-2); break;
            case "missing":
            case "changed":
                db.ModelPrices.Add(new() { Id = Guid.NewGuid(), Provider = "deepseek", Model = Model, TariffJson = change == "missing" ? null : Catalog,
                    ObservedAt = DateTimeOffset.UtcNow }); break;
            case "ceo": actor = (await db.CoreOrganizationUsers.SingleAsync(x => x.EmployeeType == EmployeeType.Agent)).Id; break;
            case "other project":
                var other = new Organization { Id = Guid.NewGuid(), Name = "Other business" };
                project = Guid.NewGuid(); db.AddRange(other, new Workstream { Id = project, OrganizationId = other.Id, Name = "Other project" }); break;
        }
        await db.SaveChangesAsync();
        var exception = await Record.ExceptionAsync(() => pilot.Service(db).RunAsync(f.Business, actor, project, f.Paid.Id, new(Guid.NewGuid(), quote.ReviewKey), default));
        Assert.True(exception is ArgumentException or InvalidOperationException or UnauthorizedAccessException, exception?.ToString());
        Assert.Empty(wire.Destinations);
        Assert.Empty(await db.InferenceSpends.ToListAsync());
    }
}
