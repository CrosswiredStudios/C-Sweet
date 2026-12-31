using System.ClientModel;
using System.ClientModel.Primitives;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using OpenAI.Chat;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace CSweet.Infrastructure.Llm;

// M.E.AI reads reasoning_content but 10.10.0 drops it when serializing assistant history.
// Preserve it at the HTTP boundary, leaving the SDK in charge of all other content and options.
internal sealed class ReasoningContentChatClient(ChatClient sdkClient, ReasoningRoute? route = null) : DelegatingChatClient(sdkClient.AsIChatClient())
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var history = messages.ToList();
        using var client = CreateRequestClient(history, ref options, streaming: false);
        return await client.GetResponseAsync(history, options, cancellationToken);
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var history = messages.ToList();
        using var client = CreateRequestClient(history, ref options, streaming: true);
        await foreach (var update in client.GetStreamingResponseAsync(history, options, cancellationToken))
            yield return update;
    }

    private IChatClient CreateRequestClient(IReadOnlyList<ChatMessage> history, ref ChatOptions? options, bool streaming)
    {
        // Each call owns its policy and history. Concurrent requests and SDK retries cannot
        // reuse another conversation's reasoning. The underlying SDK transport remains shared.
        var client = sdkClient.AsIChatClient();
        var reasoning = history.Where(message => message.Role == ChatRole.Assistant).Select(message =>
        {
            var parts = message.Contents.OfType<TextReasoningContent>().ToArray();
            return parts.Length == 0 ? null : string.Concat(parts.Select(part => part.Text));
        }).ToArray();
        var selection = route?.Resolve(options?.Reasoning?.Effort);
        if (selection?.Capability != null && options?.Reasoning?.Effort != null)
        {
            // A mapped route owns serialization. Preserve the separate output preference.
            var output = options.Reasoning.Output;
            options = options.Clone();
            options.Reasoning = output.HasValue ? new ReasoningOptions { Output = output } : null;
        }
        var continuousUsage = streaming && route?.Type == Domain.Setup.LlmProviderType.Vllm;
        if (continuousUsage || reasoning.Any(text => text is not null) || selection?.Capability != null)
        {
#pragma warning disable MEAI001 // OpenAI request-policy extension hook.
            client.GetRequiredService<OpenAIRequestPolicies>().AddPolicy(new RequestPolicy(reasoning, selection, continuousUsage));
#pragma warning restore MEAI001
        }
        return client;
    }

    private sealed class RequestPolicy(string?[] reasoning, CSweet.Contracts.Llm.ReasoningSelection? selection,
        bool continuousUsage) : PipelinePolicy
    {
        public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            using var buffer = new MemoryStream();
            var original = message.Request.Content!;
            original.WriteTo(buffer, message.CancellationToken);
            using var content = Patch(buffer);
            message.Request.Content = content;
            try { ProcessNext(message, pipeline, currentIndex); }
            finally { message.Request.Content = original; }
        }

        public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            using var buffer = new MemoryStream();
            var original = message.Request.Content!;
            await original.WriteToAsync(buffer, message.CancellationToken);
            using var content = Patch(buffer);
            message.Request.Content = content;
            try { await ProcessNextAsync(message, pipeline, currentIndex); }
            finally { message.Request.Content = original; }
        }

        private BinaryContent Patch(MemoryStream buffer)
        {
            buffer.Position = 0;
            var body = JsonNode.Parse(buffer)!.AsObject();
            ReasoningRoute.Apply(body, selection);
            // This extension is specific to vLLM. Other compatible APIs can reject it.
            if (continuousUsage)
            {
                var stream = body["stream_options"] ??= new JsonObject();
                stream["include_usage"] = true;
                stream["continuous_usage_stats"] = true;
            }
            var assistants = body["messages"]!.AsArray()
                .Where(message => message?["role"]?.GetValue<string>() == "assistant").ToArray();
            if (assistants.Length != reasoning.Length)
                throw new InvalidOperationException("The provider request changed assistant history while preserving reasoning content.");
            for (var index = 0; index < assistants.Length; index++)
            {
                // Preserve a provider-native field if the SDK starts supporting it directly.
                if (reasoning[index] is { } text && assistants[index]!["reasoning_content"] is null)
                    assistants[index]!["reasoning_content"] = text;
            }
            return BinaryContent.Create(BinaryData.FromString(body.ToJsonString()));
        }
    }
}
