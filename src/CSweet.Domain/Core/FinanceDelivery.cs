namespace CSweet.Domain.Core;

// Only routing metadata lives outside the protected book. A reminder targets a
// membership. A review targets a verified application user outside that scope.
public sealed class FinanceDelivery
{
    public Guid OrganizationId { get; set; }
    public Guid MemberKey { get; set; }
    public string Currency { get; set; } = "";
    public Guid Recipient { get; set; }
    public Guid Source { get; set; }
    public bool External { get; set; }
    public DateOnly Due { get; set; }
    public bool Ready { get; set; }
}
