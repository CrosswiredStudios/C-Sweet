using System.Net;
using CSweet.Contracts.Llm;
using CSweet.Domain.Setup;
using System.Text;
using System.Text.Json;
using CSweet.Infrastructure.Llm;
using Microsoft.Extensions.AI;
using OpenAI;
using System.ClientModel;
using System.ClientModel.Primitives;

namespace CSweet.UnitTests;

public sealed class ReasoningContentChatClientTests
{
    [Theory]
    [InlineData("reasoning_effort", "high", true)]
    [InlineData("reasoning_effort", "xhigh", false)]
    [InlineData("reasoning.effort", "medium", true)]
    [InlineData("thinking.type", "max", false)]
    [InlineData("thinking.type", "none", true)]
    [InlineData("chat_template_kwargs.enable_thinking", "none", false)]
    [InlineData("chat_template_kwargs.enable_thinking", "on", true)]
    [InlineData("disabled", null, false)]
    public async Task MappedEffortUsesOnlyEngineFields(string format, string? level, bool streaming)
    {
        var requests = new List<JsonElement>();
        using var transport = new HttpClient(new RecordingHandler(async request =>
        {
            requests.Add(JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync()));
            return Reply(streaming);
        }));
        var sdk = new OpenAI.Chat.ChatClient("model", new ApiKeyCredential("test"),
            new OpenAIClientOptions { Endpoint = new Uri("https://provider.invalid/v1/"), Transport = new HttpClientPipelineTransport(transport) });
        var mapping = new ReasoningCapability(format, level == null ? [] : [level]);
        var route = new ReasoningRoute(LlmProviderType.Custom, "model",
            new(null, [new("model", level, mapping)]), null);
        using var client = OpenAiCompatibleLlmProviderFactory.AdaptChatClient(sdk, route: route);
        var options = new ChatOptions { Reasoning = new() { Effort = ReasoningEffort.Low } };
        ChatMessage[] messages = [new(ChatRole.User, "Inspect the project")];
        if (streaming) await client.GetStreamingResponseAsync(messages, options).ToChatResponseAsync();
        else await client.GetResponseAsync(messages, options);
        var body = Assert.Single(requests);
        Assert.Equal(ReasoningEffort.Low, options.Reasoning.Effort);
        Assert.Equal(format == "reasoning_effort" || format == "thinking.type" && level != "none" ? level : null,
            body.TryGetProperty("reasoning_effort", out var effort) ? effort.GetString() : null);
        if (format == "thinking.type") Assert.Equal(level == "none" ? "disabled" : "enabled", body.GetProperty("thinking").GetProperty("type").GetString());
        if (format == "reasoning.effort") Assert.Equal(level, body.GetProperty("reasoning").GetProperty("effort").GetString());
        if (format == "chat_template_kwargs.enable_thinking")
            Assert.Equal(level == "on", body.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
    }

    [Fact]
    public void BasaltMappingSurvivesRestartAndRemainsScopedToTheEngine()
    {
        const string model = "qwen4-35b-a3b";
        var profile = new LlmProviderProfile { ProviderType = LlmProviderType.Custom };
        Assert.Null(ReasoningCapabilityResolver.Capability(profile.ProviderType, model));
        var detected = new ProviderReasoningSettings().WithCatalog(profile.ProviderType, [new(model, "basalt")]);
        profile.ReasoningSettingsJson = JsonSerializer.Serialize(detected);
        var settings = ProviderReasoningSettings.Read(profile);
        Assert.Equal(new[] { "none", "low", "high", "xhigh" },
            ReasoningCapabilityResolver.Capability(profile.ProviderType, model, settings)!.Levels);
        Assert.Null(ReasoningCapabilityResolver.Capability(profile.ProviderType, model,
            settings.WithCatalog(profile.ProviderType, [new(model, "another-server")])));
    }

    [Fact]
    public void MetadataIsScopedToTheSelectedLocalModel()
    {
        using var lm = JsonDocument.Parse("""{"models":[{"key":"other"},{"key":"alias","capabilities":{"reasoning":{"allowed_options":["off","on"]}}}]}""");
        Assert.Equal(new[] { "none", "on" }, OpenAiCompatibleProviderClient.FromMetadata(lm.RootElement, "alias", false)!.Levels);
        Assert.Null(OpenAiCompatibleProviderClient.FromMetadata(lm.RootElement, "unknown", false));
        using var ollama = JsonDocument.Parse("""{"thinking":{"values":[false,"low","high","unrecognized"]}}""");
        Assert.Equal(new[] { "none", "low", "high" }, OpenAiCompatibleProviderClient.FromMetadata(ollama.RootElement, "alias", true)!.Levels);
    }

    [Fact]
    public void ExplicitRequestsWinAndUnsupportedLevelsFallThroughWithoutSubstitution()
    {
        var settings = new ProviderReasoningSettings("medium", [new("gpt-oss:20b", "low", null)]);
        ReasoningSelection Resolve(string? instance, string? agent, string? request = null) =>
            ReasoningCapabilityResolver.Resolve(LlmProviderType.Ollama, "gpt-oss:20b", settings, new(instance, agent), request);
        Assert.Equal("SDK", Resolve("high", "medium", "low").Source);
        Assert.Equal("Instance", Resolve("high", "low").Source);
        var fallback = Resolve("xhigh", "low", "none");
        Assert.Equal("Agent", fallback.Source);
        Assert.Equal("low", fallback.Effort);
        Assert.Contains("Extra high", fallback.Warning!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Model", Resolve(null, null).Source);
        Assert.Equal("Provider", ReasoningCapabilityResolver.Resolve(LlmProviderType.Ollama, "gpt-oss:120b", settings).Source);
        Assert.Equal("Engine", ReasoningCapabilityResolver.Resolve(LlmProviderType.Custom, "alias", settings).Source);
        Assert.Equal("SDK", ReasoningCapabilityResolver.Resolve(LlmProviderType.Custom, "alias", settings, requested: "low").Source);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Compatible_wire_responses_recover_once_and_nonstreaming_servers_keep_the_agent_contract(bool streaming, bool supportsStreaming)
    {
        var requests = new List<JsonElement>();
        var wireStreaming = streaming && supportsStreaming;
        using var transport = new HttpClient(new RecordingHandler(async request =>
        {
            var body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync());
            requests.Add(body);
            Assert.Equal(wireStreaming, body.TryGetProperty("stream", out var flag) && flag.GetBoolean());
            if (requests.Count > 1) return Reply(wireStreaming);
            const string completion = """
                {"id":"bad","object":"chat.completion","created":1,"model":"model","choices":[{"index":0,"message":{"role":"assistant","content":null,"reasoning_content":"<tool_call|>inspect"},"finish_reason":"stop"}]}
                """;
            const string events = """
                data: {"id":"bad","object":"chat.completion.chunk","created":1,"model":"model","choices":[{"index":0,"delta":{"role":"assistant","reasoning_content":"<tool_"}}]}

                data: {"id":"bad","object":"chat.completion.chunk","created":1,"model":"model","choices":[{"index":0,"delta":{"reasoning_content":"call|>inspect"},"finish_reason":"stop"}]}

                data: [DONE]

                """;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(wireStreaming ? events : completion,
                Encoding.UTF8, wireStreaming ? "text/event-stream" : "application/json") };
        }));
        var sdkClient = new OpenAI.Chat.ChatClient("model", new ApiKeyCredential("test"),
            new OpenAIClientOptions { Endpoint = new Uri("https://provider.invalid/v1/"), Transport = new HttpClientPipelineTransport(transport) });
        using var client = OpenAiCompatibleLlmProviderFactory.AdaptChatClient(sdkClient, supportsStreaming);
        var options = new ChatOptions { Instructions = "Keep approved scope", Tools = [AIFunctionFactory.Create(() => "ok", "inspect")] };
        ChatMessage[] history = [new(ChatRole.User, "Inspect the project")];
        var response = streaming ? await client.GetStreamingResponseAsync(history, options).ToChatResponseAsync()
            : await client.GetResponseAsync(history, options);
        Assert.Equal(2, requests.Count);
        Assert.Equal("inspect", Assert.Single(response.Messages.SelectMany(x => x.Contents).OfType<FunctionCallContent>()).Name);
        Assert.Contains("structured tools", requests[1].GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString());
        Assert.Single(history);
        Assert.Equal("Keep approved scope", options.Instructions);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Provider_reasoning_survives_tool_and_final_answer_history(bool streaming)
    {
        var requests = new List<JsonElement>();
        using var transport = new HttpClient(new RecordingHandler(async request =>
        {
            requests.Add(JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync()));
            return Reply(streaming);
        }));
        var sdkClient = new OpenAI.Chat.ChatClient("deepseek-flash", new ApiKeyCredential("test"),
            new OpenAIClientOptions { Endpoint = new Uri("https://provider.invalid/v1/"),
                Transport = new HttpClientPipelineTransport(transport) });
        using var client = OpenAiCompatibleLlmProviderFactory.AdaptChatClient(sdkClient);
        var options = new ChatOptions { Instructions = "Keep the system instructions.",
            Tools = [AIFunctionFactory.Create(() => "ok", "inspect")] };
        List<ChatMessage> messages = [new(ChatRole.User, "Inspect the project.")];

        var response = streaming
            ? await client.GetStreamingResponseAsync(messages, options).ToChatResponseAsync()
            : await client.GetResponseAsync(messages, options);
        Assert.Equal("Check the files.", string.Concat(response.Messages.SelectMany(x => x.Contents).OfType<TextReasoningContent>().Select(x => x.Text)));
        messages.AddRange(response.Messages);
        messages.Add(new(ChatRole.Tool, [new FunctionResultContent("call_1", "ok")]));
        // Final answers also need their reasoning preserved on later tool-enabled turns.
        messages.Add(new(ChatRole.Assistant, [new TextReasoningContent("All checks "),
            new TextReasoningContent("passed."), new TextContent("Done.")]));
        messages.Add(new(ChatRole.Assistant, "Earlier answer without thinking."));
        messages.Add(new(ChatRole.Assistant, [new TextReasoningContent(""), new TextContent("Empty thinking.")]));
        messages.Add(new(ChatRole.User, "Continue."));
        var originalMessages = JsonSerializer.Serialize(messages);

        if (streaming)
            await client.GetStreamingResponseAsync(messages, options).ToChatResponseAsync();
        else
            await client.GetResponseAsync(messages, options);

        var wire = requests[1].GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal("system", wire[0].GetProperty("role").GetString());
        var assistants = wire.Where(x => x.GetProperty("role").GetString() == "assistant").ToArray();
        Assert.Equal("Check the files.", assistants[0].GetProperty("reasoning_content").GetString());
        Assert.Equal("call_1", assistants[0].GetProperty("tool_calls")[0].GetProperty("id").GetString());
        Assert.Equal("All checks passed.", assistants[1].GetProperty("reasoning_content").GetString());
        Assert.False(assistants[2].TryGetProperty("reasoning_content", out _));
        Assert.Equal("", assistants[3].GetProperty("reasoning_content").GetString());
        Assert.Contains(wire, x => x.GetProperty("role").GetString() == "tool" && x.GetProperty("tool_call_id").GetString() == "call_1");
        Assert.Equal(originalMessages, JsonSerializer.Serialize(messages));
        Assert.Null(options.RawRepresentationFactory);
        Assert.True(requests[1].TryGetProperty("tools", out _));
    }

    [Fact]
    public async Task Concurrent_requests_keep_reasoning_scoped_to_their_own_history()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        using var transport = new HttpClient(new RecordingHandler(async request =>
        {
            if (Interlocked.Increment(ref count) == 2) entered.TrySetResult();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync());
            var messages = body.GetProperty("messages");
            Assert.Equal(messages[0].GetProperty("content").GetString(),
                messages[1].GetProperty("reasoning_content").GetString());
            return Reply(false);
        }));
        var sdkClient = new OpenAI.Chat.ChatClient("test", new ApiKeyCredential("test"),
            new OpenAIClientOptions { Endpoint = new Uri("https://provider.invalid/v1/"),
                Transport = new HttpClientPipelineTransport(transport) });
        using var client = OpenAiCompatibleLlmProviderFactory.AdaptChatClient(sdkClient);
        Task<ChatResponse> Run(string text) => client.GetResponseAsync([
            new(ChatRole.User, text), new(ChatRole.Assistant, [new TextReasoningContent(text), new TextContent("Answer")])]);
        await Task.WhenAll(Run("conversation one"), Run("conversation two"));
    }

    private static HttpResponseMessage Reply(bool streaming)
    {
        const string completion = """
            {"id":"chat_1","object":"chat.completion","created":1,"model":"deepseek-flash","choices":[{"index":0,"message":{"role":"assistant","content":null,"reasoning_content":"Check the files.","tool_calls":[{"id":"call_1","type":"function","function":{"name":"inspect","arguments":"{}"}}]},"finish_reason":"tool_calls"}]}
            """;
        const string events = """
            data: {"id":"chat_1","object":"chat.completion.chunk","created":1,"model":"deepseek-flash","choices":[{"index":0,"delta":{"role":"assistant","reasoning_content":"Check the "}}]}

            data: {"id":"chat_1","object":"chat.completion.chunk","created":1,"model":"deepseek-flash","choices":[{"index":0,"delta":{"reasoning_content":"files.","tool_calls":[{"index":0,"id":"call_1","type":"function","function":{"name":"inspect","arguments":"{}"}}]},"finish_reason":"tool_calls"}]}

            data: [DONE]


            """;
        return new(HttpStatusCode.OK) { Content = new StringContent(streaming ? events : completion,
            Encoding.UTF8, streaming ? "text/event-stream" : "application/json") };
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}
