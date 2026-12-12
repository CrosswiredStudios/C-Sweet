using CSweet.Contracts.Core;
using CSweet.Infrastructure.Finance;
using CSweet.Infrastructure.Persistence;
using System.Text.Json;

namespace CSweet.UnitTests;

public sealed partial class BankFeedTests
{
    [Fact]
    public async Task FinanceBooksRequireCompleteYearSpecificOrganizerAndTrackOpenJurisdictionChecks()
    {
        await using var db=new CSweetDbContext(options);
        await SeedPersonal(db);
        using var http=new HttpClient(new AnnualWire());
        var service=new BankFeedService(db,protection,new(http),clock);
        Task<BookView> Apply(BookChange command)=>service.ChangeBookAsync(org,owner,true,"USD",command,default);
        var b=await service.ReadBookAsync(org,owner,true,"USD",default);
        var codes=FinanceHandoffs.Jurisdictions;
        Assert.Equal(57,codes.Distinct().Count());
        Assert.Contains("DC",codes);
        Assert.Contains("VI",codes);
        Assert.Contains("US",codes);
        BookChange Checks()=>Change(b,"jurisdictions") with {Topics=codes,Date=new(2026,12,31)};
        await Assert.ThrowsAsync<ArgumentException>(()=>Apply(Checks() with {Topics=["XX"]}));
        b=await Apply(Checks());
        b=await Apply(Checks());
        Assert.Equal(4*57,b.Data.Items.Count);
        b=await Apply(Change(b,"item","Prior year") with {Kind="Payment",Amount=700});
        b=await Apply(Change(b,"item","Estimated tax") with {Kind="Payment",Amount=50,Date=b.Today,Note="sensitive"});
        var selected=b.Data.Items.Where(i=>i.Date.Year==2026).Select(i=>i.Id).ToArray();
        FinanceReviewRequest Request()=>new(b.Revision,2026,FinanceHandoffs.Tax,selected);
        var draft=FinanceHandoffs.Prepare(b,true,Request());
        Assert.Equal(50m,draft.Total);
        Assert.Equal(57,draft.OpenJurisdictions.Length);
        Assert.DoesNotContain("sensitive",JsonSerializer.Serialize(draft));
        Assert.Throws<ArgumentException>(()=>FinanceHandoffs.Prepare(b,true,Request() with {Selected=selected.Skip(1).ToArray()}));
        foreach(var item in b.Data.Items.Where(i=>i.Name.StartsWith("PA ·")).ToArray())
            b=await Apply(Change(b,"finish") with {Target=item.Id});
        draft=FinanceHandoffs.Prepare(b,true,Request());
        Assert.Equal(56,draft.OpenJurisdictions.Length);
        Assert.DoesNotContain("PA",draft.OpenJurisdictions);
        Assert.Equal("review-only",draft.Status);
        Assert.Empty(b.Data.Journal);
    }

    [Fact]
    public void FinanceBooksSeparatePayablesAndPayrollAndBlockStaleOrReusedPaymentRows()
    {
        var book=new BookView(Guid.NewGuid(),"USD",March,new());
        var bill=Guid.NewGuid();
        var payroll=Guid.NewGuid();
        var paid=Guid.NewGuid();
        book.Data.Items.Add(new(bill,"Bill","Vendor",March,25,Note:"sensitive"));
        book.Data.Items.Add(new(payroll,"Payroll","Team",March,600));
        book.Data.Items.Add(new(paid,"Bill","Previously paid",March,150,Done:true));
        book.Data.Postings.Add(new("p",March,"Cash",-25,"merchant",null,false,false,"CSV"));
        var request=new FinanceReviewRequest(book.Revision,2025,FinanceHandoffs.Payments,[bill]);
        var packet=FinanceHandoffs.Prepare(book,false,request);
        Assert.Single(packet.Rows);
        Assert.Equal(25m,packet.Total);
        Assert.Contains(packet.Checks,check=>check.Contains("pending bank debit"));
        Assert.DoesNotContain("sensitive",JsonSerializer.Serialize(packet));
        Assert.Throws<ArgumentException>(()=>FinanceHandoffs.Prepare(book,false,request with {Selected=[bill,bill]}));
        Assert.Throws<ArgumentException>(()=>FinanceHandoffs.Prepare(book,false,request with {Selected=[bill,payroll]}));
        Assert.Throws<ArgumentException>(()=>FinanceHandoffs.Prepare(book,false,request with {Selected=[paid]}));
        Assert.Throws<InvalidOperationException>(()=>FinanceHandoffs.Prepare(book,false,request with {Revision=Guid.NewGuid()}));
        var pay=FinanceHandoffs.Prepare(book,false,request with {Purpose=FinanceHandoffs.Payroll,Selected=[payroll]});
        Assert.Equal(600m,pay.Total);
        Assert.Empty(book.Data.Journal);
    }
}
