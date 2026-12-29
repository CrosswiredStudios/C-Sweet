using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Contracts.WorkManagement;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

// Only the platform can choose these outcomes. Agent and manual stages use the
// outcomes declared by the work policy instead.
internal static class PlatformStageOutcomes
{
    internal const string Ready = "ready";
    internal const string Approved = "approved";
    internal const string Rejected = "rejected";

    internal static IReadOnlyList<string>? For(string stageType) => stageType switch
    {
        WorkOrchestrationStageTypes.Queue => [Ready],
        WorkOrchestrationStageTypes.ManagerApproval => [Approved, Rejected],
        WorkOrchestrationStageTypes.Terminal => [],
        _ => null
    };
}

public static partial class WorkOrchestrationPolicyValidator
{
    private static readonly HashSet<string> StageTypes =
    [
        WorkOrchestrationStageTypes.Queue,
        WorkOrchestrationStageTypes.AgentExecution,
        WorkOrchestrationStageTypes.ManualWork,
        "MemberExecution",
        WorkOrchestrationStageTypes.ManagerApproval,
        WorkOrchestrationStageTypes.TrustedPlatformAction,
        WorkOrchestrationStageTypes.Terminal
    ];

    // The digest excludes storage IDs, timestamps and enumeration order. Schema text is
    // deliberately exact. A fingerprint identifies rules, never an authorization decision.
    public static WorkPolicyAnalysis Analyze(string initialStageKey, string mergeMode,
        WorkOrchestrationConcurrencyLimits concurrency, IReadOnlyList<WorkOrchestrationStageDefinition> stages,
        IReadOnlyList<WorkOrchestrationTransitionDefinition> transitions, IReadOnlySet<Guid> boardColumnIds)
    {
        var errors = Validate(initialStageKey, mergeMode, concurrency, stages, transitions, boardColumnIds);
        if (errors.Count != 0) return new(errors, null);
        var ordered = stages.OrderBy(s => s.Key, StringComparer.Ordinal)
            .Select(s => s with { Name = s.Name.Trim() }).ToArray();
        var edges = transitions.OrderBy(t => t.FromStageKey, StringComparer.Ordinal)
            .ThenBy(t => t.OutcomeCode, StringComparer.Ordinal).ToArray();
        var digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = WorkSchema.Version, initialStageKey, mergeMode, concurrency, stages = ordered, transitions = edges
        }));
        var exits = edges.ToLookup(t => t.FromStageKey, t => t.OutcomeCode, StringComparer.Ordinal);
        var rules = ordered.Select(s => new WorkPolicyStageRule(s.Key, s.StageType, s.PlatformAction,
            exits[s.Key].ToArray(), s.StageType is WorkOrchestrationStageTypes.AgentExecution or "MemberExecution"
                ? WorkManagementCapabilityNames.ExecutionRun : null)).ToArray();
        return new(errors, new(WorkSchema.Version, Convert.ToHexStringLower(digest), rules));
    }

    public static IReadOnlyList<WorkOrchestrationValidationError> Validate(
        string initialStageKey,
        string mergeMode,
        WorkOrchestrationConcurrencyLimits concurrency,
        IReadOnlyList<WorkOrchestrationStageDefinition> stages,
        IReadOnlyList<WorkOrchestrationTransitionDefinition> transitions,
        IReadOnlySet<Guid> boardColumnIds)
    {
        var errors = new List<WorkOrchestrationValidationError>();
        if (mergeMode is not (WorkMergeModes.ManagerApproval or WorkMergeModes.Automatic))
            errors.Add(Error("policy.merge_mode", "Merge mode must be ManagerApproval or Automatic."));
        if (concurrency is null || concurrency.Global < 1 || concurrency.Organization < 1 || concurrency.Board < 1 ||
            concurrency.DefaultStage < 1 || concurrency.DefaultAssignee < 1)
            errors.Add(Error("policy.concurrency", "All concurrency limits must be positive."));
        if (stages is null || stages.Count == 0)
            errors.Add(Error("policy.stages_required", "At least one stage is required."));
        if (transitions is null || transitions.Any(t => t is null))
        {
            errors.Add(Error("policy.transitions", "Supply a list of transitions with no null entries."));
            return errors;
        }
        if (stages is null) return errors;
        if (stages.Any(s => s is null || s.Key is null))
        {
            errors.Add(Error("stage.key", "Each stage requires a key."));
            return errors;
        }
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var stage in stages)
        {
            // Older pins allow an empty display label. Only null would break normalization.
            if (stage.Name is null)
                errors.Add(Error("stage.name", "Supply a stage name.", stageKey: stage.Key));
            if (!keys.Add(stage.Key))
                errors.Add(Error("stage.duplicate", $"Stage key '{stage.Key}' is duplicated.", stageKey: stage.Key));
            if (!TokenRegex().IsMatch(stage.Key))
                errors.Add(Error("stage.key", $"Stage key '{stage.Key}' is invalid.", stageKey: stage.Key));
            if (!StageTypes.Contains(stage.StageType))
                errors.Add(Error("stage.type", $"Stage '{stage.Key}' has an invalid type.", stageKey: stage.Key));
            if (stage.ColumnId.HasValue && !boardColumnIds.Contains(stage.ColumnId.Value))
                errors.Add(Error("stage.column", $"Stage '{stage.Key}' references a column outside the board.", stageKey: stage.Key));
            if (stage.TimeoutSeconds is < 1 or > 86400)
                errors.Add(Error("stage.timeout", $"Stage '{stage.Key}' timeout must be between 1 and 86400 seconds.", stageKey: stage.Key));
            if (stage.ConcurrencyLimit is < 1)
                errors.Add(Error("stage.concurrency", $"Stage '{stage.Key}' concurrency must be positive.", stageKey: stage.Key));
            if (stage.RetryPolicy is null || stage.RetryPolicy.MaximumAttempts is < 1 or > 10 ||
                stage.RetryPolicy.InitialDelaySeconds < 1 ||
                stage.RetryPolicy.MaximumDelaySeconds < stage.RetryPolicy.InitialDelaySeconds)
                errors.Add(Error("stage.retry", $"Stage '{stage.Key}' retry policy is invalid.", stageKey: stage.Key));
            ValidateJson(stage.InputSchemaJson, "input", stage.Key, errors);
            ValidateJson(stage.OutputSchemaJson, "output", stage.Key, errors);
            if (stage.StageType == WorkOrchestrationStageTypes.TrustedPlatformAction &&
                string.IsNullOrWhiteSpace(stage.PlatformAction))
                errors.Add(Error("stage.platform_action", $"Stage '{stage.Key}' requires a platform action.", stageKey: stage.Key));
        }

        if (!keys.Contains(initialStageKey))
            errors.Add(Error("policy.initial_stage", "The initial stage does not exist."));
        if (!stages.Any(x => x.StageType == WorkOrchestrationStageTypes.Terminal))
            errors.Add(Error("policy.terminal", "At least one terminal stage is required."));

        var transitionKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var transition in transitions)
        {
            var unique = $"{transition.FromStageKey}\n{transition.OutcomeCode}";
            if (!transitionKeys.Add(unique))
                errors.Add(Error("transition.duplicate", $"Stage '{transition.FromStageKey}' has duplicate outcome '{transition.OutcomeCode}'.", stageKey: transition.FromStageKey));
            if (transition.OutcomeCode is null || !TokenRegex().IsMatch(transition.OutcomeCode))
                errors.Add(Error("transition.outcome", $"Outcome '{transition.OutcomeCode}' is invalid.", stageKey: transition.FromStageKey));
            if (!keys.Contains(transition.FromStageKey) || !keys.Contains(transition.ToStageKey))
                errors.Add(Error("transition.stage", "A transition references an unknown stage.", stageKey: transition.FromStageKey));
            if (transition.MaximumTraversals is < 1 or > 10)
                errors.Add(Error("transition.traversal", "Maximum traversals must be between 1 and 10.", stageKey: transition.FromStageKey));
        }

        if (errors.Count > 0) return errors;
        var exits = transitions.ToLookup(x => x.FromStageKey, x => x.OutcomeCode, StringComparer.Ordinal);
        foreach (var stage in stages)
        {
            if (stage.StageType == WorkOrchestrationStageTypes.TrustedPlatformAction &&
                TrustedActionCatalog.Validate(stage, exits[stage.Key]) is { } actionError)
                errors.Add(actionError);
            if (PlatformStageOutcomes.For(stage.StageType) is not { } required) continue;
            foreach (var missing in required.Except(exits[stage.Key], StringComparer.Ordinal))
                errors.Add(Error("transition.missing_outcome",
                    $"Stage '{stage.Key}' needs a transition for '{missing}'.", stageKey: stage.Key));
            foreach (var unexpected in exits[stage.Key].Except(required, StringComparer.Ordinal))
                errors.Add(Error(required.Count == 0 ? "transition.terminal" : "transition.unsupported_outcome",
                    $"Stage '{stage.Key}' cannot emit '{unexpected}'.", stageKey: stage.Key));
        }

        var reachable = Reachable([initialStageKey],
            transitions.ToLookup(x => x.FromStageKey, x => x.ToStageKey, StringComparer.Ordinal));
        var canFinish = Reachable(stages.Where(x => x.StageType == WorkOrchestrationStageTypes.Terminal).Select(x => x.Key),
            transitions.ToLookup(x => x.ToStageKey, x => x.FromStageKey, StringComparer.Ordinal));
        foreach (var stage in stages)
        {
            if (!reachable.Contains(stage.Key))
                errors.Add(Error("stage.unreachable", $"Stage '{stage.Key}' is unreachable.", stageKey: stage.Key));
            if (!canFinish.Contains(stage.Key))
                errors.Add(Error("stage.no_terminal", $"Stage '{stage.Key}' cannot reach a terminal stage.", stageKey: stage.Key));
        }
        if (FindUnboundedCycle(keys, transitions) is { } cycle)
            errors.Add(Error("transition.unbounded_cycle",
                $"Limit traversals on at least one transition in this cycle: {string.Join(" -> ", cycle)}.",
                stageKey: cycle[0]));
        return errors;
    }

    private static HashSet<string> Reachable(IEnumerable<string> starts, ILookup<string, string> adjacency)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>(starts);
        while (stack.TryPop(out var current))
        {
            if (!seen.Add(current)) continue;
            foreach (var item in adjacency[current]) stack.Push(item);
        }
        return seen;
    }

    private static string[]? FindUnboundedCycle(IEnumerable<string> stages,
        IReadOnlyList<WorkOrchestrationTransitionDefinition> transitions)
    {
        // A cycle can bypass the budget exactly when it survives removal of every
        // bounded edge. Search every component, including those entered via a bounded edge.
        var outgoing = transitions.Where(t => !t.MaximumTraversals.HasValue)
            .ToLookup(t => t.FromStageKey, t => t.ToStageKey, StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var active = new Dictionary<string, int>(StringComparer.Ordinal);
        var path = new List<string>();
        var stack = new Stack<(string Key, bool Leaving)>();
        foreach (var root in stages)
        {
            stack.Push((root, false));
            while (stack.TryPop(out var frame))
            {
                if (frame.Leaving)
                {
                    active.Remove(frame.Key);
                    path.RemoveAt(path.Count - 1);
                    continue;
                }
                if (active.TryGetValue(frame.Key, out var start))
                    return [.. path.Skip(start), frame.Key];
                if (!visited.Add(frame.Key)) continue;
                active.Add(frame.Key, path.Count);
                path.Add(frame.Key);
                stack.Push((frame.Key, true));
                foreach (var next in outgoing[frame.Key]) stack.Push((next, false));
            }
        }
        return null;
    }

    private static void ValidateJson(
        string value, string label, string stageKey,
        ICollection<WorkOrchestrationValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add(Error("stage.schema", $"Stage '{stageKey}' requires a {label} schema.", stageKey: stageKey));
            return;
        }
        if (WorkSchema.CheckDefinition(value, label) is { } error)
            errors.Add(Error("stage.schema", $"Stage '{stageKey}' {error}", stageKey: stageKey));
    }

    private static WorkOrchestrationValidationError Error(
        string code, string message, Guid? itemId = null, string? stageKey = null) =>
        new(code, message, itemId, stageKey);

    [GeneratedRegex("^[a-z][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();
}
