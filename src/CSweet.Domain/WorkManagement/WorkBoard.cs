using CSweet.Domain.Core;
using CSweet.Domain.Security;

namespace CSweet.Domain.WorkManagement;

public enum WorkBoardColumnCategory
{
    ToDo,
    InProgress,
    Blocked,
    Done,
    Cancelled,
    Testing
}

public enum WorkBoardKind
{
    Standard,
    Personal
}

public enum WorkBoardWipPolicy
{
    Disabled,
    Warning,
    HardLimit
}

public enum WorkSprintStatus
{
    Planned,
    Active,
    Paused,
    Completed,
    Cancelled,
    AwaitingAcceptance
}

public sealed class WorkBoard
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid? TeamId { get; set; }
    public Guid? WorkstreamId { get; set; }
    public Guid? ManagerOrganizationUserId { get; set; }
    public Guid? OwnerOrganizationUserId { get; set; }
    public WorkBoardKind Kind { get; set; } = WorkBoardKind.Standard;
    public string ProfileKey { get; set; } = "general-work.v1";
    public string Key { get; set; } = string.Empty;
    public long NextItemSequence { get; set; } = 1;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
    public long Revision { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }

    public ICollection<WorkBoardColumn> Columns { get; set; } = [];
    public ICollection<WorkSprint> Sprints { get; set; } = [];
    public ICollection<WorkOrchestrationPolicy> OrchestrationPolicies { get; set; } = [];
}

public sealed class WorkBoardColumn
{
    public Guid Id { get; set; }
    public Guid BoardId { get; set; }
    public string Name { get; set; } = string.Empty;
    public WorkBoardColumnCategory Category { get; set; }
    public int Position { get; set; }
    public WorkBoardWipPolicy WipPolicy { get; set; }
    public int? WipLimit { get; set; }

    public WorkBoard? Board { get; set; }
}

public sealed class WorkBoardUserPreference
{
    public Guid Id { get; set; }
    public Guid BoardId { get; set; }
    public Guid OrganizationUserId { get; set; }
    public bool IsFavorite { get; set; }
    public DateTimeOffset? LastVisitedAt { get; set; }

    public WorkBoard? Board { get; set; }
}

public sealed class WorkSprint
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid BoardId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Goal { get; set; } = string.Empty;
    public WorkSprintStatus Status { get; set; } = WorkSprintStatus.Planned;
    public DateTimeOffset? StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public decimal? CapacityPoints { get; set; }
    public int? Sequence { get; set; }
    public long Revision { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public WorkBoard? Board { get; set; }
}

public sealed class WorkItemDependency
{
    public Guid WorkItemId { get; set; }
    public Guid DependsOnWorkItemId { get; set; }
    public WorkTask? WorkItem { get; set; }
    public WorkTask? DependsOnWorkItem { get; set; }
}

public sealed class WorkQualityRun
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid BoardId { get; set; }
    public Guid WorkItemId { get; set; }
    public Guid QualityInstallationId { get; set; }
    public long AssignmentRevision { get; set; }
    public int QualityCycle { get; set; }
    public string SourceCommitSha { get; set; } = string.Empty;
    public string Verdict { get; set; } = string.Empty;
    public string ResultJson { get; set; } = "{}";
    public string IdempotencyKey { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class WorkSprintSnapshot
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid BoardId { get; set; }
    public Guid SprintId { get; set; }
    public string SprintName { get; set; } = string.Empty;
    public string Goal { get; set; } = string.Empty;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset CompletedAt { get; set; }
    public decimal? CapacityPoints { get; set; }
    public int CommittedItemCount { get; set; }
    public int CompletedItemCount { get; set; }
    public decimal CommittedPoints { get; set; }
    public decimal CompletedPoints { get; set; }
    public string ScopeJson { get; set; } = "[]";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class WorkSprintMetricPoint
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid BoardId { get; set; }
    public Guid SprintId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public int ScopeItemCount { get; set; }
    public int CompletedItemCount { get; set; }
    public decimal ScopePoints { get; set; }
    public decimal CompletedPoints { get; set; }
    public decimal RemainingPoints { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

public sealed class WorkSprintMutationReceipt
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public GrantSubjectKind ActorKind { get; set; }
    public Guid ActorSubjectId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public Guid ResourceId { get; set; }
    public string ResultJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class WorkItemMutationReceipt
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid AgentInstallationId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public Guid ResourceId { get; set; }
    public string ResultJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class WorkItemComment
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid WorkItemId { get; set; }
    public GrantSubjectKind AuthorKind { get; set; }
    public Guid AuthorSubjectId { get; set; }
    public string AuthorDisplayName { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string? Kind { get; set; }
    // Presentation only. The recorded failure and recovery decision remain in Body.
    public string? FailureExplanationRequest { get; set; }
    public string? FailureExplanation { get; set; }
    public Guid? CoordinationSessionId { get; set; }
    public string? CausationId { get; set; }
    public string? ArtifactDigest { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public long Revision { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? EditedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class WorkItemActivity
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid BoardId { get; set; }
    public Guid WorkItemId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public GrantSubjectKind ActorKind { get; set; }
    public Guid ActorSubjectId { get; set; }
    public string ActorDisplayName { get; set; } = string.Empty;
    public Guid? AuthorizingGrantId { get; set; }
    public long? AuthorizingGrantRevision { get; set; }
    public string? IdempotencyKey { get; set; }
    public string DataJson { get; set; } = "{}";
    public DateTimeOffset OccurredAt { get; set; }
}

public sealed class WorkItemApproval
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid BoardId { get; set; }
    public Guid WorkItemId { get; set; }
    public string PolicyKey { get; set; } = string.Empty;
    public string Status { get; set; } = "Pending";
    public long PlanningRevision { get; set; }
    public Guid? ApproverEmployeeId { get; set; }
    public Guid? ApproverInstallationId { get; set; }
    public string RequiredRoleCategory { get; set; } = string.Empty;
    public string? ArtifactDigest { get; set; }
    public Guid? CoordinationSessionId { get; set; }
    public string? Rationale { get; set; }
    public string? ManagerWaiverSource { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public WorkTask? WorkItem { get; set; }
}
