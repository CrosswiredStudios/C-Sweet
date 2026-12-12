using System.Globalization;

namespace CSweet.Contracts.Core;

public static class BookBriefing
{
    public static string Draft(BookView book,int year)
    {
        var data=book.Data;
        var end=new DateOnly(year,12,31);
        var current=BookAnalysis.Report(data,new(year,1,1),end);
        var prior=BookAnalysis.Report(data,new(year-1,1,1),new(year-1,12,31));
        var open=data.Items.Where(i=>!i.Done && i.Date.Year==year).ToArray();
        var units=data.Items.Where(i=>i.Kind=="Property").Select(i=>BookAnalysis.Report(data,new(year,1,1),end,i.Name)).ToArray();
        var goals=open.Where(i=>i.Kind=="Goal").ToArray();
        var facts=new Dictionary<string,decimal>
        {
            ["Year"]=year,["Income"]=current.Income,["Expenses"]=current.Expense,["Prior result"]=prior.Profit,
            ["Cash"]=current.Cash,["Pending"]=current.Pending,
            ["Duplicates"]=BookAnalysis.Issues(data,book.Today).Count(i=>i.Date<=end && i.Title=="Possible duplicate"),
            ["Unmatched"]=data.Accounts.Count(a=>a.Cash && current.Accounts.Any(t=>t.Account==a.Name) &&
                !data.Reconciled.Any(r=>r.Account==a.Name && r.Through==end)),
            ["Open invoices"]=open.Where(i=>i.Kind=="Invoice").Sum(i=>i.Amount),
            ["Overdue invoices"]=open.Where(i=>i.Kind=="Invoice" && i.Date<book.Today).Sum(i=>i.Amount),
            ["Bills"]=open.Where(i=>i.Kind is "Bill" or "Subscription").Sum(i=>i.Amount),
            ["Payroll"]=open.Where(i=>i.Kind=="Payroll").Sum(i=>i.Amount),
            ["Properties"]=units.Length,["Property income"]=units.Sum(u=>u.Income),["Property costs"]=units.Sum(u=>u.Expense),
            ["Open rent"]=open.Where(i=>i.Kind=="Lease").Sum(i=>i.Amount),
            ["Saved"]=goals.Sum(i=>i.Quantity),["Targets"]=goals.Sum(i=>i.Amount),
            ["Goal gaps"]=goals.Sum(i=>Math.Max(0,i.Amount-i.Quantity)),
            ["Reopens"]=data.Events.Count(e=>e.Action=="reopen"),["Reversals"]=data.Events.Count(e=>e.Action=="reverse")
        };
        return "Finance review v1\nCurrency="+book.Currency+"\n"+
            string.Join("\n",facts.Select(pair=>pair.Key+"="+pair.Value.ToString("0.##",CultureInfo.InvariantCulture)));
    }
}
