namespace CSweet.Contracts.Core;

// This contract is an inspectable, read-only handoff. It deliberately contains
// no account routing details, taxpayer IDs, provider commands or signing data.
public sealed record FinanceReviewRequest(Guid Revision, int Year, string Purpose, Guid[] Selected);
public sealed record FinanceReviewLine(Guid Reference, string Kind, string Label, DateOnly Date,
    decimal Amount, string? Unit, bool Reviewed);
public sealed record FinanceReviewPacket(string Schema, string Status, string Purpose, string Scope,
    int Year, string Currency, Guid Revision, FinanceReviewLine[] Rows, decimal Total,
    string[] Checks, string[] OpenJurisdictions);

public static class FinanceHandoffs
{
    public const string Payments = "Payments";
    public const string Payroll = "Payroll";
    public const string Tax = "Tax";
    public static readonly string[] Jurisdictions =
        ("US AK AL AR AS AZ CA CO CT DC DE FL GA GU HI IA ID IL IN KS KY LA MA MD ME MI MN MO MP MS MT " +
         "NC ND NE NH NJ NM NV NY OH OK OR PA PR RI SC SD TN TX UT VA VI VT WA WI WV WY").Split(' ');

    private static string[] Steps(string code) =>
    [
        $"{code} · Confirm applicability, residence or nexus and local obligations",
        $"{code} · Verify dated official instructions, required forms and filing deadlines",
        $"{code} · Reconcile amounts, payments and credits to the reviewed draft",
        $"{code} · Check outstanding exceptions and obtain human sign-off"
    ];

    public static int AddJurisdictionChecks(BookData data, int year, string[]? codes)
    {
        if (year is < 1901 or > 9900 || codes is not {Length: > 0 and <= 57} ||
            codes.Any(code => !Jurisdictions.Contains(code)))
            throw new ArgumentException("Select the year and jurisdictions to review.");
        var existing = data.Items.Where(i=>i.Date.Year==year && i.Kind=="Filing review").Select(i=>i.Name).ToHashSet();
        int added = 0;
        foreach (var name in codes.Distinct().SelectMany(Steps).Where(existing.Add))
        {
            data.Items.Add(new(Guid.NewGuid(),"Filing review",name,new(year,12,31)));
            added++;
        }
        return added;
    }

    public static bool Eligible(BookItem item, int year, string purpose) =>
        item.Date.Year == year && !item.Cancelled && purpose switch
        {
            Payments => !item.Done && item.Kind is "Bill" or "Subscription",
            Payroll => !item.Done && item.Kind == "Payroll",
            Tax => BookAnalysis.Tax.Contains(item.Kind),
            _ => false
        };

    public static FinanceReviewPacket Prepare(BookView book, bool personal, FinanceReviewRequest request)
    {
        if (request.Revision != book.Revision || book.Revision == Guid.Empty)
            throw new InvalidOperationException("The book changed. Refresh and select the records again.");
        if (request.Year is < 1901 or > 9900 || request.Purpose is not (Payments or Payroll or Tax) ||
            request.Selected is not {Length: > 0 and <= 1000} ||
            request.Selected.Distinct().Count()!=request.Selected.Length)
            throw new ArgumentException("Select 1 to 1,000 distinct records in one year.");
        var ids = request.Selected.ToHashSet();
        var eligible = book.Data.Items.Where(i=>Eligible(i,request.Year,request.Purpose)).ToArray();
        var selected = eligible.Where(i=>ids.Contains(i.Id)).OrderBy(i=>i.Date).ThenBy(i=>i.Id).ToArray();
        if (selected.Length != ids.Count || (request.Purpose == Tax && eligible.Length != ids.Count))
            throw new ArgumentException("Check the year and selected records. Tax exports include the complete organizer.");
        var lines = selected.Select(i=>new FinanceReviewLine(i.Id,i.Kind,i.Name,i.Date,i.Amount,i.Unit,i.Done)).ToArray();
        var checks = new List<string>();
        var incomplete = new List<string>();
        decimal total;
        if (request.Purpose == Tax)
        {
            total = lines.Where(i=>i.Kind=="Payment").Sum(i=>i.Amount);
            var yearEnd = new DateOnly(request.Year,12,31);
            var pending = BookAnalysis.Pending(book.Data).Count(p=>p.Date<=yearEnd);
            if (pending > 0) checks.Add($"{pending} unposted transactions through year-end.");
            if (book.Data.ClosedThrough is not DateOnly through || through < yearEnd)
                checks.Add("Check book coverage and reconcile through year-end.");
            var questions = lines.Count(i=>!i.Reviewed && i.Kind is "Tax question" or "Opportunity" or "Document" or "Filing review");
            if (questions>0) checks.Add($"{questions} open organizer items.");
            var reviews = lines.Where(l=>l.Kind=="Filing review").ToArray();
            foreach (var code in Jurisdictions)
            {
                var steps = Steps(code);
                if (code!="US" && !reviews.Any(r=>steps.Contains(r.Label))) continue;
                if (!steps.All(name=>reviews.Any(r=>r.Label==name && r.Reviewed))) incomplete.Add(code);
            }
            checks.Add("Verify the full jurisdiction list, applicable year, official forms and computations independently. These are recorded checks only.");
        }
        else
        {
            total = lines.Sum(i=>i.Amount);
            if (lines.Any(i=>i.Amount<=0)) throw new ArgumentException("All payment amounts must be positive.");
            foreach (var cluster in lines.GroupBy(i=>(i.Date,i.Amount,i.Unit)).Where(g=>g.Count()>1))
                checks.Add(FormattableString.Invariant($"Check {cluster.Count()} equal amounts on {cluster.Key.Date:yyyy-MM-dd} for duplicates."));
            var debits = BookAnalysis.Pending(book.Data).Select(p=>(p.Date,p.Amount)).ToHashSet();
            if (lines.Any(i=>debits.Contains((i.Date,-i.Amount))))
                checks.Add("A pending bank debit matches a selected amount and date. Check for prior payment.");
            var posted = BookAnalysis.PostedPayments(book.Data).Select(p => (p.Date, p.Amount, p.Unit)).ToHashSet();
            if (lines.Any(i => posted.Contains((i.Date, -i.Amount, i.Unit))))
                checks.Add("An already posted bank debit matches a selected amount, date and unit. Review existing settlements before paying.");
            checks.Add(request.Purpose==Payroll
                ? "Confirm the pay period, employee records, gross-to-net calculations and withholding with the payroll provider."
                : "Confirm payees, prior settlements, amounts and due dates with the payment provider.");
        }
        return new("csweet.finance.review.v1","review-only",request.Purpose,personal?"personal":"business",
            request.Year,book.Currency,book.Revision,lines,total,checks.ToArray(),incomplete.ToArray());
    }
}
