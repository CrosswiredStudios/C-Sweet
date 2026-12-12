using CSweet.Contracts.Plugins;

namespace CSweet.Application.Setup;

public sealed record PluginOAuthProviderProfile(
    string Id,
    string DisplayName,
    string AuthorizationEndpoint,
    string TokenEndpoint,
    string? RevocationEndpoint,
    string ClientId,
    string ClientSecret)
{
    // Deployment-owned transport choices. Plugin packages never supply endpoints for token exchange.
    public bool ClientSecretBasic { get; init; }
    public bool CommaSeparatedScopes { get; init; }
    public int DefaultLifetimeSeconds { get; init; } = 3600;
    public string? ResourceTokenEndpoint { get; init; }
    public string? ExtensionEndpoint { get; init; }
    public string? ExtensionGrant { get; init; }
    public bool ExtensionBearer { get; init; }
}

public interface IPluginProviderProfileRegistry
{
    Task<PluginOAuthProviderProfile?> ResolveAsync(string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PluginProviderProfileResponse>> ListAsync(CancellationToken cancellationToken = default);
    Task<PluginProviderProfileResponse> UpsertAsync(string id, UpsertPluginProviderProfileRequest request,
        CancellationToken cancellationToken = default);
    Task DeleteAsync(string id, CancellationToken cancellationToken = default);
}
