using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.Contracts.Communications;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Communications;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.UI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.JSInterop;
using Sdk = CSweet.Agent.SDK;

namespace CSweet.UnitTests;

// The browser has no unfinished upload to restore for this conversation.
internal sealed class EmptyUploadModule : IJSRuntime, IJSObjectReference
{
    public ValueTask<T> InvokeAsync<T>(string id, object?[]? args) => InvokeAsync<T>(id, default, args);
    public ValueTask<T> InvokeAsync<T>(string id, CancellationToken ct, object?[]? args) =>
        ValueTask.FromResult(id == "import" ? (T)(object)this : default!);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class AgentConversationTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(null)]
    [InlineData("[personal 2026] review bank")]
    [InlineData("Campaign studio · Caption\nRevise the caption\n--- Context ---\nLocal offers")]
    public async Task LostConfirmationQueuesOneDirectTurnAndRecoversTheAgentsReply(string? content)
    {
        content ??= new string('x', 70_000) + " final instructions";
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid();
        var member = Guid.NewGuid();
        var agent = Guid.NewGuid();
        var installation = Guid.NewGuid();
        db.AddRange(new Organization { Id = org, Name = "Example", Status = OrganizationStatus.Active },
            new OrganizationUser { Id = member, OrganizationId = org, DisplayName = "Owner", IsActive = true,
                PermissionLevel = OrganizationPermissionLevel.Owner, EmployeeType = EmployeeType.Human },
            new OrganizationUser { Id = agent, OrganizationId = org, DisplayName = "Reviewer", IsActive = true,
                AgentInstallationId = installation, EmployeeType = EmployeeType.Agent });
        await db.SaveChangesAsync();

        var turns = new ChatTurnService(db);
        var hub = new CommunicationHubService(db, new TestAuditEventWriter(), turns);
        var transport = new HubTransport(org, member, hub, turns);
        using var http = new HttpClient(transport) { BaseAddress = new Uri("https://localhost/") };
        var service = new AgentConversationService(http, new ChatTurnApiClient(http));
        var panel = service.Create(org, member, agent);
        var otherPanel = service.Create(org, member, agent);
        await Assert.ThrowsAsync<HttpRequestException>(() => panel.SendAsync(content, [], default));
        Assert.True(panel.HasUnconfirmedMessage);
        var accepted = await db.ChatTurns.AsNoTracking().SingleAsync();
        await panel.SendAsync(content, [], default);
        Assert.False(panel.HasUnconfirmedMessage);
        Assert.Equal(accepted.Id, panel.Turn!.Id);
        Assert.Equal(agent, accepted.TargetAgentOrganizationUserId);
        Assert.Null(otherPanel.ChatId);
        Assert.Null(otherPanel.Turn);
        Assert.Single(await db.ChatTurns.ToListAsync());
        var message = await db.CoreConversationMessages.AsNoTracking().SingleAsync();
        Assert.Equal(content, message.Content);
        Assert.Equal(member, message.SenderOrganizationUserId);
        Assert.Equal(accepted.Id, await turns.ClaimNextAsync("module-worker"));
        var lease = await db.ChatTurns.AsNoTracking().SingleAsync();
        Assert.Equal("module-worker", lease.LeaseOwner);
        Assert.Null(await turns.ClaimNextAsync("duplicate-worker"));

        var runtime = new Sdk.AgentTestRuntime();
        var host = new AgentTestHost(new Reviewer(), runtime, businessId: org.ToString(), installationId: installation.ToString());
        var delivery = new Sdk.CommunicationMessageReceivedEvent(Guid.NewGuid(), message.ConversationId.ToString(),
            member.ToString(), message.Content, null, lease.Id, lease.Attempt, message.Id);
        Assert.True((await host.DeliverEventAsync(Sdk.CommunicationEvents.MessageReceived, delivery)).Succeeded);
        var final = Assert.Single(runtime.Progress.Select(x => x.Deserialize<Sdk.AgentTurnStreamEvent>(JsonSerializerOptions.Web)!),
            x => x.IsFinal);
        Assert.Equal(lease.Id, final.TurnId);
        Assert.Equal(lease.ConversationId.ToString(), final.ConversationId);
        var reply = await new ConversationService(db).AppendMessageAsync(lease.ConversationId, ConversationRole.Assistant, final.Delta);
        await turns.ReplaceOutputAsync(lease.Id, final.Delta);
        await turns.CompleteAsync(lease.Id, reply.Id, false);

        // Drop the event stream too. Only the authorized turn and history reads can complete the panel.
        await panel.ObserveAsync(_ => throw new InvalidOperationException("Unexpected preview"), default);
        Assert.False(panel.AwaitingReply);
        Assert.Equal($"Received {content}", panel.Turn.PartialResponse);
        Assert.Equal(reply.Id, panel.Turn.AssistantMessageId);
        var latest = Assert.Single(await panel.ReadRecentAsync(1, default));
        Assert.Equal(agent, latest.SenderOrganizationUserId);
        Assert.Equal(reply.Id, latest.Id);
        Assert.Equal(2, await db.CoreConversationMessages.CountAsync());
        Assert.Single(await db.ChatTurns.ToListAsync());
    }

    private sealed class Reviewer : Sdk.CSweetAgentBase
    {
        public override string AgentId => "test.module.reviewer";
        public override string Version => "1.0.0";
        public override async Task HandleEventAsync(Sdk.AgentEventEnvelope envelope, Sdk.AgentRuntimeContext context,
            CancellationToken ct)
        {
            var message = envelope.Data.Deserialize<Sdk.CommunicationMessageReceivedEvent>(JsonSerializerOptions.Web)!;
            await using var stream = context.CreateTurnStream(message.ConversationId, message.TurnId, message.Attempt);
            await stream.CommitAsync($"Received {message.Message}", ct);
        }
    }

    private sealed class HubTransport(Guid org, Guid member, CommunicationHubService hub, ChatTurnService turns) : HttpMessageHandler
    {
        private Guid _room, _turn;
        private static HttpResponseMessage Ok(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var root = $"/api/organizations/{org}/communications/hub/chats";
            if (path == root && request.Method == HttpMethod.Post)
            {
                var input = await request.Content!.ReadFromJsonAsync<CreateCommunicationChatRequest>(ct);
                var room = (await hub.CreateAsync(org, member, input!, ct)).Chat!;
                _room = room.Id;
                return Ok(room);
            }
            if (path == $"{root}/{_room}/messages")
            {
                if (request.Method == HttpMethod.Get)
                    return Ok((await hub.ListMessagesAsync(org, _room, member, cancellationToken: ct))!);
                var input = await request.Content!.ReadFromJsonAsync<SendCommunicationMessageRequest>(ct);
                var sent = await hub.SendAsync(org, _room, member, input!, ct);
                if (_turn != Guid.Empty) return Ok(sent!);
                _turn = sent!.Turn!.Id;
                throw new HttpRequestException("Confirmation lost after commit.");
            }
            var turnPath = $"{root}/{_room}/turns/{_turn}";
            if (path == turnPath + "/events") return new(HttpStatusCode.ServiceUnavailable);
            Assert.Equal(turnPath, path);
            return Ok((await turns.GetAsync(org, _turn, ct))!);
        }
    }
}
