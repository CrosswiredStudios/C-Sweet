using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Finance;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class BankFeedTests
{
    [Fact]
    public async Task FinanceWorkspaceProtectsReceiptsAcrossRestartAndRejectsStaleOrCrossScopeChanges()
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        using var client = new HttpClient(new AnnualWire());
        var service = new BankFeedService(db, protection, new(client), clock);
        var imported = await service.ImportPersonalAsync(org, owner, new(Guid.Empty, 2025, Header + Record), default);
        var query = new FinanceQuery("2025-03", "USD", Revision: imported.Revision);
        var view = await service.WorkspaceAsync(org, owner, true, query, default);
        var row = Assert.Single(view.Postings);
        Assert.False(view.Accounts.Single().Shared);
        Assert.Null(view.Report!.Balance);
        Assert.Null(view.Report.Forecast);
        Assert.Equal(11, view.MissingMonths.Length);
        var receipt = "%PDF-1.4 sample"u8.ToArray();
        var change = new FinanceChange(view.Revision, row.Reference, new("Medical", true, "=private note"), receipt);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdatePostingAsync(org, ceo, true, change, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.UpdatePostingAsync(org, owner, false, change, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdatePostingAsync(org, owner, true, change with { Receipt = [1, 2] }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdatePostingAsync(org, owner, true,
            change with { Review = new("Transfer", true, "") }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdatePostingAsync(org, owner, true,
            change with { Review = new("Medical", true, "", Guid.NewGuid(), Guid.NewGuid()) }, default));
        await service.UpdatePostingAsync(org, owner, true, change, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdatePostingAsync(org, owner, true, change, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.WorkspaceCsvAsync(org, owner, true, query, default));
        await using var next = new CSweetDbContext(options);
        var encrypted = await next.Set<FinanceRecord>().SingleAsync();
        Assert.DoesNotContain("private note", encrypted.ProtectedReview);
        Assert.False(receipt.SequenceEqual(encrypted.ProtectedReceipt!));
        var resumed = new BankFeedService(next, protection, new(client), clock);
        var reviewed = await resumed.WorkspaceAsync(org, owner, true, new(Filter: "tax", Search: "Private"), default);
        Assert.Equal(1, reviewed.Matches);
        Assert.Equal(15.27m, reviewed.Report!.Expenses);
        Assert.Equal(0, reviewed.Report.Unreviewed);
        Assert.Equal("Medical", reviewed.Postings.Single().Review!.Category);
        Assert.Contains("'=private note", await resumed.WorkspaceCsvAsync(org, owner, true, query with { Revision = reviewed.Revision }, default));
        Assert.Equal(receipt, (await resumed.ReceiptAsync(org, owner, true, row.Reference, reviewed.Revision, default)).Content);
        await Assert.ThrowsAsync<InvalidOperationException>(() => resumed.ReceiptAsync(org, ceo, true, row.Reference, reviewed.Revision, default));
        await resumed.UpdatePostingAsync(org, owner, true, change with { Revision = reviewed.Revision, Receipt = null, RemoveReceipt = true }, default);
        var current = await resumed.WorkspaceAsync(org, owner, true, new(), default);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => resumed.ReceiptAsync(org, owner, true, row.Reference, current.Revision, default));
        var replacement = await resumed.ImportPersonalAsync(org, owner, new(current.Revision, 2025, Header + Record.Replace("15.27", "25.99")), default);
        var replaced = await resumed.WorkspaceAsync(org, owner, true, new(), default);
        Assert.Null(replaced.Postings.Single().Review);
        await resumed.DisconnectPersonalAsync(org, owner, replacement.Revision, default);
        Assert.Empty(await next.Set<FinanceRecord>().ToListAsync());
    }

    [Fact]
    public async Task FinanceWorkspaceDrillsIntoExactCategoriesAndExportsAllMatchingPagesPerCurrency()
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        using var client = new HttpClient(new AnnualWire());
        var service = new BankFeedService(db, protection, new(client), clock);
        string data = Header + Record + Record.Replace("03-25", "02-25").Replace(",a\n", ",b\n") +
            "2025-03-12,Savings,EUR,999,Interest,e\n2025-03-11,Checking,USD,350,Deposit,d\n" +
            "2025-03-01,Checking,USD,-500,Transfer,x\n" +
            string.Concat(Enumerable.Range(0, 45).Select(i => $"2025-03-02,Checking,USD,-10,Store,{i}\n"));
        await service.ImportPersonalAsync(org, owner, new(Guid.Empty, 2025, data), default);
        var q = new FinanceQuery("2025-03", "USD");
        Task<FinanceWorkspace> Read(FinanceQuery query) => service.WorkspaceAsync(org, owner, true, query, default);
        var v = await Read(q);
        Assert.Equal(48, v.Matches);
        Assert.Equal(40, v.Postings.Length);
        Assert.Equal(965.27m, v.Report!.Out);
        Assert.Equal(350m, v.Report.In);
        Assert.Equal(15.27m, v.Report.PriorOut);
        Assert.Equal(1, v.Report.Recurring);
        Assert.Equal(1, v.Report.Unusual);
        Assert.Equal(999, (await Read(q with { Currency = "EUR" })).Report!.In);
        var second = await Read(q with { Offset = 40, Revision = v.Revision });
        Assert.Equal(8, second.Postings.Length);
        Assert.Empty(second.Postings.Select(x => x.Reference).Intersect(v.Postings.Select(x => x.Reference)));
        var csv = await service.WorkspaceCsvAsync(org, owner, true, q with { Search = "store", Revision = v.Revision }, default);
        Assert.Equal(46, csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.DoesNotContain("999,\"Interest", csv);
        var unusual = (await Read(q with { Filter = "unusual" })).Postings.Single();
        await service.UpdatePostingAsync(org, owner, true, new(v.Revision, unusual.Reference, new("Transfer", false, "")), default);
        var transfers = await Read(q with { Category = "Transfer" });
        Assert.Equal(unusual.Reference, transfers.Postings.Single().Reference);
        Assert.Equal(500, transfers.Report!.TransfersOut);
        Assert.Equal(0, transfers.Report.Expenses);
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateBudgetAsync(org, owner, true, new(transfers.Revision, "USD", 1.009m), default));
        await service.UpdateBudgetAsync(org, owner, true, new(transfers.Revision, "USD", 800m), default);
        Assert.Equal(800, (await Read(q)).Report!.Budget);
        Assert.Null((await Read(q with { Currency = "EUR" })).Report!.Budget);
        Assert.Null((await Read(q with { Month = "all" })).Report!.Budget);
        Assert.Null((await Read(q with { Account = unusual.Account })).Report!.Budget);
    }

    [Fact]
    public async Task FinanceWorkspaceShowsOwnerCashBeforeSharingAndSuppressesStaleForecasts()
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        using var client = new HttpClient(new Wire(clock));
        var service = new BankFeedService(db, protection, new(client), clock);
        Assert.True((await service.DirectoryAsync(org, ceo, default)).CanViewBusiness);
        Assert.False((await service.DirectoryAsync(org, owner, default)).CanViewBusiness);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.DirectoryAsync(org, cfo, default));
        await service.ConnectAsync(org, ceo, Setup, default);
        var q = new FinanceQuery(Currency: "USD");
        var view = await service.WorkspaceAsync(org, ceo, false, q, default);
        Assert.Equal(40, view.Report!.Balance);
        Assert.Equal(2.01m, view.Report.Out);
        Assert.True(view.Partial);
        Assert.Null(view.Report.PriorOut);
        Assert.All(view.Accounts, a => Assert.False(a.Shared));
        Assert.NotNull(view.Report.Forecast);
        Assert.NotNull(view.Report.Runway);
        Assert.Empty((await service.WorkspaceAsync(org, ceo, true, new(), default)).Accounts);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.WorkspaceAsync(org, owner, false, q, default));
        clock.Now = clock.Now.AddDays(3);
        var stale = await service.WorkspaceAsync(org, ceo, false, q, default);
        Assert.Null(stale.Report!.Forecast);
        Assert.Null(stale.Report.Runway);
    }
}
