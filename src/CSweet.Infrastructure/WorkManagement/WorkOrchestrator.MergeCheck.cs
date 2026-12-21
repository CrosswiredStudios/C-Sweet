using System.Text.Json;
using CSweet.Domain.WorkManagement;
using CSweet.TrustedServices;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    private const string MergeCheckEvent = "stage.integration.checked";
    private const string MergeCheckDeferred = "stage.integration.deferred";

    private TaskIntegrationWorkActionExecutor? ReviewIntegration(WorkOrchestrationPolicyRevision policy, WorkStageExecution stage)
    {
        if (stage.StageKey != "technical-review" || stage.ItemExecution?.WorkItem?.DeliverySpecificationJson is not { } json ||
            !policy.Transitions.Any(t => t.FromStageKey == stage.StageKey && t.OutcomeCode == "approved" && t.ToStageKey == "task-integration") ||
            !policy.Stages.Any(s => s.Key == "task-integration" && s.Type == WorkOrchestrationStageType.TrustedPlatformAction &&
                s.PlatformAction == TaskIntegrationWorkActionExecutor.ActionName)) return null;
        try
        {
            return JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(json, JsonOptions)
                is { DeliveryKind: "Code", DeliveryPlanId: not null }
                ? trustedActions.OfType<TaskIntegrationWorkActionExecutor>().SingleOrDefault() : null;
        }
        catch (JsonException) { return null; } // Ordinary prerequisite validation holds malformed deliveries.
    }

    private async Task<TaskIntegrationWorkActionExecutor.CheckedPair?> LastMergeCheckAsync(WorkStageExecution stage, CancellationToken ct)
    {
        var json = await db.WorkOrchestrationEvents.AsNoTracking()
            .Where(e => e.StageExecutionId == stage.Id && e.EventType == MergeCheckEvent)
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id).Select(e => e.DataJson).FirstOrDefaultAsync(ct);
        return json is null ? null : JsonSerializer.Deserialize<TaskIntegrationWorkActionExecutor.CheckedPair>(json, JsonOptions);
    }

    // A waiting review gets one early check, then a fresh ref read when capacity opens.
    // Never publish a review lease or invent a reviewer decision for a known conflict.
    private async Task<TaskIntegrationWorkActionExecutor.CheckedPair?> CheckBeforeReviewAsync(
        WorkSprintExecution run, WorkOrchestrationPolicyRevision policy, WorkStageExecution review,
        TaskIntegrationWorkActionExecutor integration, DateTimeOffset now, CancellationToken ct)
    {
        var item = review.ItemExecution!;
        var prior = await LastMergeCheckAsync(review, ct);
        CSweet.Application.WorkManagement.TrustedWorkActionResult? conflict;
        TaskIntegrationWorkActionExecutor.CheckedPair? pair;
        try
        {
            (pair, conflict) = await integration.CheckReviewAsync(review, prior, ct);
        }
        catch (WorkspaceOperationException error) when (error is { StatusCode: 409, Failure.Code: "workspace.repository_busy" })
        {
            var attempt = new WorkExecutionAttempt
            {
                Id = Guid.NewGuid(), StageExecutionId = review.Id, Attempt = review.Attempts.Count + 1,
                IdempotencyKey = $"merge-check:{review.Id:N}:{review.Attempts.Count + 1}",
                Status = WorkExecutionAttemptStatus.Failed, CreatedAt = now, CompletedAt = now,
                ErrorCategory = error.Failure.Code, ErrorMessage = error.Message
            };
            db.WorkExecutionAttempts.Add(attempt);
            ScheduleRetryOrFail(run, policy, review, error.Message, now);
            AddEvent(run, item.Id, review.Id, attempt.Id, "stage.integration.busy", new { review.RetryAt });
            return null;
        }
        catch (Exception error) when (WorkspaceOperationErrors.IsExpected(error))
        {
            Block(review, error.Message, now);
            AddEvent(run, item.Id, review.Id, null, "stage.integration.check-blocked", new { reason = error.Message });
            return null;
        }
        if (conflict is null)
        {
            if (pair is not null && pair != prior) AddEvent(run, item.Id, review.Id, null, MergeCheckEvent, pair);
            if (pair is null && review.Attempts.Count == 0)
                AddEvent(run, item.Id, review.Id, null, MergeCheckDeferred, new { review.Traversal });
            return pair;
        }
        var definition = policy.Stages.Single(s => s.Key == "task-integration");
        var stage = WorkOrchestrationService.CreateStageExecution(item, definition, [], run.StartedByOrganizationUserId, now);
        db.WorkStageExecutions.Add(stage);
        review.Status = WorkStageExecutionStatus.Cancelled;
        review.LastSummary = "Git found a conflict before dispatch. No technical verdict was issued.";
        review.UpdatedAt = now;
        review.CompletedAt = now;
        AddEvent(run, item.Id, review.Id, null, "stage.review.conflict", new { integrationStageId = stage.Id });
        await RecordTrustedResultAsync(run, policy, stage, conflict, now, ct);
        return null;
    }
}
