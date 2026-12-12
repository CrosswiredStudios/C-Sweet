using System.Text.Json;
using CSweet.Domain.Setup;

namespace CSweet.Contracts.Llm;

public sealed record ProviderReasoningSettings(string? DefaultEffort = null, ModelReasoningSettings[]? Models = null)
{
    public ModelReasoningSettings? For(string model) => Models?.FirstOrDefault(x => x.Model == model);
    // Persist only recognized engine hints. Inference must work without a catalog round trip.
    public ProviderReasoningSettings WithCatalog(LlmProviderType type, IEnumerable<ModelDescriptor> catalog)
    {
        var models = (Models ?? []).ToDictionary(x => x.Model, StringComparer.Ordinal);
        foreach (var descriptor in catalog)
        {
            var engine = ReasoningCapabilityResolver.EngineMapping(type, descriptor.Id, descriptor.OwnedBy) == null
                ? null : descriptor.OwnedBy;
            if (engine == null && !models.ContainsKey(descriptor.Id)) continue;
            var entry = models.GetValueOrDefault(descriptor.Id) ?? new(descriptor.Id, null, null);
            models[entry.Model] = entry with { Engine = engine };
        }
        return this with { Models = models.Values.Where(x => x.Mapping != null || x.DefaultEffort != null || x.Engine != null).ToArray() };
    }

    public static ProviderReasoningSettings Read(LlmProviderProfile profile) =>
        profile.ReasoningSettingsJson is { } json ? JsonSerializer.Deserialize<ProviderReasoningSettings>(json) ?? new() : new();
}

public sealed record ModelReasoningSettings(string Model, string? DefaultEffort, ReasoningCapability? Mapping, string? Engine = null);
public sealed record ReasoningCapability(string Format, string[] Levels);
public sealed record InspectReasoningRequest(PreviewModelCatalogRequest Connection, string Model, Guid? ProfileId);
public sealed record AgentEffortDefaults(string? Instance = null, string? Agent = null);
public sealed record ReasoningSelection(string? Effort, string Source, string? Warning, ReasoningCapability? Capability);

public static class ReasoningCapabilityResolver
{
    public const string Key = "llmReasoningEffort";
    public const string Flat = "reasoning_effort", Nested = "reasoning.effort", Thinking = "thinking.type",
        Template = "chat_template_kwargs.enable_thinking", Disabled = "disabled";
    public static readonly string[] Formats = [Flat, Nested, Thinking, Template, Disabled];
    public static readonly string[] Levels = ["none", "on", "minimal", "low", "medium", "high", "xhigh", "max"];
    private static readonly string[] Standard = ["low", "medium", "high"];

    public static string? Read(IReadOnlyDictionary<string, JsonElement>? settings) =>
        settings != null && settings.TryGetValue(Key, out var value) && value.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;

    public static string Label(string? value) => value switch
    {
        null or "" => "Automatic", "none" => "Off", "xhigh" => "Extra high",
        _ => char.ToUpperInvariant(value[0]) + value[1..]
    };

    public static string[] Allowed(string format) => format switch
    {
        Template => ["none", "on"],
        Thinking => ["none", "on", "low", "high", "max"],
        Flat => Levels,
        Nested => ["none", "minimal", "low", "medium", "high", "xhigh", "max"],
        _ => []
    };

    public static ReasoningCapability? EngineMapping(LlmProviderType type, string model, string? engine) =>
        type is LlmProviderType.Custom or LlmProviderType.OpenAiCompatible &&
        string.Equals(engine, "basalt", StringComparison.OrdinalIgnoreCase) &&
        model.Split('/')[^1].Equals("qwen4-35b-a3b", StringComparison.OrdinalIgnoreCase)
            ? new(Flat, ["none", "low", "high", "xhigh"]) : null;

    public static ReasoningCapability? Capability(LlmProviderType type, string model, ProviderReasoningSettings? settings = null,
        string? engine = null)
    {
        var entry = settings?.For(model);
        if (entry?.Mapping is { } mapping) return mapping;
        if (EngineMapping(type, model, engine ?? entry?.Engine) is { } detected) return detected;
        var id = model.Trim().ToLowerInvariant();
        // Only match documented combinations. The same weights may expose different controls on another engine.
        if (type == LlmProviderType.OpenRouter)
        {
            var split = id.Split('/', 2);
            if (split.Length != 2) return null;
            var upstream = split[0] switch
            {
                "openai" => LlmProviderType.OpenAi, "google" => LlmProviderType.GoogleGemini,
                "deepseek" => LlmProviderType.DeepSeek, _ => (LlmProviderType?)null
            };
            if (upstream is null || Capability(upstream.Value, split[1]) is not { } known) return null;
            return new(Nested, known.Levels.Where(x => x is not ("max" or "on")).ToArray());
        }
        if (type == LlmProviderType.OpenAi)
        {
            var name = id.Length > 11 && DateOnly.TryParseExact(id[^10..], "yyyy-MM-dd", out _) && id[^11] == '-'
                ? id[..^11] : id;
            return name switch
            {
                "o1" or "o3" or "o3-mini" or "o4-mini" => new(Flat, Standard),
                "gpt-5" or "gpt-5-mini" or "gpt-5-nano" => new(Flat, ["minimal", .. Standard]),
                "gpt-5.1" => new(Flat, ["none", .. Standard]),
                "gpt-5.2" or "gpt-5.4" or "gpt-5.4-mini" or "gpt-5.4-nano" or "gpt-5.5" =>
                    new(Flat, ["none", .. Standard, "xhigh"]),
                "gpt-5.2-pro" or "gpt-5.4-pro" or "gpt-5.5-pro" => new(Flat, ["medium", "high", "xhigh"]),
                _ => null
            };
        }
        if (type == LlmProviderType.DeepSeek && id is "deepseek-v4-pro" or "deepseek-v4-flash")
            return new(Thinking, ["none", "low", "high", "max"]);
        if (type == LlmProviderType.GoogleGemini)
            return id switch
            {
                "gemini-2.5-flash" or "gemini-2.5-flash-lite" => new(Flat, ["none", .. Standard]),
                "gemini-2.5-pro" => new(Flat, Standard),
                "gemini-3-flash-preview" or "gemini-3.1-flash-lite" => new(Flat, ["minimal", .. Standard]),
                "gemini-3-pro-preview" => new(Flat, ["low", "high"]),
                _ => null
            };
        if (type == LlmProviderType.Groq && id == "qwen/qwen3.8-27b")
            return new(Flat, ["none", .. Standard]);
        if (type == LlmProviderType.Groq && id == "qwen/qwen3-32b")
            return new(Flat, ["none"]);
        if (type is LlmProviderType.Groq or LlmProviderType.TogetherAi or LlmProviderType.Ollama or
            LlmProviderType.Vllm or LlmProviderType.LmStudio or LlmProviderType.UnslothStudio)
        {
            var local = id.Split('/')[^1];
            if (local is "gpt-oss" or "gpt-oss-20b" or "gpt-oss-120b" or "gpt-oss:20b" or "gpt-oss:120b" or "gpt-oss:latest")
                return new(Flat, Standard);
            if (type == LlmProviderType.Vllm)
            {
                if (local == "qwen3.8-27b") return new(Flat, ["none", "low", "medium", "xhigh"]);
                if (local is "qwen3-8b" or "qwen3-14b" or "qwen3-32b" or "qwen3-30b-a3b" or
                    "qwen3.5-27b" or "qwen3.5-35b-a3b" or "qwen3.6-27b" or "qwen3.6-35b-a3b")
                    return new(Template, ["none", "on"]);
            }
        }
        return null;
    }

    public static string? Validate(LlmProviderType type, ProviderReasoningSettings? settings)
    {
        if (settings?.DefaultEffort is { } level && !Levels.Contains(level)) return "Unknown provider effort.";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in settings?.Models ?? [])
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Model) || !seen.Add(entry.Model))
                return "Choose a unique model for each reasoning mapping.";
            if (entry.Mapping is { } mapping && (!Formats.Contains(mapping.Format) || mapping.Levels == null ||
                (mapping.Format == Disabled) != (mapping.Levels.Length == 0) ||
                mapping.Levels.Distinct().Count() != mapping.Levels.Length ||
                mapping.Levels.Except(Allowed(mapping.Format)).Any()))
                return $"Invalid reasoning mapping for {entry.Model}.";
        }
        foreach (var entry in settings?.Models ?? [])
            if (entry.DefaultEffort is { } effort && Capability(type, entry.Model, settings)?.Levels.Contains(effort) != true)
                return $"Unsupported reasoning effort for {entry.Model}.";
        return null;
    }

    public static ReasoningSelection Resolve(LlmProviderType type, string model, ProviderReasoningSettings? settings,
        AgentEffortDefaults? defaults = null, string? requested = null)
    {
        var capability = Capability(type, model, settings);
        if (capability == null && requested != null) return new(requested, "SDK", null, null);
        var warnings = new List<string>();
        string? Warning() => warnings.Count == 0 ? null : string.Join(" ", warnings);
        foreach (var (level, source) in new[] { (requested, "SDK"), (defaults?.Instance, "Instance"),
            (defaults?.Agent, "Agent"), (settings?.For(model)?.DefaultEffort, "Model"), (settings?.DefaultEffort, "Provider") })
        {
            if (string.IsNullOrEmpty(level)) continue;
            if (capability?.Levels.Contains(level) == true) return new(level, source, Warning(), capability);
            warnings.Add($"{source} effort {Label(level)} is unavailable for {model}.");
        }
        return new(null, "Engine", Warning(), capability);
    }
}
