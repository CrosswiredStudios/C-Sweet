using System.Text.Json.Nodes;
using CSweet.Contracts.Llm;
using CSweet.Domain.Setup;
using Microsoft.Extensions.AI;

namespace CSweet.Infrastructure.Llm;

public sealed record ReasoningRoute(LlmProviderType Type, string Model, ProviderReasoningSettings Settings,
    AgentEffortDefaults? Defaults)
{
    public ReasoningSelection Resolve(ReasoningEffort? requested) =>
        ReasoningCapabilityResolver.Resolve(Type, Model, Settings, Defaults,
            requested == ReasoningEffort.ExtraHigh ? "xhigh" : requested?.ToString().ToLowerInvariant());

    internal static void Apply(JsonObject body, ReasoningSelection? selection)
    {
        if (selection?.Capability is not { } capability) return;
        body.Remove("reasoning_effort");
        if (body["reasoning"] is JsonObject reasoning)
        {
            reasoning.Remove("effort");
            if (reasoning.Count == 0) body.Remove("reasoning");
        }
        if (selection.Effort is not { } level) return;
        switch (capability.Format)
        {
            case ReasoningCapabilityResolver.Flat:
                body["reasoning_effort"] = level;
                break;
            case ReasoningCapabilityResolver.Nested:
                (body["reasoning"] ??= new JsonObject())["effort"] = level;
                break;
            case ReasoningCapabilityResolver.Thinking:
                (body["thinking"] ??= new JsonObject())["type"] = level == "none" ? "disabled" : "enabled";
                if (level is not ("none" or "on")) body["reasoning_effort"] = level;
                break;
            case ReasoningCapabilityResolver.Template:
                (body["chat_template_kwargs"] ??= new JsonObject())["enable_thinking"] = level == "on";
                break;
        }
    }
}
