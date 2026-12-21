using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using Microsoft.Extensions.AI;

namespace CSweet.Infrastructure.WorkManagement;

// Only these semantic keys can cross the boundary into a wording request. Never send
// the SDK envelope, exception message, user content, project identifiers or logs.
internal static class TicketFailureLanguage
{
    internal const string Fallback = "I couldn’t finish this step. The reason is unknown.";

    internal static string? Describe(string error)
    {
        var code = AgentTicketFeedback.DiagnosticField(error, "code");
        if (string.IsNullOrWhiteSpace(code) || code.StartsWith("llm.", StringComparison.Ordinal) ||
            error.Split(';').Select(x => x.Split('=', 2)[0]).GroupBy(x => x).Any(g => g.Count() > 1))
            return null;

        var operation = AgentTicketFeedback.DiagnosticField(error, "capability") switch
        {
            "git.workspace.prepare.v2" => "prepare",
            "git.workspace.publish.v2" => "publish",
            "git.workspace.sync.v1" => "sync",
            "work.item.read" => "ticket",
            "work.item.comments.read" => "comments",
            "work.board.read" => "board",
            _ => "step"
        };
        var problem = code switch
        {
            "platform.capability.unavailable" => "unavailable",
            "platform.capability.not_found" => "missing",
            _ => AgentTicketFeedback.DiagnosticField(error, "httpStatus") switch
            {
                "404" => "missing", "408" or "504" => "timeout", "413" => "large",
                "429" => "busy", "503" => "unavailable",
                _ => AgentTicketFeedback.DiagnosticField(error, "exceptionType") switch
                {
                    "FileNotFoundException" => "file",
                    "DirectoryNotFoundException" => "folder",
                    "TimeoutException" => "timeout",
                    "UnauthorizedAccessException" => "access",
                    "InvalidDataException" or "FormatException" => "format",
                    _ => "unknown"
                }
            }
        };
        return (operation, problem) == ("step", "unknown") ? null : operation + "/" + problem;
    }

    private static (string[] Actions, string[] Reasons, bool Unknown) Phrases(string request)
    {
        var keys = request.Split('/');
        if (keys.Length != 2) return ([], [], true);
        string[] actions = keys[0] switch
        {
            "prepare" => ["get the project files ready", "prepare the project files"],
            "publish" => ["share my changes", "publish my changes"],
            "sync" => ["transfer the project files", "sync the project files"],
            "ticket" => ["open the ticket", "read the ticket"],
            "comments" => ["read the comments", "open the ticket discussion"],
            "board" => ["open the work board", "read the work board"],
            "step" => ["finish this step", "complete this part of the work"],
            _ => []
        };
        string[] reasons = keys[1] switch
        {
            "unavailable" => ["a service I needed was unavailable", "the service was unavailable"],
            "missing" => ["the requested item could not be found", "the service could not find what I requested"],
            "timeout" => ["the request took too long", "the time allowed for the request ran out"],
            "large" => ["the request was too large", "the service could not accept that much data at once"],
            "busy" => ["the service received too many requests", "the service was handling too many requests at once"],
            "file" => ["I could not find a file I needed", "a file I needed could not be found"],
            "folder" => ["I could not find a folder I needed", "a folder I needed could not be found"],
            "access" => ["access was denied", "I did not have the required access"],
            "format" => ["the information was in an unexpected format", "I could not read the format of the information"],
            "unknown" => ["the reason is unknown"],
            _ => []
        };
        return (actions, reasons, keys[1] == "unknown");
    }

    // Keep all supported facts visible even with no configured model or during an outage.
    internal static string ImmediateReason(string request)
    {
        var (actions, reasons, unknown) = Phrases(request);
        if (actions.Length == 0 || reasons.Length == 0) return Fallback;
        var reason = unknown ? "The reason is unknown" : char.ToUpperInvariant(reasons[0][0]) + reasons[0][1..];
        return $"I couldn’t {actions[0]}. {reason}.";
    }

    // Compose a sentence from evidence-bound clauses. Reject extra claims, even if
    // the model also returned a valid sentence. The recovery suffix comes from Body.
    internal static async Task<string?> WriteAsync(IChatClient client, string request, int outputLimit, CancellationToken token)
    {
        var (actions, reasons, unknown) = Phrases(request);
        if (actions.Length == 0 || reasons.Length == 0 || outputLimit < 32) return null;
        var reply = await client.GetResponseAsync([
            new(ChatRole.System, """
                Write one short, natural sentence for a nontechnical colleague. Choose the clearest combination
                of the supplied action and reason. Keep their wording intact. Use "I couldn't ACTION because REASON."
                or "REASON, so I couldn't ACTION." If the reason is unknown, write only "I couldn't ACTION."
                Return only the sentence. Do not add advice, blame, recovery plans or technical details.
                """),
            new(ChatRole.User, $"Actions: {string.Join(" | ", actions)}\nReasons: {string.Join(" | ", reasons)}")
        ], new ChatOptions { MaxOutputTokens = Math.Min(512, outputLimit) }, token);
        var sentence = reply.Text.Trim().Replace('’', '\'');
        foreach (var action in actions)
        {
            var first = $"I couldn't {action}";
            if (unknown && sentence == first + ".") return first + ". The reason is unknown.";
            if (unknown) continue;
            foreach (var reason in reasons)
                if (sentence == $"{first} because {reason}." ||
                    sentence == $"{char.ToUpperInvariant(reason[0])}{reason[1..]}, so I couldn't {action}.")
                    return sentence;
        }
        return null;
    }

    internal static string Display(WorkItemComment comment) =>
        comment is { Kind: "agent.failure", AuthorKind: GrantSubjectKind.AgentInstallation, EditedAt: null,
            DeletedAt: null, FailureExplanation: { Length: > 0 } explanation } &&
        comment.IdempotencyKey.StartsWith("ticket-failure:", StringComparison.Ordinal)
            ? explanation : comment.Body;
}
