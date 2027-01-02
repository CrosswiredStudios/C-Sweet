using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    internal const string TimeoutDiagnosis = AgentTicketFeedback.RepeatedIssueError + ";cause=workspace.command.timeout";

    // A collapsed stop is not itself evidence of a timeout or a validator defect.
    // Check the protected delivery and completion against the current assignment.
    private async Task<AgentWorkCompletion?> ReadRetainedFailureAsync(WorkSprintExecution run,
        WorkStageExecution stage, WorkExecutionAttempt last, CancellationToken token)
    {
        if (last.Status != WorkExecutionAttemptStatus.Failed || last.AgentWorkItemId is not Guid id ||
            stage.ItemExecution?.WorkItem is not { } ticket || stage.AgentInstallationId is not Guid worker) return null;
        var work = await db.AgentWorkItems.AsNoTracking().SingleOrDefaultAsync(w => w.Id == id &&
            w.OrganizationId == run.OrganizationId.ToString() && w.AgentInstallationId == worker &&
            w.SourceType == "WorkStageExecution" && w.SourceId == stage.Id.ToString() &&
            w.Name == Shared.WorkManagementCapabilityNames.ExecutionRun &&
            (w.Status == AgentWorkStatus.Completed || w.Status == AgentWorkStatus.DeadLetter), token);
        if (work?.ProtectedResult is null) return null;
        try
        {
            var a = inbox.ReadPayload(work).Deserialize<Shared.WorkExecutionAssignment>(JsonOptions);
            if (a is null || a.OrganizationId != run.OrganizationId || a.BoardId != run.BoardId ||
                a.SprintExecutionId != run.Id || a.ExecutionId != stage.ItemExecutionId ||
                a.StageExecutionId != stage.Id || a.Traversal != stage.Traversal || a.StageKey != stage.StageKey ||
                a.AttemptId != last.Id || a.Attempt != last.Attempt || a.Attempt < 1 || a.AgentInstallationId != worker ||
                a.ItemId != ticket.Id || a.AssignmentRevision < 1 || a.AssignmentRevision != ticket.AssignmentRevision) return null;
            var state = await inbox.ReadStateAsync(id, token);
            return state.Completion is { Succeeded: false } failed ? failed : null;
        }
        catch (Exception e) when (e is JsonException or System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    private async Task RecoverTimeoutDiagnosticsAsync(WorkSprintExecution run, DateTimeOffset now, CancellationToken token)
    {
        if (run.Status != WorkSprintExecutionStatus.Active) return;
        foreach (var stage in run.Items.Where(i => i.Status == WorkItemExecutionStatus.Blocked &&
                     i.WorkItem?.Status == WorkTaskStatus.Blocked).Select(WorkOrchestrationBoardState.CurrentStage))
            await DiagnoseTimeoutAsync(run, stage, now, token);
    }

    // Classify a new stop before waking its owner. Recovery calls the same check
    // for stops retained across a restart or an upgrade.
    private async Task DiagnoseTimeoutAsync(WorkSprintExecution run, WorkStageExecution? stage,
        DateTimeOffset now, CancellationToken token)
    {
        if (stage is not { Status: WorkStageExecutionStatus.Blocked, StageType: WorkOrchestrationStageType.AgentExecution,
                LastError: AgentTicketFeedback.RepeatedIssueError } ||
            stage.Attempts.MaxBy(a => a.Attempt) is not { } last ||
            await ReadRetainedFailureAsync(run, stage, last, token) is not
                { FailureCode: "workspace.command.timeout", Retryable: true }) return;
        // Do not invent a command or checkpoint. Only the authorized manager may
        // grant a diagnostic attempt through the normal stage retry contract.
        stage.LastError = TimeoutDiagnosis;
        stage.UpdatedAt = now;
        run.UpdatedAt = now;
        run.Revision++;
    }
}
