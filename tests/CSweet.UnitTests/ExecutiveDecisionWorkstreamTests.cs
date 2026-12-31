using System.Text.Json;
using CSweet.Application.Communications;
using CSweet.Contracts.Communications;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Communications;
using CSweet.Infrastructure.Core;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class ExecutiveDecisionServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnerLinksAndRequesterWithdrawalRespectExactVersionsAndHumanAnswers(bool answered)
    {
        await using var db = CreateDb();
        var setup = await SeedAsync(db);
        var org = setup.OrganizationId;
        var agent = await db.CoreOrganizationUsers.SingleAsync(x => x.AgentInstallationId == setup.InstallationId);
        var project = Guid.NewGuid();
        db.Workstreams.Add(new() { Id = project, OrganizationId = org, Name = "Proposal", AccountableManagerOrganizationUserId = agent.Id });
        var hash = new string('a', 64);
        ArtifactRevision AddVersion(Guid scope, string name, string digest, bool approved)
        {
            var revision = new ArtifactRevision { Id = Guid.NewGuid(), ArtifactId = Guid.NewGuid(), OrganizationId = org,
                Number = 1, ContentSha256 = digest, Status = approved ? ArtifactRevisionStatus.Accepted : ArtifactRevisionStatus.Draft };
            db.CoreArtifacts.Add(new() { Id = revision.ArtifactId, OrganizationId = org, WorkstreamId = scope,
                Title = name, LatestRevisionId = revision.Id, AcceptedRevisionId = approved ? revision.Id : null });
            db.ArtifactRevisions.Add(revision);
            return revision;
        }
        var pitch = AddVersion(project, "Proposal", hash, true);
        if (answered)
        {
            db.CoreArtifacts.Local.Single(x => x.Id == pitch.ArtifactId).WorkstreamId = null;
            db.WorkstreamGates.Add(new() { Id = Guid.NewGuid(), WorkstreamId = project, OrganizationId = org,
                Status = W.WorkstreamGateStatuses.Approved, EvidenceJson = JsonSerializer.Serialize(new[] {
                    new W.EvidenceReference("artifact", pitch.ArtifactId, pitch.Id, hash, "proposal", "Accepted") }) });
        }
        var draft = AddVersion(project, "Brief", new string('b', 64), false);
        AddVersion(Guid.NewGuid(), "Different project", hash, true);
        var source = new WorkstreamDecisionRecord {
            Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, Revision = 1,
            RequestedByInstallationId = setup.InstallationId, RequestedByOrganizationUserId = agent.Id,
            Summary = $"Is this proposal approved (digest {hash})?", Status = "Pending",
            EvidenceJson = JsonSerializer.Serialize(new[] { new W.EvidenceReference("artifact", draft.ArtifactId, draft.Id, draft.ContentSha256, "plan", "Draft") }),
            OptionsJson = JsonSerializer.Serialize(new[] { new W.DecisionOption("wait", "Wait", "Pause planning"),
                new W.DecisionOption("plan", "Plan", "Start planning") }), RecommendedOptionId = "plan"
        };
        db.Add(source);
        await db.SaveChangesAsync();
        var turns = new ChatTurnService(db);
        var decisions = new ExecutiveDecisionService(db, turns);
        var hub = new CommunicationHubService(db, new TestAuditEventWriter(), turns, decisions);
        await CSweet.AgentHost.Broker.WorkstreamDecisionChatReview.PresentAsync(db, hub, decisions, source, default);
        var pending = Assert.Single(await decisions.ListPendingForUserAsync(org, setup.OwnerId));
        Assert.Equal(new[] { pitch.Id, draft.Id }, pending.Decision.Documents.Select(d => d.RevisionId));
        Assert.Empty(Assert.Single(await decisions.ListForMessagesAsync(org, setup.ConversationId)).Value.Documents);
        AddVersion(project, "Ambiguous", hash, true);
        await db.SaveChangesAsync();
        Assert.Equal(draft.Id, Assert.Single(Assert.Single(await decisions.ListPendingForUserAsync(org, setup.OwnerId)).Decision.Documents).RevisionId);

        var handler = new CSweet.AgentHost.Broker.WorkstreamGovernanceCapabilityHandler(db, new TestAuditEventWriter(), new(db), TimeProvider.System);
        const string capability = W.DecisionCapabilityNames.RequestV1;
        async Task<bool> Withdraw(long revision, Guid id)
        {
            var session = new CSweet.AgentHost.Broker.AgentSession("session", "planner", setup.InstallationId.ToString(), org.ToString(), "runtime", "tick",
                new CSweet.AgentHost.Broker.AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), new HashSet<string> { capability }, 1));
            var wire = JsonSerializer.SerializeToElement(new W.WithdrawDecisionRequest(id, revision, "Approval already recorded."), JsonSerializerOptions.Web);
            CSweet.AgentHost.Broker.JsonSchemaValidator.Validate(wire, Assert.Single(new CSweet.AgentHost.Broker.McpToolCatalog([]).List(new HashSet<string> { capability })).InputSchema);
            await foreach (var result in handler.HandleAsync(session, new() { RequestId = Guid.NewGuid().ToString(), Capability = capability,
                Payload = CSweet.AgentHost.Broker.JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(wire)) }, default)) return result.Succeeded;
            throw new InvalidOperationException();
        }
        Assert.False(await Withdraw(2, source.Id));
        Assert.False(await Withdraw(1, Guid.NewGuid()));
        if (answered)
            Assert.True((await decisions.AnswerAsync(org, setup.ConversationId, pending.Decision.Id, setup.OwnerId, new("wait", null, "human"))).Succeeded);
        Assert.Equal(!answered, await Withdraw(1, source.Id));
        db.ChangeTracker.Clear();
        Assert.Equal(!answered, await Withdraw(1, source.Id));
        var actual = await db.WorkstreamDecisions.SingleAsync();
        Assert.Equal(answered ? "Decided" : "Cancelled", actual.Status);
        Assert.Equal(answered ? "wait" : null, actual.SelectedOptionId);
        Assert.Equal(2, actual.Revision);
        Assert.Equal(answered ? 0 : 1, await db.AgentPlatformEventOutbox.CountAsync(x => x.EventType == W.WorkstreamEventNames.DecisionWithdrawnV1));
        Assert.Equal(answered ? 1 : 0, await db.AgentPlatformEventOutbox.CountAsync(x => x.EventType == W.WorkstreamEventNames.DecisionDecidedV1));
        Assert.Empty(await decisions.ListPendingForUserAsync(org, setup.OwnerId));
        if (!answered) Assert.Equal(ExecutiveDecisionStatus.Cancelled, (await db.ExecutiveDecisions.SingleAsync()).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DecisionCardsAndOwnerRepliesPreserveFullAuthoredText(bool linked)
    {
        await using var db = CreateDb(); var setup = await SeedAsync(db);
        var agent = await db.CoreOrganizationUsers.SingleAsync(x => x.AgentInstallationId == setup.InstallationId);
        var text = string.Concat(Enumerable.Repeat(DecisionContentTests.IncidentText() + "\n", 20)).Trim();
        WorkstreamDecisionRecord? source = null;
        if (linked)
        {
            var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, Name = "Project" };
            source = new() { Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, WorkstreamId = project.Id,
                RequestedByInstallationId = setup.InstallationId, RequestedByOrganizationUserId = agent.Id,
                Summary = text, Status = "Pending", Revision = 1,
                OptionsJson = JsonSerializer.Serialize(new[] { new W.DecisionOption("provide-direction", "Provide direction", text),
                    new W.DecisionOption("continue-current-plan", "Continue", "Keep accepted scope") }), RecommendedOptionId = "provide-direction" };
            db.AddRange(project, source); await db.SaveChangesAsync();
        }
        var turns = new ChatTurnService(db); var service = new ExecutiveDecisionService(db, turns);
        if (source is not null)
            await CSweet.AgentHost.Broker.WorkstreamDecisionChatReview.PresentAsync(db,
                new CommunicationHubService(db, new TestAuditEventWriter(), turns, service), service, source, default);
        else
            await service.CreateAsync(new(setup.OrganizationId, setup.ConversationId, setup.TurnId, null, setup.InstallationId,
                text, [new("a", text, text), new("b", "Wait", null)], "a", "long-owner-decision"));
        db.ChangeTracker.Clear();
        var card = await db.ExecutiveDecisions.SingleAsync(); Assert.Equal(text, card.Prompt);
        var command = new CSweet.Contracts.Communications.AnswerExecutiveDecisionRequest(null, text, "long-answer");
        Assert.True(System.ComponentModel.DataAnnotations.Validator.TryValidateObject(command,
            new(command), [], validateAllProperties: true));
        var answered = await service.AnswerAsync(setup.OrganizationId, card.ConversationId, card.Id, setup.OwnerId, command);
        Assert.True(answered.Succeeded, answered.Message);
        db.ChangeTracker.Clear();
        Assert.Equal(text, (await db.ExecutiveDecisions.SingleAsync()).FreeTextAnswer);
        if (linked)
        {
            Assert.Equal(text, (await db.WorkstreamDecisions.SingleAsync()).Rationale);
            Assert.Single(await db.AgentPlatformEventOutbox.Where(x => x.EventType == W.WorkstreamEventNames.DecisionDecidedV1).ToListAsync());
        }
    }

    [Fact]
    public void PendingCardConstraintExcludesLinkedProjectDecisions()
    {
        using var db = CreateDb();
        var index = db.Model.FindEntityType(typeof(ExecutiveDecision))!.GetIndexes().Single(x =>
            x.Properties.Select(p => p.Name).SequenceEqual(new[] { "ConversationId", "RequestingInstallationId", "Status" }));
        var migration = new CSweet.Infrastructure.Persistence.Migrations.AllowIndependentProjectDecisionCards();
        var created = Assert.Single(migration.UpOperations.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.CreateIndexOperation>());
        Assert.True(index.IsUnique);
        Assert.Equal(index.GetFilter(), created.Filter);
        Assert.Contains("workstreamDecisionId", created.Filter);
        Assert.Contains("IS NULL", created.Filter);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProjectReviewReplayReusesDirectChatAndReturnsAnActionableMessage(bool legacyAgentInitiatedChat)
    {
        await using var db = CreateDb();
        var setup = await SeedAsync(db);
        var agent = await db.CoreOrganizationUsers.SingleAsync(x => x.AgentInstallationId == setup.InstallationId);
        if (legacyAgentInitiatedChat)
        {
            var existing = await db.CoreConversations.SingleAsync(x => x.Id == setup.ConversationId);
            existing.AgentOrganizationUserId = null;
            await db.SaveChangesAsync();
        }
        var stream = new Workstream { Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, Name = "Game", ProfileKey = "game" };
        var source = new WorkstreamDecisionRecord {
            Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, WorkstreamId = stream.Id,
            RequestedByInstallationId = setup.InstallationId, RequestedByOrganizationUserId = agent.Id,
            Summary = "Choose the asset strategy", Status = "Pending", Revision = 1,
            OptionsJson = JsonSerializer.Serialize(new[] { new W.DecisionOption("procedural", "Procedural assets", "Generate assets"),
                new W.DecisionOption("licensed", "Licensed assets", "Use licensed assets") }), RecommendedOptionId = "procedural"
        };
        db.Workstreams.Add(stream);
        db.WorkstreamDecisions.Add(source);
        await db.SaveChangesAsync();
        var turns = new ChatTurnService(db);
        var decisions = new ExecutiveDecisionService(db, turns);
        var hub = new CommunicationHubService(db, new TestAuditEventWriter(), turns, decisions);
        await CSweet.AgentHost.Broker.WorkstreamDecisionChatReview.PresentAsync(db, hub, decisions, source, default);
        await CSweet.AgentHost.Broker.WorkstreamDecisionChatReview.PresentAsync(db, hub, decisions, source, default);
        Assert.Single(await db.CoreConversations.ToListAsync());
        var card = Assert.Single(await db.ExecutiveDecisions.ToListAsync());
        var messages = await hub.ListMessagesAsync(setup.OrganizationId, setup.ConversationId, setup.OwnerId);
        var message = Assert.Single(messages!, x => x.Decision?.Id == card.Id);
        Assert.Equal(source.Summary, message.Content);
        Assert.Equal(source.Summary, message.Decision!.Prompt);
        Assert.False(message.Decision.AllowFreeText);
        var answer = await decisions.AnswerAsync(setup.OrganizationId, setup.ConversationId, card.Id, setup.OwnerId,
            new("procedural", null, "choose-assets"));
        Assert.True(answer.Succeeded, answer.Message);
        Assert.Equal("Decided", source.Status);
        Assert.Equal("procedural", source.SelectedOptionId);
        Assert.NotNull(answer.Turn);
    }

    [Fact]
    public async Task ProducerDecisionDoesNotBypassItsAgentManagerToReachOwner()
    {
        await using var db = CreateDb();
        var setup = await SeedAsync(db);
        var director = await db.CoreOrganizationUsers.SingleAsync(x => x.AgentInstallationId == setup.InstallationId);
        var producerInstallation = Guid.NewGuid();
        var producer = new OrganizationUser {
            Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId,
            AgentInstallationId = producerInstallation, ReportsToOrganizationUserId = director.Id,
            DisplayName = "Producer", EmployeeType = EmployeeType.Agent,
            PermissionLevel = OrganizationPermissionLevel.Contributor, CreatedAt = DateTimeOffset.UtcNow
        };
        var stream = new Workstream { Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, Name = "Game", ProfileKey = "game" };
        var source = new WorkstreamDecisionRecord {
            Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, WorkstreamId = stream.Id,
            RequestedByInstallationId = producerInstallation, RequestedByOrganizationUserId = producer.Id,
            Summary = "Choose planning direction", AuthorityRuleKey = "material-strategy-change",
            Status = "Pending", Revision = 1,
            OptionsJson = JsonSerializer.Serialize(new[] { new W.DecisionOption("continue", "Continue", null),
                new W.DecisionOption("pause", "Pause", null) }), RecommendedOptionId = "continue"
        };
        db.CoreOrganizationUsers.Add(producer);
        db.Workstreams.Add(stream);
        db.WorkstreamDecisions.Add(source);
        await db.SaveChangesAsync();
        var turns = new ChatTurnService(db);
        var decisions = new ExecutiveDecisionService(db, turns);
        await CSweet.AgentHost.Broker.WorkstreamDecisionChatReview.PresentAsync(db,
            new CommunicationHubService(db, new TestAuditEventWriter(), turns, decisions),
            decisions, source, default);
        Assert.Empty(await db.ExecutiveDecisions.ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProjectReviewCardsOnlyAppearWhenHumanAuthorityIsRequired(bool humanRequired)
    {
        await using var db = CreateDb();
        var setup = await SeedAsync(db);
        var agent = await db.CoreOrganizationUsers.SingleAsync(x => x.AgentInstallationId == setup.InstallationId);
        var stream = new Workstream { Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, Name = "Game", ProfileKey = "game" };
        var source = new WorkstreamDecisionRecord {
            Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, WorkstreamId = stream.Id,
            RequestedByInstallationId = setup.InstallationId, RequestedByOrganizationUserId = agent.Id,
            Summary = "Choose planning direction", AuthorityRuleKey = "work-planning", Status = "Pending", Revision = 1,
            OptionsJson = JsonSerializer.Serialize(new[] { new W.DecisionOption("continue", "Continue", "Use accepted scope"),
                new W.DecisionOption("pause", "Pause", "Hold work") }), RecommendedOptionId = "continue"
        };
        db.Workstreams.Add(stream);
        db.WorkstreamDecisions.Add(source);
        db.WorkstreamAuthorityEnvelopes.Add(new WorkstreamAuthorityEnvelopeRecord {
            Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, WorkstreamId = stream.Id,
            AgentAuthorizedActionKeysJson = "[\"work-planning\"]",
            HumanRequiredActionKeysJson = humanRequired ? "[\"work-planning\"]" : "[]"
        });
        await db.SaveChangesAsync();
        var turns = new ChatTurnService(db);
        await CSweet.AgentHost.Broker.WorkstreamDecisionChatReview.PresentAsync(db,
            new CommunicationHubService(db, new TestAuditEventWriter(), turns,
                new ExecutiveDecisionService(db, turns)), new ExecutiveDecisionService(db, turns), source, default);
        Assert.Equal(humanRequired ? 1 : 0, await db.ExecutiveDecisions.CountAsync());
    }

    [Fact]
    public async Task ProjectCardsRemainPendingIndependentlyAndAnswerTheAuthoritativeDecision()
    {
        await using var db = CreateDb();
        var setup = await SeedAsync(db);
        var stream = new Workstream { Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, Name = "Game", ProfileKey = "game" };
        db.Workstreams.Add(stream);
        var sources = Enumerable.Range(0, 2).Select(i => new WorkstreamDecisionRecord {
            Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, WorkstreamId = stream.Id,
            RequestedByInstallationId = setup.InstallationId, Summary = $"Direction {i}", Status = "Pending",
            OptionsJson = JsonSerializer.Serialize(new[] { new W.DecisionOption("provide-direction", "Provide direction", "Enter direction"),
                new W.DecisionOption("continue-current-plan", "Continue current plan", "Keep the accepted scope") }),
            RecommendedOptionId = "provide-direction", Revision = 1
        }).ToArray();
        db.WorkstreamDecisions.AddRange(sources);
        await db.SaveChangesAsync();
        var service = new ExecutiveDecisionService(db, new ChatTurnService(db));
        var cards = new List<ExecutiveDecisionCardResponse>();
        foreach (var source in sources)
            cards.Add(await service.CreateAsync(new CreateExecutiveDecisionCommand(setup.OrganizationId, setup.ConversationId,
                setup.TurnId, null, setup.InstallationId, source.Summary,
                [new("provide-direction", "Provide direction", "Enter direction"), new("continue-current-plan", "Continue current plan", "Keep the accepted scope")],
                "provide-direction", source.Id.ToString()) { WorkstreamDecisionId = source.Id }));
        Assert.Equal(2, await db.ExecutiveDecisions.CountAsync(x => x.Status == ExecutiveDecisionStatus.Pending));
        Assert.Equal(2, (await service.ListPendingForUserAsync(setup.OrganizationId, setup.OwnerId)).Count);
        var invalid = await service.AnswerAsync(setup.OrganizationId, setup.ConversationId, cards[0].Id, setup.OwnerId,
            new("provide-direction", null, "empty"));
        Assert.False(invalid.Succeeded);
        Assert.Equal("Pending", sources[0].Status);
        var answered = await service.AnswerAsync(setup.OrganizationId, setup.ConversationId, cards[0].Id, setup.OwnerId,
            new(null, "Target desktop browsers at 60 FPS.", "answer"));
        Assert.True(answered.Succeeded, answered.Message);
        Assert.Equal("Decided", sources[0].Status);
        Assert.Equal("provide-direction", sources[0].SelectedOptionId);
        Assert.Equal("Target desktop browsers at 60 FPS.", sources[0].Rationale);
        Assert.Equal(setup.OwnerId, sources[0].DecidedByOrganizationUserId);
        Assert.Equal("Pending", sources[1].Status);
        Assert.Single(await service.ListPendingForUserAsync(setup.OrganizationId, setup.OwnerId));
        Assert.Single(await db.AgentPlatformEventOutbox.Where(x => x.EventType == W.WorkstreamEventNames.DecisionDecidedV1).ToListAsync());
        var replay = await service.AnswerAsync(setup.OrganizationId, setup.ConversationId, cards[0].Id, setup.OwnerId,
            new(null, "ignored", "answer"));
        Assert.True(replay.Succeeded);
        Assert.Equal(2, sources[0].Revision);
        var owner = await db.CoreOrganizationUsers.SingleAsync(x => x.Id == setup.OwnerId);
        owner.PermissionLevel = OrganizationPermissionLevel.Manager;
        await db.SaveChangesAsync();
        Assert.Empty(await service.ListPendingForUserAsync(setup.OrganizationId, setup.OwnerId));
        var denied = await service.AnswerAsync(setup.OrganizationId, setup.ConversationId, cards[1].Id, setup.OwnerId,
            new("continue-current-plan", null, "denied"));
        Assert.False(denied.Succeeded);
        owner.PermissionLevel = OrganizationPermissionLevel.Owner;
        sources[1].Revision++;
        await db.SaveChangesAsync();
        Assert.Empty(await service.ListPendingForUserAsync(setup.OrganizationId, setup.OwnerId));
        var displayed = await service.ListForMessagesAsync(setup.OrganizationId, setup.ConversationId);
        Assert.Equal("Outdated", displayed[setup.TurnId].Status);
        var stale = await service.AnswerAsync(setup.OrganizationId, setup.ConversationId, cards[1].Id, setup.OwnerId,
            new("continue-current-plan", null, "stale"));
        Assert.False(stale.Succeeded);
        Assert.Equal("Outdated", stale.Decision?.Status);
        Assert.Equal("Pending", sources[1].Status);
    }
}
