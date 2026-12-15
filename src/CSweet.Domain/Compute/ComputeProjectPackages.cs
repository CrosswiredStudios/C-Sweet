namespace CSweet.Domain.Compute;

// Only the organization owner may add exact public registry pins to this project.
public sealed class ComputeProjectPackages
{
    [System.ComponentModel.DataAnnotations.Key]
    public Guid WorkstreamId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ApprovedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string PinsJson { get; set; } = "[]";
    [System.ComponentModel.DataAnnotations.ConcurrencyCheck]
    public long Revision { get; set; }
}
