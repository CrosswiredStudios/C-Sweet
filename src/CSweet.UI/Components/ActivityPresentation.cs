using CSweet.Contracts.Core;
using CSweet.UI.Localization;
using Icon = MudBlazor.Icons.Material.Outlined;

namespace CSweet.UI.Components;

public enum ActivityState { Unknown, Executing, Waiting, Budget, Attention, Recovering, Unconfirmed, Finalizing, Finished }
public enum StreamStatus { Waiting, Connecting, Live, Restricted, Disconnected, Partial, Unavailable, Completed, Failed, Interrupted, Cancelled, Erased, IntegrityFailure }
public readonly record struct StreamUpdate(Guid RunId, StreamStatus Status);

internal sealed record ActivityKindStyle(string Name, string IconPath, string Accent, string ActiveLabel = "Working")
{
    public string LabelKey => "ActivityCard.Kind." + Name;
}

internal static class ActivityKindCatalog
{
    private static readonly ActivityKindStyle Background = new("Background", Icon.Layers, "light-dark(#718198, #b2c0d4)");
    private static readonly Dictionary<string, ActivityKindStyle> Styles = new ActivityKindStyle[]
    {
        new("Work", Icon.TaskAlt, "light-dark(#4573db, #93b4ff)"),
        new("Collaboration", Icon.CompareArrows, "light-dark(#12a585, #64d9b5)", "Responding"),
        new("Chat", Icon.ChatBubbleOutline, "light-dark(#ce588b, #f694bd)", "Responding"),
        new("Discussion", Icon.Forum, "light-dark(#159cb1, #79d8e9)", "Responding"),
        new("Review", Icon.FactCheck, "light-dark(#c27537, #efa66e)", "Reviewing"),
        new("Build", Icon.Build, "light-dark(#6057c7, #a99aff)"),
        new("Testing", Icon.Science, "light-dark(#418fdf, #81caff)", "Testing"),
        new("Update", Icon.Assignment, "light-dark(#925ce1, #c398ff)"),
        new("Model", Icon.AutoAwesome, "light-dark(#ae74c7, #e0acff)")
    }.ToDictionary(style => style.Name);

    public static ActivityKindStyle Get(string kind) => Styles.GetValueOrDefault(kind, Background);
}

public sealed record ActivityPresentation(CurrentActivityItem Item, ActivityState State, string Action, string Age,
    CurrentActivityGeneration? Generation)
{
    internal ActivityKindStyle Kind => ActivityKindCatalog.Get(Item.ActivityKind);
    public bool IsActive => State == ActivityState.Executing;
    public bool HasTicket => Item.WorkItemId.HasValue && Item.BoardId.HasValue;
    private bool IsQueued => State == ActivityState.Waiting && Item.WaitKind == ActivityWaitKind.AgentQueue;
    public string StatusClass => State switch
    {
        ActivityState.Executing => "working",
        ActivityState.Finished => "finished",
        ActivityState.Attention or ActivityState.Recovering or ActivityState.Unconfirmed => "attention",
        _ => "waiting"
    };
    public string StatusIcon => State switch
    {
        ActivityState.Attention or ActivityState.Recovering or ActivityState.Unconfirmed => Icon.ErrorOutline,
        ActivityState.Finished => Icon.CheckCircle,
        _ => Icon.Schedule
    };

    public string StatusLabel(IAppLocalizer l) => IsQueued ? l["ActivityCard.State.Queued"] : StateLabel(State, Item.State, l);

    public static string StateLabel(string raw, IAppLocalizer l) => StateLabel(ParseState(raw), raw, l);

    private static string StateLabel(ActivityState state, string fallback, IAppLocalizer l) =>
        state == ActivityState.Unknown ? fallback : l["ActivityCard.State." + state];

    public string Heading(IAppLocalizer l)
    {
        if (State == ActivityState.Budget) return l["ActivityCard.Heading.Budget"];
        if (Item.ActivityLabel is { } label) return label;
        if (Item.ActivityKind == "Collaboration")
            return l.Format("ActivityCard.Collaboration", new { name = Item.CollaborationName ?? l["ActivityCard.Coordination"] });
        var key = Item.ActivityKind switch
        {
            "Review" => IsActive ? "Review" : IsQueued ? "ReviewQueued" : "ReviewWaiting",
            "Chat" => "Chat",
            "Model" => "Model",
            _ when IsQueued => "Queued",
            _ when State == ActivityState.Waiting => Item.WaitKind switch
            {
                ActivityWaitKind.Approval => "Approval",
                ActivityWaitKind.ModelCapacity => "Capacity",
                ActivityWaitKind.FollowUp => "FollowUp",
                ActivityWaitKind.Compute => "Compute",
                _ => "Dependencies"
            },
            _ when State == ActivityState.Attention => "Attention",
            _ => Item.WorkItemId.HasValue ? "Task" : "Background"
        };
        return l["ActivityCard.Heading." + key];
    }

    public static ActivityPresentation Create(CurrentActivityItem item, DateTimeOffset now, bool connected, IAppLocalizer l)
    {
        var state = ParseState(item.State);
        var action = item.Generation is not null && item.CanInspect && state == ActivityState.Executing
            ? l["ActivityCard.Speed.Action"] : item.CurrentAction;
        if (state == ActivityState.Executing && item.LeaseExpiresAt <= now)
        {
            state = ActivityState.Recovering;
            action = l["ActivityCard.Expired"];
        }
        else if (state == ActivityState.Executing && now - (item.LastProgressAt ?? item.StartedAt) > TimeSpan.FromMinutes(5))
        {
            state = ActivityState.Unconfirmed;
            action = l["ActivityCard.Stale"];
        }
        var speed = connected && item.CanInspect && state == ActivityState.Executing && item.Compute is null &&
            item.Generation is { TokensPerSecond: > 0 } sample && double.IsFinite(sample.TokensPerSecond) &&
            sample.ObservedAt <= now && now - sample.ObservedAt < CurrentActivityGeneration.MaximumAge ? sample : null;
        return new(item, state, action, FormatAge(now - item.StartedAt, l), speed);
    }

    public static ActivityState ParseState(string state) => state switch
    {
        "Executing" => ActivityState.Executing,
        "Waiting" => ActivityState.Waiting,
        "Waiting for budget" => ActivityState.Budget,
        "Needs attention" => ActivityState.Attention,
        "Recovering" => ActivityState.Recovering,
        "Unconfirmed" => ActivityState.Unconfirmed,
        "Finalizing" => ActivityState.Finalizing,
        "Finished" => ActivityState.Finished,
        _ => ActivityState.Unknown
    };

    public static string FormatAge(TimeSpan age, IAppLocalizer l) => age.TotalSeconds < 60
        ? l.Format("CurrentActivity.Seconds", new { count = Math.Max(0, age.Seconds) })
        : age.TotalMinutes < 60 ? l.Format("CurrentActivity.Minutes", new { count = age.Minutes })
        : age.TotalHours < 24 ? l.Format("CurrentActivity.Hours", new { count = age.Hours })
        : l.Format("CurrentActivity.Days", new { count = age.Days });
}
