using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Finance;
using CSweet.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.UnitTests;

public sealed partial class BankFeedTests
{
    private const string Access = "https://reader:SECRET@bridge.simplefin.org/simplefin";
    private static string Token(string url) => Convert.ToBase64String(Encoding.UTF8.GetBytes(url));
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Wire(Clock clock) : HttpMessageHandler
    {
        public int Claims, Reads;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string ClaimResult = Access;
        public string Balance = "20";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            Assert.Equal("bridge.simplefin.org", uri.Host);
            Assert.Empty(uri.UserInfo);
            if (request.Method == HttpMethod.Post)
            {
                Claims++;
                Assert.Equal("/simplefin/claim/test", uri.AbsolutePath);
                Assert.Null(request.Headers.Authorization);
                return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(ClaimResult) });
            }
            Reads++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/simplefin/accounts", uri.AbsolutePath);
            Assert.Equal("Basic " + Token("reader:SECRET"), request.Headers.Authorization!.ToString());
            var now = clock.Now.ToUnixTimeSeconds();
            Assert.Equal($"?version=2&start-date={now-89*86400}&end-date={now}", uri.Query);
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent($$"""
                {"accounts":[
                    {"id":"1","conn_id":"first","name":"Operating","balance":"40","available-balance":"{{Balance}}","currency":"USD","balance-date":{{now}},
                     "transactions":[{"id":"t","posted":{{now-2}},"description":"=cmd","amount":"-2.01"},
                        {"id":"t","posted":{{now-2}},"description":"=cmd","amount":"-2.01"},
                        {"id":"p","posted":{{now-1}},"pending":true,"amount":"-100"},
                        {"id":"z","posted":0}]},
                    {"id":"1","conn_id":"second","name":"Private","balance":"150","currency":"EUR","balance-date":{{now}},
                     "transactions":[{"id":"t","posted":{{now-1}},"amount":"25","description":"Private"}]}]}
                """) });
        }
    }

    private readonly Guid org = Guid.NewGuid(), ceo = Guid.NewGuid(), cfo = Guid.NewGuid(), installation = Guid.NewGuid();
    private readonly Clock clock = new();
    private readonly EphemeralDataProtectionProvider protection = new();
    private readonly DbContextOptions<CSweetDbContext> options = new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
    private static ConnectBank Setup => new() { Token = Token("https://bridge.simplefin.org/simplefin/claim/test") };
    private async Task Seed(CSweetDbContext db)
    {
        db.AddRange(new Organization { Id = org },
            new OrganizationUser { Id = ceo, OrganizationId = org },
            new OrganizationUser { Id = cfo, OrganizationId = org, EmployeeType = EmployeeType.Agent, AgentInstallationId = installation },
            new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = org, OrganizationUserId = ceo,
                PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = clock.Now.AddDays(-2) },
            new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = org, OrganizationUserId = cfo,
                PositionKey = LeadershipPositionKeys.ChiefFinancialOfficer, StartsAt = clock.Now.AddDays(-1) });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task ReviewerCanOnlyReadTheCfoSelectionUntilRevokedOrReplaced()
    {
        await using var db = new CSweetDbContext(options);
        await Seed(db);
        var reviewer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, DisplayName = "Preparer",
            EmployeeType = EmployeeType.Agent, AgentInstallationId = Guid.NewGuid() };
        db.Add(reviewer);
        await db.SaveChangesAsync();
        using var client = new HttpClient(new Wire(clock));
        var service = new BankFeedService(db, protection, new(client), clock);
        var settings = await service.ConnectAsync(org, ceo, Setup, default);
        Assert.Equal(reviewer.Id, Assert.Single(settings.Reviewers!).Id);
        var consent = new BankConsent(settings.Revision, cfo, [new(settings.Accounts[0].Key, null)], reviewer.Id);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SelectAsync(org, reviewer.Id, consent, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadAsync(org, reviewer.Id, 0, null, default));
        var shared = await service.SelectAsync(org, ceo, consent, default);
        var contacts = await service.ContactsAsync(org, reviewer.Id, default);
        Assert.Equal(cfo, contacts.OfficerId);
        Assert.Equal(reviewer.Id, contacts.ReviewerId);
        Assert.Equal(ceo, Assert.Single(contacts.ExecutiveIds));
        Assert.Equal((await service.ReadAsync(org, cfo, 0, null, default)).Entries,
            (await service.ReadAsync(org, reviewer.Id, 0, null, default)).Entries);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadAsync(Guid.NewGuid(), reviewer.Id, 0, null, default));
        var removed = await service.SelectAsync(org, ceo, consent with { Revision = shared.Revision, ReviewerId = null }, default);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadAsync(org, reviewer.Id, 0, null, default));
        await service.SelectAsync(org, ceo, consent with { Revision = removed.Revision }, default);
        reviewer.AgentInstallationId = Guid.NewGuid();
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadAsync(org, reviewer.Id, 0, null, default));
        Assert.Null((await service.ContactsAsync(org, cfo, default)).ReviewerId);
    }

    [Fact]
    public async Task GrantIsBoundToBusinessAndAppointedOfficerAndFiltersBrokerAndExport()
    {
        await using var db = new CSweetDbContext(options);
        await Seed(db);
        var wire = new Wire(clock);
        using var client = new HttpClient(wire);
        var service = new BankFeedService(db, protection, new(client), clock);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ConnectAsync(org, cfo, Setup, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ConnectAsync(Guid.NewGuid(), ceo, Setup, default));
        var settings = await service.ConnectAsync(org, ceo, Setup, default);
        Assert.Equal(2, settings.Accounts.Length);
        Assert.Empty((await service.ReadAsync(org, cfo, 0, null, default)).Accounts);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ConnectAsync(org, ceo, Setup, default));
        Assert.Equal(1, wire.Claims);
        var row = await db.Set<BankConnection>().SingleAsync();
        Assert.DoesNotContain("SECRET", row.ProtectedAccess);
        Assert.DoesNotContain("Operating", row.ProtectedFeed);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SelectAsync(org, ceo, new(settings.Revision, cfo, [new("invalid", 10)]), default));
        var grant = new BankConsent(settings.Revision, cfo, [new(settings.Accounts.First().Key, 30)]);
        var shared = await service.SelectAsync(org, ceo, grant, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SelectAsync(org, ceo, grant, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadAsync(Guid.NewGuid(), cfo, 0, null, default));
        var handler = new WorkforcePlatformCapabilityHandler(db, new TestAuditEventWriter(), [], [], banks: service);
        var session = new AgentSession("session", "agent", installation.ToString(), org.ToString(), "runtime", "tick",
            new(new HashSet<string>(), new HashSet<string>(), new HashSet<string> { PlatformCapabilities.FinanceProfileRead }, 1));
        var request = new RequestCapability { RequestId = "bank", Capability = PlatformCapabilities.FinanceProfileRead,
            Payload = JsonPayload.From("""{"bankActivity":true,"offset":0}"""u8.ToArray()) };
        var results = new List<CapabilityResult>();
        await foreach (var response in handler.HandleAsync(session, request, default)) results.Add(response);
        var result = Assert.Single(results);
        Assert.True(result.Succeeded, result.Error);
        var json = result.Payload.ToStringUtf8();
        Assert.DoesNotContain("SECRET", json);
        Assert.DoesNotContain("Private", json);
        var data = JsonSerializer.Deserialize<BankActivity>(json, JsonSerializerOptions.Web)!;
        Assert.Equal(20, Assert.Single(data.Accounts).Available);
        Assert.Equal(-2.01m, Assert.Single(data.Entries).Amount);
        var csv = await service.ExportAsync(org, ceo, shared.Revision, default);
        Assert.Contains("'=cmd", csv);
        Assert.DoesNotContain("Private", csv);
        var removed = await service.SelectAsync(org, ceo, new(shared.Revision, cfo, []), default);
        Assert.Empty((await service.ReadAsync(org, cfo, 0, null, default)).Entries);
        await service.DisconnectAsync(org, ceo, removed.Revision, default);
        Assert.Empty(await db.Set<BankConnection>().ToArrayAsync());
    }

    [Fact]
    public async Task LossOfAppointmentImmediatelyClosesAccessToExistingGrants()
    {
        await using var db = new CSweetDbContext(options);
        await Seed(db);
        using var client = new HttpClient(new Wire(clock));
        var service = new BankFeedService(db, protection, new(client), clock);
        var settings = await service.ConnectAsync(org, ceo, Setup, default);
        var shared = await service.SelectAsync(org, ceo, new(settings.Revision, cfo, [new(settings.Accounts[0].Key, null)]), default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReadAsync(org, cfo, 1, settings.Revision, default));
        Assert.Single((await service.ReadAsync(org, cfo, 0, shared.Revision, default)).Accounts);
        (await db.LeadershipAssignments.SingleAsync(x => x.OrganizationUserId == cfo)).EndsAt = clock.Now;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadAsync(org, cfo, 0, null, default));
        Assert.All((await service.SettingsAsync(org, ceo, default)).Accounts, x => Assert.False(x.Selected));
    }

    [Fact]
    public void PartialFeedSanitizesProviderErrors()
    {
        using var doc = JsonDocument.Parse("""{"accounts":[],"errlist":[{"code":"act.missingdata","msg":"<script>SECRET</script>"}]}""");
        var page = SimpleFinBridge.Normalize(doc.RootElement, clock.Now.AddDays(-89), clock.Now);
        Assert.Contains("Partial", page.Status);
        Assert.DoesNotContain("SECRET", page.Status);
    }

    [Fact]
    public async Task DailyWorkerRestartsWithoutReclaimOrDuplicateAlertAndRevocationStopsReads()
    {
        var wire = new Wire(clock);
        using var client = new HttpClient(wire);
        await using var provider = new ServiceCollection().AddScoped(_ => new CSweetDbContext(options))
            .AddScoped(s => new BankFeedService(s.GetRequiredService<CSweetDbContext>(), protection, new(client), clock))
            .BuildServiceProvider();
        await using (var db = new CSweetDbContext(options))
        {
            await Seed(db);
            var service = new BankFeedService(db, protection, new(client), clock);
            var settings = await service.ConnectAsync(org, ceo, Setup, default);
            await service.SelectAsync(org, ceo, new(settings.Revision, cfo, [new(settings.Accounts[0].Key, 30)]), default);
        }
        async Task Wake() => await new BankSyncWorker(provider.GetRequiredService<IServiceScopeFactory>(), clock,
            NullLogger<BankSyncWorker>.Instance).RunDueAsync(default);
        clock.Now = clock.Now.AddDays(1);
        await Wake();
        await Wake();
        Assert.Equal(1, wire.Claims);
        Assert.Equal(2, wire.Reads);
        await using var check = new CSweetDbContext(options);
        var read = new BankFeedService(check, protection, new(client), clock);
        Assert.Single(await check.UserNotifications.ToListAsync());
        Assert.Single(await check.AgentPlatformEventOutbox.ToListAsync());
        wire.Status = HttpStatusCode.ServiceUnavailable;
        clock.Now = clock.Now.AddDays(1);
        await Wake();
        var stale = await read.ReadAsync(org, cfo, 0, null, default);
        Assert.Contains("Stale", stale.Status);
        Assert.Single(stale.Entries);
        wire.Status = HttpStatusCode.Forbidden;
        clock.Now = clock.Now.AddHours(4);
        await Wake();
        var revoked = await read.ReadAsync(org, cfo, 0, null, default);
        Assert.Equal("Revoked", revoked.Status);
        Assert.Empty(revoked.Accounts);
        Assert.Null((await check.Set<BankConnection>().SingleAsync()).NextAttempt);
        clock.Now = clock.Now.AddDays(2);
        await Wake();
        Assert.Equal(4, wire.Reads);
    }

    [Theory]
    [InlineData("http://bridge.simplefin.org/simplefin/claim/test")]
    [InlineData("https://bridge.simplefin.org.evil.invalid/simplefin/claim/test")]
    [InlineData("https://127.0.0.1/simplefin/claim/test")]
    [InlineData("https://bridge.simplefin.org/simplefin/claim/test?secret=1")]
    public async Task InvalidClaimNeverLeavesHost(string url)
    {
        var wire = new Wire(clock);
        using var client = new HttpClient(wire);
        var error = await Assert.ThrowsAsync<ArgumentException>(() => new SimpleFinBridge(client).ClaimAsync(Token(url), default));
        Assert.DoesNotContain(url, error.Message);
        Assert.Equal(0, wire.Claims);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(302)]
    [InlineData(403)]
    public async Task FailedClaimAndUnsafeAccessAreRedacted(int status)
    {
        var wire = new Wire(clock) { ClaimResult = "https://user:SECRET@other.invalid/simplefin", Status = (HttpStatusCode)status };
        using var client = new HttpClient(wire);
        var error = await Assert.ThrowsAsync<ArgumentException>(() => new SimpleFinBridge(client).ClaimAsync(Setup.Token, default));
        Assert.DoesNotContain("SECRET", error.ToString());
        Assert.Contains("compromised", error.Message);
        Assert.Equal(0, wire.Reads);
    }

    [Fact]
    public async Task PublicDemoSmoke()
    {
        if (Environment.GetEnvironmentVariable("CSWEET_SIMPLEFIN_DEMO") != "1") return;
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ActivityHeadersPropagator = null });
        var html = await client.GetStringAsync("https://beta-bridge.simplefin.org/info/developers");
        var token = Regex.Match(html, @"aHR0cHM6Ly9iZXRhLWJyaWRnZS5zaW1wbGVmaW4ub3JnL3NpbXBsZWZpbi9jbGFpbS9ERU1P[A-Za-z0-9+/=]+").Value;
        Assert.StartsWith("https://beta-bridge.simplefin.org/simplefin/claim/DEMO-", Encoding.UTF8.GetString(Convert.FromBase64String(token)));
        var bridge = new SimpleFinBridge(client);
        var access = await bridge.ClaimAsync(token, default);
        var data = await bridge.FetchAsync(access, DateTimeOffset.UtcNow, default);
        Assert.NotEmpty(data.Accounts);
        Assert.NotEmpty(data.Entries);
    }
}
