using CSweet.Application.Setup;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.ServiceDefaults;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Text.Json;
using Sdk = CSweet.Agent.SDK;

namespace CSweet.UnitTests;

public sealed partial class AgentRuntimeManagerTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public async Task DisconnectedMcpClaimBeforeBenchmarkCheckLeavesWorkForNextClaim()
    {
        using var disconnect = new CancellationTokenSource();
        var interrupt = new DisconnectAfterInstallationRead(disconnect);
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).AddInterceptors(interrupt)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
        var installation = await SeedAsync(db, Guid.NewGuid().ToString(), due: false);
        var runtime = RunningInstance(installation.Id);
        var session = SessionFor(runtime, installation, DateTimeOffset.UtcNow.AddMinutes(10));
        db.AddRange(runtime, session);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), TimeProvider.System);
        var eventId = Guid.NewGuid();
        var work = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Event, "test.reconnect",
            JsonSerializer.SerializeToElement(new { }), "cancelled-claim", DateTimeOffset.UtcNow.AddHours(1), sourceId: eventId.ToString());
        var caller = new AgentSession(session.Id.ToString(), installation.PackageVersion!.AgentId, installation.Id.ToString(),
            session.OrganizationId, runtime.Id.ToString(), runtime.TickId.ToString(),
            new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), new HashSet<string>(), session.GrantRevision));
        var request = JsonSerializer.SerializeToElement(new { method = "csweet/work/claim", @params = new { waitSeconds = 0 } });
        var audit = new TestAuditEventWriter();
        IResult? reply = null;
        var boundary = new RequestAbortedMiddleware(async http =>
        {
            reply = await McpGatewayEndpoints.ClaimAsync(null, request, caller, inbox, audit, http.RequestAborted);
        });
        var abandoned = new DefaultHttpContext { RequestAborted = disconnect.Token };
        interrupt.Armed = true;
        await boundary.InvokeAsync(abandoned);
        Assert.Equal(StatusCodes.Status499ClientClosedRequest, abandoned.Response.StatusCode);
        Assert.Null(reply);
        Assert.Empty(await db.AgentWorkAttempts.ToListAsync());
        Assert.Equal(AgentWorkStatus.Pending, (await inbox.ReadStateAsync(work.Id, default)).Status);

        await boundary.InvokeAsync(new DefaultHttpContext());
        var envelope = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(reply).Value);
        var lease = envelope.GetProperty("result").GetProperty("work");
        var attempt = Assert.Single(await db.AgentWorkAttempts.ToListAsync());
        Assert.Equal(runtime.Id, attempt.RuntimeInstanceId);
        Assert.Equal(work.Id, lease.GetProperty("workId").GetGuid());
        var agent = new ReconnectedWorker();
        var host = new AgentTestHost(agent, new Sdk.AgentTestRuntime(), businessId: session.OrganizationId,
            installationId: installation.Id.ToString());
        var delivered = await host.DeliverEventAsync(lease.GetProperty("name").GetString()!, lease.GetProperty("payload"),
            lease.GetProperty("eventId").GetGuid());
        Assert.True(delivered.Succeeded, delivered.Error);
        Assert.Equal(eventId, agent.Received);
        await inbox.CompleteAsync(session, work.Id, lease.GetProperty("attempt").GetInt32(), lease.GetProperty("leaseToken").GetString()!,
            new(true, null, null), default);
        Assert.Equal(AgentWorkStatus.Completed, (await inbox.ReadStateAsync(work.Id, default)).Status);
    }

    private sealed class DisconnectAfterInstallationRead(CancellationTokenSource disconnect) : IMaterializationInterceptor
    {
        public bool Armed { get; set; }
        public object InitializedInstance(MaterializationInterceptionData data, object entity)
        {
            if (Armed && entity is AgentInstallation)
            {
                Armed = false;
                disconnect.Cancel();
            }
            return entity;
        }
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task RetiredRuntimeStartsFreshIdentityForExpiredDurableWork()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        var old = RunningInstance(installation.Id);
        old.BrokerTokenHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("old-used-boot-token")));
        old.ProviderInstanceId = "lost-vm";
        var session = SessionFor(old, installation, DateTimeOffset.UtcNow.AddMinutes(10));
        db.AddRange(old, session);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), TimeProvider.System);
        var eventId = Guid.NewGuid();
        var work = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Event,
            "test.reconnect", JsonSerializer.SerializeToElement(new { }), "pending-event",
            DateTimeOffset.UtcNow.AddHours(1), sourceId: eventId.ToString());
        var original = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        (await db.AgentWorkAttempts.SingleAsync()).LeaseExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();
        var provider = new FakeRunner
        {
            ConfirmStop = false,
            InspectStatus = new(new("test-vm", old.Id, "lost-vm", CSweet.Office.Contracts.Workloads.WorkloadKind.Runtime),
                IsolationWorkloadState.Stopped, IsolationTerminationReason.ProviderFailure, null, null, null, null, null)
        };
        var manager = CreateManager(db, provider);
        Assert.Equal(0, await manager.EnsurePendingOnDemandRuntimesAsync());

        await manager.ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.Failed, old.Status);
        Assert.NotNull(session.RevokedAt);
        Assert.Equal(1, await manager.EnsurePendingOnDemandRuntimesAsync());
        Assert.Equal(0, await manager.EnsurePendingOnDemandRuntimesAsync());
        await manager.ReconcileAsync();
        var start = Assert.Single(provider.Starts);
        Assert.NotEqual(old.Id, start.RuntimeInstanceId);
        Assert.NotEqual(old.TickId, start.TickId);
        Assert.NotEqual("old-used-boot-token", start.WorkloadToken);
        var replacement = await db.AgentRuntimeInstances.SingleAsync(x => x.Id == start.RuntimeInstanceId);
        Assert.Equal(AgentRuntimeStatus.WaitingForMcpSession, replacement.Status);
        await new AgentRuntimeSignalService(db).RecordMcpSessionEstablishedAsync(start.RuntimeInstanceId,
            start.TickId, start.InstallationId, start.WorkloadToken);
        Assert.Equal(AgentRuntimeStatus.Running, replacement.Status);
        Assert.Equal(AgentWorkStatus.Leased, work.Status); // Only the inbox may recover/claim the saved work.
        var newSession = SessionFor(replacement, installation, DateTimeOffset.UtcNow.AddMinutes(10));
        // A claim may only requeue the expired attempt. The next claim can see the committed work.
        var claimed = await inbox.ClaimAsync(newSession, default) ?? await inbox.ClaimAsync(newSession, default);
        var retry = Assert.IsType<ClaimedAgentWork>(claimed);
        Assert.Equal(work.Id, retry.WorkId);
        Assert.NotEqual(original.LeaseToken, retry.LeaseToken);
        Assert.Equal(eventId, retry.EventId);
        var agent = new ReconnectedWorker();
        var host = new AgentTestHost(agent, new Sdk.AgentTestRuntime(), businessId: installation.BusinessId,
            installationId: installation.Id.ToString());
        var delivered = await host.DeliverEventAsync(retry.Name, retry.Payload, retry.EventId);
        Assert.True(delivered.Succeeded, delivered.Error);
        Assert.Equal(eventId, agent.Received);
        await inbox.CompleteAsync(newSession, retry.WorkId, retry.Attempt, retry.LeaseToken, new(true, null, null), default);
        Assert.Equal(AgentWorkStatus.Completed, (await inbox.ReadStateAsync(work.Id, default)).Status);
        Assert.Null(await inbox.ClaimAsync(newSession, default));
    }

    private sealed class ReconnectedWorker : Sdk.CSweetAgentBase
    {
        public override string AgentId => "com.example.agent";
        public override string Version => "1.0.0";
        public Guid Received { get; private set; }
        public override Task HandleEventAsync(Sdk.AgentEventEnvelope envelope, Sdk.AgentRuntimeContext context, CancellationToken ct)
        {
            Received = envelope.EventId;
            return Task.CompletedTask;
        }
    }
}
