using System.Text.RegularExpressions;
using CSweet.Contracts.WorkManagement;

namespace CSweet.UI.Components.WorkBoards;

// The original comment is an immutable receipt used for redelivery. Only change its presentation.
internal static partial class DeliveryReviewPresentation
{
    [GeneratedRegex(@"^delivery-finding:[a-fA-F0-9]{32}:\S+:[a-fA-F0-9]{16}$")]
    private static partial Regex Receipt();

    [GeneratedRegex(@"\b(?:[a-fA-F0-9]{64}|[a-fA-F0-9]{40}|[a-fA-F0-9]{32})\b")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"(?i)\bcommit\s+([a-f0-9]{40})\b")]
    private static partial Regex Commit();

    public static bool CitesMultipleCommits(string body) =>
        Commit().Matches(body).Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();

    public static string[] Findings(WorkItemCommentResponse comment)
    {
        if (comment.AuthorKind != "AutomationIdentity" || comment.Kind != "delivery-remediation") return [];
        var lines = comment.Body.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return lines.Skip(lines.Length > 0 && Receipt().IsMatch(lines[0]) ? 1 : 0)
            .Select(line => line.StartsWith("Block: ", StringComparison.Ordinal) ? line[7..].Trim() : line)
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    public static string Preview(string text, int length = 280)
    {
        if (text.StartsWith("Changes requested (", StringComparison.Ordinal))
        {
            var end = text.IndexOf(" Reviewer summary:", StringComparison.Ordinal);
            if (end > 0) text = text[..end];
        }
        return WorkBoardWorkspacePresentation.CardText(Identifier().Replace(text, m => m.Value[..8] + "…"), length);
    }
}
