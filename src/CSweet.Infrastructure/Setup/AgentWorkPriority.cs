using CSweet.Agent.SDK;
using CSweet.Domain.Setup;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.Setup;

internal static class AgentWorkPriority
{
    internal const int Handoff = 1;
    internal const int Normal = 2;

    internal sealed class Ranked
    {
        public required AgentWorkItem Item { get; init; }
        public int Priority { get; init; }
    }

    // Shared SQL projection. Priority changes ordering only, never eligibility or lease authority.
    internal static IQueryable<Ranked> Rank(this IQueryable<AgentWorkItem> items, DateTimeOffset now)
    {
        var aged = now.AddMinutes(-2);
        return items.Select(w => new Ranked
        {
            Item = w,
            Priority = w.Kind == Domain.Setup.AgentWorkKind.ConfigurationUpdate ? 0 :
                w.AvailableAt <= aged || w.Name == "work.execution.run" ||
                w.Name == AgentCoordinationEvents.TurnRequested ||
                w.Name == WorkstreamEventNames.DecisionRequestedV1 ||
                w.Name == WorkstreamEventNames.DecisionDecidedV1 ||
                w.Name == WorkstreamEventNames.SprintChangedV1 ? Handoff :
                w.Name == ProjectHealthEvents.OwnerReportRequested ? 5 :
                w.Name == AgentAttentionEvents.ReviewDue ? 4 :
                w.Name == WorkDeliveryCapabilities.Changed ? 3 : Normal
        });
    }
}
