using System.Text.Json;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkDeliveryService
{
    private static bool IsSourceProcessorFailure(WorkDeliveryExecution execution) =>
        execution.BlockedReason == AgentWorkInbox.PriorRuntimeLeaseExpired ||
        execution.BlockedReason?.StartsWith("agent-failure:v1;code=agent.invalid_operation;", StringComparison.Ordinal) == true;

    // An updated reviewer or a replacement for a lost runtime can resume a read-only inspection.
    // Retain the failed lease. The normal dispatch path creates the new traversal and rechecks
    // authority, evidence, current Git heads and capacity in the plan transaction.
    private async Task<bool> CanResumeSourceReviewAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution,
        CancellationToken ct)
    {
        if (inbox is null || execution.ScopeRevision != plan.ScopeRevision || execution.CandidateJson is null ||
            execution.AcceptanceJson is not null || execution.Promotions.Count != 0 ||
            plan.Findings.Any(f => f.Status == "Open") || !IsSourceProcessorFailure(execution)) return false;
        var scope = ScopeFor(plan, execution);
        var step = TicketStep(scope, execution.CurrentStageKey);
        if (step?.Handler != "source-review" || step.Assignment.AgentInstallationId is not Guid installation) return false;
        var stage = CurrentDeliveryStage(execution);
        if (stage.Status != WorkStageExecutionStatus.Blocked || stage.LastOutcomeCode is not null ||
            stage.AgentInstallationId != installation || stage.OrganizationUserId != step.Assignment.OrganizationUserId ||
            stage.Attempts.MaxBy(a => a.Attempt) is not { Status: WorkExecutionAttemptStatus.Failed,
                ResultJson: null, AgentWorkItemId: Guid workId } attempt ||
            execution.Stages.Where(s => s.StageKey == stage.StageKey).SelectMany(s => s.Attempts)
                .Count(a => a.Status == WorkExecutionAttemptStatus.Failed) >= 3) return false;

        // An invalid operation requires a newer installed package. An interrupted processor
        // requires the inbox's own expiry record and a failed runtime, never an agent's message.
        var interrupted = execution.BlockedReason == AgentWorkInbox.PriorRuntimeLeaseExpired;
        var work = await (from item in db.AgentWorkItems.AsNoTracking()
            join lease in db.AgentWorkAttempts on item.Id equals lease.AgentWorkItemId
            join agent in db.AgentInstallations on item.AgentInstallationId equals agent.Id
            join package in db.AgentPackageVersions on agent.PackageVersionId equals package.Id
            where item.Id == workId && item.OrganizationId == plan.OrganizationId.ToString() &&
                item.AgentInstallationId == installation && item.SourceType == "WorkDeliveryStage" &&
                item.SourceId == stage.Id.ToString("D") && item.Name == WorkManagementCapabilityNames.ExecutionRun &&
                item.Status == AgentWorkStatus.DeadLetter && item.LastError == execution.BlockedReason &&
                lease.Attempt == item.AttemptCount && lease.FinishedAt != null &&
                item.ProtectedResult == null && item.ResultHash == null && lease.CompletionHash == null &&
                (interrupted
                    ? lease.Error == AgentWorkInbox.LeaseExpiredError && lease.WorkSucceeded == null &&
                      lease.FinishedAt < item.DeadlineAt &&
                      db.AgentRuntimeInstances.Any(runtime => runtime.Id == lease.RuntimeInstanceId &&
                          runtime.AgentInstallationId == installation && runtime.Status == AgentRuntimeStatus.Failed &&
                          runtime.CompletedAt != null)
                    : lease.Error == item.LastError && package.ImportedAt > lease.FinishedAt && package.BuiltAt > lease.FinishedAt) &&
                agent.IsEnabled && agent.BusinessId == item.OrganizationId && agent.RevisionStatus == PluginRevisionStatus.Active &&
                agent.SetupState == PluginSetupState.Ready && package.Status == AgentPackageVersionStatus.Built &&
                package.PackageDigest != null && package.PackageDigest != "" &&
                package.ArtifactSignature != null && package.ArtifactSignature != ""
            select item).SingleOrDefaultAsync(ct);
        if (work is null) return false;
        var saved = inbox.ReadPayload(work).Deserialize<WorkExecutionAssignment>(Json);
        return saved is { Handler: "source-review" } && saved.OrganizationId == plan.OrganizationId &&
            saved.WorkstreamId == plan.WorkstreamId && saved.DeliveryPlanId == plan.Id &&
            saved.ExecutionId == execution.Id && saved.ScopeRevision == plan.ScopeRevision &&
            saved.Scope == execution.Scope && saved.ItemId == execution.WorkItemId && saved.BoardId == execution.BoardId &&
            saved.StageExecutionId == stage.Id && saved.StageKey == stage.StageKey && saved.Traversal == stage.Traversal &&
            saved.AttemptId == attempt.Id && saved.Attempt == attempt.Attempt && saved.AgentInstallationId == installation &&
            saved.OrganizationUserId == stage.OrganizationUserId && saved.Candidate?.Digest == Candidate(execution)?.Digest;
    }

    internal static WorkStageExecution CurrentDeliveryStage(WorkDeliveryExecution execution)
    {
        var matching = execution.Stages.Where(stage => stage.StageKey == execution.CurrentStageKey).ToArray();
        if (matching.Length == 0) throw new InvalidOperationException("The current delivery review stage is missing.");
        var traversal = matching.Max(stage => stage.Traversal);
        var current = matching.Where(stage => stage.Traversal == traversal).ToArray();
        return current.Length == 1 ? current[0] : throw new InvalidOperationException("The current delivery review stage is ambiguous.");
    }

    private async Task<bool> ResumePendingDeliveryDispatchAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution,
        WorkStageExecution stage, Guid installation, CancellationToken ct)
    {
        var pending = await inbox!.ReadPendingDeliveryDispatchAsync(plan.OrganizationId, installation, stage.Id, ct);
        if (pending is null) return false;
        var (work, payload) = pending.Value;
        // Reauthorize current scope, candidate, assignee and attempt through the same
        // policy used at admission. Historical queued payloads never grant execution.
        await new ProjectWorkPolicy(db, clock).RequireCapabilityWorkAsync(plan.OrganizationId, installation, work.Name, payload, ct);
        var assignment = payload.Deserialize<WorkExecutionAssignment>(Json)
            ?? throw new InvalidOperationException("The retained delivery dispatch has no assignment.");
        if (work.DeadlineAt <= clock.GetUtcNow() || assignment.Deadline.UtcTicks / 10 != work.DeadlineAt.UtcTicks / 10 ||
            assignment.OrganizationId != plan.OrganizationId || assignment.WorkstreamId != plan.WorkstreamId ||
            assignment.DeliveryPlanId != plan.Id || assignment.ExecutionId != execution.Id ||
            assignment.Scope != execution.Scope || assignment.ScopeRevision != plan.ScopeRevision ||
            assignment.BoardId != execution.BoardId || assignment.ItemId != execution.WorkItemId ||
            assignment.StageExecutionId != stage.Id || assignment.StageKey != execution.CurrentStageKey ||
            assignment.StageKey != stage.StageKey || assignment.Traversal != stage.Traversal ||
            assignment.AgentInstallationId != installation || assignment.OrganizationUserId != stage.OrganizationUserId ||
            assignment.SprintId is not null || assignment.SprintExecutionId is not null ||
            assignment.Candidate?.Digest != Candidate(execution)?.Digest || assignment.AttemptId == Guid.Empty ||
            stage.Status != WorkStageExecutionStatus.Pending || execution.Status != "Ready" ||
            stage.Attempts.Any(x => x.Id == assignment.AttemptId) || assignment.Attempt != stage.Attempts.Count + 1 ||
            work.IdempotencyKey != $"delivery:{stage.Id:N}:{assignment.Attempt}" || work.AttemptCount != 0)
            throw new InvalidOperationException("The retained delivery dispatch is stale or already attempted; inspect its evidence before recovery.");
        var attempt = new WorkExecutionAttempt { Id = assignment.AttemptId, StageExecutionId = stage.Id,
            AgentWorkItemId = work.Id, Attempt = assignment.Attempt, Status = WorkExecutionAttemptStatus.Pending,
            CreatedAt = work.CreatedAt, IdempotencyKey = work.IdempotencyKey };
        stage.Attempts.Add(attempt); db.WorkExecutionAttempts.Add(attempt);
        stage.Status = WorkStageExecutionStatus.Dispatching; execution.Status = "Running"; execution.Revision++;
        return true;
    }
}
