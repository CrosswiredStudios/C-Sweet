using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Auth;
using CSweet.Infrastructure.Finance;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CSweet.UnitTests;

public sealed partial class BankFeedTests
{
    private static ApplicationUser Reviewer(string email) => new()
    {
        Id = Guid.NewGuid(), UserName = email, Email = email, EmailConfirmed = true, SecurityStamp = Guid.NewGuid().ToString()
    };

    [Fact]
    public async Task FinanceBooksReviewerNeedsMatchingVerifiedAccountAndCanReadOnlyTheFrozenTotals()
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        var first = Reviewer("reviewer@example.test");
        var other = Reviewer("other@example.test");
        db.AddRange(first, other);
        await db.SaveChangesAsync();
        using var http = new HttpClient(new AnnualWire());
        var service = new BankFeedService(db,protection,new(http),clock);
        Task<BookView> Apply(BookChange c) => service.ChangeBookAsync(org,owner,true,"USD",c,default);
        var b = await service.ReadBookAsync(org,owner,true,"USD",default);
        BookChange Sale() => Change(b,"journal","Private payer") with {Lines=[new("Cash",340,0),new("Sales",0,340)]};
        b = await Apply(Sale());
        var pairing = await service.CreatePairingAsync(first.Id,default);
        var grant = Change(b,"external-review","Client A") with
            {Reference=pairing.Code,Account=pairing.Email,Amount=2025,Date=b.Today.AddDays(2)};
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(grant with {Account=other.Email}));
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(grant with {Reference="invalid"}));
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(grant with {Date=b.Today.AddDays(31)}));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>
            service.ChangeBookAsync(org,owner,false,"USD",grant,default));
        b = await Apply(grant);
        var retry = await Apply(grant);
        Assert.Equal(b.Revision,retry.Revision);
        Assert.Single(await db.Set<FinanceDelivery>().ToArrayAsync());
        Assert.DoesNotContain(pairing.Code,JsonSerializer.Serialize(b));
        b = await Apply(Sale());
        await using var restarted = new CSweetDbContext(options);
        var fresh = new BankFeedService(restarted,protection,new(http),clock);
        var summary = Assert.Single(await fresh.ExternalReviewsAsync(first.Id,default));
        Assert.Equal("Client A",summary.Label);
        Assert.Equal(340m,summary.Income);
        Assert.DoesNotContain("Private payer",JsonSerializer.Serialize(summary));
        Assert.DoesNotContain("Sales",JsonSerializer.Serialize(summary));
        Assert.Empty(await fresh.ExternalReviewsAsync(other.Id,default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>fresh.ReadBookAsync(org,first.Id,true,"USD",default));
        first.EmailConfirmed=false;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>fresh.ExternalReviewsAsync(first.Id,default));
        first.EmailConfirmed=true;
        first.Email="changed@example.test";
        await db.SaveChangesAsync();
        Assert.Empty(await fresh.ExternalReviewsAsync(first.Id,default));
        first.Email=pairing.Email;
        await db.SaveChangesAsync();
        b=await Apply(Change(b,"revoke-external") with {Target=grant.RequestId});
        Assert.Empty(await fresh.ExternalReviewsAsync(first.Id,default));
        Assert.Empty(await db.Set<FinanceDelivery>().ToArrayAsync());
        clock.Now=clock.Now.AddHours(24);
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(grant with {Revision=b.Revision,RequestId=Guid.NewGuid()}));
    }

    [Fact]
    public async Task FinanceBooksExternalReviewExpiresAndHonorsLossOfCompanyAuthority()
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        var reviewer=Reviewer("auditor@example.test");
        db.Add(reviewer);
        await db.SaveChangesAsync();
        using var http = new HttpClient(new AnnualWire());
        var service = new BankFeedService(db,protection,new(http),clock);
        var pairing=await service.CreatePairingAsync(reviewer.Id,default);
        var today=DateOnly.FromDateTime(clock.Now.UtcDateTime);
        foreach (var personal in new[]{false,true})
            await service.ChangeBookAsync(org,personal?owner:ceo,personal,"USD",
                new(Guid.Empty,Guid.NewGuid(),"external-review",today,personal?"Personal":"Company",2025,
                    pairing.Email,Reference:pairing.Code),default);
        Assert.Equal(2,(await service.ExternalReviewsAsync(reviewer.Id,default)).Length);
        (await db.Set<LeadershipAssignment>().SingleAsync(a=>a.OrganizationUserId==ceo)).EndsAt=clock.Now;
        await db.SaveChangesAsync();
        Assert.Equal("Personal",Assert.Single(await service.ExternalReviewsAsync(reviewer.Id,default)).Label);
        clock.Now=clock.Now.AddDays(1);
        Assert.Empty(await service.ExternalReviewsAsync(reviewer.Id,default));
    }

    [Fact]
    public async Task FinanceBooksPrivateRemindersSurviveRestartAndHonorDecisionsWithoutDuplicates()
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        using var http = new HttpClient(new AnnualWire());
        var service = new BankFeedService(db,protection,new(http),clock);
        Task<BookView> Apply(BookChange c)=>service.ChangeBookAsync(org,owner,true,"USD",c,default);
        var b = await service.ReadBookAsync(org,owner,true,"USD",default);
        var item=Change(b,"item","Private name") with {Date=b.Today.AddDays(8),Kind="Invoice",Amount=150,RepeatMonths=1};
        b=await Apply(item);
        Assert.Empty(await db.Set<FinanceDelivery>().ToListAsync());
        var subscribe=Change(b,"reminders") with {Kind="On"};
        b=await Apply(subscribe);
        b=await Apply(subscribe);
        await using var restarted=new CSweetDbContext(options);
        var fresh=new BankFeedService(restarted,protection,new(http),clock);
        async Task<FinanceAlert[]> Pulse()
        {
            await fresh.ActivateDueRemindersAsync(default);
            await fresh.ActivateDueRemindersAsync(default);
            return await fresh.FinanceAlertsAsync(org,owner,default);
        }
        Assert.Empty(await Pulse());
        clock.Now=clock.Now.AddDays(1);
        Assert.Equal(item.RequestId,Assert.Single(await Pulse()).Item);
        Assert.Empty(await fresh.FinanceAlertsAsync(org,ceo,default));
        Assert.DoesNotContain("Private name",JsonSerializer.Serialize(await Pulse()));
        var key="item/"+item.RequestId.ToString("N");
        b=await fresh.ChangeBookAsync(org,owner,true,"USD",Change(b,"decision") with
            {Kind="Snoozed",Reference=key,Date=b.Today.AddDays(4)},default);
        Assert.Empty(await Pulse());
        clock.Now=clock.Now.AddDays(3);
        Assert.Single(await Pulse());
        b=await fresh.ChangeBookAsync(org,owner,true,"USD",Change(b,"decision") with {Kind="Dismissed",Reference=key},default);
        Assert.Empty(await Pulse());
        b=await fresh.ChangeBookAsync(org,owner,true,"USD",Change(b,"decision") with {Kind="Open",Reference=key},default);
        Assert.Single(await Pulse());
        b=await fresh.ChangeBookAsync(org,owner,true,"USD",Change(b,"finish","Sales") with
            {Date=b.Today,Account="Cash",Target=item.RequestId},default);
        Assert.Empty(await Pulse());
        Assert.NotEqual(item.RequestId,(await restarted.Set<FinanceDelivery>().SingleAsync()).Source);
        b=await fresh.ChangeBookAsync(org,owner,true,"USD",Change(b,"reminders") with {Kind="Off"},default);
        Assert.Empty(b.Data.ReminderRecipients);
        Assert.Empty(await restarted.Set<FinanceDelivery>().ToArrayAsync());
    }
}
