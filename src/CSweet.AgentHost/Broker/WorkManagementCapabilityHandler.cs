using System.Runtime.CompilerServices;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Application.Security;
using CSweet.Application.Setup;
using CSweet.Application.WorkManagement;
using CSweet.Contracts.Realtime;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Notifications;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.AgentHost.Broker;

public sealed partial class WorkManagementCapabilityHandler(
    CSweetDbContext db,
    IScopedActionAuthorizationService authorization,
    IAuditEventWriter audit,
    IWorkOrchestrationService orchestration) : IPlatformCapabilityHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> HandledCapabilities =
    [
        WorkBoardActions.Read,
        WorkBoardActions.Create,
        WorkBoardActions.Configure,
        WorkBoardActions.ConfigureColumns,
        WorkItemActions.Read,
        WorkItemActions.Create,
        WorkItemActions.ReadTypes,
        WorkItemActions.RevisePlanning,
        WorkItemActions.ApplyChangeSet,
        WorkItemActions.DecideApproval,
        WorkItemActions.FinalizeDelivery,
        WorkItemActions.Comment,
        WorkItemActions.ReadComments,
        WorkItemActions.UpdateComment,
        WorkItemActions.DeleteComment,
        WorkItemActions.Estimate,
        WorkItemActions.Move,
        WorkItemActions.Cancel,
        WorkItemActions.Transfer,
        WorkSprintActions.Read,
        WorkSprintActions.Create,
        WorkSprintActions.ManageScope,
        WorkSprintActions.ManageCapacity,
        WorkSprintActions.CarryOver,
        WorkSprintActions.ReadReports,
        WorkOrchestrationActions.Preflight,
        WorkOrchestrationActions.Read,
        WorkOrchestrationActions.Start,
        WorkOrchestrationActions.Replan,
        WorkOrchestrationActions.Pause,
        WorkOrchestrationActions.Resume,
        WorkOrchestrationActions.Cancel,
        WorkOrchestrationActions.Retry,
        WorkOrchestrationActions.DecideApproval,
        WorkOrchestrationActions.ConfigureSoftwareTemplate,
        WorkOrchestrationActions.ConfigureProfile,
        WorkFlowMetricActions.Read,
    ];

    public bool CanHandle(string capability) => HandledCapabilities.Contains(capability);

    public async IAsyncEnumerable<CapabilityResult> HandleAsync(
        AgentSession session,
        RequestCapability request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return await HandleCoreAsync(session, request, cancellationToken);
    }

    private async Task<CapabilityResult> HandleCoreAsync(
        AgentSession session,
        RequestCapability request,
        CancellationToken cancellationToken)
    {
        if (!session.Grant.RequestedCapabilities.Contains(request.Capability))
            return Failure(request.RequestId, PlatformCapabilityErrorCode.Denied,
                $"The installation capability grant does not include '{request.Capability}'.");
        if (!Guid.TryParse(session.BusinessId, out var organizationId) ||
            !Guid.TryParse(session.InstallationId, out var installationId))
            return Failure(request.RequestId, PlatformCapabilityErrorCode.Denied,
                "The agent organization or installation identity is invalid.");
        var installation = await db.AgentInstallations.AsNoTracking()
            .SingleOrDefaultAsync(x =>
                x.Id == installationId &&
                x.BusinessId == session.BusinessId &&
                x.IsEnabled &&
                x.RevisionStatus == PluginRevisionStatus.Active,
                cancellationToken);
        if (installation is null)
            return Failure(request.RequestId, PlatformCapabilityErrorCode.Denied,
                "The agent installation is not active in this organization.");

        try
        {
            await RejectPersonalBoardReferencesAsync(organizationId, request, cancellationToken);
            return request.Capability switch
            {
                WorkBoardActions.Read => Success(
                    request.RequestId,
                    await ListBoardsAsync(
                        organizationId, installationId,
                        Read<Wire.WorkBoardListRequest>(request), cancellationToken)),
                WorkItemActions.Read => Success(
                    request.RequestId,
                    await ReadBoardOrItemAsync(
                        organizationId,
                        installationId,
                        request,
                        cancellationToken)),
                WorkBoardActions.Create => Success(
                    request.RequestId,
                    await CreateBoardAsync(
                        session, organizationId, installation,
                        Read<Wire.CreateWorkBoardRequest>(request), cancellationToken)),
                WorkBoardActions.Configure => Success(
                    request.RequestId,
                    await ConfigureBoardAsync(
                        session, organizationId, installation,
                        Read<Wire.ConfigureWorkBoardRequest>(request), cancellationToken)),
                WorkBoardActions.ConfigureColumns => Success(
                    request.RequestId,
                    await ConfigureBoardColumnsAsync(
                        session, organizationId, installation,
                        Read<Wire.ConfigureWorkBoardColumnsRequest>(request), cancellationToken)),
                WorkItemActions.Create => Success(
                    request.RequestId,
                    await CreateItemAsync(
                        session, organizationId, installation,
                        Read<Wire.CreateWorkItemRequest>(request), cancellationToken)),
                WorkItemActions.ReadTypes => Success(
                    request.RequestId,
                    await ReadWorkItemTypesAsync(organizationId, installation.Id,
                        Read<Wire.ReadWorkItemTypesRequest>(request), cancellationToken)),
                WorkItemActions.RevisePlanning => Success(
                    request.RequestId,
                    await ReviseItemPlanningAsync(
                        session, organizationId, installation,
                        Read<Wire.ReviseWorkItemPlanningRequest>(request), cancellationToken)),
                WorkItemActions.DecideApproval => Success(
                    request.RequestId,
                    await DecideItemApprovalAsync(
                        session, organizationId, installation,
                        Read<Wire.DecideWorkItemApprovalRequest>(request), cancellationToken)),
                WorkItemActions.FinalizeDelivery => Success(
                    request.RequestId,
                    await FinalizeItemDeliveryAsync(
                        session, organizationId, installation,
                        Read<Wire.FinalizeWorkItemDeliveryRequest>(request), cancellationToken)),
                WorkItemActions.Comment => Success(
                    request.RequestId,
                    await CommentItemAsync(
                        session, organizationId, installation,
                        Read<Wire.CommentOnWorkItemRequest>(request), cancellationToken)),
                WorkItemActions.ReadComments => Success(
                    request.RequestId,
                    await ReadCommentsAsync(
                        organizationId, installation,
                        Read<Wire.ReadWorkItemCommentsRequest>(request), cancellationToken)),
                WorkItemActions.UpdateComment => Success(
                    request.RequestId,
                    await UpdateCommentAsync(
                        session, organizationId, installation,
                        Read<Wire.UpdateWorkItemCommentRequest>(request), cancellationToken)),
                WorkItemActions.DeleteComment => Success(
                    request.RequestId,
                    await DeleteCommentAsync(
                        session, organizationId, installation,
                        Read<Wire.DeleteWorkItemCommentRequest>(request), cancellationToken)),
                WorkItemActions.Estimate => Success(
                    request.RequestId,
                    await EstimateItemAsync(
                        session, organizationId, installation,
                        Read<Wire.EstimateWorkItemRequest>(request), cancellationToken)),
                WorkItemActions.Move => Success(
                    request.RequestId,
                    await MoveItemAsync(
                        session, organizationId, installation,
                        Read<Wire.MoveWorkItemRequest>(request), cancellationToken)),
                WorkItemActions.Cancel => Success(request.RequestId, await CancelBoardItemAsync(session, organizationId,
                    installation, Read<Wire.TransitionWorkItemRequest>(request), cancellationToken)),
                WorkItemActions.ApplyChangeSet => Success(request.RequestId, await ApplyPlanningChangeSetAsync(session, organizationId,
                    installation, Read<Wire.ApplyPlanningChangeSet>(request), cancellationToken)),
                WorkItemActions.Transfer => Success(
                    request.RequestId,
                    await TransferItemAsync(
                        session, organizationId, installation,
                        Read<Wire.TransferWorkItemRequest>(request), cancellationToken)),
                WorkSprintActions.Read => Success(
                    request.RequestId,
                    await ListSprintsAsync(
                        organizationId, installation.Id,
                        Read<Wire.WorkBoardReference>(request), cancellationToken)),
                WorkSprintActions.Create => Success(
                    request.RequestId,
                    await CreateSprintAsync(
                        session, organizationId, installation,
                        Read<Wire.CreateWorkSprintRequest>(request), cancellationToken)),
                WorkSprintActions.ManageScope => Success(
                    request.RequestId,
                    await SetItemSprintAsync(
                        session, organizationId, installation,
                        Read<Wire.SetWorkItemSprintRequest>(request), cancellationToken)),
                WorkSprintActions.ManageCapacity => Success(
                    request.RequestId,
                    await SetSprintCapacityAsync(
                        session, organizationId, installation,
                        Read<Wire.SetWorkSprintCapacityRequest>(request), cancellationToken)),
                WorkSprintActions.CarryOver => Success(
                    request.RequestId,
                    await CarryOverSprintAsync(
                        session, organizationId, installation,
                        Read<Wire.CarryOverWorkSprintRequest>(request), cancellationToken)),
                WorkSprintActions.ReadReports => Success(
                    request.RequestId,
                    await ReadSprintReportAsync(
                        organizationId, installation.Id,
                        Read<Wire.WorkBoardReference>(request), cancellationToken)),
                WorkFlowMetricActions.Read => Success(
                    request.RequestId,
                    await ReadFlowMetricsAsync(
                        organizationId, installation.Id,
                        Read<Wire.ReadWorkFlowMetricsRequest>(request), cancellationToken)),
                WorkOrchestrationActions.Preflight => Success(
                    request.RequestId,
                    await PreflightOrchestrationAsync(
                        organizationId, installation.Id,
                        Read<Wire.StartWorkSprintExecutionRequest>(request), cancellationToken)),
                WorkOrchestrationActions.Read => Success(
                    request.RequestId,
                    await ReadOrchestrationAsync(
                        organizationId, installation.Id,
                        Read<Wire.ReadWorkOrchestrationRequest>(request), cancellationToken)),
                WorkOrchestrationActions.Replan => Success(request.RequestId,
                    await ReplanAsync(organizationId, installation.Id, Read<Wire.ReplanWorkSprintRequest>(request), cancellationToken)),
                WorkOrchestrationActions.Start => Success(
                    request.RequestId,
                    await StartOrchestrationAsync(
                        organizationId, installation.Id,
                        Read<Wire.StartWorkSprintExecutionRequest>(request), cancellationToken)),
                WorkOrchestrationActions.Pause or WorkOrchestrationActions.Resume or WorkOrchestrationActions.Cancel => Success(
                    request.RequestId,
                    await ControlOrchestrationAsync(
                        organizationId, installation.Id, request.Capability,
                        Read<Wire.ControlWorkSprintExecutionRequest>(request), cancellationToken)),
                WorkOrchestrationActions.Retry => Success(
                    request.RequestId,
                    await RetryOrchestrationAsync(
                        organizationId, installation.Id,
                        Read<Wire.RetryWorkStageExecutionRequest>(request), cancellationToken)),
                WorkOrchestrationActions.DecideApproval => Success(
                    request.RequestId,
                    await DecideOrchestrationApprovalAsync(organizationId, installation.Id,
                        Read<Wire.DecideWorkApprovalStageRequest>(request), cancellationToken)),
                WorkOrchestrationActions.ConfigureSoftwareTemplate => Success(
                    request.RequestId,
                    await ConfigureSoftwareTemplateAsync(
                        organizationId, installation,
                        Read<Wire.ConfigureSoftwareOrchestrationTemplateRequest>(request), cancellationToken)),
                WorkOrchestrationActions.ConfigureProfile => Success(
                    request.RequestId,
                    await ConfigureProfileAsync(
                        session, organizationId, installation,
                        Read<Wire.ConfigureProfileOrchestrationRequest>(request), cancellationToken)),
                _ => Failure(request.RequestId, PlatformCapabilityErrorCode.NotFound,
                    "The work-management capability is not implemented.")
            };
        }
        catch (JsonException)
        {
            return Failure(request.RequestId, PlatformCapabilityErrorCode.ValidationFailed,
                "The capability payload is not valid JSON.");
        }
        catch (UnauthorizedAccessException exception)
        {
            return Failure(request.RequestId, PlatformCapabilityErrorCode.Denied, exception.Message);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            return Failure(request.RequestId, PlatformCapabilityErrorCode.Conflict, exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return Failure(request.RequestId, PlatformCapabilityErrorCode.Conflict, exception.Message);
        }
        catch (ArgumentException exception)
        {
            return Failure(request.RequestId, PlatformCapabilityErrorCode.ValidationFailed, exception.Message);
        }
        catch (KeyNotFoundException exception)
        {
            return Failure(request.RequestId, PlatformCapabilityErrorCode.NotFound, exception.Message);
        }
    }

    private async Task<Wire.WorkStageExecutionResponse> DecideOrchestrationApprovalAsync(
        Guid organizationId, Guid installationId, Wire.DecideWorkApprovalStageRequest input,
        CancellationToken cancellationToken)
    {
        await RequireAsync(organizationId, installationId, WorkOrchestrationActions.DecideApproval,
            input.BoardId, cancellationToken);
        return await orchestration.DecideApprovalAsync(organizationId, input.BoardId,
            input.StageExecutionId, installationId, input, cancellationToken);
    }

    private Task<Wire.WorkSprintPreflightResult> PreflightOrchestrationAsync(
        Guid organizationId, Guid installationId, Wire.StartWorkSprintExecutionRequest input,
        CancellationToken cancellationToken) =>
        orchestration.PreflightAsync(
            organizationId, input.BoardId, input.SprintId, installationId, cancellationToken);

    private async Task<Wire.WorkSprintExecutionResponse?> ReadOrchestrationAsync(
        Guid organizationId, Guid installationId, Wire.ReadWorkOrchestrationRequest input,
        CancellationToken cancellationToken)
    {
        await RequireAsync(organizationId, installationId, WorkOrchestrationActions.Read,
            input.BoardId, cancellationToken);
        if (input.BoardId == Guid.Empty || (!input.SprintId.HasValue && !input.SprintExecutionId.HasValue))
            throw new ArgumentException("Board and sprint or sprint-execution identity are required.");
        if (input.SprintId.HasValue && input.SprintExecutionId.HasValue &&
            !await db.WorkSprintExecutions.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.BoardId == input.BoardId &&
                x.Id == input.SprintExecutionId && x.SprintId == input.SprintId,
                cancellationToken))
            throw new InvalidOperationException(
                "The sprint and sprint-execution identities do not reference the same execution.");
        var sprintId = input.SprintId;
        if (!sprintId.HasValue)
            sprintId = await db.WorkSprintExecutions.AsNoTracking().Where(x =>
                    x.OrganizationId == organizationId && x.BoardId == input.BoardId &&
                    x.Id == input.SprintExecutionId)
                .Select(x => (Guid?)x.SprintId).SingleOrDefaultAsync(cancellationToken);
        if (!sprintId.HasValue)
            return null;
        var execution = await orchestration.GetExecutionAsync(
            organizationId, input.BoardId, sprintId.Value, installationId, cancellationToken);
        return execution is null ? null : await ToWireExecutionAsync(execution, cancellationToken);
    }

    private async Task<Wire.WorkStageExecutionResponse> RetryOrchestrationAsync(
        Guid organizationId, Guid installationId, Wire.RetryWorkStageExecutionRequest input,
        CancellationToken cancellationToken)
    {
        if (input.ExpectedAssignmentRevision <= 0)
            throw new ArgumentException("Expected assignment revision is required.");
        var stage = await orchestration.RetryAsync(
            organizationId, input.BoardId, input.StageExecutionId, installationId,
            new WorkOrchestrationControlRequest(
                input.ExpectedAssignmentRevision, input.IdempotencyKey, input.Reason), cancellationToken);
        var stageSource = await db.WorkStageExecutions.AsNoTracking()
            .Where(x => x.Id == input.StageExecutionId)
            .Select(x => new
            {
                x.ItemExecution!.WorkItemId,
                x.ItemExecution.SprintExecution!.PolicyRevisionId
            }).SingleAsync(cancellationToken);
        var workItem = await db.CoreWorkTasks.AsNoTracking()
            .SingleAsync(x => x.Id == stageSource.WorkItemId, cancellationToken);
        var policyKey = WorkOrchestrator.PolicyKey(stage.StageKey);
        var maximumAttempts = await db.WorkOrchestrationStages.AsNoTracking()
            .Where(x => x.PolicyRevisionId == stageSource.PolicyRevisionId && x.Key == policyKey)
            .Select(x => x.MaximumAttempts).SingleAsync(cancellationToken);
        return new Wire.WorkStageExecutionResponse(
            stage.Id, stage.StageKey, stage.StageType, stage.Traversal, stage.Status,
            stage.PrincipalKind, stage.OrganizationUserId, stage.AgentInstallationId,
            stage.PlatformAction, stage.AttemptCount, stage.LastOutcomeCode, stage.LastSummary,
            stage.LastError, stage.RetryAt, stage.UpdatedAt)
        {
            AssignmentRevision = workItem.AssignmentRevision,
            MaximumAttempts = maximumAttempts
        };
    }

    private async Task<Wire.WorkSprintExecutionResponse> ToWireExecutionAsync(
        Wire.WorkSprintExecutionResponse execution,
        CancellationToken cancellationToken)
    {
        var revisions = await db.CoreWorkTasks.AsNoTracking()
            .Where(x => execution.Items.Select(i => i.WorkItemId).Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.AssignmentRevision, cancellationToken);
        var maximumAttempts = await db.WorkOrchestrationStages.AsNoTracking()
            .Where(x => x.PolicyRevisionId == execution.PolicyRevisionId)
            .ToDictionaryAsync(x => x.Key, x => x.MaximumAttempts, StringComparer.Ordinal,
                cancellationToken);
        var stageIds = execution.Items.SelectMany(x => x.Stages).Select(x => x.Id).ToArray();
        var attempts = await db.WorkExecutionAttempts.AsNoTracking()
            .Where(x => stageIds.Contains(x.StageExecutionId)).ToListAsync(cancellationToken);
        var latest = attempts.GroupBy(x => x.StageExecutionId)
            .ToDictionary(x => x.Key, x => x.OrderByDescending(a => a.Attempt).First());
        return new Wire.WorkSprintExecutionResponse(
            execution.Id, execution.BoardId, execution.SprintId, execution.PolicyRevisionId,
            execution.StartedByOrganizationUserId, execution.Status, execution.Revision,
            execution.StartedAt, execution.UpdatedAt, execution.CompletedAt,
            execution.Items.Select(item => new Wire.WorkItemExecutionResponse(
                item.Id, item.WorkItemId, item.ItemIdentifier, item.CurrentStageKey, item.Traversal,
                item.Status, item.BlockedReason,
                item.Stages.Select(stage => new Wire.WorkStageExecutionResponse(
                    stage.Id, stage.StageKey, stage.StageType, stage.Traversal, stage.Status,
                    stage.PrincipalKind, stage.OrganizationUserId, stage.AgentInstallationId,
                    stage.PlatformAction, stage.AttemptCount, stage.LastOutcomeCode, stage.LastSummary,
                    stage.LastError, stage.RetryAt, stage.UpdatedAt)
                {
                    AssignmentRevision = revisions.GetValueOrDefault(item.WorkItemId),
                    MaximumAttempts = maximumAttempts.GetValueOrDefault(WorkOrchestrator.PolicyKey(stage.StageKey)),
                    LatestOutcome = ReadLatestOutcome(stage, latest.GetValueOrDefault(stage.Id))
                }).ToList(),
                item.UpdatedAt)).ToList());
    }

    internal static Wire.WorkExecutionOutcomeV1? ReadLatestOutcome(
        Wire.WorkStageExecutionResponse stage, WorkExecutionAttempt? attempt)
    {
        if ((stage.Status != "Completed" && !(stage.StageType == "AgentExecution" && stage.Status is "Blocked" or "Failed")) || attempt?.Status != WorkExecutionAttemptStatus.Completed ||
            string.IsNullOrWhiteSpace(attempt.ResultJson)) return null;
        try
        {
            var outcome = JsonSerializer.Deserialize<Wire.WorkExecutionOutcomeV1>(attempt.ResultJson, JsonOptions);
            // A completed review can stop the stage when the rework budget is spent.
            // Preserve the accepted verdict without representing the stage as complete.
            return outcome?.StageExecutionId == stage.Id && outcome.AttemptId == attempt.Id &&
                (outcome.Disposition == stage.Status ||
                 stage.Status == "Blocked" && stage.StageKey is "quality" or "technical-review" &&
                 outcome.Disposition == Wire.WorkExecutionDispositions.Completed &&
                 outcome.OutcomeCode is "failed" or "changes_requested" or "rejected") &&
                outcome.OutcomeCode == stage.LastOutcomeCode ? outcome : null;
        }
        catch (JsonException) { return null; }
    }

    private async Task<Wire.WorkSprintExecutionResponse> ReplanAsync(
        Guid organizationId, Guid installation, Wire.ReplanWorkSprintRequest input, CancellationToken ct)
    {
        await RequireAsync(organizationId, installation, WorkSprintActions.ManageScope, input.BoardId, ct);
        if (input.RevisedCapacityPoints.HasValue)
        {
            ValidatePoints(input.RevisedCapacityPoints, "Capacity");
            await RequireAsync(organizationId, installation, WorkSprintActions.ManageCapacity, input.BoardId, ct);
        }
        try { return await orchestration.ReplanAsync(organizationId, installation, input, ct); }
        catch (WorkOrchestrationValidationException ex)
        {
            throw new ArgumentException(string.Join(" ", ex.Errors.Select(e => e.Message)), ex);
        }
    }

    private Task<Wire.WorkSprintExecutionResponse> StartOrchestrationAsync(
        Guid organizationId, Guid installationId, Wire.StartWorkSprintExecutionRequest input,
        CancellationToken cancellationToken) =>
        orchestration.StartAsync(
            organizationId, input.BoardId, input.SprintId, installationId,
            new WorkOrchestrationControlRequest(
                input.ExpectedSprintRevision, input.IdempotencyKey), cancellationToken);

    private async Task<Wire.WorkSprintExecutionResponse> ControlOrchestrationAsync(
        Guid organizationId, Guid installationId, string capability,
        Wire.ControlWorkSprintExecutionRequest input, CancellationToken cancellationToken)
    {
        var action = capability switch
        {
            WorkOrchestrationActions.Pause => "pause",
            WorkOrchestrationActions.Resume => "resume",
            WorkOrchestrationActions.Cancel => "cancel",
            _ => throw new ArgumentException("The orchestration action is invalid.")
        };
        return await orchestration.ControlAsync(
            organizationId, input.BoardId, input.SprintId, installationId, action,
            new WorkOrchestrationControlRequest(
                input.ExpectedSprintRevision, input.IdempotencyKey, input.Reason), cancellationToken)
            ?? throw new KeyNotFoundException("Sprint execution was not found.");
    }

    private async Task<Wire.WorkOrchestrationPolicyRevision> ConfigureSoftwareTemplateAsync(
        Guid organizationId,
        AgentInstallation installation,
        Wire.ConfigureSoftwareOrchestrationTemplateRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireAsync(
            organizationId, installation.Id, WorkOrchestrationActions.ConfigureSoftwareTemplate,
            input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        if (input.MaximumQualityCycles is < 1 or > 10)
            throw new ArgumentException("Maximum QA cycles must be between 1 and 10.");
        var replay = await ReplayAsync<Wire.WorkOrchestrationPolicyRevision>(
            installation.Id, WorkOrchestrationActions.ConfigureSoftwareTemplate,
            input.IdempotencyKey, cancellationToken);
        if (replay is not null) return replay;

        var (stages, transitions) = CSweet.WorkManagement.Contracts.HierarchicalWorkflows.Software(
            input.ReadyColumnId, input.DevelopmentColumnId, input.DevCompleteColumnId,
            input.QualityColumnId, input.DoneColumnId, input.MaximumQualityCycles);
        var revision = await orchestration.SavePolicyRevisionAsync(
            organizationId, input.BoardId, installation.Id,
            new SaveWorkOrchestrationPolicyRequest(
                "Software delivery", "ready", input.MergeMode,
                new Wire.WorkOrchestrationConcurrencyLimits(100, 25, 10, 5, 1),
                stages, transitions, input.IdempotencyKey), cancellationToken);
        var published = await orchestration.PublishPolicyRevisionAsync(
            organizationId, input.BoardId, installation.Id,
            new PublishWorkOrchestrationPolicyRequest(
                revision.RevisionId, $"{input.IdempotencyKey}:publish"), cancellationToken);
        AddReceipt(
            organizationId, installation.Id, WorkOrchestrationActions.ConfigureSoftwareTemplate,
            input.IdempotencyKey, published.RevisionId, published);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, input.BoardId,
            WorkOrchestrationActions.ConfigureSoftwareTemplate, grant,
            new { published.RevisionId, input.IdempotencyKey }, cancellationToken);
        return published;
    }

    /// <summary>
    /// Gives the accountable manager and earlier participants of a project board their board and project delivery
    /// access (see <see cref="CSweet.Infrastructure.Core.ProjectSetupService.ReconcileProjectBoardAccessAsync"/>).
    /// Idempotent; saves only when something was missing.
    /// </summary>
    private async Task ReconcileProjectBoardAccessAsync(Guid organizationId, Guid boardId, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is not null) return;
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var projectPolicy = new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, TimeProvider.System);
        await projectPolicy.LockAsync(organizationId, cancellationToken);
        var board = await db.WorkBoards.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == boardId && x.OrganizationId == organizationId && x.ArchivedAt == null, cancellationToken);
        if (board?.WorkstreamId is null) return;
        await new CSweet.Infrastructure.Core.ProjectSetupService(db, TimeProvider.System, projectPolicy)
            .ReconcileProjectBoardAccessAsync(board, cancellationToken);
        if (!db.ChangeTracker.HasChanges()) return;
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    private async Task<Wire.ConfigureProfileOrchestrationResponse> ConfigureProfileAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.ConfigureProfileOrchestrationRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireAsync(
            organizationId, installation.Id, WorkOrchestrationActions.ConfigureProfile,
            input.BoardId, cancellationToken);
        // Every staffing pass configures the profile first, so a project board created before its people were
        // enrolled (or before this reconciliation existed) is repaired here, ahead of any delivery read.
        await ReconcileProjectBoardAccessAsync(organizationId, input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        if (string.IsNullOrWhiteSpace(input.ProfileDefinitionDigest) || input.ProfileDefinitionDigest.Length != 64)
            throw new ArgumentException("A pinned SHA-256 profile definition digest is required.");
        var replay = await ReplayAsync<Wire.ConfigureProfileOrchestrationResponse>(
            installation.Id, WorkOrchestrationActions.ConfigureProfile,
            input.IdempotencyKey, cancellationToken);
        if (replay is not null) return replay;

        var workstream = await db.Workstreams.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == input.WorkstreamId && x.OrganizationId == organizationId, cancellationToken)
            ?? throw new KeyNotFoundException("Workstream was not found.");
        if (!string.Equals(workstream.ProfileDefinitionDigest, input.ProfileDefinitionDigest, StringComparison.Ordinal))
            throw new DbUpdateConcurrencyException("The workstream profile definition changed since it was loaded.");
        var profile = await db.WorkstreamProfileDefinitions.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Key == workstream.ProfileKey && x.Version == workstream.ProfileVersion &&
            x.DefinitionDigest == input.ProfileDefinitionDigest && x.Status == Wire.WorkstreamProfileStatuses.Active,
            cancellationToken) ?? throw new KeyNotFoundException("The pinned active workstream profile was not found.");
        var definition = JsonSerializer.Deserialize<ProfileExecutionDefinition>(profile.DefinitionJson, JsonOptions)
            ?? throw new ArgumentException("The workstream profile execution definition is invalid.");
        if (definition.BoardWorkflow?.Columns is not { Count: > 0 } || definition.Orchestration?.Stages is not { Count: > 0 })
            throw new ArgumentException("The workstream profile does not define a board workflow and orchestration graph.");

        var board = await db.WorkBoards.AsNoTracking().Include(x => x.Columns).SingleOrDefaultAsync(x =>
            x.Id == input.BoardId && x.OrganizationId == organizationId, cancellationToken)
            ?? throw new KeyNotFoundException("Board was not found.");
        if (board.WorkstreamId != workstream.Id)
            throw new UnauthorizedAccessException("The board is not owned by the selected workstream.");
        if (board.Revision != input.ExpectedBoardRevision)
            throw new DbUpdateConcurrencyException(
                $"Expected board revision {input.ExpectedBoardRevision}, current revision is {board.Revision}.");

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var columns = definition.BoardWorkflow.Columns.Select(column =>
        {
            var existing = board.Columns.SingleOrDefault(x =>
                string.Equals(x.Name, column.Name, StringComparison.OrdinalIgnoreCase));
            return new Wire.WorkBoardColumnConfiguration(
                existing?.Id, column.Name, column.Category, column.WipPolicy, column.WipLimit);
        }).ToList();
        var configured = await ConfigureBoardColumnsAsync(
            session, organizationId, installation,
            new Wire.ConfigureWorkBoardColumnsRequest(
                input.BoardId, input.ExpectedBoardRevision, columns, $"{input.IdempotencyKey}:columns"),
            cancellationToken);
        var columnsByKey = definition.BoardWorkflow.Columns.Select((template, index) =>
                new { template.Key, Column = configured.Columns[index] })
            .ToDictionary(x => x.Key, x => x.Column, StringComparer.Ordinal);
        var stages = definition.Orchestration.Stages.Select(stage => new Wire.WorkOrchestrationStageDefinition(
            stage.Key, stage.Name, stage.StageType,
            stage.ColumnKey is null ? null : columnsByKey.TryGetValue(stage.ColumnKey, out var column)
                ? column.Id : throw new ArgumentException($"Orchestration stage '{stage.Key}' references an unknown column key."),
            stage.Instructions, stage.InputSchemaJson, stage.OutputSchemaJson, stage.TimeoutSeconds,
            stage.ConcurrencyLimit, stage.RetryPolicy, stage.PlatformAction, stage.IsSuccessfulTerminal)).ToList();
        var revision = await orchestration.SavePolicyRevisionAsync(
            organizationId, input.BoardId, installation.Id,
            new SaveWorkOrchestrationPolicyRequest(
                definition.Orchestration.Name, definition.Orchestration.InitialStageKey,
                definition.Orchestration.MergeMode, definition.Orchestration.Concurrency,
                stages, definition.Orchestration.Transitions, $"{input.IdempotencyKey}:policy"),
            cancellationToken);
        var published = await orchestration.PublishPolicyRevisionAsync(
            organizationId, input.BoardId, installation.Id,
            new PublishWorkOrchestrationPolicyRequest(revision.RevisionId, $"{input.IdempotencyKey}:publish"),
            cancellationToken);
        var result = new Wire.ConfigureProfileOrchestrationResponse(
            workstream.Id, configured.Board.Id, configured.Board.Revision, published, configured.Columns);
        AddReceipt(organizationId, installation.Id, WorkOrchestrationActions.ConfigureProfile,
            input.IdempotencyKey, published.RevisionId, result);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, input.BoardId, WorkOrchestrationActions.ConfigureProfile,
            grant, new { workstream.Id, published.RevisionId, profile.DefinitionDigest, input.IdempotencyKey },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkFlowMetricsReport> ReadFlowMetricsAsync(
        Guid organizationId,
        Guid installationId,
        Wire.ReadWorkFlowMetricsRequest input,
        CancellationToken cancellationToken)
    {
        await RequireAsync(organizationId, installationId, WorkBoardActions.Read, input.BoardId, cancellationToken);
        var grant = await RequireAsync(
            organizationId, installationId, WorkFlowMetricActions.Read, input.BoardId, cancellationToken);
        var result = await WorkFlowMetricsBuilder.BuildAsync(db, organizationId, input, cancellationToken);
        await WriteAuditAsync(
            organizationId, installationId, input.BoardId, WorkFlowMetricActions.Read, grant,
            new { result.WindowStart, result.WindowEnd, result.SourceRevision, planningRevision = result.Planning?.Revision }, cancellationToken);
        return result;
    }

    private async Task<Wire.WorkItem> CancelBoardItemAsync(AgentSession session, Guid organizationId, AgentInstallation installation,
        Wire.TransitionWorkItemRequest input, CancellationToken token)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token) : null;
        await RequireForItemAsync(organizationId, installation.Id, WorkItemActions.Cancel, input.BoardId, input.ItemId, token);
        var board = await db.WorkBoards.AsNoTracking().SingleAsync(b => b.Id == input.BoardId && b.OrganizationId == organizationId &&
            b.ArchivedAt == null, token);
        if (!await db.CoreOrganizationUsers.AnyAsync(u => u.Id == board.ManagerOrganizationUserId && u.IsActive &&
            u.OrganizationId == organizationId && u.AgentInstallationId == installation.Id && u.ArchivedAt == null, token))
            throw new UnauthorizedAccessException("Only the current board manager may retire a ticket.");
        var replay = await ReplayAsync<Wire.WorkItem>(installation.Id, WorkItemActions.Cancel, input.IdempotencyKey, token);
        if (replay != null && replay.Id != input.ItemId) throw new InvalidOperationException("The retirement key identifies another ticket.");
        if (replay != null) return replay;
        var item = await db.CoreWorkTasks.SingleAsync(i => i.Id == input.ItemId && i.BoardId == board.Id, token);
        if (item.Status is WorkTaskStatus.Completed or WorkTaskStatus.Cancelled || item.Revision != input.ExpectedRevision)
            throw new DbUpdateConcurrencyException("The ticket changed since the retirement was proposed.");
        var plans = await db.WorkDeliveryPlans.AsNoTracking().Where(p => p.OrganizationId == organizationId &&
            p.WorkstreamId == board.WorkstreamId && (p.Status == "Active" || p.Status == "Paused" || p.Status == "Promoting"))
            .Select(p => p.ScopesJson).ToListAsync(token);
        if (plans.SelectMany(json => JsonSerializer.Deserialize<Wire.WorkDeliveryScopeSnapshot[]>(json, JsonOptions) ?? [])
            .Any(s => s.ItemId == item.Id || s.ChildIds.Contains(item.Id) || s.PredecessorItemIds.Contains(item.Id) || s.TicketWorkflow?.TicketId == item.Id))
            throw new InvalidOperationException("Reconcile the activated delivery plan before retiring its ticket.");
        if (await db.CoreWorkTasks.AnyAsync(i => i.ParentWorkTaskId == item.Id && i.ArchivedAt == null &&
            i.Status != WorkTaskStatus.Completed && i.Status != WorkTaskStatus.Cancelled, token) ||
            await db.WorkItemDependencies.AnyAsync(d => d.DependsOnWorkItemId == item.Id && d.WorkItem!.ArchivedAt == null &&
                d.WorkItem.Status != WorkTaskStatus.Completed && d.WorkItem.Status != WorkTaskStatus.Cancelled, token))
            throw new InvalidOperationException("Reconcile surviving children and dependencies before retiring their prerequisite.");
        if (item.SprintId.HasValue) await RetireSprintAssignmentAsync(item, organizationId, token);
        var result = await TransitionItemAsync(session, organizationId, installation, WorkItemActions.Cancel, input, token);
        if (transaction != null) await transaction.CommitAsync(token);
        return result;
    }

    private async Task RetireSprintAssignmentAsync(WorkTask item, Guid organizationId, CancellationToken token, bool validateOnly = false)
    {
        var active = await db.WorkItemExecutions.Include(e => e.SprintExecution)
            .Include(e => e.Stages).ThenInclude(s => s.Attempts).ThenInclude(a => a.AgentWorkItem).ThenInclude(w => w!.Attempts)
            .SingleOrDefaultAsync(e => e.WorkItemId == item.Id && e.SprintExecution!.SprintId == item.SprintId &&
                (e.SprintExecution.Status == WorkSprintExecutionStatus.Active || e.SprintExecution.Status == WorkSprintExecutionStatus.Paused), token);
        if (active == null) return;
        var now = DateTimeOffset.UtcNow;
        var attempts = active.Stages.SelectMany(s => s.Attempts).Where(a => a.Status is WorkExecutionAttemptStatus.Running or
            WorkExecutionAttemptStatus.Pending).ToArray();
        foreach (var attempt in attempts)
        {
            if (attempt.AgentWorkItem is not { } work || work.Status is AgentWorkStatus.Completed or AgentWorkStatus.DeadLetter)
                throw new InvalidOperationException("Reconcile the outstanding execution result before retiring the ticket.");
            if (work.Status != AgentWorkStatus.Leased) continue;
            var lease = work.Attempts.SingleOrDefault(a => a.FinishedAt == null);
            if (lease == null || !await db.SourceControlWorkspaces.AnyAsync(w => w.OrganizationId == organizationId &&
                w.WorkItemId == item.Id && w.AssignmentRevision == item.AssignmentRevision && w.AgentInstallationId == work.AgentInstallationId &&
                w.CheckpointRuntimeId == lease.RuntimeInstanceId && w.CheckpointAt >= lease.ClaimedAt && w.CheckpointDigest != null, token))
                throw new InvalidOperationException("The assigned worker must checkpoint this lease before the ticket can be retired.");
        }
        if (validateOnly) return;
        active.Status = WorkItemExecutionStatus.Cancelled;
        active.CompletedAt = active.UpdatedAt = now;
        foreach (var stage in active.Stages.Where(s => s.Status != WorkStageExecutionStatus.Completed))
        {
            stage.Status = WorkStageExecutionStatus.Cancelled;
            stage.CompletedAt = stage.UpdatedAt = now;
        }
        foreach (var attempt in attempts)
        {
            attempt.Status = WorkExecutionAttemptStatus.Cancelled;
            attempt.CompletedAt = now;
            var work = attempt.AgentWorkItem!;
            work.Status = AgentWorkStatus.Cancelled;
            work.CompletedAt = now;
            foreach (var lease in work.Attempts.Where(a => a.FinishedAt == null))
            {
                lease.FinishedAt = now;
                lease.Error = "The board manager retired this ticket.";
            }
        }
        var grants = await db.ScopedActionGrants.Where(g => g.OrganizationId == organizationId &&
            g.GrantedBySubjectKind == GrantSubjectKind.AutomationIdentity && g.GrantedBySubjectId == active.SprintExecutionId &&
            g.ScopeKind == GrantScopeKind.WorkItem && g.ScopeId == item.Id && g.RevokedAt == null).ToListAsync(token);
        foreach (var grant in grants) { grant.RevokedAt = now; grant.Revision++; }
        active.SprintExecution!.Revision++;
        active.SprintExecution.UpdatedAt = now;
        item.AssignmentRevision++;
    }

    private Task<Wire.WorkItem> MoveItemAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.MoveWorkItemRequest input,
        CancellationToken cancellationToken) =>
        TransitionItemAsync(
            session,
            organizationId,
            installation,
            WorkItemActions.Move,
            new Wire.TransitionWorkItemRequest(
                input.BoardId,
                input.ItemId,
                input.ExpectedRevision,
                input.IdempotencyKey,
                input.TargetColumnId),
            cancellationToken);

    private async Task<IReadOnlyList<Wire.WorkBoardSummary>> ListBoardsAsync(
        Guid organizationId,
        Guid installationId,
        Wire.WorkBoardListRequest input,
        CancellationToken cancellationToken)
    {
        var grants = await ActiveGrantsAsync(organizationId, installationId, cancellationToken);
        var organizationRead = grants.Any(x =>
            x.Action == WorkBoardActions.Read && x.ScopeKind == GrantScopeKind.Organization);
        var boardIds = grants.Where(x =>
                x.Action == WorkBoardActions.Read &&
                x.ScopeKind == GrantScopeKind.Board &&
                x.ScopeId.HasValue)
            .Select(x => x.ScopeId!.Value)
            .ToHashSet();
        var teamIds = grants.Where(x =>
                x.Action == WorkBoardActions.Read &&
                x.ScopeKind == GrantScopeKind.Team &&
                x.ScopeId.HasValue)
            .Select(x => x.ScopeId!.Value)
            .ToHashSet();
        // Discovery returns only authorized boards, including an empty list before any scope is granted.

        var query = db.WorkBoards.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Kind == WorkBoardKind.Standard)
            .Where(x => organizationRead || boardIds.Contains(x.Id) ||
                        (x.TeamId.HasValue && teamIds.Contains(x.TeamId.Value)));
        if (!input.IncludeArchived)
            query = query.Where(x => x.ArchivedAt == null);
        if (!string.IsNullOrWhiteSpace(input.Search))
        {
            var search = input.Search.Trim().ToLower();
            query = query.Where(x =>
                x.Name.ToLower().Contains(search) ||
                x.Description.ToLower().Contains(search));
        }
        var boards = await query.OrderByDescending(x => x.IsDefault)
            .ThenBy(x => x.Name)
            .ToListAsync(cancellationToken);
        var result = boards.Select(board =>
        {
                var allowed = grants.Where(x =>
                    x.ScopeKind == GrantScopeKind.Organization ||
                    (x.ScopeKind == GrantScopeKind.Board && x.ScopeId == board.Id) ||
                    (x.ScopeKind == GrantScopeKind.Team && x.ScopeId == board.TeamId))
                .Select(x => x.Action)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();
            return new Wire.WorkBoardSummary(
                board.Id, board.Name, board.Description, board.IsDefault,
                board.ArchivedAt.HasValue, board.Revision, allowed)
            {
                TeamId = board.TeamId,
                WorkstreamId = board.WorkstreamId,
                ManagerOrganizationUserId = board.ManagerOrganizationUserId,
                Key = board.Key,
                ProfileKey = board.ProfileKey
            };
        }).ToList();
        await WriteAuditAsync(
            organizationId, installationId, null, WorkBoardActions.Read, null,
            new { count = result.Count, input.Search, input.IncludeArchived }, cancellationToken);
        return result;
    }

    private async Task<Wire.WorkBoardDetail> ReadBoardAsync(
        Guid organizationId,
        Guid installationId,
        Wire.WorkBoardReference input,
        CancellationToken cancellationToken)
    {
        var boardGrant = await RequireAsync(
            organizationId, installationId, WorkBoardActions.Read, input.BoardId, cancellationToken);
        var itemGrant = await RequireAsync(
            organizationId, installationId, WorkItemActions.Read, input.BoardId, cancellationToken);
        var board = await db.WorkBoards.AsNoTracking()
            .Include(x => x.Columns.OrderBy(column => column.Position))
            .SingleOrDefaultAsync(x =>
                x.Id == input.BoardId && x.OrganizationId == organizationId,
                cancellationToken)
            ?? throw new KeyNotFoundException("Board was not found.");
        var itemRows = await db.CoreWorkTasks.AsNoTracking()
            .Include(x => x.StageAssignments).Include(x => x.Approvals)
            .Where(x => x.BoardId == board.Id && x.BoardColumnId != null)
            .OrderBy(x => x.BoardColumnId)
            .ThenBy(x => x.BoardRank)
            .ToListAsync(cancellationToken);
        var employeeIds = itemRows.Where(x => x.AssignedEmployeeId.HasValue).Select(x => x.AssignedEmployeeId!.Value).Distinct().ToArray();
        var employeeNames = await db.CoreOrganizationUsers.AsNoTracking().Where(x =>
                x.OrganizationId == organizationId && employeeIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken);
        var items = itemRows.Select(item => ToAgentItem(item) with
        {
            AssignedDisplayName = item.AssignedEmployeeId.HasValue ? employeeNames.GetValueOrDefault(item.AssignedEmployeeId.Value) : null
        }).ToList();
        await WriteAuditAsync(
            organizationId, installationId, board.Id, WorkItemActions.Read, itemGrant,
            new { board.Id, itemCount = items.Count, boardGrantId = boardGrant.GrantId },
            cancellationToken);
        return new Wire.WorkBoardDetail(
            new Wire.WorkBoardSummary(
                board.Id, board.Name, board.Description, board.IsDefault,
                board.ArchivedAt.HasValue, board.Revision,
                [WorkBoardActions.Read, WorkItemActions.Read])
            {
                TeamId = board.TeamId,
                WorkstreamId = board.WorkstreamId,
                ManagerOrganizationUserId = board.ManagerOrganizationUserId,
                Key = board.Key,
                ProfileKey = board.ProfileKey
            },
            board.Columns.Select(x => new Wire.WorkBoardColumn(
                x.Id, x.Name, x.Category.ToString(), x.Position,
                x.WipPolicy.ToString(), x.WipLimit)).ToList(),
            items);
    }

    private async Task<object> ReadBoardOrItemAsync(
        Guid organizationId,
        Guid installationId,
        RequestCapability request,
        CancellationToken cancellationToken) =>
        request.Payload.ToElement().TryGetProperty("itemId", out _)
            ? await ReadItemAsync(
                organizationId,
                installationId,
                Read<Wire.WorkItemReference>(request),
                cancellationToken)
            : await ReadBoardAsync(
                organizationId,
                installationId,
                Read<Wire.WorkBoardReference>(request),
                cancellationToken);

    private async Task<Wire.WorkItem> ReadItemAsync(
        Guid organizationId,
        Guid installationId,
        Wire.WorkItemReference input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireForItemAsync(
            organizationId,
            installationId,
            WorkItemActions.Read,
            input.BoardId,
            input.ItemId,
            cancellationToken);
        var item = await db.CoreWorkTasks.AsNoTracking()
            .Include(x => x.StageAssignments).Include(x => x.Approvals).SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId &&
            x.BoardId == input.BoardId &&
            x.Id == input.ItemId, cancellationToken)
            ?? throw new KeyNotFoundException("Work item was not found.");
        await WriteAuditAsync(
            organizationId,
            installationId,
            input.BoardId,
            WorkItemActions.Read,
            grant,
            new { input.BoardId, input.ItemId },
            cancellationToken);
        return await ToAgentItemAsync(item, cancellationToken);
    }

    private async Task<IReadOnlyList<Wire.WorkSprint>> ListSprintsAsync(
        Guid organizationId,
        Guid installationId,
        Wire.WorkBoardReference input,
        CancellationToken cancellationToken)
    {
        await RequireAsync(
            organizationId, installationId, WorkBoardActions.Read,
            input.BoardId, cancellationToken);
        var grant = await RequireAsync(
            organizationId, installationId, WorkSprintActions.Read,
            input.BoardId, cancellationToken);
        if (!await db.WorkBoards.AsNoTracking().AnyAsync(x =>
                x.Id == input.BoardId && x.OrganizationId == organizationId,
                cancellationToken))
            throw new KeyNotFoundException("Board was not found.");
        var sprints = await db.WorkSprints.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.BoardId == input.BoardId)
            .OrderByDescending(x => x.Status == WorkSprintStatus.Active)
            .ThenByDescending(x => x.StartsAt)
            .ToListAsync(cancellationToken);
        var counts = await db.CoreWorkTasks.AsNoTracking()
            .Where(x => x.BoardId == input.BoardId && x.SprintId != null && x.IsExecutable)
            .GroupBy(x => x.SprintId!.Value)
            .Select(x => new
            {
                SprintId = x.Key,
                Total = x.Count(),
                Completed = x.Count(item => item.Status == WorkTaskStatus.Completed),
                PlannedPoints = x.Sum(item => item.EstimatePoints ?? 0),
                CompletedPoints = x.Where(item => item.Status == WorkTaskStatus.Completed)
                    .Sum(item => item.EstimatePoints ?? 0)
            })
            .ToDictionaryAsync(x => x.SprintId, cancellationToken);
        var acceptance = await SprintAcceptance.ReadAsync(db, organizationId, input.BoardId, cancellationToken);
        var result = sprints.Select(x =>
        {
            counts.TryGetValue(x.Id, out var count);
            var response = ToAgentSprint(
                x, count?.Total ?? 0, count?.Completed ?? 0,
                count?.PlannedPoints ?? 0, count?.CompletedPoints ?? 0);
            // A historical completion with an outstanding review still gates ordinary work.
            return x.Status == WorkSprintStatus.Completed && acceptance.Pending(x.Id)
                ? response with { Status = acceptance.HasAssignedCorrection(x.Id) ? "AwaitingAcceptance" : "Active", CompletedAt = null }
                : response;
        }).ToList();
        await WriteAuditAsync(
            organizationId, installationId, input.BoardId, WorkSprintActions.Read,
            grant, new { count = result.Count }, cancellationToken);
        return result;
    }

    private async Task<Wire.WorkSprint> CreateSprintAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.CreateWorkSprintRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireAsync(
            organizationId, installation.Id, WorkSprintActions.Create,
            input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var replay = await ReplaySprintAsync<Wire.WorkSprint>(
            installation.Id, WorkSprintActions.Create,
            input.IdempotencyKey, cancellationToken);
        if (replay is not null) return replay;
        if (string.IsNullOrWhiteSpace(input.Name))
            throw new ArgumentException("Sprint name is required.");
        if (input.Name.Trim().Length > 160)
            throw new ArgumentException("Sprint name cannot exceed 160 characters.");
        if (input.StartsAt.HasValue && input.EndsAt.HasValue &&
            input.EndsAt <= input.StartsAt)
            throw new ArgumentException("Sprint end must be after its start.");
        if (input.Sequence is <= 0)
            throw new ArgumentException("Sprint sequence must be positive when supplied.");
        if (!await db.WorkBoards.AnyAsync(x =>
                x.Id == input.BoardId &&
                x.OrganizationId == organizationId &&
                x.ArchivedAt == null, cancellationToken))
            throw new KeyNotFoundException("Board was not found.");

        var now = DateTimeOffset.UtcNow;
        var sprint = new WorkSprint
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            BoardId = input.BoardId,
            Name = input.Name.Trim(),
            Goal = input.Goal?.Trim() ?? string.Empty,
            StartsAt = input.StartsAt,
            EndsAt = input.EndsAt,
            Sequence = input.Sequence,
            CreatedAt = now,
            UpdatedAt = now
        };
        var result = ToAgentSprint(sprint, 0, 0);
        db.WorkSprints.Add(sprint);
        AddSprintReceipt(
            organizationId, installation.Id, WorkSprintActions.Create,
            input.IdempotencyKey, sprint.Id, result);
        await QueueRealtimeAsync(
            organizationId, input.BoardId, null, "sprint.created", sprint.Revision,
            cancellationToken, sprintId: sprint.Id);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, input.BoardId, WorkSprintActions.Create,
            grant, new { sprint.Id, sprint.Name, input.IdempotencyKey },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkSprint> ChangeSprintStateAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        string action,
        Wire.ChangeWorkSprintStateRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireAsync(
            organizationId, installation.Id, action, input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var replay = await ReplaySprintAsync<Wire.WorkSprint>(
            installation.Id, action, input.IdempotencyKey, cancellationToken);
        if (replay is not null)
        {
            if (replay.Id != input.SprintId)
                throw new InvalidOperationException(
                    "The idempotency key was already used for a different sprint.");
            return replay;
        }
        var sprint = await db.WorkSprints.SingleOrDefaultAsync(x =>
            x.Id == input.SprintId &&
            x.OrganizationId == organizationId &&
            x.BoardId == input.BoardId, cancellationToken)
            ?? throw new KeyNotFoundException("Sprint was not found.");
        if (sprint.Revision != input.ExpectedRevision)
            throw new DbUpdateConcurrencyException(
                $"Expected sprint revision {input.ExpectedRevision}, current revision is {sprint.Revision}.");
        var now = DateTimeOffset.UtcNow;
        switch (action)
        {
            case WorkSprintActions.Start:
                if (sprint.Status != WorkSprintStatus.Planned)
                    throw new InvalidOperationException("Only a planned sprint can be started.");
                if (await db.WorkSprints.AnyAsync(x =>
                        x.BoardId == input.BoardId &&
                        x.Status == WorkSprintStatus.Active &&
                        x.Id != sprint.Id, cancellationToken))
                    throw new InvalidOperationException(
                        "This board already has an active sprint.");
                if (await SprintAcceptance.HasPendingCompletionAsync(db, organizationId, input.BoardId, cancellationToken))
                    throw new InvalidOperationException("The previous sprint is awaiting delivery acceptance.");
                sprint.Status = WorkSprintStatus.Active;
                sprint.StartedAt = now;
                break;
            case WorkSprintActions.Complete:
                if (sprint.Status != WorkSprintStatus.Active)
                    throw new InvalidOperationException("Only an active sprint can be completed.");
                await SprintAcceptance.RequireAcceptedAsync(db, sprint, cancellationToken);
                sprint.Status = WorkSprintStatus.Completed;
                sprint.CompletedAt = now;
                break;
            case WorkSprintActions.Cancel:
                if (sprint.Status is WorkSprintStatus.Completed or WorkSprintStatus.Cancelled or WorkSprintStatus.AwaitingAcceptance)
                    throw new InvalidOperationException(
                        "A closed sprint or one awaiting acceptance cannot be cancelled.");
                sprint.Status = WorkSprintStatus.Cancelled;
                sprint.CompletedAt = now;
                break;
        }
        sprint.Revision++;
        sprint.UpdatedAt = now;
        var total = await db.CoreWorkTasks.CountAsync(
            x => x.SprintId == sprint.Id && x.IsExecutable, cancellationToken);
        var completed = await db.CoreWorkTasks.CountAsync(
            x => x.SprintId == sprint.Id && x.IsExecutable &&
                 x.Status == WorkTaskStatus.Completed, cancellationToken);
        var plannedPoints = await db.CoreWorkTasks.Where(x => x.SprintId == sprint.Id && x.IsExecutable)
            .SumAsync(x => x.EstimatePoints ?? 0, cancellationToken);
        var completedPoints = await db.CoreWorkTasks.Where(x =>
                x.SprintId == sprint.Id && x.IsExecutable && x.Status == WorkTaskStatus.Completed)
            .SumAsync(x => x.EstimatePoints ?? 0, cancellationToken);
        if (action == WorkSprintActions.Complete)
            await WorkSprintSnapshotFactory.EnsureAsync(db, sprint, cancellationToken);
        await WorkSprintMetricsRecorder.RecordAsync(
            db, sprint.Id, SprintEventTypeFor(action), now, cancellationToken);
        var result = ToAgentSprint(
            sprint, total, completed, plannedPoints, completedPoints);
        AddSprintReceipt(
            organizationId, installation.Id, action,
            input.IdempotencyKey, sprint.Id, result);
        await QueueRealtimeAsync(
            organizationId, input.BoardId, null, SprintEventTypeFor(action),
            sprint.Revision, cancellationToken, sprintId: sprint.Id);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, input.BoardId, action, grant,
            new { sprint.Id, sprint.Status, sprint.Revision, input.IdempotencyKey },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkItem> SetItemSprintAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.SetWorkItemSprintRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireAsync(
            organizationId, installation.Id, WorkSprintActions.ManageScope,
            input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var replay = await ReplaySprintAsync<Wire.WorkItem>(
            installation.Id, WorkSprintActions.ManageScope,
            input.IdempotencyKey, cancellationToken);
        if (replay is not null)
        {
            if (replay.Id != input.ItemId)
                throw new InvalidOperationException(
                    "The idempotency key was already used for a different work item.");
            return replay;
        }
        var item = await db.CoreWorkTasks.SingleOrDefaultAsync(x =>
            x.Id == input.ItemId &&
            x.OrganizationId == organizationId &&
            x.BoardId == input.BoardId, cancellationToken)
            ?? throw new KeyNotFoundException("Work item was not found.");
        if (item.Revision != input.ExpectedItemRevision)
            throw new DbUpdateConcurrencyException(
                $"Expected work item revision {input.ExpectedItemRevision}, current revision is {item.Revision}.");
        if (input.SprintId.HasValue && !item.IsExecutable)
            throw new ArgumentException("Container work items cannot enter sprint execution scope.");
        await SprintAcceptance.RequireScopeChangeAsync(db, item, input.SprintId, cancellationToken);

        var previousSprintId = item.SprintId;
        item.SprintId = input.SprintId;
        item.Revision++;
        item.UpdatedAt = DateTimeOffset.UtcNow;
        var result = ToAgentItem(item);
        AddActivity(
            organizationId, input.BoardId, item.Id, installation.Id,
            string.IsNullOrWhiteSpace(session.AgentId) ? "Agent" : session.AgentId,
            WorkSprintActions.ManageScope,
            input.SprintId.HasValue ? "item.sprint.assigned" : "item.sprint.removed",
            grant, new { previousSprintId, sprintId = input.SprintId },
            item.UpdatedAt, input.IdempotencyKey);
        AddSprintReceipt(
            organizationId, installation.Id, WorkSprintActions.ManageScope,
            input.IdempotencyKey, item.Id, result);
        foreach (var sprintId in new[] { previousSprintId, input.SprintId }
                     .Where(x => x.HasValue).Distinct())
            await WorkSprintMetricsRecorder.RecordAsync(
                db, sprintId,
                input.SprintId.HasValue ? "item.sprint.assigned" : "item.sprint.removed",
                item.UpdatedAt, cancellationToken);
        await QueueRealtimeAsync(
            organizationId, input.BoardId, item.Id,
            input.SprintId.HasValue ? "item.sprint.assigned" : "item.sprint.removed",
            item.Revision, cancellationToken, sprintId: input.SprintId);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, input.BoardId,
            WorkSprintActions.ManageScope, grant,
            new
            {
                item.Id,
                previousSprintId,
                sprintId = input.SprintId,
                item.Revision,
                input.IdempotencyKey
            },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkSprint> SetSprintCapacityAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.SetWorkSprintCapacityRequest input,
        CancellationToken cancellationToken)
    {
        ValidatePoints(input.CapacityPoints, "Capacity");
        var grant = await RequireAsync(
            organizationId, installation.Id, WorkSprintActions.ManageCapacity,
            input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var replay = await ReplaySprintAsync<Wire.WorkSprint>(
            installation.Id, WorkSprintActions.ManageCapacity,
            input.IdempotencyKey, cancellationToken);
        if (replay is not null)
        {
            if (replay.Id != input.SprintId)
                throw new InvalidOperationException(
                    "The idempotency key was already used for a different sprint.");
            return replay;
        }
        var sprint = await db.WorkSprints.SingleOrDefaultAsync(x =>
            x.Id == input.SprintId &&
            x.OrganizationId == organizationId &&
            x.BoardId == input.BoardId, cancellationToken)
            ?? throw new KeyNotFoundException("Sprint was not found.");
        if (sprint.Status is WorkSprintStatus.Completed or WorkSprintStatus.Cancelled or WorkSprintStatus.AwaitingAcceptance)
            throw new InvalidOperationException(
                "Capacity cannot be changed after execution ends.");
        if (sprint.Revision != input.ExpectedSprintRevision)
            throw new DbUpdateConcurrencyException(
                $"Expected sprint revision {input.ExpectedSprintRevision}, current revision is {sprint.Revision}.");
        var previousCapacity = sprint.CapacityPoints;
        sprint.CapacityPoints = input.CapacityPoints;
        sprint.Revision++;
        sprint.UpdatedAt = DateTimeOffset.UtcNow;
        var items = await db.CoreWorkTasks.Where(x => x.SprintId == sprint.Id && x.IsExecutable)
            .ToListAsync(cancellationToken);
        var result = ToAgentSprint(
            sprint,
            items.Count,
            items.Count(x => x.Status == WorkTaskStatus.Completed),
            items.Sum(x => x.EstimatePoints ?? 0),
            items.Where(x => x.Status == WorkTaskStatus.Completed)
                .Sum(x => x.EstimatePoints ?? 0));
        AddSprintReceipt(
            organizationId, installation.Id, WorkSprintActions.ManageCapacity,
            input.IdempotencyKey, sprint.Id, result);
        await WorkSprintMetricsRecorder.RecordAsync(
            db, sprint.Id, "sprint.capacity.changed",
            sprint.UpdatedAt, cancellationToken);
        await QueueRealtimeAsync(
            organizationId, input.BoardId, null, "sprint.capacity.changed",
            sprint.Revision, cancellationToken, sprintId: sprint.Id);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, input.BoardId,
            WorkSprintActions.ManageCapacity, grant,
            new { sprint.Id, previousCapacity, capacityPoints = input.CapacityPoints },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkSprintCarryOver> CarryOverSprintAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.CarryOverWorkSprintRequest input,
        CancellationToken cancellationToken)
    {
        if (input.SourceSprintId == input.TargetSprintId)
            throw new ArgumentException("Source and target sprint must be different.");
        var grant = await RequireAsync(
            organizationId, installation.Id, WorkSprintActions.CarryOver,
            input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var replay = await ReplaySprintAsync<Wire.WorkSprintCarryOver>(
            installation.Id, WorkSprintActions.CarryOver,
            input.IdempotencyKey, cancellationToken);
        if (replay is not null)
        {
            if (replay.SourceSprintId != input.SourceSprintId)
                throw new InvalidOperationException(
                    "The idempotency key was already used for a different carryover.");
            return replay;
        }
        var source = await db.WorkSprints.SingleOrDefaultAsync(x =>
            x.Id == input.SourceSprintId &&
            x.OrganizationId == organizationId &&
            x.BoardId == input.BoardId, cancellationToken)
            ?? throw new KeyNotFoundException("Source sprint was not found.");
        if (source.Status is not (WorkSprintStatus.Completed or WorkSprintStatus.Cancelled))
            throw new InvalidOperationException(
                "Only a completed or cancelled sprint can be carried over.");
        if (source.Revision != input.ExpectedSourceSprintRevision)
            throw new DbUpdateConcurrencyException(
                $"Expected sprint revision {input.ExpectedSourceSprintRevision}, current revision is {source.Revision}.");
        var target = await db.WorkSprints.SingleOrDefaultAsync(x =>
            x.Id == input.TargetSprintId &&
            x.OrganizationId == organizationId &&
            x.BoardId == input.BoardId &&
            (x.Status == WorkSprintStatus.Planned ||
             x.Status == WorkSprintStatus.Active), cancellationToken)
            ?? throw new ArgumentException(
                "The target must be a planned or active sprint on this board.");
        var requestedIds = input.ItemIds?.Distinct().ToHashSet();
        if (requestedIds?.Count > 500)
            throw new ArgumentException("At most 500 items can be carried over at once.");
        var candidates = await db.CoreWorkTasks.Where(x =>
                x.BoardId == input.BoardId &&
                x.SprintId == source.Id &&
                x.Status != WorkTaskStatus.Completed)
            .ToListAsync(cancellationToken);
        if (requestedIds is not null)
        {
            var availableIds = candidates.Select(x => x.Id).ToHashSet();
            if (!requestedIds.IsSubsetOf(availableIds))
                throw new ArgumentException(
                    "Every requested item must be incomplete and belong to the source sprint.");
            candidates = candidates.Where(x => requestedIds.Contains(x.Id)).ToList();
        }
        var now = DateTimeOffset.UtcNow;
        foreach (var item in candidates)
        {
            item.SprintId = target.Id;
            item.Revision++;
            item.UpdatedAt = now;
            AddActivity(
                organizationId, input.BoardId, item.Id, installation.Id,
                string.IsNullOrWhiteSpace(session.AgentId) ? "Agent" : session.AgentId,
                WorkSprintActions.CarryOver, "item.sprint.carried-over", grant,
                new { sourceSprintId = source.Id, targetSprintId = target.Id }, now);
        }
        source.Revision++;
        source.UpdatedAt = now;
        target.Revision++;
        target.UpdatedAt = now;
        var result = new Wire.WorkSprintCarryOver(
            source.Id, target.Id, candidates.Select(x => x.Id).ToList(),
            candidates.Sum(x => x.EstimatePoints ?? 0));
        AddSprintReceipt(
            organizationId, installation.Id, WorkSprintActions.CarryOver,
            input.IdempotencyKey, source.Id, result);
        await WorkSprintMetricsRecorder.RecordAsync(
            db, source.Id, "sprint.items.carried-over",
            now, cancellationToken);
        await WorkSprintMetricsRecorder.RecordAsync(
            db, target.Id, "sprint.items.carried-over",
            now, cancellationToken);
        await QueueRealtimeAsync(
            organizationId, input.BoardId, null, "sprint.items.carried-over",
            target.Revision, cancellationToken, sprintId: target.Id);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, input.BoardId,
            WorkSprintActions.CarryOver, grant,
            new
            {
                sourceSprintId = source.Id,
                targetSprintId = target.Id,
                result.ItemIds,
                result.CarriedPoints
            },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkSprintReport> ReadSprintReportAsync(
        Guid organizationId,
        Guid installationId,
        Wire.WorkBoardReference input,
        CancellationToken cancellationToken)
    {
        await RequireAsync(
            organizationId, installationId, WorkBoardActions.Read,
            input.BoardId, cancellationToken);
        var grant = await RequireAsync(
            organizationId, installationId, WorkSprintActions.ReadReports,
            input.BoardId, cancellationToken);
        if (!await db.WorkBoards.AsNoTracking().AnyAsync(x =>
                x.Id == input.BoardId && x.OrganizationId == organizationId,
                cancellationToken))
            throw new KeyNotFoundException("Board was not found.");
        var platformReport = await WorkSprintReportBuilder.BuildAsync(
            db, organizationId, input.BoardId, cancellationToken);
        var result = ToWireReport(platformReport);
        await WriteAuditAsync(
            organizationId, installationId, input.BoardId,
            WorkSprintActions.ReadReports, grant,
            new { result.CompletedSprintCount }, cancellationToken);
        return result;
    }

    private async Task<Wire.WorkBoardSummary> CreateBoardAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.CreateWorkBoardRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireCreateBoardAsync(
            organizationId, installation.Id, input.WorkstreamId, input.TeamId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        if (string.IsNullOrWhiteSpace(input.Name))
            throw new ArgumentException("Board name is required.");
        if (input.TeamId.HasValue && !await db.OrganizationTeams.AsNoTracking().AnyAsync(x =>
                x.Id == input.TeamId && x.OrganizationId == organizationId && x.ArchivedAt == null,
                cancellationToken))
            throw new ArgumentException("The selected team is not active in this organization.");
        var manager = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.AgentInstallationId == installation.Id && x.IsActive,
            cancellationToken) ?? throw new InvalidOperationException(
            "The agent installation must have an active organization-user identity before it can manage a board.");
        if (input.WorkstreamId.HasValue)
        {
            var workstream = await db.Workstreams.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == input.WorkstreamId && x.OrganizationId == organizationId, cancellationToken)
                ?? throw new ArgumentException("The selected Workstream does not exist in this organization.");
            var supervisor = await db.WorkstreamSupervisionAssignments.AsNoTracking().AnyAsync(x =>
                x.WorkstreamId == workstream.Id && x.SupervisorOrganizationUserId == manager.Id && x.EndsAt == null,
                cancellationToken);
            var teamAssignment = input.TeamId.HasValue && await db.WorkstreamTeamAssignments.AsNoTracking().AnyAsync(x =>
                x.WorkstreamId == workstream.Id && x.TeamId == input.TeamId && x.EndsAt == null, cancellationToken);
            if (workstream.AccountableManagerOrganizationUserId != manager.Id && !supervisor && !teamAssignment)
                throw new UnauthorizedAccessException("The caller does not manage, supervise, or belong to the assigned team for this Workstream.");
        }
        var replay = await ReplayAsync<Wire.WorkBoardSummary>(
            installation.Id, WorkBoardActions.Create, input.IdempotencyKey, cancellationToken);
        if (replay is not null) return replay;

        var now = DateTimeOffset.UtcNow;
        var profileKey = await RequireBoardProfileAsync(
            organizationId, input.WorkstreamId, input.ProfileKey, cancellationToken);
        // A studio lead may open the team's board before its project is approved. When the approved
        // project's delivery lead then asks for the project board, adopt that one board instead of
        // creating a second one.
        if (input.WorkstreamId.HasValue && input.TeamId.HasValue)
        {
            var adopted = await AdoptPreProjectBoardAsync(
                session, organizationId, installation, manager.Id, input, profileKey, grant, cancellationToken);
            if (adopted is not null) return adopted;
        }
        var board = new WorkBoard
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            TeamId = input.TeamId,
            WorkstreamId = input.WorkstreamId,
            ProfileKey = profileKey,
            ManagerOrganizationUserId = manager.Id,
            Key = await ResolveBoardKeyAsync(organizationId, input.Key, input.Name, cancellationToken),
            Name = input.Name.Trim(),
            Description = input.Description?.Trim() ?? string.Empty,
            CreatedAt = now,
            UpdatedAt = now,
            Columns =
            [
                NewColumn("To Do", WorkBoardColumnCategory.ToDo, 0),
                NewColumn("Done", WorkBoardColumnCategory.Done, 1)
            ]
        };
        var result = new Wire.WorkBoardSummary(
            board.Id, board.Name, board.Description, false, false, board.Revision,
            [WorkBoardActions.Create])
        {
            TeamId = board.TeamId,
            WorkstreamId = board.WorkstreamId,
            ManagerOrganizationUserId = board.ManagerOrganizationUserId,
            Key = board.Key,
            ProfileKey = board.ProfileKey
        };
        // A project board created here, rather than through project setup, starts with nobody enrolled. Give the
        // accountable manager and any earlier participants their board and project delivery access with it, so the
        // manager who just created the board can actually run delivery on it.
        await using var transaction = board.WorkstreamId.HasValue && db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var projectPolicy = new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, TimeProvider.System);
        if (board.WorkstreamId.HasValue) await projectPolicy.LockAsync(organizationId, cancellationToken);
        db.WorkBoards.Add(board);
        AddReceipt(
            organizationId, installation.Id, WorkBoardActions.Create,
            input.IdempotencyKey, board.Id, result);
        if (board.WorkstreamId.HasValue)
            await new CSweet.Infrastructure.Core.ProjectSetupService(db, TimeProvider.System, projectPolicy)
                .ReconcileProjectBoardAccessAsync(board, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, board.Id, WorkBoardActions.Create, grant,
            new { board.Id, board.Name, input.IdempotencyKey }, cancellationToken, session);
        return result;
    }

    /// <summary>
    /// Binds the team's single pre-project board to its newly approved project and hands it to the caller.
    /// Only an empty, unbound standard board of the same team whose current manager actively supervises the
    /// project qualifies. Anything ambiguous returns null so normal board creation continues unchanged.
    /// The caller has already passed the board-create authorization and Workstream relationship checks.
    /// </summary>
    private async Task<Wire.WorkBoardSummary?> AdoptPreProjectBoardAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Guid managerId,
        Wire.CreateWorkBoardRequest input,
        string profileKey,
        ScopedAuthorizationDecision grant,
        CancellationToken cancellationToken)
    {
        var workstreamId = input.WorkstreamId!.Value;
        var teamId = input.TeamId!.Value;
        if (await db.WorkBoards.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.WorkstreamId == workstreamId && x.ArchivedAt == null,
                cancellationToken))
            return null;
        var candidates = await db.WorkBoards.Where(x =>
                x.OrganizationId == organizationId && x.TeamId == teamId && x.WorkstreamId == null &&
                x.ArchivedAt == null && x.Kind == WorkBoardKind.Standard && x.ManagerOrganizationUserId != null)
            .Take(2).ToListAsync(cancellationToken);
        if (candidates.Count != 1) return null;
        var board = candidates[0];
        var previousManagerId = board.ManagerOrganizationUserId!.Value;
        if (!await db.WorkstreamSupervisionAssignments.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.WorkstreamId == workstreamId &&
                x.SupervisorOrganizationUserId == previousManagerId && x.EndsAt == null, cancellationToken))
            return null;
        // Work items are typed by the board profile. A board that already holds work keeps its profile,
        // so it is left alone and the project receives its own board.
        if (await db.CoreWorkTasks.AsNoTracking().AnyAsync(x => x.BoardId == board.Id, cancellationToken))
            return null;

        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var projectPolicy = new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, TimeProvider.System);
        await projectPolicy.LockAsync(organizationId, cancellationToken);
        board.WorkstreamId = workstreamId;
        board.ProfileKey = profileKey;
        board.ManagerOrganizationUserId = managerId;
        board.Name = input.Name.Trim();
        board.Description = input.Description?.Trim() ?? string.Empty;
        // The board holds no items yet, so the delivery lead's requested item key prefix can still apply.
        if (!string.IsNullOrWhiteSpace(input.Key))
            board.Key = await ResolveBoardKeyAsync(organizationId, input.Key, input.Name, cancellationToken);
        board.Revision++;
        board.UpdatedAt = DateTimeOffset.UtcNow;
        var result = new Wire.WorkBoardSummary(
            board.Id, board.Name, board.Description, board.IsDefault, false, board.Revision,
            [WorkBoardActions.Create])
        {
            TeamId = board.TeamId,
            WorkstreamId = board.WorkstreamId,
            ManagerOrganizationUserId = board.ManagerOrganizationUserId,
            Key = board.Key,
            ProfileKey = board.ProfileKey
        };
        AddReceipt(
            organizationId, installation.Id, WorkBoardActions.Create,
            input.IdempotencyKey, board.Id, result);
        await new CSweet.Infrastructure.Core.ProjectSetupService(db, TimeProvider.System, projectPolicy)
            .ReconcileProjectBoardAccessAsync(board, cancellationToken);
        await QueueRealtimeAsync(
            organizationId, board.Id, null, "board.configured", board.Revision, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, board.Id, WorkBoardActions.Create, grant,
            new { board.Id, board.Name, input.IdempotencyKey, adoptedPreProjectBoard = true, previousManagerId, workstreamId },
            cancellationToken, session);
        return result;
    }

    private async Task<string> RequireBoardProfileAsync(
        Guid organizationId, Guid? workstreamId, string profileKey, CancellationToken cancellationToken)
    {
        if (!workstreamId.HasValue) return PlatformWorkTypeCatalog.RequireProfile(profileKey).Key;
        var expected = await (from workstream in db.Workstreams.AsNoTracking()
                join profile in db.WorkstreamProfileDefinitions.AsNoTracking()
                    on new { Key = workstream.ProfileKey!, Version = workstream.ProfileVersion!.Value, Digest = workstream.ProfileDefinitionDigest! }
                    equals new { profile.Key, profile.Version, Digest = profile.DefinitionDigest }
                where workstream.OrganizationId == organizationId && workstream.Id == workstreamId.Value
                select profile.DefaultBoardProfileKey).SingleOrDefaultAsync(cancellationToken);
        if (expected is null || !string.Equals(expected, profileKey, StringComparison.Ordinal))
            throw new ArgumentException("The board profile must match the Workstream profile's declared default board profile.");
        return expected;
    }

    private async Task<Wire.WorkItemTypeCatalog> ReadWorkItemTypesAsync(
        Guid organizationId, Guid installationId, Wire.ReadWorkItemTypesRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.BoardId.HasValue) return PlatformWorkTypeCatalog.Read(request.BoardProfileKey);
        var board = await db.WorkBoards.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.Id == request.BoardId.Value, cancellationToken)
            ?? throw new KeyNotFoundException("The work board was not found.");
        var access = await authorization.AuthorizeAsync(organizationId, GrantSubjectKind.AgentInstallation,
            installationId, WorkItemActions.ReadTypes, GrantScopeKind.Board, board.Id, cancellationToken);
        if (!access.Allowed)
            throw new UnauthorizedAccessException("The installation does not have work-item type access for this board.");
        if (!board.WorkstreamId.HasValue) return PlatformWorkTypeCatalog.Read(board.ProfileKey);
        var profile = await (from workstream in db.Workstreams.AsNoTracking()
                join definition in db.WorkstreamProfileDefinitions.AsNoTracking()
                    on new { Key = workstream.ProfileKey!, Version = workstream.ProfileVersion!.Value, Digest = workstream.ProfileDefinitionDigest! }
                    equals new { definition.Key, definition.Version, Digest = definition.DefinitionDigest }
                where workstream.Id == board.WorkstreamId && definition.DefaultBoardProfileKey == board.ProfileKey
                select new { definition.DisplayName, definition.LifecyclePolicyKey, definition.DefinitionJson })
            .SingleOrDefaultAsync(cancellationToken);
        if (profile is null) return PlatformWorkTypeCatalog.Read(board.ProfileKey);
        var types = WorkstreamProfileWorkTypeCatalog.Read(profile.DefinitionJson, board.ProfileKey);
        return new Wire.WorkItemTypeCatalog(1,
            [new Wire.WorkBoardProfileDefinition(board.ProfileKey, profile.DisplayName,
                types.Select(x => x.Key).ToList(), profile.LifecyclePolicyKey)], types, []);
    }

    private async Task<ScopedAuthorizationDecision> RequireCreateBoardAsync(
        Guid organizationId,
        Guid installationId,
        Guid? workstreamId,
        Guid? teamId,
        CancellationToken cancellationToken)
    {
        var decision = await authorization.AuthorizeAsync(
            organizationId,
            GrantSubjectKind.AgentInstallation,
            installationId,
            WorkBoardActions.Create,
            workstreamId.HasValue ? GrantScopeKind.Workstream : teamId.HasValue ? GrantScopeKind.Team : GrantScopeKind.Organization,
            workstreamId ?? teamId,
            cancellationToken);
        if (decision.Allowed) return decision;
        // A team-scoped create grant covers its currently assigned workstream, not arbitrary workstreams.
        var now = DateTimeOffset.UtcNow;
        if (workstreamId.HasValue && teamId.HasValue &&
            await db.WorkstreamTeamAssignments.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.WorkstreamId == workstreamId && x.TeamId == teamId &&
                x.StartsAt <= now && x.EndsAt == null, cancellationToken) &&
            await (from member in db.TeamMemberships.AsNoTracking()
                   join employee in db.CoreOrganizationUsers.AsNoTracking() on member.OrganizationUserId equals employee.Id
                   where member.OrganizationId == organizationId && member.TeamId == teamId && member.EndedAt == null &&
                         employee.OrganizationId == organizationId && employee.AgentInstallationId == installationId && employee.IsActive
                   select member.Id).AnyAsync(cancellationToken))
        {
            decision = await authorization.AuthorizeAsync(organizationId, GrantSubjectKind.AgentInstallation,
                installationId, WorkBoardActions.Create, GrantScopeKind.Team, teamId, cancellationToken);
            if (decision.Allowed) return decision;
        }
        await WriteAuditAsync(
            organizationId,
            installationId,
            workstreamId ?? teamId,
            WorkBoardActions.Create,
            null,
            new { action = WorkBoardActions.Create, workstreamId, teamId },
            cancellationToken,
            outcome: "Denied");
        throw new UnauthorizedAccessException(
            workstreamId.HasValue
                ? "The installation does not have board-create access for the selected Workstream."
                : teamId.HasValue
                ? "The installation does not have board-create access for the selected team."
                : "The installation does not have organization board-create access.");
    }

    private async Task<Wire.WorkBoardSummary> ConfigureBoardAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.ConfigureWorkBoardRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireAsync(
            organizationId, installation.Id, WorkBoardActions.Configure,
            input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var replay = await ReplayAsync<Wire.WorkBoardSummary>(
            installation.Id, WorkBoardActions.Configure,
            input.IdempotencyKey, cancellationToken);
        if (replay is not null)
        {
            if (replay.Id != input.BoardId)
                throw new InvalidOperationException(
                    "The idempotency key was already used for a different board.");
            return replay;
        }

        var name = input.Name.Trim();
        var description = input.Description?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name) || name.Length > 160)
            throw new ArgumentException("Board name must be 1-160 characters.");

        var actorId = await db.CoreOrganizationUsers.AsNoTracking().Where(x =>
                x.OrganizationId == organizationId && x.AgentInstallationId == installation.Id && x.IsActive)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(cancellationToken)
            ?? throw new UnauthorizedAccessException(
                "The installation is not assigned to an active organization member.");
        var board = await db.WorkBoards.SingleOrDefaultAsync(x =>
                x.Id == input.BoardId && x.OrganizationId == organizationId, cancellationToken)
            ?? throw new KeyNotFoundException("Board was not found.");
        if (board.ManagerOrganizationUserId != actorId)
            throw new UnauthorizedAccessException(
                "Only the assigned board manager may configure board metadata.");
        if (board.ArchivedAt.HasValue)
            throw new InvalidOperationException(
                "Archived boards must be restored before their metadata can be configured.");
        if (board.Revision != input.ExpectedRevision)
            throw new DbUpdateConcurrencyException(
                $"Expected board revision {input.ExpectedRevision}, current revision is {board.Revision}.");

        board.Name = name;
        board.Description = description;
        board.Revision++;
        board.UpdatedAt = DateTimeOffset.UtcNow;
        var result = new Wire.WorkBoardSummary(
            board.Id, board.Name, board.Description, board.IsDefault,
            board.ArchivedAt.HasValue, board.Revision,
            [WorkBoardActions.Read, WorkBoardActions.Configure])
        {
            TeamId = board.TeamId,
            WorkstreamId = board.WorkstreamId,
            ManagerOrganizationUserId = board.ManagerOrganizationUserId,
            Key = board.Key,
            ProfileKey = board.ProfileKey
        };
        AddReceipt(
            organizationId, installation.Id, WorkBoardActions.Configure,
            input.IdempotencyKey, board.Id, result);
        await QueueRealtimeAsync(
            organizationId, board.Id, null, "board.configured", board.Revision,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, board.Id, WorkBoardActions.Configure, grant,
            new { board.Id, board.Name, board.Revision, input.IdempotencyKey },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkBoardDetail> ConfigureBoardColumnsAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.ConfigureWorkBoardColumnsRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireAsync(
            organizationId, installation.Id, WorkBoardActions.ConfigureColumns,
            input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var replay = await ReplayAsync<Wire.WorkBoardDetail>(
            installation.Id, WorkBoardActions.ConfigureColumns,
            input.IdempotencyKey, cancellationToken);
        if (replay is not null) return replay;

        var board = await db.WorkBoards.Include(x => x.Columns).SingleOrDefaultAsync(x =>
            x.Id == input.BoardId && x.OrganizationId == organizationId, cancellationToken)
            ?? throw new KeyNotFoundException("Board was not found.");
        if (board.ArchivedAt.HasValue)
            throw new InvalidOperationException(
                "Archived boards must be restored before their columns can be configured.");
        if (board.Revision != input.ExpectedRevision)
            throw new DbUpdateConcurrencyException(
                $"Expected board revision {input.ExpectedRevision}, current revision is {board.Revision}.");
        if (input.Columns.Count == 0)
            throw new ArgumentException("At least one board column is required.");

        var parsed = input.Columns.Select((column, position) =>
        {
            if (!Enum.TryParse<WorkBoardColumnCategory>(column.Category, true, out var category) ||
                !Enum.IsDefined(category))
                throw new ArgumentException("A board column category is invalid.");
            if (!Enum.TryParse<WorkBoardWipPolicy>(column.WipPolicy, true, out var wipPolicy) ||
                !Enum.IsDefined(wipPolicy))
                throw new ArgumentException("A board column WIP policy is invalid.");
            return new
            {
                column.Id,
                Name = column.Name.Trim(),
                Category = category,
                WipPolicy = wipPolicy,
                column.WipLimit,
                Position = position
            };
        }).ToList();
        if (parsed.Any(x => string.IsNullOrWhiteSpace(x.Name)))
            throw new ArgumentException("Every board column requires a name.");
        if (parsed.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != parsed.Count)
            throw new ArgumentException("Board column names must be unique.");
        if (!parsed.Any(x => x.Category == WorkBoardColumnCategory.ToDo) ||
            !parsed.Any(x => x.Category == WorkBoardColumnCategory.Done))
            throw new ArgumentException("A board requires at least one To Do column and one Done column.");
        if (parsed.Any(x => x.WipPolicy != WorkBoardWipPolicy.Disabled &&
                            (!x.WipLimit.HasValue || x.WipLimit <= 0)))
            throw new ArgumentException("Warning and hard WIP policies require a positive limit.");

        var requestedIds = parsed.Where(x => x.Id.HasValue).Select(x => x.Id!.Value).ToHashSet();
        if (requestedIds.Count != parsed.Count(x => x.Id.HasValue) ||
            requestedIds.Any(id => board.Columns.All(x => x.Id != id)))
            throw new ArgumentException(
                "A column identifier is duplicated or does not belong to this board.");
        var removed = board.Columns.Where(x => !requestedIds.Contains(x.Id)).ToList();
        var removedIds = removed.Select(x => x.Id).ToHashSet();
        if (removedIds.Count > 0 && await db.CoreWorkTasks.AnyAsync(x =>
                x.BoardId == board.Id && x.BoardColumnId.HasValue &&
                removedIds.Contains(x.BoardColumnId.Value), cancellationToken))
            throw new InvalidOperationException("Move all cards out of a column before removing it.");

        db.WorkBoardColumns.RemoveRange(removed);
        var configured = new List<WorkBoardColumn>();
        foreach (var value in parsed)
        {
            var column = value.Id.HasValue
                ? board.Columns.Single(x => x.Id == value.Id.Value)
                : new WorkBoardColumn { Id = Guid.NewGuid(), BoardId = board.Id };
            column.Name = value.Name;
            column.Category = value.Category;
            column.Position = value.Position;
            column.WipPolicy = value.WipPolicy;
            column.WipLimit = value.WipPolicy == WorkBoardWipPolicy.Disabled ? null : value.WipLimit;
            if (!value.Id.HasValue) db.WorkBoardColumns.Add(column);
            configured.Add(column);
        }
        board.Revision++;
        board.UpdatedAt = DateTimeOffset.UtcNow;

        var itemRows = await db.CoreWorkTasks.Include(x => x.StageAssignments).Include(x => x.Approvals)
            .Where(x => x.OrganizationId == organizationId && x.BoardId == board.Id && x.BoardColumnId != null)
            .OrderBy(x => x.BoardColumnId).ThenBy(x => x.BoardRank)
            .ToListAsync(cancellationToken);
        var items = new List<Wire.WorkItem>(itemRows.Count);
        foreach (var item in itemRows)
            items.Add(await ToAgentItemAsync(item, cancellationToken));
        var result = new Wire.WorkBoardDetail(
            new Wire.WorkBoardSummary(
                board.Id, board.Name, board.Description, board.IsDefault,
                board.ArchivedAt.HasValue, board.Revision,
                [WorkBoardActions.Read, WorkBoardActions.ConfigureColumns, WorkItemActions.Read])
            {
                TeamId = board.TeamId,
                WorkstreamId = board.WorkstreamId,
                ManagerOrganizationUserId = board.ManagerOrganizationUserId,
                Key = board.Key,
                ProfileKey = board.ProfileKey
            },
            configured.OrderBy(x => x.Position).Select(x => new Wire.WorkBoardColumn(
                x.Id, x.Name, x.Category.ToString(), x.Position,
                x.WipPolicy.ToString(), x.WipLimit)).ToList(),
            items);
        AddReceipt(
            organizationId, installation.Id, WorkBoardActions.ConfigureColumns,
            input.IdempotencyKey, board.Id, result);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, board.Id, WorkBoardActions.ConfigureColumns, grant,
            new { board.Id, board.Revision, columnCount = configured.Count, input.IdempotencyKey },
            cancellationToken, session);
        return result;
    }

    private async Task RequireResolutionOwnerAsync(WorkBoard board, Guid installationId,
        Wire.WorkItemPlanningSpecification? planning, CancellationToken cancellationToken)
    {
        if (EvidenceWriteScope.Read(planning?.Constraints)?.ResolutionOwnerId is not Guid owner) return;
        if (board.ManagerOrganizationUserId != owner || !await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(
            u => u.Id == owner && u.OrganizationId == board.OrganizationId && u.IsActive &&
                u.AgentInstallationId == installationId,cancellationToken))
            throw new UnauthorizedAccessException("Only the current resolution owner can publish shared contributions.");
    }

    private async Task<Wire.WorkItem> CreateItemAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.CreateWorkItemRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireAsync(
            organizationId, installation.Id, WorkItemActions.Create, input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        if (string.IsNullOrWhiteSpace(input.Title))
            throw new ArgumentException("Work item title is required.");
        ValidateDeclaredVerifications(input.Planning);
        if (!Enum.TryParse<WorkTaskPriority>(input.Priority, true, out var priority) ||
            !Enum.IsDefined(priority))
            throw new ArgumentException("Work item priority is invalid.");
        var replay = await ReplayAsync<Wire.WorkItem>(
            installation.Id, WorkItemActions.Create, input.IdempotencyKey, cancellationToken);
        if (replay is not null) return replay;

        var board = await db.WorkBoards
            .Include(x => x.Columns)
            .Include(x => x.OrchestrationPolicies).ThenInclude(x => x.Revisions).ThenInclude(x => x.Stages)
            .SingleOrDefaultAsync(x =>
                x.Id == input.BoardId &&
                x.OrganizationId == organizationId &&
                x.ArchivedAt == null, cancellationToken)
            ?? throw new KeyNotFoundException("Board was not found.");
        await RequireResolutionOwnerAsync(board,installation.Id,input.Planning,cancellationToken);
        var parentTypeKey = input.ParentItemId.HasValue
            ? await db.CoreWorkTasks.Where(x => x.Id == input.ParentItemId &&
                    x.OrganizationId == organizationId && x.BoardId == board.Id)
                .Select(x => x.TypeKey).SingleOrDefaultAsync(cancellationToken)
            : null;
        var type = await RequireWorkItemTypeAsync(board, input.TypeKey, parentTypeKey, cancellationToken);
        if (!Enum.TryParse<WorkItemKind>(type.Kind, true, out var kind) || !Enum.IsDefined(kind))
            throw new ArgumentException("The work type has an invalid base kind.");
        if (!string.IsNullOrWhiteSpace(input.Kind) &&
            !input.Kind.Equals(type.Kind, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(
                $"Work item kind '{input.Kind}' does not match type '{type.Key}' ({type.Kind}).");
        var column = input.ColumnId.HasValue
            ? board.Columns.SingleOrDefault(x => x.Id == input.ColumnId.Value)
            : board.Columns.OrderBy(x => x.Position)
                .FirstOrDefault(x => x.Category == WorkBoardColumnCategory.ToDo);
        if (column is null)
            throw new ArgumentException("The requested board column was not found.");
        await EnforceWipAsync(column, null, cancellationToken);
        if (input.ParentItemId.HasValue && !await db.CoreWorkTasks.AnyAsync(x =>
                x.Id == input.ParentItemId &&
                x.OrganizationId == organizationId &&
                x.BoardId == board.Id, cancellationToken))
            throw new ArgumentException("The parent work item must belong to the same board.");
        var executable = type.ExecutionMode == Wire.WorkItemExecutionModes.Executable;
        var deliveryReady = executable && input.Delivery is not null;
        if (executable && input.Planning is null && input.Delivery is null)
            throw new ArgumentException("Executable work items require a planning or delivery specification.");
        if (deliveryReady && !input.AccountableOrganizationUserId.HasValue)
            throw new ArgumentException("Delivery-ready work items require an accountable organization user.");
        if (input.AccountableOrganizationUserId.HasValue && !await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                x.Id == input.AccountableOrganizationUserId && x.OrganizationId == organizationId && x.IsActive,
                cancellationToken))
            throw new ArgumentException("The accountable organization user is not active.");
        var publishedRevisionId = board.OrchestrationPolicies.SingleOrDefault()?.PublishedRevisionId;
        var policyRevision = publishedRevisionId.HasValue
            ? board.OrchestrationPolicies.Single().Revisions.Single(x => x.Id == publishedRevisionId.Value)
            : null;
        var policyStages = policyRevision?.Stages.ToList() ?? [];
        ValidateStageAssignments(
            deliveryReady || input.StageAssignments.Count > 0,
            policyRevision?.InitialStageKey, policyStages, input.StageAssignments);
        await ValidateAssignmentEligibilityAsync(
            organizationId, board, input.StageAssignments, cancellationToken);
        if (input.Planning is not null &&
            (input.Planning.Requirements.Count == 0 || input.Planning.AcceptanceCriteria.Count == 0))
            throw new ArgumentException("The planning specification is incomplete.");
        if (input.Delivery is not null)
        {
            if ((input.Delivery.DeliveryKind == "Artifact" ? input.Delivery.RepositoryId != Guid.Empty || !string.IsNullOrEmpty(input.Delivery.BaseBranch) :
                    input.Delivery.DeliveryKind != "Code" || input.Delivery.RepositoryId == Guid.Empty || string.IsNullOrWhiteSpace(input.Delivery.BaseBranch)) ||
                input.Delivery.Requirements.Count == 0 ||
                input.Delivery.AcceptanceCriteria.Count == 0)
                throw new ArgumentException("The delivery specification is incomplete.");
            var dependencyCount = await db.CoreWorkTasks.CountAsync(x =>
                x.OrganizationId == organizationId &&
                x.BoardId == board.Id &&
                input.Delivery.DependencyItemIds.Contains(x.Id), cancellationToken);
            if (dependencyCount != input.Delivery.DependencyItemIds.Distinct().Count())
                throw new ArgumentException(
                    "Every delivery dependency must already exist on the same board.");
        }

        var normalized = await WorkItemMentionCodec.NormalizeAndValidateAsync(
            db, organizationId, input.Title, input.Description, input.Mentions,
            cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var item = new WorkTask
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            BoardId = board.Id,
            BoardColumnId = column.Id,
            ParentWorkTaskId = input.ParentItemId,
            AccountableOrganizationUserId = input.AccountableOrganizationUserId,
            IdentifierSequence = board.NextItemSequence,
            Identifier = $"{board.Key}-{board.NextItemSequence}",
            Kind = kind,
            TypeKey = type.Key,
            IsExecutable = executable,
            PlanningRevision = 1,
            Title = normalized.Title,
            Description = normalized.Description,
            StructuredMentionsJson = normalized.MentionsJson,
            Status = StatusFor(column.Category),
            Priority = priority,
            BoardRank = (await db.CoreWorkTasks
                .Where(x => x.BoardColumnId == column.Id)
                .MaxAsync(x => (long?)x.BoardRank, cancellationToken) ?? 0) + 1024,
            DueDate = input.DueDate,
            PlanningSpecificationJson = input.Planning is null ? null : JsonSerializer.Serialize(
                input.Planning.Workflow?.ProjectCompletionSource != null && board.WorkstreamId is Guid finalProject
                    ? await CSweet.Infrastructure.WorkManagement.WorkOutcomeService.WithApprovedCriteriaAsync(
                        db, organizationId, finalProject, input.Planning, cancellationToken)
                    : input.Planning, JsonOptions),
            ProposalCoordinationSessionId = input.ProposalProvenance?.CoordinationSessionId,
            ProposalArtifactDigest = input.ProposalProvenance?.ArtifactDigest,
            ProposalItemKey = input.ProposalProvenance?.ProposalItemKey,
            DeliverySpecificationJson = input.Delivery is null
                ? null
                : JsonSerializer.Serialize(input.Delivery, JsonOptions),
            IsQaTrackingDefect = input.Delivery?.IsQaTrackingDefect ?? false,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.CoreWorkTasks.Add(item);
        board.NextItemSequence++;
        foreach (var policyKey in type.RequiredApprovalPolicyKeys)
        {
            var verified = await VerifyProposalApprovalAsync(
                organizationId, board.Id, policyKey, input.ProposalProvenance, cancellationToken);
            var approval = new WorkItemApproval
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, BoardId = board.Id,
                WorkItemId = item.Id, PolicyKey = policyKey,
                Status = verified is null ? Wire.WorkItemApprovalStatuses.Pending : Wire.WorkItemApprovalStatuses.Approved,
                PlanningRevision = item.PlanningRevision,
                RequiredRoleCategory = "software-architect",
                ApproverEmployeeId = verified?.EmployeeId,
                ApproverInstallationId = verified?.InstallationId,
                ArtifactDigest = verified?.ArtifactDigest,
                CoordinationSessionId = verified?.SessionId,
                Rationale = verified is null ? null : "Verified Architect proposal provenance.",
                CreatedAt = now, UpdatedAt = now
            };
            item.Approvals.Add(approval);
        }
        foreach (var approval in item.Approvals.Where(x =>
                     x.Status == Wire.WorkItemApprovalStatuses.Pending))
            await QueueApprovalRequiredAsync(
                organizationId, board, item, approval, cancellationToken);
        foreach (var assignment in input.StageAssignments)
            db.WorkItemStageAssignments.Add(new WorkItemStageAssignment
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, BoardId = board.Id,
                WorkItemId = item.Id, StageKey = assignment.StageKey,
                PrincipalKind = Enum.Parse<WorkOrchestrationPrincipalKind>(assignment.PrincipalKind, true),
                OrganizationUserId = assignment.OrganizationUserId,
                AgentInstallationId = assignment.AgentInstallationId,
                PlatformAction = assignment.PlatformAction,
                RequirementsJson = assignment.Requirements is null
                    ? null
                    : JsonSerializer.Serialize(assignment.Requirements, JsonOptions),
                SelectionEvidenceJson = assignment.SelectionEvidence is null
                    ? null
                    : JsonSerializer.Serialize(assignment.SelectionEvidence, JsonOptions),
                CreatedAt = now
            });
        var dependencyIds = input.Planning?.DependencyItemIds ?? input.Delivery?.DependencyItemIds ?? [];
        if (dependencyIds.Count > 0)
        {
            var dependencyCount = await db.CoreWorkTasks.CountAsync(x =>
                x.OrganizationId == organizationId && x.BoardId == board.Id &&
                dependencyIds.Contains(x.Id), cancellationToken);
            if (dependencyCount != dependencyIds.Distinct().Count())
                throw new ArgumentException("Every planning dependency must already exist on the same board.");
            foreach (var dependencyId in dependencyIds.Distinct())
                db.WorkItemDependencies.Add(new WorkItemDependency
                {
                    WorkItemId = item.Id,
                    DependsOnWorkItemId = dependencyId
                });
        }
        AddActivity(
            organizationId, board.Id, item.Id, installation.Id,
            string.IsNullOrWhiteSpace(session.AgentId) ? "Agent" : session.AgentId,
            WorkItemActions.Create, "item.created", grant,
            new { columnId = column.Id }, now);
        var result = ToAgentItem(item);
        AddReceipt(
            organizationId, installation.Id, WorkItemActions.Create,
            input.IdempotencyKey, item.Id, result);
        await QueueRealtimeAsync(
            organizationId, board.Id, item.Id, "item.created",
            item.Revision, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, board.Id, WorkItemActions.Create, grant,
            new { boardId = board.Id, itemId = item.Id, item.Kind, input.IdempotencyKey },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkItem> FinalizeItemDeliveryAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.FinalizeWorkItemDeliveryRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireAsync(
            organizationId, installation.Id, WorkItemActions.FinalizeDelivery,
            input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var replay = await ReplayAsync<Wire.WorkItem>(
            installation.Id, WorkItemActions.FinalizeDelivery,
            input.IdempotencyKey, cancellationToken);
        if (replay is not null) return replay;

        var board = await db.WorkBoards
            .Include(x => x.OrchestrationPolicies).ThenInclude(x => x.Revisions).ThenInclude(x => x.Stages)
            .SingleOrDefaultAsync(x => x.Id == input.BoardId &&
                                       x.OrganizationId == organizationId &&
                                       x.ArchivedAt == null, cancellationToken)
            ?? throw new KeyNotFoundException("Board was not found.");
        var item = await db.CoreWorkTasks
            .Include(x => x.StageAssignments)
            .Include(x => x.Approvals)
            .SingleOrDefaultAsync(x => x.Id == input.ItemId &&
                                       x.BoardId == input.BoardId &&
                                       x.OrganizationId == organizationId,
                cancellationToken)
            ?? throw new KeyNotFoundException("Work item was not found.");
        EnsureRequiredApprovals(item);
        if (!item.IsExecutable)
            throw new ArgumentException("Container work items do not have executable delivery specifications.");
        if (item.Revision != input.ExpectedRevision)
            throw new DbUpdateConcurrencyException("The work item changed before delivery finalization.");
        var activeExecution = await db.WorkSprintExecutions
            .Include(x => x.Items).ThenInclude(x => x.Stages).ThenInclude(x => x.Attempts)
            .SingleOrDefaultAsync(x => x.OrganizationId == organizationId && x.BoardId == board.Id &&
                (x.Status == WorkSprintExecutionStatus.Active || x.Status == WorkSprintExecutionStatus.Paused) &&
                x.Items.Any(i => i.WorkItemId == item.Id), cancellationToken);
        if (board.ManagerOrganizationUserId is { } managerId &&
            !await db.CoreOrganizationUsers.AnyAsync(x => x.Id == managerId && x.OrganizationId == organizationId &&
                x.IsActive && x.AgentInstallationId == installation.Id, cancellationToken))
            throw new UnauthorizedAccessException("Only the board manager may finalize or change stage assignments.");
        if (activeExecution is not null)
        {
            if (board.ManagerOrganizationUserId is null)
                throw new UnauthorizedAccessException("Active assignment recovery requires an assigned board manager.");
            ValidateActiveAssignmentRepair(activeExecution, item, input);
            foreach (var assignment in input.StageAssignments.Where(a => a.AgentInstallationId.HasValue &&
                         !IsStartedAssignment(activeExecution.Items.Single(i => i.WorkItemId == item.Id), a.StageKey)))
            {
                if (!await db.AgentInstallations.AnyAsync(x => x.Id == assignment.AgentInstallationId &&
                        x.BusinessId == organizationId.ToString() && x.IsEnabled && x.RevisionStatus == PluginRevisionStatus.Active, cancellationToken) ||
                    !await db.CoreOrganizationUsers.AnyAsync(x => x.OrganizationId == organizationId && x.IsActive &&
                        x.AgentInstallationId == assignment.AgentInstallationId && x.Id == assignment.OrganizationUserId, cancellationToken))
                    throw new ArgumentException($"Stage '{assignment.StageKey}' requires an exact active employee installation in this organization.");
                if (board.TeamId.HasValue && (assignment.Requirements is null || assignment.SelectionEvidence is null))
                    throw new ArgumentException($"Stage '{assignment.StageKey}' requires current role and team selection evidence.");
            }
        }
        var planning = DeserializeJson<Wire.WorkItemPlanningSpecification>(
            item.PlanningSpecificationJson)
            ?? throw new InvalidOperationException("The work item has no planning specification to finalize.");
        if ((input.Delivery.DeliveryKind == "Artifact" ? input.Delivery.RepositoryId != Guid.Empty || !string.IsNullOrEmpty(input.Delivery.BaseBranch) :
                input.Delivery.DeliveryKind != "Code" || input.Delivery.RepositoryId == Guid.Empty || string.IsNullOrWhiteSpace(input.Delivery.BaseBranch)) ||
            input.Delivery.Requirements.Count == 0 ||
            input.Delivery.AcceptanceCriteria.Count == 0)
            throw new ArgumentException("Repository, base branch, requirements, and acceptance criteria are required.");
        if (!planning.Requirements.SequenceEqual(input.Delivery.Requirements, StringComparer.Ordinal) ||
            !planning.AcceptanceCriteria.SequenceEqual(input.Delivery.AcceptanceCriteria, StringComparer.Ordinal) ||
            !(planning.Constraints ?? []).SequenceEqual(input.Delivery.Constraints ?? [], StringComparer.Ordinal) ||
            !planning.DependencyItemIds.Order().SequenceEqual(input.Delivery.DependencyItemIds.Order()))
            throw new ArgumentException("Delivery finalization must preserve the approved planning requirements, acceptance criteria, constraints, and dependencies.");
        if (!await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                x.Id == input.AccountableOrganizationUserId &&
                x.OrganizationId == organizationId && x.IsActive, cancellationToken))
            throw new ArgumentException("The accountable organization user is not active.");

        var publishedRevisionId = activeExecution?.PolicyRevisionId ?? board.OrchestrationPolicies.SingleOrDefault()?.PublishedRevisionId
            ?? throw new InvalidOperationException(
                "Publish an orchestration policy before finalizing executable work.");
        var policyRevision = board.OrchestrationPolicies.Single().Revisions
            .Single(x => x.Id == publishedRevisionId);
        var policyStages = policyRevision.Stages.ToList();
        ValidateStageAssignments(
            true, policyRevision.InitialStageKey, policyStages, input.StageAssignments);
        await ValidateAssignmentEligibilityAsync(
            organizationId, board, input.StageAssignments.Where(a => activeExecution is null ||
                !IsStartedAssignment(activeExecution.Items.Single(i => i.WorkItemId == item.Id), a.StageKey)).ToArray(), cancellationToken);

        item.AccountableOrganizationUserId = input.AccountableOrganizationUserId;
        item.DeliverySpecificationJson = JsonSerializer.Serialize(input.Delivery, JsonOptions);
        item.IsQaTrackingDefect = input.Delivery.IsQaTrackingDefect;
        item.Revision++;
        item.UpdatedAt = DateTimeOffset.UtcNow;
        db.WorkItemStageAssignments.RemoveRange(item.StageAssignments);
        item.StageAssignments.Clear();
        foreach (var assignment in input.StageAssignments)
        {
            var entity = new WorkItemStageAssignment
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, BoardId = board.Id,
                WorkItemId = item.Id, StageKey = assignment.StageKey,
                PrincipalKind = Enum.Parse<WorkOrchestrationPrincipalKind>(assignment.PrincipalKind, true),
                OrganizationUserId = assignment.OrganizationUserId,
                AgentInstallationId = assignment.AgentInstallationId,
                PlatformAction = assignment.PlatformAction,
                RequirementsJson = assignment.Requirements is null
                    ? null
                    : JsonSerializer.Serialize(assignment.Requirements, JsonOptions),
                SelectionEvidenceJson = assignment.SelectionEvidence is null
                    ? null
                    : JsonSerializer.Serialize(assignment.SelectionEvidence, JsonOptions),
                CreatedAt = item.UpdatedAt
            };
            item.StageAssignments.Add(entity);
            db.Entry(entity).State = EntityState.Added;
        }
        if (activeExecution is not null)
            ReconcileAssignmentRepair(activeExecution, item, input.StageAssignments, installation.Id, input.IdempotencyKey);

        var result = ToAgentItem(item);
        AddActivity(
            organizationId, board.Id, item.Id, installation.Id,
            string.IsNullOrWhiteSpace(session.AgentId) ? "Agent" : session.AgentId,
            WorkItemActions.FinalizeDelivery, "item.delivery.finalized", grant,
            new { input.Delivery.RepositoryId, input.Delivery.BaseBranch }, item.UpdatedAt);
        AddReceipt(
            organizationId, installation.Id, WorkItemActions.FinalizeDelivery,
            input.IdempotencyKey, item.Id, result);
        await QueueRealtimeAsync(
            organizationId, board.Id, item.Id, "item.delivery.finalized",
            item.Revision, cancellationToken);
        if (board.WorkstreamId is { } workstreamId)
        {
            // Persist the wake hint atomically with delivery; consumers re-read current state.
            var wake = new Wire.GenericResourceEvent(Guid.NewGuid(), item.UpdatedAt,
                new(organizationId, workstreamId, board.TeamId, board.Id, item.Id,
                    null, null, Guid.NewGuid(), null, null),
                "WorkItem", item.Id, item.Revision, item.TypeKey, "delivery.finalized",
                JsonSerializer.SerializeToElement(new { boardId = board.Id, itemId = item.Id }, JsonOptions));
            db.AgentPlatformEventOutbox.Add(new AgentPlatformEventOutboxItem
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId,
                EventType = Wire.WorkstreamEventNames.WorkItemChangedV1,
                DataJson = JsonSerializer.Serialize(wake, JsonOptions),
                IdempotencyKey = $"delivery-finalized:{item.Id:N}:{item.Revision}",
                Status = AgentPlatformEventOutboxStatus.Pending,
                NextAttemptAt = item.UpdatedAt, OccurredAt = item.UpdatedAt
            });
        }
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, board.Id,
            WorkItemActions.FinalizeDelivery, grant,
            new { boardId = board.Id, itemId = item.Id, input.Delivery.RepositoryId,
                  input.Delivery.BaseBranch, input.IdempotencyKey },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkItem> ReviseItemPlanningAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.ReviseWorkItemPlanningRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireAsync(
            organizationId, installation.Id, WorkItemActions.RevisePlanning,
            input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var replay = await ReplayAsync<Wire.WorkItem>(
            installation.Id, WorkItemActions.RevisePlanning, input.IdempotencyKey, cancellationToken);
        if (replay is not null) return replay;
        if (string.IsNullOrWhiteSpace(input.Title) || input.Planning.Requirements.Count == 0 ||
            input.Planning.AcceptanceCriteria.Count == 0)
            throw new ArgumentException("Title, requirements, and acceptance criteria are required.");

        var board = await db.WorkBoards.Include(x => x.OrchestrationPolicies).ThenInclude(x => x.Revisions).ThenInclude(x => x.Stages).SingleOrDefaultAsync(x =>
            x.Id == input.BoardId && x.OrganizationId == organizationId && x.ArchivedAt == null,
            cancellationToken) ?? throw new KeyNotFoundException("Board was not found.");
        await RequireResolutionOwnerAsync(board,installation.Id,input.Planning,cancellationToken);
        var item = await db.CoreWorkTasks
            .Include(x => x.StageAssignments)
            .Include(x => x.Approvals)
            .Include(x => x.Dependencies)
            .SingleOrDefaultAsync(x => x.Id == input.ItemId && x.BoardId == input.BoardId &&
                x.OrganizationId == organizationId, cancellationToken)
            ?? throw new KeyNotFoundException("Work item was not found.");
        if (item.Revision != input.ExpectedRevision ||
            item.PlanningRevision != input.ExpectedPlanningRevision)
            throw new DbUpdateConcurrencyException("The work item planning changed before this revision was applied.");
        if (await db.WorkItemExecutions.AnyAsync(x => x.WorkItemId == item.Id &&
                (x.SprintExecution!.Status == WorkSprintExecutionStatus.Active ||
                 x.SprintExecution.Status == WorkSprintExecutionStatus.Paused), cancellationToken))
            throw new InvalidOperationException("Executing work planning is immutable.");

        var parentTypeKey = input.ParentItemId.HasValue
            ? await db.CoreWorkTasks.Where(x => x.Id == input.ParentItemId && x.BoardId == board.Id)
                .Select(x => x.TypeKey).SingleOrDefaultAsync(cancellationToken)
            : null;
        _ = await RequireWorkItemTypeAsync(board, item.TypeKey, parentTypeKey, cancellationToken);
        var dependencyIds = input.Planning.DependencyItemIds.Distinct().ToList();
        if (dependencyIds.Contains(item.Id))
            throw new ArgumentException("A work item cannot depend on itself.");
        if (await db.CoreWorkTasks.CountAsync(x => x.BoardId == board.Id &&
                dependencyIds.Contains(x.Id), cancellationToken) != dependencyIds.Count)
            throw new ArgumentException("Every planning dependency must exist on the same board.");

        if (input.StageAssignments is not null)
        {
            if (board.ManagerOrganizationUserId is { } managerId &&
                !await db.CoreOrganizationUsers.AnyAsync(x => x.Id == managerId && x.OrganizationId == organizationId &&
                    x.IsActive && x.AgentInstallationId == installation.Id, cancellationToken))
                throw new UnauthorizedAccessException("Only the board manager may revise stage assignments.");
            var policy = board.OrchestrationPolicies.SingleOrDefault();
            var published = policy?.Revisions.SingleOrDefault(x => x.Id == policy.PublishedRevisionId);
            ValidateStageAssignments(item.IsExecutable && input.StageAssignments.Count > 0,
                published?.InitialStageKey, published?.Stages.ToList() ?? [], input.StageAssignments);
            foreach (var assignment in input.StageAssignments)
            {
                var recommendation = input.Planning.DelegationRecommendations.SingleOrDefault(x => x.StageKey == assignment.StageKey);
                if (recommendation is not null && (assignment.Requirements is not { } requirements ||
                    requirements.RequiredRoleKey != recommendation.RequiredRoleKey ||
                    !recommendation.RequiredSpecializationKeys.All(requirements.RequiredSpecializationKeys.Contains) ||
                    !recommendation.RequiredCapabilityKeys.All(requirements.RequiredCapabilityKeys.Contains)))
                    throw new ArgumentException("Assignment must satisfy the ticket's explicit delegation requirements.");
            }
            await ValidateAssignmentEligibilityAsync(organizationId, board, input.StageAssignments, cancellationToken);
            if (input.AccountableOrganizationUserId.HasValue && !await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                    x.Id == input.AccountableOrganizationUserId && x.OrganizationId == organizationId && x.IsActive, cancellationToken))
                throw new ArgumentException("The accountable organization user is not active.");
            if (input.AccountableOrganizationUserId.HasValue && !input.StageAssignments.Any(x => x.OrganizationUserId == input.AccountableOrganizationUserId))
                throw new ArgumentException("The accountable owner must match an eligible stage assignment.");
        }

        var now = DateTimeOffset.UtcNow;
        if (input.StageAssignments is not null)
        {
            db.WorkItemStageAssignments.RemoveRange(item.StageAssignments);
            item.StageAssignments.Clear();
            foreach (var assignment in input.StageAssignments)
            {
                var entity = new WorkItemStageAssignment
                {
                    Id = Guid.NewGuid(), OrganizationId = organizationId, BoardId = board.Id,
                    WorkItemId = item.Id, StageKey = assignment.StageKey,
                    PrincipalKind = Enum.Parse<WorkOrchestrationPrincipalKind>(assignment.PrincipalKind, true),
                    OrganizationUserId = assignment.OrganizationUserId, AgentInstallationId = assignment.AgentInstallationId,
                    PlatformAction = assignment.PlatformAction,
                    RequirementsJson = assignment.Requirements is null ? null : JsonSerializer.Serialize(assignment.Requirements, JsonOptions),
                    SelectionEvidenceJson = assignment.SelectionEvidence is null ? null : JsonSerializer.Serialize(assignment.SelectionEvidence, JsonOptions),
                    CreatedAt = now
                };
                item.StageAssignments.Add(entity);
                db.Entry(entity).State = EntityState.Added;
            }
            item.AccountableOrganizationUserId = input.AccountableOrganizationUserId;
        }
        ValidateDeclaredVerifications(input.Planning);
        item.Title = input.Title.Trim();
        item.Description = input.Description?.Trim() ?? string.Empty;
        item.ParentWorkTaskId = input.ParentItemId;
        item.PlanningSpecificationJson = JsonSerializer.Serialize(input.Planning, JsonOptions);
        item.ProposalCoordinationSessionId = input.ProposalProvenance?.CoordinationSessionId;
        item.ProposalArtifactDigest = input.ProposalProvenance?.ArtifactDigest;
        item.ProposalItemKey = input.ProposalProvenance?.ProposalItemKey;
        item.PlanningRevision++;
        item.Revision++;
        item.UpdatedAt = now;
        db.WorkItemDependencies.RemoveRange(item.Dependencies);
        foreach (var dependencyId in dependencyIds)
            db.WorkItemDependencies.Add(new WorkItemDependency
            {
                WorkItemId = item.Id,
                DependsOnWorkItemId = dependencyId
            });

        foreach (var approval in item.Approvals)
        {
            var verified = await VerifyProposalApprovalAsync(
                organizationId, board.Id, approval.PolicyKey,
                input.ProposalProvenance, cancellationToken);
            approval.Status = verified is null
                ? Wire.WorkItemApprovalStatuses.Pending
                : Wire.WorkItemApprovalStatuses.Approved;
            approval.PlanningRevision = item.PlanningRevision;
            approval.ApproverEmployeeId = verified?.EmployeeId;
            approval.ApproverInstallationId = verified?.InstallationId;
            approval.ArtifactDigest = verified?.ArtifactDigest;
            approval.CoordinationSessionId = verified?.SessionId;
            approval.Rationale = verified is null ? null : "Verified Architect proposal provenance.";
            approval.ManagerWaiverSource = null;
            approval.UpdatedAt = now;
            if (verified is null)
                await QueueApprovalRequiredAsync(organizationId, board, item, approval, cancellationToken);
        }

        AddActivity(organizationId, board.Id, item.Id, installation.Id,
            string.IsNullOrWhiteSpace(session.AgentId) ? "Agent" : session.AgentId,
            WorkItemActions.RevisePlanning, "item.planning.revised", grant,
            new { item.PlanningRevision }, now);
        var result = ToAgentItem(item);
        AddReceipt(organizationId, installation.Id, WorkItemActions.RevisePlanning,
            input.IdempotencyKey, item.Id, result);
        await QueueRealtimeAsync(organizationId, board.Id, item.Id,
            "item.planning.revised", item.Revision, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(organizationId, installation.Id, board.Id,
            WorkItemActions.RevisePlanning, grant,
            new { item.Id, item.PlanningRevision, input.IdempotencyKey }, cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkItemApproval> DecideItemApprovalAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.DecideWorkItemApprovalRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireAsync(
            organizationId, installation.Id, WorkItemActions.DecideApproval,
            input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        if (!Wire.WorkItemApprovalStatuses.All.Contains(input.Decision) ||
            input.Decision == Wire.WorkItemApprovalStatuses.Pending)
            throw new ArgumentException("Approval decision must be Approved, ChangesRequested, or Waived.");
        var replay = await ReplayAsync<Wire.WorkItemApproval>(
            installation.Id, WorkItemActions.DecideApproval, input.IdempotencyKey, cancellationToken);
        if (replay is not null) return replay;

        var board = await db.WorkBoards.SingleOrDefaultAsync(x => x.Id == input.BoardId &&
            x.OrganizationId == organizationId, cancellationToken)
            ?? throw new KeyNotFoundException("Board was not found.");
        var employeeId = await db.CoreOrganizationUsers.AsNoTracking().Where(x =>
                x.OrganizationId == organizationId && x.AgentInstallationId == installation.Id && x.IsActive)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(cancellationToken)
            ?? throw new UnauthorizedAccessException("The installation is not an active employee.");
        var item = await db.CoreWorkTasks.Include(x => x.Approvals).SingleOrDefaultAsync(x =>
            x.Id == input.ItemId && x.BoardId == input.BoardId && x.OrganizationId == organizationId,
            cancellationToken) ?? throw new KeyNotFoundException("Work item was not found.");
        if (item.PlanningRevision != input.ExpectedPlanningRevision)
            throw new DbUpdateConcurrencyException("The approval references a stale planning revision.");
        var approval = item.Approvals.SingleOrDefault(x => x.PolicyKey == input.PolicyKey)
            ?? throw new ArgumentException("The requested approval policy is not required by this work item.");

        if (input.Decision == Wire.WorkItemApprovalStatuses.Waived)
        {
            if (board.ManagerOrganizationUserId != employeeId || string.IsNullOrWhiteSpace(input.ManagerWaiverSource))
                throw new UnauthorizedAccessException("Only the board manager may record an explicit governed waiver.");
        }
        else if (!await InstallationDeclaresRoleAsync(
                     installation.Id, approval.RequiredRoleCategory, cancellationToken))
        {
            throw new UnauthorizedAccessException(
                $"This decision requires role category '{approval.RequiredRoleCategory}'.");
        }

        var now = DateTimeOffset.UtcNow;
        approval.Status = input.Decision;
        approval.PlanningRevision = item.PlanningRevision;
        approval.ApproverEmployeeId = employeeId;
        approval.ApproverInstallationId = installation.Id;
        approval.CoordinationSessionId = input.CoordinationSessionId;
        approval.ArtifactDigest = input.ArtifactDigest;
        approval.Rationale = input.Rationale?.Trim();
        approval.ManagerWaiverSource = input.Decision == Wire.WorkItemApprovalStatuses.Waived
            ? input.ManagerWaiverSource : null;
        approval.UpdatedAt = now;
        AddActivity(organizationId, board.Id, item.Id, installation.Id,
            string.IsNullOrWhiteSpace(session.AgentId) ? "Agent" : session.AgentId,
            WorkItemActions.DecideApproval, "item.approval.decided", grant,
            new { approval.PolicyKey, approval.Status, item.PlanningRevision }, now);
        var result = ToApprovalContract(approval);
        AddReceipt(organizationId, installation.Id, WorkItemActions.DecideApproval,
            input.IdempotencyKey, approval.Id, result);
        db.AgentPlatformEventOutbox.Add(new AgentPlatformEventOutboxItem
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId,
            EventType = Wire.WorkItemEvents.ApprovalDecided,
            DataJson = JsonSerializer.Serialize(new Wire.WorkItemApprovalDecidedEvent(
                board.Id, item.Id, item.TypeKey, approval.PolicyKey, approval.Status,
                item.PlanningRevision, employeeId, installation.Id, approval.Rationale), JsonOptions),
            IdempotencyKey = $"work-approval-decided:{item.Id:N}:{approval.PolicyKey}:{item.PlanningRevision}:{approval.Status}",
            Status = AgentPlatformEventOutboxStatus.Pending,
            NextAttemptAt = now, OccurredAt = now
        });
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(organizationId, installation.Id, board.Id,
            WorkItemActions.DecideApproval, grant,
            new { item.Id, approval.PolicyKey, approval.Status, input.IdempotencyKey },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkItemComment> CommentItemAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.CommentOnWorkItemRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireForItemAsync(
            organizationId, installation.Id, WorkItemActions.Comment,
            input.BoardId, input.ItemId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        if (string.IsNullOrWhiteSpace(input.Body))
            throw new ArgumentException("Comment body is required.");
        var replay = await ReplayAsync<Wire.WorkItemComment>(
            installation.Id, WorkItemActions.Comment, input.IdempotencyKey, cancellationToken);
        if (replay is not null)
        {
            if (replay.WorkItemId != input.ItemId)
                throw new InvalidOperationException(
                    "The idempotency key was already used for a different work item comment.");
            return replay;
        }

        var item = await db.CoreWorkTasks.SingleOrDefaultAsync(x =>
            x.Id == input.ItemId &&
            x.OrganizationId == organizationId &&
            x.BoardId == input.BoardId, cancellationToken)
            ?? throw new KeyNotFoundException("Work item was not found.");
        var now = DateTimeOffset.UtcNow;
        var comment = new WorkItemComment
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            WorkItemId = item.Id,
            AuthorKind = GrantSubjectKind.AgentInstallation,
            AuthorSubjectId = installation.Id,
            AuthorDisplayName = string.IsNullOrWhiteSpace(session.AgentId)
                ? "Agent"
                : session.AgentId,
            Body = input.Body.Trim(),
            Kind = input.Kind?.Trim(),
            CoordinationSessionId = input.CoordinationSessionId,
            CausationId = input.CausationId?.Trim(),
            ArtifactDigest = input.ArtifactDigest?.Trim(),
            IdempotencyKey = input.IdempotencyKey,
            CreatedAt = now
        };
        var result = new Wire.WorkItemComment(
            comment.Id, comment.WorkItemId, comment.AuthorKind.ToString(),
            comment.AuthorSubjectId, comment.AuthorDisplayName, comment.Body,
            comment.Revision, comment.CreatedAt, comment.EditedAt)
        {
            Kind = comment.Kind,
            CoordinationSessionId = comment.CoordinationSessionId,
            CausationId = comment.CausationId,
            ArtifactDigest = comment.ArtifactDigest
        };
        db.WorkItemComments.Add(comment);
        comment.AuthorDisplayName = await db.CoreOrganizationUsers.Where(u => u.OrganizationId == organizationId &&
            u.AgentInstallationId == installation.Id && u.IsActive).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken) ?? comment.AuthorDisplayName;
        result = result with { AuthorDisplayName = comment.AuthorDisplayName };
        await WorkItemDiscussion.QueueAsync(db, input.BoardId, comment, "comment.created", cancellationToken);
        AddActivity(
            organizationId, input.BoardId, item.Id, installation.Id,
            comment.AuthorDisplayName, WorkItemActions.Comment, "comment.created",
            grant, new { commentId = comment.Id }, now);
        AddReceipt(
            organizationId, installation.Id, WorkItemActions.Comment,
            input.IdempotencyKey, comment.Id, result);
        await QueueRealtimeAsync(
            organizationId, input.BoardId, item.Id, "comment.created",
            item.Revision, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (comment.Kind == "discussion.reply") WorkItemDiscussion.SignalOrchestration();
        await WriteAuditAsync(
            organizationId, installation.Id, input.BoardId, WorkItemActions.Comment,
            grant, new { itemId = item.Id, commentId = comment.Id, input.IdempotencyKey },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkItemComment> UpdateCommentAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.UpdateWorkItemCommentRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireForItemAsync(
            organizationId, installation.Id, WorkItemActions.UpdateComment,
            input.BoardId, input.ItemId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        if (string.IsNullOrWhiteSpace(input.Body))
            throw new ArgumentException("Comment body is required.");
        var replay = await ReplayAsync<Wire.WorkItemComment>(
            installation.Id, WorkItemActions.UpdateComment, input.IdempotencyKey, cancellationToken);
        if (replay is not null)
        {
            if (replay.Id != input.CommentId)
                throw new InvalidOperationException(
                    "The idempotency key was already used for a different work item comment.");
            return replay;
        }

        var comment = await RequireOwnCommentAsync(
            organizationId, input.BoardId, input.ItemId, input.CommentId, installation.Id, cancellationToken);
        if (comment.DeletedAt is not null)
            throw new InvalidOperationException("A deleted comment cannot be edited.");
        RequireCommentRevision(comment.Revision, input.ExpectedRevision);

        var now = DateTimeOffset.UtcNow;
        comment.Body = input.Body.Trim();
        comment.EditedAt = now;
        comment.Revision++;
        var result = ToAgentComment(comment);
        AddActivity(
            organizationId, input.BoardId, input.ItemId, installation.Id,
            comment.AuthorDisplayName, WorkItemActions.UpdateComment, "comment.updated",
            grant, new { commentId = comment.Id, comment.Revision }, now, input.IdempotencyKey);
        AddReceipt(
            organizationId, installation.Id, WorkItemActions.UpdateComment,
            input.IdempotencyKey, comment.Id, result);
        await QueueRealtimeAsync(
            organizationId, input.BoardId, input.ItemId, "comment.updated",
            comment.Revision, cancellationToken);
        await WorkItemDiscussion.QueueAsync(db, input.BoardId, comment, "comment.updated", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, input.BoardId, WorkItemActions.UpdateComment,
            grant, new { itemId = input.ItemId, commentId = comment.Id, input.IdempotencyKey },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.DeleteWorkItemCommentResult> DeleteCommentAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.DeleteWorkItemCommentRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireForItemAsync(
            organizationId, installation.Id, WorkItemActions.DeleteComment,
            input.BoardId, input.ItemId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var replay = await ReplayAsync<Wire.DeleteWorkItemCommentResult>(
            installation.Id, WorkItemActions.DeleteComment, input.IdempotencyKey, cancellationToken);
        if (replay is not null)
        {
            if (replay.CommentId != input.CommentId)
                throw new InvalidOperationException(
                    "The idempotency key was already used for a different work item comment.");
            return replay;
        }

        var comment = await RequireOwnCommentAsync(
            organizationId, input.BoardId, input.ItemId, input.CommentId, installation.Id, cancellationToken);
        if (comment.DeletedAt is not null)
            throw new InvalidOperationException("The comment is already deleted.");
        RequireCommentRevision(comment.Revision, input.ExpectedRevision);

        var now = DateTimeOffset.UtcNow;
        comment.DeletedAt = now;
        comment.Revision++;
        var result = new Wire.DeleteWorkItemCommentResult(
            comment.Id, comment.WorkItemId, comment.Revision, now);
        AddActivity(
            organizationId, input.BoardId, input.ItemId, installation.Id,
            comment.AuthorDisplayName, WorkItemActions.DeleteComment, "comment.deleted",
            grant, new { commentId = comment.Id, comment.Revision }, now, input.IdempotencyKey);
        AddReceipt(
            organizationId, installation.Id, WorkItemActions.DeleteComment,
            input.IdempotencyKey, comment.Id, result);
        await QueueRealtimeAsync(
            organizationId, input.BoardId, input.ItemId, "comment.deleted",
            comment.Revision, cancellationToken);
        await WorkItemDiscussion.QueueAsync(db, input.BoardId, comment, "comment.deleted", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, input.BoardId, WorkItemActions.DeleteComment,
            grant, new { itemId = input.ItemId, commentId = comment.Id, input.IdempotencyKey },
            cancellationToken, session);
        return result;
    }

    /// <summary>
    /// Loads the exact comment on the granted work item and refuses any comment this installation
    /// did not author, so comment mutation authority can never reach another subject's words.
    /// </summary>
    private async Task<WorkItemComment> RequireOwnCommentAsync(
        Guid organizationId,
        Guid boardId,
        Guid itemId,
        Guid commentId,
        Guid installationId,
        CancellationToken cancellationToken)
    {
        if (!await db.CoreWorkTasks.AsNoTracking().AnyAsync(x =>
                x.Id == itemId && x.OrganizationId == organizationId && x.BoardId == boardId,
                cancellationToken))
            throw new KeyNotFoundException("Work item was not found.");
        var comment = await db.WorkItemComments.SingleOrDefaultAsync(x =>
            x.Id == commentId && x.OrganizationId == organizationId && x.WorkItemId == itemId,
            cancellationToken)
            ?? throw new KeyNotFoundException("Work item comment was not found.");
        if (comment.AuthorKind != GrantSubjectKind.AgentInstallation ||
            comment.AuthorSubjectId != installationId)
            throw new UnauthorizedAccessException(
                "An agent may only change comments its own installation created.");
        return comment;
    }

    private static void RequireCommentRevision(long current, long expected)
    {
        if (current != expected)
            throw new DbUpdateConcurrencyException(
                $"Expected comment revision {expected}, current revision is {current}.");
    }

    private static Wire.WorkItemComment ToAgentComment(WorkItemComment comment) => new(
        comment.Id, comment.WorkItemId, comment.AuthorKind.ToString(),
        comment.AuthorSubjectId, comment.AuthorDisplayName, comment.Body,
        comment.Revision, comment.CreatedAt, comment.EditedAt)
    {
        Kind = comment.Kind,
        CoordinationSessionId = comment.CoordinationSessionId,
        CausationId = comment.CausationId,
        ArtifactDigest = comment.ArtifactDigest,
        CanEdit = true,
        CanDelete = true
    };

    private async Task<Wire.WorkItemCommentPage> ReadCommentsAsync(
        Guid organizationId,
        AgentInstallation installation,
        Wire.ReadWorkItemCommentsRequest input,
        CancellationToken cancellationToken)
    {        await RequireForItemAsync(
            organizationId, installation.Id, WorkItemActions.ReadComments,
            input.BoardId, input.ItemId, cancellationToken);
        if (input.Page < 1 || input.PageSize is < 1 or > 200)
            throw new ArgumentException("Comment page and page size are out of range.");
        if (!await db.CoreWorkTasks.AnyAsync(x => x.OrganizationId == organizationId &&
            x.Id == input.ItemId && x.BoardId == input.BoardId, cancellationToken))
            throw new KeyNotFoundException("The ticket is not on the requested board.");
        var query = db.WorkItemComments.AsNoTracking().Where(x =>
            x.OrganizationId == organizationId && x.WorkItemId == input.ItemId && x.DeletedAt == null);
        if (!string.IsNullOrWhiteSpace(input.Kind))
            query = query.Where(x => x.Kind == input.Kind);
        if (await query.AnyAsync(x => x.Kind == WorkInstructionPublicationService.CommentKind, cancellationToken))
        {
            var people = await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == organizationId &&
                x.AgentInstallationId == installation.Id && x.EmployeeType == EmployeeType.Agent && x.IsActive && x.ArchivedAt == null)
                .Select(x => x.Id).Take(2).ToListAsync(cancellationToken);
            if (people.Count != 1) throw new UnauthorizedAccessException("The instruction reader has no unique active employee identity.");
            await CSweet.Infrastructure.Core.MemoryScopedAudienceAuthorization.RequireAsync(db, organizationId, people[0], null,
                CSweet.Memory.EmployeeMemoryNamespaces.Case(organizationId.ToString("D"), input.ItemId.ToString("D"), "csweet").Partition,
                cancellationToken);
        }
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
            .Skip((input.Page - 1) * input.PageSize).Take(input.PageSize)
            .ToListAsync(cancellationToken);
        var authorNames = await WorkItemCommentAuthors.ResolveAsync(
            db, organizationId, rows, cancellationToken);
        var comments = rows
            .Select(x => new Wire.WorkItemComment(
                x.Id, x.WorkItemId, x.AuthorKind.ToString(), x.AuthorSubjectId,
                WorkItemCommentAuthors.DisplayName(x, authorNames), x.Body, x.Revision, x.CreatedAt, x.EditedAt)
            {
                Kind = x.Kind,
                CoordinationSessionId = x.CoordinationSessionId,
                CausationId = x.CausationId,
                ArtifactDigest = x.ArtifactDigest,
                CanEdit = x.AuthorKind == GrantSubjectKind.AgentInstallation &&
                    x.AuthorSubjectId == installation.Id,
                CanDelete = x.AuthorKind == GrantSubjectKind.AgentInstallation &&
                    x.AuthorSubjectId == installation.Id
            }).ToList();
        return new Wire.WorkItemCommentPage(
            comments, input.Page, input.PageSize,
            input.Page * input.PageSize < total,
            comments.Count == 0 ? 0 : comments.Max(x => x.Revision));
    }

    private async Task<Wire.WorkItem> EstimateItemAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.EstimateWorkItemRequest input,
        CancellationToken cancellationToken)
    {
        ValidatePoints(input.EstimatePoints, "Estimate");
        var grant = await RequireAsync(
            organizationId, installation.Id, WorkItemActions.Estimate,
            input.BoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var replay = await ReplaySprintAsync<Wire.WorkItem>(
            installation.Id, WorkItemActions.Estimate,
            input.IdempotencyKey, cancellationToken);
        if (replay is not null)
        {
            if (replay.Id != input.ItemId)
                throw new InvalidOperationException(
                    "The idempotency key was already used for a different work item.");
            return replay;
        }
        var item = await db.CoreWorkTasks.SingleOrDefaultAsync(x =>
            x.Id == input.ItemId &&
            x.OrganizationId == organizationId &&
            x.BoardId == input.BoardId, cancellationToken)
            ?? throw new KeyNotFoundException("Work item was not found.");
        if (item.Revision != input.ExpectedItemRevision)
            throw new DbUpdateConcurrencyException(
                $"Expected work item revision {input.ExpectedItemRevision}, current revision is {item.Revision}.");
        var previousEstimate = item.EstimatePoints;
        if(input.Provenance?.PlanningRevision is {} estimatedRevision&&estimatedRevision!=item.PlanningRevision)
            throw new DbUpdateConcurrencyException("The estimate refers to a different planning revision.");
        if(input.Provenance?.AssessmentStateKey is {} assessmentKey)
        {
            CSweet.Agent.SDK.AgentOperatingStateKey.Validate(assessmentKey);
            if(input.Provenance.SourceAgentInstallationId!=installation.Id||input.Provenance.CoordinationSessionId!=Guid.Empty||
                !await db.WorkItemStageAssignments.AnyAsync(a=>a.WorkItemId==item.Id&&a.AgentInstallationId==installation.Id&&
                    a.OrganizationUserId==input.Provenance.SourceOrganizationUserId&&(a.StageKey=="development"||a.StageKey=="specialist-execution"),cancellationToken))
                throw new UnauthorizedAccessException("Direct assessment provenance must belong to the current assigned author; it cannot impersonate an independent review.");
        }
        item.EstimatePoints = input.EstimatePoints;
        item.EstimateProvenanceJson = input.Provenance is null
            ? null
            : JsonSerializer.Serialize(input.Provenance, JsonOptions);
        item.Revision++;
        item.UpdatedAt = DateTimeOffset.UtcNow;
        var result = ToAgentItem(item);
        AddActivity(
            organizationId, input.BoardId, item.Id, installation.Id,
            string.IsNullOrWhiteSpace(session.AgentId) ? "Agent" : session.AgentId,
            WorkItemActions.Estimate, "item.estimate.changed", grant,
            new { previousEstimate, estimatePoints = input.EstimatePoints, provenance = input.Provenance },
            item.UpdatedAt, input.IdempotencyKey);
        AddSprintReceipt(
            organizationId, installation.Id, WorkItemActions.Estimate,
            input.IdempotencyKey, item.Id, result);
        await WorkSprintMetricsRecorder.RecordAsync(
            db, item.SprintId, "item.estimate.changed",
            item.UpdatedAt, cancellationToken);
        await QueueRealtimeAsync(
            organizationId, input.BoardId, item.Id, "item.estimate.changed",
            item.Revision, cancellationToken, sprintId: item.SprintId);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, input.BoardId,
            WorkItemActions.Estimate, grant,
            new { item.Id, previousEstimate, estimatePoints = input.EstimatePoints, provenance = input.Provenance },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkItemTransfer> TransferItemAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        Wire.TransferWorkItemRequest input,
        CancellationToken cancellationToken)
    {
        if (input.BoardId == input.TargetBoardId)
            throw new ArgumentException(
                "Use move_work_item when the source and target board are the same.");
        var sourceGrant = await RequireAsync(
            organizationId, installation.Id, WorkItemActions.Transfer,
            input.BoardId, cancellationToken);
        var targetGrant = await RequireAsync(
            organizationId, installation.Id, WorkItemActions.Transfer,
            input.TargetBoardId, cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var replay = await ReplayAsync<Wire.WorkItemTransfer>(
            installation.Id, WorkItemActions.Transfer,
            input.IdempotencyKey, cancellationToken);
        if (replay is not null)
        {
            if (replay.Item.Id != input.ItemId)
                throw new InvalidOperationException(
                    "The idempotency key was already used for a different work item transfer.");
            return replay;
        }

        var item = await db.CoreWorkTasks.SingleOrDefaultAsync(x =>
            x.Id == input.ItemId &&
            x.OrganizationId == organizationId &&
            x.BoardId == input.BoardId, cancellationToken)
            ?? throw new KeyNotFoundException("Work item was not found.");
        if (item.Revision != input.ExpectedRevision)
            throw new DbUpdateConcurrencyException(
                $"Expected work item revision {input.ExpectedRevision}, current revision is {item.Revision}.");
        if (item.ParentWorkTaskId.HasValue ||
            await db.CoreWorkTasks.AnyAsync(
                x => x.ParentWorkTaskId == item.Id, cancellationToken))
            throw new InvalidOperationException(
                "A hierarchical work item must be detached or transferred with its hierarchy.");

        var targetBoard = await db.WorkBoards
            .Include(x => x.Columns)
            .SingleOrDefaultAsync(x =>
                x.Id == input.TargetBoardId &&
                x.OrganizationId == organizationId &&
                x.ArchivedAt == null, cancellationToken)
            ?? throw new KeyNotFoundException("Target board was not found.");
        var targetColumn = input.TargetColumnId.HasValue
            ? targetBoard.Columns.SingleOrDefault(x => x.Id == input.TargetColumnId.Value)
            : targetBoard.Columns.OrderBy(x => x.Position)
                .FirstOrDefault(x => x.Category == WorkBoardColumnCategory.ToDo);
        if (targetColumn is null)
            throw new ArgumentException(
                "The target column does not belong to the target board.");
        await EnforceWipAsync(targetColumn, null, cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var sourceColumnId = item.BoardColumnId;
        var sourceSprintId = item.SprintId;
        item.BoardId = targetBoard.Id;
        item.BoardColumnId = targetColumn.Id;
        item.SprintId = null;
        item.BoardRank = (await db.CoreWorkTasks
            .Where(x => x.BoardColumnId == targetColumn.Id)
            .MaxAsync(x => (long?)x.BoardRank, cancellationToken) ?? 0) + 1024;
        item.Status = StatusFor(targetColumn.Category);
        item.Revision++;
        item.UpdatedAt = now;
        var result = new Wire.WorkItemTransfer(
            input.BoardId, targetBoard.Id, ToAgentItem(item));
        AddActivity(
            organizationId, targetBoard.Id, item.Id, installation.Id,
            string.IsNullOrWhiteSpace(session.AgentId) ? "Agent" : session.AgentId,
            WorkItemActions.Transfer, "item.transferred", targetGrant,
            new
            {
                sourceBoardId = input.BoardId,
                sourceColumnId,
                sourceSprintId,
                targetBoardId = targetBoard.Id,
                targetColumnId = targetColumn.Id,
                sourceGrantId = sourceGrant.GrantId
            },
            now,
            input.IdempotencyKey);
        AddReceipt(
            organizationId, installation.Id, WorkItemActions.Transfer,
            input.IdempotencyKey, item.Id, result);
        await QueueRealtimeAsync(
            organizationId, input.BoardId, item.Id, "item.transferred.out",
            item.Revision, cancellationToken, targetBoard.Id);
        await QueueRealtimeAsync(
            organizationId, targetBoard.Id, item.Id, "item.transferred.in",
            item.Revision, cancellationToken, input.BoardId);
        await WorkSprintMetricsRecorder.RecordAsync(
            db, sourceSprintId, "item.transferred.out",
            now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, targetBoard.Id, WorkItemActions.Transfer,
            targetGrant,
            new
            {
                sourceBoardId = input.BoardId,
                targetBoardId = targetBoard.Id,
                targetColumnId = targetColumn.Id,
                itemId = item.Id,
                input.IdempotencyKey
            },
            cancellationToken, session);
        return result;
    }

    private async Task<Wire.WorkItem> TransitionItemAsync(
        AgentSession session,
        Guid organizationId,
        AgentInstallation installation,
        string action,
        Wire.TransitionWorkItemRequest input,
        CancellationToken cancellationToken)
    {
        var grant = await RequireForItemAsync(
            organizationId,
            installation.Id,
            action,
            input.BoardId,
            input.ItemId,
            cancellationToken);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var replay = await ReplayAsync<Wire.WorkItem>(
            installation.Id, action, input.IdempotencyKey, cancellationToken);
        if (replay is not null) return replay;

        var item = await db.CoreWorkTasks.SingleOrDefaultAsync(x =>
            x.Id == input.ItemId &&
            x.OrganizationId == organizationId &&
            x.BoardId == input.BoardId, cancellationToken)
            ?? throw new KeyNotFoundException("Work item was not found.");
        if (action != WorkItemActions.Cancel && item.AssignedAgentInstallationId.HasValue &&
            item.AssignedAgentInstallationId != installation.Id)
            throw new UnauthorizedAccessException(
                "This work item is assigned to a different agent installation.");
        if (action == WorkItemActions.Complete &&
            item.AssignedAgentInstallationId == installation.Id &&
            !string.IsNullOrWhiteSpace(item.DevelopmentBriefJson))
        {
            var published = await (
                from publication in db.SourceControlPublications.AsNoTracking()
                join workspace in db.SourceControlWorkspaces.AsNoTracking()
                    on new { publication.OrganizationId, Id = publication.WorkspaceId }
                    equals new { workspace.OrganizationId, workspace.Id }
                where publication.OrganizationId == organizationId &&
                      workspace.AgentInstallationId == installation.Id &&
                      workspace.WorkItemId == item.Id &&
                      workspace.AssignmentRevision == item.AssignmentRevision &&
                      workspace.Status == SourceControlWorkspaceStatus.Published &&
                      publication.Status != SourceControlPublicationStatus.Superseded
                orderby publication.CreatedAt descending
                select publication)
                .AsNoTracking()
                .FirstOrDefaultAsync(cancellationToken);
            var validations = published is null
                ? []
                : JsonSerializer.Deserialize<IReadOnlyList<GitValidationResult>>(
                    published.ValidationResultsJson, JsonOptions) ?? [];
            if (validations.Count == 0 ||
                validations.Any(x => !x.Succeeded || x.ExitCode != 0))
                throw new InvalidOperationException(
                    "A development ticket can be completed only after successful validation and a current reviewable source publication.");
        }
        if (item.Revision != input.ExpectedRevision)
            throw new DbUpdateConcurrencyException(
                $"Expected work item revision {input.ExpectedRevision}, current revision is {item.Revision}.");
        var columns = await db.WorkBoardColumns
            .Where(x => x.BoardId == input.BoardId)
            .OrderBy(x => x.Position)
            .ToListAsync(cancellationToken);
        var target = ResolveTransitionColumn(action, input.TargetColumnId, item, columns);
        if (action != WorkItemActions.Cancel && target.Category == WorkBoardColumnCategory.Done)
            await CSweet.Infrastructure.WorkManagement.WorkDeliveryTaskAuthorization.PreventManualCompletionAsync(db, item, cancellationToken);
        if (action == WorkItemActions.Move && !item.IsExecutable && target.Category == WorkBoardColumnCategory.Done)
        {
            var boardManager = await db.WorkBoards.Where(x => x.Id == input.BoardId && x.OrganizationId == organizationId)
                .Select(x => x.ManagerOrganizationUserId).SingleAsync(cancellationToken);
            if (!await db.CoreOrganizationUsers.AnyAsync(x => x.Id == boardManager && x.OrganizationId == organizationId &&
                x.AgentInstallationId == installation.Id && x.IsActive && x.ArchivedAt == null, cancellationToken))
                throw new UnauthorizedAccessException("Only the current board manager can close a grouping ticket.");
            if (await db.CoreWorkTasks.AnyAsync(x => x.OrganizationId == organizationId && x.ParentWorkTaskId == item.Id &&
                x.ArchivedAt == null && x.Status != WorkTaskStatus.Completed && x.Status != WorkTaskStatus.Cancelled, cancellationToken))
                throw new InvalidOperationException("Finish or cancel the grouping ticket's children before closing it.");
        }
        if (RequiresApprovedPlanning(target) &&
            await db.WorkItemApprovals.AnyAsync(x =>
                x.WorkItemId == item.Id &&
                ((x.Status != Wire.WorkItemApprovalStatuses.Approved &&
                  x.Status != Wire.WorkItemApprovalStatuses.Waived) ||
                 x.PlanningRevision != item.PlanningRevision),
                cancellationToken))
            throw new InvalidOperationException(
                "This work item cannot enter a ready or executing column until its required planning approvals are current.");
        await EnforceWipAsync(target, item.Id, cancellationToken);

        var sourceColumnId = item.BoardColumnId;
        item.BoardColumnId = target.Id;
        item.BoardRank = (await db.CoreWorkTasks
            .Where(x => x.BoardColumnId == target.Id && x.Id != item.Id)
            .MaxAsync(x => (long?)x.BoardRank, cancellationToken) ?? 0) + 1024;
        item.Status = action == WorkItemActions.Cancel ? WorkTaskStatus.Cancelled : StatusFor(target.Category);
        item.Revision++;
        item.UpdatedAt = DateTimeOffset.UtcNow;
        var result = ToAgentItem(item);
        AddActivity(
            organizationId, input.BoardId, item.Id, installation.Id,
            string.IsNullOrWhiteSpace(session.AgentId) ? "Agent" : session.AgentId,
            action, EventTypeFor(action), grant,
            new { sourceColumnId, targetColumnId = target.Id, item.BoardRank },
            item.UpdatedAt);
        AddReceipt(
            organizationId, installation.Id, action,
            input.IdempotencyKey, item.Id, result);
        await QueueRealtimeAsync(
            organizationId, input.BoardId, item.Id, EventTypeFor(action),
            item.Revision, cancellationToken);
        await WorkSprintMetricsRecorder.RecordAsync(
            db, item.SprintId, EventTypeFor(action),
            item.UpdatedAt, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, installation.Id, input.BoardId, action, grant,
            new
            {
                input.BoardId,
                item.Id,
                targetColumnId = target.Id,
                item.Revision,
                input.IdempotencyKey
            }, cancellationToken, session);
        return result;
    }

    private static WorkBoardColumn ResolveTransitionColumn(
        string action,
        Guid? targetColumnId,
        WorkTask item,
        IReadOnlyList<WorkBoardColumn> columns)
    {
        WorkBoardColumn? target = targetColumnId.HasValue
            ? columns.SingleOrDefault(x => x.Id == targetColumnId.Value)
            : action switch
            {
                WorkItemActions.Complete => columns.FirstOrDefault(x =>
                    x.Category == WorkBoardColumnCategory.Done),
                WorkItemActions.Start => columns.FirstOrDefault(x =>
                    x.Category == WorkBoardColumnCategory.InProgress),
                WorkItemActions.Cancel => columns.FirstOrDefault(x =>
                    x.Category == WorkBoardColumnCategory.Cancelled) ?? columns.FirstOrDefault(x => x.Category == WorkBoardColumnCategory.Done),
                WorkItemActions.Reopen => columns.FirstOrDefault(x =>
                    x.Category == WorkBoardColumnCategory.ToDo),
                _ => null
            };
        if (target is null)
            throw new ArgumentException("A valid target column is required for this transition.");
        var valid = action switch
        {
            WorkItemActions.Complete => target.Category == WorkBoardColumnCategory.Done,
            WorkItemActions.Start =>
                item.Status is WorkTaskStatus.Ready or WorkTaskStatus.Assigned &&
                target.Category == WorkBoardColumnCategory.InProgress,
            WorkItemActions.Cancel => target.Category == WorkBoardColumnCategory.Cancelled ||
                target.Category == WorkBoardColumnCategory.Done && columns.All(c => c.Category != WorkBoardColumnCategory.Cancelled),
            WorkItemActions.Reopen =>
                item.Status is WorkTaskStatus.Completed or WorkTaskStatus.Cancelled &&
                target.Category is WorkBoardColumnCategory.ToDo or WorkBoardColumnCategory.InProgress,
            WorkItemActions.Move =>
                item.Status is not (WorkTaskStatus.Completed or WorkTaskStatus.Cancelled) &&
                (target.Category is WorkBoardColumnCategory.ToDo or WorkBoardColumnCategory.InProgress ||
                 !item.IsExecutable && target.Category == WorkBoardColumnCategory.Done),
            _ => false
        };
        if (!valid)
            throw new UnauthorizedAccessException(
                $"The '{action}' grant cannot perform the requested state transition.");
        return target;
    }

    private static bool RequiresApprovedPlanning(WorkBoardColumn column) =>
        column.Category == WorkBoardColumnCategory.InProgress ||
        column.Name.Contains("ready", StringComparison.OrdinalIgnoreCase);

    private void AddActivity(
        Guid organizationId,
        Guid boardId,
        Guid itemId,
        Guid installationId,
        string actorDisplayName,
        string action,
        string eventType,
        ScopedAuthorizationDecision grant,
        object data,
        DateTimeOffset occurredAt,
        string? idempotencyKey = null) =>
        db.WorkItemActivities.Add(new WorkItemActivity
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            BoardId = boardId,
            WorkItemId = itemId,
            EventType = eventType,
            Action = action,
            ActorKind = GrantSubjectKind.AgentInstallation,
            ActorSubjectId = installationId,
            ActorDisplayName = actorDisplayName,
            AuthorizingGrantId = grant.GrantId,
            AuthorizingGrantRevision = grant.GrantRevision,
            IdempotencyKey = idempotencyKey,
            DataJson = JsonSerializer.Serialize(data, JsonOptions),
            OccurredAt = occurredAt
        });

    private async Task QueueRealtimeAsync(
        Guid organizationId,
        Guid boardId,
        Guid? itemId,
        string changeType,
        long revision,
        CancellationToken cancellationToken,
        Guid? relatedBoardId = null,
        Guid? sprintId = null)
    {
        var recipients = await ResolveRealtimeRecipientsAsync(
            organizationId, boardId, cancellationToken,
            requireSprintRead: sprintId.HasValue && !itemId.HasValue);
        var now = DateTimeOffset.UtcNow;
        db.ApplicationRealtimeOutbox.Add(new ApplicationRealtimeOutboxItem
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            RecipientOrganizationUserIdsJson =
                JsonSerializer.Serialize(recipients, JsonOptions),
            EventType = AppRealtimeEvents.WorkBoardChanged,
            Subject = $"organizations/{organizationId:D}/work/boards/{boardId:D}",
            DataJson = JsonSerializer.Serialize(new
            {
                boardId,
                itemId,
                changeType,
                revision,
                relatedBoardId,
                sprintId
            }, JsonOptions),
            Status = ApplicationRealtimeOutboxStatus.Pending,
            NextAttemptAt = now,
            OccurredAt = now
        });
    }

    private async Task<IReadOnlyList<Guid>> ResolveRealtimeRecipientsAsync(
        Guid organizationId,
        Guid boardId,
        CancellationToken cancellationToken,
        bool requireSprintRead = false)
    {
        var now = DateTimeOffset.UtcNow;
        var grants = await db.ScopedActionGrants.AsNoTracking().Where(x =>
                x.OrganizationId == organizationId &&
                x.SubjectKind == GrantSubjectKind.OrganizationUser &&
                x.RevokedAt == null &&
                (!x.ExpiresAt.HasValue || x.ExpiresAt > now) &&
                (x.ScopeKind == GrantScopeKind.Organization ||
                 (x.ScopeKind == GrantScopeKind.Board && x.ScopeId == boardId)) &&
                (x.Action == WorkBoardActions.Read ||
                 x.Action == WorkItemActions.Read ||
                 x.Action == WorkSprintActions.Read))
            .Select(x => new { x.SubjectId, x.Action })
            .ToListAsync(cancellationToken);
        var boardReaders = grants.Where(x => x.Action == WorkBoardActions.Read)
            .Select(x => x.SubjectId).ToHashSet();
        var detailReaders = grants.Where(x => x.Action ==
                (requireSprintRead ? WorkSprintActions.Read : WorkItemActions.Read))
            .Select(x => x.SubjectId).ToHashSet();
        boardReaders.IntersectWith(detailReaders);
        return await db.CoreOrganizationUsers.AsNoTracking().Where(x =>
                boardReaders.Contains(x.Id) &&
                x.OrganizationId == organizationId &&
                x.EmployeeType == EmployeeType.Human &&
                x.IsActive)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    private async Task<ScopedAuthorizationDecision> RequireAsync(
        Guid organizationId,
        Guid installationId,
        string action,
        Guid? boardId,
        CancellationToken cancellationToken)
    {
        var decision = await CSweet.Infrastructure.Security.WorkResourceAuthorization.AuthorizeBoardAsync(
            db, authorization, organizationId, GrantSubjectKind.AgentInstallation, installationId, action, boardId, cancellationToken);
        if (decision.Allowed) return decision;
        await WriteAuditAsync(
            organizationId, installationId, boardId, action, null,
            new { action, boardId }, cancellationToken, outcome: "Denied");
        throw new UnauthorizedAccessException(
            $"The installation does not have '{action}' on the requested scope.");
    }

    private async Task RejectPersonalBoardReferencesAsync(
        Guid organizationId,
        RequestCapability request,
        CancellationToken cancellationToken)
    {
        if (request.Payload.IsEmpty)
            return;

        var payload = request.Payload.ToElement();
        if (payload.ValueKind != JsonValueKind.Object)
            return;

        var boardIds = payload.EnumerateObject()
            .Where(x => x.Name.EndsWith("BoardId", StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Value.ValueKind == JsonValueKind.String &&
                         Guid.TryParse(x.Value.GetString(), out var boardId)
                ? boardId
                : Guid.Empty)
            .Where(x => x != Guid.Empty)
            .Distinct()
            .ToArray();
        if (boardIds.Length == 0)
            return;

        if (await db.WorkBoards.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId &&
                x.Kind == WorkBoardKind.Personal &&
                boardIds.Contains(x.Id), cancellationToken))
            throw new UnauthorizedAccessException(
                "Personal to-do boards are accessible only through personal-todo actions.");
    }

    private async Task<ScopedAuthorizationDecision> RequireForItemAsync(
        Guid organizationId,
        Guid installationId,
        string action,
        Guid boardId,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        var itemDecision = await authorization.AuthorizeAsync(
            organizationId,
            GrantSubjectKind.AgentInstallation,
            installationId,
            action,
            GrantScopeKind.WorkItem,
            itemId,
            cancellationToken);
        return itemDecision.Allowed
            ? itemDecision
            : await RequireAsync(
                organizationId,
                installationId,
                action,
                boardId,
                cancellationToken);
    }

    private async Task<List<ScopedActionGrant>> ActiveGrantsAsync(
        Guid organizationId,
        Guid installationId,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        return await db.ScopedActionGrants.AsNoTracking().Where(x =>
            x.OrganizationId == organizationId &&
            x.SubjectKind == GrantSubjectKind.AgentInstallation &&
            x.SubjectId == installationId &&
            x.RevokedAt == null &&
            (!x.ExpiresAt.HasValue || x.ExpiresAt > now))
            .ToListAsync(cancellationToken);
    }

    private async Task EnforceWipAsync(
        WorkBoardColumn column,
        Guid? excludedItemId,
        CancellationToken cancellationToken)
    {
        if (column.WipPolicy != WorkBoardWipPolicy.HardLimit || !column.WipLimit.HasValue)
            return;
        var count = await db.CoreWorkTasks.CountAsync(x =>
            x.BoardColumnId == column.Id &&
            (!excludedItemId.HasValue || x.Id != excludedItemId.Value), cancellationToken);
        if (count >= column.WipLimit.Value)
            throw new InvalidOperationException(
                $"Column '{column.Name}' has reached its WIP limit of {column.WipLimit.Value}.");
    }

    private async Task<T?> ReplayAsync<T>(
        Guid installationId,
        string action,
        string idempotencyKey,
        CancellationToken cancellationToken) where T : class
    {
        var json = await db.WorkItemMutationReceipts.AsNoTracking()
            .Where(x =>
                x.AgentInstallationId == installationId &&
                x.Action == action &&
                x.IdempotencyKey == idempotencyKey)
            .Select(x => x.ResultJson)
            .SingleOrDefaultAsync(cancellationToken);
        return json is null ? null : JsonSerializer.Deserialize<T>(json, JsonOptions);
    }

    private void AddReceipt<T>(
        Guid organizationId,
        Guid installationId,
        string action,
        string idempotencyKey,
        Guid resourceId,
        T result) =>
        db.WorkItemMutationReceipts.Add(new WorkItemMutationReceipt
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            AgentInstallationId = installationId,
            Action = action,
            IdempotencyKey = idempotencyKey,
            ResourceId = resourceId,
            ResultJson = JsonSerializer.Serialize(result, JsonOptions),
            CreatedAt = DateTimeOffset.UtcNow
        });

    private async Task<T?> ReplaySprintAsync<T>(
        Guid installationId,
        string action,
        string idempotencyKey,
        CancellationToken cancellationToken) where T : class
    {
        var json = await db.WorkSprintMutationReceipts.AsNoTracking()
            .Where(x =>
                x.ActorKind == GrantSubjectKind.AgentInstallation &&
                x.ActorSubjectId == installationId &&
                x.Action == action &&
                x.IdempotencyKey == idempotencyKey)
            .Select(x => x.ResultJson)
            .SingleOrDefaultAsync(cancellationToken);
        return json is null ? null : JsonSerializer.Deserialize<T>(json, JsonOptions);
    }

    private void AddSprintReceipt<T>(
        Guid organizationId,
        Guid installationId,
        string action,
        string idempotencyKey,
        Guid resourceId,
        T result) =>
        db.WorkSprintMutationReceipts.Add(new WorkSprintMutationReceipt
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            ActorKind = GrantSubjectKind.AgentInstallation,
            ActorSubjectId = installationId,
            Action = action,
            IdempotencyKey = idempotencyKey,
            ResourceId = resourceId,
            ResultJson = JsonSerializer.Serialize(result, JsonOptions),
            CreatedAt = DateTimeOffset.UtcNow
        });

    private Task WriteAuditAsync(
        Guid organizationId,
        Guid installationId,
        Guid? boardId,
        string action,
        ScopedAuthorizationDecision? grant,
        object metadata,
        CancellationToken cancellationToken,
        AgentSession? session = null,
        string outcome = "Completed") =>
        audit.AppendAsync(new AuditEventWriteRequest(
            action,
            "WorkManagement",
            "Inbound",
            outcome,
            organizationId,
            boardId.HasValue ? "WorkBoard" : "Organization",
            boardId ?? organizationId,
            $"{outcome} {action}.",
            JsonSerializer.Serialize(new
            {
                action,
                grantId = grant?.GrantId,
                grantRevision = grant?.GrantRevision,
                data = metadata
            }, JsonOptions),
            Actor: new AuditActor(
                "Agent",
                true,
                AgentId: session?.AgentId,
                InstallationId: installationId,
                RuntimeInstanceId: ParseGuid(session?.RuntimeInstanceId),
                TickId: ParseGuid(session?.TickId),
                SessionId: session?.SessionId)),
            cancellationToken);

    private static T Read<T>(RequestCapability request) =>
        JsonSerializer.Deserialize<T>(request.Payload.Span, JsonOptions)
        ?? throw new ArgumentException("The capability payload is required.");

    private static void ValidateIdempotencyKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 160)
            throw new ArgumentException("A non-empty idempotency key of at most 160 characters is required.");
    }

    private static void ValidatePoints(decimal? points, string label)
    {
        if (points is < 0 or > 999999.99m)
            throw new ArgumentException(
                $"{label} points must be between 0 and 999999.99.");
    }

    private static WorkTaskStatus StatusFor(WorkBoardColumnCategory category) => category switch
    {
        WorkBoardColumnCategory.ToDo => WorkTaskStatus.Ready,
        WorkBoardColumnCategory.InProgress => WorkTaskStatus.Running,
        WorkBoardColumnCategory.Done => WorkTaskStatus.Completed,
        WorkBoardColumnCategory.Cancelled => WorkTaskStatus.Cancelled,
        _ => WorkTaskStatus.Ready
    };

    private static string EventTypeFor(string action) => action switch
    {
        WorkItemActions.Start => "item.started",
        WorkItemActions.Complete => "item.completed",
        WorkItemActions.Cancel => "item.cancelled",
        WorkItemActions.Reopen => "item.reopened",
        _ => "item.moved"
    };

    private static string SprintEventTypeFor(string action) => action switch
    {
        WorkSprintActions.Start => "sprint.started",
        WorkSprintActions.Complete => "sprint.completed",
        WorkSprintActions.Cancel => "sprint.cancelled",
        _ => "sprint.changed"
    };

    private static WorkBoardColumn NewColumn(
        string name,
        WorkBoardColumnCategory category,
        int position) => new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            Category = category,
            Position = position,
            WipPolicy = WorkBoardWipPolicy.Disabled
        };

    private static Wire.WorkItem ToAgentItem(WorkTask item) => new(
        item.Id,
        item.BoardColumnId!.Value,
        item.ParentWorkTaskId,
        item.SprintId,
        item.Kind.ToString(),
        item.Title,
        item.Description,
        item.Status.ToString(),
        item.Priority.ToString(),
        item.EstimatePoints,
        item.BoardRank,
        item.Revision,
        item.DueDate,
        item.AssignedWorkerId,
        item.AssignedEmployeeId,
        item.AssignedAgentInstallationId,
        null,
        DeserializeDevelopmentBrief(item.DevelopmentBriefJson) ?? DeliveryDevelopmentBrief(item.DeliverySpecificationJson))
    {
        TypeKey = item.TypeKey,
        ExecutionMode = item.IsExecutable
            ? Wire.WorkItemExecutionModes.Executable
            : Wire.WorkItemExecutionModes.Container,
        PlanningRevision = item.PlanningRevision,
        Planning = DeserializeJson<Wire.WorkItemPlanningSpecification>(
            item.PlanningSpecificationJson),
        Quality = DeserializeJson<Wire.SoftwareQualityBrief>(item.QualityBriefJson),
        Delivery = DeserializeJson<Wire.WorkItemDeliverySpecification>(
            item.DeliverySpecificationJson),
        Identifier = item.Identifier,
        AccountableOrganizationUserId = item.AccountableOrganizationUserId,
        Mentions = WorkItemMentionCodec.Deserialize(item.StructuredMentionsJson),
        StageAssignments = item.StageAssignments.Select(x => new Wire.WorkStageAssignment(
            x.StageKey, x.PrincipalKind.ToString(), x.OrganizationUserId,
            x.AgentInstallationId, x.PlatformAction)
        {
            Requirements = DeserializeJson<Wire.WorkAssignmentRequirements>(x.RequirementsJson),
            SelectionEvidence = DeserializeJson<Wire.WorkAssignmentSelectionEvidence>(x.SelectionEvidenceJson)
        }).ToList(),
        Approvals = item.Approvals.Select(ToApprovalContract).ToList(),
        ProposalProvenance = item.ProposalCoordinationSessionId.HasValue &&
                             !string.IsNullOrWhiteSpace(item.ProposalArtifactDigest) &&
                             !string.IsNullOrWhiteSpace(item.ProposalItemKey)
            ? new Wire.WorkItemProposalProvenance(
                item.ProposalCoordinationSessionId.Value,
                item.ProposalArtifactDigest,
                item.ProposalItemKey)
            : null,
        EstimateProvenance = DeserializeJson<Wire.WorkEstimateProvenance>(item.EstimateProvenanceJson)
    };

    private static Wire.WorkItemApproval ToApprovalContract(WorkItemApproval approval) => new(
        approval.Id, approval.PolicyKey, approval.Status, approval.PlanningRevision,
        approval.ApproverEmployeeId, approval.ApproverInstallationId,
        approval.RequiredRoleCategory, approval.ArtifactDigest,
        approval.CoordinationSessionId, approval.Rationale,
        approval.CreatedAt, approval.UpdatedAt)
    { ManagerWaiverSource = approval.ManagerWaiverSource };

    private static void EnsureRequiredApprovals(WorkTask item)
    {
        var staleOrOpen = item.Approvals.Where(x =>
            x.PlanningRevision != item.PlanningRevision ||
            x.Status is not (Wire.WorkItemApprovalStatuses.Approved or
                Wire.WorkItemApprovalStatuses.Waived)).ToList();
        if (staleOrOpen.Count > 0)
            throw new InvalidOperationException(
                "Every required work-item approval must be current and approved or explicitly waived before delivery finalization.");
    }

    private async Task<VerifiedProposalApproval?> VerifyProposalApprovalAsync(
        Guid organizationId,
        Guid boardId,
        string policyKey,
        Wire.WorkItemProposalProvenance? provenance,
        CancellationToken cancellationToken)
    {
        if (policyKey != Wire.WorkItemApprovalPolicyKeys.SoftwareArchitectureReviewV1 ||
            provenance is null || provenance.CoordinationSessionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(provenance.ArtifactDigest) ||
            string.IsNullOrWhiteSpace(provenance.ProposalItemKey))
            return null;
        var artifact = await db.AgentCoordinationTurns.AsNoTracking()
            .Where(x => x.SessionId == provenance.CoordinationSessionId &&
                        x.Session!.OrganizationId == organizationId &&
                        x.Session.SourceKind == "Board" &&
                        x.Session.SourceBoardId == boardId &&
                        x.ArtifactDigest == provenance.ArtifactDigest &&
                        x.ArtifactType != null &&
                        x.ArtifactType.StartsWith("software-architecture.") &&
                        x.ArtifactPayloadJson != null &&
                        x.ArtifactPayloadJson.Contains(provenance.ProposalItemKey))
            .Select(x => new
            {
                x.SessionId,
                x.SpeakerOrganizationUserId,
                x.ArtifactDigest,
                x.Session!.InitiatorOrganizationUserId,
                x.Session.InitiatorInstallationId,
                x.Session.TargetOrganizationUserId,
                x.Session.TargetInstallationId
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (artifact is null) return null;
        var speakerInstallationId = artifact.SpeakerOrganizationUserId == artifact.InitiatorOrganizationUserId
            ? artifact.InitiatorInstallationId
            : artifact.SpeakerOrganizationUserId == artifact.TargetOrganizationUserId
                ? artifact.TargetInstallationId
                : Guid.Empty;
        if (speakerInstallationId == Guid.Empty ||
            !await InstallationDeclaresRoleAsync(
                speakerInstallationId, "software-architect", cancellationToken))
            return null;
        return new VerifiedProposalApproval(
            artifact.SpeakerOrganizationUserId, speakerInstallationId,
            artifact.SessionId, artifact.ArtifactDigest!);
    }

    private async Task QueueApprovalRequiredAsync(
        Guid organizationId,
        WorkBoard board,
        WorkTask item,
        WorkItemApproval approval,
        CancellationToken cancellationToken)
    {
        var reviewer = await FindRoleReviewerAsync(
            organizationId, board.TeamId, approval.RequiredRoleCategory, cancellationToken);
        if (reviewer is null) return;
        var idempotencyKey =
            $"work-approval-required:{item.Id:N}:{approval.PolicyKey}:{item.PlanningRevision}:{reviewer.InstallationId:N}";
        if (await db.AgentPlatformEventOutbox.AnyAsync(x =>
                x.OrganizationId == organizationId && x.IdempotencyKey == idempotencyKey,
                cancellationToken))
            return;
        var now = DateTimeOffset.UtcNow;
        db.AgentPlatformEventOutbox.Add(new AgentPlatformEventOutboxItem
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId,
            TargetInstallationId = reviewer.InstallationId,
            EventType = Wire.WorkItemEvents.ApprovalRequired,
            DataJson = JsonSerializer.Serialize(new Wire.WorkItemApprovalRequiredEvent(
                board.Id, item.Id, item.TypeKey, approval.PolicyKey, item.PlanningRevision,
                reviewer.EmployeeId, reviewer.InstallationId,
                item.ProposalCoordinationSessionId, item.ProposalArtifactDigest), JsonOptions),
            IdempotencyKey = idempotencyKey,
            Status = AgentPlatformEventOutboxStatus.Pending,
            NextAttemptAt = now, OccurredAt = now
        });
    }

    private async Task<RoleReviewer?> FindRoleReviewerAsync(
        Guid organizationId,
        Guid? teamId,
        string roleKey,
        CancellationToken cancellationToken)
    {
        if (!teamId.HasValue) return null;
        var candidates = await (from membership in db.TeamMemberships.AsNoTracking()
                                join employee in db.CoreOrganizationUsers.AsNoTracking()
                                    on membership.OrganizationUserId equals employee.Id
                                where membership.OrganizationId == organizationId &&
                                      membership.TeamId == teamId && membership.EndedAt == null &&
                                      employee.IsActive && employee.AgentInstallationId != null
                                orderby employee.Id
                                select new RoleReviewer(employee.Id, employee.AgentInstallationId!.Value))
            .ToListAsync(cancellationToken);
        foreach (var candidate in candidates)
            if (await InstallationDeclaresRoleAsync(candidate.InstallationId, roleKey, cancellationToken))
                return candidate;
        return null;
    }

    private async Task<bool> InstallationDeclaresRoleAsync(
        Guid installationId,
        string roleKey,
        CancellationToken cancellationToken)
    {
        var manifest = await (from installation in db.AgentInstallations.AsNoTracking()
                              join package in db.AgentPackageVersions.AsNoTracking()
                                  on installation.PackageVersionId equals package.Id
                              where installation.Id == installationId && installation.IsEnabled &&
                                    installation.RevisionStatus == PluginRevisionStatus.Active
                              select package.ManifestJson).SingleOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(manifest)) return false;
        try
        {
            using var document = JsonDocument.Parse(manifest);
            return document.RootElement.TryGetProperty("rolePolicy", out var rolePolicy) &&
                   rolePolicy.TryGetProperty("declaredRoleKeys", out var roles) &&
                   roles.ValueKind == JsonValueKind.Array &&
                   roles.EnumerateArray().Any(x =>
                       string.Equals(x.GetString(), roleKey, StringComparison.Ordinal));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task ValidateAssignmentEligibilityAsync(
        Guid organizationId,
        WorkBoard board,
        IReadOnlyList<Wire.WorkStageAssignment> assignments,
        CancellationToken cancellationToken)
    {
        var agentAssignments = assignments.Where(x => x.AgentInstallationId.HasValue).ToList();
        if (agentAssignments.Count == 0) return;
        var installationIds = agentAssignments.Select(x => x.AgentInstallationId!.Value).Distinct().ToList();
        var installations = await db.AgentInstallations.AsNoTracking()
            .Include(x => x.PackageVersion)
            .Include(x => x.Grant)
            .Include(x => x.Schedule)
            .Where(x => x.BusinessId == organizationId.ToString("D") && installationIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        var employeeIds = await db.CoreOrganizationUsers.AsNoTracking().Where(x =>
                x.OrganizationId == organizationId && x.IsActive && x.AgentInstallationId.HasValue &&
                installationIds.Contains(x.AgentInstallationId.Value))
            .Select(x => new { x.Id, InstallationId = x.AgentInstallationId!.Value })
            .ToListAsync(cancellationToken);
        var employeeByInstallation = employeeIds.ToDictionary(x => x.InstallationId, x => x.Id);
        long? teamRevision = null;
        if (board.TeamId.HasValue)
        {
            teamRevision = await db.OrganizationTeams.AsNoTracking().Where(x =>
                    x.OrganizationId == organizationId && x.Id == board.TeamId && x.ArchivedAt == null)
                .Select(x => (long?)x.Revision).SingleOrDefaultAsync(cancellationToken);
            if (!teamRevision.HasValue)
                throw new ArgumentException("The board assignment team is unavailable.");
        }
        string? profileDigest = null;
        if (board.WorkstreamId.HasValue)
            profileDigest = await db.Workstreams.AsNoTracking().Where(x =>
                    x.OrganizationId == organizationId && x.Id == board.WorkstreamId)
                .Select(x => x.ProfileDefinitionDigest).SingleOrDefaultAsync(cancellationToken);

        foreach (var assignment in agentAssignments)
        {
            var requirements = assignment.Requirements;
            var selection = assignment.SelectionEvidence;
            if (requirements is null && selection is null) continue;
            var installationId = assignment.AgentInstallationId!.Value;
            if (!installations.TryGetValue(installationId, out var installed) ||
                !installed.IsEnabled || installed.RevisionStatus != PluginRevisionStatus.Active ||
                installed.Schedule?.IsEnabled != true)
                throw new ArgumentException($"Stage '{assignment.StageKey}' requires an active, runtime-eligible installation.");
            if (!employeeByInstallation.TryGetValue(installationId, out var employeeId))
                throw new ArgumentException($"Stage '{assignment.StageKey}' requires an active employee installation.");
            if (board.TeamId.HasValue && !await db.TeamMemberships.AsNoTracking().AnyAsync(x =>
                    x.OrganizationId == organizationId && x.TeamId == board.TeamId &&
                    x.OrganizationUserId == employeeId && x.EndedAt == null, cancellationToken))
                throw new ArgumentException($"Stage '{assignment.StageKey}' assignee is not an active member of the board team.");

            if (requirements is null || selection is null)
                throw new ArgumentException($"Stage '{assignment.StageKey}' must carry both assignment requirements and selection evidence.");
            if (selection.AgentInstallationId != installationId)
                throw new ArgumentException($"Stage '{assignment.StageKey}' selection evidence identifies a different installation.");
            if (teamRevision.HasValue && selection.TeamRosterRevision != teamRevision.Value)
                throw new DbUpdateConcurrencyException("The team roster changed after assignment selection.");
            if (!string.IsNullOrWhiteSpace(profileDigest) &&
                !string.Equals(selection.ProfileDefinitionDigest, profileDigest, StringComparison.Ordinal))
                throw new DbUpdateConcurrencyException("The workstream profile changed after assignment selection.");
            if (string.IsNullOrWhiteSpace(requirements.RequiredRoleKey) ||
                !CSweet.Agent.SDK.RoleTaxonomy.IsCanonicalKey(requirements.RequiredRoleKey) ||
                requirements.RequiredSpecializationKeys.Any(x => !CSweet.Agent.SDK.RoleTaxonomy.IsCanonicalKey(x)) ||
                requirements.PreferredSpecializationKeys.Any(x => !CSweet.Agent.SDK.RoleTaxonomy.IsCanonicalKey(x)) ||
                requirements.RequiredCapabilityKeys.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException($"Stage '{assignment.StageKey}' has invalid assignment requirements.");

            var (roles, specializations, capabilities) = ReadInstallationAssignmentSupply(
                installed.PackageVersion?.ManifestJson, installed.Grant?.RequiredCapabilitiesJson);
            if (!CSweet.Agent.SDK.RoleTaxonomy.SatisfiesRole(roles, requirements.RequiredRoleKey))
                throw new ArgumentException($"Stage '{assignment.StageKey}' assignee does not declare the required role.");
            var missingSkills = requirements.RequiredSpecializationKeys
                .Where(x => !specializations.Contains(x, StringComparer.Ordinal)).ToArray();
            if (missingSkills.Length > 0)
                throw new ArgumentException($"Stage '{assignment.StageKey}' assignee is missing required specializations: {string.Join(", ", missingSkills)}.");
            var missingCapabilities = requirements.RequiredCapabilityKeys
                .Where(x => !capabilities.Contains(x, StringComparer.Ordinal)).ToArray();
            if (missingCapabilities.Length > 0)
                throw new ArgumentException($"Stage '{assignment.StageKey}' assignee is missing required capabilities: {string.Join(", ", missingCapabilities)}.");
            var matched = requirements.RequiredSpecializationKeys.Concat(requirements.PreferredSpecializationKeys)
                .Where(x => specializations.Contains(x, StringComparer.Ordinal))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (!matched.SequenceEqual(selection.MatchedSpecializationKeys.Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal), StringComparer.Ordinal))
                throw new ArgumentException($"Stage '{assignment.StageKey}' selection evidence does not match the installation manifest.");
            if (string.IsNullOrWhiteSpace(selection.DecisionFingerprint) || selection.DecisionFingerprint.Length > 128)
                throw new ArgumentException($"Stage '{assignment.StageKey}' selection fingerprint is invalid.");
        }
    }

    private static (IReadOnlyList<string> Roles, IReadOnlyList<string> Specializations, IReadOnlyList<string> Capabilities)
        ReadInstallationAssignmentSupply(string? manifestJson, string? grantedCapabilitiesJson)
    {
        var roles = new List<string>();
        var specializations = new List<string>();
        var capabilities = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var manifest = JsonDocument.Parse(manifestJson ?? "{}");
            if (manifest.RootElement.TryGetProperty("rolePolicy", out var policy))
            {
                if (policy.TryGetProperty("declaredRoleKeys", out var declared) && declared.ValueKind == JsonValueKind.Array)
                    roles.AddRange(declared.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
                if (policy.TryGetProperty("specializationKeys", out var skills) && skills.ValueKind == JsonValueKind.Array)
                    specializations.AddRange(skills.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
            }
            if (manifest.RootElement.TryGetProperty("provides", out var provides) && provides.ValueKind == JsonValueKind.Array)
                foreach (var provided in provides.EnumerateArray())
                    if (provided.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                        capabilities.Add(name.GetString()!);
        }
        catch (JsonException) { }
        try
        {
            foreach (var capability in JsonSerializer.Deserialize<string[]>(grantedCapabilitiesJson ?? "[]") ?? [])
                if (!string.IsNullOrWhiteSpace(capability)) capabilities.Add(capability);
        }
        catch (JsonException) { }
        return (roles.Distinct(StringComparer.Ordinal).ToArray(),
            specializations.Distinct(StringComparer.Ordinal).ToArray(), capabilities.ToArray());
    }

    private static void ValidateStageAssignments(
        bool executable,
        string? initialStageKey,
        IReadOnlyList<WorkOrchestrationStage> stages,
        IReadOnlyList<Wire.WorkStageAssignment> assignments)
    {
        if (!executable)
        {
            if (assignments.Count > 0)
                throw new ArgumentException("Container work items cannot have execution-stage assignments.");
            return;
        }
        if (stages.Count == 0)
            throw new ArgumentException("The board must have a published orchestration policy before executable work is created.");
        var required = stages.Where(x => x.Type is WorkOrchestrationStageType.AgentExecution or
                WorkOrchestrationStageType.ManualWork or WorkOrchestrationStageType.MemberExecution or
                WorkOrchestrationStageType.ManagerApproval or
                WorkOrchestrationStageType.TrustedPlatformAction)
            .ToDictionary(x => x.Key, StringComparer.Ordinal);
        if (assignments.Select(x => x.StageKey).Distinct(StringComparer.Ordinal).Count() != assignments.Count ||
            assignments.Any(x => !required.ContainsKey(x.StageKey)))
            throw new ArgumentException("A stage may have only one assignment and must belong to the published work policy.");
        var selfReview = WorkAssignmentIndependence.FindSelfReviewStages(assignments.Select(a =>
            (a.StageKey, a.AgentInstallationId, a.OrganizationUserId, a.Requirements?.RequiredRoleKey)));
        if (selfReview.Count > 0)
            throw new ArgumentException($"Code authors cannot review their own delivery. Assign an independent owner for: {string.Join(", ", selfReview)}.");
        foreach (var assignment in assignments)
        {
            var stage = required[assignment.StageKey];
            if (!Enum.TryParse<WorkOrchestrationPrincipalKind>(assignment.PrincipalKind, true, out var principal))
                throw new ArgumentException($"Stage '{assignment.StageKey}' has an invalid principal kind.");
            if (principal == WorkOrchestrationPrincipalKind.Unassigned)
                throw new ArgumentException($"Stage '{assignment.StageKey}' must be omitted until it has an assignee.");
            if (stage.Type == WorkOrchestrationStageType.AgentExecution &&
                (principal != WorkOrchestrationPrincipalKind.AgentInstallation || !assignment.AgentInstallationId.HasValue))
                throw new ArgumentException($"Agent stage '{stage.Key}' requires an exact installation.");
            if (stage.Type == WorkOrchestrationStageType.ManualWork &&
                (principal != WorkOrchestrationPrincipalKind.Human || !assignment.OrganizationUserId.HasValue))
                throw new ArgumentException($"Manual stage '{stage.Key}' requires a human assignee.");
            if (stage.Type == WorkOrchestrationStageType.MemberExecution &&
                !((principal == WorkOrchestrationPrincipalKind.Human && assignment.OrganizationUserId.HasValue) ||
                  (principal == WorkOrchestrationPrincipalKind.AgentInstallation && assignment.AgentInstallationId.HasValue)))
                throw new ArgumentException($"Member stage '{stage.Key}' requires an exact human or agent assignee.");
            if (stage.Type == WorkOrchestrationStageType.ManagerApproval && principal != WorkOrchestrationPrincipalKind.BoardManager)
                throw new ArgumentException($"Approval stage '{stage.Key}' must use the board manager.");
            if (stage.Type == WorkOrchestrationStageType.TrustedPlatformAction &&
                (principal != WorkOrchestrationPrincipalKind.PlatformAction || string.IsNullOrWhiteSpace(assignment.PlatformAction)))
                throw new ArgumentException($"Platform stage '{stage.Key}' requires a trusted action.");
            if ((assignment.Requirements is null) != (assignment.SelectionEvidence is null))
                throw new ArgumentException($"Stage '{assignment.StageKey}' requires both assignment requirements and selection evidence.");
            if (assignment.SelectionEvidence is not null &&
                assignment.SelectionEvidence.AgentInstallationId != assignment.AgentInstallationId)
                throw new ArgumentException($"Stage '{assignment.StageKey}' selection evidence identifies a different installation.");
        }
        var initialStage = string.IsNullOrWhiteSpace(initialStageKey)
            ? null
            : stages.SingleOrDefault(x => x.Key == initialStageKey);
        if (initialStage is null)
            throw new ArgumentException("The published work policy does not have a valid initial work stage.");
        if ((initialStage.Type is WorkOrchestrationStageType.AgentExecution or
                WorkOrchestrationStageType.ManualWork or WorkOrchestrationStageType.MemberExecution) &&
            assignments.All(x => !x.StageKey.Equals(initialStageKey, StringComparison.Ordinal)))
            throw new ArgumentException(
                $"Initial stage '{initialStageKey}' requires an exact assignment before work is executable.");
    }

    private async Task<string> ResolveBoardKeyAsync(
        Guid organizationId, string? requested, string name, CancellationToken cancellationToken)
    {
        var seed = string.IsNullOrWhiteSpace(requested)
            ? new string(name.Where(char.IsLetterOrDigit).Take(6).ToArray())
            : requested.Trim();
        seed = seed.ToUpperInvariant();
        if (seed.Length < 2) seed = $"B{seed}1";
        if (seed.Length > 12 || !char.IsLetter(seed[0]) || seed.Any(x => !char.IsLetterOrDigit(x)))
            throw new ArgumentException("Board key must be 2-12 uppercase letters or digits and begin with a letter.");
        var candidate = seed;
        var suffix = 2;
        while (await db.WorkBoards.AsNoTracking().AnyAsync(
                   x => x.OrganizationId == organizationId && x.Key == candidate, cancellationToken))
        {
            var tail = (suffix++).ToString();
            candidate = $"{seed[..Math.Min(seed.Length, 12 - tail.Length)]}{tail}";
        }
        return candidate;
    }

    private async Task<Wire.WorkItem> ToAgentItemAsync(
        WorkTask item,
        CancellationToken cancellationToken)
    {
        var employeeName = item.AssignedEmployeeId.HasValue
            ? await db.CoreOrganizationUsers.AsNoTracking()
                .Where(x => x.Id == item.AssignedEmployeeId)
                .Select(x => x.DisplayName)
                .SingleOrDefaultAsync(cancellationToken)
            : null;
        var result = ToAgentItem(item);
        return result with { AssignedDisplayName = employeeName };
    }

    private static Wire.SoftwareDevelopmentBrief? DeliveryDevelopmentBrief(string? json)
    {
        var delivery = DeserializeJson<Wire.WorkItemDeliverySpecification>(json);
        return delivery is null || delivery.DeliveryKind == "Artifact" ? null : new(delivery.RepositoryId, "software-development-polyglot-v1",
            delivery.Requirements, delivery.AcceptanceCriteria, delivery.Constraints) { QualityGateColumnId = delivery.QualityGateColumnId };
    }

    private static Wire.SoftwareDevelopmentBrief? DeserializeDevelopmentBrief(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<Wire.SoftwareDevelopmentBrief>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static T? DeserializeJson<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return default;
        try
        {
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static Wire.WorkSprint ToAgentSprint(
        WorkSprint sprint,
        int itemCount,
        int completedItemCount,
        decimal plannedPoints = 0,
        decimal completedPoints = 0) => new(
        sprint.Id, sprint.BoardId, sprint.Name, sprint.Goal,
        sprint.Status.ToString(), sprint.StartsAt, sprint.EndsAt,
        sprint.StartedAt, sprint.CompletedAt, sprint.CapacityPoints,
        itemCount, completedItemCount, plannedPoints, completedPoints, sprint.Revision)
    {
        Sequence = sprint.Sequence
    };

    private static Wire.WorkSprintReport ToWireReport(
        WorkSprintReportResponse report) => new(
        report.BoardId,
        report.CompletedSprintCount,
        report.AverageVelocity,
        report.TotalCompletedPoints,
        report.AverageCapacityUtilizationPercent,
        report.Sprints.Select(snapshot => new Wire.WorkSprintSnapshot(
            snapshot.Id,
            snapshot.SprintId,
            snapshot.SprintName,
            snapshot.Goal,
            snapshot.StartedAt,
            snapshot.CompletedAt,
            snapshot.CapacityPoints,
            snapshot.CommittedItemCount,
            snapshot.CompletedItemCount,
            snapshot.CommittedPoints,
            snapshot.CompletedPoints,
            snapshot.Items.Select(item => new Wire.WorkSprintSnapshotItem(
                item.ItemId,
                item.Kind,
                item.Title,
                item.Status,
                item.EstimatePoints,
                item.Completed)).ToList())).ToList(),
        report.Burndown.Select(series => new Wire.WorkSprintBurndownSeries(
            series.SprintId,
            series.SprintName,
            series.Status,
            series.CapacityPoints,
            series.Points.Select(point => new Wire.WorkSprintMetricPoint(
                point.Id,
                point.OccurredAt,
                point.Reason,
                point.ScopeItemCount,
                point.CompletedItemCount,
                point.ScopePoints,
                point.CompletedPoints,
                point.RemainingPoints)).ToList())).ToList(),
        report.ActiveForecast is null
            ? null
            : new Wire.WorkSprintForecast(
                report.ActiveForecast.SprintId,
                report.ActiveForecast.SprintName,
                report.ActiveForecast.RemainingPoints,
                report.ActiveForecast.AverageVelocity,
                report.ActiveForecast.ProjectedSprintsRequired,
                report.ActiveForecast.IsOverCapacity)
            {
                GeneratedAt = report.ActiveForecast.GeneratedAt,
                EarliestCompletionAt = report.ActiveForecast.EarliestCompletionAt,
                LatestCompletionAt = report.ActiveForecast.LatestCompletionAt,
                HistoricalSampleCount = report.ActiveForecast.HistoricalSampleCount,
                UnestimatedItemCount = report.ActiveForecast.UnestimatedItemCount,
                BlockingItemCount = report.ActiveForecast.BlockingItemCount,
                Basis = report.ActiveForecast.Basis
            });

    private async Task<Wire.WorkItemTypeDefinition> RequireWorkItemTypeAsync(
        WorkBoard board,
        string typeKey,
        string? parentTypeKey,
        CancellationToken cancellationToken)
    {
        if (board.WorkstreamId.HasValue)
        {
            var definitionJson = await (from workstream in db.Workstreams.AsNoTracking()
                    join profile in db.WorkstreamProfileDefinitions.AsNoTracking()
                        on new { Key = workstream.ProfileKey!, Version = workstream.ProfileVersion!.Value, Digest = workstream.ProfileDefinitionDigest! }
                        equals new { profile.Key, profile.Version, Digest = profile.DefinitionDigest }
                    where workstream.Id == board.WorkstreamId.Value && profile.DefaultBoardProfileKey == board.ProfileKey
                    select profile.DefinitionJson).SingleOrDefaultAsync(cancellationToken);
            if (definitionJson is not null)
            {
                var declared = WorkstreamProfileWorkTypeCatalog.Read(definitionJson, board.ProfileKey);
                if (declared.Count > 0)
                    return WorkstreamProfileWorkTypeCatalog.RequireType(
                        definitionJson, board.ProfileKey, typeKey, parentTypeKey);
            }
        }
        return PlatformWorkTypeCatalog.RequireType(board.ProfileKey, typeKey, parentTypeKey);
    }

    private static Guid? ParseGuid(string? value) =>
        Guid.TryParse(value, out var parsed) ? parsed : null;

    private sealed record ExecutionAssignmentSnapshot(
        Guid WorkItemId,
        string StageKey,
        WorkOrchestrationPrincipalKind PrincipalKind,
        Guid? OrganizationUserId,
        Guid? AgentInstallationId,
        string? PlatformAction,
        string? RequirementsJson = null,
        string? SelectionEvidenceJson = null);

    private sealed record ProfileExecutionDefinition(
        Wire.WorkBoardWorkflowTemplate? BoardWorkflow,
        Wire.WorkOrchestrationProfileTemplate? Orchestration);

    private sealed record VerifiedProposalApproval(
        Guid EmployeeId, Guid InstallationId, Guid SessionId, string ArtifactDigest);
    private sealed record RoleReviewer(Guid EmployeeId, Guid InstallationId);

    private static CapabilityResult Success<T>(string requestId, T payload) => new()
    {
        RequestId = requestId,
        Succeeded = true,
        ContentType = "application/json",
        Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions))
    };

    private static CapabilityResult Failure(
        string requestId,
        PlatformCapabilityErrorCode code,
        string message) => new()
        {
            RequestId = requestId,
            Succeeded = false,
            ContentType = "application/json",
            Error = message,
            Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(
                new PlatformCapabilityError(code, message), JsonOptions))
        };


    /// <summary>A ticket's declared verification is read by the author, the reviewer and QA, so reject malformed ones.</summary>
    internal static void ValidateDeclaredVerifications(Wire.WorkItemPlanningSpecification? planning)
    {
        // Also checks interaction criterion indexes against the planning and that interaction has a browser smoke beside it.
        var issues = Wire.WorkItemVerifications.ValidatePlanning(planning);
        if (issues.Count > 0) throw new ArgumentException(string.Join(" ", issues));
    }
}
