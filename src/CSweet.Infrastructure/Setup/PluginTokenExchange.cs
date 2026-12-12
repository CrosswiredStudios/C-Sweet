using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CSweet.Application.Setup;

namespace CSweet.Infrastructure.Setup;

internal static class PluginTokenExchange
{
    internal static HttpRequestMessage Request(PluginOAuthProviderProfile profile, Dictionary<string,string> fields)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, profile.TokenEndpoint);
        if (profile.ClientSecretBasic)
        {
            var bytes = Encoding.UTF8.GetBytes(profile.ClientId + ":" + profile.ClientSecret);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(bytes));
        }
        else
        {
            fields.Add("client_id", profile.ClientId);
            fields.Add("client_secret", profile.ClientSecret);
        }
        request.Content = new FormUrlEncodedContent(fields);
        return request;
    }

    internal static HashSet<string> Scopes(string? value, string[] requested) =>
        (value ?? "").Split(requested.Any(s => s.Contains(',')) ? [' '] : [' ', ','],
            StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    // Some authorization servers issue a short session followed by an explicit
    // exchange for a longer grant. Only the deployment can opt into this operation.
    internal static async Task<(string Token, int Lifetime)> ExtendAsync(HttpClient client,
        PluginOAuthProviderProfile profile, string token, CancellationToken ct)
    {
        if (!Uri.TryCreate(profile.ExtensionEndpoint, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != "https" || endpoint.Authority != new Uri(profile.TokenEndpoint).Authority ||
            endpoint.Query.Length != 0 || endpoint.UserInfo.Length != 0 || string.IsNullOrWhiteSpace(profile.ExtensionGrant))
            throw new InvalidOperationException("Invalid provider token extension configuration.");
        var fields = new Dictionary<string,string>
        {
            ["client_secret"] = profile.ClientSecret,
            ["grant_type"] = profile.ExtensionGrant
        };
        if (!profile.ExtensionBearer)
        {
            fields["client_id"] = profile.ClientId;
            fields[profile.ExtensionGrant] = token;
        }
        using var query = new FormUrlEncodedContent(fields);
        using var request = new HttpRequestMessage(HttpMethod.Get, new UriBuilder(endpoint)
            { Query = await query.ReadAsStringAsync(ct) }.Uri);
        if (profile.ExtensionBearer) request.Headers.Authorization = new("Bearer", token);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("The provider rejected the extended login. Please reconnect.");
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var root = document.RootElement;
        _ = ConnectorRequestMaterializer.Canonical(root);
        if (!root.TryGetProperty("access_token", out var access) || string.IsNullOrWhiteSpace(access.GetString()) ||
            !root.TryGetProperty("expires_in", out var duration) || !duration.TryGetInt32(out var seconds) || seconds < 1)
            throw new InvalidOperationException("The provider returned an invalid extended login.");
        return (access.GetString()!, seconds);
    }
}
