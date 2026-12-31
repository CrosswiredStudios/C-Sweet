using System.Text.Json;

namespace CSweet.AgentHost.Broker;

/// <summary>Compose the provider-independent instructions before employee identity is applied.</summary>
internal static class AgentRequestInstructions
{
    internal static string Compose(string? instructions, IEnumerable<string?> systemMessages, JsonElement? responseSchema,
        string? caseInstructions, string? languageInstructions)
    {
        var output = responseSchema is { } schema
            ? $"For the final answer, return only JSON that conforms to this schema:\n{schema.GetRawText()}"
            : null;
        return string.Join("\n\n", new[] { instructions }.Concat(systemMessages).Concat(new[] {
            output, caseInstructions, CSweet.Application.WorkManagement.ForecastDrivenPlanning.Instructions,
            McpToolCatalog.DecisionWritingInstructions, languageInstructions
        }).Where(value => !string.IsNullOrWhiteSpace(value)));
    }
}
