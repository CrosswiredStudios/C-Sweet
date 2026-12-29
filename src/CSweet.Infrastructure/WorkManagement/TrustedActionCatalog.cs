using CSweet.Application.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace CSweet.Infrastructure.WorkManagement;

// Register executors and the exits they implement together. Alternate exits have an
// explicit hold when a board has not opted in to that continuation.
internal static class TrustedActionCatalog
{
    private sealed record ActionSpec(Type Implementation, string Success, string[] Alternatives);
    private static readonly Dictionary<string, ActionSpec> Registered = new(StringComparer.Ordinal)
    {
        [GovernedMergeWorkActionExecutor.ActionName] =
            new(typeof(GovernedMergeWorkActionExecutor), "merged", ["published_external_merge"]),
        [TaskIntegrationWorkActionExecutor.ActionName] =
            new(typeof(TaskIntegrationWorkActionExecutor), "merged", ["target_changed", "integration_conflicts"])
    };

    public static void Register(IServiceCollection services)
    {
        foreach (var action in Registered.Values)
            services.AddScoped(typeof(ITrustedWorkActionExecutor), action.Implementation);
    }

    public static WorkOrchestrationValidationError? Validate(WorkOrchestrationStageDefinition stage,
        IEnumerable<string> outcomes)
    {
        WorkOrchestrationValidationError Error(string code, string message) =>
            new(code, message, StageKey: stage.Key);
        if (stage.PlatformAction is null || !Registered.TryGetValue(stage.PlatformAction, out var action))
            return Error("stage.platform_action", $"Select a registered platform action for '{stage.Key}'.");
        if (!outcomes.Contains(action.Success, StringComparer.Ordinal))
            return Error("transition.missing_outcome", $"Stage '{stage.Key}' needs a transition for '{action.Success}'.");
        if (outcomes.FirstOrDefault(o => o != action.Success && !action.Alternatives.Contains(o)) is { } extra)
            return Error("transition.unsupported_outcome", $"Stage '{stage.Key}' cannot emit '{extra}'.");
        return null;
    }
}
