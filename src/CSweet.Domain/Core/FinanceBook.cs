namespace CSweet.Domain.Core;

// A book survives feed replacement. The member key is empty for the company book.
public sealed class FinanceBook
{
    public Guid OrganizationId { get; set; }
    public Guid MemberKey { get; set; }
    public string Currency { get; set; } = "";
    public Guid Revision { get; set; }
    public byte[] Payload { get; set; } = [];
}
