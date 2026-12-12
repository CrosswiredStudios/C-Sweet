namespace CSweet.Contracts.Llm;

public sealed record ModelDescriptor(
    string Id,
    string? OwnedBy)
{
    public ReasoningCapability? Reasoning { get; init; }
    public ModelListPrice? ListPrice { get; init; }
    public string? PriceStatus { get; init; }
    public string? Biller { get; init; }
    public string? FundingStatus { get; init; }
    public decimal? MaximumChargeUsd { get; init; }
    public DateTimeOffset? TermsExpireAt { get; init; }
    public DateTimeOffset? RateObservedAt { get; init; }
    public IReadOnlyList<string> LocalAlternatives { get; init; } = [];
}

public sealed record ModelListPrice(decimal InputUsdPerMillion, decimal OutputUsdPerMillion,
    decimal? CachedInputUsdPerMillion, bool Conditional, DateTimeOffset LastCheckedAt);
