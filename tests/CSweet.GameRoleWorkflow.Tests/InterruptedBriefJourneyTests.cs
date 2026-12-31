extern alias Director;
extern alias Producer;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Application.WorkManagement;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.UnitTests;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using DirectorAgent = Director::CSweet.Agent.Director.VideoGame.VideoGameDirectorAgent;
using DirectorState = Director::CSweet.Agent.Director.VideoGame.GameDirectorOperatingState;
using ProducerAgent = Producer::CSweet.Agent.Producer.VideoGame.SpecialistAgent;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class InterruptedBriefJourneyTests
{
    private static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Interrupted_brief_reaches_the_original_director_and_requeues_the_same_card() => RunAsync(false);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Recorded_approval_returns_the_same_draft_to_its_author_for_independent_resubmission() => RunAsync(true);

    private static async Task RunAsync(bool approvalHold)
    {
        await using var f = await AgentCoordinationServiceTests.Fixture.CreateAsync();
        var db = f.Db;
        var session = await db.AgentCoordinationSessions.Include(s => s.Turns).SingleAsync();
        var team = Guid.NewGuid();
        session.TeamId = team;
        session.Subject = "Production brief";
        var initial = session.Turns.Single();
        initial.Content = "Prepare a working brief from the accepted pitch and GDD.";
        initial.ArtifactType = "video-game.production.pitch-brief.v1";
        initial.ArtifactSchemaVersion = "1.0";
        initial.ArtifactKey = "pitch";
        initial.ArtifactPageOrdinal = 1;
        initial.ArtifactIsFinalPage = true;
        var pitchId = Guid.NewGuid();
        var pitchRevision = Guid.NewGuid();
        var gddId = Guid.NewGuid();
        var gddRevision = Guid.NewGuid();
        const string pitch = "One keyboard-controlled browser arcade arena.";
        const string gdd = "Collect ten stars. Include a reduced-motion option.";
        static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        initial.ArtifactPayloadJson = Element(new
        {
            pitchArtifactId = pitchId, pitchRevisionId = pitchRevision, pitchSha256 = Digest(pitch),
            vision = new { acceptedPitchDigest = "pitch", playerAndProductOutcome = pitch,
                gameplayLoopAndCreativePillars = gdd, platformAndStackConstraints = "Chromium",
                artNarrativeAudioAndToneDirection = "Arcade", mvpScopeAndNonGoals = "One arena",
                referenceSummaries = Array.Empty<string>(), successCriteriaRisksAndAssumptions = "Keyboard control",
                openDecisions = Array.Empty<string>(), highLevelGddArtifactId = gddId,
                highLevelGddAcceptedRevisionId = gddRevision, highLevelGddRevisionSha256 = Digest(gdd) }
        }).GetRawText();
        initial.ArtifactDigest = Digest(initial.ArtifactPayloadJson);
        var replacement = await AgentCoordinationServiceTests.InterruptInvitationAsync(f, "legacy");
        var project = session.WorkstreamId!.Value;
        var card = await db.CoreWorkTasks.SingleAsync();
        var column = new Domain.WorkManagement.WorkBoardColumn { Id = Guid.NewGuid(), BoardId = card.BoardId!.Value, Category = WorkBoardColumnCategory.ToDo };
        db.Add(column);
        card.Title = "Agree the production brief";
        card.BlockReason = "Interrupted collaboration";
        await db.SaveChangesAsync();
        var later = DateTimeOffset.UtcNow.AddMinutes(2);
        Assert.Equal(1, await f.Service.RecoverTransientFailuresAsync(later));
        db.ChangeTracker.Clear();
        Assert.Equal(0, await f.Service.RecoverTransientFailuresAsync(later));
        var lease = (await f.Inbox.ClaimAsync(replacement, default))!;
        var request = lease.Payload.Deserialize<AgentCoordinationTurnRequest>(JsonSerializerOptions.Web)!;
        Assert.Equal(initial.Id, Assert.Single(request.Transcript).Id);
        Assert.Equal(initial.ArtifactDigest, request.Transcript[0].Artifact!.Digest);
        Assert.Equal(f.TargetId, request.Self.OrganizationUserId);
        var documents = new Dictionary<Guid, ArtifactDocument>();
        var states = new Dictionary<(Guid, string), AgentOperatingStateResponse>();
        var now = DateTimeOffset.UtcNow;
        ArtifactDocument Document(Guid id, Guid revision, string type, string body, bool accepted)
        {
            var status = accepted ? "Accepted" : "Draft";
            return documents[id] = new(id, type, type, status, revision, null, accepted ? revision : null, null, null,
                [new(revision, 1, null, body, Digest(body), status, now, null, null)]) { WorkstreamId = project, TeamId = team };
        }
        Document(pitchId, pitchRevision, "video-game.vision.v1", pitch, true);
        Document(gddId, gddRevision, "video-game.gdd.v1", gdd, true);
        AgentOperatingStateResponse Save(Guid actor, string key, JsonElement payload) =>
            states[(actor, key)] = new(Guid.NewGuid(), key, "fixture", 1, "Active", new Dictionary<string, string>(),
                [], key, [], Guid.NewGuid(), payload, 1, now, now);
        AgentTestRuntime Runtime(Guid actor, Guid installation) => new AgentTestRuntime()
            .RegisterCapability<JsonElement, ArtifactDocument>(PlatformCapabilities.ArtifactRead,
                (r, _) => Task.FromResult(documents[r.GetProperty("artifactId").GetGuid()]))
            .RegisterCapability<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,
                (r, _) => Task.FromResult(new AgentOperatingStateReadResponse(states.GetValueOrDefault((actor, r.StateKey)))))
            .RegisterCapability<AgentOperatingStateWriteRequest, AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite,
                (r, _) => Task.FromResult(Save(actor, r.StateKey, r.Payload)))
            .RegisterCapability<RespondToAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationRespond,
                (reply, ct) => f.Service.RespondAsync(f.OrganizationId, actor, installation, reply, ct));
        var calls = 0;
        var draft = string.Join("\n", new[] { "Scope", "Player experience", "Non-goals", "Acceptance criteria",
            "Deliverables", "Constraints", "Risks", "Open questions" }.Select(h => $"## {h}\n{pitch} {gdd}"));
        for (var replay = 0; replay < 2; replay++)
        {
            db.ChangeTracker.Clear();
            var runtime = Runtime(f.TargetId, f.TargetInstallationId)
                .RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, (r, _) =>
                {
                    calls++;
                    var prompt = r.GetProperty("messages")[1].GetProperty("text").GetString();
                    Assert.Contains(pitch, prompt);
                    Assert.Contains(gdd, prompt);
                    return Task.FromResult(Element(new { text = JsonSerializer.Serialize(new { ready = !approvalHold,
                        questions = approvalHold ? new[] { "Was this pitch approved?" } : Array.Empty<string>(),
                        rationale = "Check scope.", draftMarkdown = draft }) }));
                })
                .RegisterCapability<CreateArtifactDocument, ArtifactDocument>(PlatformCapabilities.ArtifactCreate, async (r, ct) =>
                {
                    var doc = Document(Guid.NewGuid(), Guid.NewGuid(), r.DocumentType, r.Content, false);
                    var revision = doc.Revisions.Single();
                    // The real response service independently checks ownership and every shared revision.
                    db.CoreArtifacts.Add(new() { Id = doc.Id, OrganizationId = f.OrganizationId,
                        CreatedByOrganizationUserId = f.TargetId, StewardOrganizationUserId = f.InitiatorId,
                        DocumentType = doc.DocumentType, WorkstreamId = project, TeamId = team, LatestRevisionId = revision.Id });
                    db.ArtifactRevisions.Add(new() { Id = revision.Id, ArtifactId = doc.Id, OrganizationId = f.OrganizationId,
                        Content = revision.Content, ContentSha256 = revision.ContentSha256 });
                    db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.OrganizationId,
                        SubjectKind = GrantSubjectKind.AgentInstallation, SubjectId = f.TargetInstallationId,
                        ScopeKind = GrantScopeKind.Artifact, ScopeId = doc.Id, Action = Contracts.Core.ArtifactActions.Read });
                    await db.SaveChangesAsync(ct);
                    return doc;
                })
                .RegisterCapability<SubmitArtifactRevision, ArtifactDocument>(PlatformCapabilities.ArtifactSubmit, (r, _) =>
                {
                    var doc = documents[r.ArtifactId];
                    return Task.FromResult(documents[doc.Id] = doc with { SubmittedRevisionId = r.RevisionId,
                        Revisions = [doc.Revisions.Single() with { Status = "Submitted" }] });
                });
            var host = new AgentTestHost(new ProducerAgent(), runtime, new(f.TargetId.ToString(), "Gabriel", null,
                "Producer", null, [], null, f.InitiatorId.ToString(), "Director"), f.OrganizationId.ToString(), f.TargetInstallationId.ToString());
            var configured = await host.ExecuteCapabilityAsync(AgentConfigurationCapabilities.Update, new UpdateAgentConfigurationRequest(
                new Dictionary<string, JsonElement> { ["llmProviderId"] = Element(Guid.NewGuid()), ["llmModel"] = Element("fixture") }));
            Assert.True(configured.Succeeded, configured.Error);
            var delivered = await host.DeliverCoordinationTurnAsync(request, lease.EventId);
            Assert.True(delivered.Succeeded, delivered.Error);
        }
        Assert.Equal(1, calls);
        Assert.Equal(2, await db.CoreArtifacts.CountAsync());
        var brief = Assert.Single(documents.Values, d => d.DocumentType == "video-game.production-plan.v1");
        await f.Inbox.CompleteAsync(replacement, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, null, null), default);
        var worker = new McpAgentSession { Id = Guid.NewGuid(), RuntimeInstanceId = Guid.NewGuid(), TickId = Guid.NewGuid(),
            AgentInstallationId = f.InitiatorInstallationId, OrganizationId = f.OrganizationId.ToString() };
        var next = (await f.ClaimAsync(worker, default))!;
        var turn = next.Payload.Deserialize<AgentCoordinationTurnRequest>(JsonSerializerOptions.Web)!;
        Assert.Equal(session.Id, turn.SessionId);
        Assert.Equal(2, turn.Transcript.Count);
        Assert.Equal(brief.Id, turn.Transcript[1].Artifact!.Payload.GetProperty("documentId").GetGuid());
        var creative = Guid.NewGuid();
        Save(f.InitiatorId, $"video-game-direction:workstream:{project:N}", Element(new DirectorState
        {
            WorkstreamId = project, TeamId = team, ProducerEmployeeId = f.TargetId, HandoffSessionId = session.Id,
            CreativeDirectorEmployeeId = creative, CreativeDesignArtifactId = gddId, CreativeDesignRevisionId = gddRevision,
            AcceptedVision = new(1, "pitch", pitch, pitchId, pitchRevision, Digest(pitch), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), now)
        }));
        var tickets = new PersonalTodoService(db, TimeProvider.System);
        var owner = new PersonalTodoActor(f.InitiatorId, f.InitiatorInstallationId);
        var reviews = new List<StartAgentCoordinationRequest>();
        var director = Runtime(f.InitiatorId, f.InitiatorInstallationId)
            .RegisterCapability<JsonElement, PersonalTodoDirectory>(PersonalTodoCapabilities.Read,
                (_, ct) => tickets.ListAsync(f.OrganizationId, owner, false, ct))
            .RegisterCapability<RequeuePersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Requeue,
                (r, ct) => tickets.RequeueAsync(f.OrganizationId, owner, r, ct))
            .RegisterCapability<ReadDecisionRequest, IReadOnlyList<DecisionRecord>>(DecisionCapabilityNames.ReadV1,
                (_, _) => Task.FromResult<IReadOnlyList<DecisionRecord>>([]))
            .RegisterCapability<StartAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationStart,
                async (r, ct) =>
                {
                    reviews.Add(r);
                    var parent = (await f.Service.ReadAsync(f.OrganizationId, f.InitiatorId, session.Id, ct))!;
                    return parent with { Id = Guid.NewGuid(), Target = new(creative, Guid.NewGuid(), "Reviewer", "Creative Director"), Turns = [] };
                })
            .RegisterCapability<AddPersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Add,
                (r, _) => Task.FromResult(new PersonalTodoItem(Guid.NewGuid(), column.BoardId, f.InitiatorId, f.InitiatorId,
                    "Marcus", r.Title, r.Description!, "Ready", r.Priority, 1, 1, null, null, null, [], null, null, now, now)));
        var identity = new AgentIdentity(f.InitiatorId.ToString(), "Lead", null, "Director", null, [], null, Guid.NewGuid().ToString(), "Owner");
        var manager = new AgentTestHost(new DirectorAgent(), director, identity, f.OrganizationId.ToString(), f.InitiatorInstallationId.ToString());
        if (approvalHold)
        {
            var original = brief.Revisions.Single();
            var id = Guid.NewGuid();
            var binding = new DirectorAgent.PitchDecisionContext(session.Id, brief.Id, original.Id, original.ContentSha256, f.TargetId, "pitch");
            var decision = new DecisionRecord(id, project, "video-game.management-direction.v1", "Was this pitch approved?",
                "material-strategy-change", [], "continue-current-plan", null, "Pending", null,
                [new("artifact", brief.Id, original.Id, original.ContentSha256, brief.DocumentType, "Draft")],
                null, null, null, 1, now, now, Element(new { pitchRefinement = binding })) { RequestedByOrganizationUserId = f.InitiatorId };
            // Recreate the old agent's stop at the real collaboration boundary.
            await f.Service.RespondAsync(f.OrganizationId, f.InitiatorId, f.InitiatorInstallationId,
                new(session.Id, turn.ExpectedRevision, turn.TurnOrdinal, "Blocked",
                    $"Production brief paused for manager decision {id:D}.", "legacy-hold"));
            await f.Inbox.CompleteAsync(worker, next.WorkId, next.Attempt, next.LeaseToken, new(true, null, null), default);
            var assessments = 0;
            var withdrawals = 0;
            var resumed = 0;
            director.RegisterCapability<ReadDecisionRequest, IReadOnlyList<DecisionRecord>>(DecisionCapabilityNames.ReadV1,
                (_, _) => Task.FromResult<IReadOnlyList<DecisionRecord>>([decision]))
                .RegisterCapability<ReadAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationRead,
                    async (r, ct) => (await f.Service.ReadAsync(f.OrganizationId, f.InitiatorId, r.SessionId, ct))!)
                .RegisterCapability<ResumeAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationResume, (r, ct) =>
                {
                    resumed++;
                    return f.Service.ResumeAsync(f.OrganizationId, f.InitiatorId, f.InitiatorInstallationId, r, ct);
                })
                .RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, (r, _) =>
                {
                    Assert.Equal("director-pitch-question", r.GetProperty("telemetry").GetProperty("invocationKind").GetString());
                    assessments++;
                    return Task.FromResult(Element(new { text = """{"onlyPitchApproval":true,"question":null,"explanation":null}""" }));
                })
                .RegisterCapability<WithdrawDecisionRequest, DecisionRecord>(DecisionCapabilityNames.RequestV1, (r, _) =>
                {
                    Assert.Equal(id, r.WithdrawDecisionId);
                    Assert.Equal(1, r.ExpectedRevision);
                    withdrawals++;
                    return Task.FromResult(decision = decision with { Status = "Cancelled", Rationale = r.Reason, Revision = 2 });
                });
            var config = new UpdateAgentConfigurationRequest(new Dictionary<string, JsonElement>
                { ["llmProviderId"] = Element(Guid.NewGuid()), ["llmModel"] = Element("fixture") });
            var tracking = new PersonalTodoItem(card.Id, column.BoardId, f.InitiatorId, f.InitiatorId, "Lead", "Review", "Brief",
                "Running", "Normal", 1, 1, null, null, null, [], null, null, now, now)
                { CorrelationId = TrackedCollaboration.Correlation(session.Id), WorkContext = new(project, team) };
            for (var i = 0; i < 2; i++)
            {
                var actor = new DirectorAgent();
                manager = new AgentTestHost(actor, director, identity, f.OrganizationId.ToString(), f.InitiatorInstallationId.ToString());
                Assert.True((await manager.ExecuteCapabilityAsync(AgentConfigurationCapabilities.Update, config)).Succeeded);
                await actor.HandlePersonalTodoAsync(tracking, director.CreateContext(f.OrganizationId.ToString(), f.InitiatorInstallationId.ToString(), identity), default);
            }
            Assert.Equal((1, 1, 1), (assessments, withdrawals, resumed));
            var restored = (await f.Inbox.ClaimAsync(worker, default))!;
            var restoredTurn = restored.Payload.Deserialize<AgentCoordinationTurnRequest>(JsonSerializerOptions.Web)!;
            Assert.Equal(session.Id, restoredTurn.SessionId);
            var sent = await manager.DeliverCoordinationTurnAsync(restoredTurn, restored.EventId);
            Assert.True(sent.Succeeded, sent.Error);
            await f.Inbox.CompleteAsync(worker, restored.WorkId, restored.Attempt, restored.LeaseToken, new(true, null, null), default);
            var authorLease = (await f.Inbox.ClaimAsync(replacement, default))!;
            var authorTurn = authorLease.Payload.Deserialize<AgentCoordinationTurnRequest>(JsonSerializerOptions.Web)!;
            Assert.Equal(session.Id, authorTurn.SessionId);
            var reply = authorTurn.Transcript.Last().Artifact!.Payload;
            Assert.False(reply.GetProperty("accepted").GetBoolean());
            Assert.Equal(original.Id, reply.GetProperty("revisionId").GetGuid());
            var revisions = 0;
            var submissions = 0;
            var author = Runtime(f.TargetId, f.TargetInstallationId)
                .RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, (r, _) =>
                {
                    calls++;
                    Assert.Contains("owner approved this exact game pitch", r.GetProperty("messages")[1].GetProperty("text").GetString());
                    return Task.FromResult(Element(new { text = JsonSerializer.Serialize(new { ready = true, questions = Array.Empty<string>(),
                        rationale = "Scope is clear.", draftMarkdown = draft + "\nPitch approved for planning. Spending still needs approval." }) }));
                })
                .RegisterCapability<CreateArtifactRevision, ArtifactRevision>(PlatformCapabilities.ArtifactRevise, async (r, ct) =>
                {
                    Assert.Equal(brief.Id, r.ArtifactId);
                    Assert.Equal(original.Id, r.ExpectedBaseRevisionId);
                    revisions++;
                    var revision = new ArtifactRevision(Guid.NewGuid(), 2, original.Id, r.Content, Digest(r.Content), "Draft", now, null, null);
                    documents[brief.Id] = brief with { LatestRevisionId = revision.Id, Revisions = [original, revision] };
                    db.ArtifactRevisions.Add(new() { Id = revision.Id, ArtifactId = brief.Id, OrganizationId = f.OrganizationId,
                        Content = revision.Content, ContentSha256 = revision.ContentSha256, Number = 2, BaseRevisionId = original.Id });
                    (await db.CoreArtifacts.SingleAsync(x => x.Id == brief.Id, ct)).LatestRevisionId = revision.Id;
                    await db.SaveChangesAsync(ct);
                    return revision;
                })
                .RegisterCapability<SubmitArtifactRevision, ArtifactDocument>(PlatformCapabilities.ArtifactSubmit, (r, _) =>
                {
                    Assert.Equal(f.InitiatorId, r.ReviewerOrganizationUserId);
                    submissions++;
                    return Task.FromResult(documents[r.ArtifactId] = documents[r.ArtifactId] with { SubmittedRevisionId = r.RevisionId });
                });
            for (var replay = 0; replay < 2; replay++)
            {
                var receiver = new AgentTestHost(new ProducerAgent(), author,
                    new(f.TargetId.ToString(), "Author", null, "Producer", null, [], null, f.InitiatorId.ToString(), "Lead"),
                    f.OrganizationId.ToString(), f.TargetInstallationId.ToString());
                Assert.True((await receiver.ExecuteCapabilityAsync(AgentConfigurationCapabilities.Update, config)).Succeeded);
                var received = await receiver.DeliverCoordinationTurnAsync(authorTurn, authorLease.EventId);
                Assert.True(received.Succeeded, received.Error);
            }
            Assert.Equal((2, 1, 1), (calls, revisions, submissions));
            var reviewLease = (await f.Inbox.ClaimAsync(worker, default))!;
            var returned = reviewLease.Payload.Deserialize<AgentCoordinationTurnRequest>(JsonSerializerOptions.Web)!;
            Assert.Equal(session.Id, returned.SessionId);
            Assert.Equal(f.InitiatorId, returned.Self.OrganizationUserId);
            var ready = returned.Transcript.Last().Artifact!.Payload;
            Assert.True(ready.GetProperty("ready").GetBoolean());
            Assert.Equal(brief.Id, ready.GetProperty("documentId").GetGuid());
            Assert.Equal(documents[brief.Id].SubmittedRevisionId, ready.GetProperty("revisionId").GetGuid());
            Assert.Null(documents[brief.Id].AcceptedRevisionId);
            Assert.Equal(2, await db.CoreArtifacts.CountAsync());
            Assert.Single(await db.AgentCoordinationSessions.ToListAsync());
            return;
        }
        var handled = await manager.DeliverCoordinationTurnAsync(turn, next.EventId);
        Assert.True(handled.Succeeded, handled.Error);
        Assert.Equal(creative, Assert.Single(reviews).TargetOrganizationUserId);
        var updated = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == card.Id);
        Assert.Equal(Domain.Core.WorkTaskStatus.Ready, updated.Status);
        Assert.Equal(card.Revision + 1, updated.Revision);
        Assert.Single(await db.AgentCoordinationSessions.ToListAsync());
    }
}
