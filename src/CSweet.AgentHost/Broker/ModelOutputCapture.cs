using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using CSweet.Contracts.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Setup;

namespace CSweet.AgentHost.Broker;

internal sealed class ModelOutputCapture(string input)
{
    private readonly List<(string Kind, StringBuilder Body)> parts = [];
    public ModelStreamRegistry.Stream? Live { get; set; }
    public string? FinishReason { get; set; }
    public string Input => input;

    private string tail = "";

    internal static string SanitizeInput(string body)
    {
        var json = JsonNode.Parse(body)!;
        var messages = json["request"]?["messages"] as JsonArray;
        if (messages != null)
            foreach (var message in messages)
                if (message?["contents"] is JsonArray items)
                    foreach (var item in items.OfType<JsonObject>().Where(i => i["protectedData"] != null).ToArray())
                        items.Remove(item);
        return AuditPayloadSanitizer.RedactJson(json.ToJsonString())!;
    }

    // Keep raw context across provider boundaries so splitting "password=" or its
    // value across tokens cannot bypass redaction. Only the sanitized suffix is sent.
    private string LiveText(string delta)
    {
        var before = AuditPayloadSanitizer.RedactText(tail);
        var combined = tail + delta;
        var after = AuditPayloadSanitizer.RedactText(combined);
        if (combined.Length > 512)
        {
            var suffix = after[^Math.Min(after.Length, 256)..];
            // Preserve a credential still in progress even for very long values.
            tail = suffix.EndsWith("[REDACTED]", StringComparison.Ordinal) ? "secret=x" :
                System.Text.RegularExpressions.Regex.Replace(combined, @"\s+", " ");
            if (tail.Length > 512) tail = tail[^512..];
        }
        else tail = combined;
        return after.StartsWith(before, StringComparison.Ordinal) ? after[before.Length..] : "";
    }

    public void Observe(ChatResponseUpdate update)
    {
        foreach (var content in update.Contents)
        {
            if (content is not (TextContent or TextReasoningContent or FunctionCallContent or FunctionResultContent)) continue;
            var part = PlatformLlmCapabilityHandler.ToPlatformContent(content);
            if (part.Kind == "reasoning" && part.ProtectedData != null) continue;
            var plain = part.Kind is "reasoning" or "text";
            var value = plain ? part.Text : AuditPayloadSanitizer.RedactJson(JsonSerializer.Serialize(
                new { part.CallId, part.Name, part.Arguments, part.Result }));
            if (string.IsNullOrEmpty(value)) continue;
            if (!plain || parts.Count == 0 || parts[^1].Kind != part.Kind)
            {
                tail = "";
                parts.Add((part.Kind, new()));
            }
            var current = parts[^1].Body;
            current.Append(value);
            if (Live != null)
            {
                var safe = plain ? LiveText(value) : value;
                if (safe.Length > 0) Live.Append(new(part.Kind, safe));
            }
        }
    }

    public ModelRunEvidenceResponse Build(AgentRunLog run) => new(run.Id, run.Status, run.Model, run.ProviderProfileId,
        run.StartedAt, run.CompletedAt, run.DurationMs, run.ReportedInputTokens, run.ReportedOutputTokens,
        FinishReason, run.FailureMessage is { } error ? AuditPayloadSanitizer.RedactText(error) : null, input,
        parts.Select(p => new ModelPart(p.Kind, AuditPayloadSanitizer.RedactText(p.Body.ToString()))).ToArray(),
        run.Status != "Completed", run.UsageAdditionalCountsJson);
}
