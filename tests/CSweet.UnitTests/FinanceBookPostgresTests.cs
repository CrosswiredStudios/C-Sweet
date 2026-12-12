using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Finance;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CSweet.UnitTests;

public sealed partial class BankFeedTests
{
    private sealed class FinancePostgresFactAttribute : FactAttribute
    {
        public FinancePostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_FINANCE_TEST_POSTGRES")))
                Skip = "Run scripts/Test-FinancePostgres.ps1 to use a disposable local database.";
        }
    }

    [FinancePostgresFact]
    public async Task FinanceBooksUpgradeAndDeliverExactlyOnceWithCompetingWriters()
    {
        var connection = Environment.GetEnvironmentVariable("CSWEET_FINANCE_TEST_POSTGRES")!;
        var target = new NpgsqlConnectionStringBuilder(connection);
        Assert.Equal("finance_validation",target.Database);
        Assert.Equal("127.0.0.1",target.Host);
        var settings = new DbContextOptionsBuilder<CSweetDbContext>().UseNpgsql(connection).Options;
        await using var first = new CSweetDbContext(settings);
        Assert.Empty(await first.Database.GetAppliedMigrationsAsync());
        await first.GetService<IMigrator>().MigrateAsync("20261212234000_FinanceBooks");
        var account = Reviewer("owner@example.test");
        var accountant = Reviewer("guest@example.test");
        first.AddRange(account, accountant, new Organization {Id=org, Name="Test only"},
            new OrganizationUser {Id=owner,ApplicationUserId=account.Id,OrganizationId=org,DisplayName="Tester"});
        await first.SaveChangesAsync();

        // A pre-upgrade encrypted book must still be readable after the queue is added.
        var book = new FinanceBook {OrganizationId=org,MemberKey=owner,Currency="USD",Revision=Guid.NewGuid()};
        var key = protection.CreateProtector("CSweet.Books.v1").CreateProtector(org.ToString("N"))
            .CreateProtector(owner.ToString("N")).CreateProtector("USD").CreateProtector("state");
        book.Payload=key.Protect("{}"u8.ToArray());
        first.Add(book);
        await first.SaveChangesAsync();
        first.ChangeTracker.Clear();
        await first.Database.MigrateAsync();
        Assert.Empty(await first.Database.GetPendingMigrationsAsync());
        using var client = new HttpClient(new AnnualWire());
        var service = new BankFeedService(first,protection,new(client),clock);
        var view = await service.ReadBookAsync(org,owner,true,"USD",default);
        Assert.Equal(book.Revision,view.Revision);
        var due = new BookChange(view.Revision,Guid.NewGuid(),"item",view.Today,"Synthetic bill",45,Kind:"Bill");
        view = await service.ChangeBookAsync(org,owner,true,"USD",due,default);
        var subscribe = new BookChange(view.Revision,Guid.NewGuid(),"reminders",view.Today,Kind:"On");
        await using var second = new CSweetDbContext(settings);
        var fresh = new BankFeedService(second,protection,new(client),clock);
        async Task<bool> Submit(BankFeedService handler, BookChange change)
        {
            try { await handler.ChangeBookAsync(org,owner,true,"USD",change,default); return true; }
            catch (Exception e) when (e is DbUpdateException or InvalidOperationException) { return false; }
        }
        var results = await Task.WhenAll(Submit(service,subscribe),Submit(fresh,subscribe with {RequestId=Guid.NewGuid()}));
        Assert.Single(results, ok=>ok);
        first.ChangeTracker.Clear();
        second.ChangeTracker.Clear();
        await Task.WhenAll(service.ActivateDueRemindersAsync(default),fresh.ActivateDueRemindersAsync(default));
        Assert.Single(await fresh.FinanceAlertsAsync(org,owner,default));
        view=await service.ReadBookAsync(org,owner,true,"USD",default);
        Assert.Single(view.Data.Events,e=>e.Action=="reminders");
        var pairing=await fresh.CreatePairingAsync(accountant.Id,default);
        var share=new BookChange(view.Revision,Guid.NewGuid(),"external-review",view.Today,"Synthetic",view.Today.Year,
            pairing.Email,Reference:pairing.Code);
        view=await service.ChangeBookAsync(org,owner,true,"USD",share,default);
        Assert.Single(await fresh.ExternalReviewsAsync(accountant.Id,default));
        await service.ChangeBookAsync(org,owner,true,"USD",
            new(view.Revision,Guid.NewGuid(),"revoke-external",view.Today,Target:share.RequestId),default);
        Assert.Empty(await fresh.ExternalReviewsAsync(accountant.Id,default));
        Assert.Single(await first.Set<FinanceDelivery>().AsNoTracking().ToListAsync());
    }
}
