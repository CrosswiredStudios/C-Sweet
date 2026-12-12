using Microsoft.Extensions.AI;
using CSweet.Contracts.Llm;

namespace CSweet.AI.Providers;

public interface ILlmProviderFactory
{
    Task<IChatClient> CreateAgentChatClientAsync(Guid providerProfileId, string? model,
        AgentEffortDefaults? defaults, CancellationToken cancellationToken) =>
        CreateChatClientAsync(providerProfileId, model, cancellationToken);

    Task<IChatClient> CreateChatClientAsync(
        Guid providerProfileId,
        CancellationToken cancellationToken = default);

    Task<IChatClient> CreateChatClientAsync(
        Guid providerProfileId,
        string? model,
        CancellationToken cancellationToken = default) =>
        CreateChatClientAsync(providerProfileId, cancellationToken);
}
