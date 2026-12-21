using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.AI.Providers;
using CSweet.Application.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unfamiliar_failure_explains_one_comment_without_changing_the_retry(bool software)
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: software);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var first = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        await platform.ReportRenewalInterruptionAsync(first,
            "agent-failure:v1;code=extension.interrupted;retryable=true;capability=work.item.comments.read;httpStatus=503;exceptionMessage=private-value");
        var db = platform.Db;
        var failure = await db.WorkItemComments.SingleAsync(c => c.WorkItemId == assignment.TaskItemId && c.Kind == "agent.failure");
        Assert.Equal("comments/unavailable", failure.FailureExplanationRequest);
        var original = failure.Body;
        Assert.Contains("try again automatically", original);
        await team.RestartAndRedeliverAsync();
        var retry = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        Assert.Equal(assignment.TaskItemId, retry.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.TaskItemId);
        Assert.Equal(platform.Engineer.AgentInstallationId, (await db.AgentWorkItems.SingleAsync(x => x.Id == retry.WorkId)).AgentInstallationId);
        var client = new WordingFixture();
        Assert.True(await new TicketFailureExplanationService(db, client, client).ProcessNextAsync(default));
        await team.RestartAndRedeliverAsync();
        Assert.False(await new TicketFailureExplanationService(db, client, client).ProcessNextAsync(default));
        Assert.Equal(1, client.Calls);
        Assert.Null(await platform.ClaimAsync());
        var comments = await db.WorkItemComments.AsNoTracking().Where(c => c.WorkItemId == assignment.TaskItemId).ToListAsync();
        var explained = Assert.Single(comments, c => c.Kind == "agent.failure");
        Assert.Equal(failure.Id, explained.Id);
        Assert.Equal(original, explained.Body);
        Assert.Equal(WordingFixture.Answer + " C-Sweet will try again automatically.", TicketFailureLanguage.Display(explained));
        Assert.Single(comments, c => c.Kind == "agent.recovery");
        Assert.Single(await db.AgentRunLogs.Where(l => l.InvocationKind == "ticket-explanation" && l.WorkItemId == assignment.TaskItemId).ToListAsync());
    }

    private sealed class WordingFixture : IAgentInstallationConfigurationService, ILlmProviderFactory, IChatClient
    {
        internal const string Answer = "I couldn't read the comments because the service was unavailable.";
        internal int Calls;
        private readonly Guid provider = Guid.NewGuid();
        public Task<AgentInstallationConfigurationSnapshot?> GetAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<AgentInstallationConfigurationSnapshot?>(new(id, "1", new Dictionary<string, JsonElement>
                { ["llmProviderId"] = JsonSerializer.SerializeToElement(provider) }, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        public Task<AgentInstallationConfigurationSnapshot> SaveAsync(Guid id, string version,
            IReadOnlyDictionary<string, JsonElement> settings, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IChatClient> CreateChatClientAsync(Guid id, CancellationToken ct = default)
        {
            Assert.Equal(provider, id);
            return Task.FromResult<IChatClient>(this);
        }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            var prompt = string.Join(" ", messages.Select(x => x.Text));
            Assert.DoesNotContain("private-value", prompt);
            Assert.DoesNotContain("extension.interrupted", prompt);
            Assert.Contains("read the comments", prompt);
            Assert.Equal(512, options!.MaxOutputTokens);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, Answer)));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class WordingLiveAttribute : FactAttribute
    {
        public WordingLiveAttribute()
        {
            if (TestModelEndpoint.FromEnvironment("CSWEET_PROOF") is null) Skip = "Configure a local inference endpoint.";
        }
    }

    [WordingLive, Trait("Category", "LocalInference")]
    public async Task Unfamiliar_failure_model_writes_only_supported_facts()
    {
        using var client = TestModelEndpoint.FromEnvironment("CSWEET_PROOF")!.CreateChatClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var text = await TicketFailureLanguage.WriteAsync(client, "comments/unavailable", 512, timeout.Token);
        Assert.NotNull(text);
        Assert.Contains("unavailable", text);
        output.WriteLine(text);
    }
}
