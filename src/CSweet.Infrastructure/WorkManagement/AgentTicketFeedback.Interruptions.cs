using System.Text.Json;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public static partial class AgentTicketFeedback
{
    public enum Interruption
    {
        MissingUpdate, Restart, LostAssignment, Cancelled, TimeLimit, SessionEnded,
        ProgramStopped, MemoryReported, MemoryLimit, ProcessLimitObserved
    }

    public sealed record FailureEvidence(Guid WorkId, int Attempt, Guid RuntimeId,
        DateTimeOffset LastHeartbeatAt, DateTimeOffset LeaseExpiresAt, Interruption Cause, int? StageAttempt = null)
    {
        internal static FailureEvidence From(AgentWorkAttempt attempt, int? stageAttempt) =>
            new(attempt.AgentWorkItemId, attempt.Attempt, attempt.RuntimeInstanceId,
                attempt.LastConfirmedAt ?? attempt.ClaimedAt, attempt.LeaseExpiresAt,
                Classify(attempt.RuntimeInstance, attempt.RuntimeInstance?.Events.Select(e => e.Reason) ?? []), stageAttempt);
    }

    private static string Explain(Interruption cause, int? stageAttempt)
    {
        // A new dispatch has a new inbox work ID. Its claim number starts over at one.
        var prefix = stageAttempt is > 0 ? $"Attempt {stageAttempt} stopped. " : "";
        return prefix + (cause switch
        {
            Interruption.Restart => "C-Sweet restarted while I was working on this ticket.",
            Interruption.LostAssignment => "C-Sweet could no longer confirm that the computer running this task was available.",
            Interruption.Cancelled => "C-Sweet ended this run without recording a reason.",
            Interruption.TimeLimit => "I reached the time limit for this work.",
            Interruption.SessionEnded => "My connection to C-Sweet ended before I could finish.",
            Interruption.ProgramStopped => "The program I was using closed before I could finish. The reason is unknown.",
            Interruption.MemoryReported => "The program reported that it ran out of memory and closed. The cause is still unclear.",
            Interruption.MemoryLimit => "The computer stopped the program because it reached its memory limit.",
            Interruption.ProcessLimitObserved => "The computer couldn’t start more tasks because too many were running at once. The program then closed.",
            _ => "C-Sweet stopped receiving updates from me. The reason is unknown."
        });
    }

    // Read-only upgrade for the original platform templates. Never infer a runtime
    // from the comment text, a user-supplied ID, or the ticket's current assignee.
    internal static async Task<Dictionary<Guid, string>> LegacyExplanationsAsync(CSweetDbContext db,
        Guid organizationId, Guid itemId, IReadOnlyList<WorkItemComment> comments, CancellationToken token)
    {
        const string oldFailure = "This execution attempt expired because C-Sweet stopped receiving its work heartbeat.";
        const string oldRecovery = "C-Sweet has started a fresh execution attempt after the earlier failure. Automatic recovery is underway; no manual requeue is needed. This confirms the retry started, not that the ticket is complete.";
        var result = new Dictionary<Guid, string>();
        var failures = new Dictionary<string, WorkItemComment>();
        foreach (var comment in comments)
        {
            if (comment.OrganizationId != organizationId || comment.WorkItemId != itemId ||
                comment.AuthorKind != GrantSubjectKind.AgentInstallation || comment.EditedAt != null) continue;
            if (comment.Kind == "agent.recovery" && comment.Body == oldRecovery &&
                comment.IdempotencyKey.StartsWith("ticket-recovery:", StringComparison.Ordinal))
                result[comment.Id] = "I started working on this ticket again.";
            if (comment.Kind == "agent.failure" && comment.Body.StartsWith(oldFailure, StringComparison.Ordinal) &&
                comment.IdempotencyKey.StartsWith("ticket-failure:", StringComparison.Ordinal))
                failures[comment.IdempotencyKey] = comment;
        }
        if (failures.Count == 0) return result;

        var attempts = await (from stage in db.WorkExecutionAttempts.AsNoTracking()
            join claim in db.AgentWorkAttempts on stage.AgentWorkItemId equals claim.AgentWorkItemId
            where stage.StageExecution!.ItemExecution!.WorkItemId == itemId &&
                claim.AgentWorkItem!.OrganizationId == organizationId.ToString() && claim.Error == "lease_expired" &&
                claim.AgentWorkItem.AgentInstallationId == claim.RuntimeInstance!.AgentInstallationId
            select new { stage.Attempt, claim.AgentWorkItemId, Claim = claim.Attempt, Runtime = claim.RuntimeInstance,
                Reasons = claim.RuntimeInstance!.Events.Select(e => e.Reason).ToList() }).ToListAsync(token);
        foreach (var row in attempts)
        {
            var key = $"ticket-failure:{row.AgentWorkItemId:N}:{row.Claim}:{itemId:N}";
            if (!failures.TryGetValue(key, out var comment) || row.Runtime!.AgentInstallationId != comment.AuthorSubjectId) continue;
            var explanation = Explain(Classify(row.Runtime, row.Reasons), row.Attempt);
            result[comment.Id] = explanation + (comment.Body.Contains("I’ll retry from the saved work.", StringComparison.Ordinal)
                ? " C-Sweet planned to try again automatically." : "");
        }
        return result;
    }

    private static Interruption Classify(AgentRuntimeInstance? runtime, IEnumerable<string?> reasons)
    {
        if (runtime is null) return Interruption.MissingUpdate;
        if (runtime.ResourceFailureCode == "workload-memory-limit-exceeded") return Interruption.MemoryLimit;
        if (runtime.ResourceFailureCode == "workload-process-limit-observed") return Interruption.ProcessLimitObserved;
        if (reasons.Contains(AgentRuntimeStartupCleanupService.RestartCleanupReason))
            return Interruption.Restart;
        if (runtime.Reason?.StartsWith("The runtime assignment lease expired.", StringComparison.Ordinal) == true)
            return Interruption.LostAssignment;
        if (runtime.Reason == "Runtime destroy requested.") return Interruption.Cancelled;
        if (runtime.Status == AgentRuntimeStatus.RuntimeTimedOut) return Interruption.TimeLimit;
        if (reasons.Contains("The authenticated MCP session expired or was revoked; the runtime will be replaced."))
            return Interruption.SessionEnded;
        if (!AgentRuntimeInstance.IsTerminal(runtime.Status)) return Interruption.MissingUpdate;
        // Legacy guests reported a process abort separately from the bounded diagnostic.
        // Logs can only qualify the wording. They never authorize a larger VM or a retry.
        if (runtime.Reason?.Contains("The isolated guest workload exited (process-exited, exit 134).",
                StringComparison.Ordinal) == true && ReportedMemoryError(runtime.LogExcerpt))
            return Interruption.MemoryReported;
        return Interruption.ProgramStopped;
    }

    private static bool ReportedMemoryError(string? excerpt)
    {
        if (string.IsNullOrEmpty(excerpt)) return false;
        try
        {
            using var detail = JsonDocument.Parse(excerpt);
            return detail.RootElement.ValueKind == JsonValueKind.Object &&
                detail.RootElement.TryGetProperty("log", out var log) && log.ValueKind == JsonValueKind.String &&
                log.GetString()!.TrimEnd().EndsWith("Out of memory.", StringComparison.Ordinal);
        }
        catch (JsonException) { return false; }
    }

    // Keep the diagnostic wording used for recovery matching separate from the discussion.
    private static string CommentReason(string error, FailureEvidence? evidence)
    {
        if (evidence is not null) return Explain(evidence.Cause, evidence.StageAttempt);
        if (error.StartsWith("reported:", StringComparison.Ordinal)) return FailureSentence(error);
        if (error == "The prior runtime lease expired.") return "C-Sweet stopped receiving updates from me. The reason is unknown.";
        if (AgentWorkFailure.IsWorkspaceCommandTimeout(error)) return "A step took longer than allowed, so C-Sweet stopped it.";
        if (IsDenied(error)) return "I didn’t have permission to finish this step.";
        return DiagnosticField(error, "code") switch
        {
            "runtime.lease_renewal" => "C-Sweet couldn’t confirm that I could keep working, so I stopped before finishing this step.",
            "runtime.work_deadline" => "I reached the time limit for this work.",
            "runtime.transport" => "A connection failed before I could finish.",
            "runtime.rate_limited" => "The service received too many requests at once and couldn’t accept mine.",
            "llm.response_invalid" => "I couldn’t use the answer from the AI service.",
            "llm.provider_unavailable" => "The AI service was unavailable.",
            "platform.capability.approval_required" => "I need approval to finish this step.",
            "platform.capability.budget_exceeded" => "This step would exceed the available budget.",
            "runtime.repeated_operation" => "The same step stopped more than once.",
            "runtime.resources.exhausted" => "C-Sweet couldn’t restart this work with more memory.",
            "development.progress" => "I stopped after several tries without making progress.",
            "development.infrastructure" => "A tool or service I need wasn’t available.",
            "llm.context_length" => "There was too much information for the AI service to handle in one request.",
            "platform.capability.validation_failed" => "C-Sweet couldn’t accept the information I submitted.",
            "platform.capability.conflict" => "The change I requested conflicted with information already saved in C-Sweet.",
            "agent.payload_invalid" => "C-Sweet couldn’t read the result I submitted.",
            _ when DiagnosticField(error, "capability")?.StartsWith("platform.llm", StringComparison.Ordinal) == true =>
                "I couldn’t get an answer from the AI service.",
            _ => TicketFailureLanguage.Fallback
        };
    }
}
