using System.Text.Json;

namespace CSweet.Contracts.Core;

public sealed record ProjectPortfolioResponse(
    DateTimeOffset GeneratedAt,
    int Total,
    int Active,
    IReadOnlyList<ProjectPortfolioItem> Projects);

public sealed record ProjectPortfolioItem(
    Guid Id,
    string Name,
    string Outcome,
    string Status,
    string LifecycleStage,
    string? ProfileKey,
    int? ProfileVersion,
    Guid? AccountableManagerOrganizationUserId,
    DateTimeOffset? TargetDate,
    decimal? BudgetAmount,
    string? BudgetCurrency,
    long Revision,
    DateTimeOffset UpdatedAt,
    int ActiveTeams,
    int Boards,
    int OpenItems,
    int PendingGates,
    int OpenDecisions,
    string? LatestBuildStatus)
{
    public string? AccountableManagerName { get; init; }
    public int BlockedItems { get; init; }
    public ProjectBoardActivity? Blocker { get; init; }
    public bool ReleaseReady { get; init; }
    public DateTimeOffset? VerifiedDeliveryAt { get; init; }
    public bool DeliveryNeedsReview { get; init; }
    public Guid? IconArtifactId { get; init; }
    public bool CanChangeIcon { get; init; }
    public bool HasGenAiProvider { get; init; }
    public ProjectUsage? Usage { get; init; }
    public IReadOnlyList<ProjectMember> Members { get; init; } = [];
    public IReadOnlyList<ProjectSprint> Sprints { get; init; } = [];
    public ProjectSprintTransition? BetweenSprints { get; init; }
    public ProjectSoftwareReview? SoftwareReview { get; init; }
    public bool HasRestrictedBoards { get; init; }
    public ProjectPlayableBuild? LatestBuild { get; init; }
    public Guid? LatestDocumentId { get; init; }
    public string? LatestDocumentTitle { get; init; }
    public DashboardReport<ProjectLeadUpdate>? LatestLeadUpdate { get; init; }
    public ProjectStatusChat? StatusChat { get; init; }
}

public sealed record ProjectStatusChat(Guid? ChatId, Guid? MessageId, bool Pending, bool Failed, DateTimeOffset? NextRequestAt);
public sealed record RequestProjectStatus(Guid RequestId, Guid ManagerId);

public sealed record ProjectMember(Guid Id, string Name, string? Role)
{
    public IReadOnlyList<Guid> TeamIds { get; init; } = [];
}
public sealed record ProjectSprintTransition(ProjectCompletedSprint? Last, ProjectPlannedSprint? Next,
    ProjectBoardActivity? Activity);
public sealed record ProjectCompletedSprint(Guid Id, Guid BoardId, string Name, DateTimeOffset? CompletedAt);
public sealed record ProjectPlannedSprint(Guid Id, Guid BoardId, string Name, int TicketCount);
public sealed record ProjectBoardActivity(Guid Id, Guid BoardId, string Title, string Status, string? Assignee,
    string? Reason, DateTimeOffset UpdatedAt)
{
    public string? Identifier { get; init; }
    public WorkManagement.WorkCorrectionProgress? Correction { get; init; }
}
public sealed record ProjectSoftwareReview(int Pending, string? Requester, bool ComputeBlocked);
public sealed record ProjectUsage(long Calls, long Input, long Output, long MissingTokens,
    long MissingPrices, decimal LowUsd, decimal HighUsd)
{
    public long Tokens => Input + Output;
}
public sealed record ProjectSprint(Guid Id, Guid BoardId, string Name, string Status, string Goal,
    IReadOnlyList<ProjectTicket> Tickets, WorkManagement.WorkSprintForecastResponse? Forecast, ProjectUsage? Usage);
public sealed record ProjectTicket(Guid Id, string? Identifier, string Title, string Description, string Status,
    string? Assignee, decimal? Points, string? BlockReason, ProjectUsage? Usage)
{
    public ProjectTicketColumn? Column { get; init; }
    public WorkManagement.WorkTicketHold Hold { get; init; }
}
public sealed record ProjectTicketColumn(Guid Id, string Name, string Category);

public sealed record ProjectHealthSummary(
    int OpenItems,
    int BlockedItems,
    int PendingGates,
    int OpenDecisions,
    int DocumentsInReview,
    int FailedBuilds,
    int BlockingValidations,
    bool ReleaseReady);

/// <summary>
/// A typed, domain-neutral resource shown in a project inspection panel. Metadata stays resource-
/// specific, while identity, provenance, status, revision, attribution, and deep-link fields are
/// stable across profiles.
/// </summary>
public sealed record ProjectInspectionResource(
    Guid Id,
    string ResourceType,
    string? TypeKey,
    string Title,
    string Status,
    long? Revision,
    string? Sha256,
    Guid? ActorOrganizationUserId,
    Guid? ProviderInstallationId,
    string? ProviderPackageId,
    string? ProviderPackageVersion,
    DateTimeOffset? OccurredAt,
    string DeepLink,
    JsonElement Metadata)
{
    public bool CanDecide { get; init; }
    public bool CanReadWorkItem { get; init; }
    public string? DiscussionHref { get; init; }
}

public sealed record ProjectAuditEntry(
    Guid Id,
    long Sequence,
    DateTimeOffset OccurredAt,
    string EventType,
    string Category,
    string Outcome,
    string? EntityType,
    Guid? EntityId,
    string Summary,
    string ActorKind,
    Guid? ActorOrganizationUserId,
    string? ActorDisplayName,
    string? ActorAgentId,
    Guid? ActorInstallationId,
    string? CorrelationId,
    Guid? TraceId,
    Guid? ParentEventId,
    string RecordHash);

public sealed record ProjectPlayableBuild(Guid BuildId, string Revision, DateTimeOffset BuiltAt,
    string Kind, string QaStatus, string? Url = null, string? FileName = null);

public sealed record ProjectInspectionResponse(
    ProjectInspectionResource Project,
    ProjectHealthSummary Health,
    IReadOnlyList<ProjectInspectionResource> Teams,
    IReadOnlyList<ProjectInspectionResource> Work,
    IReadOnlyList<ProjectInspectionResource> Documents,
    IReadOnlyList<ProjectInspectionResource> Communications,
    IReadOnlyList<ProjectInspectionResource> Governance,
    IReadOnlyList<ProjectInspectionResource> Evidence,
    IReadOnlyList<ProjectAuditEntry> Audit,
    DateTimeOffset GeneratedAt)
{
    public IReadOnlyDictionary<Guid, string> ActorNames { get; init; } = new Dictionary<Guid, string>();
    public bool CanRename { get; init; }
    public ProjectBoardActivity? Blocker { get; init; }
    public bool HasPlayableBuild { get; init; }
    public ProjectPlayableBuild? LatestBuild { get; init; }
    public string? ImportedProjectReviewUri { get; init; }
    public CSweet.Contracts.PersonalAssistant.ImportedProjectResponse? ImportedProject { get; init; }
}
