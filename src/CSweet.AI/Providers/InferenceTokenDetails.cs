using CSweet.Domain.Setup;
using Microsoft.Extensions.AI;

namespace CSweet.AI.Providers;

public static class InferenceTokenDetails
{
    public static void Capture(AgentRunLog call, UsageDetails? usage)
    {
        if (usage is null) return;
        var cached = usage.CachedInputTokenCount ?? Additional(usage, "prompt_cache_hit_tokens", "InputCachedTokens", "CachedInputTokenCount", "cached_tokens");
        var reasoning = usage.ReasoningTokenCount ?? Additional(usage, "reasoning_tokens", "OutputReasoningTokens");
        if (cached is >= 0 and <= int.MaxValue) call.TokenCachedInputCount = (int)cached.Value;
        if (reasoning is >= 0 and <= int.MaxValue) call.TokenReasoningCount = (int)reasoning.Value;
    }

    private static long? Additional(UsageDetails usage, params string[] names)
    {
        if (usage.AdditionalCounts is not null)
            foreach (var name in names)
                if (usage.AdditionalCounts.TryGetValue(name, out var count)) return count;
        return null;
    }
}
