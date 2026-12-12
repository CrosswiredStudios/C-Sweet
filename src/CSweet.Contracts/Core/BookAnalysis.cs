namespace CSweet.Contracts.Core;

// All projections derive from signed journal lines. An income statement covers a period,
// while balance sheet values include opening balances and all prior earnings.
public static class BookAnalysis
{
    public static readonly string[] Units = ["Property", "Business", "Household", "Portfolio"];
    public static readonly string[] Tax = ["Document", "Tax question", "Opportunity", "Payment", "Carryforward", "Filing review"];
    public static readonly string[] Operations = ["Invoice", "Bill", "Subscription", "Payroll", "Lease", "Maintenance", "Reminder"];
    public static readonly string[] Planning = ["Goal", "Scenario", "Asset schedule", "Loan", "Mileage"];
    public static readonly string[] Kinds = [..Units, ..Operations, ..Planning, ..Tax];

    public static BookReport Report(BookData book, DateOnly from, DateOnly to, string? unit = null)
    {
        var chart = book.Accounts.ToDictionary(a => a.Name);
        var lines = book.Journal.Where(j => j.Date <= to)
            .SelectMany(j => j.Lines.Where(l => unit == null || l.Unit == unit).Select(l => (j.Date, Line:l))).ToArray();
        var totals = lines.Where(l => l.Date >= from || chart[l.Line.Account].Class is not (AccountClass.Expense or AccountClass.Income))
            .GroupBy(l => l.Line.Account)
            .Select(g => new BookTotal(g.Key,chart[g.Key].Class,g.Sum(l => l.Line.Debit),g.Sum(l => l.Line.Credit)))
            .OrderBy(t=>t.Class).ThenBy(t=>t.Account).ToArray();
        decimal Sum(AccountClass kind) => totals.Where(t => t.Class == kind).Sum(t => t.Balance);
        var retained = lines.Where(l => l.Date < from && chart[l.Line.Account].Class is AccountClass.Income or AccountClass.Expense)
            .Sum(l=>l.Line.Credit-l.Line.Debit);
        var pending = Pending(book).Count(p=>p.Date<=to);
        return new(totals,Sum(AccountClass.Income),Sum(AccountClass.Expense),Sum(AccountClass.Asset),
            Sum(AccountClass.Liability),Sum(AccountClass.Equity)+retained,
            totals.Where(t=>chart[t.Account].Cash).Sum(t=>t.Balance),pending);
    }

    public static IEnumerable<Journal> Active(BookData book)
    {
        var reversed = book.Journal.Where(j => j.Reverses.HasValue).Select(j => j.Reverses).ToHashSet();
        return book.Journal.Where(j => j.Reverses == null && !reversed.Contains(j.Id));
    }

    public static bool CanSettle(BookItem item) => !item.Done && !item.Cancelled &&
        item.Kind is "Bill" or "Subscription" or "Payroll" or "Invoice" or "Lease";

    public static decimal SettlementAmount(BookItem item) =>
        item.Kind is "Invoice" or "Lease" ? item.Amount : -item.Amount;

    // Only a single, unsplit bank posting can settle one obligation. Transfers,
    // manual journals and settlements with an existing owner cannot be reused.
    public static IEnumerable<PostedPayment> PostedPayments(BookData book)
    {
        var used = book.SettlementLinks.Values.Select(link => link.Entry).ToHashSet();
        var bank = book.Postings.ToDictionary(row => row.Reference);
        var cash = book.Accounts.Where(a => a.Cash).Select(a => a.Name).ToHashSet();
        foreach (var entry in Active(book))
        {
            if (entry.Item != null || used.Contains(entry.Id) || entry.References is not [var reference] ||
                !bank.TryGetValue(reference, out var posting) || entry.Date != posting.Date ||
                entry.Lines is not [var payment, var offset] || payment.Account != posting.CashAccount ||
                !cash.Contains(payment.Account) || cash.Contains(offset.Account) || payment.Unit != offset.Unit ||
                payment.Debit - payment.Credit != posting.Amount || offset.Credit - offset.Debit != posting.Amount)
                continue;
            yield return new(entry.Id, entry.Date, payment.Account, offset.Account, entry.Memo, posting.Amount, payment.Unit);
        }
    }

    public static IEnumerable<PostedPayment> SettlementCandidates(BookData book, BookItem item) =>
        PostedPayments(book).Where(p => CanSettle(item) && p.Unit == item.Unit && p.Amount == SettlementAmount(item) &&
            !(p.Date <= book.ClosedThrough) && !book.Reconciled.Any(r => r.Account == p.CashAccount && p.Date <= r.Through));

    public static BookPosting[] Pending(BookData book)
    {
        var used = Active(book).SelectMany(j => j.References).ToHashSet();
        return book.Postings.Where(p => !used.Contains(p.Reference) &&
            !(book.Duplicates.TryGetValue(p.Reference,out var original) && used.Contains(original))).OrderBy(p=>p.Date).ToArray();
    }

    public static BookRule? Match(BookData book, BookPosting p) =>
        book.Rules.Where(r => p.Description.Contains(r.Merchant, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r=>r.Merchant.Length).FirstOrDefault();

    public static bool Transfer(BookPosting a, BookPosting b) => a.CashAccount != b.CashAccount &&
        a.Amount == -b.Amount && Math.Abs(a.Date.DayNumber-b.Date.DayNumber)<=5;

    public static IEnumerable<BookIssue> Issues(BookData book, DateOnly today)
    {
        var pending = Pending(book);
        // Only same-day transfers can be matched automatically. Track two distinct
        // accounts per key to keep matching linear even for large payroll files.
        var groups = pending.GroupBy(p=>(p.Amount,p.Date))
            .ToDictionary(g=>g.Key,g=>g.DistinctBy(x=>x.CashAccount).Take(2).ToArray());
        var duplicates = book.Postings.GroupBy(p=>(p.Date,p.Amount,Merchant:p.Description.Trim().ToUpperInvariant()))
            .Where(g=>g.Count()>1).SelectMany(g=>g.Select(p=>p.Reference)).ToHashSet();
        foreach (var p in pending)
        {
            var other = groups.GetValueOrDefault((-p.Amount,p.Date))?.FirstOrDefault(b=>Transfer(p,b));
            string reason = duplicates.Contains(p.Reference) ? "Possible duplicate" :
                other != null ? $"Possible transfer · {other.CashAccount}" : "Choose ledger accounts";
            yield return new("posting/"+p.Reference, reason, $"{p.Description} · {p.Amount:N2}", p.Date,"Review");
        }
        foreach (var p in book.Postings.Where(p=>p.TaxReview && !p.Evidence))
            yield return new("tax/"+p.Reference,"Tax evidence requested",p.Description,p.Date,"Tax center");
        foreach (var item in book.Items.Where(i=>!i.Done && !Units.Contains(i.Kind) &&
            i.Kind is not ("Scenario" or "Mileage" or "Payment" or "Carryforward") && i.Date <= today.AddDays(14)))
        {
            var section = Tax.Contains(item.Kind) ? "Tax center" : Operations.Contains(item.Kind) ? "Operations" : "Planning";
            yield return new("item/"+item.Id.ToString("N"), item.Kind+(item.Date<today?" · overdue":" · upcoming"),
                item.Name,item.Date,section);
        }
    }

    public static ProjectionPoint[] Project(decimal opening,decimal receipts,decimal outgoings,
        decimal changePercent,decimal extraMonthly,decimal upfront,int months)
    {
        if(months is <1 or >600 || changePercent is < -100 or >1000 ||
            new[]{receipts,outgoings,extraMonthly,upfront}.Any(x=>x<0 || x>1_000_000_000_000m) ||
            opening is < -1_000_000_000_000_000m or > 1_000_000_000_000_000m)
            throw new ArgumentException("Check the forecast inputs.");
        var income = decimal.Round(receipts*(100+changePercent)/100,2);
        return Enumerable.Range(1,months).Select(i=>new ProjectionPoint(i,income,outgoings+extraMonthly,
            opening-upfront+i*(income-outgoings-extraMonthly))).ToArray();
    }

    public static DueBucket[] Obligations(BookData book, DateOnly asOf, string? unit = null)
    {
        var active = book.Items.Where(i => !i.Done && (unit == null || i.Unit == unit) &&
            i.Kind is "Invoice" or "Lease" or "Bill" or "Subscription" or "Payroll").ToArray();
        DueBucket Bucket(string label, int start, int end)
        {
            var subset = active.Where(i => i.Date.DayNumber - asOf.DayNumber >= start &&
                i.Date.DayNumber - asOf.DayNumber <= end).ToArray();
            return new(label,
                subset.Where(i => i.Kind is "Invoice" or "Lease").Sum(i => i.Amount),
                subset.Where(i => i.Kind is "Bill" or "Subscription" or "Payroll").Sum(i => i.Amount));
        }
        return [Bucket("Overdue", int.MinValue, -1), Bucket("Today through day 7", 0, 7),
            Bucket("Days 8–30", 8, 30), Bucket("Later", 31, int.MaxValue)];
    }

    // Fixed rate, monthly compounding and payments at month end. Keep the final
    // balance exact by settling the remaining principal on the last installment.
    public static Installment[] LoanPlan(decimal principal, decimal annualRate, int months)
    {
        if (months is < 1 or > 600 || annualRate is < 0 or > 100 ||
            principal is <= 0 or > 1_000_000_000_000m || decimal.Round(principal,2) != principal)
            throw new ArgumentException("Enter principal, rate from 0 to 100 and a term from 1 to 600 months.");
        decimal rate = annualRate / 1200m, discount = 1, presentValue = 0;
        for (int i = 0; i < months; i++)
        {
            discount /= 1 + rate;
            presentValue += discount;
        }
        var payment = decimal.Round(principal / presentValue, 2);
        var plan = new List<Installment>(months);
        for (int n = 1; n <= months && principal > 0; n++)
        {
            var interest = decimal.Round(principal * rate, 2);
            var paid = n == months ? principal : Math.Min(principal, Math.Max(0, payment - interest));
            principal -= paid;
            plan.Add(new(n,paid,interest,principal));
        }
        return plan.ToArray();
    }

    public static string Workpapers(BookView book,int year)
    {
        var report = Report(book.Data,new(year,1,1),new(year,12,31));
        var text = new System.Text.StringBuilder();
        text.AppendLine($"Finance review · {year} · {book.Currency} · {book.Revision:N}");
        text.AppendLine($"Recorded items only. {report.Pending} imported rows pending through year-end. Confirm complete coverage.");
        text.AppendLine($"Income {report.Income:N2}   Expenses {report.Expense:N2}   Result {report.Profit:N2}");
        text.AppendLine($"Assets {report.Assets:N2}   Liabilities {report.Liabilities:N2}   Opening earnings and equity {report.Equity:N2}");
        foreach(var t in report.Accounts) text.AppendLine($"{t.Class} · {t.Account} · {t.Balance:N2}");
        text.AppendLine("\nJournal · date / ID / description / account / debit / credit / unit");
        foreach(var j in book.Data.Journal.Where(j=>j.Date.Year==year).OrderBy(j=>j.Date))
        {
            text.AppendLine($"{j.Date:yyyy-MM-dd} {j.Id:N} {j.Memo} {string.Join(", ",j.References)}");
            foreach(var l in j.Lines) text.AppendLine($"    {l.Account}   {l.Debit:N2}   {l.Credit:N2}    {l.Unit}");
        }
        text.AppendLine("\nSupporting schedules and checklist");
        foreach(var i in book.Data.Items.Where(i=>i.Date.Year==year || Units.Contains(i.Kind)))
            text.AppendLine($"{i.Date:yyyy-MM-dd} {i.Kind} · {i.Name} · {i.Unit} · {i.Amount:N2} × {i.Quantity} · {i.Note} · {(i.Cancelled?"Cancelled":i.Done?"Reviewed":"On record")}");
        foreach(var r in book.Data.Reconciled.Where(r=>r.Through.Year==year))
            text.AppendLine($"Reconciled {r.Account} through {r.Through:yyyy-MM-dd} at {r.Balance:N2}");
        foreach(var p in Pending(book.Data).Where(p=>p.Date.Year==year))
            text.AppendLine($"Pending · {p.Date:yyyy-MM-dd} · {p.Description} · {p.Amount:N2}");
        return text.ToString();
    }
}
