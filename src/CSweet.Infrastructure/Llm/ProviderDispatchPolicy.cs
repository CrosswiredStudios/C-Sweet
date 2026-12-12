using System.ClientModel.Primitives;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Domain.Setup;
using Microsoft.Extensions.AI;

namespace CSweet.Infrastructure.Llm;

internal sealed class ProviderDispatchPolicy(Func<CancellationToken, Task> authorizeProvider,
    Func<PipelineMessage, CancellationToken, Task>? reserve = null,
    Func<PipelineResponse, CancellationToken, Task>? observeRejection = null) : PipelinePolicy
{
    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        AuthorizeAsync(message).GetAwaiter().GetResult();
        try { ProcessNext(message, pipeline, currentIndex); }
        catch (IOException error) when (IsCancelledSocketRead(message, error))
        {
            throw new OperationCanceledException("Provider request was cancelled.", error, message.CancellationToken);
        }
        if (observeRejection != null && message.Response is { Status: 402 or 403 or 429 } response)
            observeRejection(response, message.CancellationToken).GetAwaiter().GetResult();
    }

    public override ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        => new(ProcessAttemptAsync(message, pipeline, currentIndex).Unwrap());

    private async Task<Task> ProcessAttemptAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        await AuthorizeAsync(message);
        try { await ProcessNextAsync(message, pipeline, currentIndex); }
        catch (OperationCanceledException) when (message.CancellationToken.IsCancellationRequested)
        {
            // Return cancellation to the SDK without rethrowing through its retry policy.
            return Task.FromCanceled(message.CancellationToken);
        }
        catch (IOException error) when (IsCancelledSocketRead(message, error))
        {
            return Task.FromCanceled(message.CancellationToken);
        }
        if (observeRejection != null && message.Response is { Status: 402 or 403 or 429 } response)
            await observeRejection(response, message.CancellationToken);
        return Task.CompletedTask;
    }

    private static bool IsCancelledSocketRead(PipelineMessage message, IOException error) =>
        message.CancellationToken.IsCancellationRequested &&
        error.InnerException is SocketException { SocketErrorCode: SocketError.OperationAborted };

    private async Task AuthorizeAsync(PipelineMessage message)
    {
        var token = message.CancellationToken;
        try
        {
            await authorizeProvider(token);
            await ProviderDispatchScope.AuthorizeCurrentAsync(token);
            token.ThrowIfCancellationRequested();
            if (reserve is not null) await reserve(message, token);
        }
        catch (OperationCanceledException) { throw; }
        catch { ProviderDispatchScope.RecordDenial(); throw; }
        ProviderDispatchScope.RecordDispatch();
    }
}

public static class ProviderDispatchConfiguration
{
    public static string Fingerprint(LlmProviderProfile profile) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        profile.Id, profile.ProviderType, profile.BaseUrl, profile.ApiKeySecretName, profile.DefaultChatModel,
        profile.DefaultEmbeddingModel, profile.ReasoningSettingsJson, profile.ContextWindowTokens, profile.MaxOutputTokens, profile.SupportsStreaming,
        profile.SupportsToolCalling, profile.SupportsStructuredOutput, profile.SupportsVision, profile.IsEnabled, profile.UpdatedAt
    })));
}

internal sealed class DispatchManagedChatClient(IChatClient inner) : DelegatingChatClient(inner), IProviderDispatchTransport
{
    public override object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(IProviderDispatchTransport) ? this : base.GetService(serviceType, serviceKey);
}
