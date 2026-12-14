using CSweet.Contracts.Core;
using System.Globalization;
using Microsoft.VisualBasic.FileIO;
using System.Security.Cryptography;
using System.Text;

namespace CSweet.Infrastructure.Finance;

// Mutates a detached, decrypted copy. The aggregate is committed only if the whole command succeeds.
internal sealed partial class BookEditor(BookData data, BookChange change, string currency, Guid actor, DateOnly today)
{
    private readonly BookChange c = change;
    private static ArgumentException Invalid(string reason) => new(reason);
    private static string Required(string? value,int max=100)
    {
        if(string.IsNullOrWhiteSpace(value) || value.Length>max || value.Any(char.IsControl))
            throw Invalid($"Enter text of up to {max} characters.");
        return value.Trim();
    }
    private static void Money(decimal amount,bool positive=true)
    {
        if(amount is > 1_000_000_000_000m or < -1_000_000_000_000m || (positive && amount<=0) ||
            Math.Round(amount,2)!=amount) throw Invalid("Check the amount and use at most two decimal places.");
    }
    private string Name => string.IsNullOrWhiteSpace(c.Name) || c.Name.Any(char.IsControl)
        ? throw Invalid("Enter a name or description without control characters.") : c.Name.Trim();
    private LedgerAccount Account(string name) => data.Accounts.SingleOrDefault(a=>a.Name==name)
        ?? throw Invalid("Choose an account from the chart.");
    private void Unit(string? name)
    {
        if(name!=null && !data.Items.Any(i=>BookAnalysis.Units.Contains(i.Kind) && i.Name==name))
            throw Invalid("Choose an existing property, business, household or portfolio.");
    }
    private void Open(DateOnly date,string account)
    {
        if(date<=data.ClosedThrough || data.Reconciled.Any(r=>r.Account==account && date<=r.Through))
            throw Invalid("That period is locked. Review the reconciliation or close first.");
    }
    private void AddAccount(string name,AccountClass kind,bool cash)
    {
        if(data.Accounts.Count>=500 || data.Accounts.Any(a=>string.Equals(a.Name,name,StringComparison.OrdinalIgnoreCase)))
            throw Invalid("Choose a distinct account name.");
        data.Accounts.Add(new(name,kind,cash));
    }

    private void Post(DateOnly date,string memo,LedgerLine[] lines,string[]? sources=null,Guid? reversal=null,Guid? item=null)
    {
        if(lines.Length is <2 or >100 || date>today || date.Year<1900)
            throw Invalid("Use a posting date up to today and 2 to 100 lines.");
        foreach(var line in lines)
        {
            if(line==null || (line.Debit>0)==(line.Credit>0) || line.Debit<0 || line.Credit<0)
                throw Invalid("Enter either a debit or a credit on each line.");
            Money(line.Debit+line.Credit);
            Account(line.Account);
            Open(date,line.Account);
            Unit(line.Unit);
        }
        if(lines.GroupBy(l=>l.Unit).Any(g=>g.Sum(l=>l.Debit)!=g.Sum(l=>l.Credit)) ||
            lines.Select(l=>l.Account).Distinct().Count()<2)
            throw Invalid("Balance debits and credits for each unit across distinct accounts.");
        data.Journal.Add(new(c.RequestId,date,Required(memo,240),lines,sources??[],reversal,item));
    }

    private string ApplyPosting()
    {
        var pending = BookAnalysis.Pending(data);
        var p=pending.SingleOrDefault(x=>x.Reference==c.Reference) ?? throw Invalid("Posting already used or unavailable.");
        var lines = new List<LedgerLine>();
        var refs = new List<string>{p.Reference};
        LedgerLine Cash(BookPosting x,decimal amount,string? unit)=>new(x.CashAccount, Math.Max(0,amount),Math.Max(0,-amount),unit);
        if(c.Action=="transfer")
        {
            var other=pending.SingleOrDefault(b=>b.Reference==c.Account && BookAnalysis.Transfer(p,b))
                ?? throw Invalid("Select an opposite posting on another account within five days.");
            if(other.Date!=p.Date) throw Invalid("Use two entries through a clearing account for transfers on different dates.");
            lines.Add(Cash(p,p.Amount,c.Unit));
            lines.Add(Cash(other,other.Amount,c.Unit));
            refs.Add(other.Reference);
        }
        else
        {
            if(c.Lines is not {Length:>0 and <=50} parts || parts.Any(l=>l==null || l.Account==p.CashAccount ||
                (p.Amount>0 ? l.Credit<=0 || l.Debit!=0 : l.Debit<=0 || l.Credit!=0)))
                throw Invalid("Split the full posting across offset accounts.");
            foreach(var line in parts) Money(line.Debit+line.Credit);
            if(parts.Sum(l=>l.Credit-l.Debit)!=p.Amount) throw Invalid("Splits must equal the signed posting.");
            foreach(var part in parts)
            {
                lines.Add(Cash(p,part.Credit-part.Debit,part.Unit));
                lines.Add(part);
            }
        }
        Post(p.Date,p.Description,lines.ToArray(),refs.ToArray());
        return p.Description;
    }

    private string AddItem()
    {
        if(!BookAnalysis.Kinds.Contains(c.Kind)) throw Invalid("Unknown register.");
        if(c.RepeatMonths is not (0 or 1 or 3 or 12) || c.RepeatMonths!=0 && !BookAnalysis.Operations.Contains(c.Kind))
            throw Invalid("Choose a valid reminder interval.");
        if(BookAnalysis.Units.Contains(c.Kind) && (c.Unit!=null || data.Items.Any(i=>
            BookAnalysis.Units.Contains(i.Kind) && string.Equals(i.Name,Name,StringComparison.OrdinalIgnoreCase))))
            throw Invalid("Choose a distinct unit name.");
        if(c.Kind=="Property" && c.Quantity is <=0 or >100) throw Invalid("Enter the ownership percentage.");
        if(c.Kind is "Mileage" or "Goal" or "Loan" && c.Quantity<0) throw Invalid("Check units and goal progress.");
        if(c.Kind=="Asset schedule" && decimal.Truncate(c.Quantity)!=c.Quantity) throw Invalid("Use whole months.");
        if(c.Kind=="Asset schedule" && c.Quantity is <1 or >1200) throw Invalid("Enter the number of months.");
        if(c.Kind is "Bill" or "Invoice" or "Subscription" or "Payroll" or "Goal" or "Asset schedule" or "Lease" or "Loan" or "Payment")
            Money(c.Amount);
        if(data.Items.Any(i=>!i.Cancelled && i.Kind==c.Kind && i.Date==c.Date && i.Name==Name && i.Unit==c.Unit))
            throw Invalid("A record with this name, date and unit already exists.");
        data.Items.Add(new(c.RequestId,c.Kind!,Name,c.Date,c.Amount,c.Quantity,c.Unit,c.Note,false,c.RepeatMonths));
        return c.Kind+" · "+Name;
    }

    private string Finish()
    {
        var i=data.Items.FindIndex(x=>x.Id==c.Target && !x.Done);
        if(i<0) throw Invalid("This record is no longer open.");
        var item=data.Items[i];
        if(BookAnalysis.Units.Contains(item.Kind) || item.Kind is "Buy" or "Sell") throw Invalid("Select a task.");
        if (c.Action == "link-settlement")
        {
            if (!BookAnalysis.CanSettle(item) || !Guid.TryParseExact(c.Reference, "N", out var entry) ||
                !BookAnalysis.SettlementCandidates(data, item).Any(p => p.Entry == entry) ||
                !data.SettlementLinks.TryAdd(item.Id, new(entry, c.RequestId)))
                throw Invalid("Choose an unused posted bank payment for the same amount, direction and unit in an open period.");
        }
        else if(BookAnalysis.CanSettle(item))
        {
            var inflow=item.Kind is "Invoice" or "Lease";
            var cash=Account(Required(c.Account));
            if(!cash.Cash) throw Invalid("Choose a cash account.");
            var account=Account(Name);
            if(account.Cash) throw Invalid("Choose an offset account.");
            string[] refs=[];
            if(c.Reference!=null)
            {
                var p=BookAnalysis.Pending(data).SingleOrDefault(p=>p.Reference==c.Reference);
                if(p==null || p.CashAccount!=cash.Name || p.Date!=c.Date || p.Amount!=(inflow?item.Amount:-item.Amount))
                    throw Invalid("The bank posting must match the payment account, amount and date.");
                refs=[p.Reference];
            }
            Post(c.Date,item.Kind+" · "+item.Name,
                [new(inflow?cash.Name:account.Name,item.Amount,0,item.Unit),
                 new(inflow?account.Name:cash.Name,0,item.Amount,item.Unit)],refs,item:item.Id);
        }
        data.Items[i]=item with {Done=true};
        if(item.RepeatMonths>0)
        {
            var next=item.Date.AddMonths(item.RepeatMonths);
            if(data.Items.Any(x=>!x.Cancelled && x.Kind==item.Kind && x.Name==item.Name && x.Date==next && x.Unit==item.Unit))
                throw Invalid("Next occurrence already exists.");
            data.Items.Add(item with {Id=c.RequestId,Date=next});
        }
        var detail = item.Kind+" · "+item.Name;
        return c.Action == "link-settlement" ? $"{detail} · linked to {c.Reference}" : detail;
    }

    private void Reopen(BookItem item, int index, Guid settlement)
    {
        if (item.RepeatMonths != 0)
        {
            var next = data.Items.SingleOrDefault(i => i.Id == settlement && i.Kind == item.Kind && (!i.Done || i.Cancelled));
            if (next == null) throw Invalid("Reverse later installments first.");
            data.Items.Remove(next);
        }
        data.Items[index] = item with { Done = false };
    }

    private string UnlinkSettlement(Guid itemId)
    {
        var index = data.Items.FindIndex(i => i.Id == itemId && i.Done && !i.Cancelled);
        if (index < 0 || !data.SettlementLinks.TryGetValue(itemId, out var link))
            throw Invalid("Choose a linked settlement.");
        var entry = BookAnalysis.Active(data).SingleOrDefault(j => j.Id == link.Entry)
            ?? throw Invalid("The linked bank journal is unavailable.");
        foreach (var line in entry.Lines) Open(entry.Date, line.Account);
        var item = data.Items[index];
        Reopen(item, index, link.Request);
        data.SettlementLinks.Remove(itemId);
        return $"{item.Kind} · {item.Name} · unlinked from {entry.Id:N}";
    }

    private string Trade()
    {
        Money(c.Amount);
        if(!Account(Required(c.Account)).Cash || c.Quantity<=0 || decimal.Round(c.Quantity,8)!=c.Quantity)
            throw Invalid("Select cash and use a positive quantity with up to eight decimal places.");
        var buy=c.Action=="buy";
        var lines=new List<LedgerLine>();
        if(buy)
        {
            lines.Add(new("Investments",c.Amount,0,c.Unit));
            lines.Add(new(c.Account!,0,c.Amount,c.Unit));
        }
        else
        {
            var lot=data.Items.SingleOrDefault(i=>i.Id==c.Target && i.Kind=="Buy" && i.Name==Name && i.Unit==c.Unit && i.Date<=c.Date)
                ?? throw Invalid("Select the original purchase lot.");
            var sales=data.Items.Where(i=>i.Kind=="Sell" && i.Note==lot.Id.ToString("N")).ToArray();
            if(sales.Any(s=>s.Date>c.Date)) throw Invalid("Record sales from the same lot in date order.");
            var prior=sales.Sum(x=>x.Quantity);
            if(prior+c.Quantity>lot.Quantity) throw Invalid("Insufficient units on the selected lot.");
            decimal Basis(decimal quantity)=>decimal.Round(lot.Amount*quantity/lot.Quantity,2);
            var cost=Basis(prior+c.Quantity)-Basis(prior);
            lines.Add(new(c.Account!,c.Amount,0,c.Unit));
            if(cost>0) lines.Add(new("Investments",0,cost,c.Unit));
            if(cost!=c.Amount) lines.Add(new("Realized gains",Math.Max(0,cost-c.Amount),Math.Max(0,c.Amount-cost),c.Unit));
        }
        Post(c.Date,c.Action+" · "+Name,lines.ToArray(),item:c.RequestId);
        data.Items.Add(new(c.RequestId,buy?"Buy":"Sell",Name,c.Date,c.Amount,c.Quantity,c.Unit,
            buy?null:c.Target!.Value.ToString("N"),true));
        return Name;
    }

    private string Reverse()
    {
        var original=BookAnalysis.Active(data).SingleOrDefault(j=>j.Id==c.Target)
            ?? throw Invalid("Select an unreversed entry.");
        var linked = data.SettlementLinks.SingleOrDefault(p => p.Value.Entry == original.Id);
        if (linked.Value != null) UnlinkSettlement(linked.Key);
        data.ProviderMatches.RemoveAll(m => m.Journal == original.Id);
        if(original.Item is Guid itemId)
        {
            var index=data.Items.FindIndex(i=>i.Id==itemId);
            if(index<0) throw Invalid("Missing linked record.");
            var item=data.Items[index];
            if(item.Kind is "Sell" or "Buy")
            {
                if(item.Kind=="Buy" && data.Items.Any(i=>i.Kind=="Sell" && i.Note==item.Id.ToString("N")) ||
                    item.Kind=="Sell" && data.Items.Skip(index+1).Any(i=>i.Kind=="Sell" && i.Note==item.Note))
                    throw Invalid("Reverse associated sales in reverse order first.");
                data.Items.RemoveAt(index);
            }
            else Reopen(item, index, original.Id);
        }
        foreach(var duplicate in data.Duplicates.Where(d=>original.References.Contains(d.Value)).ToArray())
            Unmatch(duplicate.Key);
        Post(original.Date,"Reversal · "+Name,original.Lines.Select(l=>l with {Debit=l.Credit,Credit=l.Debit}).ToArray(),
            reversal:original.Id);
        return original.Id+" · "+Name;
    }

    private string Unmatch(string? reference)
    {
        var row=data.Postings.SingleOrDefault(p=>p.Reference==reference);
        if(row==null || !data.Duplicates.Remove(row.Reference))
            throw Invalid("Choose an existing duplicate match.");
        Open(row.Date,row.CashAccount);
        return row.Reference+" · returned to review";
    }

    public static IEnumerable<BookPosting> Parse(string csv,string currency)
    {
        if(string.IsNullOrWhiteSpace(csv) || csv.Length>3_000_000) throw Invalid("Use a CSV up to 3 MB.");
        using var reader=new TextFieldParser(new StringReader(csv.TrimStart('\uFEFF')));
        reader.SetDelimiters(",");
        if(reader.ReadFields() is not ["Date","Account","Currency","Amount","Description","Reference"])
            throw Invalid("Use Date,Account,Currency,Amount,Description,Reference.");
        while(!reader.EndOfData)
        {
            if(reader.ReadFields() is not [var date,var account,var code,var amount,var description,var id] ||
                !DateOnly.TryParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day) ||
                !decimal.TryParse(amount,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var number) ||
                code!=currency) throw Invalid("Check the date, signed amount and currency on each CSV row.");
            string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
            var alias=Required(account,40);
            var key=Hash(alias.ToUpperInvariant()+"|"+code);
            yield return new(Hash(key+"|"+Required(id,128)),day,"Bank · "+alias,number,Required(description,160),null,false,false,"CSV");
        }
    }

    public string Import(IEnumerable<BookPosting> rows, bool refreshReviews = false)
    {
        var known=data.Postings.Select((p,index)=>(p.Reference,index)).ToDictionary(p=>p.Reference,p=>p.index);
        var count=0;
        var refreshed=0;
        var total=0;
        try
        {
            foreach(var row in rows)
            {
                if(++total>50_000 || row.Date>today || row.Date.Year<1900 || row.Amount==0)
                    throw Invalid("Check posting dates, nonzero amounts and the 50,000 row import limit.");
                Money(row.Amount,false);
                Required(row.Description,240);
                Required(row.CashAccount);
                if(known.TryGetValue(row.Reference,out var index))
                {
                    var previous=data.Postings[index];
                    if(previous.Amount!=row.Amount || previous.Date!=row.Date ||
                        previous.CashAccount!=row.CashAccount || previous.Description!=row.Description)
                        throw Invalid("A reference changed. Reconcile the original before importing a correction.");
                    if(refreshReviews && previous!=row)
                    {
                        data.Postings[index]=row;
                        refreshed++;
                    }
                    continue;
                }
                if(!data.Accounts.Any(a=>a.Name==row.CashAccount)) AddAccount(row.CashAccount,AccountClass.Asset,true);
                if(!Account(row.CashAccount).Cash) throw Invalid("Account name already in use.");
                Open(row.Date,row.CashAccount);
                data.Postings.Add(row);
                known.Add(row.Reference,data.Postings.Count-1);
                count++;
            }
        }
        catch(MalformedLineException){throw Invalid("Check quoted CSV fields.");}
        if(total==0) throw Invalid("No rows found for this book.");
        return $"{count} staged · {total-count} already present · {refreshed} reviews refreshed";
    }

    public string Apply()
    {
        if(c.Date.Year is <1900 or >9900 || c.Quantity is < -1000000000000m or >1000000000000m ||
            c.Note!=null && c.Note.Any(char.IsControl))
            throw Invalid("Check date, quantity and notes.");
        Unit(c.Unit);
        Money(c.Amount,false);
        switch(c.Action)
        {
            case "record-filing":
                return RecordFiling();
            case "jurisdictions":
                var newChecks=FinanceHandoffs.AddJurisdictionChecks(data,c.Date.Year,c.Topics);
                return $"{newChecks} jurisdiction checks added for {c.Date.Year}";
            case "organize":
                if(c.Topics is not { Length:<=30 } || c.Topics.Any(key=>!FinanceOrganizer.Topics.Any(t=>t.Key==key)))
                    throw Invalid("Select the topics to review.");
                var entries=FinanceOrganizer.Checklist(c.Topics).ToList();
                if(c.IncludePrior) entries.AddRange(data.Items.Where(i=>i.Kind=="Document" && i.Date.Year==c.Date.Year-1)
                    .Select(i=>(i.Kind,i.Name)));
                var existing=data.Items.Where(i=>i.Date.Year==c.Date.Year).Select(i=>(i.Kind,i.Name)).ToHashSet();
                var added=0;
                foreach(var entry in entries.Where(existing.Add))
                {
                    data.Items.Add(new(Guid.NewGuid(),entry.Kind,entry.Name,c.Date));
                    added++;
                }
                return $"{added} new checks for {c.Date.Year}";
            case "csv": return Import(Parse(c.Csv??"",currency));
            case "trades":
                var trades=ImportTrades();
                if(trades.NewCount==0) throw Invalid("All trades have already been recorded.");
                return $"{trades.NewCount} trades recorded · {trades.KnownCount} skipped";
            case "account":
                if(c.Kind=="Cash") AddAccount(Name,AccountClass.Asset,true);
                else if(Enum.TryParse<AccountClass>(c.Kind,out var kind) && Enum.IsDefined(kind)) AddAccount(Name,kind,false);
                else throw Invalid("Choose the account class.");
                return Name;
            case "journal":
                Post(c.Date,Name,c.Lines??[]);
                return Name;
            case "post": case "transfer": return ApplyPosting();
            case "reverse": return Reverse();
            case "unmatch": return Unmatch(c.Reference);
            case "cancel":
                var pending=data.Items.FindIndex(i=>i.Id==c.Target && !i.Done && BookAnalysis.Operations.Contains(i.Kind));
                if(pending<0) throw Invalid("Choose an open obligation or reminder.");
                var cancelled=data.Items[pending];
                data.Items[pending]=cancelled with {Done=true,Cancelled=true};
                return $"{cancelled.Kind} · {cancelled.Name} · cancelled · {Name}";
            case "progress":
                var index=data.Items.FindIndex(x=>x.Id==c.Target && x.Kind=="Goal" && !x.Done);
                if(index<0 || c.Quantity<0) throw Invalid("Choose an active goal and nonnegative savings.");
                Money(c.Quantity,false);
                var goal=data.Items[index];
                data.Items[index]=goal with {Quantity=c.Quantity};
                return $"{goal.Name} · {goal.Quantity:N2} to {c.Quantity:N2}";
            case "duplicate":
                var p=BookAnalysis.Pending(data).SingleOrDefault(p=>p.Reference==c.Reference) ?? throw Invalid("Select a pending row.");
                var same=data.Postings.SingleOrDefault(x=>x.Reference==c.Account && x.Reference!=p.Reference && x.Amount==p.Amount && x.Date==p.Date);
                if(same==null || !BookAnalysis.Active(data).Any(j=>j.References.Contains(same.Reference))) throw Invalid("Choose the matching posted original.");
                Open(p.Date,p.CashAccount);
                data.Duplicates[p.Reference]=same.Reference;
                return p.Reference+" · duplicate of "+same.Reference;
            case "rule": case "forget":
                data.Rules.RemoveAll(r=>r.Merchant.Equals(Name,StringComparison.OrdinalIgnoreCase));
                if(c.Action=="rule") data.Rules.Add(new(Name,Account(Required(c.Account)).Name,c.Unit));
                return Name;
            case "item": return AddItem();
            case "finish": case "link-settlement": return Finish();
            case "unlink-settlement": return UnlinkSettlement(c.Target ?? Guid.Empty);
            case "unlink-provider":
                var match = data.ProviderMatches.SingleOrDefault(m => m.Id == c.Target)
                    ?? throw Invalid("Choose an existing provider match.");
                data.ProviderMatches.Remove(match);
                return $"{match.Provider} · {match.Movement.Kind} · removed match {match.Id:N} from {match.Journal:N}";
            case "buy": case "sell": return Trade();
            case "reconcile":
                var cash=Account(Required(c.Account));
                if(!cash.Cash || c.Date>today || data.Reconciled.Any(r=>r.Account==cash.Name && r.Through>=c.Date) ||
                    BookAnalysis.Pending(data).Any(p=>p.CashAccount==cash.Name && p.Date<=c.Date))
                    throw Invalid("Clear pending entries and select a later statement ending on or before today.");
                var balance=data.Journal.Where(j=>j.Date<=c.Date).SelectMany(j=>j.Lines)
                    .Where(l=>l.Account==cash.Name).Sum(l=>l.Debit-l.Credit);
                if(balance!=c.Amount) throw Invalid($"Statement difference {c.Amount-balance:N2}. Check the opening balance and entries.");
                data.Reconciled.Add(new(cash.Name,c.Date,balance,actor));
                return $"{cash.Name} through {c.Date:yyyy-MM-dd} · {balance:N2}";
            case "close":
                var used=data.Journal.Where(j=>j.Date<=c.Date).SelectMany(j=>j.Lines).Select(l=>l.Account).ToHashSet();
                if(c.Date>=today || c.Date.AddDays(1).Day!=1 || c.Date<=data.ClosedThrough || used.Count==0 ||
                    BookAnalysis.Pending(data).Any(p=>p.Date<=c.Date) ||
                    data.Accounts.Any(a=>a.Cash && used.Contains(a.Name) && !data.Reconciled.Any(r=>r.Account==a.Name && r.Through==c.Date)))
                    throw Invalid("Select a completed month-end and reconcile all used cash accounts through that date.");
                data.ClosedThrough=c.Date;
                return c.Date.ToString("yyyy-MM-dd");
            case "reopen":
                if(c.Date>today) throw Invalid("Choose a past period.");
                data.Reconciled.RemoveAll(r=>r.Through>=c.Date);
                if(data.ClosedThrough>=c.Date) data.ClosedThrough=new DateOnly(c.Date.Year,c.Date.Month,1).AddDays(-1);
                return $"From {c.Date:yyyy-MM-dd} · {Name}";
            case "share":
                if(c.Delegate is not Guid member || member==actor || c.Date<today || c.Date>today.AddDays(90) ||
                    c.Amount is <1900 or >9900 || decimal.Truncate(c.Amount)!=c.Amount)
                    throw Invalid("Choose a different member, year and a sharing period of up to 90 days.");
                int year=(int)c.Amount;
                data.Grants.RemoveAll(g=>g.Member==member && g.Year==year);
                data.Grants.Add(new(member,year,c.Date,BookAnalysis.Report(data,new(year,1,1),new(year,12,31))));
                return $"{member} · {year} through {c.Date:yyyy-MM-dd}";
            case "revoke":
                data.Grants.RemoveAll(g=>g.Member==c.Delegate && g.Year==c.Amount);
                return $"{c.Delegate} · {c.Amount}";
            case "revoke-external":
                if(data.ExternalReviews.RemoveAll(g=>g.Id==c.Target)!=1) throw Invalid("Choose a current review.");
                return $"External review revoked · {c.Target}";
            case "reminders":
                if(c.Kind is not ("On" or "Off")) throw Invalid("Choose a reminder preference.");
                data.ReminderRecipients.RemoveAll(id=>id==actor);
                if(c.Kind=="On") data.ReminderRecipients.Add(actor);
                return $"Private reminders · {c.Kind}";
            case "decision":
                if(!BookAnalysis.Issues(data,today).Any(i=>i.Key==c.Reference) ||
                    c.Kind is not ("Dismissed" or "Snoozed" or "Open" or "Delegated") ||
                    c.Kind=="Snoozed" && c.Date<=today || c.Kind=="Delegated" && c.Delegate==null)
                    throw Invalid("Choose a current item and a valid decision.");
                data.Decisions.RemoveAll(d=>d.Key==c.Reference);
                if(c.Kind!="Open") data.Decisions.Add(new(c.Reference!,c.Kind!,c.Kind=="Snoozed"?c.Date:null,
                    c.Kind=="Delegated"?c.Delegate:null));
                return $"{c.Reference} · {c.Kind}";
            default: throw Invalid("Unknown book operation.");
        }
    }
}
