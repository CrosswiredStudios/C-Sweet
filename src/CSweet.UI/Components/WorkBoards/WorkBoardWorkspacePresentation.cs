using System.Globalization;
using CSweet.Contracts.WorkManagement;
using CSweet.UI.Localization;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.UI.Components.WorkBoards;

public static class WorkBoardWorkspacePresentation
{
    internal static IReadOnlyDictionary<Guid, WorkDependencyState> DependencyStates(
        IEnumerable<WorkBoardItemResponse> items, bool isProjectBoard = false)
        => items.ToDictionary(x => x.Id, x => new WorkDependencyState(x.Id,
            WorkBoardPresentation.DisplayTitle(x, isProjectBoard), x.Status, x.DependencyItemIds));

    public static string? DependencyWait(WorkBoardItemResponse item, IReadOnlyList<WorkBoardItemResponse> items, bool isProjectBoard = false)
        => item.DependencyItemIds.Count == 0 ? null : DependencyWait(item, DependencyStates(items, isProjectBoard));

    public static string? DependencyWait(WorkBoardItemResponse item, IReadOnlyDictionary<Guid, WorkDependencyState> states)
    {
        if (Hold(item, states) != WorkTicketHold.Dependencies) return null;
        var roots = WorkDependencyStatus.UnmetRoots(item.Id, states);
        return roots.Count == 0 ? null : "Waiting for " + string.Join(", ", roots.Take(3).Select(x => $"{x.Label} ({x.Status})")) +
            (roots.Count > 3 ? $" and {roots.Count - 3} more prerequisites" : "");
    }
    /// <summary>Caps card display text without changing stored content or splitting a text element.</summary>
    public static string CardText(string? value, int maximumLength = 80)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumLength, 1);
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var boundaries = StringInfo.ParseCombiningCharacters(value);
        if (boundaries.Length <= maximumLength) return value;
        return maximumLength == 1 ? "…" : value[..boundaries[maximumLength - 1]].TrimEnd() + "…";
    }

    // Historical generated goals include an internal planning digest. Keep user-authored goals intact.
    public static string? SprintGoal(string? goal) =>
        string.IsNullOrWhiteSpace(goal) || System.Text.RegularExpressions.Regex.IsMatch(goal,
            @"\A(?:Deliver reconciled planning package [a-fA-F0-9]{64}\.|Draft against accepted scope [a-fA-F0-9]{64}\. Scope remains provisional until specialist estimates and readiness checks are recorded\.)\z")
            ? null : goal;

    public static string FinishRange(UserTime time, DateTimeOffset start, DateTimeOffset end)
    {
        var from = time.ToUser(start);
        var to = time.ToUser(end);
        var date = from.Year == to.Year ? "MMM d" : "MMM d, yyyy";
        var first = time.Format(from, date);
        if (from.Date != to.Date) return $"{first} – {time.Format(to, date)}";
        var earliest = time.Format(from, "t");
        var latest = time.Format(to, "t");
        return earliest == latest ? $"{first}, {earliest}" : $"{first}, {earliest} – {latest}";
    }

    public static string SprintLabel(WorkSprintResponse sprint) =>
        sprint.Status == "AwaitingAcceptance" ? "Awaiting Acceptance" : sprint.Status;

    public static Guid? SelectSprint(IEnumerable<WorkSprintResponse> sprints, Guid? selectedId)
    {
        var available = sprints.ToList();
        return available.FirstOrDefault(x => x.Id == selectedId)?.Id ??
               available.FirstOrDefault(x => x.Status == "Active")?.Id ??
               available.FirstOrDefault(x => x.Status == "AwaitingAcceptance")?.Id ??
               available.FirstOrDefault(x => x.Status == "Paused")?.Id;
    }

    public static bool IsSprintTicket(WorkBoardItemResponse item) =>
        item.SprintId.HasValue && item.Status != "Cancelled" &&
        (item.ExecutionMode == Wire.WorkItemExecutionModes.Executable || item.Planning?.Workflow is not null);

    public static IReadOnlyList<WorkBoardItemResponse> ScopeItems(
        IEnumerable<WorkBoardItemResponse> items, WorkBoardView view, Guid? sprintId) =>
        items.Where(item => view switch
        {
            WorkBoardView.Sprint => item.SprintId == sprintId && IsSprintTicket(item),
            WorkBoardView.Backlog => item.SprintId is null && item.Status is not ("Completed" or "Cancelled"),
            WorkBoardView.Leadership => false,
            _ => true
        }).OrderBy(x => x.Rank).ToList();

    public static string ShortIdentifier(WorkBoardItemResponse item, string boardKey)
    {
        var prefix = boardKey + "-";
        return !string.IsNullOrWhiteSpace(boardKey) && item.Identifier?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true
            ? "#" + item.Identifier[prefix.Length..] : item.Identifier ?? item.Kind;
    }

    public static string TypeLabel(WorkBoardItemResponse item)
    {
        if (string.IsNullOrWhiteSpace(item.TypeKey)) return item.Kind;
        var parts = item.TypeKey.Split('.');
        var name = parts.Length >= 2 && parts[^1].StartsWith('v') ? parts[^2] : item.Kind;
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.Replace('-', ' '));
    }

    public static WorkTicketHold Hold(WorkBoardItemResponse item, IReadOnlyDictionary<Guid, WorkDependencyState> states,
        Wire.WorkItemExecutionResponse? execution = null) =>
        WorkDependencyStatus.Hold(item.Status, item.BlockReason,
            !item.WaitingForCompute && item.DependencyItemIds.Any(id => !states.TryGetValue(id, out var dependency) ||
                dependency.Status != "Completed"), execution?.Status == "Blocked");

    public static bool HasBlocker(WorkBoardItemResponse item) =>
        WorkDependencyStatus.Hold(item.Status, item.BlockReason, false) == WorkTicketHold.Blocked;

    public static string? BlockerReason(WorkBoardItemResponse item)
    {
        if (item.Status is "Completed" or "Cancelled") return null;
        if (!string.IsNullOrWhiteSpace(item.BlockReason)) return item.BlockReason;
        // A workflow ticket's wait can be a stage key, not a human-readable explanation.
        if (item.Status is not ("Blocked" or "Failed") ||
            item.TypeKey == Wire.WorkItemTypeKeys.WorkflowTicketV1 && !item.WaitingForCompute) return null;
        return string.IsNullOrWhiteSpace(item.InputWaitReason) ? null : item.InputWaitReason;
    }

    public static string? AttentionReason(WorkBoardItemResponse item, Wire.WorkItemExecutionResponse? execution)
    {
        if (item.Status is "Completed" or "Cancelled") return null;
        if (item.WaitingForCompute) return item.InputWaitReason ?? "Waiting for compute";
        if (!string.IsNullOrWhiteSpace(execution?.BlockedReason)) return DeliveryReviewPresentation.Preview(execution.BlockedReason);
        if (BlockerReason(item) is { } reason) return DeliveryReviewPresentation.Preview(reason);
        if (execution?.Status is "Blocked" or "Failed") return $"Execution {execution.Status.ToLowerInvariant()}";
        if (item.Approvals.Any(x => x.PlanningRevision == item.PlanningRevision && x.Status == Wire.WorkItemApprovalStatuses.ChangesRequested))
            return "Approval changes requested";
        if (item.Approvals.Any(x => x.PlanningRevision == item.PlanningRevision && x.Status == Wire.WorkItemApprovalStatuses.Pending))
            return "Awaiting specialist approval";
        return item.Status == "Blocked" ? "Work is blocked" : null;
    }

    /// <summary>Follow-ups own their own retry path. Never suggest restarting the rejected review.</summary>
    public static bool CanRetry(WorkBoardItemResponse item, IReadOnlyCollection<string> allowedActions) =>
        item.Status is "Blocked" or "Failed" && item.Correction is null &&
        (allowedActions.Contains(WorkItemActions.Move) || allowedActions.Contains(WorkOrchestrationActions.Retry));

    public static bool Matches(WorkBoardItemResponse item, string? search) =>
        WorkBoardPresentation.Matches(item, search) ||
        (!string.IsNullOrWhiteSpace(search) && item.AssignedDisplayName?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true);

    public static double CompletionPercent(WorkSprintResponse sprint) => sprint.ItemCount <= 0
        ? 0 : Math.Clamp(100d * sprint.CompletedItemCount / sprint.ItemCount, 0, 100);
}

public enum WorkBoardView { Sprint, Backlog, All, Sprints, Leadership }

public sealed record WorkBoardDropRequest(WorkBoardItemResponse Item, WorkBoardColumnResponse Column, Guid? BeforeItemId);
