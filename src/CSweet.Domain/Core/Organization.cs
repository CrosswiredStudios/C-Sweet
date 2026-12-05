namespace CSweet.Domain.Core;

public sealed class Organization
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset? InferenceBudgetEndsAt { get; set; }
    public decimal InferenceBudgetUsd { get; set; }
    public decimal? MonthlyLimitPerNewAgentUsd { get; set; }
    public long InferenceBudgetRevision { get; set; }
    public bool InferenceBudgetMonthly { get; set; }
    public int? InferenceWarningPercent { get; set; }
    public string? Industry { get; set; }
    public string? Mission { get; set; }
    public string? Stage { get; set; }
    public string? PrimaryGoal { get; set; }
    public string? ConstraintsJson { get; set; }
    public OrganizationStatus Status { get; set; } = OrganizationStatus.Draft;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
