namespace CSweet.Contracts.Analytics;

public enum InferenceAnalyticsWindow
{
    Last24Hours,
    Last7Days,
    Last30Days
}

public sealed record InferenceAnalyticsResponse(
    string Window,
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd,
    DateTimeOffset GeneratedAt,
    InferenceAnalyticsTotalsResponse Totals,
    IReadOnlyList<EmployeeModelInferenceUsageResponse> Employees);

public sealed record InferenceAnalyticsTotalsResponse(
    int RequestCount,
    long InputTokens,
    long OutputTokens,
    long TotalTokens)
{
    public InferenceCostSummary Cost { get; init; } = new();
    public InferenceUsageCoverage Coverage { get; init; } = new();
}

public sealed record EmployeeModelInferenceUsageResponse(
    Guid? EmployeeId,
    string EmployeeName,
    bool IsActive,
    string AgentKey,
    Guid? ProviderProfileId,
    string? ProviderName,
    string? Model,
    bool IsCurrentModel,
    int RequestCount,
    long InputTokens,
    long OutputTokens,
    long TotalTokens,
    DateTimeOffset? LastUsedAt)
{
    public InferenceCostSummary Cost { get; init; } = new();
    public InferenceUsageCoverage Coverage { get; init; } = new();
}

public sealed record InferenceCostSummary(decimal LowUsd = 0, decimal HighUsd = 0, long PricedCalls = 0, long UnpricedCalls = 0);

public sealed record InferencePriceReceipt(Guid CallId, DateTimeOffset StartedAt, Guid ProviderProfileId,
    string? Model, Guid? EmployeeId, string? Employee, Guid? ProjectId, string? Project, Guid? WorkId, string? Work,
    long? InputTokens, long? OutputTokens, int? CachedInputTokens, int? ReasoningTokens,
    decimal? LowUsd, decimal? HighUsd, Guid? VersionId, string? CatalogProvider, DateTimeOffset? RateObservedAt,
    string? TariffJson, string Status)
{
    public Guid? FallbackFromReceiptId { get; init; }
    public Guid? FallbackPreferenceId { get; init; }
    public CSweet.Contracts.Llm.ModelListPrice? BaseRates { get; init; }
    public IReadOnlyList<ProviderAttemptCharge> Charges { get; init; } = [];
    public bool LocalForThisJob { get; init; }
    public string? ProviderName { get; init; }
    public bool IsCeoProviderTest { get; init; }
}

public sealed record ProviderAttemptCharge(int Attempt, decimal Reserved, decimal? Final, string? Source, Guid PriceVersionId, Guid? DecisionId)
{
    public string? SupplierReference { get; init; }
}

public sealed record InferenceUsageCoverage
{
    public long InputReportedCalls { get; init; }
    public long OutputReportedCalls { get; init; }
    public long FullyReportedCalls { get; init; }
    public long PendingCalls { get; init; }
    public long UnknownCalls { get; init; }
}
