using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    private const string InferenceRecovery = "stage.review.inference-recovered";

    // Older reviewers returned an untyped processing stop. Correlate the final
    // failed queue calls with the exact lease. Queue receipts omit the model, so
    // use the preceding successful generation on that same lease and provider.
    private async Task<RecoveryProof?> RecoveredInferenceAsync(WorkSprintExecution run, WorkStageExecution stage,
        WorkExecutionAttempt last, W.WorkItemDeliverySpecification delivery, CancellationToken ct)
    {
        if (last.AgentWorkItemId is not Guid work || last.CompletedAt is not { } completed ||
            await db.AgentWorkAttempts.AsNoTracking().SingleOrDefaultAsync(a => a.AgentWorkItemId == work &&
                a.Attempt == a.AgentWorkItem!.AttemptCount && a.WorkSucceeded == true && a.FinishedAt <= completed, ct)
                is not { FinishedAt: { } end } lease) return null;

        var calls = db.AgentRunLogs.AsNoTracking().Where(l => l.OrganizationId == run.OrganizationId &&
            l.AgentInstallationId == stage.AgentInstallationId && l.AgentWorkItemId == work &&
            l.AgentWorkAttemptId == lease.Id && l.WorkItemId == stage.ItemExecution!.WorkItemId &&
            l.StartedAt >= lease.ClaimedAt && l.CompletedAt <= end);
        var failures = await calls.OrderByDescending(l => l.CompletedAt).ThenByDescending(l => l.Id)
            .Select(l => new { l.ProviderProfileId, l.InvocationKind, l.Status, l.StartedAt }).Take(3).ToListAsync(ct);
        if (failures.Count != 3 || failures.Any(l => l.InvocationKind != "llm-queue" || l.Status != "Failed" ||
                l.ProviderProfileId != failures[0].ProviderProfileId)) return null;
        var provider = failures[0].ProviderProfileId;
        var first = failures[^1].StartedAt;
        var model = await calls.Where(l => l.ProviderProfileId == provider && l.CompletedAt <= first &&
                l.Status == "Completed" && l.Model != null && l.InvocationKind != "llm-queue")
            .OrderByDescending(l => l.CompletedAt).Select(l => l.Model).FirstOrDefaultAsync(ct);
        if (provider == Guid.Empty || string.IsNullOrWhiteSpace(model)) return null;

        // A new successful generation is a wake signal only. Do not spend another
        // stage attempt on a heartbeat, a stale success or an unrelated provider.
        var receipt = await db.AgentRunLogs.AsNoTracking().Where(l => l.OrganizationId == run.OrganizationId &&
                l.ProviderProfileId == provider && l.Model == model && l.StartedAt > completed &&
                l.CompletedAt != null && l.Status == "Completed" && l.InvocationKind != "llm-queue")
            .OrderBy(l => l.StartedAt).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
        return receipt is Guid id ? await CurrentReviewProofAsync(run, stage, delivery, id, ct) : null;
    }
}
