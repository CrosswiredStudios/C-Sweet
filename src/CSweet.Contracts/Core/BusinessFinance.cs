namespace CSweet.Contracts.Core;

public sealed record FinanceScope(string Kind, Guid Id, string Name, decimal? LimitUsd, bool Monthly, long Revision);
public sealed record FinanceScopeUpdate(string Kind, Guid Id, decimal? MonthlyUsd, long ExpectedRevision);
public sealed record PurchaseReceipt(decimal? PaidUsd, string Reference);
public sealed record OpenPurchase(Guid Id, string Purpose, decimal ReservedUsd);
public sealed record FinanceSpend(string Category, string Agent, string? Provider, decimal Spent, decimal Reserved, Guid? AgentId,
    decimal EstimateLow = 0, decimal EstimateHigh = 0, Guid? ProviderId = null);
public sealed record BusinessFinance(DateTimeOffset Month, decimal? InferenceLimit, bool Monthly, decimal? InferenceAvailable,
    decimal? PurchaseAllowance, decimal? PurchaseAvailable, bool CanEdit, IReadOnlyList<FinanceSpend> Spending,
    IReadOnlyList<FinanceScope> Scopes, int UnsettledUsageCount)
{
    public IReadOnlyList<OpenPurchase> OpenPurchases { get; init; } = [];
    public static bool ValidAmount(decimal? value) => value is null ||
        value >= 0 && value <= 1_000_000_000m && decimal.Round(value.Value, 2) == value;
}
