using System.Data;
using System.Text.Json;
using CSweet.Application.Security;
using CSweet.Application.WorkManagement;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrationService(
    CSweetDbContext db,
    TimeProvider timeProvider,
    IScopedActionAuthorizationService? authorization = null,
    CSweet.Application.SourceControl.ITrustedSourceControlHostClient? sourceControlHost = null) : IWorkOrchestrationService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<WorkOrchestrationPolicyResponse?> GetPolicyAsync(
        Guid organizationId, Guid boardId, Guid applicationUserId,
        CancellationToken cancellationToken = default)
    {
        await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var policy = await LoadPolicyAsync(organizationId, boardId, cancellationToken);
        return policy is null ? null : ToPolicyResponse(policy);
    }

    public async Task<Shared.WorkOrchestrationPolicyRevision> SavePolicyRevisionAsync(
        Guid organizationId, Guid boardId, Guid applicationUserId,
        SaveWorkOrchestrationPolicyRequest request,
        CancellationToken cancellationToken = default)
    {
        var member = await RequireManagerAsync(
            organizationId, boardId, applicationUserId, cancellationToken);
        ValidateIdempotencyKey(request.IdempotencyKey);
        var errors = (await ValidateProposalAsync(boardId, request, cancellationToken)).Errors;
        if (errors.Count > 0) throw new WorkOrchestrationValidationException(errors);

        var policy = await db.WorkOrchestrationPolicies
            .Include(x => x.Revisions)
            .SingleOrDefaultAsync(x => x.BoardId == boardId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        if (policy is null)
        {
            policy = new WorkOrchestrationPolicy
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, BoardId = boardId,
                Name = request.Name.Trim(), CreatedAt = now, UpdatedAt = now
            };
            db.WorkOrchestrationPolicies.Add(policy);
        }

        var revision = new WorkOrchestrationPolicyRevision
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, BoardId = boardId,
            PolicyId = policy.Id, Revision = (policy.Revisions.Count == 0 ? 0 : policy.Revisions.Max(x => x.Revision)) + 1,
            Name = request.Name.Trim(), InitialStageKey = request.InitialStageKey,
            MergeMode = request.MergeMode,
            GlobalConcurrencyLimit = request.Concurrency.Global,
            OrganizationConcurrencyLimit = request.Concurrency.Organization,
            BoardConcurrencyLimit = request.Concurrency.Board,
            DefaultStageConcurrencyLimit = request.Concurrency.DefaultStage,
            DefaultAssigneeConcurrencyLimit = request.Concurrency.DefaultAssignee,
            CreatedAt = now
        };
        revision.Stages = request.Stages.Select(stage => new WorkOrchestrationStage
        {
            Id = Guid.NewGuid(), PolicyRevisionId = revision.Id, Key = stage.Key,
            Name = stage.Name.Trim(), Type = ParseStageType(stage.StageType), ColumnId = stage.ColumnId,
            Instructions = stage.Instructions, InputSchemaJson = stage.InputSchemaJson,
            OutputSchemaJson = stage.OutputSchemaJson, TimeoutSeconds = stage.TimeoutSeconds,
            ConcurrencyLimit = stage.ConcurrencyLimit, MaximumAttempts = stage.RetryPolicy.MaximumAttempts,
            InitialRetryDelaySeconds = stage.RetryPolicy.InitialDelaySeconds,
            MaximumRetryDelaySeconds = stage.RetryPolicy.MaximumDelaySeconds,
            PlatformAction = stage.PlatformAction, IsSuccessfulTerminal = stage.IsSuccessfulTerminal
        }).ToList();
        revision.Transitions = request.Transitions.Select(transition => new WorkOrchestrationTransition
        {
            Id = Guid.NewGuid(), PolicyRevisionId = revision.Id,
            FromStageKey = transition.FromStageKey, OutcomeCode = transition.OutcomeCode,
            ToStageKey = transition.ToStageKey, MaximumTraversals = transition.MaximumTraversals
        }).ToList();
        policy.Name = request.Name.Trim(); policy.UpdatedAt = now;
        db.WorkOrchestrationPolicyRevisions.Add(revision);
        AddEvent(organizationId, boardId, Guid.Empty, null, null, null,
            "policy.revision.created", new
            {
                policyId = policy.Id,
                revisionId = revision.Id,
                revisionNumber = revision.Revision,
                managerId = member.Id,
                request.IdempotencyKey
            });
        await db.SaveChangesAsync(cancellationToken);
        return ToContract(revision);
    }

    public async Task<Shared.WorkOrchestrationPolicyRevision> PublishPolicyRevisionAsync(
        Guid organizationId, Guid boardId, Guid applicationUserId,
        PublishWorkOrchestrationPolicyRequest request,
        CancellationToken cancellationToken = default)
    {
        var member = await RequireManagerAsync(
            organizationId, boardId, applicationUserId, cancellationToken);
        ValidateIdempotencyKey(request.IdempotencyKey);
        var board = await db.WorkBoards.Include(x => x.Columns)
            .SingleAsync(x => x.Id == boardId && x.OrganizationId == organizationId, cancellationToken);
        var revision = await db.WorkOrchestrationPolicyRevisions
            .Include(x => x.Policy).Include(x => x.Stages).Include(x => x.Transitions)
            .SingleOrDefaultAsync(x => x.Id == request.RevisionId && x.BoardId == boardId, cancellationToken)
            ?? throw new KeyNotFoundException("Policy revision was not found.");
        var errors = ValidateRevision(revision, board.Columns.Select(x => x.Id).ToHashSet());
        if (errors.Count > 0) throw new WorkOrchestrationValidationException(errors);
        var now = timeProvider.GetUtcNow();
        revision.IsPublished = true;
        revision.PublishedAt = now;
        revision.PublishedByOrganizationUserId = member.Id;
        revision.Policy!.PublishedRevisionId = revision.Id;
        revision.Policy.UpdatedAt = now;
        AddEvent(organizationId, boardId, Guid.Empty, null, null, null,
            "policy.revision.published", new
            {
                revision.PolicyId,
                revisionId = revision.Id,
                revisionNumber = revision.Revision,
                managerId = member.Id,
                request.IdempotencyKey
            });
        await db.SaveChangesAsync(cancellationToken);
        return ToContract(revision);
    }

    public async Task<Shared.WorkSprintPreflightResult> PreflightAsync(
        Guid organizationId, Guid boardId, Guid sprintId, Guid applicationUserId,
        CancellationToken cancellationToken = default)
    {
        var member = await RequireManagerAsync(
            organizationId, boardId, applicationUserId, cancellationToken);
        return await PreflightCoreAsync(organizationId, boardId, sprintId, member.Id, cancellationToken);
    }

    private void AdmitItems(WorkSprintExecution execution, WorkOrchestrationPolicyRevision policy,
        IEnumerable<WorkTask> items, Guid manager, DateTimeOffset now, bool existing)
    {
        var snapshots = !existing ? new List<AssignmentSnapshot>() :
            JsonSerializer.Deserialize<List<AssignmentSnapshot>>(execution.AssignmentSnapshotJson, JsonOptions)!;
        snapshots.AddRange(items.SelectMany(item => item.StageAssignments.Select(assignment => new AssignmentSnapshot(
            item.Id, assignment.StageKey, assignment.PrincipalKind, assignment.OrganizationUserId,
            assignment.AgentInstallationId, assignment.PlatformAction, assignment.RequirementsJson, assignment.SelectionEvidenceJson))));
        execution.AssignmentSnapshotJson = JsonSerializer.Serialize(snapshots, JsonOptions);
        foreach (var item in items)
        {
            var itemExecution = new WorkItemExecution
            {
                Id = Guid.NewGuid(), SprintExecutionId = execution.Id, WorkItemId = item.Id,
                SprintExecution = execution, WorkItem = item,
                ItemIdentifier = item.Identifier!, CurrentStageKey = policy.InitialStageKey,
                Status = WorkItemExecutionStatus.Pending, CreatedAt = now, UpdatedAt = now
            };
            execution.Items.Add(itemExecution);
            CreateStageExecution(itemExecution, policy.Stages.Single(x => x.Key == policy.InitialStageKey), item.StageAssignments, manager, now);
            if (existing) db.WorkItemExecutions.Add(itemExecution);
        }
    }

    public async Task<Shared.WorkSprintExecutionResponse> StartAsync(
        Guid organizationId, Guid boardId, Guid sprintId, Guid applicationUserId,
        WorkOrchestrationControlRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateIdempotencyKey(request.IdempotencyKey);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var member = await RequireManagerAsync(
            organizationId, boardId, applicationUserId, cancellationToken);
        var existing = await db.WorkSprintExecutions
            .Include(x => x.Items).ThenInclude(x => x.Stages).ThenInclude(x => x.Attempts)
            .SingleOrDefaultAsync(x => x.SprintId == sprintId, cancellationToken);
        if (existing is not null && (existing.Status != WorkSprintExecutionStatus.AwaitingAcceptance ||
            !await db.CoreWorkTasks.AnyAsync(t => t.SprintId == sprintId && t.IsExecutable &&
                !db.WorkItemExecutions.Any(e => e.SprintExecutionId == existing.Id && e.WorkItemId == t.Id), cancellationToken)))
            return ToResponse(existing);

        var sprint = await db.WorkSprints.SingleOrDefaultAsync(x =>
            x.Id == sprintId && x.BoardId == boardId && x.OrganizationId == organizationId,
            cancellationToken) ?? throw new KeyNotFoundException("Sprint was not found.");
        if (sprint.Revision != request.ExpectedRevision)
            throw new DbUpdateConcurrencyException("The sprint changed since it was loaded.");
        var preflight = await PreflightCoreAsync(
            organizationId, boardId, sprintId, member.Id, cancellationToken);
        if (!preflight.IsValid) throw new WorkOrchestrationValidationException(preflight.Errors);

        var policy = await db.WorkOrchestrationPolicyRevisions.AsNoTracking()
            .Include(x => x.Stages).Include(x => x.Transitions)
            .SingleAsync(x => x.Id == preflight.PolicyRevisionId, cancellationToken);
        var board = await db.WorkBoards.AsNoTracking().SingleAsync(x => x.Id == boardId, cancellationToken);
        var items = await db.CoreWorkTasks.Include(x => x.StageAssignments)
            .Where(x => x.SprintId == sprintId && x.IsExecutable && x.OrganizationId == organizationId && x.BoardId == boardId)
            .OrderByDescending(x => x.Priority).ThenBy(x => x.BoardRank).ThenBy(x => x.CreatedAt).ThenBy(x => x.Identifier)
            .ToListAsync(cancellationToken);
        if (existing is not null) items.RemoveAll(t => existing.Items.Any(e => e.WorkItemId == t.Id));
        var now = timeProvider.GetUtcNow();
        var execution = existing ?? new WorkSprintExecution
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, BoardId = boardId,
            SprintId = sprintId, PolicyRevisionId = policy.Id,
            StartedByOrganizationUserId = member.Id, Status = WorkSprintExecutionStatus.Active,
            PolicySnapshotJson = JsonSerializer.Serialize(ToContract(policy), JsonOptions),
            StartedAt = now, UpdatedAt = now
        };
        AdmitItems(execution, policy, items, board.ManagerOrganizationUserId!.Value, now, existing != null);
        foreach (var item in items)
        {
            var itemExecution = execution.Items.Single(e => e.WorkItemId == item.Id);
            var initial = WorkOrchestrationBoardState.CurrentStage(itemExecution);
            try
            {
                await IntegratedCandidateResubmission.ResumeCarriedCandidateAsync(db, sourceControlHost, initial, member.Id, now, cancellationToken);
            }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException)
            {
                initial.Status = WorkStageExecutionStatus.Blocked;
                initial.LastError = "The retained integrated candidate needs reconciliation before fresh QA: " + error.Message;
                itemExecution.Status = WorkItemExecutionStatus.Blocked; itemExecution.BlockedReason = initial.LastError;
                item.BlockReason = initial.LastError; item.Status = WorkTaskStatus.Blocked;
            }
        }
        if (existing is null) db.WorkSprintExecutions.Add(execution);
        else
        {
            await AttachRepairsAsync(sprint, existing, items, now, cancellationToken);
            execution.Status = WorkSprintExecutionStatus.Active;
            execution.UpdatedAt = now;
            execution.Revision++;
        }
        sprint.Status = WorkSprintStatus.Active; sprint.StartedAt ??= now; sprint.UpdatedAt = now; sprint.Revision++;
        AddEvent(organizationId, boardId, execution.Id, null, null, null,
            existing is null ? "sprint.execution.started" : "sprint.repairs.admitted",
            new { sprintId, policyRevisionId = policy.Id, member.Id, request.IdempotencyKey, items = items.Select(t => t.Id) });
        if (existing is null)
            await WorkOrchestrator.QueueSprintWakeAsync(db, execution, sprint, "started", now, cancellationToken);
        await WorkOrchestrationBoardState.QueueSprintChangedAsync(db, sprint,
            existing is null ? "sprint.started" : "sprint.repairs.admitted", now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        WorkItemDiscussion.SignalOrchestration();
        return ToResponse(execution);
    }

    public async Task<Shared.WorkSprintExecutionResponse?> ControlAsync(
        Guid organizationId, Guid boardId, Guid sprintId, Guid applicationUserId,
        string action, WorkOrchestrationControlRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateIdempotencyKey(request.IdempotencyKey);
        var member = await RequireManagerAsync(organizationId, boardId, applicationUserId, cancellationToken);
        var execution = await LoadExecutionAsync(organizationId, boardId, sprintId, cancellationToken);
        if (execution is null) return null;
        // A retained recovery intent may have lost its acknowledgement. Only the same
        // manager and exact cancellation may resume it, including after a host restart.
        var cancelling = string.Equals(action, "cancel", StringComparison.OrdinalIgnoreCase);
        var receipt = new { member.Id, request.Reason, request.IdempotencyKey, request.ExpectedRevision };
        if (cancelling && execution.Status == WorkSprintExecutionStatus.Cancelled)
        {
            var prior = await db.WorkOrchestrationEvents.AsNoTracking().SingleOrDefaultAsync(e =>
                e.OrganizationId == organizationId && e.BoardId == boardId && e.SprintExecutionId == execution.Id &&
                e.EventType == "sprint.execution.cancel" && e.IdempotencyKey == request.IdempotencyKey, cancellationToken);
            if (prior != null && JsonElement.DeepEquals(JsonSerializer.SerializeToElement(receipt, JsonOptions),
                    JsonSerializer.Deserialize<JsonElement>(prior.DataJson)))
                return ToResponse(execution);
        }
        if (execution.Revision != request.ExpectedRevision)
            throw new DbUpdateConcurrencyException("The sprint execution changed since it was loaded.");
        var sprint = await db.WorkSprints.SingleAsync(x => x.Id == sprintId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        switch (action.ToLowerInvariant())
        {
            case "pause" when execution.Status == WorkSprintExecutionStatus.Active:
                execution.Status = WorkSprintExecutionStatus.Paused; sprint.Status = WorkSprintStatus.Paused; break;
            case "resume" when execution.Status == WorkSprintExecutionStatus.Paused:
                execution.Status = WorkSprintExecutionStatus.Active; sprint.Status = WorkSprintStatus.Active; break;
            case "cancel" when execution.Status is WorkSprintExecutionStatus.Active or WorkSprintExecutionStatus.Paused:
                execution.Status = WorkSprintExecutionStatus.Cancelled; execution.CancelledAt = now;
                sprint.Status = WorkSprintStatus.Cancelled; sprint.CompletedAt = now;
                foreach (var item in execution.Items.Where(x => x.Status is not (WorkItemExecutionStatus.Completed or WorkItemExecutionStatus.Cancelled)))
                {
                    WorkOrchestrator.ClearCancelledInput(item);
                    item.Status = WorkItemExecutionStatus.Cancelled; item.UpdatedAt = now;
                    foreach (var stage in item.Stages.Where(x => x.Status is not (WorkStageExecutionStatus.Completed or WorkStageExecutionStatus.Cancelled)))
                    {
                        stage.Status = WorkStageExecutionStatus.Cancelled; stage.UpdatedAt = now;
                        foreach (var attempt in stage.Attempts.Where(x => x.Status is WorkExecutionAttemptStatus.Pending or WorkExecutionAttemptStatus.Running))
                        {
                            attempt.Status = WorkExecutionAttemptStatus.Cancelled; attempt.CompletedAt = now;
                            if (attempt.AgentWorkItemId.HasValue)
                            {
                                var work = await db.AgentWorkItems.SingleOrDefaultAsync(x => x.Id == attempt.AgentWorkItemId, cancellationToken);
                                if (work is not null && work.Status is AgentWorkStatus.Pending or AgentWorkStatus.Leased or AgentWorkStatus.WaitingForBudget)
                                    work.Status = AgentWorkStatus.Cancelled;
                            }
                        }
                    }
                }
                foreach (var grant in await db.ScopedActionGrants.Where(x =>
                             x.OrganizationId == organizationId &&
                             x.GrantedBySubjectKind == CSweet.Domain.Security.GrantSubjectKind.AutomationIdentity &&
                             x.GrantedBySubjectId == execution.Id && x.RevokedAt == null)
                         .ToListAsync(cancellationToken))
                {
                    grant.RevokedAt = now;
                    grant.Revision++;
                }
                break;
            default: throw new InvalidOperationException($"Cannot {action} an execution in state {execution.Status}.");
        }
        execution.Revision++; execution.UpdatedAt = now; sprint.Revision++; sprint.UpdatedAt = now;
        AddEvent(organizationId, boardId, execution.Id, null, null, null,
            $"sprint.execution.{action.ToLowerInvariant()}", receipt, cancelling ? request.IdempotencyKey : null);
        await WorkOrchestrationBoardState.QueueSprintChangedAsync(db, sprint,
            $"sprint.execution.{action.ToLowerInvariant()}", now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return ToResponse(execution);
    }

    public async Task<Shared.WorkSprintExecutionResponse?> GetExecutionAsync(
        Guid organizationId, Guid boardId, Guid sprintId, Guid applicationUserId,
        CancellationToken cancellationToken = default)
    {
        await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var execution = await LoadExecutionAsync(organizationId, boardId, sprintId, cancellationToken);
        return execution is null ? null : ToResponse(execution);
    }

    public async Task<Shared.WorkStageExecutionResponse> RetryAsync(
        Guid organizationId, Guid boardId, Guid stageExecutionId, Guid applicationUserId,
        WorkOrchestrationControlRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateIdempotencyKey(request.IdempotencyKey);
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var stage = await LoadStageAsync(organizationId, boardId, stageExecutionId, cancellationToken);
        var board = await db.WorkBoards.AsNoTracking().SingleAsync(x =>
            x.Id == boardId && x.OrganizationId == organizationId, cancellationToken);
        var isManager = board.ManagerOrganizationUserId == member.Id;
        var isAssigned = stage.PrincipalKind switch
        {
            WorkOrchestrationPrincipalKind.AgentInstallation =>
                stage.AgentInstallationId == member.AgentInstallationId,
            WorkOrchestrationPrincipalKind.Human => stage.OrganizationUserId == member.Id,
            _ => false
        };
        // A person holding the board's retry grant (the CEO, or whoever runs the board) may restart blocked
        // work as well. Agents stay limited to their own stage or the board they manage.
        var isGrantedPerson = !isManager && !isAssigned && member.EmployeeType == EmployeeType.Human &&
            await HoldsBoardGrantAsync(organizationId, member, WorkOrchestrationActions.Retry, boardId, cancellationToken);
        if (!isManager && !isAssigned && !isGrantedPerson)
            throw new UnauthorizedAccessException(
                "Only the stage assignee, the board manager, or a person with the board's retry grant may request a retry.");
        var replay = await db.WorkOrchestrationEvents.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.EventType == "stage.retry.requested" &&
            x.IdempotencyKey == request.IdempotencyKey, cancellationToken);
        if (replay is not null)
        {
            if (replay.StageExecutionId != stageExecutionId)
                throw new InvalidOperationException(
                    "The retry idempotency key is already bound to a different stage execution.");
            return ToResponse(stage);
        }
        if (stage.LastOutcomeCode == WorkOrchestrator.Faulted && stage.StageType == WorkOrchestrationStageType.Queue)
            throw new InvalidOperationException("Review the retained workflow and approve its queue repair before retrying.");
        var workItem = stage.ItemExecution!.WorkItem!;
        if (workItem.AssignmentRevision != request.ExpectedRevision)
            throw new DbUpdateConcurrencyException(
                "The ticket's assignment changed since this blocker was shown. Refresh the board and retry.");
        if (stage.Status is not (WorkStageExecutionStatus.Blocked or WorkStageExecutionStatus.Failed))
            throw new InvalidOperationException("Only blocked or failed stages may be retried.");
        var execution = stage.ItemExecution.SprintExecution!;
        if (execution.Status != WorkSprintExecutionStatus.Active || board.ArchivedAt != null || workItem.ArchivedAt != null)
            throw new InvalidOperationException("Only active work may be retried.");
        var policyKey = WorkOrchestrator.PolicyKey(stage.StageKey);
        if (stage.StageKey == Shared.ReviewVerification.Stage &&
            (stage.ItemExecution.CurrentStageKey != stage.StageKey || stage.ItemExecution.Traversal != stage.Traversal ||
             await WorkOrchestrator.ReadMeasurementAsync(db, execution, stage, cancellationToken) is not { } measurement ||
             !stage.ItemExecution.Stages.Any(s => s.Id == measurement.ReviewStageId && s.Traversal == stage.Traversal &&
                 s.Status == WorkStageExecutionStatus.Backoff && s.StageKey == "technical-review")))
            throw new InvalidOperationException("The original review or its publication changed. Reconcile the current review.");
        if (member.EmployeeType != EmployeeType.Human)
        {
            var used = WorkOrchestrator.RetryAttemptCount(stage);
            // DiagnoseTimeoutAsync verified the protected failure for this assignment. Only a
            // separate manager can grant its single diagnostic once automatic attempts run out.
            var diagnostic = isManager && !isAssigned && stage.LastError == WorkOrchestrator.TimeoutDiagnosis &&
                stage.StageType == WorkOrchestrationStageType.AgentExecution &&
                stage.Status == WorkStageExecutionStatus.Blocked && !string.IsNullOrWhiteSpace(request.Reason);
            if (!await db.WorkOrchestrationStages.AsNoTracking().AnyAsync(s =>
                    s.PolicyRevisionId == execution.PolicyRevisionId && s.Key == policyKey &&
                    (s.MaximumAttempts > used || diagnostic && s.MaximumAttempts == used),
                    cancellationToken))
                throw new InvalidOperationException("The automatic retry budget is exhausted or unavailable.");
        }
        if (isManager && member.EmployeeType != EmployeeType.Human)
            await CheckRetryRecommendationAsync(organizationId, boardId, member.Id, stage, workItem.AssignmentRevision,
                workItem.PlanningRevision, request.IdempotencyKey, cancellationToken);
        // The attempt budget bounds automatic retries. A person asking for a retry has made the decision the
        // budget was waiting for, so every manual retry grants one further attempt; if that attempt fails the
        // stage stops again and waits for the next decision.
        if (board.TeamId is { } teamId)
        {
            // Retry authority follows the actual board/stage assignment, not display role names.
            // Package roles such as Technical Director and Engineer are equally valid owners.
            if (!await db.OrganizationTeams.AsNoTracking().AnyAsync(x =>
                    x.Id == teamId && x.OrganizationId == organizationId && x.ArchivedAt == null, cancellationToken))
                throw new InvalidOperationException("An archived or missing team cannot retry work.");
            // The assignee must still be on the team. When the assignee asks, that is the caller; when a person
            // with the board's retry grant asks (the CEO is usually not a team member), it is the stage's assignee.
            var assigneeId = isAssigned ? member.Id : stage.PrincipalKind switch
            {
                WorkOrchestrationPrincipalKind.AgentInstallation => await db.CoreOrganizationUsers.AsNoTracking()
                    .Where(x => x.OrganizationId == organizationId && x.AgentInstallationId == stage.AgentInstallationId && x.IsActive)
                    .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken),
                WorkOrchestrationPrincipalKind.Human => stage.OrganizationUserId,
                _ => null
            };
            if (!isManager && assigneeId is not null && !await db.TeamMemberships.AsNoTracking().AnyAsync(x =>
                    x.TeamId == teamId && x.OrganizationId == organizationId &&
                    x.OrganizationUserId == assigneeId && x.EndedAt == null, cancellationToken))
                throw new UnauthorizedAccessException(
                    "The stage assignee is no longer an active member of the board team. Reassign the ticket, then retry.");
        }
        var directedRework = isManager || isGrantedPerson;
        var stalledReview = directedRework && await db.WorkOrchestrationEvents.AnyAsync(e =>
            e.OrganizationId == organizationId && e.StageExecutionId == stage.Id && e.EventType == "stage.rework.stalled", cancellationToken);
        var recoverTraversal = stage.LastError == WorkReworkPolicy.LegacyLimitReason || stalledReview;
        var now = timeProvider.GetUtcNow();
        // Recover the accepted review, rather than asking QA to review the same candidate again.
        if (recoverTraversal && stage.ItemExecution!.CurrentStageKey == stage.StageKey &&
            stage.ItemExecution.Traversal == stage.Traversal &&
            stage.ItemExecution.SprintExecution!.Status == WorkSprintExecutionStatus.Active &&
            WorkReworkPolicy.CompletedOutcome(stage) is { } accepted)
        {
            var pinned = await db.WorkOrchestrationPolicyRevisions.Include(x => x.Transitions)
                .SingleAsync(x => x.Id == stage.ItemExecution.SprintExecution.PolicyRevisionId, cancellationToken);
            var transition = pinned.Transitions.SingleOrDefault(x => x.FromStageKey == stage.StageKey && x.OutcomeCode == accepted.OutcomeCode);
            if (transition is not null && WorkReworkPolicy.Evaluate(stage, transition, accepted.OutcomeCode, accepted.Output)
                    is { ReviewRework: true } rework && (rework.Allowed || stalledReview))
            {
                stage.LastError = null;
                stage.ItemExecution.BlockedReason = null;
                workItem.BlockReason = null;
                workItem.ClaimEventId = null; workItem.ClaimExpiresAt = null;
                workItem.WaitingReason = null; workItem.WaitingDependencyJson = null; workItem.WaitingOnOrganizationUserId = null; workItem.NextReviewAt = null;
                AddEvent(organizationId, boardId, stage.ItemExecution.SprintExecutionId, stage.ItemExecutionId, stage.Id, null,
                    "stage.retry.requested", new { member.Id, request.Reason, request.IdempotencyKey, resumedAcceptedReview = true }, request.IdempotencyKey);
                await CompleteStageAsync(stage, accepted.Disposition, accepted.OutcomeCode, accepted.Summary,
                    accepted.Output.GetRawText(), member.Id, request.IdempotencyKey, cancellationToken, ownerDirectedRework: stalledReview);
                return ToResponse(stage);
            }
        }
        stage.Status = WorkStageExecutionStatus.Pending; stage.LastError = null; stage.RetryAt = now; stage.UpdatedAt = now;
        stage.ItemExecution!.Status = WorkItemExecutionStatus.Pending;
        stage.ItemExecution.BlockedReason = null; stage.ItemExecution.UpdatedAt = now;
        // The card leaves Blocked with the retry so the board matches what the orchestrator does next.
        workItem.Status = WorkTaskStatus.Ready; workItem.BlockReason = null;
        workItem.ClaimEventId = null; workItem.ClaimExpiresAt = null; workItem.NextReviewAt = null;
        workItem.WaitingReason = null; workItem.WaitingDependencyJson = null; workItem.WaitingOnOrganizationUserId = null;
        workItem.UpdatedAt = now; workItem.Revision++;
        var policy = await db.WorkOrchestrationPolicyRevisions.AsNoTracking()
            .Include(x => x.Stages).Include(x => x.Transitions)
            .SingleOrDefaultAsync(x => x.Id == execution.PolicyRevisionId, cancellationToken);
        if (policy is not null) WorkOrchestrationBoardState.SynchronizeAgentCard(policy, stage, now);
        if (await db.WorkBoardColumns.AnyAsync(x => x.Id == workItem.BoardColumnId &&
                x.Category == WorkBoardColumnCategory.Blocked, cancellationToken))
            workItem.BoardColumnId = policy?.Stages.SingleOrDefault(x => x.Key == policyKey)?.ColumnId
                ?? await db.WorkBoardColumns.Where(x => x.BoardId == boardId && x.Category == WorkBoardColumnCategory.ToDo)
                    .OrderByDescending(x => x.Position).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken)
                ?? workItem.BoardColumnId;
        AddEvent(organizationId, boardId, stage.ItemExecution.SprintExecutionId, stage.ItemExecutionId, stage.Id, null,
            "stage.retry.requested", new { member.Id, request.Reason, request.IdempotencyKey }, request.IdempotencyKey);
        await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
        return ToResponse(stage);
    }

    public async Task<Shared.WorkStageExecutionResponse?> RetryItemAsync(
        Guid organizationId, Guid boardId, Guid workItemId, Guid applicationUserId,
        WorkOrchestrationControlRequest request,
        CancellationToken cancellationToken = default)
    {
        // A ticket's retry targets the stage it is stopped at; the caller sees only the card and its revision.
        var item = await db.WorkItemExecutions.AsNoTracking()
            .Include(x => x.WorkItem).Include(x => x.Stages)
            .Where(x => x.WorkItemId == workItemId &&
                x.SprintExecution!.OrganizationId == organizationId && x.SprintExecution.BoardId == boardId &&
                (x.SprintExecution.Status == WorkSprintExecutionStatus.Active ||
                 x.SprintExecution.Status == WorkSprintExecutionStatus.Paused))
            .OrderByDescending(x => x.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (item?.WorkItem is null || item.Stages.Count == 0) return null;
        if (item.WorkItem.Revision != request.ExpectedRevision)
            throw new DbUpdateConcurrencyException("The ticket changed since it was loaded. Refresh the board and retry.");
        var stage = WorkOrchestrationBoardState.CurrentStage(item);
        if (stage.Status is not (WorkStageExecutionStatus.Blocked or WorkStageExecutionStatus.Failed))
            throw new InvalidOperationException("This ticket is not blocked, so there is nothing to retry.");
        return await RetryAsync(organizationId, boardId, stage.Id, applicationUserId,
            request with { ExpectedRevision = item.WorkItem.AssignmentRevision }, cancellationToken);
    }

    private async Task<bool> HoldsBoardGrantAsync(
        Guid organizationId, OrganizationUser member, string action, Guid boardId, CancellationToken cancellationToken)
    {
        if (authorization is null) return false;
        var decision = await authorization.AuthorizeAsync(organizationId, GrantSubjectKind.OrganizationUser,
            member.Id, action, GrantScopeKind.Board, boardId, cancellationToken);
        return decision.Allowed;
    }

    public async Task<Shared.WorkStageExecutionResponse> CompleteManualAsync(
        Guid organizationId, Guid boardId, Guid stageExecutionId, Guid applicationUserId,
        Shared.CompleteManualWorkStageRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateIdempotencyKey(request.IdempotencyKey);
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var stage = await LoadStageAsync(organizationId, boardId, stageExecutionId, cancellationToken);
        if ((stage.StageType != WorkOrchestrationStageType.ManualWork &&
             stage.StageType != WorkOrchestrationStageType.MemberExecution) ||
            stage.PrincipalKind != WorkOrchestrationPrincipalKind.Human ||
            stage.OrganizationUserId != member.Id)
            throw new UnauthorizedAccessException("Only the assigned human may complete this manual stage.");
        if (request.BoardId != boardId || request.SprintExecutionId != stage.ItemExecution!.SprintExecutionId || request.StageExecutionId != stage.Id)
            throw new InvalidOperationException("The manual decision must reference the exact current execution scope.");
        var replay = stage.Attempts.SingleOrDefault(x => x.IdempotencyKey == request.IdempotencyKey && x.Status == WorkExecutionAttemptStatus.Completed);
        if (replay is not null)
        {
            var prior = JsonSerializer.Deserialize<Shared.WorkExecutionOutcomeV1>(replay.ResultJson!, JsonOptions)!;
            if (prior.OutcomeCode != request.OutcomeCode || prior.Summary != request.Summary || prior.Output.GetRawText() != request.Output.GetRawText() ||
                JsonSerializer.Serialize(prior.Evidence, JsonOptions) != JsonSerializer.Serialize(request.Evidence, JsonOptions))
                throw new InvalidOperationException("The manual decision key was reused for different evidence.");
            return ToResponse(stage);
        }
        if (stage.ItemExecution!.WorkItem!.DeliverySpecificationJson is { } deliveryJson &&
            JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(deliveryJson, JsonOptions)?.DeliveryPlanId.HasValue == true)
        {
            await ValidateManualDeliveryAsync(stage, request, cancellationToken);
            var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecutionId = stage.Id, Attempt = stage.Attempts.Count + 1,
                Status = WorkExecutionAttemptStatus.Completed, IdempotencyKey = request.IdempotencyKey,
                CreatedAt = timeProvider.GetUtcNow(), CompletedAt = timeProvider.GetUtcNow() };
            var result = new Shared.WorkExecutionOutcomeV1(stage.Id, attempt.Id, Shared.WorkExecutionDispositions.Completed,
                request.OutcomeCode, request.Summary, request.Output, request.Evidence, []);
            attempt.ResultJson = JsonSerializer.Serialize(result, JsonOptions);
            stage.Attempts.Add(attempt);
            db.WorkExecutionAttempts.Add(attempt);
            await WorkItemDiscussion.RecordSeparateFindingsAsync(db, stage.ItemExecution.SprintExecution!, stage, attempt,
                result, attempt.CreatedAt, cancellationToken);
        }
        await CompleteStageAsync(stage, "Completed", request.OutcomeCode, request.Summary,
            request.Output.GetRawText(), member.Id, request.IdempotencyKey, cancellationToken);
        return ToResponse(stage);
    }

    public async Task<Shared.WorkStageExecutionResponse> DecideApprovalAsync(
        Guid organizationId, Guid boardId, Guid stageExecutionId, Guid applicationUserId,
        Shared.DecideWorkApprovalStageRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateIdempotencyKey(request.IdempotencyKey);
        var member = await RequireManagerAsync(organizationId, boardId, applicationUserId, cancellationToken);
        var stage = await LoadStageAsync(organizationId, boardId, stageExecutionId, cancellationToken);
        if (request.BoardId != boardId || request.StageExecutionId != stageExecutionId ||
            request.SprintExecutionId != stage.ItemExecution!.SprintExecutionId)
            throw new InvalidOperationException("The decision does not reference the requested board, sprint execution and stage.");
        if (stage.StageType != WorkOrchestrationStageType.ManagerApproval)
            throw new InvalidOperationException("This is not an approval stage.");
        if (stage.OrganizationUserId != member.Id)
            throw new UnauthorizedAccessException("Only the current manager assigned to this approval stage may decide it.");
        if (string.IsNullOrWhiteSpace(request.Summary))
            throw new ArgumentException("An approval decision requires a review summary.");
        var outcome = request.Approved ? PlatformStageOutcomes.Approved : PlatformStageOutcomes.Rejected;
        var prior = await db.WorkOrchestrationEvents.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.EventType == "stage.completed" &&
            x.IdempotencyKey == request.IdempotencyKey, cancellationToken);
        if (prior is not null)
        {
            using var evidence = JsonDocument.Parse(prior.DataJson);
            if (prior.StageExecutionId != stageExecutionId ||
                evidence.RootElement.GetProperty("actorId").GetGuid() != member.Id ||
                evidence.RootElement.GetProperty("outcomeCode").GetString() != outcome ||
                evidence.RootElement.GetProperty("summary").GetString() != request.Summary)
                throw new InvalidOperationException("The approval idempotency key is already bound to a different decision.");
            return ToResponse(stage);
        }
        if (stage.Status != WorkStageExecutionStatus.WaitingForApproval ||
            stage.ItemExecution.Status != WorkItemExecutionStatus.WaitingForApproval ||
            stage.ItemExecution.CurrentStageKey != stage.StageKey || stage.ItemExecution.Traversal != stage.Traversal ||
            stage.ItemExecution.SprintExecution!.Status != WorkSprintExecutionStatus.Active)
            throw new InvalidOperationException("Only the current waiting approval in an active sprint may be decided.");
        await CompleteStageAsync(stage, "Completed", outcome,
            request.Summary, "{}", member.Id, request.IdempotencyKey, cancellationToken);
        return ToResponse(stage);
    }

    private async Task<Shared.WorkSprintPreflightResult> PreflightCoreAsync(
        Guid organizationId, Guid boardId, Guid sprintId, Guid managerId,
        CancellationToken cancellationToken, ActiveAdmission? admission = null)
    {
        var errors = new List<Shared.WorkOrchestrationValidationError>();
        var board = await db.WorkBoards.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == boardId && x.OrganizationId == organizationId, cancellationToken);
        var sprint = await db.WorkSprints.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == sprintId && x.BoardId == boardId && x.OrganizationId == organizationId, cancellationToken);
        if (board is null || sprint is null)
            return new(false, boardId, sprintId, null, [new("sprint.not_found", "Board or sprint was not found.")]);
        if (board.ManagerOrganizationUserId != managerId)
            errors.Add(new("sprint.manager", "Only the assigned board manager may start this sprint."));
        var held = sprint.Status == WorkSprintStatus.AwaitingAcceptance
            ? await db.WorkSprintExecutions.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
                x.BoardId == boardId && x.SprintId == sprintId && x.Status == WorkSprintExecutionStatus.AwaitingAcceptance, cancellationToken)
            : null;
        if (admission == null && held is null && sprint.Status != WorkSprintStatus.Planned)
            errors.Add(new("sprint.state", "Only a Planned sprint may be started."));
        if (admission == null && await db.WorkSprintExecutions.AnyAsync(x => x.BoardId == boardId &&
                (x.Status == WorkSprintExecutionStatus.Active || x.Status == WorkSprintExecutionStatus.Paused), cancellationToken))
            errors.Add(new("sprint.active_exists", "The board already has an Active or Paused sprint."));
        var policyId = admission?.Policy ?? held?.PolicyRevisionId ?? await db.WorkOrchestrationPolicies.AsNoTracking().Where(x => x.BoardId == boardId)
            .Select(x => x.PublishedRevisionId).SingleOrDefaultAsync(cancellationToken);
        if (!policyId.HasValue)
            return new(false, boardId, sprintId, null, [.. errors, new("policy.not_published", "Publish an orchestration policy before starting the sprint.")]);
        var policy = await db.WorkOrchestrationPolicyRevisions.AsNoTracking()
            .Include(x => x.Stages).Include(x => x.Transitions)
            .SingleAsync(x => x.Id == policyId.Value, cancellationToken);
        errors.AddRange(ValidateRevision(policy,
            await db.WorkBoardColumns.AsNoTracking().Where(x => x.BoardId == boardId).Select(x => x.Id).ToHashSetAsync(cancellationToken)));
        var extra = admission?.Additions ?? Array.Empty<Guid>();
        var items = await db.CoreWorkTasks.AsNoTracking()
            .Include(x => x.StageAssignments).Include(x => x.Approvals)
            .Where(x => (x.SprintId == sprintId || extra.Contains(x.Id)) && x.IsExecutable && x.BoardId == boardId && x.OrganizationId == organizationId)
            .ToListAsync(cancellationToken);
        if (held is not null)
        {
            var prior = await db.WorkItemExecutions.AsNoTracking().Where(e => e.SprintExecutionId == held.Id)
                .Select(e => new { e.WorkItemId, e.Status }).ToListAsync(cancellationToken);
            if (prior.Any(e => e.Status is not (WorkItemExecutionStatus.Completed or WorkItemExecutionStatus.Cancelled)))
                errors.Add(new("sprint.unfinished", "The original sprint still has unfinished execution."));
            items.RemoveAll(t => prior.Any(e => e.WorkItemId == t.Id));
        }
        // Capacity zero is unconfigured. Acceptance repairs retain the original sprint's estimates.
        var capacity = admission?.Capacity ?? sprint.CapacityPoints;
        if (held is null && capacity > 0 && items.Sum(i => i.EstimatePoints ?? 0) > capacity)
            errors.Add(new("sprint.capacity", "The executable scope exceeds the sprint capacity. Reconcile the estimates or select a smaller dependency-closed scope."));
        if (admission != null)
        {
            if (!admission.Membership.SetEquals(items.Select(t => t.Id)))
                throw new DbUpdateConcurrencyException("Sprint membership changed during replanning.");
            items.RemoveAll(t => admission.Completed.Contains(t.Id));
        }
        if (items.Count == 0) errors.Add(new("sprint.empty", "The sprint has no executable work items."));
        if (board.WorkstreamId is Guid project && items.Any(i => i.ParentWorkTaskId.HasValue))
        {
            var decisions = await PlanningContributionDecisions.ForBoard(db, organizationId, project, boardId).ToListAsync(cancellationToken);
            var admissions = decisions.Select(d => (Decision: d, Basis: CSweet.Agent.SDK.ContributionAdmission.Read(
                JsonSerializer.Deserialize<JsonElement>(d.TypeDataJson!)))).Where(a => a.Basis?.BoardId == boardId).ToList();
            if (admissions.Count > 0)
            {
                var parentIds = items.Select(i => i.ParentWorkTaskId).Distinct().ToArray();
                var parents = await db.CoreWorkTasks.AsNoTracking().Where(p => p.BoardId == boardId &&
                    p.OrganizationId == organizationId && parentIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.ProposalItemKey, cancellationToken);
                var priorIds = admissions.Select(a => a.Basis!.PriorDecisionId).Distinct().ToArray();
                var directions = await db.WorkstreamDecisions.AsNoTracking().Where(d => d.OrganizationId == organizationId &&
                    d.WorkstreamId == project && priorIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, cancellationToken);
                foreach (var group in admissions.GroupBy(a => (a.Basis!.PriorDecisionId, a.Basis.StoryKey)))
                {
                    var (decision, basis) = group.OrderByDescending(a => a.Basis!.PriorRevision)
                        .ThenByDescending(a => a.Decision.CreatedAt).ThenByDescending(a => a.Decision.Id).First();
                    var decisionBasis = basis!;
                    var released = PlanningContributionDecisions.HasCurrentDirection(decisionBasis, directions.GetValueOrDefault(decisionBasis.PriorDecisionId)) &&
                        decisionBasis.Allows(decision.Status, decision.SelectedOptionId, decision.DecidedByOrganizationUserId, decision.Rationale);
                    foreach (var item in items.Where(i => i.ParentWorkTaskId is Guid parent && parents.GetValueOrDefault(parent) == decisionBasis.StoryKey))
                    {
                        if (released && item.ProposalCoordinationSessionId == decisionBasis.SessionId && item.ProposalArtifactDigest == decisionBasis.ArtifactDigest) continue;
                        errors.Add(new("item.planning_hold", $"Planning decision {decision.Id:D} requires current approval from {decisionBasis.PriorAuthorityId:D} for {decisionBasis.StoryKey}.", item.Id));
                    }
                }
            }
        }
        var sprintIds = items.Select(x => x.Id).ToHashSet();
        var acceptance = await SprintAcceptance.ReadAsync(db, organizationId, boardId, cancellationToken);
        if (held is null ? acceptance.HasPendingCompletion : acceptance.Match(sprintId, sprintIds) is null)
            errors.Add(new("sprint.awaiting_acceptance", "Admit all assigned repairs to the original sprint before starting another sprint."));
        var dependencies = await db.WorkItemDependencies.AsNoTracking()
            .Where(x => sprintIds.Contains(x.WorkItemId)).ToListAsync(cancellationToken);
        if (admission != null) dependencies.AddRange(admission.Edges);
        var statuses = await db.CoreWorkTasks.AsNoTracking().Where(x =>
                x.OrganizationId == organizationId && x.BoardId == boardId && x.ArchivedAt == null &&
                dependencies.Select(d => d.DependsOnWorkItemId).Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Status, cancellationToken);
        if (HasDependencyCycle(sprintIds, dependencies))
            errors.Add(new("sprint.dependencies_cycle", "Sprint dependencies contain a cycle."));
        foreach (var dependency in dependencies.Where(x => !sprintIds.Contains(x.DependsOnWorkItemId) &&
                     (!statuses.TryGetValue(x.DependsOnWorkItemId, out var status) || status != WorkTaskStatus.Completed)))
            errors.Add(new("item.dependency", "A dependency must be completed or included in the sprint.", dependency.WorkItemId));
        errors.AddRange(await BrowserObservationPreflight.ValidateAsync(db, board, items, dependencies, cancellationToken));
        var pipelineGaps = new Dictionary<Guid, string?>();
        foreach (var item in items)
        {
            Shared.WorkItemDeliverySpecification? delivery = null;
            var completedInputs = dependencies.Where(d => d.WorkItemId == item.Id && !sprintIds.Contains(d.DependsOnWorkItemId) &&
                statuses.TryGetValue(d.DependsOnWorkItemId, out var status) && status == WorkTaskStatus.Completed)
                .Select(d => d.DependsOnWorkItemId).Distinct().ToArray();
            try
            {
                delivery = string.IsNullOrWhiteSpace(item.DeliverySpecificationJson) ? null :
                    JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(item.DeliverySpecificationJson, JsonOptions);
                var planning = string.IsNullOrWhiteSpace(item.PlanningSpecificationJson) ? null :
                    JsonSerializer.Deserialize<Shared.WorkItemPlanningSpecification>(item.PlanningSpecificationJson, JsonOptions);
                if (board.WorkstreamId is Guid workstream && delivery is { DeliveryKind: "Code", DeliveryPlanId: not null } &&
                    ProjectPipelines.BrowserReview(planning) && !ProjectPipelines.IndependentTask(planning) &&
                    ReachableStageKeys(policy, delivery.DeliveryKind).Contains("quality"))
                {
                    if (!pipelineGaps.TryGetValue(delivery.RepositoryId, out var gap))
                        pipelineGaps[delivery.RepositoryId] = gap = await PipelineAuthority.SprintGapAsync(
                            db, organizationId, workstream, delivery.RepositoryId, timeProvider.GetUtcNow(), cancellationToken);
                    if (gap != null) errors.Add(new("item.pipeline_readiness", gap, item.Id));
                    else if (item.StageAssignments.FirstOrDefault(a => a.StageKey == "quality")?.AgentInstallationId is Guid qa &&
                        !await ProjectPipelines.GrantedAsync(db, qa, organizationId, Shared.ProjectPipelineCapabilities.QaArtifact, cancellationToken) &&
                        await db.Set<ProjectPipeline>().AnyAsync(p => p.OrganizationId == organizationId && p.WorkstreamId == workstream &&
                            p.RepositoryId == delivery.RepositoryId && p.Status == "Active", cancellationToken))
                        errors.Add(new("assignment.pipeline_access", "Assign a reviewer with QA artifact access.", item.Id, "quality"));
                }
                var declared = (planning?.DependencyItemIds ?? []).Concat(delivery?.DependencyItemIds ?? []).Distinct();
                if (declared.Except(dependencies.Where(d => d.WorkItemId == item.Id).Select(d => d.DependsOnWorkItemId)).Any() ||
                    planning is { DependencyItemIds: null } || delivery is { DependencyItemIds: null })
                    errors.Add(new("item.dependency_binding", "The published dependency graph omits a planned or delivery input. Reconcile the ticket before starting.", item.Id));
                var evidence = await WorkOrchestrator.ReadPrerequisitesAsync(db, board, planning, completedInputs,
                    (delivery?.DeliveryKind ?? planning?.DeliveryKind) == "Artifact", cancellationToken);
                if (delivery is { DeliveryKind: "Artifact", DeliveryPlanId: not null })
                    await WorkArtifactRepositoryInput.PreflightDocumentsAsync(db, item, delivery, completedInputs, evidence, cancellationToken);
            }
            catch (Exception error) when (error is InvalidOperationException or JsonException or ArgumentException or UnauthorizedAccessException)
            {
                errors.Add(new("item.prerequisite_evidence", error is InvalidOperationException ? error.Message :
                    "Check the planning and prerequisite records.", item.Id));
            }
            var reachable = ReachableStageKeys(policy, delivery?.DeliveryKind);
            if (policy.Stages.Any(x => x.Key == "task-integration"))
            {
                try { await WorkDeliveryTaskAuthorization.RequireAsync(db, item, cancellationToken); }
                catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or ArgumentException or JsonException)
                { errors.Add(new("item.delivery_plan", error.Message, item.Id)); }
            }
            if (item.Approvals.Any(x => x.PlanningRevision != item.PlanningRevision ||
                    x.Status is not (CSweet.WorkManagement.Contracts.WorkItemApprovalStatuses.Approved or
                        CSweet.WorkManagement.Contracts.WorkItemApprovalStatuses.Waived)))
                errors.Add(new("item.approval_pending",
                    "Every required specialist approval must be current before sprint execution.", item.Id));
            if (string.IsNullOrWhiteSpace(item.DeliverySpecificationJson) &&
                !CanExecuteFromBrief(board, item, policy))
                errors.Add(new("item.delivery_not_finalized",
                    "Planning-only work must be finalized with a repository and base branch before sprint execution.",
                    item.Id));
            if (item.Status != WorkTaskStatus.Ready && admission?.Retained.Contains(item.Id) != true)
                errors.Add(new("item.not_ready", "Executable items must be Ready.", item.Id));
            if (!item.AccountableOrganizationUserId.HasValue)
                errors.Add(new("item.accountable_owner", "Executable item lacks an accountable owner.", item.Id));
            else if (!await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                         x.Id == item.AccountableOrganizationUserId &&
                         x.OrganizationId == organizationId && x.IsActive, cancellationToken))
                errors.Add(new("item.accountable_owner", "The accountable owner is no longer active.", item.Id));
            if (item.StageAssignments.Select(x => x.StageKey).Distinct(StringComparer.Ordinal).Count() !=
                item.StageAssignments.Count)
                errors.Add(new("item.assignments", "A stage may have only one assignment.", item.Id));
            foreach (var selfReview in WorkAssignmentIndependence.FindSelfReviewStages(item.StageAssignments.Select(a =>
                         (a.StageKey, a.AgentInstallationId, a.OrganizationUserId, AssignmentRole(a.RequirementsJson)))))
                errors.Add(new("assignment.self_review", "Code authors require an independent reviewer.", item.Id, selfReview));
            foreach (var required in policy.Stages.Where(x => reachable.Contains(x.Key) && IsStaffable(x.Type)))
                if (item.StageAssignments.All(x => x.StageKey != required.Key))
                    errors.Add(new("item.assignment_missing",
                        $"Assign '{required.Name}' before starting the sprint.", item.Id, required.Key));
            foreach (var assignment in item.StageAssignments)
            {
                var stage = policy.Stages.SingleOrDefault(x => x.Key == assignment.StageKey);
                if (stage is null) continue;
                if (stage.Type == WorkOrchestrationStageType.AgentExecution ||
                    stage.Type == WorkOrchestrationStageType.MemberExecution && assignment.PrincipalKind == WorkOrchestrationPrincipalKind.AgentInstallation)
                {
                    var installation = assignment.AgentInstallationId.HasValue
                        ? await ReadExecutorAsync(db, organizationId, assignment.AgentInstallationId.Value, cancellationToken)
                        : null;
                    if (ExecutionGap(installation) is { } gap)
                        errors.Add(new("assignment.agent", gap, item.Id, stage.Key, assignment.Id));
                    else
                    {
                        var eligibility = await ValidateAssignmentEvidenceAsync(
                            organizationId, board, assignment, installation!, cancellationToken);
                        if (eligibility is not null)
                            errors.Add(new("assignment.eligibility", eligibility, item.Id, stage.Key, assignment.Id));
                    }
                }
                if (stage.Type == WorkOrchestrationStageType.ManualWork &&
                    (!assignment.OrganizationUserId.HasValue ||
                     !await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                         x.Id == assignment.OrganizationUserId && x.OrganizationId == organizationId &&
                         x.IsActive && x.EmployeeType == EmployeeType.Human, cancellationToken)))
                    errors.Add(new("assignment.human", "Manual stage lacks an active human assignment.", item.Id, stage.Key, assignment.Id));
                if (stage.Type == WorkOrchestrationStageType.MemberExecution)
                {
                    if (assignment.PrincipalKind == WorkOrchestrationPrincipalKind.Human)
                    {
                        if (!assignment.OrganizationUserId.HasValue ||
                            !await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                                x.Id == assignment.OrganizationUserId && x.OrganizationId == organizationId &&
                                x.IsActive && x.EmployeeType == EmployeeType.Human, cancellationToken))
                            errors.Add(new("assignment.human", "Member stage lacks an active human assignment.", item.Id, stage.Key, assignment.Id));
                    }
                    else if (assignment.PrincipalKind != WorkOrchestrationPrincipalKind.AgentInstallation)
                    {
                        errors.Add(new("assignment.member", "Member stage requires a human or agent assignment.", item.Id, stage.Key, assignment.Id));
                    }
                }
            }
        }
        return new(errors.Count == 0, boardId, sprintId, policy.Id, errors.Select(error=>error with {
            OwnerOrganizationUserId=board.ManagerOrganizationUserId,
            NextAction=error.Code switch {
                "assignment.eligibility" or "assignment.agent" or "assignment.missing" or "assignment.member" => "reassess-staffing",
                "item.delivery_plan" => "reconcile-approved-inputs",
                "item.delivery_not_finalized" => "finalize-delivery",
                "item.approval_pending" => "resolve-approval",
                "item.dependency" => "complete-or-resequence-dependency",
                "item.browser_observation_source" => "assign-observation-to-prerequisite",
                _ => "reassess-sprint"
            }
        }).ToArray());
    }

    private static string? AssignmentRole(string? requirementsJson)
    {
        try
        {
            return requirementsJson is null ? null :
                JsonSerializer.Deserialize<Shared.WorkAssignmentRequirements>(requirementsJson, JsonOptions)?.RequiredRoleKey;
        }
        catch (JsonException) { return null; } // Malformed evidence is rejected by eligibility validation.
    }

    private async Task CompleteStageAsync(
        WorkStageExecution stage, string disposition, string outcomeCode, string summary,
        string outputJson, Guid actorId, string idempotencyKey, CancellationToken cancellationToken, bool ownerDirectedRework = false)
    {
        if (stage.Status is WorkStageExecutionStatus.Completed or WorkStageExecutionStatus.Cancelled)
            throw new InvalidOperationException("The stage is already terminal.");
        var execution = stage.ItemExecution!.SprintExecution!;
        var policy = await db.WorkOrchestrationPolicyRevisions.Include(x => x.Stages).Include(x => x.Transitions)
            .SingleAsync(x => x.Id == execution.PolicyRevisionId, cancellationToken);
        var rule = policy.Stages.Single(x => x.Key == stage.StageKey);
        if (Shared.WorkSchema.Check(rule.OutputSchemaJson, JsonSerializer.Deserialize<JsonElement>(outputJson)) is { } rejected)
            throw new WorkOrchestrationValidationException([new("stage.output", rejected.ToString(), StageKey: stage.StageKey)]);
        var transition = policy.Transitions.SingleOrDefault(x => x.FromStageKey == stage.StageKey && x.OutcomeCode == outcomeCode)
            ?? throw new InvalidOperationException($"Outcome '{outcomeCode}' is not valid for stage '{stage.StageKey}'.");
        var now = timeProvider.GetUtcNow();
        stage.Status = WorkStageExecutionStatus.Completed; stage.LastOutcomeCode = outcomeCode;
        stage.LastSummary = summary; stage.CompletedAt = now; stage.UpdatedAt = now;
        var next = policy.Stages.Single(x => x.Key == transition.ToStageKey);
        var traversal = stage.ItemExecution.Traversal + (transition.MaximumTraversals.HasValue ? 1 : 0);
        var rework = WorkReworkPolicy.Evaluate(stage, transition, outcomeCode, JsonSerializer.Deserialize<JsonElement>(outputJson));
        if (!rework.Allowed && !ownerDirectedRework)
        {
            stage.Status = rework.ReviewRework ? WorkStageExecutionStatus.Blocked : WorkStageExecutionStatus.Failed;
            stage.LastError = rework.Reason;
            stage.ItemExecution.Status = rework.ReviewRework ? WorkItemExecutionStatus.Blocked : WorkItemExecutionStatus.Failed;
            stage.ItemExecution.BlockedReason = rework.Reason;
            stage.ItemExecution.WorkItem!.Status = rework.ReviewRework ? WorkTaskStatus.Blocked : WorkTaskStatus.Failed;
            stage.ItemExecution.WorkItem.BlockReason = rework.Reason;
            if (rework.ReviewRework)
                await WorkReworkPolicy.QueueEscalationAsync(db, stage, rework, now, cancellationToken);
        }
        else
        {
            stage.ItemExecution.Traversal = traversal;
            if (transition.MaximumTraversals.HasValue && transition.ToStageKey is "development" or "specialist-execution" &&
                JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(stage.ItemExecution.WorkItem!.DeliverySpecificationJson ?? "null", JsonOptions)?.DeliveryPlanId.HasValue == true)
                stage.ItemExecution.WorkItem.AssignmentRevision++;
            stage.ItemExecution.CurrentStageKey = next.Key;
            var assignments = DeserializeAssignments(execution.AssignmentSnapshotJson)
                .Where(x => x.WorkItemId == stage.ItemExecution.WorkItemId)
                .Select(x => new WorkItemStageAssignment
                {
                    StageKey = x.StageKey, PrincipalKind = x.PrincipalKind,
                    OrganizationUserId = x.OrganizationUserId, AgentInstallationId = x.AgentInstallationId,
                    PlatformAction = x.PlatformAction,
                    RequirementsJson = x.RequirementsJson,
                    SelectionEvidenceJson = x.SelectionEvidenceJson
                }).ToList();
            var nextExecution = CreateStageExecution(stage.ItemExecution, next, assignments,
                (await db.WorkBoards.AsNoTracking().SingleAsync(x => x.Id == execution.BoardId, cancellationToken)).ManagerOrganizationUserId!.Value, now);
            db.WorkStageExecutions.Add(nextExecution);
            WorkOrchestrationBoardState.SynchronizeAgentCard(policy, nextExecution, now);
        }
        stage.ItemExecution.UpdatedAt = now; execution.UpdatedAt = now; execution.Revision++;
        AddEvent(execution.OrganizationId, execution.BoardId, execution.Id, stage.ItemExecutionId, stage.Id, null,
            "stage.completed", new { disposition, outcomeCode, summary, outputJson, actorId, idempotencyKey }, idempotencyKey);
        await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, execution, now, cancellationToken);
    }

    internal static WorkStageExecution CreateStageExecution(
        WorkItemExecution item, WorkOrchestrationStage stage,
        IEnumerable<WorkItemStageAssignment> assignments, Guid managerId, DateTimeOffset now)
    {
        var assignment = assignments.SingleOrDefault(x => x.StageKey == stage.Key);
        var isMissingStaffAssignment = assignment is null && IsStaffable(stage.Type);
        var isHumanMemberStage = stage.Type == WorkOrchestrationStageType.MemberExecution &&
                                 assignment?.PrincipalKind == WorkOrchestrationPrincipalKind.Human;
        var status = isMissingStaffAssignment
            ? WorkStageExecutionStatus.Blocked
            : stage.Type switch
        {
            WorkOrchestrationStageType.ManualWork => WorkStageExecutionStatus.WaitingForHuman,
            WorkOrchestrationStageType.MemberExecution when isHumanMemberStage => WorkStageExecutionStatus.WaitingForHuman,
            WorkOrchestrationStageType.ManagerApproval => WorkStageExecutionStatus.WaitingForApproval,
            _ => WorkStageExecutionStatus.Pending
        };
        var principal = isMissingStaffAssignment
            ? WorkOrchestrationPrincipalKind.Unassigned
            : stage.Type switch
        {
            WorkOrchestrationStageType.Queue or WorkOrchestrationStageType.Terminal => WorkOrchestrationPrincipalKind.PlatformAction,
            WorkOrchestrationStageType.ManagerApproval => WorkOrchestrationPrincipalKind.BoardManager,
            _ => assignment?.PrincipalKind ?? WorkOrchestrationPrincipalKind.PlatformAction
        };
        var execution = new WorkStageExecution
        {
            Id = Guid.NewGuid(), ItemExecutionId = item.Id, ItemExecution = item, StageKey = stage.Key,
            StageType = stage.Type, Traversal = item.Traversal, Status = status,
            PrincipalKind = principal,
            OrganizationUserId = stage.Type == WorkOrchestrationStageType.ManagerApproval ? managerId : assignment?.OrganizationUserId,
            AgentInstallationId = assignment?.AgentInstallationId,
            PlatformAction = assignment?.PlatformAction ?? stage.PlatformAction,
            LastError = isMissingStaffAssignment ? "staffing.assignment_missing" : null,
            LastSummary = isMissingStaffAssignment ? $"The board manager must assign '{stage.Name}' before this ticket can continue. Completed work is retained." : null,
            CreatedAt = now, UpdatedAt = now
        };
        item.Stages.Add(execution);
        item.CurrentStageKey = stage.Key;
        item.Status = isMissingStaffAssignment
            ? WorkItemExecutionStatus.Blocked
            : stage.Type switch
        {
            WorkOrchestrationStageType.ManualWork => WorkItemExecutionStatus.WaitingForHuman,
            WorkOrchestrationStageType.MemberExecution when isHumanMemberStage => WorkItemExecutionStatus.WaitingForHuman,
            WorkOrchestrationStageType.ManagerApproval => WorkItemExecutionStatus.WaitingForApproval,
            _ => WorkItemExecutionStatus.Pending
        };
        item.BlockedReason = isMissingStaffAssignment ? "staffing.assignment_missing" : null;
        if (isMissingStaffAssignment && item.WorkItem is not null)
        {
            item.WorkItem.Status = WorkTaskStatus.Blocked;
            item.WorkItem.BlockReason = execution.LastSummary;
        }
        return execution;
    }

    internal static HashSet<string> ReachableStageKeys(WorkOrchestrationPolicyRevision policy, string? deliveryKind = null)
    {
        var hierarchical = policy.Stages.Any(x => x.PlatformAction == CSweet.WorkManagement.Contracts.HierarchicalWorkflows.TaskIntegrationAction);
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(policy.InitialStageKey);
        while (pending.TryPop(out var key))
            if (reachable.Add(key))
                foreach (var transition in policy.Transitions.Where(x => x.FromStageKey == key &&
                    !(hierarchical && deliveryKind == "Artifact" && key is "development" or "specialist-execution" && x.ToStageKey == "technical-review") &&
                    !(hierarchical && deliveryKind == "Code" && key is "development" or "specialist-execution" && x.ToStageKey == "quality")))
                    pending.Push(transition.ToStageKey);
        return reachable;
    }

    private static bool IsStaffable(WorkOrchestrationStageType type) =>
        type is WorkOrchestrationStageType.AgentExecution or
            WorkOrchestrationStageType.ManualWork or
            WorkOrchestrationStageType.MemberExecution;

    private async Task<OrganizationUser> RequireManagerAsync(
        Guid organizationId, Guid boardId, Guid applicationUserId, CancellationToken cancellationToken)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var manager = await db.WorkBoards.AsNoTracking().Where(x => x.Id == boardId && x.OrganizationId == organizationId)
            .Select(x => x.ManagerOrganizationUserId).SingleOrDefaultAsync(cancellationToken);
        if (!manager.HasValue) throw new WorkBoardManagerRequiredException();
        if (manager != member.Id) throw new UnauthorizedAccessException("Only the assigned board manager may perform this action.");
        return member;
    }

    private async Task<OrganizationUser> ResolveMemberAsync(
        Guid organizationId, Guid applicationUserId, CancellationToken cancellationToken) =>
        await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId &&
            (x.ApplicationUserId == applicationUserId || x.AgentInstallationId == applicationUserId) &&
            x.IsActive, cancellationToken)
        ?? throw new UnauthorizedAccessException("The current user is not an active organization member.");

    private async Task<WorkOrchestrationPolicy?> LoadPolicyAsync(
        Guid organizationId, Guid boardId, CancellationToken cancellationToken) =>
        await db.WorkOrchestrationPolicies.AsNoTracking().Include(x => x.Revisions).ThenInclude(x => x.Stages)
            .Include(x => x.Revisions).ThenInclude(x => x.Transitions)
            .SingleOrDefaultAsync(x => x.OrganizationId == organizationId && x.BoardId == boardId, cancellationToken);

    private async Task<WorkSprintExecution?> LoadExecutionAsync(
        Guid organizationId, Guid boardId, Guid sprintId, CancellationToken cancellationToken) =>
        await db.WorkSprintExecutions.Include(x => x.Items).ThenInclude(x => x.WorkItem)
            .Include(x => x.Items).ThenInclude(x => x.Stages).ThenInclude(x => x.Attempts)
            .SingleOrDefaultAsync(x => x.OrganizationId == organizationId && x.BoardId == boardId && x.SprintId == sprintId, cancellationToken);

    private async Task<WorkStageExecution> LoadStageAsync(
        Guid organizationId, Guid boardId, Guid stageExecutionId, CancellationToken cancellationToken) =>
        // The current stage is also in ItemExecution.Stages. Tracking fixup loads
        // its attempts through that path; a second root Attempts include multiplies
        // every checkpoint by the entire sibling history and can time out retries.
        await db.WorkStageExecutions
            .Include(x => x.ItemExecution)!.ThenInclude(x => x!.Stages).ThenInclude(x => x.Attempts)
            .Include(x => x.ItemExecution)!.ThenInclude(x => x!.WorkItem)
            .Include(x => x.ItemExecution)!.ThenInclude(x => x!.SprintExecution)
            .SingleOrDefaultAsync(x => x.Id == stageExecutionId &&
                x.ItemExecution!.SprintExecution!.OrganizationId == organizationId &&
                x.ItemExecution.SprintExecution.BoardId == boardId, cancellationToken)
        ?? throw new KeyNotFoundException("Stage execution was not found.");

    private static bool HasDependencyCycle(IReadOnlySet<Guid> itemIds, IReadOnlyList<WorkItemDependency> dependencies)
    {
        var graph = dependencies.Where(x => itemIds.Contains(x.DependsOnWorkItemId))
            .GroupBy(x => x.WorkItemId).ToDictionary(x => x.Key, x => x.Select(y => y.DependsOnWorkItemId).ToList());
        var visiting = new HashSet<Guid>(); var visited = new HashSet<Guid>();
        bool Visit(Guid id)
        {
            if (!visiting.Add(id)) return true;
            if (visited.Contains(id)) { visiting.Remove(id); return false; }
            if (graph.TryGetValue(id, out var next) && next.Any(Visit)) return true;
            visiting.Remove(id); visited.Add(id); return false;
        }
        return itemIds.Any(Visit);
    }

    internal static Task<AgentInstallation?> ReadExecutorAsync(CSweetDbContext db, Guid organizationId,
        Guid installationId, CancellationToken token) =>
        db.AgentInstallations.AsNoTracking().Include(x => x.PackageVersion).Include(x => x.Grant)
            .SingleOrDefaultAsync(x => x.Id == installationId && x.IsEnabled &&
                x.RevisionStatus == PluginRevisionStatus.Active && x.BusinessId == organizationId.ToString(), token);

    internal static string? ExecutionGap(AgentInstallation? installation)
    {
        const string capability = Shared.WorkManagementCapabilityNames.ExecutionRun;
        if (installation?.PackageVersion?.ManifestJson is not { Length: > 0 } manifest)
            return "Assign an active installation with a published execution capability.";
        try
        {
            using var document = JsonDocument.Parse(manifest);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("provides", out var provides) ||
                provides.ValueKind != JsonValueKind.Array || provides.EnumerateArray().Count(x =>
                    x.ValueKind == JsonValueKind.Object && x.TryGetProperty("name", out var name) &&
                    name.ValueKind == JsonValueKind.String && name.GetString() == capability) != 1)
                return "Assign a package that declares work.execution.run exactly once.";
            var offers = JsonSerializer.Deserialize<string[]>(installation.Grant?.ProvidedCapabilitiesJson ?? "[]");
            return offers?.Contains(capability, StringComparer.Ordinal) == true ? null :
                "This installation lacks permission to run assigned work (work.execution.run). Check Installed Agents or reassign the work.";
        }
        catch (JsonException) { return "The installation manifest or permissions cannot be read. Check Installed Agents."; }
    }

    internal async Task<string?> ValidateAssignmentEvidenceAsync(
        Guid organizationId,
        WorkBoard board,
        WorkItemStageAssignment assignment,
        AgentInstallation installation,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(assignment.RequirementsJson) ||
            string.IsNullOrWhiteSpace(assignment.SelectionEvidenceJson))
            return string.IsNullOrWhiteSpace(assignment.RequirementsJson) &&
                   string.IsNullOrWhiteSpace(assignment.SelectionEvidenceJson)
                ? null
                : "Assigned work must provide both canonical role/skill requirements and assignment-selection evidence.";
        Shared.WorkAssignmentRequirements? requirements;
        Shared.WorkAssignmentSelectionEvidence? selection;
        try
        {
            requirements = JsonSerializer.Deserialize<Shared.WorkAssignmentRequirements>(assignment.RequirementsJson, JsonOptions);
            selection = JsonSerializer.Deserialize<Shared.WorkAssignmentSelectionEvidence>(assignment.SelectionEvidenceJson, JsonOptions);
        }
        catch (JsonException)
        {
            return "Assignment requirements or selection evidence is malformed.";
        }
        if (requirements is null || selection is null || selection.AgentInstallationId != installation.Id)
            return "Assignment selection does not bind the exact installation.";
        if (!board.TeamId.HasValue || !board.WorkstreamId.HasValue)
            return "Eligible agent execution requires team and workstream board context.";
        var teamRevision = await db.OrganizationTeams.AsNoTracking().Where(x =>
                x.Id == board.TeamId && x.OrganizationId == organizationId && x.ArchivedAt == null)
            .Select(x => (long?)x.Revision).SingleOrDefaultAsync(cancellationToken);
        var profileDigest = await db.Workstreams.AsNoTracking().Where(x =>
                x.Id == board.WorkstreamId && x.OrganizationId == organizationId)
            .Select(x => x.ProfileDefinitionDigest).SingleOrDefaultAsync(cancellationToken);
        // Selection records the historical staffing decision. A later unrelated hire is
        // not a revocation: revalidate the exact selected principal and policy below.
        if (teamRevision is null || selection.TeamRosterRevision > teamRevision ||
            !string.Equals(selection.ProfileDefinitionDigest, profileDigest, StringComparison.Ordinal))
            return "Assignment selection is stale relative to the current team roster or pinned profile.";
        var employee = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.AgentInstallationId == installation.Id && x.IsActive && x.ArchivedAt==null,
            cancellationToken);
        if (employee is null || !await db.TeamMemberships.AsNoTracking().AnyAsync(x =>
                x.TeamId == board.TeamId && x.OrganizationUserId == employee.Id && x.EndedAt == null,
                cancellationToken))
            return "Assigned installation is not an active member of the board team.";
        var policyError = ValidateManifestAssignmentPolicy(installation.PackageVersion!.ManifestJson, requirements, selection);
        if (policyError is not null) return policyError;
        using var manifest = JsonDocument.Parse(installation.PackageVersion.ManifestJson);
        var provided = manifest.RootElement.TryGetProperty("provides", out var capabilities)
            ? capabilities.EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToHashSet(StringComparer.Ordinal) : [];
        var grant = installation.Grant ?? await db.AgentInstallationGrants.AsNoTracking()
            .SingleOrDefaultAsync(g => g.AgentInstallationId == installation.Id, cancellationToken);
        var granted = grant is null ? [] : JsonSerializer.Deserialize<string[]>(grant.RequiredCapabilitiesJson, JsonOptions) ?? [];
        var approvedProvided=grant is null?[]:JsonSerializer.Deserialize<string[]>(grant.ProvidedCapabilitiesJson,JsonOptions)??[];
        provided.IntersectWith(approvedProvided);
        var requested=manifest.RootElement.TryGetProperty("requires",out var requires)
            ?requires.EnumerateArray().Select(c=>c.GetProperty("name").GetString()).ToHashSet(StringComparer.Ordinal):[];
        granted=granted.Where(requested.Contains).ToArray();
        if (requirements.RequiredCapabilityKeys.Any(c => !provided.Contains(c) && !granted.Contains(c, StringComparer.Ordinal)))
            return "Assigned installation no longer has every required execution capability.";
        return null;
    }

    internal static string? ValidateManifestAssignmentPolicy(string manifestJson,
        Shared.WorkAssignmentRequirements requirements, Shared.WorkAssignmentSelectionEvidence selection)
    {
        try
        {
            using var manifest = JsonDocument.Parse(manifestJson);
            var rolePolicy = manifest.RootElement.GetProperty("rolePolicy");
            var roles = rolePolicy.GetProperty("declaredRoleKeys").EnumerateArray()
                .Select(x => x.GetString()).Where(x => x is not null).ToHashSet(StringComparer.Ordinal);
            var skills = rolePolicy.TryGetProperty("specializationKeys", out var declaredSkills)
                ? declaredSkills.EnumerateArray().Select(x => x.GetString()).Where(x => x is not null).ToHashSet(StringComparer.Ordinal)
                : new HashSet<string?>(StringComparer.Ordinal);
            if (!CSweet.Agent.SDK.RoleTaxonomy.SatisfiesRole(roles, requirements.RequiredRoleKey))
                return "Assigned installation no longer declares a compatible core role.";
            if (requirements.RequiredSpecializationKeys.Any(x => !skills.Contains(x)))
                return "Assigned installation no longer declares every required specialization.";
            if (requirements.RequiredSpecializationKeys.Any(x =>
                    !selection.MatchedSpecializationKeys.Contains(x, StringComparer.Ordinal)))
                return "Assignment-selection evidence does not prove every required specialization.";
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return "Assigned installation manifest does not contain valid role and specialization policy.";
        }
        return null;
    }

    // General assignments can deliver evidence directly from their title and description.
    // Explicit plans and software workflows still need their finalized delivery contract.
    private static bool CanExecuteFromBrief(WorkBoard board, WorkTask item, WorkOrchestrationPolicyRevision policy)
    {
        if (board.ProfileKey != Shared.WorkBoardProfileKeys.GeneralWorkV1 ||
            item.TypeKey is not (Shared.WorkItemTypeKeys.GeneralTaskV1 or Shared.WorkItemTypeKeys.GeneralStoryV1) ||
            item.PlanningSpecificationJson is not null || item.DevelopmentBriefJson is not null ||
            item.QualityBriefJson is not null || item.ProposalItemKey is not null ||
            policy.Stages.Count != 2 || policy.Transitions.Count != 1)
            return false;

        var transition = policy.Transitions.Single();
        return transition.FromStageKey == policy.InitialStageKey && transition.OutcomeCode == "completed" &&
            policy.Stages.Any(s => s.Key == transition.FromStageKey && s.Type == WorkOrchestrationStageType.AgentExecution) &&
            policy.Stages.Any(s => s.Key == transition.ToStageKey && s.Type == WorkOrchestrationStageType.Terminal &&
                s.IsSuccessfulTerminal);
    }

    private static IReadOnlyList<Shared.WorkOrchestrationValidationError> ValidateRevision(
        WorkOrchestrationPolicyRevision revision, IReadOnlySet<Guid> columns) =>
        AnalyzeRevision(revision, columns).Errors;

    private static WorkPolicyAnalysis AnalyzeRevision(WorkOrchestrationPolicyRevision revision, IReadOnlySet<Guid> columns) =>
        WorkOrchestrationPolicyValidator.Analyze(
            revision.InitialStageKey, revision.MergeMode,
            new(revision.GlobalConcurrencyLimit, revision.OrganizationConcurrencyLimit,
                revision.BoardConcurrencyLimit, revision.DefaultStageConcurrencyLimit,
                revision.DefaultAssigneeConcurrencyLimit),
            revision.Stages.Select(ToContract).ToList(),
            revision.Transitions.Select(ToContract).ToList(), columns);

    private static Shared.WorkOrchestrationPolicyRevision ToContract(WorkOrchestrationPolicyRevision revision) => new(
        revision.PolicyId, revision.Id, revision.BoardId, revision.Revision, revision.Name,
        revision.InitialStageKey, revision.MergeMode,
        new(revision.GlobalConcurrencyLimit, revision.OrganizationConcurrencyLimit,
            revision.BoardConcurrencyLimit, revision.DefaultStageConcurrencyLimit,
            revision.DefaultAssigneeConcurrencyLimit),
        revision.Stages.Select(ToContract).ToList(), revision.Transitions.Select(ToContract).ToList(),
        revision.IsPublished, revision.CreatedAt, revision.PublishedAt);

    private static Shared.WorkOrchestrationStageDefinition ToContract(WorkOrchestrationStage stage) => new(
        stage.Key, stage.Name, stage.Type.ToString(), stage.ColumnId, stage.Instructions,
        stage.InputSchemaJson, stage.OutputSchemaJson, stage.TimeoutSeconds, stage.ConcurrencyLimit,
        new(stage.MaximumAttempts, stage.InitialRetryDelaySeconds, stage.MaximumRetryDelaySeconds),
        stage.PlatformAction, stage.IsSuccessfulTerminal);

    private static Shared.WorkOrchestrationTransitionDefinition ToContract(WorkOrchestrationTransition transition) =>
        new(transition.FromStageKey, transition.OutcomeCode, transition.ToStageKey, transition.MaximumTraversals);

    private static WorkOrchestrationPolicyResponse ToPolicyResponse(WorkOrchestrationPolicy policy) =>
        new(policy.Id, policy.BoardId, policy.PublishedRevisionId,
            policy.Revisions.OrderByDescending(x => x.Revision).Select(ToContract).ToList());

    private static Shared.WorkSprintExecutionResponse ToResponse(WorkSprintExecution execution) => new(
        execution.Id, execution.BoardId, execution.SprintId, execution.PolicyRevisionId,
        execution.StartedByOrganizationUserId, execution.Status.ToString(), execution.Revision,
        execution.StartedAt, execution.UpdatedAt, execution.CompletedAt,
        execution.Items.OrderBy(x => x.ItemIdentifier, StringComparer.Ordinal).Select(ToResponse).ToList());

    private static Shared.WorkItemExecutionResponse ToResponse(WorkItemExecution item) => new(
        item.Id, item.WorkItemId, item.ItemIdentifier, item.CurrentStageKey, item.Traversal,
        item.Status.ToString(), item.BlockedReason,
        item.Stages.OrderBy(x => x.CreatedAt).Select(ToResponse).ToList(), item.UpdatedAt);

    private static Shared.WorkStageExecutionResponse ToResponse(WorkStageExecution stage) => new(
        stage.Id, stage.StageKey, stage.StageType.ToString(), stage.Traversal, stage.Status.ToString(),
        stage.PrincipalKind.ToString(), stage.OrganizationUserId, stage.AgentInstallationId,
        stage.PlatformAction, stage.Attempts.Count, stage.LastOutcomeCode, stage.LastSummary,
        stage.LastError, stage.RetryAt, stage.UpdatedAt)
    {
        // Retry requests echo the ticket's assignment revision, so the client must be able to read it.
        AssignmentRevision = stage.ItemExecution?.WorkItem?.AssignmentRevision ?? 0,
        LatestOutcome = ReadCompletedOutcome(stage)
    };

    internal static Shared.WorkExecutionOutcomeV1? ReadCompletedOutcome(WorkStageExecution stage)
    {
        var attempt = stage.Attempts.OrderByDescending(x => x.Attempt).ThenByDescending(x => x.CreatedAt).FirstOrDefault();
        if (attempt?.Status != WorkExecutionAttemptStatus.Completed || attempt.ResultJson is null) return null;
        try
        {
            var result = JsonSerializer.Deserialize<Shared.WorkExecutionOutcomeV1>(attempt.ResultJson, JsonOptions);
            return result?.StageExecutionId == stage.Id && result.AttemptId == attempt.Id && result.Disposition is "Completed" or "Blocked" &&
                result.OutcomeCode == stage.LastOutcomeCode ? result : null;
        }
        catch (JsonException) { return null; }
    }

    private void AddEvent(
        Guid organizationId, Guid boardId, Guid sprintExecutionId,
        Guid? itemExecutionId, Guid? stageExecutionId, Guid? attemptId,
        string eventType, object data, string? idempotencyKey = null) =>
        db.WorkOrchestrationEvents.Add(new WorkOrchestrationEvent
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, BoardId = boardId,
            SprintExecutionId = sprintExecutionId, ItemExecutionId = itemExecutionId,
            StageExecutionId = stageExecutionId, AttemptId = attemptId, EventType = eventType,
            IdempotencyKey = idempotencyKey,
            DataJson = JsonSerializer.Serialize(data, JsonOptions), OccurredAt = timeProvider.GetUtcNow()
        });

    private static WorkOrchestrationStageType ParseStageType(string value) =>
        Enum.TryParse<WorkOrchestrationStageType>(value, out var parsed) ? parsed :
            throw new ArgumentException($"Unknown stage type '{value}'.");

    private static IReadOnlyList<AssignmentSnapshot> DeserializeAssignments(string json) =>
        JsonSerializer.Deserialize<List<AssignmentSnapshot>>(json, JsonOptions) ?? [];

    private static void ValidateIdempotencyKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 160)
            throw new ArgumentException("Idempotency key is required and cannot exceed 160 characters.");
    }

    internal sealed record AssignmentSnapshot(
        Guid WorkItemId, string StageKey, WorkOrchestrationPrincipalKind PrincipalKind,
        Guid? OrganizationUserId, Guid? AgentInstallationId, string? PlatformAction,
        string? RequirementsJson, string? SelectionEvidenceJson);
}

public sealed class WorkBoardManagerRequiredException()
    : InvalidOperationException("The board does not have a manager.");

public sealed class WorkOrchestrationValidationException(
    IReadOnlyList<Shared.WorkOrchestrationValidationError> errors)
    : ArgumentException("Work orchestration validation failed.")
{
    public IReadOnlyList<Shared.WorkOrchestrationValidationError> Errors { get; } = errors;
}
