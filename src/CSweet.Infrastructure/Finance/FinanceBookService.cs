using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text.Json;

namespace CSweet.Infrastructure.Finance;

public sealed partial class BankFeedService
{
    private DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);
    private IDataProtector BooksKey(FinanceBook row,string purpose="state") =>
        protection.CreateProtector("CSweet.Books.v1",row.OrganizationId.ToString("N"),row.MemberKey.ToString("N"),row.Currency,purpose);
    private BookData Read(FinanceBook row) => row.Revision==Guid.Empty ? new() :
        JsonSerializer.Deserialize<BookData>(BooksKey(row).Unprotect(row.Payload))!;

    private IQueryable<OrganizationUser> Members(Guid org)=> db.CoreOrganizationUsers.AsNoTracking().Where(m=>
        m.OrganizationId==org && m.IsActive && m.ArchivedAt==null && m.EmployeeType==EmployeeType.Human);

    public Task<BookMember[]> BookMembersAsync(Guid org,CancellationToken token) =>
        Members(org).Select(m=>new BookMember(m.Id,m.DisplayName)).ToArrayAsync(token);

    public async Task<CompanyFigures[]> CompanyFiguresAsync(Guid org,Guid actor,string currency,int year,CancellationToken token)
    {
        if(year is <1900 or >9900) throw new ArgumentException("Check the reporting year.");
        await AuthorizeAsync(org,actor,token);
        var user=await Members(org).Where(m=>m.Id==actor).Select(m=>m.ApplicationUserId).SingleOrDefaultAsync(token);
        if(user==null || user==Guid.Empty) throw new UnauthorizedAccessException();
        var members=await db.CoreOrganizationUsers.AsNoTracking().Where(m=>m.ApplicationUserId==user &&
            m.EmployeeType==EmployeeType.Human && m.IsActive && m.ArchivedAt==null)
            .Select(m=>new {m.OrganizationId,m.Id}).ToListAsync(token);
        var results=new List<CompanyFigures>();
        foreach(var member in members)
        {
            FinanceBook row;
            try {row=await BookAsync(member.OrganizationId,member.Id,false,currency,token);}
            catch(UnauthorizedAccessException){continue;}
            if(row.Revision==Guid.Empty) continue;
            var name=await db.CoreOrganizations.Where(o=>o.Id==member.OrganizationId).Select(o=>o.Name).SingleAsync(token);
            var report=BookAnalysis.Report(Read(row),new(year,1,1),new(year,12,31));
            results.Add(new(name,report.Income,report.Expense,report.Cash,report.Pending));
        }
        return results.OrderBy(x=>x.Company).ToArray();
    }

    private async Task<FinanceBook> BookAsync(Guid org,Guid actor,bool personal,string currency,CancellationToken token)
    {
        if(currency is not { Length:3 } || currency.Any(c=>c is <'A' or >'Z')) throw new ArgumentException("Choose a three-letter currency.");
        if(actor==Guid.Empty || !await Members(org).AnyAsync(m=>m.Id==actor,token)) throw new UnauthorizedAccessException();
        if(!personal) await AuthorizeAsync(org,actor,token);
        var key=personal?actor:Guid.Empty;
        return await db.Set<FinanceBook>().AsNoTracking().SingleOrDefaultAsync(r=>r.OrganizationId==org &&
            r.MemberKey==key && r.Currency==currency,token) ?? new(){OrganizationId=org,MemberKey=key,Currency=currency};
    }

    public async Task<BookView> ReadBookAsync(Guid org,Guid actor,bool personal,string currency,CancellationToken token)
    {
        var row=await BookAsync(org,actor,personal,currency,token);
        return new(row.Revision,currency,Today,Read(row));
    }

    public async Task<SharedBooks[]> SharedAsync(Guid org,Guid actor,CancellationToken token)
    {
        var members=await Members(org).Select(m=>m.Id).ToArrayAsync(token);
        if(!members.Contains(actor)) throw new UnauthorizedAccessException();
        var list=new List<SharedBooks>();
        await foreach(var row in db.Set<FinanceBook>().AsNoTracking().Where(r=>r.OrganizationId==org &&
            (r.MemberKey==Guid.Empty || members.Contains(r.MemberKey))).AsAsyncEnumerable().WithCancellation(token))
        {
            foreach(var grant in Read(row).Grants.Where(g=>g.Member==actor && g.Through>=Today))
                list.Add(new(row.MemberKey,row.Currency,grant));
        }
        return list.ToArray();
    }

    public async Task<BookBackup> BackupAsync(Guid org,Guid actor,bool personal,string currency,CancellationToken token)
    {
        var row=await BookAsync(org,actor,personal,currency,token);
        if(row.Revision==Guid.Empty) throw new KeyNotFoundException();
        return new(row.Revision,BooksKey(row,"backup").Protect(row.Payload));
    }

    public async Task<BookView> RestoreBookAsync(Guid org,Guid actor,bool personal,string currency,BookBackup backup,CancellationToken token)
    {
        var row=await BookAsync(org,actor,personal,currency,token);
        if(row.Revision!=Guid.Empty || backup.Content is not {Length:>0 and <= 25_000_000}) throw RefreshWorkspace();
        BookData data;
        try
        {
            data=JsonSerializer.Deserialize<BookData>(BooksKey(row).Unprotect(BooksKey(row,"backup").Unprotect(backup.Content)))!;
        }
        catch(CryptographicException){throw new ArgumentException("Backup is damaged or belongs to another book or key ring.");}
        if(data.Events.LastOrDefault()?.Revision!=backup.Revision) throw RefreshWorkspace();
        data.Grants.Clear();
        data.ExternalReviews.Clear();
        data.ReminderRecipients.Clear();
        return await SaveBook(row,data,actor,Guid.NewGuid(),"restore",backup.Revision.ToString("N"),"Encrypted recovery",token);
    }

    public async Task<TradePreview> PreviewTradesAsync(Guid org,Guid actor,bool personal,string currency,BookChange change,CancellationToken token)
    {
        var row=await BookAsync(org,actor,personal,currency,token);
        if(row.Revision!=change.Revision || change.Action!="trades") throw RefreshWorkspace();
        return new BookEditor(Read(row),change,currency,actor,Today).ImportTrades();
    }

    public async Task<BookView> ChangeBookAsync(Guid org,Guid actor,bool personal,string currency,BookChange change,CancellationToken token)
    {
        var row=await BookAsync(org,actor,personal,currency,token);
        var data=Read(row);
        if(change.RequestId==Guid.Empty) throw new ArgumentException("A unique request ID is required.");
        if (personal && change.Filing?.Entity != null)
            throw new ArgumentException("Record each entity return in the business book.");
        var digest=Digest(JsonSerializer.Serialize(change));
        var prior=data.Events.SingleOrDefault(e=>e.RequestId==change.RequestId);
        if(prior!=null)
        {
            if(prior.Actor!=actor || prior.Digest!=digest) throw RefreshWorkspace();
            return new(row.Revision,currency,Today,data);
        }
        if(row.Revision!=change.Revision) throw RefreshWorkspace();
        if(change.Action=="share" && !await Members(org).AnyAsync(m=>m.Id==change.Delegate,token))
            throw new UnauthorizedAccessException();
        if(change.Kind=="Delegated" && !await Reviewers(org).AnyAsync(m=>m.Id==change.Delegate,token))
            throw new UnauthorizedAccessException();
        var editor=new BookEditor(data,change,currency,actor,Today);
        string detail;
        if(change.Action=="external-review")
            detail=await GrantReviewAsync(row,data,actor,change,token);
        else if(change.Action=="snapshot")
        {
            if(change.Snapshot.GetValueOrDefault()==Guid.Empty) throw RefreshWorkspace();
            var view=await WorkspaceAsync(org,actor,personal,new("all",currency,change.Account,Revision:change.Snapshot),token,true);
            if(view.Report==null) throw RefreshWorkspace();
            var accounts=view.Accounts.ToDictionary(a=>a.Key);
            detail=editor.Import(view.Postings.Select(p=>new BookPosting(p.Reference,DateOnly.FromDateTime(p.Posted.UtcDateTime),
                "Bank · "+accounts[p.Account].Name+(view.IsStatement?"":" · "+Digest(p.Account)[..10]),p.Amount,p.Description,
                p.Review?.Category,p.Review?.TaxReview==true,p.ReceiptType!=null || p.Review?.DocumentId!=null,
                view.IsStatement?"CSV":"SimpleFIN")),refreshReviews:true);
        }
        else detail=editor.Apply();
        return await SaveBook(row,data,actor,change.RequestId,change.Action,digest,detail,token);
    }

    private async Task<BookView> SaveBook(FinanceBook row,BookData data,Guid actor,Guid request,string action,string digest,
        string detail,CancellationToken token)
    {
        var revision=Guid.NewGuid();
        data.Events.Add(new(request,digest,actor,Now,action,detail,revision));
        var bytes=JsonSerializer.SerializeToUtf8Bytes(data);
        if(bytes.Length>24_000_000) throw new ArgumentException("The book exceeds the 24 MB limit. The change was not saved.");
        if(row.Revision==Guid.Empty) db.Add(row); else db.Attach(row);
        row.Payload=BooksKey(row).Protect(bytes);
        row.Revision=revision;
        try
        {
            await ScheduleDeliveriesAsync(row,data,token);
            await db.SaveChangesAsync(token);
        }
        finally { db.Entry(row).State=EntityState.Detached; }
        return new(row.Revision,row.Currency,Today,data);
    }
}
