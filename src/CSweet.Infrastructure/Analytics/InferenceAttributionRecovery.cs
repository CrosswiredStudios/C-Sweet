using CSweet.Domain.Setup;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Analytics;

internal static class InferenceAttributionRecovery
{
    internal const string Denial = "agent-failure:v1;code=llm.budget_denied;retryable=false;capability=platform.llm.chat-stream.v1;";

    // A budget failure code alone does not distinguish missing ownership from a
    // spending decision. Require the pre-dispatch receipt for this exact attempt.
    internal static async Task<bool> CanRetryAsync(CSweetDbContext db, AgentWorkItem work, CancellationToken ct)
    {
        if (work.Status != AgentWorkStatus.DeadLetter || work.Kind != AgentWorkKind.Event ||
            work.AttemptCount != 1 || work.MaximumAttempts <= work.AttemptCount ||
            work.MemoryErasedAt != null || work.CompletedAt != null || work.BudgetWaitReceiptId != null ||
            work.LastError?.StartsWith(Denial, StringComparison.Ordinal) != true ||
            !Guid.TryParse(work.OrganizationId, out var org)) return false;

        var receipt = await db.AgentRunLogs.AsNoTracking().Where(r => r.OrganizationId == org &&
            r.AgentInstallationId == work.AgentInstallationId && r.AgentWorkItemId == work.Id &&
            r.Status == "Denied" && r.FailureMessage == InferenceBudgetService.MissingAttribution &&
            r.AttributionKind == "Unknown" && r.WorkItemId == null && r.WorkstreamId == null &&
            r.ProviderStartedAt == null && r.MemoryErasedAt == null &&
            db.AgentWorkAttempts.Any(a => a.Id == r.AgentWorkAttemptId && a.AgentWorkItemId == work.Id &&
                a.Attempt == work.AttemptCount && a.FinishedAt != null && a.Error == work.LastError))
            .FirstOrDefaultAsync(ct);
        if (receipt == null || await db.AgentRunLogs.AnyAsync(r => r.AgentWorkItemId == work.Id &&
                (r.ProviderStartedAt != null || r.Status == "Completed"), ct)) return false;

        // Probe a detached copy. Keep the original failed receipt and attempt intact.
        await InferenceSourceAttribution.CaptureAsync(db, receipt, work.Id, historical: false, ct);
        return receipt.AttributionKind is "BusinessOverhead" or "Hiring" or "Staffing";
    }
}
