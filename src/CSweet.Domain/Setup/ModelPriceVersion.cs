namespace CSweet.Domain.Setup;

public sealed class ModelPriceVersion
{
    public Guid Id { get; set; }
    public required string Provider { get; set; }
    public required string Model { get; set; }
    public DateTimeOffset ObservedAt { get; set; }
    // A null tariff marks removal from the source.
    public string? TariffJson { get; set; }
}

public sealed class ModelPriceRefresh
{
    public required string Provider { get; set; }
    public DateTimeOffset CheckedAt { get; set; }
}
