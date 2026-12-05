namespace CSweet.Domain.Core;

public sealed class ProviderInferenceLimit
{
    public Guid OrganizationId { get; set; }
    public Guid ProviderId { get; set; }
    public decimal? MonthlyUsd { get; set; }
    public long Revision { get; set; }
}

// One row per physical provider attempt, including retries with uncertain outcomes.
public sealed class InferenceSpend
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid? EmployeeId { get; set; }
    public Guid? OneTimeDecisionId { get; set; }
    public Guid RunLogId { get; set; }
    public int Attempt { get; set; }
    public Guid PriceVersionId { get; set; }
    public decimal MaximumUsd { get; set; }
    public decimal? SettledUsd { get; set; }
    public bool ContractMatchesTariff { get; set; }
    public DateTimeOffset ReservedAt { get; set; }
    public DateTimeOffset? SettledAt { get; set; }
    public string? SettlementSource { get; set; }
    public long? SettlementInputTokens { get; set; }
    public long? SettlementOutputTokens { get; set; }
    public int? SettlementCachedTokens { get; set; }
    public int? SettlementReasoningTokens { get; set; }
}

// Evidence from an authenticated billing adapter. A supplier receipt belongs to one physical attempt.
public sealed class InferenceSupplierReceipt
{
    public Guid Id { get; set; } // InferenceSpend.Id
    public Guid OrganizationId { get; set; }
    public Guid ProviderProfileId { get; set; }
    public string SupplierReference { get; set; } = "";
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public int? CachedTokens { get; set; }
    public int? ReasoningTokens { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public decimal? ExactUsd { get; set; }
}

public sealed class InferenceChargeCorrection
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid SpendId { get; set; }
    public decimal? PreviousSettledUsd { get; set; }
    public decimal ChargeUsd { get; set; }
    public string Evidence { get; set; } = "";
    public Guid ProposedBy { get; set; }
    public DateTimeOffset ProposedAt { get; set; }
    public ProposalStatus Status { get; set; }
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}

// Each CEO instruction is immutable. A local route receipt points to the exact instruction used.
public sealed class InferenceFallbackPreference
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid? EmployeeId { get; set; }
    public long Revision { get; set; }
    public string Mode { get; set; } = "Ask";
    public Guid? ProviderId { get; set; }
    public string? ProviderFingerprint { get; set; }
    public bool NotifyOnSwitch { get; set; }
    public Guid ApprovedBy { get; set; }
    public DateTimeOffset ApprovedAt { get; set; }
}

public sealed class InferenceBudgetProposal
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid? EmployeeId { get; set; }
    public bool? Monthly { get; set; }
    public int? WarningPercent { get; set; }
    public decimal PreviousUsd { get; set; }
    public decimal ProposedUsd { get; set; }
    public long ExpectedRevision { get; set; }
    public string Reason { get; set; } = "";
    public Guid ProposedBy { get; set; }
    public DateTimeOffset ProposedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public ProposalStatus Status { get; set; }
}
