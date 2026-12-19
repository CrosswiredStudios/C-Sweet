using CSweet.Agent.SDK;
using CSweet.Domain.Setup;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.Setup;

internal static class AgentWorkPriority
{
    internal const int Handoff = 1;
    private const int AgedEvent = 2;
    internal const int Normal = 3;
    private const int Review = 5;
    internal static readonly string[] ReviewEvents =
        [AgentAttentionEvents.ReviewDue, ProjectHealthEvents.ReviewDue, ManagementEvents.ReviewDue];

    // A saved release orders peers, but must never promote a review-only VM over a
    // project that became runnable during teardown. Mixed inboxes use their best work.
    internal static int RuntimePriority(int? priority, bool hasHandoff, DateTimeOffset queuedAt, DateTimeOffset now)
    {
        if (priority == Review) return Review;
        if (hasHandoff && priority.HasValue) return -1;
        // A runtime may have waited for an unrelated review. Age its actual
        // inbox demand in Rank, and use queue age only for scheduled starts.
        if (!priority.HasValue && queuedAt <= now.AddMinutes(-2)) return Handoff;
        return priority ?? Normal;
    }

    internal sealed class Ranked
    {
        public required AgentWorkItem Item { get; init; }
        public int Priority { get; init; }
    }

    // Shared SQL projection. Priority changes ordering only, never eligibility or lease authority.
    internal static IQueryable<Ranked> Rank(this IQueryable<AgentWorkItem> items, DateTimeOffset now)
    {
        var aged = now.AddMinutes(-2);
        var overdue = now.AddMinutes(-5);
        return items.Select(w => new Ranked
        {
            Item = w,
            Priority = w.Kind == Domain.Setup.AgentWorkKind.ConfigurationUpdate ? 0 :
                w.Kind == Domain.Setup.AgentWorkKind.Event && ReviewEvents.Contains(w.Name) ? Review :
                w.AvailableAt <= overdue ||
                (w.AvailableAt <= aged && (w.Kind != Domain.Setup.AgentWorkKind.Event ||
                    w.Name == PersonalTodoEvents.Available)) ||
                w.Name == WorkManagementCapabilityNames.ExecutionRun ||
                w.Name == AgentCoordinationEvents.TurnRequested ||
                w.Name == WorkstreamEventNames.DecisionRequestedV1 ||
                w.Name == WorkstreamEventNames.DecisionDecidedV1 ||
                w.Name == WorkstreamEventNames.SprintChangedV1 ? Handoff :
                w.AvailableAt <= aged ? AgedEvent :
                w.Name == ProjectHealthEvents.OwnerReportRequested ? 6 :
                w.Name == WorkDeliveryCapabilities.Changed ? 4 : Normal
        });
    }
}
