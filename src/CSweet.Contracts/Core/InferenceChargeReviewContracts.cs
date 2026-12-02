namespace CSweet.Contracts.Core;

public sealed record SupplierUsageReceipt(string SupplierReference, string Model,
    [property: System.Text.Json.Serialization.JsonRequired] long InputTokens,
    [property: System.Text.Json.Serialization.JsonRequired] long OutputTokens, int? CachedTokens = null, int? ReasoningTokens = null);
public sealed record ProposeChargeCorrection(Guid RequestId, [property: System.Text.Json.Serialization.JsonRequired] decimal ChargeUsd, string Evidence);
public sealed record ChargeCorrectionView(Guid Id, decimal ChargeUsd, string Evidence, string Status, Guid ProposedBy, DateTimeOffset ProposedAt,
    Guid? DecidedBy, DateTimeOffset? DecidedAt, decimal? PreviousSettledUsd);
public sealed record InferenceHold(Guid Id, Guid CallId, int Attempt, string Provider, string Model, string? Employee, string? Project,
    string? Work, Guid? WorkId, decimal MaximumUsd, decimal? SettledUsd, DateTimeOffset ReservedAt, string Reason, bool CanReview,
    string? Source, DateTimeOffset? SettledAt, Guid PriceVersionId, string? SupplierReference, decimal? SupplierExactUsd,
    ChargeCorrectionView? Pending, long? InputTokens, long? OutputTokens, int? CachedTokens, int? ReasoningTokens,
    CSweet.Contracts.Llm.ModelListPrice? Price, string? TariffJson);
public sealed record InferenceHoldPage(IReadOnlyList<InferenceHold> Items, bool HasMore);
public sealed record InferenceHoldSummary(int OpenCount, decimal ReservedUsd, int RecentlySettled, decimal RecentlyReleasedUsd,
    IReadOnlyList<InferenceHold> Sample);
