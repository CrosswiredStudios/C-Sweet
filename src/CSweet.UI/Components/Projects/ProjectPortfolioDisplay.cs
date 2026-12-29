using CSweet.Contracts.Core;
using CSweet.Contracts.WorkManagement;
using CSweet.UI.Localization;
using CSweet.UI.Components.WorkBoards;

namespace CSweet.UI.Components.Projects;

// The project overview and the portfolio card must agree on estimates, partial totals and launch targets.
internal readonly struct ProjectPortfolioDisplay(IAppLocalizer localizer, UserTime time)
{
    public static string? LaunchHref(ProjectPlayableBuild? build, string projectHref)
    {
        if (build is null) return null;
        if (Uri.TryCreate(build.Url, UriKind.Absolute, out var url) &&
            url.Scheme is "http" or "https" && url.UserInfo.Length == 0) return url.AbsoluteUri;
        return build.Kind == "Web" ? $"{projectHref}/play/{build.BuildId:D}" : null;
    }

    public (string State, string Label, string Owner, string? Detail) Activity(ProjectBoardActivity ticket, CurrentActivityItem? item)
    {
        var live = item is null ? null : ActivityPresentation.Create(item, DateTimeOffset.UtcNow, false, localizer);
        var label = live?.StatusLabel(localizer) ?? (ticket.Status == "WaitingForApproval"
            ? localizer["ActivityCard.State.Waiting"] : localizer["Portfolio." + ticket.Status]);
        var detail = live is { State: ActivityState.Waiting } ? live.Action : live?.Item.ActivityLabel ?? ticket.Reason;
        return (live?.StatusClass ?? ticket.Status, label, live?.Item.EmployeeName ?? ticket.Assignee ?? localizer["Projects.NotAssigned"], detail);
    }

    public static string Initials(string name) => string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Take(2).Select(part => System.Globalization.StringInfo.GetNextTextElement(part).ToUpperInvariant()));

    public static string TicketState(ProjectTicket ticket) => ticket.Hold switch
    {
        WorkTicketHold.Dependencies => "Dependencies",
        WorkTicketHold.Blocked => "Blocked",
        _ => ticket.Column?.Category ?? ticket.Status
    };

    public string TicketLabel(ProjectTicket ticket) => ticket.Hold switch
    {
        WorkTicketHold.Dependencies => localizer["ActivityCard.Heading.Dependencies"],
        WorkTicketHold.Blocked => localizer["Portfolio.Blocked"],
        _ => ticket.Column?.Name ?? localizer["Portfolio." + ticket.Status]
    };

    public string Assignee(ProjectTicket ticket)
    {
        var name = string.IsNullOrWhiteSpace(ticket.Assignee) ? localizer["ProjectReleases.Owner.Unassigned"] : ticket.Assignee;
        return ticket is { Status: "Ready", Column.Category: "InProgress", Hold: WorkTicketHold.None }
            ? $"{name} ({localizer["ActivityCard.State.Queued"]})" : name;
    }

    public string Finish(ProjectSprint sprint)
    {
        if (sprint.Status == "Paused") return localizer["Portfolio.Paused"];
        if (sprint.Status == "AwaitingAcceptance") return localizer["Portfolio.Acceptance"];
        if (sprint.Forecast?.BlockingItemCount > 0) return localizer["Portfolio.OnHold"];
        if (sprint.Forecast is not { EarliestCompletionAt: { } start, LatestCompletionAt: { } end })
            return localizer["Portfolio.Unavailable"];
        return WorkBoardWorkspacePresentation.FinishRange(time, start, end);
    }

    public string Spend(ProjectUsage u)
    {
        if (u.Calls == 0 || u.MissingPrices == u.Calls) return "—";
        var low = Amount(u.LowUsd);
        var high = Amount(u.HighUsd);
        return (low == high ? low : $"{low}–{high}") + Partial(u.MissingPrices);
    }
    private string Amount(decimal value) => value is > 0 and < .01m ? "<$0.01" : $"${time.FormatNumber(value)}";
    public string Tokens(ProjectUsage u) => u.Calls == 0 || u.MissingTokens == u.Calls && u.Tokens == 0
        ? "—" : time.FormatNumber(u.Tokens) + Partial(u.MissingTokens);
    private string Partial(long count) => count == 0 ? "" : $" · {localizer["Portfolio.Partial"]}";
    public string Breakdown(ProjectUsage u) => localizer.Format("Portfolio.Breakdown", new
    {
        calls = time.FormatNumber(u.Calls), input = TokenCount(u.Input, u), output = TokenCount(u.Output, u)
    });

    private string TokenCount(long count, ProjectUsage usage) =>
        usage.MissingTokens == usage.Calls && count == 0 ? "—" : time.FormatNumber(count);
}
