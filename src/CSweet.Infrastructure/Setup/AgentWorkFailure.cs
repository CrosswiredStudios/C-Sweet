namespace CSweet.Infrastructure.Setup;

/// <summary>Interprets the SDK's structured failure envelope without exposing exception text.</summary>
public static class AgentWorkFailure
{
    public const string ContextLengthMessage = "The LLM provider could not fit the request and its response budget in the model's context window. Reduce the input or the agent's maximum output tokens, or configure a model with a larger context window before retrying.";

    internal static string? ReadRecoveryCommand(System.Text.Json.JsonElement progress, string digest)
    {
        return progress.ValueKind == System.Text.Json.JsonValueKind.Object &&
            progress.TryGetProperty("kind", out var kind) && kind.ValueKind == System.Text.Json.JsonValueKind.String && kind.ValueEquals("workspace-tool") &&
            progress.TryGetProperty("phase", out var phase) && phase.ValueKind == System.Text.Json.JsonValueKind.String && phase.ValueEquals("started") &&
            progress.TryGetProperty("scriptCommand", out var field) && field.ValueKind == System.Text.Json.JsonValueKind.String
            ? CheckedCommand(field.GetString(), digest) : null;
    }

    private static string? CheckedCommand(string? command, string? digest)
    {
        if (command is not { Length: > 0 and <= 180 } ||
            !System.Text.RegularExpressions.Regex.IsMatch(command,
                @"\A(?:(?:npm|pnpm|yarn) run [A-Za-z0-9][A-Za-z0-9:_-]*|npm ci|(?:npm|pnpm|yarn) test|(?:node|python3?|bash) (?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+\.(?:mjs|cjs|js|py|sh)(?: (?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+\.(?:json|html|md))?)\z"))
            return null;
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(command));
        return Convert.ToHexString(hash).Equals(digest, StringComparison.OrdinalIgnoreCase) ? command : null;
    }

    internal static (string Checkpoint, string Command)? TimeoutRepair(string? error)
    {
        if (!IsWorkspaceCommandTimeout(error) && !(FailureField(error, "code") == "runtime.repeated_operation" &&
            FailureField(error, "cause") == "workspace.command.timeout")) return null;
        var checkpoint = FailureField(error, "checkpoint");
        var command = CheckedCommand(FailureField(error, "command"), FailureField(error, "operation"));
        return checkpoint?.Length is 40 or 64 && checkpoint.All(Uri.IsHexDigit) && command is not null
            ? (checkpoint, command) : null;
    }

    internal static string WorkspaceTimeoutHeadline(string error) =>
        CheckedCommand(FailureField(error, "command"), FailureField(error, "operation")) is { } command
            ? $"The workspace command `{command}` exceeded its deadline."
            : "A workspace command exceeded its deadline. The command name is unavailable for this attempt.";

    public static bool IsWorkspaceCommandTimeout(string? error) =>
        error?.StartsWith("agent-failure:v1;", StringComparison.Ordinal) == true &&
        (error.Split(';').Contains("code=workspace.command.timeout", StringComparer.Ordinal) ||
         error.Split(';').Contains("code=agent.unhandled", StringComparer.Ordinal) &&
         error.Split(';').Any(x => x is "exceptionType=WorkspaceCommandTimeoutException" or "exceptionType=WorkspaceCommandTerminationException"));

    public static bool IsNonRetryable(string? error) =>
        error?.StartsWith("agent-failure:v1;", StringComparison.Ordinal) == true &&
        error.Split(';').Contains("retryable=false", StringComparer.Ordinal);

    public static bool IsRetryableTransport(string? error) =>
        error?.StartsWith("agent-failure:v1;", StringComparison.Ordinal) == true &&
        error.Split(';').Contains("code=runtime.transport", StringComparer.Ordinal) &&
        error.Split(';').Contains("retryable=true", StringComparer.Ordinal);

    public static bool IsRetryableDevelopmentCheckpoint(string? error) =>
        error?.StartsWith("agent-failure:v1;", StringComparison.Ordinal) == true &&
        error.Split(';').Contains("retryable=true", StringComparer.Ordinal) &&
        error.Split(';').Any(field => field is "code=development.progress" or "code=development.infrastructure");

    public static bool IsRecoverableAtAttentionReview(string? error)
    {
        if (error?.StartsWith("agent-failure:v1;", StringComparison.Ordinal) != true ||
            IsNonRetryable(error)) return false;
        var code = error.Split(';')
            .FirstOrDefault(x => x.StartsWith("code=", StringComparison.Ordinal))?[5..];
        return code is "runtime.transport" or "agent.invalid_operation" or
            "agent.payload_invalid" or "agent.unhandled" or "development.progress";
    }

    public static bool IsLlmProviderBlocker(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return false;
        return reason.Contains("platform.llm.chat-stream.v1", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("LLM provider", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("Inference could not run", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("output-token budget", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsDevelopmentBlocker(string? reason) =>
        reason?.StartsWith("Development is blocked:", StringComparison.OrdinalIgnoreCase) == true;

    public static string DescribeCollaborationFailure(string? summary) => PresentCollaborationFailure(summary).Summary;

    internal static bool IsModelReplyFailure(string? summary)
    {
        const string prefix = "Collaboration failed because an agent turn could not continue: ";
        var error = summary?.StartsWith(prefix, StringComparison.Ordinal) == true ? summary[prefix.Length..] : summary;
        return error?.StartsWith("agent-failure:v1;", StringComparison.Ordinal) == true &&
            (FailureField(error, "exceptionType") == "AgentModelJsonException" || FailureField(error, "code") == "llm.response_invalid");
    }

    internal sealed record CollaborationFailure(string Summary, string Diagnostics, bool IsModelReplyFailure);

    internal static CollaborationFailure PresentCollaborationFailure(string? summary)
    {
        const string prefix = "Collaboration failed because an agent turn could not continue: ";
        var error = summary?.StartsWith(prefix, StringComparison.Ordinal) == true
            ? summary[prefix.Length..] : summary;
        if (error?.StartsWith("agent-failure:v1;", StringComparison.Ordinal) != true)
            error = null;

        var exceptionType = SafeExceptionType(FailureField(error, "exceptionType"));
        var diagnosticId = SafeDiagnosticId(FailureField(error, "diagnosticId"));
        var code = FailureField(error, "code");
        var description = code switch
        {
            "llm.context_length" => "The request was too large for the AI model to handle.",
            "llm.dispatch_denied" or "capability.denied" or "platform.capability.denied" =>
                "An agent lacked a permission it needed to continue.",
            "llm.provider_unavailable" => "The AI service was unavailable when an agent tried to use it.",
            "llm.request_failed" or "runtime.transport" =>
                "A connection or service error interrupted an agent's work.",
            _ when exceptionType == "AgentModelJsonException" || code == "llm.response_invalid" =>
                "C-Sweet couldn’t use an AI reply to finish the collaboration.",
            "agent.payload_invalid" => "C-Sweet couldn’t accept an agent’s result.",
            _ when FailureField(error, "capability") == "platform.llm.chat-stream.v1" =>
                "An agent couldn’t get a reply from its AI service.",
            _ => "An agent stopped before completing its part of the collaboration."
        };
        return new(description, FailureDiagnostics(exceptionType, SafeHttpStatus(FailureField(error, "httpStatus")), diagnosticId),
            IsModelReplyFailure(error));
    }
    public static string DescribeBlocker(string? error, string? runtimeLog = null)
    {
        if (error == "The prior runtime lease expired.")
            return "C-Sweet stopped receiving the agent's work heartbeat, so this execution attempt expired. " +
                "Check the agent runtime output and AgentHost logs for the failure immediately before the heartbeat stopped. " +
                "Resolve that failure, then move this task back to To Do to retry.";
        var capability = FailureField(error, "capability");
        var code = FailureField(error, "code");
        if (code == "llm.context_length") return ContextLengthMessage;
        if (code == "development.progress")
            return "The development controller paused after repeated work without new evidence. Source and the execution plan are retained. " +
                "Bounded recovery resumes in a fresh model session; a slow model response alone is not a stall. " +
                "If recovery is exhausted, inspect the controller and model tool trace rather than revising the ticket's acceptance criteria.";
        if (code == "development.infrastructure")
            return "Required development tooling or runtime infrastructure is unavailable. Source and the execution plan are retained. " +
                "Restore the resource recorded in the execution plan and rerun its recorded check before resuming. " +
                "Missing runtime evidence is not a completed acceptance check or a business decision.";
        if (code == "runtime.resources.exhausted")
            return "The workload reached its approved memory or replacement limit. The last saved source is retained. Automatic coding retries stopped; review capacity, the checkpoint and guest evidence before authorizing recovery.";
        if (code == "runtime.repeated_operation" && FailureField(error, "cause") == "workspace.command.timeout")
        {
            var command = FailureField(error, "command");
            var checkedCommand = CheckedCommand(command, FailureField(error, "operation"));
            return $"The workspace command{(checkedCommand is null ? "" : " `" + checkedCommand + "`")} timed out after the same operation had already stopped an earlier attempt. Inspect the saved source and repair the command before running it again.";
        }
        if (code == "runtime.repeated_operation")
            return "The same operation was interrupted repeatedly. Source and attempt evidence are retained. Automatic coding retries stopped for infrastructure diagnosis; a missing heartbeat alone does not establish a memory failure.";
        var exceptionType = SafeExceptionType(FailureField(error, "exceptionType"));
        var httpStatus = SafeHttpStatus(FailureField(error, "httpStatus"));
        var diagnosticId = SafeDiagnosticId(FailureField(error, "diagnosticId"));
        if (code == "runtime.transport")
        {
            var matchedStreamFailure = diagnosticId is not null && runtimeLog?.Contains(
                $"Work failure summary {diagnosticId}: HttpRequestException: Error while copying content to a stream.",
                StringComparison.Ordinal) == true;
            return RecoverableFailureMessage(matchedStreamFailure
                ? "HTTP content transfer failed: Error while copying content to a stream. The underlying connection cause was not captured."
                : "An HTTP request failed. The exact connection cause was not captured in the failure report.",
                exceptionType, httpStatus, diagnosticId, IsRecoverableAtAttentionReview(error));
        }
        if (code is "agent.invalid_operation")
            return RecoverableFailureMessage("The agent stopped before reporting a structured result.", exceptionType, httpStatus, diagnosticId, IsRecoverableAtAttentionReview(error));
        if (code is "agent.payload_invalid")
            return RecoverableFailureMessage("The agent returned an invalid structured result.", exceptionType, httpStatus, diagnosticId, IsRecoverableAtAttentionReview(error));
        if (code is "agent.unhandled")
            return RecoverableFailureMessage("The agent run ended unexpectedly.", exceptionType, httpStatus, diagnosticId, IsRecoverableAtAttentionReview(error));
        return capability switch
        {
            "platform.llm.chat-stream.v1" => "Inference could not run. Check the configured provider's model readiness and inference diagnostics, then retry this task.",
            "platform.decision.decide.v1" => "The project decision could not be approved. Check its authority and current revision before retrying this task.",
            _ => "This task stopped after an execution failure exhausted automatic recovery or could not be retried. Review the agent's work diagnostics and resolve the cause before retrying."
        };
    }

    private static string? FailureField(string? error, string name) => error?.Split(';')
        .FirstOrDefault(x => x.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];

    private static string? SafeExceptionType(string? value) => !string.IsNullOrWhiteSpace(value) &&
        value.All(char.IsLetterOrDigit) ? value : null;

    private static string? SafeHttpStatus(string? value) => int.TryParse(value, out var status) &&
        Enum.IsDefined(typeof(System.Net.HttpStatusCode), status) ? status.ToString() : null;

    private static string? SafeDiagnosticId(string? value) => Guid.TryParse(value, out var identifier)
        ? identifier.ToString("D") : null;

    private static string RecoverableFailureMessage(string headline, string? exceptionType,
        string? httpStatus, string? diagnosticId, bool retryable)
    {
        var diagnostics = FailureDiagnostics(exceptionType, httpStatus, diagnosticId);
        var evidence = diagnostics.Length == 0 ? string.Empty : "\n\n" + diagnostics;
        var recovery = retryable
            ? "C-Sweet will retry this task automatically within its automatic recovery limit; repeated failures use a longer backoff."
            : "This failure is not eligible for automatic retry. Resolve the reported issue before requeuing the task.";
        return $"{headline}{evidence}\n\n{recovery}";
    }

    private static string FailureDiagnostics(string? exceptionType, string? httpStatus, string? diagnosticId)
    {
        var details = new List<string>();
        if (exceptionType is not null) details.Add($"**Failure type:** `{exceptionType}`");
        if (httpStatus is not null) details.Add($"**HTTP status:** `{httpStatus}`");
        if (diagnosticId is not null) details.Add($"**Diagnostic ID:** `{diagnosticId}`");
        return string.Join("  \n", details);
    }
}
