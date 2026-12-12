namespace CSweet.Contracts.Core;

public sealed record FinanceColleague(Guid Id, string Name, string? Role, Guid InstallationId);
public sealed record FinanceDirectory(Guid MemberId, bool CanViewBusiness, FinanceColleague[] Agents);

public sealed record FinanceQuery(string? Month = null, string? Currency = null, string? Account = null,
    string? Filter = null, string? Search = null, int Offset = 0, Guid? Revision = null, string? Category = null);

public sealed record FinanceAccount(string Key, string Name, string Currency, decimal? Balance,
    DateTimeOffset? AsOf, bool Shared, bool BelowLimit);

public sealed record FinanceReview(string Category, bool TaxReview, string Note,
    Guid? DocumentId = null, Guid? DocumentRevisionId = null);

public sealed record FinancePosting(string Reference, string Account, string Name, DateTimeOffset Posted,
    decimal Amount, string Description, bool Recurring, bool Unusual, FinanceReview? Review,
    string? ReceiptType, DateTimeOffset? ReviewedAt);

public sealed record FinanceChange(Guid Revision, string Reference, FinanceReview? Review,
    byte[]? Receipt = null, bool RemoveReceipt = false);

public sealed record FinanceBudget(Guid Revision, string Currency, decimal? MonthlyLimit);
public sealed record FinanceCategory(string Name, int Entries, decimal In, decimal Out);
public sealed record FinancePeriod(string Month, decimal In, decimal Out, bool Partial);
public sealed record FinanceCashReport(int Posted, decimal In, decimal Out, decimal TransfersIn, decimal TransfersOut,
    decimal Income, decimal Expenses, int Unreviewed, int TaxReview, int Unusual, int Recurring,
    decimal? Balance, decimal? Budget, decimal? Forecast, decimal? Runway, decimal? PriorOut,
    FinanceCategory[] Categories, FinancePeriod[] Periods);

public sealed record FinanceWorkspace(Guid Revision, string Status, DateTimeOffset? From, DateTimeOffset? Until,
    bool IsStatement, int? Year, Guid? Officer, Guid? Reviewer, FinanceAccount[] Accounts, string Currency,
    string Month, string[] Months, bool Partial, int[] MissingMonths, FinanceCashReport? Report,
    int Matches, FinancePosting[] Postings);

public static class FinanceCategories
{
    public const int PageSize = 40;
    public const int MaxReceiptBytes = 4 * 1024 * 1024;
    public const string Transfer = "Transfer";
    public const string Excluded = "Financing or owner activity";
    public const string Other = "Other";
    public const string Pending = "Unreviewed";
    public static readonly string[] Company = ["Sales", "Services", "Payroll", "Software", "Equipment",
        "Supplies", "Professional fees", "Advertising", "Insurance", "Travel", "Rent", "Utilities",
        "Taxes", "Interest", "Other income", Other, Transfer, Excluded];
    public static readonly string[] Personal = ["Wages", "Housing", "Groceries", "Medical", "Insurance",
        "Education", "Charity", "Transport", "Rental property", "Business", "Taxes", "Interest",
        "Other income", Other, Transfer, Excluded];
}
