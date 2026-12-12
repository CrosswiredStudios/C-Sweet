using CSweet.Contracts.Core;
using CSweet.Infrastructure.Finance;
using CSweet.Infrastructure.Persistence;

namespace CSweet.UnitTests;

public sealed partial class BankFeedTests
{
    [Theory]
    [InlineData("Bill", -200)]
    [InlineData("Payroll", -200)]
    [InlineData("Subscription", -200)]
    [InlineData("Invoice", 200)]
    [InlineData("Lease", 200)]
    public async Task FinanceBooksLinkExistingPostExactlyOnceAndReopenWithTheOriginalJournal(string kind, int amount)
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        using var http = new HttpClient(new AnnualWire());
        var service = new BankFeedService(db, protection, new(http), clock);
        Task<BookView> Apply(BookChange c) => service.ChangeBookAsync(org, ceo, false, "USD", c, default);
        var book = await service.ReadBookAsync(org, ceo, false, "USD", default);
        var csv = Header + $"2025-03-31,Checking,USD,{amount},Vendor payment,x\n";
        book = await Apply(Change(book, "csv") with { Csv = csv });
        var posting = Assert.Single(book.Data.Postings);
        var entry = Change(book, "post") with
        {
            Reference = posting.Reference,
            Lines = [amount < 0 ? new LedgerLine("Payroll", 200, 0) : new LedgerLine("Sales", 0, 200)]
        };
        book = await Apply(entry);
        var task = Change(book, "item", "Monthly") with { Kind = kind, Amount = 200, RepeatMonths = 1 };
        book = await Apply(task);
        var other = Change(book, "item", "Other") with { Kind = kind, Amount = 200 };
        book = await Apply(other);
        var payment = Assert.Single(BookAnalysis.SettlementCandidates(book.Data, book.Data.Items.First()));
        Assert.Equal(entry.RequestId, payment.Entry);
        if (amount < 0)
        {
            var purpose = kind == "Payroll" ? FinanceHandoffs.Payroll : FinanceHandoffs.Payments;
            var packet = FinanceHandoffs.Prepare(book, false, new(book.Revision, 2025, purpose, [task.RequestId]));
            Assert.Contains(packet.Checks, message => message.Contains("already posted bank debit"));
        }
        var link = Change(book, "link-settlement") with { Target = task.RequestId, Reference = payment.Entry.ToString("N") };
        var linked = await Apply(link);
        await using var restarted = new CSweetDbContext(options);
        var fresh = new BankFeedService(restarted, protection, new(http), clock);
        var replay = await fresh.ChangeBookAsync(org, ceo, false, "USD", link, default);
        Assert.Equal(linked.Revision, replay.Revision);
        Assert.Equal(entry.RequestId, Assert.Single(replay.Data.Journal).Id);
        Assert.Equal(new SettlementLink(entry.RequestId, link.RequestId), Assert.Single(replay.Data.SettlementLinks).Value);
        Assert.Equal(March.AddMonths(1), Assert.Single(replay.Data.Items, item => item.Id == link.RequestId).Date);
        Assert.Single(replay.Data.Events, e => e.RequestId == link.RequestId);
        Assert.Equal(amount, BookAnalysis.Report(replay.Data, March, March).Cash);
        Assert.Empty(BookAnalysis.Pending(replay.Data));
        await Assert.ThrowsAsync<ArgumentException>(() => Apply(link with
        {
            RequestId = Guid.NewGuid(), Revision = linked.Revision, Target = other.RequestId
        }));
        book = await Apply(Change(linked, "unlink-settlement") with { Target = task.RequestId });
        Assert.Empty(book.Data.SettlementLinks);
        Assert.Equal(2, book.Data.Items.Count);
        Assert.Single(book.Data.Journal);
        book = await Apply(link with { Revision = book.Revision, RequestId = Guid.NewGuid() });
        book = await Apply(Change(book, "reverse", "Wrong account") with { Target = entry.RequestId });
        Assert.Empty(book.Data.SettlementLinks);
        Assert.All(book.Data.Items, i => Assert.False(i.Done));
        Assert.Equal(2, book.Data.Items.Count);
        Assert.Equal(posting.Reference, Assert.Single(BookAnalysis.Pending(book.Data)).Reference);
        Assert.Equal(0, BookAnalysis.Report(book.Data, March, March).Cash);
        await Assert.ThrowsAsync<ArgumentException>(() => Apply(link with { Revision = book.Revision, RequestId = Guid.NewGuid() }));
    }

    [Fact]
    public async Task FinanceBooksRejectWrongDirectionUnitAmountSplitsAndLockedPayments()
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        using var http = new HttpClient(new AnnualWire());
        var service = new BankFeedService(db, protection, new(http), clock);
        Task<BookView> Apply(BookChange c) => service.ChangeBookAsync(org, ceo, false, "USD", c, default);
        var b = await service.ReadBookAsync(org, ceo, false, "USD", default);
        b = await Apply(Change(b, "item", "Studio") with { Kind = "Business" });
        var bill = Change(b, "item", "Venue") with { Kind = "Bill", Unit = "Studio", Amount = 200 };
        b = await Apply(bill);
        b = await Apply(Change(b, "csv") with
        {
            Csv = Header + "2025-03-31,Checking,USD,-200,One,one\n2025-03-31,Checking,USD,-200,Split,two\n"
        });
        var first = b.Data.Postings.First();
        var single = Change(b, "post") with { Reference = first.Reference, Lines = [new("Rent", 200, 0, "Studio")] };
        b = await Apply(single);
        var split = Change(b, "post") with
        {
            Reference = b.Data.Postings.Last().Reference,
            Lines = [new("Rent", 100, 0, "Studio"), new("Supplies", 100, 0, "Studio")]
        };
        b = await Apply(split);
        var item = b.Data.Items.Single(i => i.Id == bill.RequestId);
        Assert.Single(BookAnalysis.SettlementCandidates(b.Data, item));
        Assert.Empty(BookAnalysis.SettlementCandidates(b.Data, item with { Kind = "Invoice" }));
        Assert.Empty(BookAnalysis.SettlementCandidates(b.Data, item with { Unit = null }));
        Assert.Empty(BookAnalysis.SettlementCandidates(b.Data, item with { Amount = 199 }));
        BookChange Link(Guid id) => Change(b, "link-settlement") with { Target = item.Id, Reference = id.ToString("N") };
        await Assert.ThrowsAsync<ArgumentException>(() => Apply(Link(split.RequestId)));
        var stale = Link(single.RequestId);
        b = await Apply(Change(b, "reconcile") with { Account = first.CashAccount, Amount = -400 });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Apply(stale));
        await Assert.ThrowsAsync<ArgumentException>(() => Apply(Link(single.RequestId)));
        Assert.Empty((await service.ReadBookAsync(org, ceo, false, "USD", default)).Data.SettlementLinks);
    }
}
