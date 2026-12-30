namespace CSweet.Domain.WorkManagement;

/// <summary>Immutable scope snapshots, revision headers and per-requirement link changes.</summary>
public sealed class WorkOutcomeRecord
{
    public Guid OrganizationId { get; set; }
    public Guid WorkstreamId { get; set; }
    public string Key { get; set; } = "";
    public long Revision { get; set; }
    public long ApprovedRevision { get; set; }
    public Guid? ActorId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string DataJson { get; set; } = "";
}
