namespace CSweet.Contracts.Core;

public enum AccountClass { Asset, Liability, Equity, Income, Expense }
public sealed record LedgerAccount(string Name, AccountClass Class, bool Cash = false);
public sealed record LedgerLine(string Account, decimal Debit, decimal Credit, string? Unit = null);
public sealed record Journal(Guid Id, DateOnly Date, string Memo, LedgerLine[] Lines,
    string[] References, Guid? Reverses = null, Guid? Item = null);
public sealed record BookPosting(string Reference, DateOnly Date, string CashAccount, decimal Amount,
    string Description, string? Suggested, bool TaxReview, bool Evidence, string Origin);
public sealed record BookRule(string Merchant, string Account, string? Unit);
public sealed record SettlementLink(Guid Entry, Guid Request);
public sealed record PostedPayment(Guid Entry, DateOnly Date, string CashAccount, string Offset,
    string Description, decimal Amount, string? Unit);
public sealed record Reconciliation(string Account, DateOnly Through, decimal Balance, Guid Actor);
public sealed record BookEvent(Guid RequestId, string Digest, Guid Actor, DateTimeOffset At, string Action,
    string Detail, Guid Revision);
public sealed record BookItem(Guid Id, string Kind, string Name, DateOnly Date, decimal Amount = 0,
    decimal Quantity = 0, string? Unit = null, string? Note = null, bool Done = false, int RepeatMonths = 0,
    bool Cancelled = false);
public sealed record ReviewDecision(string Key, string Status, DateOnly? Until, Guid? Delegate);
public sealed record BookChange(Guid Revision, Guid RequestId, string Action, DateOnly Date,
    string? Name = null, decimal Amount = 0, string? Account = null, string? Unit = null, string? Note = null,
    string? Reference = null, Guid? Target = null, LedgerLine[]? Lines = null, Guid? Snapshot = null,
    string? Csv = null, decimal Quantity = 0, int RepeatMonths = 0, string? Kind = null, Guid? Delegate = null,
    string[]? Topics = null, bool IncludePrior = false)
{
    // Preserve serialized command digests for retries from before the filing log existed.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FilingReport? Filing { get; init; }
}

public sealed class BookData
{
    public List<LedgerAccount> Accounts { get; init; } =
    [
        new("Cash",AccountClass.Asset,true), new("Receivables",AccountClass.Asset),
        new("Equipment",AccountClass.Asset), new("Investments",AccountClass.Asset),
        new("Real estate",AccountClass.Asset), new("Accumulated depreciation",AccountClass.Asset),
        new("Payables",AccountClass.Liability), new("Loans",AccountClass.Liability),
        new("Payroll payable",AccountClass.Liability), new("Owner equity",AccountClass.Equity),
        new("Sales",AccountClass.Income), new("Services",AccountClass.Income), new("Wages",AccountClass.Income),
        new("Rent received",AccountClass.Income), new("Realized gains",AccountClass.Income),
        new("Other income",AccountClass.Income), new("Interest income",AccountClass.Income),
        .. new[]{"Payroll","Software","Supplies","Professional fees","Advertising","Insurance","Travel","Rent",
            "Utilities","Taxes","Interest","Maintenance","Depreciation","Housing","Groceries","Medical","Charity",
            "Education","Transport","Other expense"}.Select(n=>new LedgerAccount(n,AccountClass.Expense))
    ];
    public List<BookPosting> Postings { get; init; } = [];
    public List<Journal> Journal { get; init; } = [];
    public Dictionary<Guid,SettlementLink> SettlementLinks { get; init; } = [];
    public List<ProviderMatch> ProviderMatches { get; init; } = [];
    public List<FilingEntry> FilingHistory { get; init; } = [];
    public List<BookItem> Items { get; init; } = [];
    public List<BookRule> Rules { get; init; } = [];
    public List<ReviewDecision> Decisions { get; init; } = [];
    public List<Reconciliation> Reconciled { get; init; } = [];
    public List<BookEvent> Events { get; init; } = [];
    public List<BookGrant> Grants { get; init; } = [];
    public List<ExternalReviewGrant> ExternalReviews { get; init; } = [];
    public List<Guid> ReminderRecipients { get; init; } = [];
    public Dictionary<string,string> Duplicates { get; init; } = [];
    public Dictionary<string,ImportedTrade> ImportedTrades { get; init; } = [];
    public DateOnly? ClosedThrough { get; set; }
}

public sealed record BookView(Guid Revision, string Currency, DateOnly Today, BookData Data);
public sealed record BookIssue(string Key, string Title, string Detail, DateOnly Date, string Section);
public sealed record BookTotal(string Account, AccountClass Class, decimal Debit, decimal Credit)
{
    public decimal Balance => Class is AccountClass.Asset or AccountClass.Expense ? Debit-Credit : Credit-Debit;
}
public sealed record BookReport(BookTotal[] Accounts, decimal Income, decimal Expense, decimal Assets,
    decimal Liabilities, decimal Equity, decimal Cash, int Pending)
{
    public decimal Profit => Income - Expense;
    public decimal NetAssets => Assets - Liabilities;
}
public sealed record ProjectionPoint(int Month, decimal Receipts, decimal Outgoings, decimal Balance);
public sealed record Installment(int Month, decimal Principal, decimal Interest, decimal Balance);
public sealed record DueBucket(string Label,decimal Incoming,decimal Outgoing);
public sealed record BookBackup(Guid Revision, byte[] Content);
public sealed record ImportedTrade(Guid Entry,string Fingerprint);
public sealed record TradePreview(int NewCount,int KnownCount,int ReversedCount,decimal CashChange,decimal Gain,
    DateOnly From,DateOnly To,string[] Securities);
public sealed record BookGrant(Guid Member, int Year, DateOnly Through, BookReport Summary);
public sealed record ReviewPairing(string Email, string Code, DateTimeOffset Expires);
public sealed record ExternalReview(string Label, int Year, string Currency, DateOnly Through,
    decimal Income, decimal Expenses, decimal Cash, decimal Assets, decimal Liabilities, int Pending);
public sealed record ExternalReviewGrant(Guid Id, Guid Issuer, Guid Recipient, string Email, ExternalReview Summary);
public sealed record FinanceAlert(Guid Item, bool Personal, string Currency, DateOnly Due);
public sealed record BookMember(Guid Id, string Name);
public sealed record SharedBooks(Guid Owner, string Currency, BookGrant Grant);
public sealed record CompanyFigures(string Company, decimal Income, decimal Expenses, decimal Cash, int Pending);
