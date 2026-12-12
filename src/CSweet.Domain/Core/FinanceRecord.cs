namespace CSweet.Domain.Core;

// A record belongs to exactly one underlying connection. Its key binds the
// scope and source posting. Bank refreshes never overwrite human decisions.
public sealed class FinanceRecord
{
    public string Id { get; set; } = "";
    public Guid OrganizationId { get; set; }
    public Guid? BusinessId { get; set; }
    public Guid? OwnerId { get; set; }
    public string ProtectedReview { get; set; } = "";
    public byte[]? ProtectedReceipt { get; set; }
}
