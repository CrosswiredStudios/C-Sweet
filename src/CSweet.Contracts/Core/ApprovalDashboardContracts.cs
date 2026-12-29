namespace CSweet.Contracts.Core;

public static class ApprovalDashboardKinds
{
    public const string ResourceChange = "ResourceChange";
    public const string AgentAction = "AgentAction";
    public const string HiringWorkflow = "HiringWorkflow";
    public const string Artifact = "Artifact";
    public const string ArtifactAccess = "ArtifactAccess";
    public const string RepositoryProvisioning = "RepositoryProvisioning";
    public const string Merge = "Merge";
}

public sealed record ApprovalDashboardItemResponse(
    Guid Id,
    string Kind,
    string Title,
    string Summary,
    string Status,
    string RequestedBy,
    string AssignedTo,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DecidedAt,
    string ActionUri,
    bool CanDecide,
    ResourceChangeRequestResponse? ResourceChange = null,
    HiringWorkflowApprovalResponse? HiringWorkflow = null,
    SourceControlApprovalCardResponse? SourceControl = null)
{
    public ManagedAgentActionApprovalResponse? AgentAction { get; init; }
    public ArtifactApprovalCardResponse? Artifact { get; init; }
    public ArtifactAccessRequestResponse? ArtifactAccess { get; init; }
    public string? RequestingTeam { get; init; }
    public Guid? RequesterOrganizationUserId { get; init; }
    public string? ActualDecisionMaker { get; init; }
    public Guid? SourceResourceChangeRequestId { get; init; }
    public bool CanManageStandingPolicy { get; init; }
    public ProjectCreationApprovalResponse? ProjectCreation { get; init; }
    public string? ReviewError { get; init; }
    public string? DecisionComment { get; init; }
    public string? DecisionKind { get; init; }
    public Guid? CreatedProjectId { get; init; }
}

public sealed record ProjectApprovalMilestone(string Name, string Stage, DateTimeOffset? TargetDate,
    IReadOnlyList<string> RequiredEvidence, IReadOnlyList<string> Reviewers);
public sealed record ProjectApprovalDocument(string Name, string Uri, string Revision);
public sealed record ProjectCreationApprovalResponse(string Name, string Outcome, string Rationale,
    string Lead, string? Team, string Stage, decimal? Budget, string? Currency, DateTimeOffset? TargetDate,
    IReadOnlyList<string> SuccessCriteria, IReadOnlyList<string> Supervisors,
    IReadOnlyList<string> StaffingRoles, IReadOnlyList<string> AgentPermissions,
    IReadOnlyList<string> HumanDecisions, decimal? BudgetVariance, int? ScheduleVarianceDays,
    DateTimeOffset? AuthorityExpiresAt, IReadOnlyList<ProjectApprovalMilestone> Milestones,
    IReadOnlyList<ProjectApprovalDocument> Documents, bool CreatesBoard)
{ public Guid? ExistingProjectId { get; init; } }

public sealed record ArtifactApprovalCardResponse(
    Guid ArtifactId,
    Guid? SubmittedRevisionId);

public sealed record ManagedAgentActionApprovalResponse(
    Guid ProposalId,
    string ActionType,
    string ChannelId,
    string PayloadHash,
    long? ExpectedRevision,
    string IdempotencyKey,
    bool AlwaysRequiresApproval,
    string? ResourceId = null,
    string? FiscalSummary = null,
    string? ApprovalRoute = null,
    DateTimeOffset? ExpiresAt = null,
    string? AccountName = null,
    string? ReviewPayloadJson = null);

public sealed record DecideManagedAgentActionRequest(
    Guid ProposalId,
    string Decision,
    string? Comment,
    string PayloadHash,
    long? ExpectedRevision,
    string ActionIdempotencyKey,
    string DecisionIdempotencyKey,
    string? ResourceId = null);

public sealed record ConnectorActionApprovalCardResponse(ManagedAgentActionApprovalResponse Action,
    string Summary, string Status, string ExecutionStatus, bool CanDecide, string? DecisionComment = null)
{
    public bool CanManageStandingPolicy { get; init; }
}

public sealed record SourceControlApprovalCardResponse(
    Guid ApprovalId,
    string ApprovalKind,
    Guid? ProvisioningRequestId,
    Guid? MergeJobId,
    string CodeProjectName,
    string AccountLogin,
    bool PrivateOnly,
    string? TemplateName,
    string? DefaultTeamName,
    int? MaximumProjects,
    string Status,
    long Revision);

public sealed record ApprovalDashboardResponse(
    Guid CurrentOrganizationUserId,
    int PendingCount,
    IReadOnlyList<ApprovalDashboardItemResponse> Items)
{
    public int PendingSpendingCount { get; init; }
    public BusinessInferenceBudget? BusinessBudget { get; init; }
    public IReadOnlyList<ProjectIncidentAttentionResponse> ProjectIncidents { get; init; } = [];
}

public sealed record BusinessInferenceBudget(decimal? LimitUsd);

public sealed record ProjectIncidentAttentionResponse(Guid Id, Guid WorkstreamId, string ProjectName,
    string ReporterName, string Reason, string Facts, string RecommendedAction, string ActionUri, DateTimeOffset DetectedAt)
{
    public bool IsStatusReport { get; init; }
    public string? RecoveryStatus { get; init; }
    public string? DiagnosticDetails { get; init; }
    public int RelatedIncidentCount { get; init; } = 1;
    public Guid? ReporterEmployeeId { get; init; }
    public Guid? ReporterOrganizationUserId { get; init; }
    public string? OwnerReport { get; init; }
    public CSweet.Contracts.Communications.ExecutiveDecisionCardResponse? ResolutionDecision { get; init; }
    public Guid? ReportConversationId { get; init; }
    public bool ReportDeliveryPending { get; init; }
    public string? InvestigateUri { get; init; }
    public string? InvestigateLabel { get; init; }
    public Guid? AffectedWorkItemId { get; init; }
    public Guid? BlockedCoordinationId { get; init; }
    public ProjectIncidentCollaborationResponse? Collaboration { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasPendingDecision => !IsStatusReport && ResolutionDecision?.Status == "Pending" && ReportConversationId.HasValue;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasUserAction => HasPendingDecision || !IsStatusReport && Collaboration?.CanRetry == true && ResolutionDecision is null;

    // These reads can straddle a refresh. Never promote an orphaned incident
    // question to an independent decision when its authorized report disappears.
    public bool MatchesPendingQuestion(CSweet.Contracts.Communications.PendingAgentQuestionResponse question) =>
        HasPendingDecision && question.ConversationId == ReportConversationId &&
        question.Decision is { Status: "Pending", IncidentReportRevision: { } revision } &&
        question.Decision.IncidentId == Id && question.Decision.Id == ResolutionDecision!.Id &&
        revision == ResolutionDecision.IncidentReportRevision;
}

public sealed record ProjectIncidentCollaborationResponse(Guid SessionId, Guid ConversationId, long Revision,
    string Status, bool CanRetry, string InvestigateUri);
