using System.Text.Json;
using CSweet.Application.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;
using Facts = CSweet.WorkManagement.Contracts.WorkOperationFacts;

namespace CSweet.Infrastructure.WorkManagement;

internal static class OperationReconciliation
{
    // Reconciliation and dispatch leases are not terminal provider acknowledgements.
    internal static bool ComputeSettled(string status) => status is "Completed" or "Failed" or "Cancelled";

    // A recorded authority decision is ready for review even when it forbids
    // another dispatch. Only ComputeBroker.WasDeniedBeforeDispatch and a fresh
    // authorization can permit an actual restore on the original operation.
    internal static bool ReadyForReview(CSweet.Domain.Compute.ComputeOperation operation) =>
        ComputeSettled(operation.Status) || operation is { Status: "Blocked", FailureCode: "dispatch-authority-denied" };

    internal static async Task<(string State, Guid? Id)> SprintComputeAsync(CSweetDbContext db,
        WorkSprintExecution run, WorkStageExecution stage, CancellationToken ct)
    {
        var attempt = stage.Attempts.MaxBy(a => a.Attempt);
        var unknown = (Facts.Uncertain, (Guid?)null);
        if (attempt?.ResultJson is not { } json) return unknown;
        WorkOrchestrator.QaComputeWait? wait;
        try
        {
            var outcome = JsonSerializer.Deserialize<W.WorkExecutionOutcomeV1>(json, JsonSerializerOptions.Web);
            if (outcome?.OutcomeCode != "awaiting-compute" || outcome.StageExecutionId != stage.Id ||
                outcome.AttemptId != attempt.Id || outcome.Output.ValueKind != JsonValueKind.Object) return unknown;
            wait = outcome.Output.Deserialize<WorkOrchestrator.QaComputeWait>(JsonSerializerOptions.Web);
        }
        catch (JsonException) { return unknown; }
        if (wait?.OperationIds == null || wait.OperationIds.Count > 1) return unknown;
        if (wait.OperationIds.Count == 0) return (Facts.Waiting, null); // capacity only
        var opId = wait.OperationIds[0];
        var operation = await (from op in db.ComputeOperations.AsNoTracking()
            join env in db.ComputeEnvironments on op.EnvironmentId equals env.Id
            where op.Id == opId && env.Id == wait.EnvironmentId && op.Generation == env.Generation &&
                op.OrganizationId == run.OrganizationId && env.OrganizationId == run.OrganizationId &&
                op.InstallationId == stage.AgentInstallationId && env.InstallationId == op.InstallationId &&
                env.TeardownConfirmedAt == null && db.WorkBoards.Any(b => b.Id == run.BoardId &&
                    b.OrganizationId == env.OrganizationId && b.WorkstreamId == env.WorkstreamId && b.ArchivedAt == null)
            select op).SingleOrDefaultAsync(ct);
        if (operation == null) return unknown;
        return (operation.Status == "Blocked" ? Facts.Waiting : ProviderState([operation.Status], true), operation.Id);
    }

    internal static string ProviderState(IEnumerable<string> statuses, bool compute)
    {
        var states = statuses.ToArray();
        if (states.Length == 0) return Facts.Waiting;
        if (states.Any(x => x is "Reconciling" or "Unknown")) return Facts.Uncertain;
        if (states.Any(x => x == "Blocked")) return Facts.Waiting;
        if (states.Any(x => x is "Pending" or "Dispatching" or "Queued" or "Claimed" or "Running")) return Facts.InFlight;
        if (states.Any(x => x is "Failed" or "Cancelled" or "Superseded")) return Facts.Failed;
        return states.All(x => x == (compute ? "Completed" : "Succeeded")) ? Facts.Confirmed : Facts.Uncertain;
    }
}

public sealed partial class WorkRecoveryService
{
    private async Task<W.WorkRecoveryFacts> ReadStageAsync(Guid org, PersonalTodoActor actor,
        Guid workId, Guid stageId, CancellationToken ct)
    {
        static UnauthorizedAccessException Denied() => new("Current access to the assigned project stage is required.");
        var stage = await db.WorkStageExecutions.AsNoTracking().Include(x => x.Attempts)
            .Include(x => x.ItemExecution)!.ThenInclude(x => x!.SprintExecution)
            .Include(x => x.ItemExecution)!.ThenInclude(x => x!.WorkItem)
            .Include(x => x.DeliveryExecution)!.ThenInclude(x => x!.Plan)
            .SingleOrDefaultAsync(x => x.Id == stageId &&
                (x.ItemExecution != null && x.ItemExecution.WorkItemId == workId &&
                 x.ItemExecution.SprintExecution!.OrganizationId == org ||
                 x.DeliveryExecutionId == workId && x.DeliveryExecution!.Plan!.OrganizationId == org), ct) ?? throw Denied();
        var task = stage.ItemExecution?.WorkItem;
        var run = stage.ItemExecution?.SprintExecution;
        var delivery = stage.DeliveryExecution;
        if ((run == null) == (delivery == null)) throw Denied();
        var boardId = run?.BoardId ?? delivery!.BoardId;
        var board = await db.WorkBoards.AsNoTracking().SingleOrDefaultAsync(b => b.Id == boardId &&
            b.OrganizationId == org && b.Kind != WorkBoardKind.Personal && b.ArchivedAt == null, ct) ?? throw Denied();
        if (board.WorkstreamId is not Guid project || !await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(u =>
            u.Id == actor.OrganizationUserId && u.OrganizationId == org && u.IsActive && u.ArchivedAt == null &&
            u.AgentInstallationId == actor.AgentInstallationId, ct)) throw Denied();
        if (actor.AgentInstallationId is Guid caller &&
            !await ProjectPipelines.GrantedAsync(db, caller, org, W.WorkRecoveryCapabilities.Read, ct)) throw Denied();
        var reader = await WorkActorAuthorization.AuthorizeAsync(db, authorization, org, actor.OrganizationUserId,
            CSweet.Contracts.WorkManagement.WorkBoardActions.Read, GrantScopeKind.Board, boardId, ct);
        if (!reader.Allowed || actor.OrganizationUserId != board.ManagerOrganizationUserId &&
            actor.OrganizationUserId != delivery?.Plan?.ManagerOrganizationUserId &&
            (actor.OrganizationUserId != stage.OrganizationUserId || actor.AgentInstallationId != stage.AgentInstallationId))
            throw Denied();

        int? maximum = null;
        bool stopped;
        string digest;
        if (run != null)
        {
            if (task == null || task.OrganizationId != org || task.BoardId != boardId || task.SprintId != run.SprintId ||
                task.ArchivedAt != null || stage.ItemExecution!.CurrentStageKey != stage.StageKey ||
                stage.ItemExecution.Traversal != stage.Traversal) throw Denied();
            var key = WorkOrchestrator.PolicyKey(stage);
            maximum = await db.WorkOrchestrationPolicyRevisions.AsNoTracking()
                .Where(p => p.Id == run.PolicyRevisionId && p.OrganizationId == org && p.BoardId == boardId)
                .SelectMany(p => p.Stages).Where(s => s.Key == key).Select(s => (int?)s.MaximumAttempts).SingleOrDefaultAsync(ct);
            if (maximum == null) throw Denied();
            stopped = run.Status != WorkSprintExecutionStatus.Active || task.RequiresApproval ||
                task.Status is WorkTaskStatus.Cancelled or WorkTaskStatus.WaitingForApproval ||
                task.WaitingOnOrganizationUserId != null || task.WaitingDependencyJson != null;
            digest = MutationContent.Digest(new { run.PolicyRevisionId, task.PlanningRevision, task.MergeCommitSha,
                task.PlanningSpecificationJson, task.DeliverySpecificationJson });
        }
        else
        {
            if (delivery!.Plan is not { } plan || plan.WorkstreamId != project || plan.ScopeRevision != delivery.ScopeRevision ||
                delivery.CurrentStageKey != stage.StageKey || await db.WorkStageExecutions.AnyAsync(s =>
                    s.DeliveryExecutionId == workId && s.StageKey == stage.StageKey && s.Traversal > stage.Traversal, ct))
                throw Denied();
            stopped = plan.Status is "Cancelled" or "Paused" || delivery.Status is "Cancelled" or "WaitingForRepairs";
            digest = MutationContent.Digest(new { delivery.PlanId, delivery.ScopeRevision, delivery.CandidateJson });
        }
        var operation = MutationContent.Digest(new { org, project, boardId, workId, stage.StageKey, stage.Traversal,
            occurrence = run?.Id ?? delivery!.Id, digest });
        var attempts = WorkOrchestrator.RetryAttemptCount(stage);
        var last = stage.Attempts.MaxBy(x => x.Attempt);
        var state = stage.Status switch
        {
            WorkStageExecutionStatus.Completed when last?.Status == WorkExecutionAttemptStatus.Completed => Facts.Confirmed,
            WorkStageExecutionStatus.Backoff => Facts.Waiting,
            WorkStageExecutionStatus.Running or WorkStageExecutionStatus.Dispatching => Facts.InFlight,
            WorkStageExecutionStatus.Pending => Facts.Ready,
            WorkStageExecutionStatus.Failed => Facts.Failed,
            _ => Facts.Stopped
        };
        Guid? provider = null;
        Guid? receipt = state == Facts.Confirmed ? last?.Id : null;
        if (task != null && state != Facts.Confirmed)
        {
            var reserved = await (from q in db.Set<QualityReservation>()
                join r in db.Set<PipelineRun>() on q.RunId equals r.Id
                join p in db.Set<ProjectPipeline>() on r.PipelineId equals p.Id
                where q.StageId == stage.Id && q.Status != "Released" && q.InstallationId == stage.AgentInstallationId &&
                    q.WorkstreamId == project && r.WorkstreamId == project && p.WorkstreamId == project &&
                    p.OrganizationId == org && p.RepositoryId == r.RepositoryId &&
                    q.Digest == r.CommitSha && r.CommitSha == task.MergeCommitSha
                select new { r.Id, r.BuildId, r.Status, Pipeline = p.Status }).SingleOrDefaultAsync(ct);
            if (reserved != null)
            {
                provider = reserved.BuildId == Guid.Empty ? reserved.Id : reserved.BuildId;
                state = OperationReconciliation.ProviderState([reserved.Status], false);
                if (state == Facts.Confirmed) receipt = reserved.Id;
                if (reserved.Pipeline != "Active") stopped = true;
            }
            if (stage.LastOutcomeCode == "awaiting-compute")
            {
                (state, provider) = await OperationReconciliation.SprintComputeAsync(db, run!, stage, ct);
                receipt = state == Facts.Confirmed ? provider : null;
            }
            var pending = await SourceControl.WorkspacePublicationJournal.Unconfirmed(db, org, workId)
                .Select(i => (Guid?)i.Id).FirstOrDefaultAsync(ct);
            if (pending != null)
            {
                state = Facts.Uncertain;
                provider = pending;
                receipt = null;
            }
        }
        if (delivery?.Status == "WaitingForEvidence")
        {
            state = Facts.Uncertain;
            receipt = null;
            if (last?.ResultJson is { } json && JsonSerializer.Deserialize<W.WorkExecutionOutcomeV1>(json, Json) is { } outcome &&
                outcome.AttemptId == last.Id && outcome.StageExecutionId == stageId)
            {
                if (outcome.OutcomeCode == WorkOrchestrator.ComputePreparationWait) state = Facts.Waiting;
                else if (outcome.OutcomeCode is "awaiting-compute" or "awaiting-build" && outcome.Output.ValueKind == JsonValueKind.Object)
                {
                    var compute = outcome.OutcomeCode == "awaiting-compute";
                    var ids = compute ? outcome.Output.Deserialize<W.WorkDeliveryComputePending>(Json)?.OperationIds
                        : outcome.Output.Deserialize<W.WorkDeliveryBuildPending>(Json)?.BuildIds;
                    if (ids != null && ids.Count <= 10 && ids.Distinct().Count() == ids.Count &&
                        outcome.Output.TryGetProperty("candidateDigest", out var candidate) && candidate.ValueKind == JsonValueKind.String &&
                        WorkDeliveryService.Candidate(delivery) is { } current && candidate.ValueEquals(current.Digest) &&
                        current.ScopeRevision == delivery.ScopeRevision)
                    {
                        var statuses = compute
                            ? await db.ComputeOperations.AsNoTracking().Where(o => ids.Contains(o.Id) && o.OrganizationId == org &&
                                o.InstallationId == stage.AgentInstallationId && db.ComputeEnvironments.Any(e => e.Id == o.EnvironmentId &&
                                    e.WorkstreamId == project && e.OrganizationId == org && e.InstallationId == o.InstallationId &&
                                    e.Generation == o.Generation)).Select(o => o.Status).ToListAsync(ct)
                            : await db.DeliveryBuilds.AsNoTracking().Where(b => ids.Contains(b.Id) && b.OrganizationId == org &&
                                b.WorkstreamId == project).Select(b => b.Status).ToListAsync(ct);
                        if (statuses.Count == ids.Count)
                        {
                            state = OperationReconciliation.ProviderState(statuses, compute);
                            if (!compute)
                            {
                                try
                                {
                                    await WorkDeliveryService.ValidateBuildIdentitiesAsync(db, delivery.Plan!, delivery,
                                        ids, state == Facts.Confirmed, ct);
                                }
                                catch (Exception e) when (e is InvalidOperationException or JsonException or UnauthorizedAccessException)
                                {
                                    state = Facts.Uncertain;
                                }
                            }
                            provider = ids.Count == 1 ? ids[0] : null;
                            receipt = state == Facts.Confirmed ? provider ?? last.Id : null;
                        }
                    }
                }
            }
        }
        var owner = stage.OrganizationUserId ?? board.ManagerOrganizationUserId ?? throw Denied();
        if (stage.AgentInstallationId is Guid installation &&
            (!await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(u => u.Id == owner && u.AgentInstallationId == installation &&
                u.OrganizationId == org && u.IsActive && u.ArchivedAt == null, ct) ||
             WorkOrchestrationService.ExecutionGap(await db.AgentInstallations.AsNoTracking()
                .Include(a => a.PackageVersion).Include(a => a.Grant)
                .SingleOrDefaultAsync(a => a.Id == installation && a.BusinessId == org.ToString() && a.IsEnabled &&
                    a.RevisionStatus == PluginRevisionStatus.Active && a.SetupState == PluginSetupState.Ready, ct)) != null))
            stopped = true;
        if (stopped || maximum != null && attempts >= maximum && state is Facts.Ready or Facts.Waiting or Facts.Failed)
            state = Facts.Stopped;
        var facts = new Facts(stage.Id, operation, digest, state, provider, receipt, attempts, maximum, stage.RetryAt);
        var basis = MutationContent.Digest(new { operation, state, provider, receipt, attempts, maximum, reader.GrantId,
            reader.GrantRevision, owner, stage.AgentInstallationId, taskVersion = task?.AssignmentRevision });
        var message = state switch
        {
            Facts.Confirmed => "The result is recorded. Continue from the receipt without repeating the operation.",
            Facts.InFlight => "The operation is still running. Wait for the current result.",
            Facts.Waiting => "The service is waiting for a prerequisite. Recheck the same operation on wake.",
            Facts.Uncertain => "The provider has not confirmed the result. Verify it before sending anything again.",
            Facts.Ready => "The stage is ready for the normal scheduler to check its prerequisites.",
            Facts.Failed => "Review the recorded failure with the owner before another attempt.",
            _ => "The stage cannot continue under its current assignment, policy or approval."
        };
        return new(workId, owner, stage.AgentInstallationId, boardId, stage.LastOutcomeCode ?? state,
            stage.PlatformAction, state, basis, message) { Operation = facts };
    }
}
