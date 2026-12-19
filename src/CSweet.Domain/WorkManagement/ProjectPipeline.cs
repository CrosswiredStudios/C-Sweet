namespace CSweet.Domain.WorkManagement;

// Each proposal is immutable. Activation changes status and the project's active revision.
public sealed class ProjectPipeline
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid WorkstreamId { get; set; }
    public Guid RepositoryId { get; set; }
    public Guid InstallationId { get; set; }
    public Guid ActorId { get; set; }
    public long Revision { get; set; }
    public string Engine { get; set; } = "Recipe";
    public string Specification { get; set; } = "";
    public string? WebRoot { get; set; }
    public string Status { get; set; } = "Proposed";
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? ApprovedBy { get; set; }
    public Guid? AssessmentId { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }
}

public sealed class PipelineRun
{
    public Guid Id { get; set; }
    public Guid PipelineId { get; set; }
    public Guid RepositoryId { get; set; }
    public Guid WorkstreamId { get; set; }
    public string CommitSha { get; set; } = "";
    public string Trigger { get; set; } = "";
    public Guid TriggerId { get; set; }
    public bool DeployDevelopment { get; set; }
    public string Status { get; set; } = "Queued";
    public Guid? BuildId { get; set; }
    public string? Diagnostic { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public long Revision { get; set; }
    public int Retry { get; set; }
    public int Failures { get; set; }
}

// Web payloads are bounded and stored separately from status reads.
public sealed class PipelineSite
{
    public Guid BuildId { get; set; }
    public string Sha256 { get; set; } = "";
    public byte[] Content { get; set; } = [];
}

public sealed class ProjectEnvironments
{
    public Guid WorkstreamId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid? AssessmentPlanId { get; set; }
    public Guid? AssessmentRepositoryId { get; set; }
    public Guid? AssessmentInstallationId { get; set; }
    public Guid? AssessmentWorkId { get; set; }
    public Guid? AssessmentId { get; set; }
    public string? AssessmentFingerprint { get; set; }
    public string? ReadinessStatus { get; set; }
    public string? ReadinessAction { get; set; }
    public Guid? ResolverId { get; set; }
    public Guid? DevelopmentRunId { get; set; }
    public long DevelopmentGeneration { get; set; }
    public Guid? QualityRunId { get; set; }
    public long QualityGeneration { get; set; }
    public Guid? ReservationId { get; set; }
    public long Revision { get; set; }
}

public sealed class QualityReservation
{
    public Guid Id { get; set; }
    public Guid WorkstreamId { get; set; }
    public Guid StageId { get; set; }
    public Guid InstallationId { get; set; }
    public Guid RunId { get; set; }
    public string Digest { get; set; } = "";
    public string Status { get; set; } = "Queued";
    public DateTimeOffset CreatedAt { get; set; }
    public long Generation { get; set; }
    public Guid? TransferAttempt { get; set; }
    public int Transferred { get; set; }
    public Guid? DownloadedByAttempt { get; set; }
}
