using CSweet.Contracts.WorkManagement;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Application.WorkManagement;

public interface IWorkOrchestrationService
{
    Task<Guid> CreateLinkedDefectAsync(Guid organizationId, Guid boardId, Guid itemId,
        Guid applicationUserId, CreateLinkedDefectRequest request, CancellationToken cancellationToken = default);

    Task<IntegratedCandidateResponse> GetIntegratedCandidateAsync(Guid organizationId, Guid boardId,
        Guid itemId, Guid applicationUserId, CancellationToken cancellationToken = default);

    Task ResubmitIntegratedCandidateAsync(Guid organizationId, Guid boardId, Guid itemId,
        Guid applicationUserId, ResubmitIntegratedCandidateRequest request, CancellationToken cancellationToken = default);

    Task<WorkOrchestrationPolicyResponse?> GetPolicyAsync(
        Guid organizationId, Guid boardId, Guid applicationUserId,
        CancellationToken cancellationToken = default);

    Task<WorkPolicyAnalysis> PreviewPolicyAsync(
        Guid organizationId, Guid boardId, Guid applicationUserId, SaveWorkOrchestrationPolicyRequest request,
        CancellationToken cancellationToken = default);

    Task<Guid> RepairRetainedQueueAsync(Guid organizationId, Guid boardId, Guid executionId, Guid applicationUserId,
        RepairRetainedQueueRequest request, CancellationToken cancellationToken = default);

    Task<WorkPolicyAudit> AuditPolicyAsync(
        Guid organizationId, Guid boardId, Guid applicationUserId, Guid? afterExecutionId = null,
        CancellationToken cancellationToken = default);

    Task<WorkOrchestrationPolicyRevision> SavePolicyRevisionAsync(
        Guid organizationId, Guid boardId, Guid applicationUserId,
        SaveWorkOrchestrationPolicyRequest request,
        CancellationToken cancellationToken = default);

    Task<WorkOrchestrationPolicyRevision> PublishPolicyRevisionAsync(
        Guid organizationId, Guid boardId, Guid applicationUserId,
        PublishWorkOrchestrationPolicyRequest request,
        CancellationToken cancellationToken = default);

    Task<WorkSprintPreflightResult> PreflightAsync(
        Guid organizationId, Guid boardId, Guid sprintId, Guid applicationUserId,
        CancellationToken cancellationToken = default);

    Task<WorkSprintExecutionResponse> ReplanAsync(
        Guid organizationId, Guid applicationUserId, ReplanWorkSprintRequest request,
        CancellationToken cancellationToken = default);

    Task<WorkSprintExecutionResponse> StartAsync(
        Guid organizationId, Guid boardId, Guid sprintId, Guid applicationUserId,
        WorkOrchestrationControlRequest request,
        CancellationToken cancellationToken = default);

    Task<WorkSprintExecutionResponse?> ControlAsync(
        Guid organizationId, Guid boardId, Guid sprintId, Guid applicationUserId,
        string action, WorkOrchestrationControlRequest request,
        CancellationToken cancellationToken = default);

    Task<WorkSprintExecutionResponse?> GetExecutionAsync(
        Guid organizationId, Guid boardId, Guid sprintId, Guid applicationUserId,
        CancellationToken cancellationToken = default);

    Task<WorkStageExecutionResponse> RetryAsync(
        Guid organizationId, Guid boardId, Guid stageExecutionId, Guid applicationUserId,
        WorkOrchestrationControlRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retries the stage a blocked or failed sprint ticket is stopped at. <c>ExpectedRevision</c> is the ticket's
    /// revision. Returns null when the ticket is not part of a running sprint.
    /// </summary>
    Task<WorkStageExecutionResponse?> RetryItemAsync(
        Guid organizationId, Guid boardId, Guid workItemId, Guid applicationUserId,
        WorkOrchestrationControlRequest request,
        CancellationToken cancellationToken = default);

    Task<WorkStageExecutionResponse> CompleteManualAsync(
        Guid organizationId, Guid boardId, Guid stageExecutionId, Guid applicationUserId,
        CompleteManualWorkStageRequest request,
        CancellationToken cancellationToken = default);

    Task<WorkStageExecutionResponse> DecideApprovalAsync(
        Guid organizationId, Guid boardId, Guid stageExecutionId, Guid applicationUserId,
        DecideWorkApprovalStageRequest request,
        CancellationToken cancellationToken = default);
}

public interface IWorkOrchestrator
{
    Task PulseAsync(CancellationToken cancellationToken = default);
}
