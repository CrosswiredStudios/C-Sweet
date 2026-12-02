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
    // Synthetic supplier table with the same row/column relationships as the published tariff.
    private static string Page => $"""
        <table><tr><th>MODEL</th><th>{Model}</th></tr><tr><td>CONTEXT LENGTH</td><td>1M</td></tr>
        <tr><td>PRICING</td><td>1M INPUT TOKENS (CACHE HIT)</td><td>OFF-PEAK</td><td>$0.003</td></tr><tr><td>PEAK</td><td>$0.006</td></tr>
        <tr><td>1M INPUT TOKENS (CACHE MISS)</td><td>OFF-PEAK</td><td>$0.15</td></tr><tr><td>PEAK</td><td>$0.30</td></tr>
        <tr><td>1M OUTPUT TOKENS</td><td>OFF-PEAK</td><td>$0.60</td></tr><tr><td>PEAK</td><td>$1.20</td></tr></table>
        01:00 - 04:00 and 06:00 - 10:00 UTC, Monday through Friday, excluding Chinese public holidays
        """;

    [Fact]
    public void AutomaticMaximumRoundsUpUsingFullContextAndPeakPrices()
    {
        Assert.Equal(.32m, DeepSeekTestTariff.Maximum(Model, Catalog, Page));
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

    [Fact]
    public async Task CatalogImportBetweenReservationAndTelemetryKeepsTheApprovedPrice()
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
