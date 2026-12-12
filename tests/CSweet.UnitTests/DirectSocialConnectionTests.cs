using System.Net;
using System.Text;
using System.Text.Json;
using CSweet.AgentHost.Broker;
using CSweet.Application.Setup;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Setup;

namespace CSweet.UnitTests;

public sealed class DirectSocialConnectionTests
{
    private static readonly PluginOAuthProviderProfile Profile = new("com.example.test", "Example",
        "https://example.com/auth", "https://api.example.com/token", null, "app", "secret");

    [Fact]
    public void DirectorySelectsOnlyOneRequestedCredentialAndWithholdsAllSecrets()
    {
        var bytes = """
            {"data":[{"id":"A","access_token":"first"},{"id":"B","access_token":"second",
            "details":{"ACCESS_TOKEN":"third","name":"Cafe"}}],"paging":{"next":"secret url"}}
            """u8.ToArray();
        Assert.Equal("second", PlatformWebProxyCapabilityHandler.ResourceToken(bytes,"B"));
        Assert.Null(PlatformWebProxyCapabilityHandler.ResourceToken(bytes,"b"));
        var body = PlatformWebProxyCapabilityHandler.PublicResourceData(bytes);
        Assert.Equal("""{"data":[{"id":"A"},{"id":"B","details":{"name":"Cafe"}}]}""",Encoding.UTF8.GetString(body));
        Assert.ThrowsAny<JsonException>(() => PlatformWebProxyCapabilityHandler.PublicResourceData("truncated"u8.ToArray()));
    }

    [Theory]
    [InlineData("""{"data":[{"id":"A","access_token":"one"},{"id":"A","access_token":"two"}]}""")]
    [InlineData("""{"data":[{"id":"B","id":"A","access_token":"one"}]}""")]
    [InlineData("""{"data":[{"id":"A","access_token":"one","access_token":"two"}]}""")]
    [InlineData("""{"data":[{"id":"A","access_token":"one\n"}]}""")]
    [InlineData("""{"data":[{"id":"A"}]}""")]
    [InlineData("""{}""")]
    public void RejectAmbiguousOrInvalidResourceToken(string listing) =>
        Assert.Null(PlatformWebProxyCapabilityHandler.ResourceToken(Encoding.UTF8.GetBytes(listing),"A"));

    [Fact]
    public void NewConsentChangesTheOpaqueAccountVersion()
    {
        var account = new PluginConnection { Id = Guid.NewGuid(), UpdatedAt = DateTimeOffset.UtcNow };
        var before = PlatformWebProxyCapabilityHandler.Version(account);
        Assert.Equal(before,PlatformWebProxyCapabilityHandler.Version(account));
        account.UpdatedAt = account.UpdatedAt.AddSeconds(1);
        Assert.NotEqual(before,PlatformWebProxyCapabilityHandler.Version(account));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClientCredentialsUseOnlyTheConfiguredTransport(bool basic)
    {
        using var request = PluginTokenExchange.Request(Profile with { ClientSecretBasic = basic },
            new() { ["grant_type"] = "refresh_token" });
        var form = await request.Content!.ReadAsStringAsync();
        Assert.Equal(!basic,form.Contains("client_secret=secret"));
        Assert.Equal(!basic,form.Contains("client_id=app"));
        Assert.Equal(basic ? "Basic YXBwOnNlY3JldA==" : null,request.Headers.Authorization?.ToString());
        Assert.True(PluginTokenExchange.Scopes("read,write",["read","write"]).SetEquals(["read","write"]));
        Assert.True(PluginTokenExchange.Scopes("read,write",["read,write"]).SetEquals(["read,write"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExtensionIsPinnedToTheTrustedTokenOrigin(bool bearer)
    {
        var profile = Profile with { ExtensionEndpoint = "https://api.example.com/extend",
            ExtensionGrant = "exchange", ExtensionBearer = bearer };
        using var handler = new ExtensionHandler(bearer);
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => PluginTokenExchange.ExtendAsync(client,
            profile with { ExtensionEndpoint = "https://other.example.com/extend" },"short",default));
        var result = await PluginTokenExchange.ExtendAsync(client,profile,"short",default);
        Assert.Equal(("extended",7200),result);
        Assert.Equal(1,handler.Calls);
    }

    private sealed class ExtensionHandler(bool bearer) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Assert.Equal("api.example.com",request.RequestUri!.Host);
            Assert.Equal(bearer ? "Bearer short" : null,request.Headers.Authorization?.ToString());
            Assert.Equal(!bearer,request.RequestUri.Query.Contains("exchange=short"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"access_token":"extended","expires_in":7200}""")
            });
        }
    }
}
