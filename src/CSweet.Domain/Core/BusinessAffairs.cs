namespace CSweet.Domain.Core;

// The organization owns the record independently of the current officer or installation.
public sealed class AffairsRegister
{
    public Guid OrganizationId { get; set; }
    public long Revision { get; set; }
    public string ProtectedData { get; set; } = "";
}

public sealed class AffairsOriginal
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public byte[] ProtectedContent { get; set; } = [];
}

public sealed class AffairsAccess
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ActorId { get; set; }
    public Guid? SubjectId { get; set; }
    public string Action { get; set; } = "";
    public DateTimeOffset At { get; set; }
}
