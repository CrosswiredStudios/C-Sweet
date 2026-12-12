using System.Runtime.CompilerServices;
using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.Llm;
using Microsoft.Extensions.AI;

namespace CSweet.Infrastructure.Core;

internal sealed class UsageCapturingChatClient(IChatClient inner, Func<UsageCapturingChatClient.UsageCall, Task>? persist = null,
    Func<CancellationToken, Task>? authorizeDispatch = null) : IChatClient
{
    public List<UsageCall> Calls { get; } = [];
    public sealed class UsageCall
    {
        public Guid Id { get; } = Guid.NewGuid();
        public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
        public DateTimeOffset? CompletedAt { get; set; }
        public DateTimeOffset? ProviderStartedAt { get; set; }
        public string Status { get; set; } = "Running";
        public UsageDetails? Usage { get; set; }
        public int MessageCharacters { get; init; }
        public int InstructionCharacters { get; init; }
        public int ToolCharacters { get; init; }
        public required string Input { get; init; }
        public List<ModelPart> Output { get; } = [];
        public string? FinishReason { get; set; }

        public void Observe(IEnumerable<AIContent> items)
        {
            foreach (var content in items)
                if (Readable(content) is { } part) Output.Add(part);
        }

        // These employee calls use GetResponseAsync in the API and memory worker.
        // They share history with streamed calls but have no live AgentHost session.
        public void StageEvidence(CSweetDbContext db, AgentRunLog run)
        {
            if (CompletedAt == null || run.EmployeeId == null || run.AgentInstallationId == null) return;
            var payload = new ModelRunEvidenceResponse(run.Id, Status, run.Model, run.ProviderProfileId,
                StartedAt, CompletedAt, run.DurationMs, run.ReportedInputTokens, run.ReportedOutputTokens,
                FinishReason, Status == "Completed" ? null : $"Provider call {Status.ToLowerInvariant()}.",
                Input, Output, Status != "Completed", run.UsageAdditionalCountsJson);
            db.ModelRunEvidence.Add(ModelEvidenceCodec.Seal(db, run, payload));
        }
    }
    public UsageDetails Usage { get; } = new();
    public int MessageCharacters { get; private set; }
    public int InstructionCharacters { get; private set; }
    public int ToolCharacters { get; private set; }

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var messageList = messages.ToList();
        var call = CapturePrompt(messageList, options); Calls.Add(call);
        if (persist is not null) await persist(call);
        using var dispatch = DispatchScope(call);
        using var receipt = CSweet.AI.Providers.InferenceReceiptScope.Enter(call.Id);
        try
        {
            if (authorizeDispatch is not null)
            {
                try { await authorizeDispatch(cancellationToken); }
                catch { call.Status = "Denied"; throw; }
            }
            if (inner.GetService<IProviderDispatchTransport>() is null) call.ProviderStartedAt ??= DateTimeOffset.UtcNow;
            var response = await inner.GetResponseAsync(messageList, options, cancellationToken);
            call.Usage = response.Usage; call.Status = "Completed";
            call.FinishReason = response.FinishReason?.ToString();
            call.Observe(response.Messages.SelectMany(x => x.Contents));
            if (response.Usage is not null) Usage.Add(response.Usage);
            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { call.Status = "Cancelled"; throw; }
        catch (ProviderDispatchDeniedException) { call.Status = "Denied"; throw; }
        catch { if (call.Status != "Denied") call.Status = "Failed"; throw; }
        finally { call.CompletedAt = DateTimeOffset.UtcNow; if (persist is not null) await persist(call); }
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var messageList = messages.ToList();
        var call = CapturePrompt(messageList, options); Calls.Add(call);
        if (persist is not null) await persist(call);
        using var dispatch = DispatchScope(call);
        using var receipt = CSweet.AI.Providers.InferenceReceiptScope.Enter(call.Id);
        try
        {
            if (authorizeDispatch is not null)
            {
                try { await authorizeDispatch(cancellationToken); }
                catch { call.Status = "Denied"; throw; }
            }
            if (inner.GetService<IProviderDispatchTransport>() is null) call.ProviderStartedAt ??= DateTimeOffset.UtcNow;
            await foreach (var update in inner.GetStreamingResponseAsync(messageList, options, cancellationToken))
            {
                call.Observe(update.Contents);
                call.FinishReason = update.FinishReason?.ToString() ?? call.FinishReason;
                // Streaming usage updates are cumulative for one response, not new invocations.
                foreach (var usage in update.Contents.OfType<UsageContent>()) call.Usage = usage.Details;
                yield return update;
            }
            call.Status = "Completed";
        }
        finally
        {
            if (cancellationToken.IsCancellationRequested) call.Status = "Cancelled";
            else if (call.Status == "Running") call.Status = "Failed";
            call.CompletedAt = DateTimeOffset.UtcNow;
            if (call.Usage is not null) Usage.Add(call.Usage);
            if (persist is not null) await persist(call);
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType.IsInstanceOfType(this)
            ? this
            : inner.GetService(serviceType, serviceKey);

    private ProviderDispatchScope DispatchScope(UsageCall call) => new(async token =>
    {
        try { if (authorizeDispatch is not null) await authorizeDispatch(token); }
        catch { call.Status = "Denied"; throw; }
    }, () => call.ProviderStartedAt ??= DateTimeOffset.UtcNow, () => call.Status = "Denied");

    public void Dispose()
    {
    }

    private UsageCall CapturePrompt(IReadOnlyList<ChatMessage> messages, ChatOptions? options)
    {
        var messageCharacters = messages.Sum(message =>
            message.Text?.Length ?? message.Contents.Sum(ContentCharacters));
        var instructionCharacters = options?.Instructions?.Length ?? 0;
        var toolCharacters = options?.Tools?.OfType<AIFunctionDeclaration>().Sum(tool =>
            tool.Name.Length + tool.Description.Length + tool.JsonSchema.GetRawText().Length) ?? 0;
        MessageCharacters += messageCharacters; InstructionCharacters += instructionCharacters; ToolCharacters += toolCharacters;
        var input = AuditPayloadSanitizer.RedactJson(JsonSerializer.Serialize(new
        {
            messages = messages.Select(m => new { role = m.Role.ToString(), contents = m.Contents.Select(Readable).Where(p => p != null) }),
            instructions = options?.Instructions, temperature = options?.Temperature, maxOutputTokens = options?.MaxOutputTokens,
            reasoning = options?.Reasoning, topP = options?.TopP, topK = options?.TopK, seed = options?.Seed,
            schema = (options?.ResponseFormat as ChatResponseFormatJson)?.Schema,
            tools = options?.Tools?.OfType<AIFunctionDeclaration>().Select(t => new { t.Name, t.Description, t.JsonSchema })
        }))!;
        return new UsageCall { Input = input, MessageCharacters = messageCharacters,
            InstructionCharacters = instructionCharacters, ToolCharacters = toolCharacters };
    }

    private static ModelPart? Readable(AIContent content) => content switch
    {
        TextContent text => new("text", AuditPayloadSanitizer.RedactText(text.Text)),
        TextReasoningContent { ProtectedData: null } reasoning => new("reasoning", AuditPayloadSanitizer.RedactText(reasoning.Text)),
        FunctionCallContent call => new("function_call", AuditPayloadSanitizer.RedactJson(
            JsonSerializer.Serialize(new { call.CallId, call.Name, call.Arguments }))!),
        FunctionResultContent result => new("function_result", AuditPayloadSanitizer.RedactJson(
            JsonSerializer.Serialize(new { result.CallId, result.Result }))!),
        _ => null
    };

    private static int ContentCharacters(AIContent content) => content switch
    {
        TextContent text => text.Text.Length,
        FunctionCallContent call => call.CallId.Length + call.Name.Length +
            (call.Arguments?.Sum(item => item.Key.Length + (item.Value?.ToString()?.Length ?? 0)) ?? 0),
        FunctionResultContent result => result.CallId.Length + (result.Result?.ToString()?.Length ?? 0),
        _ => 0
    };
}
