namespace CSweet.Domain.Core;

// The original denied receipt identifies the reviewed request. Claims and reservations commit together.
public sealed class InferenceRequestDecision
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid OriginalReceiptId { get; set; }
    public Guid WorkId { get; set; }
    public int Interruption { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid EmployeeId { get; set; }
    public Guid InstallationId { get; set; }
    public Guid ProviderId { get; set; }
    public string Model { get; set; } = "";
    public string AccountIdentity { get; set; } = "";
    public string? RequestHash { get; set; }
    public string ReviewKey { get; set; } = "";
    public string Mode { get; set; } = "";
    public decimal? MaximumUsd { get; set; }
    public Guid? PriceVersionId { get; set; }
    public Guid? LocalProviderId { get; set; }
    public string? LocalIdentity { get; set; }
    public decimal? BusinessUsd { get; set; }
    public decimal? ProjectUsd { get; set; }
    public string ReviewedTermsJson { get; set; } = "";
    public Guid ApprovedBy { get; set; }
    public DateTimeOffset ApprovedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public Guid? ClaimedByReceiptId { get; set; }
}
