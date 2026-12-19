using System.Net.Security;
using System.Security.Cryptography;
using CSweet.Contracts.Plugins;
using CSweet.Domain.Setup;
using CSweet.HostedAccount;
using CSweet.Infrastructure.Auth;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Mobile.Transport;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CSweet.Api.Auth;

/// <summary>Explicit operator settings for a manually provisioned route, including private relays.</summary>
public sealed class HeadquartersRelayOptions
{
    public const string Section = "MobileRelay";
    public bool Enabled { get; set; }
    /// <summary>The relay origin. HTTP is accepted only for a loopback relay.</summary>
    public string? Origin { get; set; }
    /// <summary>The route the relay operator provisioned for this Headquarters.</summary>
    public string RouteId { get; set; } = string.Empty;

    public Uri? OriginUri =>
        Uri.TryCreate(Origin, UriKind.Absolute, out var uri) && uri.AbsolutePath == "/" &&
        (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback) ? uri : null;
}

internal sealed record MobileRelayTarget(Guid InstallationId, Uri Origin, string RouteId, bool Automatic)
{
    internal static readonly Uri PublicRelay = new("https://mobile.c-sweet.app/");

    internal static MobileRelayTarget? Resolve(ConnectionServiceChoice choice, HeadquartersRelayOptions manual,
        HostedAccountOptions account, Guid installationId)
    {
        if (!account.LinkingEnabled || installationId == Guid.Empty || choice is { Mode: "Skip", Revision: > 0 }) return null;
        var officialIssuer = InstallationLinkEndpoints.SameIssuer(account.Issuer, HostedAccountOptions.OfficialIssuer);
        if (manual.Enabled && manual.OriginUri is { } origin && !string.IsNullOrWhiteSpace(manual.RouteId) &&
            (choice.Revision == 0 || choice.Mode == "SelfHosted" && origin.GetLeftPart(UriPartial.Authority) == choice.Origin ||
             choice.Mode == "Official" && (!officialIssuer || origin == PublicRelay)))
            return new(installationId, origin, manual.RouteId, false);

        // A configured OAuth default alone is not consent to publish phone access.
        return choice is { Mode: "Official", Origin: ManagedServiceTrust.OfficialOrigin, Revision: > 0 } && officialIssuer
            ? new(installationId, PublicRelay, $"hq-{installationId:N}", true) : null;
    }
}

/// <summary>
/// Keeps this linked Headquarters attached to the mobile relay. The installation key doubles as the relay route key;
/// a separate TLS key (stored protected with the installation link) is the identity phones pin. On start it publishes
/// the relay binding to C-Sweet so the directory can issue phone tickets. Device enrollment remains separate.
/// </summary>
internal sealed class MobileRelayConnectorService(
    IServiceScopeFactory scopes,
    IOptions<HeadquartersRelayOptions> relayOptions,
    IOptions<HostedAccountOptions> hostedOptions,
    HostedAccountClient client,
    IDataProtectionProvider protection,
    MobileRequestDispatcher dispatcher,
    MobileWebAssets webAssets,
    InstallationLinkSignal linkSignal,
    ILogger<MobileRelayConnectorService> logger) : BackgroundService
{
    private const string TlsKeyProtectionPurpose = "CSweet.InstallationLink.TlsKey.v1";
    private static readonly TimeSpan WaitForLink = TimeSpan.FromSeconds(30);
    internal Func<Uri, string?, IRelayConnection> CreateConnection { get; init; } =
        (origin, authorization) => new SignalRRelayConnection(origin, reconnect: authorization is null, routeAuthorization: authorization);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!hostedOptions.Value.LinkingEnabled) return;
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            using var changed = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, linkSignal.Token);
            var ct = changed.Token;
            try
            {
                try
                {
                    using var identity = await LoadIdentityAsync(ct);
                    if (identity is null)
                    {
                        await Task.Delay(WaitForLink, ct);
                        continue;
                    }
                    var target = identity.Target;
                    using var signer = InstallationKey.Import(identity.InstallationKeyBytes);
                    if (target.Origin.IsLoopback)
                        logger.LogInformation("Loopback relay installation {InstallationId}, public key {Key}.", target.InstallationId, signer.PublicKey);
                    var authorization = target.Automatic
                        ? await client.AuthorizeRelayAsync(target.InstallationId, signer, ct) : null;
                    // Automatic attachments obtain a fresh directory authorization on every reconnect.
                    await using var connector = new HeadquartersRelayConnector(
                        CreateConnection(target.Origin, authorization),
                        target.RouteId, identity.RouteKey, identity.Certificate, _ => true,
                        (tls, channel, token) => SessionAsync(tls, channel, identity, token));
                    await connector.StartAsync(ct);
                    ct.ThrowIfCancellationRequested();
                    if (!await client.PublishRelayAsync(target.InstallationId, signer, target.Origin, target.RouteId,
                            identity.Pin, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ct))
                        throw new InvalidOperationException("The directory already has a newer relay binding.");
                    ct.ThrowIfCancellationRequested();
                    failures = 0;
                    linkSignal.Attached = target;
                    logger.LogInformation("Attached to the mobile relay at {Origin}.", target.Origin);
                    await connector.Ended.WaitAsync(ct);
                }
                catch (Exception error) when (!ct.IsCancellationRequested)
                {
                    failures = Math.Min(failures + 1, 5);
                    logger.LogWarning("Mobile relay setup failed ({Failure}); retrying.", error.GetType().Name);
                }
                finally { linkSignal.Attached = null; }
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(300, 15 * (1 << failures))), ct);
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                // A committed change interrupts both connection setup and backoff. Reload the current choice.
                failures = 0;
            }
        }
    }

    /// <summary>
    /// One phone session: hello with the directory assertion → enrollment state; when the phone is active, its
    /// requests are dispatched one at a time, each re-authorized from the device record.
    /// </summary>
    private async Task SessionAsync(SslStream tls, PhoneChannel channel, RelayIdentity identity, CancellationToken ct)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
        PhoneHello hello;
        using (var first = CancellationTokenSource.CreateLinkedTokenSource(session.Token))
        {
            first.CancelAfter(TimeSpan.FromSeconds(30));
            hello = await HeadquartersHello.ReadHelloAsync(tls, first.Token);
        }

        MobileEnrollmentResult enrollment;
        await using (var scope = scopes.CreateAsyncScope())
            enrollment = await scope.ServiceProvider.GetRequiredService<MobileDeviceService>().EnrollAsync(hello.Assertion, channel.PhonePin, hello.DeviceLabel, session.Token);
        await HeadquartersHello.SendWelcomeAsync(tls, new HeadquartersWelcome("welcome", HeadquartersHello.Protocol, identity.InstallationId,
            identity.DisplayName, channel.PhonePin, enrollment.Enrollment), session.Token);
        if (enrollment.Enrollment != HeadquartersHello.EnrollmentActive) return;

        // Enrolled: API reads go through the dispatcher (re-authorized each time); published web files come from the
        // manifest. The session ends when the phone closes it or after ten idle minutes.
        await HeadquartersTunnelServer.ServeAsync(tls, (request, token) =>
            request.Path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ? dispatcher.DispatchAsync(request, channel.PhonePin, token)
            : request.Method != "GET" ? Task.FromResult(TunnelReply.Empty(StatusCodes.Status405MethodNotAllowed))
            : request.Path == MobileWebAssets.ManifestPath ? Task.FromResult(webAssets.Enabled ? webAssets.Manifest() : TunnelReply.Empty(StatusCodes.Status404NotFound))
            : webAssets.ReadAsync(request.Path, token),
            concurrency: 8, idle: TimeSpan.FromMinutes(10), ct);
    }

    /// <summary>The active link's installation key and TLS key; creates and stores the TLS key on first use.</summary>
    private async Task<RelayIdentity?> LoadIdentityAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var choice = scope.ServiceProvider.GetRequiredService<ConnectionServiceSelectionStore>().Current();
        var link = await db.InstallationLinks.Where(x => x.State == InstallationLinkState.Active).OrderByDescending(x => x.LinkedAt).FirstOrDefaultAsync(ct);
        if (link is null) return null;
        var target = MobileRelayTarget.Resolve(choice, relayOptions.Value, hostedOptions.Value, link.InstallationId);
        if (target is null) return null;
        // Linked to a different C-Sweet service than the one configured now: wait for Settings → C-Sweet account to relink
        // rather than announcing that installation to the wrong issuer.
        if (!InstallationLinkEndpoints.SameIssuer(link.Issuer, hostedOptions.Value.Issuer))
        {
            logger.LogWarning("Linked to {LinkedIssuer} but configured for {Issuer}; link again in Settings → C-Sweet account.", link.Issuer, hostedOptions.Value.Issuer);
            return null;
        }

        var installationKey = protection.CreateProtector(AuthenticationService.InstallationKeyProtectionPurpose)
            .Unprotect(Convert.FromBase64String(link.ProtectedInstallationKey));
        var tlsProtector = protection.CreateProtector(TlsKeyProtectionPurpose);
        var tlsKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (link.ProtectedTlsKey is { Length: > 0 } stored)
        {
            tlsKey.ImportPkcs8PrivateKey(tlsProtector.Unprotect(Convert.FromBase64String(stored)), out _);
        }
        else
        {
            link.ProtectedTlsKey = Convert.ToBase64String(tlsProtector.Protect(tlsKey.ExportPkcs8PrivateKey()));
            link.Revision++;
            await db.SaveChangesAsync(ct);
        }

        var routeKey = ECDsa.Create();
        routeKey.ImportPkcs8PrivateKey(installationKey, out _);
        return new RelayIdentity(target, link.DisplayName, installationKey, routeKey, tlsKey,
            PinnedTls.CreateCertificate(tlsKey, link.DisplayName, TimeSpan.FromDays(365)));
    }

    private sealed class RelayIdentity(MobileRelayTarget target, string displayName, byte[] installationKeyBytes, ECDsa routeKey, ECDsa tlsKey,
        System.Security.Cryptography.X509Certificates.X509Certificate2 certificate) : IDisposable
    {
        public MobileRelayTarget Target { get; } = target;
        public Guid InstallationId => Target.InstallationId;
        public string DisplayName { get; } = displayName;
        public byte[] InstallationKeyBytes { get; } = installationKeyBytes;
        public ECDsa RouteKey { get; } = routeKey;
        public System.Security.Cryptography.X509Certificates.X509Certificate2 Certificate { get; } = certificate;
        public string Pin { get; } = RelayProtocol.Thumbprint(tlsKey);

        public void Dispose()
        {
            RouteKey.Dispose();
            tlsKey.Dispose();
            Certificate.Dispose();
            CryptographicOperations.ZeroMemory(InstallationKeyBytes);
        }
    }
}
