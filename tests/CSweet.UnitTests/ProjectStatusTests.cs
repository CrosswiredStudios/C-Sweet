using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.Api.Chat;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Communications;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Sdk = CSweet.Agent.SDK;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed class ProjectStatusTests
{
    private sealed class Lead : Sdk.CSweetAgentBase
    {
        public override string AgentId => "test.project.lead";
        public override string Version => "1.0.0";
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManagerReplySurvivesRestartAndOnlyUpdatesTheRequestersCard(bool card)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new CSweetDbContext(options);
        var org = Guid.NewGuid();
        var lead = Guid.NewGuid();
        var install = Guid.NewGuid();
        var project = Guid.NewGuid();
        OrganizationUser Owner() => new() { Id = Guid.NewGuid(), ApplicationUserId = Guid.NewGuid(), OrganizationId = org,
            PermissionLevel = OrganizationPermissionLevel.Owner, EmployeeType = EmployeeType.Human, DisplayName = "Owner" };
        var human = Owner();
        var other = Owner();
        var unauthorized = Owner();
        unauthorized.PermissionLevel = OrganizationPermissionLevel.Contributor;
        db.AddRange(human, other, unauthorized, new Organization { Id = org, Name = "Test", Status = OrganizationStatus.Active },
            new AgentInstallation { Id = install, BusinessId = org.ToString() },
            new OrganizationUser { Id = lead, OrganizationId = org, DisplayName = "Sam", EmployeeType = EmployeeType.Agent,
                AgentInstallationId = install },
            new Workstream { Id = project, OrganizationId = org, Name = "Harbor", AccountableManagerOrganizationUserId = lead });
        await db.SaveChangesAsync();
        var turns = new ChatTurnService(db);
        var hub = new CommunicationHubService(db, new TestAuditEventWriter(), turns);
        var updates = new ProjectStatusService(db, hub, turns);
        var input = new RequestProjectStatus(Guid.NewGuid(), lead);
        var user = human.ApplicationUserId!.Value;
        Assert.Null(await updates.RequestAsync(org, project, unauthorized.ApplicationUserId!.Value, input, default));
        Assert.Null(await updates.RequestAsync(org, project, user, input with { ManagerId = Guid.NewGuid() }, default));
        Assert.Empty(db.CoreConversations);
        Guid? id;
        if (card)
        {
            id = await updates.RequestAsync(org, project, user, input, default);
            Assert.NotNull(id);
            Assert.Equal(id, await updates.RequestAsync(org, project, user, input, default));
            var waiting = await Read(db, human);
            Assert.True(waiting.StatusChat!.Pending);
            Assert.Null(waiting.LatestLeadUpdate);
            Assert.Null((await Read(db, other)).StatusChat!.ChatId);
        }
        else
        {
            var room = (await hub.CreateAsync(org, human.Id, new(null, null, true, true, [lead]))).Chat!;
            id = (await hub.SendAsync(org, room.Id, human.Id, new("How's Harbor coming along?")))!.Turn!.Id;
        }
        Assert.Equal(id, await turns.ClaimNextAsync("project-manager-test"));
        var turn = await db.ChatTurns.Include(t => t.UserMessage).SingleAsync();
        Assert.Equal(lead, turn.TargetAgentOrganizationUserId);
        var binding = new MemoryRecallDispatchEvidence.Binding(turn.Id, turn.Attempt, org, turn.ConversationId, turn.UserMessageId,
            lead, human.Id, install, new string('A', 64));
        var prompt = await new MemoryRecallDispatchEvidence(db).CapturePromptAsync(binding, null, default);
        Assert.Equal(card ? project : (Guid?)null, prompt.Metadata.WorkContext?.WorkstreamId);
        var delivery = new Sdk.CommunicationMessageReceivedEvent(Guid.NewGuid(), turn.ConversationId.ToString(), human.Id.ToString(),
            prompt.Agent, prompt.Metadata.Context, turn.Id, turn.Attempt, turn.UserMessageId) { WorkContext = prompt.Metadata.WorkContext };
        const string answer = "Testing is underway.";
        var runtime = new Sdk.AgentTestRuntime()
            .RegisterCapability<W.ReadWorkstreamRequest, W.WorkstreamDetail>(Sdk.PlatformCapabilities.WorkstreamRead, (r, _) =>
                Task.FromResult(new W.WorkstreamDetail(r.WorkstreamId, "Harbor", "", [], "Testing", "Active", lead,
                    null, null, null, null, null, null, null, 1)))
            .RegisterCapability<JsonElement, JsonElement>(Sdk.PlatformCapabilities.LlmChatStream, (r, _) =>
                Task.FromResult(JsonSerializer.SerializeToElement(new { role = "assistant",
                    text = r.GetRawText().Contains("current message solely") ? """{"project":"Harbor"}""" : JsonSerializer.Serialize(new { summary = answer }) })));
        var host = new AgentTestHost(new Lead(), runtime, new(lead.ToString(), "Sam", null, null, null, [], null, null, null),
            org.ToString(), install.ToString());
        Assert.True((await host.DeliverEventAsync(Sdk.CommunicationEvents.MessageReceived, delivery)).Succeeded);
        var final = Assert.Single(runtime.Progress).Deserialize<AssistantResponseChunk>(JsonSerializerOptions.Web)!;
        var chunk = new ChatStreamChunk(final.Sequence, final.Delta, final.IsFinal, final.Error, final.Kind, final.Metadata, final.Attempt);
        Assert.Null(ChatTurnWorker.StatusProjectId(chunk with { IsFinal = false }, prompt.Metadata.Context));
        Assert.Null(ChatTurnWorker.StatusProjectId(chunk, new Dictionary<string, string>()));
        var target = ChatTurnWorker.StatusProjectId(chunk, prompt.Metadata.Context);
        Assert.Equal(project, target);
        var reply = await new ConversationService(db).AppendMessageAsync(turn.ConversationId, ConversationRole.Assistant, final.Delta);
        var saved = await db.CoreConversationMessages.SingleAsync(m => m.Id == reply.Id);
        saved.ChatTurnId = turn.Id;
        await ProjectStatusService.TagReplyAsync(db, turn, saved, target!.Value, default);
        turn.AssistantMessageId = saved.Id;
        await db.SaveChangesAsync();
        Assert.Null((await Read(db, human)).LatestLeadUpdate);
        await turns.CompleteAsync(turn.Id, saved.Id, memoryWarning: true);

        await using var restarted = new CSweetDbContext(options);
        var again = new ChatTurnService(restarted);
        var history = new CommunicationHubService(restarted, new TestAuditEventWriter(), again);
        var service = new ProjectStatusService(restarted, history, again);
        await again.CompleteAsync(turn.Id, saved.Id, false);
        if (card) Assert.Equal(id, await service.RequestAsync(org, project, user, input, default));
        await Assert.ThrowsAsync<ProjectStatusCooldownException>(() =>
            service.RequestAsync(org, project, user, input with { RequestId = Guid.NewGuid() }, default));
        var current = await Read(restarted, human);
        Assert.False(current.StatusChat!.Pending);
        Assert.False(current.StatusChat.Failed);
        Assert.Equal(reply.Id, current.StatusChat.MessageId);
        Assert.Equal(answer, current.LatestLeadUpdate!.Data.Summary);
        Assert.Equal(lead, current.LatestLeadUpdate.ReporterId);
        Assert.Equal(saved.CreatedAt, current.LatestLeadUpdate.PublishedAt);
        Assert.Equal(turn.CreatedAt.AddMinutes(1), current.StatusChat.NextRequestAt);
        Assert.Null((await Read(restarted, other)).LatestLeadUpdate);
        Assert.Single(restarted.ChatTurns);
        Assert.Equal(2, (await history.ListMessagesAsync(org, turn.ConversationId, human.Id))!.Count);
        Assert.Equal(card ? 2 : 1, await restarted.ApplicationRealtimeOutbox.CountAsync(x => x.EventType == CommunicationEvents.ProjectStatusUpdated));
        Assert.Empty(restarted.Set<CompanyDashboardReport>());

        // Simulate a later refresh. Cancellation and failure leave the earlier answer and timestamp untouched.
        (await restarted.ChatTurns.SingleAsync()).CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2);
        await restarted.SaveChangesAsync();
        var refresh = await service.RequestAsync(org, project, user, input with { RequestId = Guid.NewGuid() }, default);
        Assert.True((await Read(restarted, human)).StatusChat!.Pending);
        if (card) Assert.True(await again.CancelAsync(org, refresh!.Value));
        else await again.SetStatusAsync(refresh!.Value, "Failed", "timeout");
        var retained = await Read(restarted, human);
        Assert.Equal(!card, retained.StatusChat!.Failed);
        Assert.False(retained.StatusChat.Pending);
        Assert.Equal(current.LatestLeadUpdate, retained.LatestLeadUpdate);
        await Assert.ThrowsAsync<ProjectStatusCooldownException>(() => again.RetryAsync(org, refresh.Value));
        Assert.Equal(2, await restarted.ChatTurns.CountAsync());

        async Task<ProjectPortfolioItem> Read(CSweetDbContext database, OrganizationUser viewer)
        {
            List<ProjectPortfolioItem> items = [new(project, "Harbor", "", "Active", "Testing", null, null, lead, null,
                null, null, 1, DateTimeOffset.UtcNow, 0, 0, 0, 0, 0, null) { AccountableManagerName = "Sam" }];
            await ProjectStatusService.PopulateAsync(database, viewer, items, default);
            return items.Single();
        }
    }
}
