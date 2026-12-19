using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Api.Auth;
using CSweet.Contracts.Plugins;
using CSweet.Domain.Setup;
using CSweet.HostedAccount;
using CSweet.Infrastructure.Auth;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Mobile.Transport;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CSweet.UnitTests;

public sealed class MobileRelayProvisioningTests
{
    [Fact]
    public void PublicRelayRequiresSavedOfficialChoiceAndOfficialIssuer()
    {
        var account = new HostedAccountOptions { LinkingEnabled = true };
        var id = Guid.NewGuid();
        MobileRelayTarget? Resolve(ConnectionServiceChoice choice) => MobileRelayTarget.Resolve(choice, new(), account, id);
        var saved = new ConnectionServiceChoice("Official", ManagedServiceTrust.OfficialOrigin, 1);
        Assert.Null(Resolve(saved with { Revision = 0 }));
        Assert.Null(Resolve(saved with { Mode = "Skip" }));
        Assert.Null(Resolve(saved with { Mode = "SelfHosted" }));
        Assert.Null(Resolve(saved with { Origin = "https://example.test" }));
        Assert.Equal(new MobileRelayTarget(id, new("https://mobile.c-sweet.app/"), $"hq-{id:N}", true), Resolve(saved));
        account.Issuer = "https://example.test/";
        Assert.Null(Resolve(saved));
    }

    [Fact]
    public async Task HostedRegistrationDefaultAttachesBeforePublishingReusesPinAfterRestartAndDisconnectsOnSkip()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        var database = Guid.NewGuid().ToString();
        await using var services = new ServiceCollection()
            .AddDbContext<CSweetDbContext>(o => o.UseInMemoryDatabase(database))
            .AddSingleton(Options.Create(new PluginConnectionOptions()))
            .AddScoped<ConnectionServiceSelectionStore>().BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var selections = scope.ServiceProvider.GetRequiredService<ConnectionServiceSelectionStore>();
        var actor = Guid.NewGuid();
        var id = Guid.NewGuid();
        using var key = InstallationKey.Create();
        var protection = new EphemeralDataProtectionProvider();
        var account = Options.Create(new HostedAccountOptions { LinkingEnabled = true });
        db.InstallationLinks.Add(new InstallationLink
        {
            Id = Guid.NewGuid(), InstallationId = id, DisplayName = "HQ", Issuer = account.Value.Issuer,
            ProtectedInstallationKey = Convert.ToBase64String(protection.CreateProtector(
                AuthenticationService.InstallationKeyProtectionPurpose).Protect(key.ExportPrivateKey()))
        });
        await db.SaveChangesAsync(ct);
        await selections.InitializeForRegistrationAsync(actor, hosted: true, ct);
        var choice = selections.Current();
        Assert.Equal(new ConnectionServiceChoice("Official", ManagedServiceTrust.OfficialOrigin, 1), choice);
        using var directory = new DirectoryHandler();
        using var http = new HttpClient(directory);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(WebEncoders.Base64UrlDecode(key.PublicKey), out _);
        string? pin = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var signal = new InstallationLinkSignal();
            var relay = new TestRelay();
            using var service = new MobileRelayConnectorService(services.GetRequiredService<IServiceScopeFactory>(),
                Options.Create(new HeadquartersRelayOptions()), account, new HostedAccountClient(http, account, TimeProvider.System),
                protection, null!, null!, signal, NullLogger<MobileRelayConnectorService>.Instance)
            {
                CreateConnection = (origin, grant) => { relay.Origin = origin; relay.Grant = grant; return relay; }
            };
            await service.StartAsync(ct);
            try
            {
                await relay.Attaching.Task.WaitAsync(ct);
                Assert.Null(signal.Attached);
                Assert.Equal(attempt - 1, directory.Bindings.Count);
                Assert.Equal($"https://account.c-sweet.com/api/installations/{id:D}/relay/authorize", directory.AuthorizationUrl);
                var proof = directory.Proof;
                var timestamp = proof.GetProperty("timestamp").GetInt64();
                Assert.True(verifier.VerifyData(Encoding.UTF8.GetBytes($"csweet-authorize-relay\n{id:D}\n{timestamp}"),
                    WebEncoders.Base64UrlDecode(proof.GetProperty("signature").GetString()!), HashAlgorithmName.SHA256));
                Assert.Equal($"grant-{attempt}", relay.Grant);
                Assert.Equal(MobileRelayTarget.PublicRelay, relay.Origin);
                Assert.Equal($"hq-{id:N}", relay.Route);
                Assert.True(verifier.VerifyData(Encoding.UTF8.GetBytes(RelayProtocol.AttachMessage(relay.Route!, "nonce")),
                    WebEncoders.Base64UrlDecode(relay.Signature!), HashAlgorithmName.SHA256));
                relay.Accept.SetResult();
                while (signal.Attached is null) await Task.Delay(10, ct);
                Assert.Equal(attempt, directory.Bindings.Count);
                var body = directory.Bindings.Last();
                Assert.Equal(relay.Route, body.GetProperty("routeId").GetString());
                Assert.Equal(relay.Origin!.AbsoluteUri, body.GetProperty("relayOrigin").GetString());
                pin ??= body.GetProperty("headquartersPin").GetString();
                Assert.False(string.IsNullOrWhiteSpace(pin));
                Assert.Equal(pin, body.GetProperty("headquartersPin").GetString());
                if (attempt == 2)
                {
                    await selections.Save(actor, new("Skip", null, choice.Revision), ct);
                    signal.Notify();
                    await relay.Disposed.Task.WaitAsync(ct);
                    Assert.Null(signal.Attached);
                }
            }
            finally { await service.StopAsync(ct); }
            Assert.True(relay.Disposed.Task.IsCompleted);
        }
    }

    private sealed class DirectoryHandler : HttpMessageHandler
    {
        private int _authorizations;
        public JsonElement Proof { get; private set; }
        public string? AuthorizationUrl { get; private set; }
        public List<JsonElement> Bindings { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Post)
            {
                AuthorizationUrl = request.RequestUri!.AbsoluteUri;
                Proof = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { authorization = $"grant-{++_authorizations}" }) };
            }
            Bindings.Add(await request.Content!.ReadFromJsonAsync<JsonElement>(ct));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { applied = true, revision = 1 }) };
        }
    }

    private sealed class TestRelay : IRelayConnection
    {
        public Uri? Origin;
        public string? Grant, Route, Signature;
        public TaskCompletionSource Attaching { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Accept { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void SetHandler(IRelayHandler handler) { }
        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<string> ChallengeAsync(CancellationToken ct) => Task.FromResult("nonce");
        public Task AttachHeadquartersAsync(string routeId, string signature, CancellationToken ct)
        {
            (Route, Signature) = (routeId, signature);
            Attaching.SetResult();
            return Accept.Task.WaitAsync(ct);
        }
        public Task<string> OpenChannelAsync(string routeId, string ticket, string phoneKey, string signature, CancellationToken ct) => throw new NotSupportedException();
        public Task SendFrameAsync(string channelId, byte[] data, CancellationToken ct) => throw new NotSupportedException();
        public Task CloseChannelAsync(string channelId) => throw new NotSupportedException();
        public ValueTask DisposeAsync() { Disposed.TrySetResult(); return ValueTask.CompletedTask; }
    }
}
