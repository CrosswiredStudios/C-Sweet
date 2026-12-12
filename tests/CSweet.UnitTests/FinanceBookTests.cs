using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Finance;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class BankFeedTests
{
    private static readonly DateOnly March=new(2025,3,31);

    [Fact]
    public async Task FinanceBooksCorrectDuplicateAndCancelBillWithoutMovingCash()
    {
        await using var db=new CSweetDbContext(options);
        await SeedPersonal(db);
        using var http=new HttpClient(new AnnualWire());
        var service=new BankFeedService(db,protection,new(http),clock);
        Task<BookView> Apply(BookChange c)=>service.ChangeBookAsync(org,owner,true,"USD",c,default);
        var b=await service.ReadBookAsync(org,owner,true,"USD",default);
        b=await Apply(Change(b,"csv") with {Csv=Header+Record+Record.Replace(",a\n",",b\n")});
        var first=b.Data.Postings[0].Reference;
        var second=b.Data.Postings[1].Reference;
        b=await Apply(Change(b,"post") with {Reference=first,Lines=[new("Medical",15.27m,0)]});
        b=await Apply(Change(b,"duplicate") with {Reference=second,Account=first});
        Assert.Empty(BookAnalysis.Pending(b.Data));
        b=await Apply(Change(b,"unmatch") with {Reference=second});
        Assert.Equal(second,Assert.Single(BookAnalysis.Pending(b.Data)).Reference);
        var bill=Change(b,"item","Electricity") with {Kind="Bill",Amount=80,RepeatMonths=1};
        b=await Apply(bill);
        b=await Apply(Change(b,"item","Client") with {Kind="Invoice",Date=b.Today.AddDays(7),Amount=250});
        Assert.Equal(80m,BookAnalysis.Obligations(b.Data,b.Today)[0].Outgoing);
        b=await Apply(Change(b,"cancel","Incorrect bill") with {Target=bill.RequestId});
        Assert.Contains("Incorrect bill",b.Data.Events.Last().Detail);
        var due=BookAnalysis.Obligations(b.Data,b.Today);
        Assert.Equal(0m,due.Sum(d=>d.Outgoing));
        Assert.Equal(250m,due[1].Incoming);
        Assert.Single(b.Data.Journal);
        Assert.True(Assert.Single(b.Data.Items,i=>i.Kind=="Bill").Cancelled);
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(Change(b,"finish","Utilities") with {Target=bill.RequestId,Account="Cash"}));
    }

    [Fact]
    public void FinanceBooksLoanIllustrationAmortizesExactPrincipal()
    {
        var zero=BookAnalysis.LoanPlan(100m,0,3);
        Assert.Equal(33.34m,zero.Last().Principal);
        var plan=BookAnalysis.LoanPlan(100_000m,6,360);
        Assert.Equal(500m,plan[0].Interest);
        Assert.Equal(599.55m,plan[0].Principal+plan[0].Interest);
        Assert.Equal(0m,plan.Last().Balance);
        Assert.Equal(100_000m,plan.Sum(p=>p.Principal));
        Assert.Throws<ArgumentException>(()=>BookAnalysis.LoanPlan(100m,6,0));
    }
    [Fact]
    public async Task FinanceBooksPreviewAndCommitTradesAtomicallyAcrossRestart()
    {
        await using var db=new CSweetDbContext(options);
        await SeedPersonal(db);
        using var http=new HttpClient(new AnnualWire());
        var service=new BankFeedService(db,protection,new(http),clock);
        var b=await service.ReadBookAsync(org,owner,true,"USD",default);
        const string csv="Date,Symbol,Currency,Action,Units,Amount,Lot,Reference,CashAccount,Unit\n"+
            "2025-01-01,FUND,USD,Buy,3,100,,buy1,Cash,\n"+
            "2025-01-10,FUND,USD,Sell,1,50,buy1,sale1,Cash,\n"+
            "2025-01-11,FUND,USD,Sell,2,70,buy1,sale2,Cash,\n";
        var request=Change(b,"trades") with {Csv=csv};
        var preview=await service.PreviewTradesAsync(org,owner,true,"USD",request,default);
        Assert.Equal(3,preview.NewCount);
        Assert.Equal(20m,preview.Gain);
        Assert.Equal(20m,preview.CashChange);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.PreviewTradesAsync(org,owner,false,"USD",request,default));
        await Assert.ThrowsAsync<ArgumentException>(()=>service.ChangeBookAsync(org,owner,true,"USD",
            request with {Csv=csv.Replace(",2,70",",3,70")},default));
        Assert.Empty((await service.ReadBookAsync(org,owner,true,"USD",default)).Data.Journal);
        b=await service.ChangeBookAsync(org,owner,true,"USD",request,default);
        await using var next=new CSweetDbContext(options);
        var fresh=new BankFeedService(next,protection,new(http),clock);
        Task<BookView> Apply(BookChange c)=>fresh.ChangeBookAsync(org,owner,true,"USD",c,default);
        Assert.Equal(b.Revision,(await Apply(request)).Revision);
        Assert.Equal(3,b.Data.Journal.Count);
        Assert.Equal(20m,BookAnalysis.Report(b.Data,new(2025,1,1),March).Profit);
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(Change(b,"trades") with {Csv=csv.Replace(",2,70",",2,95")}));
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(Change(b,"reverse","First sale") with {Target=b.Data.Items[1].Id}));
        b=await Apply(Change(b,"reverse","Last sale") with {Target=b.Data.Items[2].Id});
        Assert.Equal(16.67m,BookAnalysis.Report(b.Data,new(2025,1,1),March).Profit);
        var repeat=await fresh.PreviewTradesAsync(org,owner,true,"USD",Change(b,"trades") with {Csv=csv},default);
        Assert.Equal((0,3,1),(repeat.NewCount,repeat.KnownCount,repeat.ReversedCount));
    }

    [Fact]
    public async Task FinanceBooksRestagingRefreshesEvidenceAndBackupRestoresWithoutGrants()
    {
        await using var db=new CSweetDbContext(options);
        await SeedPersonal(db);
        using var http=new HttpClient(new AnnualWire());
        var service=new BankFeedService(db,protection,new(http),clock);
        var feed=await service.ImportPersonalAsync(org,owner,new(Guid.Empty,2025,Header+Record),default);
        Task<BookView> Apply(BookChange c)=>service.ChangeBookAsync(org,owner,true,"USD",c,default);
        var b=await service.ReadBookAsync(org,owner,true,"USD",default);
        b=await Apply(Change(b,"snapshot") with {Snapshot=feed.Revision});
        var reference=b.Data.Postings.Single().Reference;
        b=await Apply(Change(b,"post") with {Reference=reference,Lines=[new("Medical",15.27m,0)]});
        await service.UpdatePostingAsync(org,owner,true,
            new(feed.Revision,reference,new("Medical",true,"Private"),"%PDF-1.4 sample"u8.ToArray()),default);
        var current=await service.WorkspaceAsync(org,owner,true,new(),default);
        b=await Apply(Change(b,"snapshot") with {Snapshot=current.Revision});
        b=await Apply(Change(b,"csv") with {Csv=Header+Record});
        Assert.True(b.Data.Postings.Single().Evidence);
        Assert.True(b.Data.Postings.Single().TaxReview);
        Assert.Single(b.Data.Journal);
        b=await Apply(Change(b,"share") with {Date=b.Today,Delegate=ceo,Amount=2025});
        var backup=await service.BackupAsync(org,owner,true,"USD",default);
        await using var empty=new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        await SeedPersonal(empty);
        var restored=new BankFeedService(empty,protection,new(http),clock);
        var recovered=await restored.RestoreBookAsync(org,owner,true,"USD",backup,default);
        Assert.Equal(b.Data.Journal.Single().Id,recovered.Data.Journal.Single().Id);
        Assert.Empty(recovered.Data.Grants);
        Assert.Empty(await restored.SharedAsync(org,ceo,default));
        Assert.Equal("restore",recovered.Data.Events.Last().Action);
    }

    [Fact]
    public async Task FinanceBooksRecheckCompanyAccessAndNeverCombineCurrencies()
    {
        await using var db=new CSweetDbContext(options);
        await SeedPersonal(db);
        var login=Guid.NewGuid();
        (await db.CoreOrganizationUsers.SingleAsync(m=>m.Id==ceo)).ApplicationUserId=login;
        var second=Guid.NewGuid();
        var member=Guid.NewGuid();
        var position=new LeadershipAssignment {Id=Guid.NewGuid(),OrganizationId=second,OrganizationUserId=member,
            PositionKey=LeadershipPositionKeys.ChiefExecutiveOfficer,StartsAt=clock.Now.AddDays(-1)};
        db.AddRange(new Organization {Id=second,Name="Second"},
            new OrganizationUser {Id=member,OrganizationId=second,ApplicationUserId=login},position);
        await db.SaveChangesAsync();
        using var http=new HttpClient(new AnnualWire());
        var service=new BankFeedService(db,protection,new(http),clock);
        foreach(var (company,actor,code) in new[]{(org,ceo,"USD"),(second,member,"USD"),(second,member,"EUR")})
            await service.ChangeBookAsync(company,actor,false,code,
                new(Guid.Empty,Guid.NewGuid(),"journal",March,"Sale",Lines:[new("Cash",10,0),new("Sales",0,10)]),default);
        var rows=await service.CompanyFiguresAsync(org,ceo,"USD",2025,default);
        Assert.Equal(20,rows.Sum(x=>x.Income));
        position.EndsAt=clock.Now;
        await db.SaveChangesAsync();
        Assert.Single(await service.CompanyFiguresAsync(org,ceo,"USD",2025,default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.CompanyFiguresAsync(org,owner,"USD",2025,default));
    }

    [Fact]
    public async Task FinanceBooksOrganizerRollsForwardOnlyRequestedEvidenceAndSummariesExpire()
    {
        await using var db=new CSweetDbContext(options);
        await SeedPersonal(db);
        using var http=new HttpClient(new AnnualWire());
        var service=new BankFeedService(db,protection,new(http),clock);
        Task<BookView> Apply(BookChange c)=>service.ChangeBookAsync(org,owner,true,"USD",c,default);
        var b=await service.ReadBookAsync(org,owner,true,"USD",default);
        b=await Apply(Change(b,"item","Prior client") with {Kind="Document",Amount=1200,Note="Old answer"});
        BookChange Plan()=>Change(b,"organize") with {Date=b.Today,IncludePrior=true,Topics=["rental","wages","wages"]};
        b=await Apply(Plan());
        b=await Apply(Plan());
        var checks=b.Data.Items.Where(i=>i.Date.Year==2026).ToArray();
        Assert.Equal(8,checks.Length);
        Assert.All(checks,i=>{Assert.False(i.Done);Assert.Equal(0,i.Amount);Assert.Null(i.Note);});
        b=await Apply(Change(b,"share") with {Date=b.Today,Delegate=ceo,Amount=2026});
        Assert.Single(await service.SharedAsync(org,ceo,default));
        clock.Now=clock.Now.AddDays(1);
        Assert.Empty(await service.SharedAsync(org,ceo,default));
        var invoice=Change(b,"item","April rent") with {Kind="Invoice",Amount=1240,RepeatMonths=1};
        b=await Apply(invoice);
        var payment=Change(b,"finish","Sales") with {Target=invoice.RequestId,Account="Cash"};
        b=await Apply(payment);
        b=await Apply(Change(b,"reverse","Posted in error") with {Target=payment.RequestId});
        Assert.False(Assert.Single(b.Data.Items,i=>i.Kind=="Invoice").Done);
        Assert.Equal(0,BookAnalysis.Report(b.Data,new(2025,1,1),March).Income);
    }

    [Fact]
    public void FinanceBookPostgresModelAndRecoveryMigrationAgree()
    {
        using var db=new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseNpgsql("Host=localhost;Database=unused").Options);
        Assert.Contains("20261212234000_FinanceBooks",db.Database.GetMigrations());
        Assert.False(db.Database.HasPendingModelChanges());
    }
    private static BookChange Change(BookView b,string action,string? name=null)=>new(b.Revision,Guid.NewGuid(),action,March,name);

    [Fact]
    public async Task FinanceBooksKeepApprovedRowsAcrossDisconnectAndRejectCrossScopeReplay()
    {
        await using var db=new CSweetDbContext(options);
        await SeedPersonal(db);
        using var http=new HttpClient(new AnnualWire());
        var service=new BankFeedService(db,protection,new(http),clock);
        var feed=await service.ImportPersonalAsync(org,owner,new(Guid.Empty,2025,Header+Record),default);
        Task<BookView> Apply(BookChange c)=>service.ChangeBookAsync(org,owner,true,"USD",c,default);
        var empty=await service.ReadBookAsync(org,owner,true,"USD",default);
        var import=Change(empty,"snapshot") with { Snapshot=feed.Revision };
        var staged=await Apply(import);
        Assert.Single(staged.Data.Postings);
        var p=staged.Data.Postings[0];
        var repeat=await Apply(Change(staged,"csv") with {Csv=Header+Record});
        Assert.Single(repeat.Data.Postings);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Apply(import with {Account="changed"}));
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(Change(repeat,"csv") with {Csv=Header+Record.Replace("15.27","133.00")}));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Apply(Change(staged,"account","Outdated") with {Kind="Cash"}));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.ChangeBookAsync(org,owner,false,"USD",import,default));
        var post=Change(repeat,"post") with {Reference=p.Reference,Lines=[new("Medical",10m,0),new("Insurance",5.27m,0)]};
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(post with {Lines=[new("Medical",14m,0)]}));
        var approved=await Apply(post);
        Assert.Single(approved.Data.Journal);
        Assert.Empty(BookAnalysis.Pending(approved.Data));
        await service.DisconnectPersonalAsync(org,owner,feed.Revision,default);
        await using var other=new CSweetDbContext(options);
        var fresh=new BankFeedService(other,protection,new(http),clock);
        var resumed=await fresh.ChangeBookAsync(org,owner,true,"USD",post,default);
        Assert.Equal(approved.Revision,resumed.Revision);
        Assert.Single(resumed.Data.Journal);
        Assert.Empty((await fresh.ReadBookAsync(org,ceo,true,"USD",default)).Data.Postings);
        Assert.Empty((await fresh.ReadBookAsync(org,owner,true,"EUR",default)).Data.Postings);
        Assert.DoesNotContain("Dental",System.Text.Encoding.UTF8.GetString((await other.Set<FinanceBook>().SingleAsync()).Payload));
        var report=BookAnalysis.Report(resumed.Data,new(2025,1,1),March);
        Assert.Equal(15.27m,report.Expense);
        Assert.Equal(report.NetAssets,report.Equity+report.Profit);
        var backup=await fresh.BackupAsync(org,owner,true,"USD",default);
        await Assert.ThrowsAsync<ArgumentException>(()=>fresh.RestoreBookAsync(org,ceo,true,"USD",backup,default));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>fresh.RestoreBookAsync(org,owner,true,"USD",backup,default));
        var reversal=await Apply(Change(approved,"reverse","Wrong expense") with {Target=post.RequestId});
        Assert.Single(BookAnalysis.Pending(reversal.Data));
        Assert.Equal(0,BookAnalysis.Report(reversal.Data,new(2025,1,1),March).Expense);
    }

    [Fact]
    public async Task FinanceBooksRequireBalancedPeriodsAndRetainTheReopeningTrail()
    {
        await using var db=new CSweetDbContext(options);
        await SeedPersonal(db);
        using var http=new HttpClient(new AnnualWire());
        var service=new BankFeedService(db,protection,new(http),clock);
        Task<BookView> Apply(BookChange c)=>service.ChangeBookAsync(org,ceo,false,"USD",c,default);
        var b=await service.ReadBookAsync(org,ceo,false,"USD",default);
        var csv=Header+"2025-03-21,Checking,USD,-200,Transfer,x\n2025-03-21,Savings,USD,200,Transfer,y\n";
        b=await Apply(Change(b,"csv") with {Csv=csv});
        var p=b.Data.Postings;
        b=await Apply(Change(b,"transfer") with {Reference=p[0].Reference,Account=p[1].Reference});
        Assert.Empty(BookAnalysis.Pending(b.Data));
        Assert.Equal(0,BookAnalysis.Report(b.Data,new(2025,1,1),March).Income);
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(Change(b,"close")));
        foreach(var row in p)
        {
            var reconcile=Change(b,"reconcile") with {Account=row.CashAccount,Amount=row.Amount};
            await Assert.ThrowsAsync<ArgumentException>(()=>Apply(reconcile with {Amount=0}));
            b=await Apply(reconcile);
        }
        b=await Apply(Change(b,"close"));
        Assert.Equal(March,b.Data.ClosedThrough);
        var journal=Change(b,"journal","Sales") with {Lines=[new("Cash",250m,0),new("Sales",0,250m)]};
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(journal));
        b=await Apply(Change(b,"reopen","Missing check"));
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(journal with {Revision=b.Revision,Lines=[new("Cash",1,0),new("Sales",0,2)]}));
        b=await Apply(journal with {Revision=b.Revision});
        Assert.Contains(b.Data.Events,e=>e.Action=="reopen" && e.Actor==ceo);
        var next=BookAnalysis.Report(b.Data,new(2026,1,1),new(2026,12,31));
        Assert.Equal(0,next.Profit);
        Assert.Equal(250,next.Equity);
        Assert.Equal(250,next.Cash);
    }

    [Fact]
    public async Task FinanceBooksScheduleOperationsAndRespectExplicitReadOnlySummaryAccess()
    {
        await using var db=new CSweetDbContext(options);
        await SeedPersonal(db);
        using var http=new HttpClient(new AnnualWire());
        var service=new BankFeedService(db,protection,new(http),clock);
        Task<BookView> Apply(BookChange c)=>service.ChangeBookAsync(org,owner,true,"USD",c,default);
        var b=await service.ReadBookAsync(org,owner,true,"USD",default);
        b=await Apply(Change(b,"item","Cabin") with {Kind="Property",Quantity=50});
        var rent=Change(b,"item","Monthly rent") with {Kind="Lease",Amount=1800,Unit="Cabin",RepeatMonths=1};
        b=await Apply(rent);
        var issue=Assert.Single(BookAnalysis.Issues(b.Data,b.Today));
        b=await Apply(Change(b,"decision") with {Kind="Snoozed",Reference=issue.Key,Date=b.Today.AddDays(1)});
        b=await Apply(Change(b,"finish","Rent received") with {Target=rent.RequestId,Account="Cash"});
        Assert.Equal(2,b.Data.Items.Count(i=>i.Kind=="Lease"));
        Assert.Equal(1800,BookAnalysis.Report(b.Data,new(2025,1,1),March,"Cabin").Profit);
        Assert.Empty(await service.SharedAsync(org,ceo,default));
        b=await Apply(Change(b,"share") with {Date=b.Today.AddDays(1),Delegate=ceo,Amount=2025});
        var shared=Assert.Single(await service.SharedAsync(org,ceo,default));
        Assert.Equal(1800,shared.Grant.Summary.Income);
        Assert.DoesNotContain("Cabin",System.Text.Json.JsonSerializer.Serialize(shared));
        b=await Apply(Change(b,"revoke") with {Delegate=ceo,Amount=2025});
        Assert.Empty(await service.SharedAsync(org,ceo,default));
        var lot=Change(b,"buy","Shares") with {Account="Cash",Amount=100,Quantity=3};
        b=await Apply(lot);
        foreach(var units in new[]{1,2})
            b=await Apply(Change(b,"sell","Shares") with {Target=lot.RequestId,Account="Cash",Amount=50*units,Quantity=units});
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(Change(b,"sell","Shares") with {Target=lot.RequestId,Account="Cash",Amount=5,Quantity=1}));
        Assert.Equal(1850,BookAnalysis.Report(b.Data,new(2025,1,1),March).Profit);
        Assert.Equal(850,BookAnalysis.Project(1000,100,120,-30,0,50,2).Last().Balance);
    }
}
