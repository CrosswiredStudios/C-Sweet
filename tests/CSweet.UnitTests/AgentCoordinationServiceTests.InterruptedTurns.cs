using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Communications;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class AgentCoordinationServiceTests
{
    internal static async Task<McpAgentSession> InterruptInvitationAsync(Fixture f, string scenario)
    {
        var db = f.Db;
        var session = await db.AgentCoordinationSessions.Include(x => x.Turns).SingleAsync();
        var invitation = session.Turns.Single();
        var now = DateTimeOffset.UtcNow;
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = f.OrganizationId,
            Status = scenario == "closed-project" ? WorkstreamStatus.Cancelled : WorkstreamStatus.Active };
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = f.OrganizationId,
            Kind = WorkBoardKind.Personal, OwnerOrganizationUserId = f.InitiatorId };
        session.WorkstreamId = project.Id;
        var card = new WorkTask { Id = Guid.NewGuid(), OrganizationId = f.OrganizationId, BoardId = board.Id,
            AssignedEmployeeId = scenario == "reassigned" ? f.TargetId : f.InitiatorId,
            AssignedAgentInstallationId = f.InitiatorInstallationId, Status = WorkTaskStatus.Blocked,
            CorrelationId = TrackedCollaboration.Correlation(session.Id),
            PersonalWorkContextJson = JsonSerializer.Serialize(new { workstreamId = project.Id, coordinationSessionId = session.Id }) };
        db.AddRange(project, board, card);
        if (scenario != "revoked")
            foreach (var installation in new[] { f.InitiatorInstallationId, f.TargetInstallationId })
                db.Add(new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = installation,
                    RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] {
                        CommunicationCapabilities.CoordinationRead, CommunicationCapabilities.CoordinationRespond }) });
        var original = await f.Inbox.EnqueueAsync(f.OrganizationId.ToString(), f.TargetInstallationId,
            CSweet.Domain.Setup.AgentWorkKind.Event, AgentCoordinationEvents.TurnRequested,
            JsonSerializer.SerializeToElement(new { sessionId = session.Id }), "original-turn", now.AddHours(1),
            correlationId: session.Id.ToString(), causationId: invitation.Id.ToString(),
            sourceType: "agent-coordination", sourceId: Guid.NewGuid().ToString());
        invitation.AgentWorkItemId = session.CurrentAgentWorkItemId = original.Id;
        await db.SaveChangesAsync();
        var worker = Worker(f);
        Assert.Equal(original.Id, (await f.ClaimAsync(worker, default))!.WorkId);
        var attempt = await db.AgentWorkAttempts.SingleAsync();
        var runtime = await db.AgentRuntimeInstances.SingleAsync();
        attempt.ClaimedAt = now.AddHours(-2);
        attempt.LeaseExpiresAt = attempt.ClaimedAt.AddMinutes(3);
        if (scenario != "live-runtime") runtime.TransitionTo(AgentRuntimeStatus.Failed, now.AddMinutes(-1));
        var work = await db.AgentWorkItems.SingleAsync();
        work.DeadlineAt = now.AddHours(-1);
        if (scenario != "no-audit")
            for (var i = 0; i < 3; i++)
            {
                var request = Guid.NewGuid().ToString("N");
                var start = Guid.NewGuid();
                db.Add(new AuditEvent { Id = start, OrganizationId = f.OrganizationId, EventType = "agent.capability.started",
                    EntityId = i == 1 && scenario == "wrong-attempt" ? Guid.NewGuid() : attempt.Id,
                    ActorInstallationId = f.TargetInstallationId, ActorRuntimeInstanceId = runtime.Id, IdentityVerified = true,
                    CorrelationId = request, Outcome = "Running", OccurredAt = attempt.ClaimedAt.AddSeconds(i + 1),
                    MetadataJson = JsonSerializer.Serialize(new { capability = "test.context" }) });
                if (i == 1 && scenario == "missing-result") continue;
                db.Add(new AuditEvent { Id = Guid.NewGuid(), OrganizationId = f.OrganizationId, EventType = "agent.capability.executed",
                    ParentEventId = start, ActorInstallationId = f.TargetInstallationId, ActorRuntimeInstanceId = runtime.Id,
                    IdentityVerified = scenario != "unverified", CorrelationId = scenario == "other-request" ? "wrong" : request,
                    Outcome = "Completed", OccurredAt = attempt.ClaimedAt.AddSeconds(i + 1.5),
                    MetadataJson = scenario == "bad-metadata" ? "{" : JsonSerializer.Serialize(new {
                        Capability = "test.context", executionPolicy = scenario == "write" && i == 1 ? "Mutating" : "ReadOnly" }) });
            }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var replacement = Worker(f);
        Assert.Null(await f.ClaimAsync(replacement, default));
        var failed = await db.AgentWorkItems.SingleAsync();
        var stopped = await db.AgentCoordinationSessions.SingleAsync();
        Assert.Equal(AgentCoordinationStatus.Failed, stopped.Status);
        Assert.Equal(AgentWorkInbox.InterruptedTurnDeadline, failed.LastError);
        if (scenario == "legacy")
            stopped.FinalSummary = failed.LastError = AgentWorkInbox.DeadlineElapsedBeforeClaimReason;
        if (scenario == "completion") (await db.AgentWorkAttempts.SingleAsync()).CompletionHash = "saved";
        if (scenario == "exhausted") failed.MaximumAttempts = 1;
        if (scenario == "answered") db.AgentCoordinationTurns.Add(new() { Id = Guid.NewGuid(), SessionId = session.Id,
            SpeakerOrganizationUserId = f.TargetId, Ordinal = 1, Content = "Existing reply" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return replacement;
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("legacy", true)]
    [InlineData("interrupted", true)]
    [InlineData("write")]
    [InlineData("missing-result")]
    [InlineData("unverified")]
    [InlineData("wrong-attempt")]
    [InlineData("bad-metadata")]
    [InlineData("other-request")]
    [InlineData("no-audit")]
    [InlineData("completion")]
    [InlineData("live-runtime")]
    [InlineData("revoked")]
    [InlineData("reassigned")]
    [InlineData("closed-project")]
    [InlineData("exhausted")]
    [InlineData("answered")]
    public async Task Interrupted_invitation_requires_verified_reads_and_resumes_the_same_speaker_once(string scenario, bool recover = false)
    {
        await using var f = await Fixture.CreateAsync();
        var replacement = await InterruptInvitationAsync(f, scenario);
        var db = f.Db;
        var session = await db.AgentCoordinationSessions.Include(s => s.Turns).SingleAsync();
        var invitation = session.Turns.Single(t => t.Ordinal == 0);
        var original = await db.AgentWorkItems.SingleAsync();
        var card = await db.CoreWorkTasks.SingleAsync();
        var later = DateTimeOffset.UtcNow.AddMinutes(3);
        Assert.Equal(recover ? 1 : 0, await f.Service.RecoverTransientFailuresAsync(later));
        db.ChangeTracker.Clear();
        Assert.Equal(0, await new AgentCoordinationService(db, null!, f.Inbox).RecoverTransientFailuresAsync(later));
        Assert.Equal(AgentWorkStatus.DeadLetter, (await db.AgentWorkItems.SingleAsync(x => x.Id == original.Id)).Status);
        var pending = await db.AgentWorkItems.Where(w => w.Status == AgentWorkStatus.Pending).ToListAsync();
        if (!recover) { Assert.Empty(pending); return; }
        var retry = Assert.Single(pending);
        Assert.Equal(2, retry.MaximumAttempts);
        Assert.Equal(original.CausationId, retry.CausationId);
        Assert.Equal(f.TargetInstallationId, retry.AgentInstallationId);
        var lease = (await f.Inbox.ClaimAsync(replacement, default))!;
        Assert.Equal(retry.Id, lease.WorkId);
        var turn = lease.Payload.Deserialize<AgentCoordinationTurnRequest>(JsonSerializerOptions.Web)!;
        Assert.Equal(session.Id, turn.SessionId);
        Assert.Equal(1, turn.TurnOrdinal);
        Assert.Equal(f.TargetId, turn.Self.OrganizationUserId);
        for (var replay = 0; replay < 2; replay++)
        {
            db.ChangeTracker.Clear();
            var service = new AgentCoordinationService(db, null!, f.Inbox);
            var target = new AgentTestRuntime().RegisterCapability<RespondToAgentCoordinationRequest, CSweet.Agent.SDK.AgentCoordinationSession>(
                CommunicationCapabilities.CoordinationRespond, (reply, ct) =>
                    service.RespondAsync(f.OrganizationId, f.TargetId, f.TargetInstallationId, reply, ct));
            var host = new AgentTestHost(new ProposalAgent(), target, businessId: f.OrganizationId.ToString(),
                installationId: f.TargetInstallationId.ToString());
            var result = await host.DeliverCoordinationTurnAsync(turn, lease.EventId);
            Assert.True(result.Succeeded, result.Error);
        }
        await f.Inbox.CompleteAsync(replacement, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, null, null), default);
        var transcript = await db.AgentCoordinationTurns.OrderBy(t => t.Ordinal).ToArrayAsync();
        Assert.Equal(2, transcript.Length);
        Assert.Equal(invitation.Id, transcript[0].Id);
        Assert.Equal(invitation.Content, transcript[0].Content);
        Assert.Equal($"Proposal for {session.Id:D}", transcript[1].Content);
        var next = await db.AgentWorkItems.SingleAsync(w => w.Status == AgentWorkStatus.Pending);
        Assert.Equal(transcript[1].Id.ToString(), next.CausationId);
        var initiator = new McpAgentSession { Id = Guid.NewGuid(), RuntimeInstanceId = Guid.NewGuid(), TickId = Guid.NewGuid(),
            AgentInstallationId = f.InitiatorInstallationId, OrganizationId = f.OrganizationId.ToString() };
        Assert.Equal(next.Id, (await f.ClaimAsync(initiator, default))!.WorkId);
        Assert.Equal(card.Id, (await db.CoreWorkTasks.SingleAsync()).Id);
    }
}
