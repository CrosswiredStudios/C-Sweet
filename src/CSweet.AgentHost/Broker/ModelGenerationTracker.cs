using CSweet.Contracts.Core;
using CSweet.Domain.Setup;
using Microsoft.Extensions.AI;

namespace CSweet.AgentHost.Broker;

// One tracker per provider response. Counts content once, regardless of chunk boundaries,
// and never stores output text or modifies official inference accounting.
internal sealed class ModelGenerationTracker(AgentRunLog run)
{
    private int attempt;
    private DateTimeOffset? firstTextAt;
    private long characters;
    private (DateTimeOffset At, long Tokens)? baseline;
    private long reportedTokens;
    private bool stopped;

    public void Observe(ChatResponseUpdate update, DateTimeOffset now,
        (int Attempt, long? OutputTokens)? generation = null)
    {
        if (generation is { } frame && frame.Attempt != attempt)
        {
            // A corrective request starts a new counter, even after a finish marker.
            attempt = frame.Attempt;
            firstTextAt = null;
            characters = reportedTokens = 0;
            baseline = null;
            stopped = false;
            run.GenerationStartedAt = run.GenerationObservedAt = null;
            run.GenerationOutputTokens = null;
            run.GenerationIsEstimated = null;
        }
        if (stopped) return;
        if (update.FinishReason is not null || update.Contents.Any(x => x is FunctionCallContent or FunctionResultContent))
        {
            stopped = true;
            run.GenerationObservedAt = null;
            run.GenerationOutputTokens = null;
            run.GenerationIsEstimated = null;
            return;
        }

        long added = 0;
        foreach (var content in update.Contents)
            added += content switch
            {
                TextContent text => text.Text?.Length ?? 0,
                TextReasoningContent reasoning when reasoning.ProtectedData is null => reasoning.Text?.Length ?? 0,
                _ => 0
            };
        if (added > 0)
        {
            firstTextAt ??= now;
            characters += added;
        }
        // Unwrapped clients expose usage directly. For managed responses, even a
        // missing count is authoritative: never use the combined final receipt.
        var count = generation.HasValue ? generation.Value.OutputTokens
            : update.Contents.OfType<UsageContent>().LastOrDefault()?.Details.OutputTokenCount;
        if (count is { } tokens && tokens > reportedTokens)
        {
            reportedTokens = tokens;
            // The first frame may already contain a large batch. Time only the
            // tokens produced between observations, excluding that first batch.
            baseline ??= (now, tokens);
            if (now - baseline.Value.At >= CurrentActivityGeneration.MinimumInterval)
            {
                run.GenerationStartedAt = baseline.Value.At;
                run.GenerationObservedAt = now;
                run.GenerationOutputTokens = tokens - baseline.Value.Tokens;
                run.GenerationIsEstimated = false;
                return;
            }
        }

        // Keep a fresh measurement across interleaved text and duplicate usage.
        // Neither can extend the lifetime of an engine count.
        if (added == 0 || (run.GenerationIsEstimated == false &&
            now - run.GenerationObservedAt < CurrentActivityGeneration.MaximumAge)) return;
        run.GenerationStartedAt = firstTextAt;
        run.GenerationObservedAt = now;
        run.GenerationOutputTokens = characters / 4d;
        run.GenerationIsEstimated = true;
    }
}
