namespace CSweet.Domain.Core;

public sealed class PersonalBankConnection
{
    public Guid OrganizationId { get; set; }
    public Guid OwnerId { get; set; }
    public Guid Revision { get; set; }
    public DateTimeOffset? NextRefresh { get; set; }
    public string ProtectedAccess { get; set; } = "";
    public string ProtectedFeed { get; set; } = "";
}
