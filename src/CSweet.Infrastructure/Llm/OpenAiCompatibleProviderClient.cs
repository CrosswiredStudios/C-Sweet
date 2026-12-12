using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CSweet.Contracts.Llm;
using CSweet.Domain.Setup;

namespace CSweet.Infrastructure.Llm;

public sealed class OpenAiCompatibleProviderClient
{
    private const int ChatCapabilityMaxTokens = 256;
    private const int StreamingCapabilityMaxTokens = 128;
    private const int ToolCapabilityMaxTokens = 128;
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _httpClient;
    private readonly Microsoft.Extensions.Configuration.IConfiguration? configuration;

    public OpenAiCompatibleProviderClient(HttpClient httpClient, Microsoft.Extensions.Configuration.IConfiguration? configuration = null)
    {
        _httpClient = httpClient;
        this.configuration = configuration;
    }

    public async Task<(string BaseUrl, IReadOnlyList<ModelDescriptor> Models)> DiscoverApiBaseAsync(
        LlmProviderProfile profile, string apiKey, CancellationToken cancellationToken)
    {
        var address = new Uri(profile.BaseUrl);
        if (profile.ProviderType is LlmProviderType.Custom or LlmProviderType.OpenAiCompatible &&
            address.AbsolutePath == "/" && address.Query.Length == 0 && address.Fragment.Length == 0)
        {
            // Some servers alias GET /models at the root but serve completions only under /v1.
            var versioned = new Uri(address, "v1").AbsoluteUri;
            try
            {
                var models = await ListModelsAsync(profile, versioned, apiKey, cancellationToken);
                if (models.Count > 0) return (versioned, models);
            }
            catch (Exception ex) when (ex is LlmProviderHttpException or JsonException)
            {
                // A root-only gateway can return an error page for the versioned path.
            }
        }

        return (profile.BaseUrl, await ListModelsAsync(profile, apiKey, cancellationToken));
    }

    public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(
        LlmProviderProfile profile,
        string apiKey,
        CancellationToken cancellationToken) => ListModelsAsync(profile, profile.BaseUrl, apiKey, cancellationToken);

    private async Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(
        LlmProviderProfile profile, string baseUrl,
        string apiKey,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(baseUrl, apiKey, HttpMethod.Get, "models");
        using var response = await _httpClient.SendAsync(request, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }

        await EnsureSuccessAsync(response, cancellationToken);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var settings = ProviderReasoningSettings.Read(profile);
        var models = new List<ModelDescriptor>();
        foreach (var item in data.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var idProperty))
            {
                continue;
            }

            var id = idProperty.GetString();
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            string? ownedBy = null;
            if (item.TryGetProperty("owned_by", out var ownedByProperty))
            {
                ownedBy = ownedByProperty.GetString();
            }

            models.Add(new ModelDescriptor(id, ownedBy)
            {
                Reasoning = ReasoningCapabilityResolver.Capability(profile.ProviderType, id, settings, ownedBy)
            });
        }

        return models;
    }

    // Native model metadata is opt-in. Never fan out requests to every model in a catalog.
    public async Task<ReasoningCapability?> InspectReasoningAsync(LlmProviderProfile profile, string model,
        string apiKey, CancellationToken token)
    {
        if (profile.ProviderType is not (LlmProviderType.Ollama or LlmProviderType.LmStudio)) return null;
        var ollama = profile.ProviderType == LlmProviderType.Ollama;
        var root = profile.BaseUrl.TrimEnd('/');
        if (root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) root = root[..^3];
        using var request = CreateRequest(root, apiKey, ollama ? HttpMethod.Post : HttpMethod.Get,
            ollama ? "api/show" : "api/v1/models");
        if (ollama) request.Content = JsonContent.Create(new { model });
        using var response = await _httpClient.SendAsync(request, token);
        if (!response.IsSuccessStatusCode) return null;
        using var metadata = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return FromMetadata(metadata.RootElement, model, ollama);
    }

    internal static ReasoningCapability? FromMetadata(JsonElement data, string model, bool ollama)
    {
        if (data.ValueKind != JsonValueKind.Object) return null;
        if (!ollama)
        {
            if (!data.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) return null;
            data = models.EnumerateArray().FirstOrDefault(m => m.ValueKind == JsonValueKind.Object &&
                m.TryGetProperty("key", out var key) && key.ToString() == model);
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("capabilities", out data) ||
                data.ValueKind != JsonValueKind.Object) return null;
        }
        if (!data.TryGetProperty(ollama ? "thinking" : "reasoning", out var config) ||
            config.ValueKind != JsonValueKind.Object ||
            !config.TryGetProperty(ollama ? "values" : "allowed_options", out var values) ||
            values.ValueKind != JsonValueKind.Array) return null;
        var levels = values.EnumerateArray().Select(x => x.ToString().ToLowerInvariant() switch
        {
            "false" or "off" => "none", "true" => "on", var name => name
        }).Where(ReasoningCapabilityResolver.Levels.Contains).Distinct().ToArray();
        return levels.Length == 0 ? null : new(ReasoningCapabilityResolver.Flat, levels);
    }

    public async Task<string> CompleteChatAsync(
        LlmProviderProfile profile,
        string apiKey,
        string prompt,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            model = profile.DefaultChatModel,
            messages = new[] { new { role = "user", content = prompt } },
            temperature = 0,
            max_tokens = ChatCapabilityMaxTokens,
            stream = false
        };

        using var request = CreateJsonRequest(profile, apiKey, "chat/completions", body);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        using var document = JsonDocument.Parse(content);
        return ExtractMessageContent(document.RootElement);
    }

    public async Task<bool> CompleteStreamingChatAsync(
        LlmProviderProfile profile,
        string apiKey,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            model = profile.DefaultChatModel,
            messages = new[] { new { role = "user", content = "Return the word READY and nothing else." } },
            temperature = 0,
            max_tokens = StreamingCapabilityMaxTokens,
            stream = true
        };

        using var request = CreateJsonRequest(profile, apiKey, "chat/completions", body);
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        return !string.IsNullOrWhiteSpace(content);
    }

    public async Task<bool> RequestToolCallAsync(
        LlmProviderProfile profile,
        string apiKey,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            model = profile.DefaultChatModel,
            messages = new[] { new { role = "user", content = "Use the provided tool to get the current time." } },
            max_tokens = ToolCapabilityMaxTokens,
            tools = new[]
            {
                new
                {
                    type = "function",
                    function = new
                    {
                        name = "get_current_time",
                        description = "Gets the current time.",
                        parameters = new
                        {
                            type = "object",
                            properties = new { },
                            required = Array.Empty<string>()
                        }
                    }
                }
            },
            tool_choice = "auto"
        };

        using var request = CreateJsonRequest(profile, apiKey, "chat/completions", body);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        using var document = JsonDocument.Parse(content);

        if (!TryGetFirstChoiceMessage(document.RootElement, out var message) ||
            !message.TryGetProperty("tool_calls", out var toolCalls) ||
            toolCalls.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        return toolCalls.EnumerateArray().Any(toolCall =>
            toolCall.TryGetProperty("function", out var function) &&
            function.TryGetProperty("name", out var name) &&
            string.Equals(name.GetString(), "get_current_time", StringComparison.Ordinal));
    }

    internal bool CanRunUnscopedProbe(LlmProviderProfile profile) => InferenceChargeRoute.IsOwned(configuration, profile);

    private HttpRequestMessage CreateJsonRequest(
        LlmProviderProfile profile,
        string apiKey,
        string relativePath,
        object body)
    {
        if (!CanRunUnscopedProbe(profile)) throw new InferenceBudgetException("Paid generation tests need a funded business.");
        var request = CreateRequest(profile.BaseUrl, apiKey, HttpMethod.Post, relativePath);
        var payload = JsonSerializer.SerializeToNode(body, SerializerOptions)!.AsObject();
        ReasoningRoute.Apply(payload, new ReasoningRoute(profile.ProviderType, profile.DefaultChatModel,
            ProviderReasoningSettings.Read(profile), null).Resolve(null));
        request.Content = JsonContent.Create(payload, options: SerializerOptions);
        return request;
    }

    private static HttpRequestMessage CreateRequest(
        string baseUrl,
        string apiKey,
        HttpMethod method,
        string relativePath)
    {
        var baseUri = new Uri(baseUrl.TrimEnd('/') + "/");
        var request = new HttpRequestMessage(method, new Uri(baseUri, relativePath));

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        return request;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var code = (int)response.StatusCode;
        var reason = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Auth failure.",
            HttpStatusCode.NotFound => "Model or provider endpoint was not found.",
            HttpStatusCode.RequestTimeout => "Provider request timed out.",
            _ => $"Provider returned HTTP {code}."
        };

        await response.Content.LoadIntoBufferAsync(cancellationToken);
        throw new LlmProviderHttpException(code, reason);
    }

    private static string ExtractMessageContent(JsonElement root)
    {
        return TryGetFirstChoiceMessage(root, out var message) &&
            message.TryGetProperty("content", out var content)
            ? content.GetString() ?? string.Empty
            : string.Empty;
    }

    private static bool TryGetFirstChoiceMessage(JsonElement root, out JsonElement message)
    {
        message = default;

        if (!root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
        {
            return false;
        }

        var firstChoice = choices[0];
        if (!firstChoice.TryGetProperty("message", out message))
        {
            return false;
        }

        return true;
    }
}

public sealed class LlmProviderHttpException : Exception
{
    public LlmProviderHttpException(int statusCode, string safeMessage)
        : base(safeMessage)
    {
        StatusCode = statusCode;
    }

    public int StatusCode { get; }
}
