using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.Application.Setup;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Sdk = CSweet.Agent.SDK;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class AgentRuntimeManagerTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("global", false)]
    [InlineData("business", false)]
    [InlineData("office", false)]
    [InlineData("office", true)]
    public async Task Coordination_handoff_claims_the_released_slot_before_routine_reviews(string limit, bool delayedStop)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var db = new CSweetDbContext(options);
        var (donor, waiting, placeholder) = await SeedCapacityPressureAsync(db, businessLimit: limit == "business");
        db.Remove(placeholder);
        var review = await SeedAsync(db, due: false);
        review.Schedule!.ActivationMode = ActivationMode.OnDemand;
        var routine = CapacityWork(review.Id);
        routine.Kind = AgentWorkKind.Event;
        routine.Name = Sdk.AgentAttentionEvents.ReviewDue;
        routine.AvailableAt = waiting.QueuedAt.AddMinutes(-6);
        var competitor = new AgentRuntimeInstance { Id = Guid.NewGuid(), TickId = Guid.NewGuid(),
            AgentInstallationId = review.Id, QueuedAt = routine.AvailableAt };
        db.AddRange(competitor, routine);
        if (limit == "office")
        {
            var settings = await db.AgentRuntimeGlobalSettings.SingleAsync();
            settings.GlobalMaxActiveWorkloads = 10;
            var pool = Guid.NewGuid();
            settings.DefaultRuntimeExecutionPoolId = pool;
            db.Add(new ExecutionWorkloadAssignment { Id = Guid.NewGuid(), AgentRuntimeInstanceId = donor.Id,
                ExecutionPoolId = pool, WorkloadKind = ExecutionWorkloadKind.Runtime, Status = ExecutionAssignmentStatus.Running });
        }
        await db.SaveChangesAsync();
        var protection = new EphemeralDataProtectionProvider();
        var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
        var eventId = Guid.NewGuid();
        var request = new Sdk.AgentCoordinationTurnRequest(Guid.NewGuid(), 1, 1, "Next increment",
            "Review the proposed scope", ["Return an estimate"],
            new(Guid.NewGuid(), waiting.AgentInstallationId, "Specialist", "Reviewer"),
            new(Guid.NewGuid(), donor.AgentInstallationId, "Planner", "Manager"), false, []);
        var payload = JsonSerializer.SerializeToElement(request, JsonSerializerOptions.Web);
        var deadline = DateTimeOffset.UtcNow.AddHours(1);
        Task<AgentWorkItem> Enqueue(AgentWorkInbox target) => target.EnqueueAsync("business-1", waiting.AgentInstallationId,
            AgentWorkKind.Event, Sdk.AgentCoordinationEvents.TurnRequested, payload, "coordination-turn", deadline,
            sourceId: eventId.ToString());
        var turn = await Enqueue(inbox);
        var runner = SingleSlotRunner(db, donor.Id, !delayedStop);
        await CreateManager(db, runner).ReconcileAsync();
        if (limit == "office")
        {
            Assert.DoesNotContain(waiting.Events, e => e.Status == AgentRuntimeStatus.Stopping);
            Assert.Equal(delayedStop ? 0 : 1, waiting.Events.Count(e => e.Status == AgentRuntimeStatus.Starting));
            Assert.False(await db.AgentRuntimeEvents.AnyAsync(e => e.AgentRuntimeInstanceId == competitor.Id &&
                (e.Status == AgentRuntimeStatus.Starting || e.Status == AgentRuntimeStatus.Stopping)));
        }
        if (delayedStop)
        {
            Assert.Empty(runner.Starts);
            Assert.Equal(AgentRuntimeStatus.Stopping, donor.Status);
            // The competing installation also gets project work while teardown is pending.
            db.Add(CapacityWork(review.Id));
            Assert.Single(donor.Events, e => e.Status == AgentRuntimeStatus.Stopping).OccurredAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }
        else
        {
            Assert.Equal(waiting.Id, Assert.Single(runner.Starts).RuntimeInstanceId);
        }

        await using var restarted = new CSweetDbContext(options);
        var resumed = new AgentWorkInbox(restarted, protection, TimeProvider.System);
        Assert.Equal(turn.Id, (await Enqueue(resumed)).Id);
        if (delayedStop)
        {
            runner = SingleSlotRunner(restarted, donor.Id, true);
            await CreateManager(restarted, runner).ReconcileAsync();
        }
        var start = Assert.Single(runner.Starts);
        Assert.Equal(waiting.Id, start.RuntimeInstanceId);
        Assert.Equal(AgentRuntimeStatus.Queued, (await restarted.AgentRuntimeInstances.SingleAsync(x => x.Id == competitor.Id)).Status);
        Assert.Equal(0, (await restarted.AgentWorkItems.SingleAsync(x => x.Id == routine.Id)).AttemptCount);
        await new AgentRuntimeSignalService(restarted).RecordMcpSessionEstablishedAsync(start.RuntimeInstanceId,
            start.TickId, start.InstallationId, start.WorkloadToken);
        var active = await restarted.AgentRuntimeInstances.Include(x => x.AgentInstallation)!.ThenInclude(x => x!.PackageVersion)
            .SingleAsync(x => x.Id == waiting.Id);
        var session = SessionFor(active, active.AgentInstallation!, deadline);
        var lease = Assert.IsType<ClaimedAgentWork>(await resumed.ClaimAsync(session, default));
        Assert.Equal(turn.Id, lease.WorkId);
        Assert.Equal(eventId, lease.EventId);
        await DeliverEstimateAsync(session, request, lease, deadline);
        await resumed.CompleteAsync(session, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, null, null), default);
        Assert.Equal(AgentWorkStatus.Completed, (await Enqueue(resumed)).Status);
        Assert.Null(await resumed.ClaimAsync(session, default));
        var attempt = Assert.Single(await restarted.AgentWorkAttempts.ToListAsync());
        Assert.Equal(waiting.Id, attempt.RuntimeInstanceId);
        Assert.Equal(turn.Id, attempt.AgentWorkItemId);
    }

    private static async Task<Sdk.RespondToAgentCoordinationRequest> DeliverEstimateAsync(McpAgentSession session, Sdk.AgentCoordinationTurnRequest request,
        ClaimedAgentWork lease, DateTimeOffset deadline)
    {
        var replies = new List<Sdk.RespondToAgentCoordinationRequest>();
        var platform = new Sdk.AgentTestRuntime().RegisterCapability<Sdk.RespondToAgentCoordinationRequest, Sdk.AgentCoordinationSession>(
            Sdk.CommunicationCapabilities.CoordinationRespond, (reply, _) =>
            {
                replies.Add(reply);
                return Task.FromResult(new Sdk.AgentCoordinationSession(reply.SessionId, Guid.NewGuid(), Guid.Empty,
                    Guid.Empty, Guid.Empty, request.Counterpart, request.Self, request.Subject, request.Objective,
                    request.SuccessCriteria, "Active", 2, 2, request.Counterpart.OrganizationUserId, false, null,
                    deadline.AddHours(-1), DateTimeOffset.UtcNow, []));
            });
        var host = new AgentTestHost(new PlanningWorker(), platform, businessId: session.OrganizationId,
            installationId: session.AgentInstallationId.ToString());
        var result = await host.DeliverEventAsync(lease.Name, lease.Payload, lease.EventId);
        Assert.True(result.Succeeded, result.Error);
        var response = Assert.Single(replies);
        Assert.Equal(request.SessionId, response.SessionId);
        Assert.Equal(request.TurnOrdinal, response.ExpectedTurnOrdinal);
        Assert.Equal("Two days for Next increment", response.Content);
        return response;
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Slow_coordination_reply_uses_the_original_runtime_ahead_of_an_aged_review(bool alreadyClaimed)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var db = new CSweetDbContext(options);
        var (planner, reviewer, review) = await SeedCapacityPressureAsync(db);
        var plannerSession = await db.McpAgentSessions.SingleAsync();
        var now = DateTimeOffset.UtcNow;
        var deadline = now.AddMinutes(10);
        review.Kind = AgentWorkKind.Event;
        review.Name = Sdk.ManagementEvents.ReviewDue;
        reviewer.QueuedAt = review.AvailableAt = now.AddMinutes(-6);
        var peer = await SeedAsync(db, due: false);
        peer.Schedule!.ActivationMode = ActivationMode.OnDemand;
        var specialist = RunningInstance(peer.Id);
        var peerSession = SessionFor(specialist, peer, deadline);
        db.AddRange(specialist, peerSession);
        (await db.AgentRuntimeGlobalSettings.SingleAsync()).GlobalMaxActiveWorkloads = 2;
        await db.SaveChangesAsync();
        var protection = new EphemeralDataProtectionProvider();
        var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
        var background = await inbox.EnqueueAsync(peer.BusinessId, peer.Id, AgentWorkKind.Event,
            Wire.WorkDeliveryCapabilities.Changed, JsonSerializer.SerializeToElement(new { }),
            "delivery-hint", deadline, sourceId: Guid.NewGuid().ToString());
        background.AvailableAt = background.CreatedAt = now.AddMinutes(-4);
        var request = new Sdk.AgentCoordinationTurnRequest(Guid.NewGuid(), 1, 1, "Next increment",
            "Estimate the next ticket", ["Return an estimate"],
            new(Guid.NewGuid(), peer.Id, "Specialist", "Engineer"),
            new(Guid.NewGuid(), planner.AgentInstallationId, "Planner", "Manager"), false, []);
        var turn = await inbox.EnqueueAsync(peer.BusinessId, peer.Id, AgentWorkKind.Event,
            Sdk.AgentCoordinationEvents.TurnRequested, JsonSerializer.SerializeToElement(request, JsonSerializerOptions.Web),
            "estimate", deadline, sourceId: Guid.NewGuid().ToString());
        var coordination = new CSweet.Domain.Communications.AgentCoordinationSession
        {
            Id = request.SessionId, InitiatorInstallationId = planner.AgentInstallationId,
            TargetInstallationId = peer.Id, CurrentAgentWorkItemId = turn.Id, UpdatedAt = now.AddSeconds(-92)
        };
        db.Add(coordination);
        await db.SaveChangesAsync();
        var estimate = alreadyClaimed ? await inbox.ClaimAsync(peerSession, default) : null;
        var runner = new FakeRunner();
        await CreateManager(db, runner).ReconcileAsync();
        Assert.Empty(runner.Stops);
        estimate ??= await inbox.ClaimAsync(peerSession, default);
        Assert.Equal(turn.Id, estimate!.WorkId);
        var response = await DeliverEstimateAsync(peerSession, request, estimate, deadline);
        await inbox.CompleteAsync(peerSession, turn.Id, estimate.Attempt, estimate.LeaseToken, new(true, null, null), default);
        var reply = request with { Self = request.Counterpart, Counterpart = request.Self, ExpectedRevision = 2,
            TurnOrdinal = 2, Transcript = [new(Guid.NewGuid(), 1, request.Self.OrganizationUserId,
                response.Disposition, response.Content, now)] };
        var eventId = Guid.NewGuid();
        Task<AgentWorkItem> Send(AgentWorkInbox target) => target.EnqueueAsync(peer.BusinessId, planner.AgentInstallationId,
            AgentWorkKind.Event, Sdk.AgentCoordinationEvents.TurnRequested,
            JsonSerializer.SerializeToElement(reply, JsonSerializerOptions.Web), response.IdempotencyKey,
            deadline, sourceId: eventId.ToString());
        coordination.CurrentAgentWorkItemId = (await Send(inbox)).Id;
        coordination.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        await using var restarted = new CSweetDbContext(options);
        var resumed = new AgentWorkInbox(restarted, protection, TimeProvider.System);
        Assert.Equal(coordination.CurrentAgentWorkItemId, (await Send(resumed)).Id);
        await CreateManager(restarted, runner).ReconcileAsync();
        Assert.Empty(runner.Starts);
        Assert.Empty(runner.Stops);
        var lease = Assert.IsType<ClaimedAgentWork>(await resumed.ClaimAsync(plannerSession, default));
        Assert.Equal(coordination.CurrentAgentWorkItemId, lease.WorkId);
        Assert.Equal(response.Content, Assert.Single(lease.Payload.Deserialize<Sdk.AgentCoordinationTurnRequest>(
            JsonSerializerOptions.Web)!.Transcript).Content);
        await DeliverEstimateAsync(plannerSession, reply, lease, deadline);
        await resumed.CompleteAsync(plannerSession, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, null, null), default);
        Assert.Equal(AgentWorkStatus.Completed, (await Send(resumed)).Status);
        Assert.Equal(planner.Id, (await restarted.AgentWorkAttempts.SingleAsync(a => a.AgentWorkItemId == lease.WorkId)).RuntimeInstanceId);
        Assert.Equal(0, (await restarted.AgentWorkItems.SingleAsync(w => w.Id == review.Id)).AttemptCount);
        Assert.Equal(background.Id, (await resumed.ClaimAsync(peerSession, default))!.WorkId);
    }

    private static FakeRunner SingleSlotRunner(CSweetDbContext db, Guid donorId, bool confirmStop)
    {
        var admitted = false;
        return new FakeRunner { ConfirmStop = confirmStop, HasSlot = async () =>
        {
            if (admitted || !await db.AgentRuntimeInstances.AnyAsync(r => r.Id == donorId && r.Status == AgentRuntimeStatus.Cancelled))
                return false;
            admitted = true;
            return true;
        }};
    }

    private sealed class PlanningWorker : Sdk.CSweetAgentBase
    {
        public override string AgentId => "com.example.agent";
        public override string Version => "1.0.0";
        public override Task<Sdk.AgentCoordinationTurnResult> HandleCoordinationTurnAsync(
            Sdk.AgentCoordinationTurnRequest request, Sdk.AgentRuntimeContext context, CancellationToken ct) =>
            Task.FromResult(Sdk.AgentCoordinationTurnResult.Continue($"Two days for {request.Subject}"));

        protected override Task<Sdk.AgentWorkResult> ExecuteCapabilityCoreAsync(
            Sdk.AgentCapabilityRequest request, Sdk.AgentRuntimeContext context, CancellationToken ct) =>
            Task.FromResult(Sdk.AgentWorkResult.Success(request.Payload
                .Deserialize<Wire.WorkExecutionAssignment>(JsonSerializerOptions.Web)!.TaskItemId));
    }

    private sealed class EstimateClock(DateTimeOffset finishedAt) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => finishedAt;
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Execution_follows_estimate_on_same_runtime_despite_aged_review()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var db = new CSweetDbContext(options);
        var (engineer, waiting, review) = await SeedCapacityPressureAsync(db);
        var session = await db.McpAgentSessions.SingleAsync();
        var now = DateTimeOffset.UtcNow;
        var deadline = now.AddMinutes(10);
        review.Kind = AgentWorkKind.Event;
        review.Name = Sdk.AgentAttentionEvents.ReviewDue;
        waiting.QueuedAt = review.AvailableAt = now.AddMinutes(-6);
        await db.SaveChangesAsync();
        var protection = new EphemeralDataProtectionProvider();
        var inbox = new AgentWorkInbox(db, protection, new EstimateClock(now.AddSeconds(-16)));
        var request = new Sdk.AgentCoordinationTurnRequest(Guid.NewGuid(), 1, 1, "Next increment",
            "Estimate the next ticket", ["Return an estimate"],
            new(Guid.NewGuid(), engineer.AgentInstallationId, "Specialist", "Engineer"),
            new(Guid.NewGuid(), Guid.NewGuid(), "Planner", "Manager"), false, []);
        await inbox.EnqueueAsync(session.OrganizationId, engineer.AgentInstallationId, AgentWorkKind.Event,
            Sdk.AgentCoordinationEvents.TurnRequested, JsonSerializer.SerializeToElement(request, JsonSerializerOptions.Web),
            "estimate", deadline, sourceId: Guid.NewGuid().ToString());
        var estimate = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        await DeliverEstimateAsync(session, request, estimate, deadline);
        await inbox.CompleteAsync(session, estimate.WorkId, estimate.Attempt, estimate.LeaseToken, new(true, null, null), default);

        await using var restarted = new CSweetDbContext(options);
        var runner = new FakeRunner();
        await CreateManager(restarted, runner).ReconcileAsync();
        Assert.Empty(runner.Stops);
        Assert.Null((await restarted.McpAgentSessions.SingleAsync()).RevokedAt);

        var resumed = new AgentWorkInbox(restarted, protection, TimeProvider.System);
        var empty = JsonSerializer.SerializeToElement(new { });
        var assignment = new Wire.WorkExecutionAssignment(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Wire.WorkExecutionScopes.Task,
            null, 0, Guid.NewGuid(), Guid.NewGuid(), 1, "T-1", Guid.NewGuid(), "specialist-execution", 1, 1,
            deadline, "Implement the assigned ticket", empty, empty, [], []) { AgentInstallationId = engineer.AgentInstallationId };
        var execution = await resumed.EnqueueAsync(session.OrganizationId, engineer.AgentInstallationId, AgentWorkKind.Capability,
            Wire.WorkManagementCapabilityNames.ExecutionRun, JsonSerializer.SerializeToElement(assignment, JsonSerializerOptions.Web),
            "execute", deadline);
        var lease = Assert.IsType<ClaimedAgentWork>(await resumed.ClaimAsync(session, default));
        Assert.Equal(execution.Id, lease.WorkId);
        var host = new AgentTestHost(new PlanningWorker(), new Sdk.AgentTestRuntime(), businessId: session.OrganizationId,
            installationId: engineer.AgentInstallationId.ToString());
        var result = await host.ExecuteCapabilityAsync(lease.Name, lease.Payload);
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(assignment.TaskItemId, result.Value!.Value.GetGuid());
        await resumed.CompleteAsync(session, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, result.Value, null), default);
        Assert.Equal(AgentWorkStatus.Completed, (await resumed.ReadStateAsync(execution.Id, default)).Status);
        Assert.Equal(engineer.Id, (await restarted.AgentWorkAttempts.SingleAsync(a => a.AgentWorkItemId == execution.Id)).RuntimeInstanceId);
        Assert.Equal(AgentWorkStatus.Pending, (await restarted.AgentWorkItems.SingleAsync(x => x.Id == review.Id)).Status);
    }

    [Theory]
    [InlineData(Sdk.AgentAttentionEvents.ReviewDue, 10)]
    [InlineData(Sdk.AgentAttentionEvents.ReviewDue, 360)]
    [InlineData(Sdk.ProjectHealthEvents.ReviewDue, 360)]
    [InlineData(Sdk.ManagementEvents.ReviewDue, 360)]
    [InlineData(Wire.WorkDeliveryCapabilities.Changed, 240)]
    public async Task Execution_claim_gets_the_slot_ahead_of_an_older_review(string name, int ageSeconds)
    {
        await using var db = CreateDb();
        var (donor, waiting, work) = await SeedCapacityPressureAsync(db);
        donor.TransitionTo(AgentRuntimeStatus.Stopping, DateTimeOffset.UtcNow);
        donor.TransitionTo(AgentRuntimeStatus.Cancelled, DateTimeOffset.UtcNow);
        var other = await SeedAsync(db, due: false);
        other.Schedule!.ActivationMode = ActivationMode.OnDemand;
        var routine = CapacityWork(other.Id);
        routine.Kind = AgentWorkKind.Event;
        routine.Name = name;
        routine.AvailableAt = waiting.QueuedAt.AddSeconds(-ageSeconds);
        var first = new AgentRuntimeInstance { Id = Guid.NewGuid(), TickId = Guid.NewGuid(),
            AgentInstallationId = other.Id, AgentInstallation = other, QueuedAt = routine.AvailableAt };
        db.AddRange(first, routine);
        await db.SaveChangesAsync();
        var runner = new FakeRunner();
        await CreateManager(db, runner).ReconcileAsync();
        Assert.Equal(AgentRuntimeStatus.WaitingForMcpSession, waiting.Status);
        Assert.Equal(AgentRuntimeStatus.Queued, first.Status);
        Assert.Single(runner.Starts);
        Assert.Equal(0, work.AttemptCount);
    }

    [Fact]
    public async Task Review_with_a_saved_slot_yields_to_project_work_arriving_during_shutdown()
    {
        await using var db = CreateDb();
        var (donor, reviewer, review) = await SeedCapacityPressureAsync(db);
        review.Kind = AgentWorkKind.Event;
        review.Name = Sdk.AgentAttentionEvents.ReviewDue;
        reviewer.QueuedAt = review.AvailableAt = DateTimeOffset.UtcNow.AddMinutes(-8);
        await db.SaveChangesAsync();
        var runner = new FakeRunner { ConfirmStop = false, ConfirmDestroy = false };
        await CreateManager(db, runner).ReconcileAsync();
        Assert.Equal(AgentRuntimeStatus.Stopping, donor.Status);
        Assert.Empty(runner.Starts);
        Assert.Single(donor.Events, e => e.Status == AgentRuntimeStatus.Stopping).OccurredAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var other = await SeedAsync(db, "other-business", due: false);
        other.Schedule!.ActivationMode = ActivationMode.OnDemand;
        var execution = CapacityWork(other.Id);
        execution.OrganizationId = other.BusinessId;
        db.AddRange(execution, new AgentRuntimeInstance { Id = Guid.NewGuid(), TickId = Guid.NewGuid(),
            AgentInstallationId = other.Id, QueuedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        runner.ConfirmStop = runner.ConfirmDestroy = true;
        await CreateManager(db, runner).ReconcileAsync();
        Assert.Equal(other.Id, Assert.Single(runner.Starts).InstallationId);
        Assert.Equal(AgentRuntimeStatus.Queued, (await db.AgentRuntimeInstances.FindAsync(reviewer.Id))!.Status);
    }

    [Fact]
    public async Task Recent_coordination_protects_both_participants_until_the_grace_expires()
    {
        await using var db = CreateDb();
        var (donor, waiting, _) = await SeedCapacityPressureAsync(db);
        var peer = await SeedAsync(db, due: false);
        peer.Schedule!.ActivationMode = ActivationMode.OnDemand;
        var participant = RunningInstance(peer.Id);
        participant.ProviderInstanceId = "peer";
        var session = new CSweet.Domain.Communications.AgentCoordinationSession
        {
            Id = Guid.NewGuid(), InitiatorInstallationId = peer.Id, TargetInstallationId = donor.AgentInstallationId,
            UpdatedAt = DateTimeOffset.UtcNow.AddSeconds(-16)
        };
        db.AddRange(participant, SessionFor(participant, peer, DateTimeOffset.UtcNow.AddMinutes(10)), session);
        (await db.AgentRuntimeGlobalSettings.SingleAsync()).GlobalMaxActiveWorkloads = 2;
        await db.SaveChangesAsync();
        var runner = new FakeRunner();
        var manager = CreateManager(db, runner);
        await manager.ReconcileAsync();
        Assert.Empty(runner.Stops);
        Assert.Equal(AgentRuntimeStatus.Queued, waiting.Status);
        session.UpdatedAt = DateTimeOffset.UtcNow.AddSeconds(-46);
        await db.SaveChangesAsync();
        await manager.ReconcileAsync();
        Assert.Single(runner.Stops);
        Assert.Equal(waiting.Id, Assert.Single(runner.Starts).RuntimeInstanceId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Peer_can_take_the_last_slot_but_prefers_an_unrelated_idle_runtime(bool spare)
    {
        await using var db = CreateDb();
        var (sender, waiting, turn) = await SeedCapacityPressureAsync(db);
        turn.Kind = AgentWorkKind.Event;
        turn.Name = Sdk.AgentCoordinationEvents.TurnRequested;
        var review = CapacityWork(waiting.AgentInstallationId);
        review.Kind = AgentWorkKind.Event;
        review.Name = Sdk.AgentAttentionEvents.ReviewDue;
        db.Add(review);
        db.Add(new CSweet.Domain.Communications.AgentCoordinationSession
        {
            Id = Guid.NewGuid(), InitiatorInstallationId = waiting.AgentInstallationId,
            TargetInstallationId = sender.AgentInstallationId, CurrentAgentWorkItemId = turn.Id,
            UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-2)
        });
        var expected = sender;
        if (spare)
        {
            var other = await SeedAsync(db, due: false);
            other.Schedule!.ActivationMode = ActivationMode.OnDemand;
            expected = RunningInstance(other.Id);
            expected.ProviderInstanceId = "unrelated";
            expected.IdleDeadlineAt = sender.IdleDeadlineAt!.Value.AddMinutes(1);
            db.AddRange(expected, SessionFor(expected, other, DateTimeOffset.UtcNow.AddMinutes(10)));
            (await db.AgentRuntimeGlobalSettings.SingleAsync()).GlobalMaxActiveWorkloads = 2;
        }
        await db.SaveChangesAsync();
        var runner = new FakeRunner();
        await CreateManager(db, runner).ReconcileAsync();
        Assert.Single(runner.Stops);
        Assert.Equal(AgentRuntimeStatus.Cancelled, expected.Status);
        if (spare) Assert.Equal(AgentRuntimeStatus.Running, sender.Status);
        Assert.Equal(waiting.Id, Assert.Single(runner.Starts).RuntimeInstanceId);
    }

    [Theory]
    [InlineData(Sdk.AgentAttentionEvents.ReviewDue, 5, true)]
    [InlineData(Sdk.ManagementEvents.ReviewDue, 5, true)]
    [InlineData(Sdk.ProjectHealthEvents.ReviewDue, 5, true)]
    [InlineData(Sdk.AgentCoordinationEvents.TurnRequested, 16, false)]
    [InlineData(Sdk.AgentCoordinationEvents.TurnRequested, 46, true)]
    public async Task Only_recent_substantive_work_protects_an_idle_runtime(string name, int ageSeconds, bool release)
    {
        await using var db = CreateDb();
        var (donor, waiting, _) = await SeedCapacityPressureAsync(db);
        var completed = CapacityWork(donor.AgentInstallationId);
        completed.Kind = AgentWorkKind.Event;
        completed.Name = name;
        completed.Status = AgentWorkStatus.Completed;
        completed.CompletedAt = DateTimeOffset.UtcNow.AddSeconds(-ageSeconds);
        completed.Attempts.Add(new AgentWorkAttempt { Id = Guid.NewGuid(), AgentWorkItemId = completed.Id,
            RuntimeInstanceId = donor.Id, Attempt = 1, FinishedAt = completed.CompletedAt });
        db.Add(completed);
        await db.SaveChangesAsync();
        var runner = new FakeRunner();
        await CreateManager(db, runner).ReconcileAsync();
        Assert.Equal(release ? AgentRuntimeStatus.Cancelled : AgentRuntimeStatus.Running, donor.Status);
        Assert.Equal(release ? AgentRuntimeStatus.WaitingForMcpSession : AgentRuntimeStatus.Queued, waiting.Status);
    }

    [Fact]
    public async Task Near_term_follow_up_keeps_a_warm_slot_only_for_a_bounded_grace_period()
    {
        await using var db = CreateDb();
        var (donor, waiting, work) = await SeedCapacityPressureAsync(db);
        work.Kind = AgentWorkKind.Event;
        work.Name = CSweet.Agent.SDK.AgentAttentionEvents.ReviewDue;
        var followUp = CapacityWork(donor.AgentInstallationId);
        followUp.AvailableAt = DateTimeOffset.UtcNow.AddSeconds(14);
        db.Add(followUp);
        await db.SaveChangesAsync();
        var runner = new FakeRunner();
        var manager = CreateManager(db, runner);
        await manager.ReconcileAsync();
        Assert.Empty(runner.Stops);
        waiting.QueuedAt = DateTimeOffset.UtcNow.AddMinutes(-6);
        await db.SaveChangesAsync();
        await manager.ReconcileAsync();
        Assert.Empty(runner.Stops);
        followUp.Status = AgentWorkStatus.Cancelled;
        await db.SaveChangesAsync();
        await manager.ReconcileAsync();
        Assert.Single(runner.Stops);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CapacityPressure_HandsOffWarmIdleSlotOnlyAfterConfirmedShutdown(bool businessLimit)
    {
        await using var db = CreateDb();
        var (donor, waiting, work) = await SeedCapacityPressureAsync(db, businessLimit);
        var session = await db.McpAgentSessions.SingleAsync();
        FakeRunner? runner = null;
        runner = new FakeRunner
        {
            BeforeStart = _ =>
            {
                Assert.Equal(AgentRuntimeStatus.Cancelled, donor.Status);
                Assert.NotNull(session.RevokedAt);
                Assert.Contains("idle-vm", runner!.Stops);
                return Task.CompletedTask;
            }
        };
        var manager = CreateManager(db, runner);

        await manager.ReconcileAsync();
        await manager.ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.Cancelled, donor.Status);
        Assert.Contains("waiting agent capacity", donor.Reason);
        Assert.Equal(AgentRuntimeStatus.WaitingForMcpSession, waiting.Status);
        Assert.Equal(AgentWorkStatus.Pending, work.Status);
        Assert.Equal(0, work.AttemptCount);
        Assert.Single(runner.Starts);
        Assert.Single(runner.Stops);
        Assert.Single(runner.Removes);
        Assert.True(donor.IdleDeadlineAt > donor.CompletedAt);
    }

    [Fact]
    public async Task SpareCapacity_KeepsIdleRuntimeWarmWhileStartingWaitingAgent()
    {
        await using var db = CreateDb();
        var (donor, waiting, _) = await SeedCapacityPressureAsync(db);
        (await db.AgentRuntimeGlobalSettings.SingleAsync()).GlobalMaxActiveWorkloads = 2;
        await db.SaveChangesAsync();
        var runner = new FakeRunner();

        await CreateManager(db, runner).ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.Running, donor.Status);
        Assert.Equal(AgentRuntimeStatus.WaitingForMcpSession, waiting.Status);
        Assert.Empty(runner.Stops);
    }

    [Theory]
    [InlineData(AgentWorkStatus.Pending, 0, false)]
    [InlineData(AgentWorkStatus.Leased, 0, false)]
    [InlineData(AgentWorkStatus.Leased, -10, false)]
    [InlineData(AgentWorkStatus.Pending, 10, true)]
    [InlineData(AgentWorkStatus.Pending, -10, true)]
    public async Task CapacityRelease_PreservesRunnableAndLeasedWorkButYieldsDuringDelayedOrExpiredWork(
        AgentWorkStatus status, int timingMinutes, bool shouldRelease)
    {
        await using var db = CreateDb();
        var (donor, _, _) = await SeedCapacityPressureAsync(db);
        var ownWork = CapacityWork(donor.AgentInstallationId);
        ownWork.Status = status;
        if (timingMinutes > 0) ownWork.AvailableAt = DateTimeOffset.UtcNow.AddMinutes(timingMinutes);
        if (timingMinutes < 0) ownWork.DeadlineAt = DateTimeOffset.UtcNow.AddMinutes(timingMinutes);
        db.Add(ownWork);
        await db.SaveChangesAsync();
        var runner = new FakeRunner();

        await CreateManager(db, runner).ReconcileAsync();

        Assert.Equal(shouldRelease ? AgentRuntimeStatus.Cancelled : AgentRuntimeStatus.Running, donor.Status);
        Assert.Equal(status, ownWork.Status);
        Assert.Equal(0, ownWork.AttemptCount);
        Assert.Equal(shouldRelease ? 1 : 0, runner.Stops.Count);
    }

    [Theory]
    [InlineData(ActivationMode.AlwaysOn)]
    [InlineData(ActivationMode.Scheduled)]
    public async Task CapacityRelease_DoesNotEvictOtherActivationModes(ActivationMode mode)
    {
        await using var db = CreateDb();
        var (donor, waiting, _) = await SeedCapacityPressureAsync(db);
        donor.AgentInstallation!.Schedule!.ActivationMode = mode;
        await db.SaveChangesAsync();
        var runner = new FakeRunner();

        await CreateManager(db, runner).ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.Running, donor.Status);
        Assert.Equal(AgentRuntimeStatus.Queued, waiting.Status);
        Assert.Empty(runner.Stops);
    }

    [Fact]
    public async Task CapacityRelease_WithoutRunnableDemandDoesNotEvictWarmRuntime()
    {
        await using var db = CreateDb();
        var (donor, waiting, work) = await SeedCapacityPressureAsync(db);
        work.AvailableAt = DateTimeOffset.UtcNow.AddHours(1);
        await db.SaveChangesAsync();
        var runner = new FakeRunner();

        await CreateManager(db, runner).ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.Running, donor.Status);
        Assert.Equal(AgentRuntimeStatus.Queued, waiting.Status);
        Assert.Empty(runner.Stops);
    }

    [Fact]
    public async Task BusinessPressure_DoesNotEvictAnotherBusiness()
    {
        await using var db = CreateDb();
        var (donor, waiting, _) = await SeedCapacityPressureAsync(db, businessLimit: true);
        var unrelated = await SeedAsync(db, "other-business", due: false);
        unrelated.Schedule!.ActivationMode = ActivationMode.OnDemand;
        var otherRuntime = RunningInstance(unrelated.Id);
        otherRuntime.QueuedAt = donor.QueuedAt.AddMinutes(-1);
        db.AddRange(otherRuntime, SessionFor(otherRuntime, unrelated, DateTimeOffset.UtcNow.AddMinutes(10)));
        await db.SaveChangesAsync();

        await CreateManager(db, new FakeRunner()).ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.Running, otherRuntime.Status);
        Assert.Equal(AgentRuntimeStatus.Cancelled, donor.Status);
        Assert.Equal(AgentRuntimeStatus.WaitingForMcpSession, waiting.Status);
    }

    [Fact]
    public async Task UnconfirmedCapacityRelease_RetainsSlotAndDoesNotDrainAnotherDonorOrRepeatStop()
    {
        await using var db = CreateDb();
        var (donor, waiting, _) = await SeedCapacityPressureAsync(db);
        var other = await SeedAsync(db, due: false);
        other.Schedule!.ActivationMode = ActivationMode.OnDemand;
        var otherRuntime = RunningInstance(other.Id);
        otherRuntime.ProviderInstanceId = "other-vm";
        otherRuntime.IdleDeadlineAt = donor.IdleDeadlineAt!.Value.AddMinutes(1);
        db.AddRange(otherRuntime, SessionFor(otherRuntime, other, DateTimeOffset.UtcNow.AddMinutes(10)));
        (await db.AgentRuntimeGlobalSettings.SingleAsync()).GlobalMaxActiveWorkloads = 2;
        await db.SaveChangesAsync();
        var runner = new FakeRunner { ConfirmStop = false, ConfirmDestroy = false };
        var manager = CreateManager(db, runner);

        await manager.ReconcileAsync();
        await manager.ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.Stopping, donor.Status);
        Assert.Null(donor.CompletedAt);
        Assert.Equal(AgentRuntimeStatus.Running, otherRuntime.Status);
        Assert.Equal(AgentRuntimeStatus.Queued, waiting.Status);
        Assert.Empty(runner.Starts);
        Assert.Single(runner.Stops);
        var stopping = Assert.Single(donor.Events, x => x.Status == AgentRuntimeStatus.Stopping);
        stopping.OccurredAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        runner.ConfirmStop = true;
        runner.ConfirmDestroy = true;

        await manager.ReconcileAsync();
        await manager.ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.Cancelled, donor.Status);
        Assert.Contains("waiting agent capacity", donor.Reason);
        Assert.Equal(AgentRuntimeStatus.WaitingForMcpSession, waiting.Status);
        Assert.Equal(AgentRuntimeStatus.Running, otherRuntime.Status);
        Assert.Single(runner.Starts);
        Assert.Single(donor.Events, x => x.Status == AgentRuntimeStatus.Stopping);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task OfficePressure_ReleasesOnlyAnActualReservationInTheWaitingPool(bool sharedPool, bool explicitPool)
    {
        await using var db = CreateDb();
        var (donor, waiting, _) = await SeedCapacityPressureAsync(db);
        var settings = await db.AgentRuntimeGlobalSettings.SingleAsync();
        settings.GlobalMaxActiveWorkloads = 10;
        var pool = Guid.NewGuid();
        settings.DefaultRuntimeExecutionPoolId = pool;
        if (explicitPool) waiting.AgentInstallation!.ExecutionPoolId = pool;
        // Installation metadata is intentionally different: the running reservation is authoritative.
        donor.AgentInstallation!.ExecutionPoolId = Guid.NewGuid();
        db.Add(new ExecutionWorkloadAssignment { Id = Guid.NewGuid(), AgentRuntimeInstanceId = donor.Id,
            ExecutionPoolId = sharedPool ? pool : Guid.NewGuid(), WorkloadKind = ExecutionWorkloadKind.Runtime,
            Status = ExecutionAssignmentStatus.Running });
        await db.SaveChangesAsync();
        var runner = new FakeRunner { BeforeStart = _ => donor.Status == AgentRuntimeStatus.Cancelled
            ? Task.CompletedTask : throw new AgentWorkloadCapacityUnavailableException("Office is full.") };
        var manager = CreateManager(db, runner);

        await manager.ReconcileAsync();
        await manager.ReconcileAsync();

        Assert.Equal(sharedPool ? AgentRuntimeStatus.Cancelled : AgentRuntimeStatus.Running, donor.Status);
        Assert.Equal(sharedPool ? AgentRuntimeStatus.WaitingForMcpSession : AgentRuntimeStatus.Queued, waiting.Status);
        Assert.Equal(sharedPool ? 1 : 0, runner.Starts.Count);
    }

    private static async Task<(AgentRuntimeInstance Donor, AgentRuntimeInstance Waiting, AgentWorkItem Work)>
        SeedCapacityPressureAsync(CSweet.Infrastructure.Persistence.CSweetDbContext db, bool businessLimit = false)
    {
        var installation = await SeedAsync(db, due: false, globalLimit: businessLimit ? 10 : 1);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        var donor = RunningInstance(installation.Id);
        donor.AgentInstallation = installation;
        donor.ProviderInstanceId = "idle-vm";
        donor.IdleDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(5);
        var next = await SeedAsync(db, due: false);
        next.Schedule!.ActivationMode = ActivationMode.OnDemand;
        var waiting = new AgentRuntimeInstance { Id = Guid.NewGuid(), TickId = Guid.NewGuid(),
            AgentInstallationId = next.Id, AgentInstallation = next, QueuedAt = DateTimeOffset.UtcNow };
        var work = CapacityWork(next.Id);
        db.AddRange(donor, waiting, work, SessionFor(donor, installation, DateTimeOffset.UtcNow.AddMinutes(10)));
        if (businessLimit) (await db.AgentRuntimeGlobalSettings.SingleAsync()).PerBusinessMaxActiveWorkloads = 1;
        await db.SaveChangesAsync();
        return (donor, waiting, work);
    }

    private static AgentWorkItem CapacityWork(Guid installationId) => new()
    {
        Id = Guid.NewGuid(), AgentInstallationId = installationId, OrganizationId = "business-1",
        Kind = AgentWorkKind.Capability, Name = "work.execution.run", Status = AgentWorkStatus.Pending,
        CreatedAt = DateTimeOffset.UtcNow, AvailableAt = DateTimeOffset.UtcNow.AddSeconds(-1),
        DeadlineAt = DateTimeOffset.UtcNow.AddMinutes(10), IdempotencyKey = Guid.NewGuid().ToString("N")
    };
}
