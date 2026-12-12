namespace CSweet.Contracts.Core;

public sealed record OrganizerTopic(string Key,string Question,string Evidence,string Review);

public static class FinanceOrganizer
{
    public static readonly OrganizerTopic[] Topics =
    [
        new("wages","Did anyone receive wages?","W-2 from each employer","Compare wages and withholding independently for each employer."),
        new("family","Did household members or dependents change?","Household and care records","Review filing status, residency and dependent information."),
        new("states","Did you live or work in multiple jurisdictions?","State and local income records","Compare dates, locations, allocations and payments."),
        new("trade","Did you have freelance or self-employment activity?","1099 forms and receipts by business","Reconcile receipts, mileage and expenses to each trade."),
        new("rental","Did you rent out property?","Lease, mortgage and improvement records","Compare ownership, use, rent and capital purchases by property."),
        new("investments","Did you have investment or digital asset activity?","Brokerage statements and lot history","Reconcile proceeds, fees, basis and opening positions."),
        new("pass-through","Did you receive partnership or shareholder allocations?","K-1 for each interest","Track separate interests, basis changes and distributions."),
        new("retirement","Did you receive retirement benefits or make contributions?","Benefit and retirement statements","Compare contributions, distributions and withholding."),
        new("education","Did you pay for education or dependent care?","Tuition and care statements","Ask the preparer to check eligibility against this year's sources."),
        new("payments","Did you make estimated payments?","Federal, state and local payment confirmations","Match payments to the correct year and jurisdiction."),
        new("carry","Do you have prior-year amounts to revisit?","Prior return and carryforward schedules","Verify remaining amounts before using them this year."),
        new("employees","Did the business employ people or contractors?","Payroll and contractor records","Reconcile compensation, withholding and year-end reports."),
        new("assets","Did you buy, improve or sell long-lived assets?","Asset ledger and purchase or sale documents","Check service dates, prior schedules and disposal records.")
    ];

    public static IEnumerable<(string Kind,string Name)> Checklist(IEnumerable<string> keys)
    {
        yield return ("Tax question","Confirm the filing year, entity and applicable jurisdictions");
        foreach(var topic in Topics.Where(t=>keys.Contains(t.Key)))
        {
            yield return ("Document",topic.Evidence);
            yield return ("Tax question",topic.Review);
        }
        yield return ("Opportunity","Review savings opportunities against dated official publications");
        yield return ("Filing review","Check unsupported forms, missing periods and final workpapers with a preparer");
    }
}
