namespace CSweet.Domain.Core;

public sealed class BankConnection
{
    public Guid OrganizationId { get; set; }
    public Guid Revision { get; set; }
    public DateTimeOffset? NextAttempt { get; set; }
    public string ProtectedAccess { get; set; } = "";
    public string ProtectedFeed { get; set; } = "";
}
