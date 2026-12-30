using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.AgentHost.Broker;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class McpAgentSessionServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlatformTokenBudgetsReachRuntimeOnlyWhenDeclaredByTheAgent(bool declared)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Package.ManifestJson = JsonSerializer.Serialize(new {
            requires = new[] { new { name = CSweet.Agent.SDK.PlatformCapabilities.LlmChatStream } },
            configuration = declared
                ? new[] { new { key = "maxContextWindowTokens", type = "number" }, new { key = "maxOutputTokens", type = "number" } }
                : Array.Empty<object>()
        });
        await fixture.Db.SaveChangesAsync();
        var issue = await fixture.EstablishAsync();
        Assert.Equal(declared, issue.Configuration!.Settings.ContainsKey(AgentTokenBudget.ContextKey));
        Assert.Equal(declared, issue.Configuration.Settings.ContainsKey(AgentTokenBudget.OutputKey));
        Assert.Contains("llmModel", issue.Configuration.Settings.Keys);
        var effective = await new AgentInstallationConfigurationService(fixture.Db, new TestAuditEventWriter())
            .ResolveInstallationAsync(fixture.Installation.Id);
        Assert.Equal(128000, AgentTokenBudget.ResolveOutput(effective.Settings));
        Assert.Equal(256000, effective.Settings[AgentTokenBudget.ContextKey].GetInt32());
    }

    [Theory]
    [InlineData("valid", true)]
    [InlineData("wrong-token", false)]
    [InlineData("revoked", false)]
    [InlineData("expired", false)]
    [InlineData("changed-grant", false)]
    [InlineData("header-only", false)]
    public async Task IngressLimit_ExemptsOnlyAuthenticatedCurrentSessions(string scenario, bool exempt)
    {
        await using var fixture = await Fixture.CreateAsync();
        var issue = await fixture.EstablishAsync();
        if (scenario == "revoked")
            (await fixture.Db.McpAgentSessions.SingleAsync()).RevokedAt = fixture.Clock.GetUtcNow();
        if (scenario == "expired") fixture.Clock.Advance(TimeSpan.FromDays(1));
        if (scenario == "changed-grant") fixture.Installation.Grant!.GrantRevision++;
        await fixture.Db.SaveChangesAsync();
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        http.Request.Headers["Mcp-Session-Id"] = issue.Session.SessionId;
        if (scenario != "header-only")
            http.Request.Headers.Authorization = "Bearer " + (scenario == "wrong-token" ? "invalid" : issue.AccessToken);
        await McpIngressPolicy.AuthenticateAsync(http, fixture.Service);
        using var limiter = System.Threading.RateLimiting.PartitionedRateLimiter.Create<Microsoft.AspNetCore.Http.HttpContext, string>(
            new McpIngressPolicy().GetPartition);
        for (var i = 0; i < 240; i++)
        {
            using var lease = limiter.AttemptAcquire(http);
            Assert.True(lease.IsAcquired);
        }
        using var overflow = limiter.AttemptAcquire(http);
        Assert.Equal(exempt, overflow.IsAcquired);
        // Forging a different header cannot reset anonymous ingress accounting.
        http.Request.Headers["Mcp-Session-Id"] = Guid.NewGuid().ToString();
        await McpIngressPolicy.AuthenticateAsync(http, fixture.Service);
        if (!exempt)
        {
            using var forged = limiter.AttemptAcquire(http);
            Assert.False(forged.IsAcquired);
        }
    }

    [Fact]
    public async Task EstablishAndRotate_StoreOnlyHashesAndExpireTheOverlapToken()
    {
        await using var fixture = await Fixture.CreateAsync();

        var issue = await fixture.Service.EstablishAsync(
            fixture.WorkloadToken,
            fixture.Runtime.Id,
            fixture.Runtime.TickId,
            fixture.Installation.Id,
            fixture.Installation.BusinessId,
            fixture.Package.AgentId,
            fixture.Package.Version,
            CancellationToken.None);

        var persisted = Assert.Single(fixture.Db.McpAgentSessions);
        Assert.DoesNotContain(issue.AccessToken, persisted.AccessTokenHash, StringComparison.Ordinal);
        Assert.NotNull(issue.Configuration);
        Assert.Equal("1", issue.Configuration.SchemaVersion);
        Assert.Equal(
            "configured-model",
            issue.Configuration.Settings["llmModel"].GetString());
        Assert.NotNull(await fixture.Service.AuthenticateAsync(
            issue.AccessToken, issue.Session.SessionId, CancellationToken.None));

        var rotated = await fixture.Service.RenewAsync(issue.Session, CancellationToken.None);
        Assert.NotEqual(issue.AccessToken, rotated.AccessToken);
        Assert.NotNull(await fixture.Service.AuthenticateAsync(
            issue.AccessToken, issue.Session.SessionId, CancellationToken.None));

        fixture.Clock.Advance(TimeSpan.FromSeconds(31));

        Assert.Null(await fixture.Service.AuthenticateAsync(
            issue.AccessToken, issue.Session.SessionId, CancellationToken.None));
        Assert.NotNull(await fixture.Service.AuthenticateAsync(
            rotated.AccessToken, rotated.Session.SessionId, CancellationToken.None));
    }

    [Fact]
    public async Task Authenticate_ImmediatelyRejectsChangedGrantOrPackageDigest()
    {
        await using var fixture = await Fixture.CreateAsync();
        var issue = await fixture.EstablishAsync();

        fixture.Installation.Grant!.GrantRevision++;
        await fixture.Db.SaveChangesAsync();

        Assert.Null(await fixture.Service.AuthenticateAsync(
            issue.AccessToken, issue.Session.SessionId, CancellationToken.None));

        fixture.Installation.Grant.GrantRevision--;
        fixture.Package.PackageDigest = new string('b', 64);
        await fixture.Db.SaveChangesAsync();

        Assert.Null(await fixture.Service.AuthenticateAsync(
            issue.AccessToken, issue.Session.SessionId, CancellationToken.None));
    }

    [Theory]
    [InlineData(AgentWorkStatus.DeadLetter, -5, true)]
    [InlineData(AgentWorkStatus.Pending, -5, true)]
    [InlineData(AgentWorkStatus.Leased, 0, true)]
    [InlineData(AgentWorkStatus.Pending, 5, false)]
    [InlineData(AgentWorkStatus.Leased, 5, false)]
    public async Task Establish_ReplacesOnlyUnclaimableConfigurationWork(AgentWorkStatus status, int minutes, bool replace)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Installation.SetupState = PluginSetupState.Ready;
        fixture.Installation.DesiredConfigurationRevision = 1;
        fixture.Installation.AppliedConfigurationRevision = 0;
        fixture.Installation.ConfigurationSyncStatus = AgentConfigurationSyncStatus.Refreshing;
        fixture.Db.AgentWorkItems.Add(new AgentWorkItem
        {
            Id = Guid.NewGuid(),
            OrganizationId = fixture.Installation.BusinessId,
            AgentInstallationId = fixture.Installation.Id,
            Kind = AgentWorkKind.ConfigurationUpdate,
            Name = "configuration.update",
            ProtectedPayload = [1],
            PayloadHash = "prior",
            CorrelationId = Guid.NewGuid().ToString("N"),
            SourceType = "configuration-control-plane",
            SourceId = "1",
            IdempotencyKey = $"configuration:{fixture.Installation.Id:N}:1",
            Status = status,
            AvailableAt = fixture.Clock.GetUtcNow().AddMinutes(-10),
            DeadlineAt = fixture.Clock.GetUtcNow().AddMinutes(minutes),
            CreatedAt = fixture.Clock.GetUtcNow().AddMinutes(-10),
            CompletedAt = status == AgentWorkStatus.DeadLetter ? fixture.Clock.GetUtcNow().AddMinutes(-5) : null
        });
        await fixture.Db.SaveChangesAsync();

        await fixture.EstablishAsync();

        var work = await fixture.Db.AgentWorkItems
            .Where(x => x.Kind == AgentWorkKind.ConfigurationUpdate)
            .OrderBy(x => x.CreatedAt)
            .ToListAsync();
        Assert.Equal(replace ? 2 : 1, work.Count);
        Assert.Equal(status, work[0].Status);
        if (!replace) return;
        Assert.Equal(AgentWorkStatus.Pending, work[1].Status);
        Assert.Contains($"runtime:{fixture.Runtime.Id:N}", work[1].IdempotencyKey, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Establish_RejectsAReplayedOrIncorrectWorkloadIdentity()
    {
        await using var fixture = await Fixture.CreateAsync();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            fixture.Service.EstablishAsync(
                "wrong-token",
                fixture.Runtime.Id,
                fixture.Runtime.TickId,
                fixture.Installation.Id,
                fixture.Installation.BusinessId,
                fixture.Package.AgentId,
                fixture.Package.Version,
                CancellationToken.None));
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        private Fixture(
            CSweetDbContext db,
            AgentPackageVersion package,
            AgentInstallation installation,
            AgentRuntimeInstance runtime,
            MutableTimeProvider clock,
            string workloadToken)
        {
            Db = db;
            Package = package;
            Installation = installation;
            Runtime = runtime;
            Clock = clock;
            WorkloadToken = workloadToken;
            Service = new McpAgentSessionService(
                db,
                new AgentEmployeeIdentityResolver(db),
                new AgentRuntimeSignalService(db),
                new AgentInstallationConfigurationService(db, new TestAuditEventWriter()),
                new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock),
                clock);
        }

        public CSweetDbContext Db { get; }
        public AgentPackageVersion Package { get; }
        public AgentInstallation Installation { get; }
        public AgentRuntimeInstance Runtime { get; }
        public MutableTimeProvider Clock { get; }
        public string WorkloadToken { get; }
        public McpAgentSessionService Service { get; }

        public Task<McpSessionIssue> EstablishAsync() =>
            Service.EstablishAsync(
                WorkloadToken,
                Runtime.Id,
                Runtime.TickId,
                Installation.Id,
                Installation.BusinessId,
                Package.AgentId,
                Package.Version,
                CancellationToken.None);

        public static async Task<Fixture> CreateAsync()
        {
            var db = new CSweetDbContext(
                new DbContextOptionsBuilder<CSweetDbContext>()
                    .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                    .Options);
            var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
            var source = new AgentPackageSource
            {
                Id = Guid.NewGuid(),
                RepositoryUrl = "https://github.com/example/agent",
                Host = "github.com",
                RepositoryOwner = "example",
                RepositoryName = "agent",
                DefaultBranch = "main",
                CreatedAt = clock.GetUtcNow(),
                UpdatedAt = clock.GetUtcNow()
            };
            var package = new AgentPackageVersion
            {
                Id = Guid.NewGuid(),
                PackageSourceId = source.Id,
                PackageSource = source,
                CommitSha = new string('1', 40),
                ManifestDigest = new string('a', 64),
                PackageDigest = new string('a', 64),
                ManifestJson = "{}",
                ManifestFileName = "csweet-plugin.json",
                AgentId = "com.example.agent",
                AgentName = "Example",
                Version = "1.0.0",
                PublisherId = "com.example",
                PublisherName = "Example",
                RuntimeType = "dotnet-project",
                Status = AgentPackageVersionStatus.Built,
                ImportedAt = clock.GetUtcNow()
            };
            var installation = new AgentInstallation
            {
                Id = Guid.NewGuid(),
                InstallationKey = Guid.NewGuid(),
                PackageVersionId = package.Id,
                PackageVersion = package,
                BusinessId = "organization-1",
                IsEnabled = true,
                RevisionStatus = PluginRevisionStatus.Active,
                CreatedAt = clock.GetUtcNow(),
                UpdatedAt = clock.GetUtcNow(),
                Grant = new AgentInstallationGrant
                {
                    Id = Guid.NewGuid(),
                    ProvidedCapabilitiesJson = "[]",
                    RequiredCapabilitiesJson = "[]",
                    EventSubscriptionsJson = "[]",
                    NetworkAccessJson = "[]",
                    ResourceLimitsJson = "{}",
                    GrantRevision = 1,
                    ApprovedAt = clock.GetUtcNow()
                },
                Schedule = new AgentSchedule
                {
                    Id = Guid.NewGuid(),
                    IsEnabled = true,
                    MaxRuntimeSeconds = 600
                },
                Configuration = new AgentInstallationConfiguration
                {
                    Id = Guid.NewGuid(),
                    SchemaVersion = "1",
                    SettingsJson = JsonSerializer.Serialize(new
                    {
                        llmProviderId = Guid.NewGuid().ToString("D"),
                        llmModel = "configured-model"
                    }),
                    CreatedAt = clock.GetUtcNow(),
                    UpdatedAt = clock.GetUtcNow()
                }
            };
            installation.Grant.AgentInstallationId = installation.Id;
            installation.Schedule.AgentInstallationId = installation.Id;
            installation.Configuration.AgentInstallationId = installation.Id;
            var workloadToken = "workload-token-" + Guid.NewGuid().ToString("N");
            var runtime = new AgentRuntimeInstance
            {
                Id = Guid.NewGuid(),
                TickId = Guid.NewGuid(),
                AgentInstallationId = installation.Id,
                AgentInstallation = installation,
                BrokerTokenHash = Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(workloadToken))),
                QueuedAt = clock.GetUtcNow(),
                RuntimeDeadlineAt = clock.GetUtcNow().AddMinutes(10)
            };
            runtime.TransitionTo(AgentRuntimeStatus.Starting, clock.GetUtcNow());
            runtime.TransitionTo(AgentRuntimeStatus.WaitingForMcpSession, clock.GetUtcNow());
            db.AddRange(source, package, installation, runtime);
            await db.SaveChangesAsync();
            return new Fixture(db, package, installation, runtime, clock, workloadToken);
        }

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    internal sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan duration) => _utcNow = _utcNow.Add(duration);
    }
}
