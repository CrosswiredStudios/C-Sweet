using System.Text.Json;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Llm;

public sealed class DeepSeekAgentPricing(HttpClient http)
{
    internal async Task<InferenceChargeRoute?> QuoteAsync(CSweetDbContext db, LlmProviderProfile profile, string model, CancellationToken ct)
    {
        if (!DeepSeekTestTariff.Direct(profile) || string.IsNullOrWhiteSpace(profile.ApiKeySecretName)) return null;
        var now = DateTimeOffset.UtcNow;
        var checkedAt = await db.ModelPriceRefreshes.Where(x => x.Provider == "deepseek").Select(x => (DateTimeOffset?)x.CheckedAt).SingleOrDefaultAsync(ct);
        if (checkedAt == null || checkedAt > now || checkedAt <= now.AddDays(-1)) return null;
        var price = await db.ModelPrices.AsNoTracking().Where(x => x.Provider == "deepseek" && x.Model == model && x.ObservedAt <= now)
            .OrderByDescending(x => x.ObservedAt).FirstOrDefaultAsync(ct);
        if (price?.TariffJson == null) return null;
        try
        {
            using var response = await http.GetAsync(DeepSeekTestTariff.PricingUrl, ct);
            if (!response.IsSuccessStatusCode) return null;
            var maximum = DeepSeekTestTariff.Maximum(model, price.TariffJson, await response.Content.ReadAsStringAsync(ct), agentRequest: true);
            return new(maximum, price.Id, checkedAt.Value.AddDays(1)) { AgentTextOnly = true };
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or OverflowException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    // Inspect the final serialized request. Only text and caller-executed functions have this tariff.
    internal static bool Covers(JsonElement body)
    {
        if (!Only(body, "model", "messages", "stream", "stream_options", "max_tokens", "max_completion_tokens", "n", "temperature",
            "top_p", "frequency_penalty", "presence_penalty", "stop", "seed", "logprobs", "top_logprobs", "tools", "tool_choice",
            "parallel_tool_calls", "response_format", "thinking", "reasoning_effort", "user")) return false;
        if (body.TryGetProperty("n", out var n) && (n.ValueKind != JsonValueKind.Number || !n.TryGetInt32(out var count) || count != 1)) return false;
        if (body.TryGetProperty("tools", out var tools) && !ArrayOf(tools, Function)) return false;
        if (body.TryGetProperty("tool_choice", out var choice) && !(choice.ValueKind == JsonValueKind.String &&
            choice.GetString() is "auto" or "none" or "required") && !Function(choice)) return false;
        if (body.TryGetProperty("response_format", out var format) &&
            !(Only(format, "type", "json_schema") && String(format, "type") is "text" or "json_object" or "json_schema")) return false;
        if (body.TryGetProperty("stream_options", out var stream) && !Only(stream, "include_usage", "include_obfuscation")) return false;
        if (body.TryGetProperty("thinking", out var thinking) && !(Only(thinking, "type") && String(thinking, "type") is "enabled" or "disabled")) return false;
        return body.TryGetProperty("messages", out var messages) && ArrayOf(messages, TextMessage) && messages.GetArrayLength() > 0;
    }

    private static bool TextMessage(JsonElement message)
    {
        if (!Only(message, "role", "content", "name", "tool_calls", "tool_call_id", "reasoning_content") ||
            String(message, "role") is not ("user" or "assistant" or "tool" or "system" or "developer")) return false;
        if (message.TryGetProperty("tool_calls", out var calls) && !ArrayOf(calls, Function)) return false;
        return !message.TryGetProperty("content", out var content) || content.ValueKind is JsonValueKind.Null or JsonValueKind.String ||
            ArrayOf(content, part => Only(part, "type", "text") && String(part, "type") == "text" && String(part, "text") != null);
    }

    private static bool Function(JsonElement tool) => Only(tool, "type", "id", "function") && String(tool, "type") == "function" &&
        tool.TryGetProperty("function", out var fn) && Only(fn, "name", "description", "parameters", "strict", "arguments") &&
        String(fn, "name") is { Length: > 0 } name && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
    private static bool ArrayOf(JsonElement value, Func<JsonElement, bool> valid) =>
        value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(valid);
    private static string? String(JsonElement value, string key) =>
        value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
    private static bool Only(JsonElement value, params string[] fields) => value.ValueKind == JsonValueKind.Object &&
        value.EnumerateObject().All(p => fields.Contains(p.Name, StringComparer.Ordinal)) &&
        value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == value.EnumerateObject().Count();
}
