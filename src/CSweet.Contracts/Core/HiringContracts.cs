using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using CSweet.Contracts.Plugins;

namespace CSweet.Contracts.Core;

public static class HiringCapabilities
{
    public const string ListRecommendations = "platform.hiring-recommendation.list.v1";
    public const string UpsertRecommendation = "platform.hiring-recommendation.upsert.v1";
    public const string ResolveRecommendation = "platform.hiring-recommendation.resolve.v1";
    public const string WithdrawRecommendation = "platform.hiring-recommendation.withdraw.v1";
    public const string StageWorkflow = "platform.hiring-workflow.stage.v1";
}

public static class HiringEvents
{
    public const string EmployeeHired = "com.csweet.employee.hired.v1";
    public const string RecommendationFulfilled = "com.csweet.hiring-recommendation.fulfilled.v1";
}

public static class WorkforceEvents
{
    public const string Changed = "com.csweet.workforce.changed.v1";
}

public sealed record HiringCandidateResponse(
    string CandidateReference,
    string Source,
    string DisplayName,
    string ResourceType,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> Credentials,
    decimal FitScore,
    decimal? Price,
    string? Currency,
    string Trust,
    bool Available,
    string InstallationState,
    IReadOnlyList<string> RequiredGrants,
    string Rationale);

public sealed record HiringRecommendationResponse(
    Guid Id,
    Guid? WorkstreamId,
    string Title,
    string Objective,
    string Status,
    string? RecommendedCandidateReference,
    IReadOnlyList<HiringCandidateResponse> Candidates,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public long? CorrectionSourceRevision { get; init; }
    public Guid? CorrectionSourceRequestId { get; init; }
    public int Priority { get; init; } = 50;
    public string HiringUrl { get; init; } = string.Empty;
    public string? SelectedCatalogAgentJson { get; init; }
    public string? SelectionRationale { get; init; }
    public bool NoSuitableAgentFound { get; init; }
    public bool AutomaticHiringEnabled { get; init; }
    public string? AutomaticHiringBlockReason { get; init; }
    public string? AutomaticHiringStatus { get; init; }
    public string? AutomaticHiringErrorCode { get; init; }
    public DateTimeOffset? AutomaticHiringRetryAt { get; init; }
    public bool ManualSelectionRequested { get; init; }
    public string? SuggestedBy { get; init; }
    public string? RoleKey { get; init; }
    public int Headcount { get; init; } = 1;
    public Guid? SourceResourceChangeRequestId { get; init; }
    public Guid? TeamId { get; init; }
    public int FulfilledHeadcount { get; init; }
    public int RemainingHeadcount { get; init; }
    public string? RequestingEmployee { get; init; }
    public string? RequestingTeam { get; init; }
    public string? AssignedApprover { get; init; }
    public string? ActualDecisionMaker { get; init; }
}

public sealed record HiringBacklogResponse(IReadOnlyList<HiringRecommendationResponse> Recommendations)
{
    public IReadOnlyList<StaffingCorrectionResponse> PendingCorrections { get; init; } = [];
    public IReadOnlyList<StaffingMatch> StaffingMatches { get; init; } = [];
}

public sealed record StaffingMatch(Guid RequestId, Guid RoleId, string RoleKey, string Title,
    Guid RequesterId, string Requester, Guid TeamId, string Team, long TeamRevision,
    Guid? ProjectId, string? Project, Guid EmployeeId, string Employee, Guid InstallationId);

public sealed record DecideStaffingMatch(Guid RequestId, Guid RoleId, Guid TeamId, long TeamRevision,
    Guid? ProjectId, Guid EmployeeId, Guid InstallationId, bool Approve);

public sealed record UpsertHiringRecommendationRequest(
    [property: Required] string Title,
    [property: Required] string Objective,
    Guid? WorkstreamId,
    [property: MaxLength(3)] IReadOnlyList<string>? CandidateReferences,
    string? RecommendedCandidateReference,
    [property: Required, MaxLength(160)] string IdempotencyKey)
{
    public bool AssignAsProjectManager { get; init; }
    [Range(1, 100)]
    public int Priority { get; init; } = 50;
    [MaxLength(160)]
    public string? RoleKey { get; init; }
    [Range(1, 100)]
    public int Headcount { get; init; } = 1;
    public Guid? SourceResourceChangeRequestId { get; init; }
    public Guid? TeamId { get; init; }
}

public sealed record ResolveHiringRecommendationRequest(
    Guid RecommendationId,
    Guid ResultOrganizationUserId,
    [property: Required, MaxLength(160)] string IdempotencyKey);

public sealed record WithdrawHiringRecommendationRequest(
    Guid RecommendationId,
    [property: Required] string Reason,
    [property: Required, MaxLength(160)] string IdempotencyKey);

public sealed record EmployeeHiredEvent(
    Guid OrganizationId,
    Guid OrganizationUserId,
    string EmployeeType,
    Guid? RoleId,
    string? RoleTitle,
    Guid? AgentInstallationId,
    Guid? WorkerId,
    Guid? ReportsToOrganizationUserId,
    Guid? HiringOrganizationUserId,
    string Source,
    DateTimeOffset OccurredAt);

public sealed record WorkforceChangedEvent(
    Guid OrganizationId,
    Guid OrganizationUserId,
    string ChangeKind,
    IReadOnlyList<Guid> AffectedTeamIds,
    Guid? PreviousManagerOrganizationUserId,
    Guid? CurrentManagerOrganizationUserId,
    DateTimeOffset OccurredAt);

public sealed record HiringRecommendationFulfilledEvent(
    Guid OrganizationId,
    Guid RecommendationId,
    Guid? SourceResourceChangeRequestId,
    Guid RequestingInstallationId,
    string? RoleKey,
    string RoleTitle,
    Guid? TeamId,
    Guid? WorkstreamId,
    int RequestedHeadcount,
    int FulfilledHeadcount,
    IReadOnlyList<Guid> ResultOrganizationUserIds,
    DateTimeOffset OccurredAt);

public sealed record StageHiringWorkflowRequest(
    Guid RecommendationId,
    [property: Required] string CandidateReference,
    [property: Required, MaxLength(160)] string RoleTitle,
    Guid? ReportsToOrganizationUserId,
    IReadOnlyList<string>? RequiredGrants,
    [property: Required, MaxLength(160)] string IdempotencyKey)
{
    public Guid? ConversationId { get; init; }
    public Guid? ChatTurnId { get; init; }
}

public sealed record HiringWorkflowResponse(
    Guid Id,
    Guid RecommendationId,
    string CandidateReference,
    string RoleTitle,
    string Status,
    string Message,
    DateTimeOffset CreatedAt,
    Guid? ResultOrganizationUserId = null)
{
    public Guid? ResultAgentInstallationId { get; init; }
    public bool ResultAgentRequiresSetup { get; init; }
}

public sealed record ConfirmHiringWorkflowRequest(
    [property: Required, MaxLength(160)] string IdempotencyKey)
{
    public IReadOnlyDictionary<string, JsonElement> ConfigurationSettings { get; init; } =
        new Dictionary<string, JsonElement>(StringComparer.Ordinal);
}

public static class AgentHireOperationStatuses
{
    public const string Starting = "Starting";
    public const string Queued = "Queued";
    public const string Building = "Building";
    public const string CompletingHire = "CompletingHire";
    public const string Succeeded = "Succeeded";
    public const string NeedsSetup = "NeedsSetup";
    public const string Failed = "Failed";
    public const string AwaitingConfirmation = "AwaitingConfirmation";
    public const string Cancelled = "Cancelled";

    public static bool IsActive(string status) => status is Starting or Queued or Building or CompletingHire;
    public static bool IsTerminal(string status) => status is Succeeded or NeedsSetup or Failed or Cancelled;
}

public sealed record AgentHireOperationResponse(
    Guid Id,
    Guid WorkflowId,
    Guid OrganizationId,
    Guid? AgentDefinitionId,
    string AgentName,
    string EmployeeDisplayName,
    string Status,
    string Phase,
    string Detail,
    int CompletedBuildSteps,
    int TotalBuildSteps,
    Guid? ResultOrganizationUserId,
    Guid? ResultAgentInstallationId,
    bool RequiresSetup,
    string? ActionUri,
    string? Error,
    DateTimeOffset UpdatedAt)
{
    public Guid? RecommendationId { get; init; }
}

public static class HiringWorkflowDecisionKinds
{
    public const string Approve = "Approve";
    public const string Reject = "Reject";
}

public sealed record DecideHiringWorkflowRequest(
    [property: Required, MaxLength(16)] string Decision,
    string? Comment,
    [property: Required, MaxLength(160)] string IdempotencyKey)
{
    public IReadOnlyDictionary<string, JsonElement> ConfigurationSettings { get; init; } =
        new Dictionary<string, JsonElement>(StringComparer.Ordinal);
}

public sealed record HiringWorkflowApprovalResponse(
    Guid Id,
    string RoleTitle,
    string CandidateReference,
    string CandidateName,
    string CandidateSource,
    string EmployeeDisplayName,
    Guid? ReportsToOrganizationUserId,
    string? ReportsToDisplayName,
    string Status,
    string InstallationConsequence,
    IReadOnlyList<string> RequestedCapabilities,
    IReadOnlyList<string> Subscriptions,
    IReadOnlyList<string> NetworkAccess,
    IReadOnlyList<PluginConfigurationField> ConfigurationFields,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SubmittedAt,
    DateTimeOffset? DecidedAt,
    string? DecisionComment)
{
    public Guid? TeamId { get; init; }
}

public sealed record HiringDashboardResponse(
    IReadOnlyList<HiringRecommendationResponse> Recommendations,
    IReadOnlyList<HiringWorkflowResponse> Workflows)
{
    public IReadOnlyList<ResourceChangeRequestResponse> ResourceChanges { get; init; } = [];
    public Guid? CurrentOrganizationUserId { get; init; }
}

public sealed record PreviewMarketplaceHireRequest(
    [property: Required, MaxLength(512)] string AgentReference,
    [property: Required, MaxLength(160)] string RoleTitle,
    [property: Required, MaxLength(160)] string EmployeeDisplayName,
    Guid? ReportsToOrganizationUserId,
    [property: Required, MaxLength(160)] string IdempotencyKey)
{
    public Guid? RecommendationId { get; init; }
    public Guid? TeamId { get; init; }
    public Guid? SupersedesWorkflowId { get; init; }
}

public sealed record MarketplaceHirePreviewResponse(
    Guid WorkflowId,
    string AgentReference,
    string AgentName,
    string EmployeeDisplayName,
    string RoleTitle,
    Guid? ReportsToOrganizationUserId,
    string Source,
    string Trust,
    decimal? Price,
    string? Currency,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> RequestedCapabilities,
    IReadOnlyList<string> Subscriptions,
    IReadOnlyList<string> NetworkAccess,
    string InstallationConsequence,
    string Status)
{
    public IReadOnlyList<PluginConfigurationField> ConfigurationFields { get; init; } = [];
    public Guid? TeamId { get; init; }
}
