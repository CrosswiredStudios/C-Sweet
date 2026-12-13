using CSweet.Contracts.Core;
using CSweet.Infrastructure.Finance;
using CSweet.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace CSweet.UnitTests;

public sealed partial class BankFeedTests
{
    private sealed class ProviderWire(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, message.Method);
            Assert.Equal("https", message.RequestUri!.Scheme);
            Assert.Null(message.Content);
            Assert.DoesNotContain("secret", message.RequestUri.AbsoluteUri);
            return Task.FromResult(respond(message, ++Calls));
        }
    }

    private FinanceProviderClient Connect(HttpClient http, string mode = "Live", Guid? gusto = null)
    {
        var section = $"CSweet:Finance:Providers:{org:N}";
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{section}:Stripe:Mode"] = mode,
            [$"{section}:Stripe:AccessToken"] = mode == "Live" ? "rk_live_secret" : "rk_test_secret",
            [$"{section}:Gusto:Mode"] = mode,
            [$"{section}:Gusto:AccessToken"] = "secret",
            [$"{section}:Gusto:CompanyId"] = gusto?.ToString()
        }).Build();
        return new(http, settings);
    }

    private static HttpResponseMessage Payout(string id, int cents = 12500, bool live = true,
        bool more = false, string status = "paid", string currency = "usd") =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(new
        {
            @object = "list", has_more = more,
            data = new[] { new { @object = "payout", id, amount = cents, arrival_date = 1743379200L, status,
                currency, livemode = live, destination = "private-account", metadata = new { note = "sensitive" } } }
        }) };

    [Fact]
    public async Task FinanceBooksStripeRechecksTheProviderAndRestartsWithoutASecondMatch()
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        bool changed = false;
        var wire = new ProviderWire((message, _) =>
        {
            Assert.Equal("api.stripe.com", message.RequestUri!.Host);
            Assert.Equal("/v1/payouts", message.RequestUri.AbsolutePath);
            Assert.Equal("Basic", message.Headers.Authorization!.Scheme);
            Assert.Contains("arrival_date", message.RequestUri.Query);
            return message.RequestUri.Query.Contains("starting_after=po_first")
                ? Payout("po_second", status: "failed") : Payout("po_first", changed ? 12400 : 12500, more:true);
        });
        using var http = new HttpClient(wire);
        var client = Connect(http);
        var banks = new BankFeedService(db, protection, new(http), clock);
        Task<BookView> Apply(BookChange c) => banks.ChangeBookAsync(org, ceo, false, "USD", c, default);
        var book = await banks.ReadBookAsync(org, ceo, false, "USD", default);
        book = await Apply(Change(book, "csv") with {Csv = Header + "2025-03-31,Checking,USD,125,Deposit,pay1\n"});
        var post = Change(book, "post") with {Reference = book.Data.Postings.Single().Reference, Lines = [new("Sales", 0, 125)]};
        book = await Apply(post);
        var period = new ProviderPeriod("Stripe", 2025, 3, book.Revision);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => banks.ProviderReportAsync(org, owner, false, "USD", period, client, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => banks.ProviderReportAsync(org, ceo, true, "USD", period, client, default));
        await Assert.ThrowsAsync<ArgumentException>(() => banks.ProviderReportAsync(org, ceo, false, "EUR", period, client, default));
        Assert.Equal(0, wire.Calls);
        var report = await banks.ProviderReportAsync(org, ceo, false, "USD", period, client, default);
        Assert.Equal(2, wire.Calls);
        var movement = Assert.Single(report.Rows);
        Assert.Equal(125m, movement.Amount);
        Assert.Equal(March, movement.Date);
        Assert.Equal(1, report.Excluded);
        Assert.DoesNotContain("sensitive", JsonSerializer.Serialize(report));
        Assert.DoesNotContain("private-account", JsonSerializer.Serialize(report));
        var click = new ProviderMatchRequest(period, Guid.NewGuid(), movement, post.RequestId);
        using var sandbox = new HttpClient(new ProviderWire((_, _) => Payout("po_first", live: false)));
        var preview = Connect(sandbox, "Test");
        var demo = await banks.ProviderReportAsync(org, ceo, false, "USD", period, preview, default);
        Assert.False(demo.Live);
        Assert.Equal(movement, Assert.Single(demo.Rows));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            banks.MatchProviderAsync(org, ceo, false, "USD", click, preview, default));
        Assert.Empty((await banks.ReadBookAsync(org, ceo, false, "USD", default)).Data.ProviderMatches);
        Task<BookView> Match(ProviderMatchRequest req) => banks.MatchProviderAsync(org, ceo, false, "USD", req, client, default);
        changed = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Match(click));
        changed = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Match(click with {Movement = movement with {Hint = "forged"}}));
        var accepted = await Match(click);
        Assert.Single(accepted.Data.Journal);
        Assert.Equal(post.RequestId, Assert.Single(accepted.Data.ProviderMatches).Journal);
        Assert.Equal(125m, BookAnalysis.Report(accepted.Data, March, March).Cash);
        int atCommit = wire.Calls;
        await using var second = new CSweetDbContext(options);
        var fresh = new BankFeedService(second, protection, new(http), clock);
        var replay = await fresh.MatchProviderAsync(org, ceo, false, "USD", click, client, default);
        Assert.Equal(accepted.Revision, replay.Revision);
        Assert.Single(replay.Data.Events, e => e.RequestId == click.RequestId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Match(click with { Journal = Guid.NewGuid() }));
        await Assert.ThrowsAsync<ArgumentException>(() => Match(click with { RequestId = Guid.NewGuid(),
            Period = period with { Revision = accepted.Revision } }));
        Assert.Equal(atCommit, wire.Calls);
        var unlinked = await Apply(Change(accepted, "unlink-provider") with { Target = click.RequestId });
        Assert.Empty(unlinked.Data.ProviderMatches);
        Assert.Single(unlinked.Data.Journal);
        accepted = await Match(click with {RequestId = Guid.NewGuid(), Period = period with { Revision = unlinked.Revision }});
        var reversed = await Apply(Change(accepted, "reverse", "Correction") with {Target = post.RequestId});
        Assert.Empty(reversed.Data.ProviderMatches);
        Assert.Empty(ProviderReconciliation.BankEntries(reversed.Data));
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("inconsistent")]
    [InlineData("wrong-company")]
    [InlineData("incomplete")]
    [InlineData("duplicate")]
    [InlineData("fractional-cent")]
    public async Task FinanceBooksGustoValidatesPayrollComponentsAndPagination(string scenario)
    {
        var company = Guid.NewGuid();
        var payroll = Guid.NewGuid();
        var wire = new ProviderWire((message, page) =>
        {
            Assert.Equal("api.gusto-demo.com", message.RequestUri!.Host);
            Assert.Equal($"/v1/companies/{company}/payrolls", message.RequestUri.AbsolutePath);
            Assert.Contains("page=" + page, message.RequestUri.Query);
            Assert.Equal("Bearer", message.Headers.Authorization!.Scheme);
            Assert.Equal("2026-02-01", message.Headers.GetValues("X-Gusto-API-Version").Single());
            var response = new HttpResponseMessage(HttpStatusCode.OK) {Content = JsonContent.Create(new[]
            {
                new { uuid = page == 1 || scenario == "duplicate" ? payroll : Guid.NewGuid(),
                    company_uuid = scenario == "wrong-company" ? Guid.NewGuid() : company, check_date = "2025-03-31",
                    processed = true, off_cycle = false, employee_compensations = "private-wages",
                    totals = new { company_debit = scenario == "inconsistent" ? "501.99" : "500.00",
                        net_pay_debit = scenario == "fractional-cent" ? "350.001" : "350.00", tax_debit = "130.00",
                        reimbursement_debit = "15.00", child_support_debit = "5.00" } }
            })};
            if (scenario != "incomplete") response.Headers.Add("X-Total-Pages", "2");
            return response;
        });
        using var http = new HttpClient(wire);
        var client = Connect(http, "Test", company);
        Task<ProviderReport> Load() => client.ReadAsync(org, new("Gusto", 2025, 3, Guid.Empty), March, default);
        if (scenario != "valid")
        {
            var error = await Assert.ThrowsAsync<ArgumentException>(Load);
            Assert.DoesNotContain("private-wages", error.Message);
            return;
        }
        var report = await Load();
        Assert.False(report.Live);
        Assert.Equal(-1000m, report.Rows.Sum(r => r.Amount));
        Assert.Equal(8, report.Rows.Select(r => r.Key).Distinct().Count());
        Assert.DoesNotContain("private-wages", JsonSerializer.Serialize(report));
        Assert.DoesNotContain(company.ToString(), JsonSerializer.Serialize(report));
        var debit = report.Rows.First();
        var bank = new PostedPayment(Guid.NewGuid(), March.AddDays(-7), "Checking", "Payroll", "ACH", -350, null);
        Assert.True(ProviderReconciliation.Matches(debit, bank));
        Assert.False(ProviderReconciliation.Matches(debit, bank with { Date = March.AddDays(-8) }));
        Assert.False(ProviderReconciliation.Matches(debit, bank with { Amount = 350 }));
    }

    [Theory]
    [InlineData("unauthorized")]
    [InlineData("redirect")]
    [InlineData("limited")]
    [InlineData("duplicate")]
    [InlineData("wrong-mode")]
    [InlineData("invalid")]
    public async Task FinanceBooksProviderFailuresNeverLeakCredentialsOrReturnPartialReports(string scenario)
    {
        var wire = new ProviderWire((_, page) => scenario switch
        {
            "unauthorized" => new(HttpStatusCode.Unauthorized) {Content = new StringContent("private-secret")},
            "redirect" => new(HttpStatusCode.Redirect),
            "limited" => new(HttpStatusCode.TooManyRequests),
            "duplicate" => Payout("po_abc", more:true),
            "wrong-mode" => Payout("po_abc", live:false),
            _ => page == 1 ? Payout("po_abc", more:true) : new(HttpStatusCode.OK) {Content = new StringContent("bad")}
        });
        using var http = new HttpClient(wire);
        var client = Connect(http);
        var request = new ProviderPeriod("Stripe", 2025, 3, Guid.NewGuid());
        await Assert.ThrowsAsync<ArgumentException>(() => client.ReadAsync(Guid.NewGuid(), request, March, default));
        Assert.Equal(0, wire.Calls);
        var error = await Assert.ThrowsAsync<ArgumentException>(() => client.ReadAsync(org, request, March, default));
        Assert.DoesNotContain("secret", error.Message);
        Assert.InRange(wire.Calls, 1, 2);
    }
}
