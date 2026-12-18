namespace CSweet.Domain.WorkManagement;

public sealed class ProjectSoftwarePolicy
{
    public Guid WorkstreamId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid? InstallationId { get; set; }
    public bool Tools { get; set; }
    public bool Libraries { get; set; }
    public bool OwnRequests { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public long Revision { get; set; }
}

public sealed class ProjectSoftware
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid WorkstreamId { get; set; }
    public Guid Requester { get; set; }
    public Guid? OperationId { get; set; }
    public string Identity { get; set; } = "";
    public string ItemJson { get; set; } = "";
    public string State { get; set; } = "Pending";
    public Guid? Reviewer { get; set; }
    public Guid? DecidedBy { get; set; }
    public string? Reason { get; set; }
    public long PolicyRevision { get; set; }
    public long Revision { get; set; } = 1;
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class SoftwareAudit
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid WorkstreamId { get; set; }
    public Guid ActorId { get; set; }
    public Guid SubjectId { get; set; }
    public long Revision { get; set; }
    public string Snapshot { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

public sealed class ProjectBuildAttempt
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public int Retry { get; set; }
    public string SourceDigest { get; set; } = "";
    public string Declaration { get; set; } = "";
    public string Status { get; set; } = "Prepared";
    public string Receipts { get; set; } = "[]";
    public string? Diagnostic { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public long Revision { get; set; }
}
