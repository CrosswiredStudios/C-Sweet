using System.ComponentModel.DataAnnotations;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Contracts.WorkManagement;

public static class WorkOrchestrationActions
{
    public const string Read = WorkManagementCapabilityNames.OrchestrationRead;
    public const string Configure = "work.orchestration.configure";
    public const string Publish = "work.orchestration.publish";
    public const string Preflight = WorkManagementCapabilityNames.OrchestrationPreflight;
    public const string Replan = WorkManagementCapabilityNames.OrchestrationReplanV1;
    public const string Start = WorkManagementCapabilityNames.OrchestrationStart;
    public const string Pause = WorkManagementCapabilityNames.OrchestrationPause;
    public const string Resume = WorkManagementCapabilityNames.OrchestrationResume;
    public const string Cancel = WorkManagementCapabilityNames.OrchestrationCancel;
    public const string Retry = WorkManagementCapabilityNames.OrchestrationRetry;
    public const string ConfigureSoftwareTemplate =
        WorkManagementCapabilityNames.OrchestrationConfigureSoftwareTemplate;
    public const string ConfigureProfile = WorkManagementCapabilityNames.OrchestrationConfigureProfileV1;
    public const string CompleteManual = "work.orchestration.manual.complete";
    public const string DecideApproval = WorkManagementCapabilityNames.OrchestrationDecideApproval;

    public static IReadOnlyList<string> All { get; } =
        [Read, Configure, Publish, ConfigureSoftwareTemplate, ConfigureProfile, Preflight, Start, Replan, Pause, Resume, Cancel, Retry, CompleteManual, DecideApproval];
}

public static class WorkFlowMetricActions
{
    public const string Read = WorkManagementCapabilityNames.FlowMetricsReadV1;
}

public sealed record WorkPolicyPin(Guid ExecutionId, Guid SprintId, Guid PolicyRevisionId, string Status)
{
    public long ExecutionRevision { get; init; }
}

public sealed record RepairRetainedQueueRequest(Guid PinnedRevisionId, Guid PublishedRevisionId, long ExecutionRevision);

public sealed record WorkPolicyStageRule(string StageKey, string StageType, string? PlatformAction,
    IReadOnlyList<string> Outcomes, string? RequiredAgentCapability);

public sealed record WorkPolicyDefinitionCheck(int SchemaVersion, string DefinitionSha256,
    IReadOnlyList<WorkPolicyStageRule> Stages);

public sealed record WorkPolicyAnalysis(IReadOnlyList<WorkOrchestrationValidationError> Errors,
    WorkPolicyDefinitionCheck? Definition)
{
    public bool IsValid => Errors.Count == 0;
}

public sealed record WorkPolicyRevisionCheck(Guid PolicyRevisionId, int? Revision,
    IReadOnlyList<WorkOrchestrationValidationError> Errors)
{
    public WorkPolicyDefinitionCheck? Definition { get; init; }
}

public sealed record WorkPolicyAudit(Guid? PublishedRevisionId, IReadOnlyList<WorkPolicyPin> Pins,
    IReadOnlyList<WorkPolicyRevisionCheck> Revisions, Guid? NextAfterExecutionId);

public sealed record SaveWorkOrchestrationPolicyRequest(
    [property: Required, MaxLength(160)] string Name,
    [property: Required, MaxLength(64)] string InitialStageKey,
    [property: Required, MaxLength(32)] string MergeMode,
    WorkOrchestrationConcurrencyLimits Concurrency,
    IReadOnlyList<WorkOrchestrationStageDefinition> Stages,
    IReadOnlyList<WorkOrchestrationTransitionDefinition> Transitions,
    string IdempotencyKey);

/// <summary>A single assigned agent completes a task with evidence. Starting the sprint authorizes dispatch.</summary>
public static class AssignedTaskPolicy
{
    public static SaveWorkOrchestrationPolicyRequest Create(Guid working, Guid done, string key) =>
        new("Assigned tasks", "execute", WorkMergeModes.ManagerApproval, new(100, 25, 1, 1, 1),
            [
                new("execute", "Assigned task", WorkOrchestrationStageTypes.AgentExecution, working,
                    "Follow the task title and description. Return evidence of completion or report the blocker.",
                    "{}", "{}", 7200, 1, new(2)),
                new("done", "Done", WorkOrchestrationStageTypes.Terminal, done, "", "{}", "{}", 60, 1,
                    new(1), IsSuccessfulTerminal: true)
            ], [new("execute", "completed", "done")], key);
}

public sealed record PublishWorkOrchestrationPolicyRequest(
    Guid RevisionId,
    string IdempotencyKey);

public sealed record CreateSoftwareOrchestrationTemplateRequest(
    Guid ReadyColumnId,
    Guid DevelopmentColumnId,
    Guid DevCompleteColumnId,
    Guid QualityColumnId,
    Guid ReadyToMergeColumnId,
    Guid DoneColumnId,
    string MergeMode,
    int MaximumQualityCycles,
    string IdempotencyKey);

public sealed record WorkOrchestrationPolicyResponse(
    Guid PolicyId,
    Guid BoardId,
    Guid? PublishedRevisionId,
    IReadOnlyList<WorkOrchestrationPolicyRevision> Revisions);

public sealed record WorkOrchestrationControlRequest(
    long ExpectedRevision,
    [property: Required, MaxLength(160)] string IdempotencyKey,
    [property: MaxLength(2048)] string? Reason = null);
