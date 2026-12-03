using CSweet.Domain.Setup;
using Microsoft.Extensions.Configuration;

namespace CSweet.Infrastructure.Llm;

public sealed class InferenceBudgetException(string message) : InvalidOperationException(message);

// Configured by the platform operator from the supplier agreement. A catalogue price
// is an estimate; it does not establish a maximum invoice or ownership of a server.
internal sealed record InferenceChargeRoute(decimal MaximumUsd, Guid? VerifiedTariff, DateTimeOffset ValidUntil)
{
    internal bool RequireCurrentTariff { get; init; }
    internal bool AgentTextOnly { get; init; }
    internal static bool IsOwned(IConfiguration? config, LlmProviderProfile profile) =>
        !ModelsDevCatalog.IsPublicBiller(profile.BaseUrl) &&
        config?.GetSection("CSweet:InferenceBudgets:OwnedEndpoints").GetChildren()
            .Any(x => SameEndpoint(x.Value, profile.BaseUrl)) == true;

    internal static InferenceChargeRoute For(IConfiguration? config, LlmProviderProfile profile, string model) =>
        Find(config, profile, model) ?? throw new InferenceBudgetException("A verified maximum charge is required for this provider and model.");

    internal static InferenceChargeRoute? Find(IConfiguration? config, LlmProviderProfile profile, string model)
    {
        var route = config?.GetSection($"CSweet:InferenceBudgets:ProviderLimits:{profile.Id:D}");
        if (route is not null && SameEndpoint(route["Endpoint"], profile.BaseUrl) &&
            string.Equals(route["SecretName"], profile.ApiKeySecretName, StringComparison.Ordinal) &&
            route.GetSection("Models").GetChildren().FirstOrDefault(x => x["Model"] == model) is { } terms &&
            terms.GetValue<decimal?>("MaximumUsd") is > 0 and <= 1_000_000m &&
            terms.GetValue<DateTimeOffset?>("ValidUntil") is { } expiry && expiry > DateTimeOffset.UtcNow)
            return new(terms.GetValue<decimal>("MaximumUsd"), terms.GetValue<Guid?>("VerifiedTariff"), expiry);
        return null;
    }

    private static bool SameEndpoint(string? trusted, string configured) =>
        Uri.TryCreate(trusted, UriKind.Absolute, out var known) && Uri.TryCreate(configured, UriKind.Absolute, out var actual) &&
        known.AbsoluteUri.TrimEnd('/') == actual.AbsoluteUri.TrimEnd('/');
}
