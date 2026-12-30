using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Sdk = CSweet.Agent.SDK;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class AgentWorkInboxTests
{
    [Theory]
    [InlineData(Wire.WorkstreamEventNames.DecisionRequestedV1)]
    [InlineData(Wire.WorkstreamEventNames.DecisionDecidedV1)]
    [InlineData(Wire.WorkstreamEventNames.SprintChangedV1)]
    [InlineData(Sdk.AgentCoordinationEvents.TurnRequested)]
    [InlineData("work.execution.run")]
    public async Task Handoff_precedes_attention_at_any_age_then_the_review_can_run(string name)
    {
        await using var db = CreateDb(); var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var installation = Installation(clock.GetUtcNow()); var runtime = Runtime(installation, clock.GetUtcNow());
        db.AddRange(installation, runtime); await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var session = Session(installation, runtime);
        var routine = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Event,
            Sdk.AgentAttentionEvents.ReviewDue, Json("{}"), "routine", clock.GetUtcNow().AddHours(1), sourceId: Guid.NewGuid().ToString("D"));
        clock.Advance(TimeSpan.FromSeconds(1));
        var kind = name == "work.execution.run" ? AgentWorkKind.Capability : AgentWorkKind.Event;
        var urgent = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, kind, name, Json("{}"),
            "urgent", clock.GetUtcNow().AddHours(1), sourceId: Guid.NewGuid().ToString("D"));
        var claim = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        Assert.Equal(urgent.Id, claim.WorkId);
        await inbox.CompleteAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, new(true, Json("{}"), null), default);
        clock.Advance(TimeSpan.FromMinutes(2));
        var next = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, kind, name, Json("{}"),
            "next", clock.GetUtcNow().AddHours(1), sourceId: Guid.NewGuid().ToString("D"));
        var second = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        Assert.Equal(next.Id, second.WorkId);
        await inbox.CompleteAsync(session, second.WorkId, second.Attempt, second.LeaseToken, new(true, Json("{}"), null), default);
        Assert.Equal(routine.Id, (await inbox.ClaimAsync(session, default))!.WorkId);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(240, false)]
    [InlineData(300, true)]
    public async Task DeliveryWakeBacklogDoesNotCrowdOutCoordinationContinuation(int ageSeconds, bool overdue)
    {
        await using var db = CreateDb(); var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var installation = Installation(clock.GetUtcNow()); var runtime = Runtime(installation, clock.GetUtcNow());
        db.AddRange(installation, runtime); await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var hint = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Event,
            CSweet.WorkManagement.Contracts.WorkDeliveryCapabilities.Changed, Json("{}"), "delivery-hint", clock.GetUtcNow().AddHours(1), sourceId: Guid.NewGuid().ToString("D"));
        clock.Advance(TimeSpan.FromSeconds(ageSeconds));
        var continuation = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Event,
            "com.csweet.agent.coordination.turn-requested.v1", Json("{}"), "coordination-continuation", clock.GetUtcNow().AddHours(1), sourceId: Guid.NewGuid().ToString("D"));
        var session = Session(installation, runtime); var claim = (await inbox.ClaimAsync(session, default))!;
        Assert.Equal(overdue ? hint.Id : continuation.Id, claim.WorkId);
        await inbox.CompleteAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, new(true, Json("{}"), null), default);
        Assert.Equal(overdue ? continuation.Id : hint.Id, (await inbox.ClaimAsync(session, default))!.WorkId);
    }

    [Fact]
    public async Task InformationalOwnerReportsDoNotCrowdOutDueDeliveryAndPersonalContinuation()
    {
        await using var db = CreateDb(); var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var installation = Installation(clock.GetUtcNow()); var runtime = Runtime(installation, clock.GetUtcNow());
        db.AddRange(installation, runtime); await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var report = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Event,
            CSweet.Agent.SDK.ProjectHealthEvents.OwnerReportRequested, Json("{}"), "older-report", clock.GetUtcNow().AddHours(1), sourceId: Guid.NewGuid().ToString("D"));
        clock.Advance(TimeSpan.FromSeconds(1));
        var continuation = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Event,
            CSweet.WorkManagement.Contracts.PersonalTodoEvents.Available, Json("{}"), "continuation", clock.GetUtcNow().AddHours(1), sourceId: Guid.NewGuid().ToString("D"));
        var session = Session(installation, runtime); var claim = (await inbox.ClaimAsync(session, default))!;
        Assert.Equal(continuation.Id, claim.WorkId);
        await inbox.CompleteAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, new(true, Json("{}"), null), default);
        Assert.Equal(report.Id, (await inbox.ClaimAsync(session, default))!.WorkId);
    }

    [Theory]
    [InlineData("agent-failure:v1;code=workspace.command.timeout;retryable=true", true)]
    [InlineData("agent-failure:v1;code=agent.unhandled;exceptionType=WorkspaceCommandTimeoutException;retryable=true", true)]
    [InlineData("agent-failure:v1;code=runtime.transport;retryable=true", false)]
    [InlineData("untrusted workspace.command.timeout text", false)]
    public async Task WorkspaceTimeoutFencesRuntimeBeforeBoundedRetry(string error, bool fences)
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var installation = Installation(clock.GetUtcNow()); var runtime = Runtime(installation, clock.GetUtcNow());
        db.AddRange(installation, runtime); await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var work = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Capability,
            "example.execute.v1", Json("{}"), "command-timeout", clock.GetUtcNow().AddHours(1));
        var session = Session(installation, runtime);
        var claim = (await inbox.ClaimAsync(session, default))!;
        await inbox.FailAsync(session, work.Id, claim.Attempt, claim.LeaseToken, error, default);
        Assert.Equal(AgentWorkStatus.Pending, work.Status);
        Assert.NotNull((await db.AgentWorkAttempts.SingleAsync()).FinishedAt);
        Assert.Equal(0, work.RequestedMemoryMb); Assert.Equal(0, work.ResourceReplacementCount);
        Assert.Equal(fences ? AgentRuntimeStatus.Stopping : AgentRuntimeStatus.Queued, runtime.Status);
        if (!fences) return;
        Assert.Single(db.AgentRuntimeEvents.Where(x => x.Status == AgentRuntimeStatus.Stopping));
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Null(await inbox.ClaimAsync(session, default));
        Assert.Equal(1, work.AttemptCount);
        runtime.TransitionTo(AgentRuntimeStatus.Cancelled, clock.GetUtcNow());
        var replacement = Runtime(installation, clock.GetUtcNow()); db.Add(replacement); await db.SaveChangesAsync();
        Assert.NotNull(await inbox.ClaimAsync(Session(installation, replacement), default));
        Assert.Equal(2, work.AttemptCount);
    }

    [Fact]
    public async Task Tool_progress_has_room_beyond_legacy_budget_but_remains_bounded()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var installation = Installation(now); var runtime = Runtime(installation, now);
        db.AddRange(installation, runtime); await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), TimeProvider.System);
        var session = Session(installation, runtime);
        var work = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Capability,
            "example.execute.v1", Json("{}"), "progress-budget", now.AddHours(1));
        var claim = await inbox.ClaimAsync(session, default);
        Assert.NotNull(claim);
        var attempt = await db.AgentWorkAttempts.SingleAsync();
        attempt.LastProgressSequence = 1000; await db.SaveChangesAsync();
        await inbox.AppendProgressAsync(session, work.Id, claim.Attempt, claim.LeaseToken, 1001, Json("{}"), default);
        attempt.LastProgressSequence = 4095; await db.SaveChangesAsync();
        await inbox.AppendProgressAsync(session, work.Id, claim.Attempt, claim.LeaseToken, 4096, Json("{}"), default);
        // Past the retention bound the report still succeeds and confirms the attempt; only the record is dropped.
        await inbox.AppendProgressAsync(session, work.Id, claim.Attempt, claim.LeaseToken, 4097, Json("{}"), default);
        Assert.Equal(4097, attempt.LastProgressSequence);
        Assert.Equal(2, await db.AgentWorkProgress.CountAsync());
        Assert.DoesNotContain(await db.AgentWorkProgress.Select(x => x.Sequence).ToListAsync(), x => x > 4096);
    }

    [Fact]
    public async Task A_lost_or_resent_progress_report_never_blocks_later_reports()
    {
        // QFN Games, 2026-11-11: one lost report made every later report fail with
        // "strictly monotonic without gaps", the next model call failed and the ticket was blocked.
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var installation = Installation(now); var runtime = Runtime(installation, now);
        db.AddRange(installation, runtime); await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), TimeProvider.System);
        var session = Session(installation, runtime);
        var work = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Capability,
            "example.execute.v1", Json("{}"), "progress-gap", now.AddHours(1));
        var claim = await inbox.ClaimAsync(session, default);
        Assert.NotNull(claim);

        await inbox.AppendProgressAsync(session, work.Id, claim.Attempt, claim.LeaseToken, 1, Json("""{"n":1}"""), default);
        // Report 2 was lost; 3 is still accepted.
        await inbox.AppendProgressAsync(session, work.Id, claim.Attempt, claim.LeaseToken, 3, Json("""{"n":3}"""), default);
        // A resend of an accepted report succeeds without a second record.
        await inbox.AppendProgressAsync(session, work.Id, claim.Attempt, claim.LeaseToken, 3, Json("""{"n":3}"""), default);
        await inbox.AppendProgressAsync(session, work.Id, claim.Attempt, claim.LeaseToken, 2, Json("""{"n":2}"""), default);
        await inbox.AppendProgressAsync(session, work.Id, claim.Attempt, claim.LeaseToken, 4, Json("""{"n":4}"""), default);

        Assert.Equal(new long[] { 1, 3, 4 }, await db.AgentWorkProgress.OrderBy(x => x.Sequence).Select(x => x.Sequence).ToArrayAsync());
        Assert.Equal(4, (await db.AgentWorkAttempts.SingleAsync()).LastProgressSequence);
        await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.AppendProgressAsync(
            session, work.Id, claim.Attempt, claim.LeaseToken, 0, Json("{}"), default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdleShutdownFencesClaimsWithoutConsumingPendingWork(bool completed)
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var installation = Installation(now);
        var runtime = Runtime(installation, now);
        runtime.TransitionTo(AgentRuntimeStatus.Stopping, now, "On-demand runtime idle timeout elapsed.");
        if (completed) runtime.TransitionTo(AgentRuntimeStatus.Cancelled, now);
        db.AddRange(installation, runtime);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), TimeProvider.System);
        var work = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Event,
            "example.event.v1", Json("{}"), "idle-fence", now.AddHours(1), sourceId: Guid.NewGuid().ToString("D"));

        Assert.Null(await inbox.ClaimAsync(Session(installation, runtime), default));

        Assert.Equal(AgentWorkStatus.Pending, work.Status);
        Assert.Equal(0, work.AttemptCount);
        Assert.Empty(await db.AgentWorkAttempts.ToListAsync());
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public async Task TicketFeedbackUsesStageRecoveryBudgetWhenSingleInboxAttemptIsExhausted(int stageBudget, bool retry)
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var installation = Installation(clock.GetUtcNow()); var runtime = Runtime(installation, clock.GetUtcNow());
        var org = Guid.NewGuid(); installation.BusinessId = org.ToString("D");
        var board = new CSweet.Domain.WorkManagement.WorkBoard { Id = Guid.NewGuid(), OrganizationId = org,
            Kind = CSweet.Domain.WorkManagement.WorkBoardKind.Standard };
        var ticket = new CSweet.Domain.Core.WorkTask { Id = Guid.NewGuid(), OrganizationId = org, Board = board,
            Kind = CSweet.Domain.Core.WorkItemKind.Task, Status = CSweet.Domain.Core.WorkTaskStatus.Running };
        var policy = new CSweet.Domain.WorkManagement.WorkOrchestrationPolicyRevision { Id = Guid.NewGuid(),
            OrganizationId = org, BoardId = board.Id, Stages = [new() { Id = Guid.NewGuid(), Key = "specialist", MaximumAttempts = stageBudget }] };
        var sprint = new CSweet.Domain.WorkManagement.WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = org,
            BoardId = board.Id, PolicyRevisionId = policy.Id, Status = CSweet.Domain.WorkManagement.WorkSprintExecutionStatus.Active };
        var item = new CSweet.Domain.WorkManagement.WorkItemExecution { Id = Guid.NewGuid(), WorkItem = ticket,
            SprintExecution = sprint, CurrentStageKey = "specialist" };
        var stage = new CSweet.Domain.WorkManagement.WorkStageExecution { Id = Guid.NewGuid(), ItemExecution = item,
            StageKey = "specialist", AgentInstallationId = installation.Id, Status = CSweet.Domain.WorkManagement.WorkStageExecutionStatus.Dispatching };
        db.AddRange(installation, runtime, ticket, policy, sprint, item, stage); await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var work = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Event,
            "example.event.v1", Json("{}"), "stage-budget", clock.GetUtcNow().AddHours(1), maximumAttempts: 1,
            sourceType: "WorkStageExecution", sourceId: stage.Id.ToString("D"));
        db.WorkExecutionAttempts.Add(new() { Id = Guid.NewGuid(), StageExecution = stage, AgentWorkItemId = work.Id,
            Status = CSweet.Domain.WorkManagement.WorkExecutionAttemptStatus.Pending });
        await db.SaveChangesAsync();
        var session = Session(installation, runtime);
        var claim = (await inbox.ClaimAsync(session, default))!;
        await inbox.FailAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, "agent-failure:v1;code=runtime.transport;retryable=true", default);
        Assert.Equal(AgentWorkStatus.DeadLetter, (await inbox.ReadStateAsync(work.Id, default)).Status);
        var body = Assert.Single(db.WorkItemComments).Body;
        Assert.Equal(retry, body.Contains("try again automatically"));
        Assert.DoesNotContain("saved", body);
        Assert.Equal(!retry, body.Contains("needs attention before"));
    }

    [Fact]
    public async Task RepeatedTicketFailureAfterClaimReleaseStopsInboxRetries()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var installation = Installation(clock.GetUtcNow());
        var organizationId = Guid.NewGuid();
        installation.BusinessId = organizationId.ToString();
        var runtime = Runtime(installation, clock.GetUtcNow());
        var eventId = Guid.NewGuid();
        var board = new CSweet.Domain.WorkManagement.WorkBoard
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId,
            Kind = CSweet.Domain.WorkManagement.WorkBoardKind.Personal
        };
        var ticket = new CSweet.Domain.Core.WorkTask
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, Board = board, BoardId = board.Id,
            Kind = CSweet.Domain.Core.WorkItemKind.Task,
            AssignedAgentInstallationId = installation.Id, Status = CSweet.Domain.Core.WorkTaskStatus.Running
        };
        db.AddRange(installation, runtime, ticket);
        CSweet.Infrastructure.WorkManagement.AgentTicketFeedback.RecordClaim(db, ticket, installation.Id, eventId, clock.GetUtcNow());
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Event,
            CSweet.WorkManagement.Contracts.PersonalTodoEvents.Available, Json("{}"), "ticket-failure",
            clock.GetUtcNow().AddHours(1), maximumAttempts: 5, sourceId: eventId.ToString());
        var session = Session(installation, runtime);
        var first = (await inbox.ClaimAsync(session, default))!;
        const string error = "agent-failure:v1;code=runtime.transport;retryable=true";
        await inbox.FailAsync(session, first.WorkId, first.Attempt, first.LeaseToken, error, default);
        Assert.Equal(AgentWorkStatus.Pending, (await inbox.ReadStateAsync(first.WorkId, default)).Status);
        clock.Advance(TimeSpan.FromSeconds(10));
        var second = (await inbox.ClaimAsync(session, default))!;
        await inbox.FailAsync(session, second.WorkId, second.Attempt, second.LeaseToken, error, default);
        Assert.Equal(AgentWorkStatus.DeadLetter, (await inbox.ReadStateAsync(first.WorkId, default)).Status);
        Assert.Equal(CSweet.Domain.Core.WorkTaskStatus.Blocked, ticket.Status);
        Assert.Equal(2, await db.WorkItemComments.CountAsync());
        Assert.Null(await inbox.ClaimAsync(session, default));
    }

    [Theory]
    [InlineData("active")]
    [InlineData("expired")]
    [InlineData("blocked")]
    [InlineData("other-event")]
    [InlineData("other-owner")]
    [InlineData("other-tenant")]
    [InlineData("concurrent-edit")]
    [InlineData("concurrent-block")]
    [Trait("Category", "AgentHarness")]
    public async Task RuntimeRenewalKeepsOnlyItsLivePersonalClaimAlive(string scenario)
    {
        var databaseName = Guid.NewGuid().ToString("N");
        var databaseRoot = new InMemoryDatabaseRoot();
        var race = new BeforeRenewalSave();
        await using var db = CreateDb(databaseName, databaseRoot, race);
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var installation = Installation(clock.GetUtcNow());
        var organizationId = Guid.NewGuid();
        installation.BusinessId = organizationId.ToString("D");
        var runtime = Runtime(installation, clock.GetUtcNow());
        var eventId = Guid.NewGuid();
        var owner = new CSweet.Domain.Core.OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, IsActive = true,
            AgentInstallationId = scenario == "other-owner" ? Guid.NewGuid() : installation.Id
        };
        var board = new CSweet.Domain.WorkManagement.WorkBoard
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId,
            Kind = CSweet.Domain.WorkManagement.WorkBoardKind.Personal, OwnerOrganizationUserId = owner.Id
        };
        var task = new CSweet.Domain.Core.WorkTask
        {
            Id = Guid.NewGuid(), OrganizationId = scenario == "other-tenant" ? Guid.NewGuid() : organizationId,
            Board = board, BoardId = board.Id, Revision = 17,
            Status = scenario == "blocked" ? CSweet.Domain.Core.WorkTaskStatus.Blocked : CSweet.Domain.Core.WorkTaskStatus.Running,
            ClaimEventId = scenario == "other-event" ? Guid.NewGuid() : eventId,
            ClaimExpiresAt = clock.GetUtcNow().AddMinutes(scenario == "expired" ? -1 : 5)
        };
        var originalExpiry = task.ClaimExpiresAt;
        db.AddRange(installation, runtime, owner, board, task);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Event,
            CSweet.WorkManagement.Contracts.PersonalTodoEvents.Available, Json("{}"), "personal-renewal",
            clock.GetUtcNow().AddHours(1), sourceId: eventId.ToString("D"));
        var session = Session(installation, runtime);
        var work = (await inbox.ClaimAsync(session, default))!;

        var competingEdit = scenario is "concurrent-edit" or "concurrent-block";
        if (competingEdit)
        {
            race.BeforeNextSave = async () =>
            {
                await using var editor = CreateDb(databaseName, databaseRoot);
                var edited = await editor.CoreWorkTasks.SingleAsync(x => x.Id == task.Id);
                edited.Title = "Updated during heartbeat";
                edited.Revision++;
                if (scenario == "concurrent-block") edited.Status = CSweet.Domain.Core.WorkTaskStatus.Blocked;
                await editor.SaveChangesAsync();
            };
        }
        var agentRuntime = new Sdk.AgentTestRuntime().RegisterCapability<Wire.ClaimPersonalTodoItemRequest, Wire.PersonalTodoClaim>(
            Wire.PersonalTodoCapabilities.Claim, async (request, ct) =>
            {
                Assert.Equal(eventId, request.EventId);
                // Keep the callback in flight while the host renews its real inbox lease.
                for (var i = 0; i < 12; i++)
                {
                    clock.Advance(TimeSpan.FromSeconds(30));
                    await inbox.RenewAsync(session, work.WorkId, work.Attempt, work.LeaseToken, ct);
                }
                return new(null);
            });
        var host = new AgentTestHost(new RenewingWorker(), agentRuntime, businessId: session.OrganizationId,
            installationId: installation.Id.ToString());
        var delivered = await host.DeliverEventAsync(work.Name, work.Payload, work.EventId);
        Assert.True(delivered.Succeeded, delivered.Error);
        await using var check = CreateDb(databaseName, databaseRoot);
        var stored = await check.CoreWorkTasks.SingleAsync(x => x.Id == task.Id);
        Assert.Equal(competingEdit ? 18 : 17, stored.Revision);
        if (competingEdit) Assert.Equal("Updated during heartbeat", stored.Title);
        if (scenario == "concurrent-block") Assert.Equal(CSweet.Domain.Core.WorkTaskStatus.Blocked, stored.Status);
        Assert.Equal(scenario is "active" or "concurrent-edit" ? clock.GetUtcNow().AddMinutes(5) : originalExpiry, stored.ClaimExpiresAt);
        var attempt = Assert.Single(await check.AgentWorkAttempts.ToListAsync());
        Assert.Equal(runtime.Id, attempt.RuntimeInstanceId);
        Assert.Equal(clock.GetUtcNow(), attempt.LastConfirmedAt);
        await inbox.CancelAsync(work.WorkId, "Stopped", default);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            inbox.RenewAsync(session, work.WorkId, work.Attempt, work.LeaseToken, default));
    }

    private sealed class RenewingWorker : Sdk.CSweetAgentBase
    {
        public override string AgentId => "com.example.agent";
        public override string Version => "1.0.0";
    }

    private sealed class BeforeRenewalSave : SaveChangesInterceptor
    {
        public Func<Task>? BeforeNextSave { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (BeforeNextSave is { } edit)
            {
                BeforeNextSave = null;
                await edit();
            }
            return result;
        }
    }

    [Fact]
    public async Task QueuedOrdinaryWorkCannotBeClaimedAfterSetupBecomesRequired()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var installation = Installation(now);
        var runtime = Runtime(installation, now);
        db.AddRange(installation, runtime); await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), TimeProvider.System);
        var work = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Capability,
            "example.execute.v1", Json("""{"companyData":"restricted"}"""), "queued-before-disconnect", now.AddHours(1));
        installation.SetupState = PluginSetupState.ConnectionRequired;
        await db.SaveChangesAsync();
        Assert.Null(await inbox.ClaimAsync(Session(installation, runtime), default));
        Assert.Equal(AgentWorkStatus.Pending, work.Status);
        Assert.Equal(0, work.AttemptCount);
    }

    [Fact]
    public async Task ExistingIdempotencyKeyDoesNotBypassTenantAuthorization()
    {
        await using var db = CreateDb();
        var installation = Installation(DateTimeOffset.UtcNow);
        db.Add(installation); await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), TimeProvider.System);
        await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Capability,
            "example.execute.v1", Json("{}"), "existing", DateTimeOffset.UtcNow.AddHours(1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.EnqueueAsync("another-tenant", installation.Id,
            AgentWorkKind.Capability, "example.execute.v1", Json("{}"), "existing", DateTimeOffset.UtcNow.AddHours(1)));
    }

    [Fact]
    public async Task NeedsSetup_AllowsOnlyDeclaredBootstrapCallbacksFromSetupSource()
    {
        await using var db = CreateDb();
        var installation = Installation(DateTimeOffset.UtcNow);
        installation.SetupState = PluginSetupState.NeedsSetup;
        var package = new AgentPackageVersion
        {
            Id = installation.PackageVersionId,
            AgentId = "com.example.setup",
            Version = "1.0.0",
            ManifestJson = """{"provides":[{"name":"example.setup.discover.v1","riskClass":"bootstrap"}]}"""
        };
        db.AddRange(package, installation);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), TimeProvider.System);

        await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.EnqueueAsync(
            installation.BusinessId, installation.Id, AgentWorkKind.Capability, "example.execute.v1",
            Json("{}"), "normal", DateTimeOffset.UtcNow.AddMinutes(1), sourceType: "plugin-setup"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.EnqueueAsync(
            installation.BusinessId, installation.Id, AgentWorkKind.Capability, "example.setup.discover.v1",
            Json("{}"), "wrong-source", DateTimeOffset.UtcNow.AddMinutes(1), sourceType: "management-api"));

        var accepted = await inbox.EnqueueAsync(installation.BusinessId, installation.Id,
            AgentWorkKind.Capability, "example.setup.discover.v1", Json("{}"), "bootstrap",
            DateTimeOffset.UtcNow.AddMinutes(1), sourceType: "plugin-setup");

        Assert.Equal("example.setup.discover.v1", accepted.Name);
    }

    [Fact]
    public async Task EnqueueAsync_IsIdempotentOnlyForIdenticalContent()
    {
        await using var db = CreateDb();
        var installation = new AgentInstallation
        {
            Id = Guid.NewGuid(),
            InstallationKey = Guid.NewGuid(),
            PackageVersionId = Guid.NewGuid(),
            BusinessId = "organization-1",
            IsEnabled = true,
            RevisionStatus = PluginRevisionStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        db.AgentInstallations.Add(installation);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(
            db,
            new EphemeralDataProtectionProvider(),
            TimeProvider.System);
        var deadline = DateTimeOffset.UtcNow.AddMinutes(5);

        var first = await inbox.EnqueueAsync(
            installation.BusinessId,
            installation.Id,
            AgentWorkKind.Capability,
            "example.execute.v1",
            Json("""{"value":1}"""),
            "same-key",
            deadline);
        var duplicate = await inbox.EnqueueAsync(
            installation.BusinessId,
            installation.Id,
            AgentWorkKind.Capability,
            "example.execute.v1",
            Json("""{"value":1}"""),
            "same-key",
            deadline);

        Assert.Equal(first.Id, duplicate.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.EnqueueAsync(
            installation.BusinessId,
            installation.Id,
            AgentWorkKind.Capability,
            "example.execute.v1",
            Json("""{"value":2}"""),
            "same-key",
            deadline));
    }

    [Fact]
    public async Task EnqueueAsync_RejectsEventWorkWithoutStableEventIdentity()
    {
        await using var db = CreateDb();
        var installation = Installation(DateTimeOffset.UtcNow);
        db.Add(installation);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(
            db,
            new EphemeralDataProtectionProvider(),
            TimeProvider.System);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            inbox.EnqueueAsync(
                installation.BusinessId,
                installation.Id,
                AgentWorkKind.Event,
                "example.event.v1",
                Json("{}"),
                "missing-event-id",
                DateTimeOffset.UtcNow.AddMinutes(5)));

        Assert.Contains("originating event ID", exception.Message, StringComparison.Ordinal);

        var firstEventId = Guid.NewGuid();
        var deadline = DateTimeOffset.UtcNow.AddMinutes(5);
        _ = await inbox.EnqueueAsync(
            installation.BusinessId,
            installation.Id,
            AgentWorkKind.Event,
            "example.event.v1",
            Json("{}"),
            "stable-event",
            deadline,
            sourceId: firstEventId.ToString("D"));
        _ = await inbox.EnqueueAsync(
            installation.BusinessId,
            installation.Id,
            AgentWorkKind.Event,
            "example.event.v1",
            Json("{}"),
            "stable-event",
            deadline,
            sourceId: firstEventId.ToString("D"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            inbox.EnqueueAsync(
                installation.BusinessId,
                installation.Id,
                AgentWorkKind.Event,
                "example.event.v1",
                Json("{}"),
                "stable-event",
                deadline,
                sourceId: Guid.NewGuid().ToString("D")));
    }

    [Fact]
    public async Task Lease_RejectsForgeryStalenessAndConflictingCompletion()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = CreateDb();
        var installation = Installation(clock.GetUtcNow());
        var runtime = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(),
            TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = clock.GetUtcNow(),
            RuntimeDeadlineAt = clock.GetUtcNow().AddMinutes(10)
        };
        db.AddRange(installation, runtime);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var session = new McpAgentSession
        {
            Id = Guid.NewGuid(),
            RuntimeInstanceId = runtime.Id,
            TickId = runtime.TickId,
            AgentInstallationId = installation.Id,
            OrganizationId = installation.BusinessId
        };
        var item = await inbox.EnqueueAsync(
            installation.BusinessId,
            installation.Id,
            AgentWorkKind.Capability,
            "example.execute.v1",
            Json("""{"value":1}"""),
            "lease-test",
            clock.GetUtcNow().AddMinutes(5));
        var claimed = await inbox.ClaimAsync(session, CancellationToken.None);
        Assert.NotNull(claimed);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => inbox.RenewAsync(
            session, item.Id, claimed!.Attempt, "forged", CancellationToken.None));
        await inbox.AppendProgressAsync(
            session, item.Id, claimed.Attempt, claimed.LeaseToken, 1,
            Json("""{"stage":"one"}"""), CancellationToken.None);
        // A gap after a lost report is accepted; progress never blocks work.
        await inbox.AppendProgressAsync(
            session, item.Id, claimed.Attempt, claimed.LeaseToken, 3,
            Json("""{"stage":"gap"}"""), CancellationToken.None);

        var success = new AgentWorkCompletion(true, Json("""{"ok":true}"""), null);
        await inbox.CompleteAsync(
            session, item.Id, claimed.Attempt, claimed.LeaseToken, success, CancellationToken.None);
        await inbox.CompleteAsync(
            session, item.Id, claimed.Attempt, claimed.LeaseToken, success, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.CompleteAsync(
            session, item.Id, claimed.Attempt, claimed.LeaseToken,
            new AgentWorkCompletion(true, Json("""{"ok":false}"""), null),
            CancellationToken.None));
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public async Task Lease_ExpiresAfterThreeMinutes()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = CreateDb();
        var installation = Installation(clock.GetUtcNow());
        var runtime = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(), TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = clock.GetUtcNow()
        };
        db.AddRange(installation, runtime);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var session = new McpAgentSession
        {
            Id = Guid.NewGuid(), RuntimeInstanceId = runtime.Id, TickId = runtime.TickId,
            AgentInstallationId = installation.Id, OrganizationId = installation.BusinessId
        };
        var eventId = Guid.NewGuid();
        await inbox.EnqueueAsync(
            installation.BusinessId, installation.Id, AgentWorkKind.Event, "example.event.v1",
            Json("{}"), "expiry-test", clock.GetUtcNow().AddMinutes(5),
            sourceId: eventId.ToString("D"));
        var claimed = await inbox.ClaimAsync(session, CancellationToken.None);
        Assert.NotNull(claimed);
        Assert.Equal(eventId, claimed.EventId);
        Assert.NotEqual(claimed.WorkId, claimed.EventId);

        clock.Advance(TimeSpan.FromMinutes(3).Add(TimeSpan.FromSeconds(1)));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => inbox.RenewAsync(
            session, claimed!.WorkId, claimed.Attempt, claimed.LeaseToken, CancellationToken.None));
        Assert.Null(await inbox.ClaimAsync(session, default)); // settle the expired generation
        db.ChangeTracker.Clear();
        var resumed = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        Assert.Equal(claimed.WorkId, resumed.WorkId);
        Assert.Equal(2, resumed.Attempt);
        Assert.NotEqual(claimed.LeaseToken, resumed.LeaseToken);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => inbox.RenewAsync(
            session, claimed.WorkId, claimed.Attempt, claimed.LeaseToken, default));
        Assert.Single(await db.AgentWorkAttempts.Where(a => a.FinishedAt == null).ToListAsync());
    }

    [Fact]
    public async Task Progress_ExtendsTheActiveLease()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = CreateDb();
        var installation = Installation(clock.GetUtcNow());
        var runtime = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(), TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = clock.GetUtcNow()
        };
        db.AddRange(installation, runtime);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var session = new McpAgentSession
        {
            Id = Guid.NewGuid(), RuntimeInstanceId = runtime.Id, TickId = runtime.TickId,
            AgentInstallationId = installation.Id, OrganizationId = installation.BusinessId
        };
        await inbox.EnqueueAsync(
            installation.BusinessId, installation.Id, AgentWorkKind.Event, "example.event.v1",
            Json("{}"), "progress-renewal-test", clock.GetUtcNow().AddMinutes(10),
            sourceId: Guid.NewGuid().ToString("D"));
        var claimed = Assert.IsType<ClaimedAgentWork>(
            await inbox.ClaimAsync(session, CancellationToken.None));

        clock.Advance(TimeSpan.FromMinutes(2));
        await inbox.AppendProgressAsync(
            session, claimed.WorkId, claimed.Attempt, claimed.LeaseToken, 1,
            Json("""{"stage":"working"}"""), CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(2));

        var renewedUntil = await inbox.RenewAsync(
            session, claimed.WorkId, claimed.Attempt, claimed.LeaseToken, CancellationToken.None);
        Assert.Equal(clock.GetUtcNow().Add(AgentWorkInbox.LeaseDuration), renewedUntil);
    }

    [Fact]
    public async Task ClaimAsync_DeadLettersPendingWorkWhoseDeadlineElapsed()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = CreateDb();
        var installation = Installation(clock.GetUtcNow());
        var runtime = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(),
            TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = clock.GetUtcNow()
        };
        db.AddRange(installation, runtime);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var session = new McpAgentSession
        {
            Id = Guid.NewGuid(),
            RuntimeInstanceId = runtime.Id,
            TickId = runtime.TickId,
            AgentInstallationId = installation.Id,
            OrganizationId = installation.BusinessId
        };
        var item = await inbox.EnqueueAsync(
            installation.BusinessId,
            installation.Id,
            AgentWorkKind.Capability,
            "agent.configuration.update.v1",
            Json("{}"),
            "expired-pending",
            clock.GetUtcNow().AddSeconds(5));

        clock.Advance(TimeSpan.FromSeconds(6));

        Assert.Null(await inbox.ClaimAsync(session, CancellationToken.None));
        db.ChangeTracker.Clear();
        var expired = await db.AgentWorkItems.SingleAsync(x => x.Id == item.Id);
        Assert.Equal(AgentWorkStatus.DeadLetter, expired.Status);
        Assert.Contains("deadline elapsed", expired.LastError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ClaimAsync_DoesNotRequeueAnotherInstallationsExpiredLease()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = CreateDb();
        var firstInstallation = Installation(clock.GetUtcNow());
        var secondInstallation = Installation(clock.GetUtcNow());
        var firstRuntime = Runtime(firstInstallation, clock.GetUtcNow());
        var secondRuntime = Runtime(secondInstallation, clock.GetUtcNow());
        db.AddRange(firstInstallation, secondInstallation, firstRuntime, secondRuntime);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var secondSession = Session(secondInstallation, secondRuntime);
        var item = await inbox.EnqueueAsync(
            secondInstallation.BusinessId,
            secondInstallation.Id,
            AgentWorkKind.Capability,
            "example.execute.v1",
            Json("{}"),
            "second-installation-work",
            clock.GetUtcNow().AddMinutes(10));
        Assert.NotNull(await inbox.ClaimAsync(secondSession, CancellationToken.None));

        clock.Advance(AgentWorkInbox.LeaseDuration.Add(TimeSpan.FromSeconds(1)));

        Assert.Null(await inbox.ClaimAsync(
            Session(firstInstallation, firstRuntime),
            CancellationToken.None));
        db.ChangeTracker.Clear();
        var unchanged = await db.AgentWorkItems
            .Include(x => x.Attempts)
            .SingleAsync(x => x.Id == item.Id);
        Assert.Equal(AgentWorkStatus.Leased, unchanged.Status);
        Assert.Null(Assert.Single(unchanged.Attempts).FinishedAt);
    }

    [Fact]
    public async Task ClaimAsync_ConcurrentSessionsLeaseAnItemExactlyOnce()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var databaseName = Guid.NewGuid().ToString("N");
        var databaseRoot = new InMemoryDatabaseRoot();
        var protection = new EphemeralDataProtectionProvider();
        var installation = Installation(clock.GetUtcNow());
        var firstRuntime = Runtime(installation, clock.GetUtcNow());
        var secondRuntime = Runtime(installation, clock.GetUtcNow());
        await using (var seedDb = CreateDb(databaseName, databaseRoot))
        {
            seedDb.AddRange(installation, firstRuntime, secondRuntime);
            await seedDb.SaveChangesAsync();
            var seedInbox = new AgentWorkInbox(seedDb, protection, clock);
            await seedInbox.EnqueueAsync(
                installation.BusinessId,
                installation.Id,
                AgentWorkKind.Capability,
                "example.execute.v1",
                Json("{}"),
                "concurrent-claim",
                clock.GetUtcNow().AddMinutes(10));
        }

        await using var firstDb = CreateDb(databaseName, databaseRoot);
        await using var secondDb = CreateDb(databaseName, databaseRoot);
        var claims = await Task.WhenAll(
            new AgentWorkInbox(firstDb, protection, clock).ClaimAsync(
                Session(installation, firstRuntime), CancellationToken.None),
            new AgentWorkInbox(secondDb, protection, clock).ClaimAsync(
                Session(installation, secondRuntime), CancellationToken.None));

        Assert.Single(claims, x => x is not null);
        Assert.Single(claims, x => x is null);
        await using var verificationDb = CreateDb(databaseName, databaseRoot);
        Assert.Equal(1, await verificationDb.AgentWorkAttempts.CountAsync());
    }

    [Fact]
    public async Task CancelBySourceAsync_CancelsEveryActiveAttemptForTheTurn()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = CreateDb();
        var installation = Installation(clock.GetUtcNow());
        var runtime = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(), TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = clock.GetUtcNow()
        };
        db.AddRange(installation, runtime);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var session = new McpAgentSession
        {
            Id = Guid.NewGuid(), RuntimeInstanceId = runtime.Id, TickId = runtime.TickId,
            AgentInstallationId = installation.Id, OrganizationId = installation.BusinessId
        };
        var turnId = Guid.NewGuid();
        var item = await inbox.EnqueueAsync(
            installation.BusinessId, installation.Id, AgentWorkKind.Event, "example.event.v1",
            Json("{}"), "cancel-by-source", clock.GetUtcNow().AddMinutes(5),
            sourceType: "test-turn", sourceId: turnId.ToString("D"));
        Assert.NotNull(await inbox.ClaimAsync(session, CancellationToken.None));

        var cancelled = await inbox.CancelBySourceAsync(
            "test-turn", turnId.ToString("D"), "Stopped by user.");

        Assert.Equal(1, cancelled);
        db.ChangeTracker.Clear();
        var stored = await db.AgentWorkItems.Include(x => x.Attempts).SingleAsync(x => x.Id == item.Id);
        Assert.Equal(AgentWorkStatus.Cancelled, stored.Status);
        Assert.Equal("Stopped by user.", stored.LastError);
        Assert.All(stored.Attempts, x =>
        {
            Assert.NotNull(x.FinishedAt);
            Assert.Equal("cancelled", x.Error);
        });
    }

    private static CSweetDbContext CreateDb() => new(
        new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private static CSweetDbContext CreateDb(string databaseName, InMemoryDatabaseRoot databaseRoot, params IInterceptor[] interceptors) => new(
        new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(databaseName, databaseRoot)
            .AddInterceptors(interceptors)
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    [Theory]
    [InlineData("agent-failure:v1;code=capability.failed;retryable=false;diagnosticId=test", true)]
    [InlineData("agent-failure:v1;code=runtime.transport;retryable=true;diagnosticId=test", false)]
    [InlineData("legacy transport error", false)]
    public async Task ExplicitPermanentFailureStopsAfterFirstAttempt(string error, bool terminal)
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var installation = Installation(clock.GetUtcNow());
        var runtime = Runtime(installation, clock.GetUtcNow());
        db.AddRange(installation, runtime); await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Event,
            "example.event.v1", Json("{}"), "permanent-failure", clock.GetUtcNow().AddHours(1), sourceId: Guid.NewGuid().ToString("D"));
        var session = Session(installation, runtime);
        var claim = (await inbox.ClaimAsync(session, default))!;
        await inbox.FailAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, error, default);
        Assert.Equal(terminal ? AgentWorkStatus.DeadLetter : AgentWorkStatus.Pending, (await db.AgentWorkItems.SingleAsync()).Status);
        Assert.Equal(1, (await db.AgentWorkItems.SingleAsync()).AttemptCount);
    }
    private static JsonElement Json(string value) =>
        JsonDocument.Parse(value).RootElement.Clone();

    private static AgentInstallation Installation(DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        InstallationKey = Guid.NewGuid(),
        PackageVersionId = Guid.NewGuid(),
        BusinessId = "organization-1",
        IsEnabled = true,
        RevisionStatus = PluginRevisionStatus.Active,
        CreatedAt = now,
        UpdatedAt = now
    };

    private static AgentRuntimeInstance Runtime(AgentInstallation installation, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        TickId = Guid.NewGuid(),
        AgentInstallationId = installation.Id,
        QueuedAt = now,
        RuntimeDeadlineAt = now.AddMinutes(30)
    };

    private static McpAgentSession Session(
        AgentInstallation installation,
        AgentRuntimeInstance runtime) => new()
    {
        Id = Guid.NewGuid(),
        RuntimeInstanceId = runtime.Id,
        TickId = runtime.TickId,
        AgentInstallationId = installation.Id,
        OrganizationId = installation.BusinessId
    };

    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan duration) => _utcNow = _utcNow.Add(duration);
    }
}
