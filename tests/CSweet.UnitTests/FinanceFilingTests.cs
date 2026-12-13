using CSweet.Contracts.Core;
using CSweet.Infrastructure.Finance;
using CSweet.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace CSweet.UnitTests;

public sealed partial class BankFeedTests
{
    [Fact]
    public async Task FinanceBooksKeepMultipleBusinessFilingHistoriesIndependentAfterRestart()
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        clock.Now = new DateTimeOffset(2027, 3, 20, 12, 0, 0, TimeSpan.Zero);
        using var http = new HttpClient(new AnnualWire());
        var service = new BankFeedService(db, protection, new(http), clock);
        var book = await service.ReadBookAsync(org, ceo, false, "USD", default);
        BookChange Record(string? alias, string outcome = "Submitted", string area = "US") =>
            new(book.Revision, Guid.NewGuid(), "record-filing", new DateOnly(2027, 3, 10),
                Target: FilingLog.For(book.Data, 2026, area, alias).LastOrDefault()?.Request)
                { Filing = new(2026, area, outcome) { Entity = alias } };
        Task<BookView> Apply(BookChange command) => service.ChangeBookAsync(org, ceo, false, "USD", command, default);
        Assert.DoesNotContain("Entity", JsonSerializer.Serialize(Record(null).Filing));
        foreach (var invalid in new[] { "", "North", "123456789", "one two", "a/b", new string('a', 21) })
            await Assert.ThrowsAsync<ArgumentException>(() => Apply(Record(invalid)));
        var personal = await service.ReadBookAsync(org, owner, true, "USD", default);
        var north = Record("north");
        await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeBookAsync(org, owner, true, "USD",
            north with { Revision = personal.Revision }, default));
        book = await Apply(north);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Apply(north with { Filing = north.Filing! with { Entity = "south" } }));
        book = await Apply(Record("south"));
        book = await Apply(Record("north", area: "CA"));
        book = await Apply(Record(null));
        await Assert.ThrowsAsync<ArgumentException>(() => Apply(Record("south", "Accepted") with { Target = north.RequestId }));
        book = await Apply(Record("north", "Rejected"));
        book = await Apply(Record("south", "Accepted"));
        book = await Apply(Record("north", "Resubmitted"));
        book = await Apply(Record("north", "Undo"));
        await using var db2 = new CSweetDbContext(options);
        var fresh = new BankFeedService(db2, protection, new(http), clock);
        book = await fresh.ChangeBookAsync(org, ceo, false, "USD", north, default);
        Assert.Equal(new[] { "Submitted", "Rejected" }, FilingLog.For(book.Data, 2026, "US", "north").Select(x => x.Report.Outcome));
        Assert.Equal("Accepted", FilingLog.For(book.Data, 2026, "US", "south").Last().Report.Outcome);
        Assert.Single(FilingLog.For(book.Data, 2026, "US"));
        Assert.Single(FilingLog.For(book.Data, 2026, "CA", "north"));
        Assert.Equal(8, book.Data.Events.Count);
    }

    [Fact]
    public async Task FinanceBooksKeepFederalAndStateAcknowledgementsSeparateAcrossRetryAndCorrection()
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        clock.Now = new DateTimeOffset(2027, 3, 20, 12, 0, 0, TimeSpan.Zero);
        using var http = new HttpClient(new AnnualWire());
        var service = new BankFeedService(db, protection, new(http), clock);
        var book = await service.ReadBookAsync(org, owner, true, "USD", default);
        var day = new DateOnly(2027, 3, 10);
        BookChange Record(string area, string action, int days = 0) =>
            new(book.Revision, Guid.NewGuid(), "record-filing", day.AddDays(days),
                Target: FilingLog.For(book.Data, 2026, area).LastOrDefault()?.Request)
                { Filing = new(2026, area, action) };
        Task<BookView> Apply(BookChange command) => service.ChangeBookAsync(org, owner, true, "USD", command, default);

        var original = Record("US", FilingLog.Submitted);
        Assert.DoesNotContain("Filing", JsonSerializer.Serialize(Change(book, "jurisdictions")));
        await Assert.ThrowsAsync<ArgumentException>(() => Apply(Record("US", FilingLog.Accepted)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.ChangeBookAsync(org, owner, false, "USD", original, default));
        book = await Apply(original);
        await using var db2 = new CSweetDbContext(options);
        var restarted = new BankFeedService(db2, protection, new(http), clock);
        book = await restarted.ChangeBookAsync(org, owner, true, "USD", original, default);
        Assert.Single(book.Data.FilingHistory);
        Assert.Equal(original.RequestId, Assert.Single(book.Data.Events).RequestId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Apply(original with { Filing = new(2026, "CA", "Submitted") }));
        await Assert.ThrowsAsync<ArgumentException>(() => Apply(Record("US", FilingLog.Submitted)));
        await Assert.ThrowsAsync<ArgumentException>(() => Apply(Record("US", FilingLog.Accepted, -1)));
        book = await Apply(Record("US", FilingLog.Rejected, 1));
        var stale = Record("US", FilingLog.Resubmitted, 3);
        book = await Apply(Record("PA", FilingLog.Submitted));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Apply(stale));
        await Assert.ThrowsAsync<ArgumentException>(() => Apply(Record("US", FilingLog.Accepted, 2)));
        book = await Apply(Record("US", FilingLog.Resubmitted, 3));
        book = await Apply(Record("US", FilingLog.Accepted, 4));
        await Assert.ThrowsAsync<ArgumentException>(() => Apply(Record("US", FilingLog.Submitted, 5)));
        Assert.Equal("Submitted", FilingLog.For(book.Data, 2026, "PA").Single().Report.Outcome);
        Assert.Empty(FilingLog.For(book.Data, 2025, "US"));
        var correction = Record("US", FilingLog.Undo);
        await Assert.ThrowsAsync<ArgumentException>(() => Apply(correction with { Target = original.RequestId }));
        book = await Apply(correction);
        book = await Apply(correction);
        Assert.Equal(new[] { "Submitted", "Rejected", "Resubmitted" },
            FilingLog.For(book.Data, 2026, "US").Select(e => e.Report.Outcome));
        Assert.Equal(6, book.Data.Events.Count);
        Assert.Empty(book.Data.Journal);
        Assert.Empty(book.Data.Items);
        Assert.Empty((await restarted.ReadBookAsync(org, ceo, false, "USD", default)).Data.FilingHistory);
    }

    [Theory]
    [InlineData(2026,"XX","Submitted","USD",2027)]
    [InlineData(2026,"PA","Submitted","EUR",2027)]
    [InlineData(2026,"US","Send","USD",2027)]
    [InlineData(2026,"US","Rejected","USD",2027)]
    [InlineData(2026,"US","Undo","USD",2027)]
    [InlineData(2026,"US","Submitted","USD",2026)]
    [InlineData(2026,"US","Submitted","USD",2028)]
    [InlineData(2027,"US","Submitted","USD",2027)]
    public async Task FinanceBooksRejectUnsupportedFilingEvents(int year, string area, string status, string currency, int when)
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        clock.Now = new DateTimeOffset(2027, 3, 20, 12, 0, 0, TimeSpan.Zero);
        using var http = new HttpClient(new AnnualWire());
        var service = new BankFeedService(db, protection, new(http), clock);
        var book = await service.ReadBookAsync(org, ceo, false, currency, default);
        var command = Change(book,"record-filing") with { Date = new(when,1,1), Filing = new(year, area, status) };
        await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeBookAsync(org, ceo, false, currency, command, default));
        Assert.Empty((await service.ReadBookAsync(org, ceo, false, currency, default)).Data.Events);
    }
}

public sealed partial class BankAccountsRenderingTests
{
    [Fact]
    public async Task FinanceWorkspaceOffersGovernmentSitesAndRecordsOnlyExplicitOwnerReports()
    {
        var book = new BookView(Guid.NewGuid(), "USD", new(2026,12,12), new BookData());
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new ChatEvents(services, services.GetRequiredService<ILoggerFactory>());
        var records = new List<BookChange>();
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            int id = await renderer.OpenFiling(book, 2026, true, records.Add);
            Assert.Contains(renderer.Sites(id), href => href.EndsWith("/free-file-fillable-forms"));
            var direct = 0;
            foreach (string code in FinanceHandoffs.Jurisdictions.Where(c => c != "US"))
            {
                await renderer.Select(id, 0, code);
                var pages = renderer.Sites(id);
                Assert.NotEmpty(pages);
                foreach (var page in pages)
                {
                    var uri = new Uri(page);
                    Assert.Equal("https", uri.Scheme);
                    Assert.Empty(uri.Query);
                    Assert.Empty(uri.UserInfo);
                    Assert.DoesNotContain(book.Revision.ToString(), page);
                    if (!page.Contains("irs.gov") && code is not ("AS" or "VI" or "GU" or "MP" or "PR")) direct++;
                }
                if (code == "PA") Assert.Contains(pages, href => new Uri(href).Host == "www.pa.gov");
            }
            Assert.Equal(23, direct);
            int business = await renderer.OpenFiling(book, 2025, false, records.Add);
            Assert.Contains(renderer.Sites(business), href => href.Contains("business-and-self-employed"));
            Assert.DoesNotContain(renderer.Sites(business), href => href.Contains("free-file"));
            var destinations = new HashSet<string>();
            foreach (string area in FinanceHandoffs.Jurisdictions.Where(c => c != "US"))
            {
                await renderer.Select(business, 0, area);
                Assert.True(destinations.Add(renderer.Sites(business)[0]));
            }
            Assert.Equal(56, destinations.Count);
            Assert.Contains("https://www.irs.gov/businesses/small-businesses-self-employed/new-york", destinations);
            await renderer.Select(business, 0, "CA");
            Assert.DoesNotContain(renderer.Sites(business), href => href.Contains("calfile"));
            int prior = await renderer.OpenFiling(book, 2023, true, records.Add);
            Assert.DoesNotContain(renderer.Sites(prior), href => href.Contains("free-file"));
            await renderer.Select(business, 1, "Submitted");
            await renderer.Select(business, 2, "2026-04-01");
            await renderer.Select(business, 3, true);
            Assert.Empty(records);
            await renderer.Click(business, "Save to my log");
            var report = Assert.Single(records);
            Assert.Equal(new FilingReport(2025,"CA","Submitted"), report.Filing);
            Assert.Equal(new DateOnly(2026,4,1), report.Date);
            Assert.Equal(book.Revision, report.Revision);
            book.Data.FilingHistory.Add(new(report.RequestId, report.Date, report.Filing!));
            await renderer.OpenFiling(book with {Revision = Guid.NewGuid()}, 2025, false, records.Add, business);
            Assert.True(renderer.Shows(business, "Awaiting a response"));
            await renderer.Select(business, 1, "Accepted");
            await renderer.Select(business, 0, "US");
            Assert.Single(records);
            await renderer.Select(business, 0, "North", "oninput");
            await renderer.Select(business, 1, "Submitted");
            await renderer.Select(business, 2, "2026-04-02");
            await renderer.Select(business, 3, true);
            await renderer.Select(business, 0, "South", "oninput");
            Assert.False(renderer.Shows(business, "Save to my log"));
            await renderer.Select(business, 1, "Submitted");
            await renderer.Select(business, 2, "2026-04-03");
            await renderer.Select(business, 3, true);
            await renderer.Click(business, "Save to my log");
            Assert.Equal("south", records.Last().Filing?.Entity);
            Assert.Equal(2, records.Count);
        });
    }
}
