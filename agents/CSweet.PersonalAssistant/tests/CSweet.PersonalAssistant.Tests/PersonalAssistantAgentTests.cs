using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using System.Text.Json;

namespace CSweet.PersonalAssistant.Tests;

public sealed class PersonalAssistantAgentTests
{
    [Fact, Trait("Category","AgentHarness")]
    public async Task Reference_answer_preserves_user_scope_without_business_capabilities()
    {
        var reported = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"qwen-reference-answer.txt"));
        Assert.Contains("3072",reported);
        var runtime = new AgentTestRuntime();
        runtime.RegisterCapability<JsonElement,object>(PlatformCapabilities.LlmChatStream,(request,_) => {
            var messages = request.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("text").GetString()).ToArray();
            Assert.Contains("response format",messages[0]);
            Assert.Contains("3072",messages[1]);
            Assert.Contains("4187",messages[1]);
            Assert.Contains("current extension",messages.Last());
            return Task.FromResult<object>(new { text="4187" });
        });
        var host = new AgentTestHost(new PersonalAssistantAgent(new PersonalAssistantReasoner()),runtime);
        var configured = await host.ExecuteCapabilityAsync(AgentConfigurationCapabilities.Update,
            new {settings=new {llmProviderId=Guid.NewGuid().ToString(),llmModel="fixture"}});
        Assert.True(configured.Succeeded,configured.Error);
        var reply = await host.ExecuteCapabilityAsync(PersonalAssistantAgent.ConverseCapability,
            new ConversationRequest([new("user","Give only the current extension from my note.")],
                "Current collection desk extension 4187. Former extension 3072 is retired."));
        Assert.True(reply.Succeeded,reply.Error);
        Assert.Equal("4187",reply.Value!.Value.GetProperty("message").GetString());
        Assert.Equal(PlatformCapabilities.LlmChatStream,Assert.Single(runtime.Calls).Capability);
    }

    [Fact]
    public async Task StandardSdkConfigurationSelectsProviderModelAndBudget()
    {
        var reasoner = new FakeReasoner(); var agent = new PersonalAssistantAgent(reasoner);
        var runtime = new AgentTestRuntime(); var provider = Guid.NewGuid();
        var configured = await runtime.ExecuteCapabilityAsync(agent, AgentConfigurationCapabilities.Update,
            new { settings = new { llmProviderId = provider.ToString(), llmModel = "test-model", maxContextWindowTokens = 65536, maxOutputTokens = 8192 } });
        Assert.True(configured.Succeeded, configured.Error);
        var result = await runtime.ExecuteCapabilityAsync(agent, PersonalAssistantAgent.ConverseCapability,
            new ConversationRequest([new("user", "Help me onboard my game.")], null));
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("Let's prepare your brief.", result.Value!.Value.GetProperty("message").GetString());
        Assert.Equal(provider, reasoner.Selection!.ProviderProfileId);
        Assert.Equal("test-model", reasoner.Selection.Model);
        Assert.Equal(8192, reasoner.OutputTokens);
        Assert.Single(runtime.Progress);
    }

    [Fact]
    public async Task MissingConfigurationAndUnsupportedCapabilityFailSafely()
    {
        var agent = new PersonalAssistantAgent(new FakeReasoner()); var runtime = new AgentTestRuntime();
        Assert.False((await runtime.ExecuteCapabilityAsync(agent, PersonalAssistantAgent.ConverseCapability, new { messages = new[] { new { role = "user", content = "Hi" } } })).Succeeded);
        var unsupported = await runtime.ExecuteCapabilityAsync(agent, "business.manage.v1", new { });
        Assert.False(unsupported.Succeeded); Assert.Contains("not supported", unsupported.Error);
    }

    [Fact]
    public async Task OutputBudgetMustFitContextWindow()
    {
        var result = await new AgentTestRuntime().ExecuteCapabilityAsync(new PersonalAssistantAgent(new FakeReasoner()),
            AgentConfigurationCapabilities.Update, new { settings = new { llmProviderId = Guid.NewGuid().ToString(), llmModel = "model", maxContextWindowTokens = 8192, maxOutputTokens = 8192 } });
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task NullMessagesFailWithoutCallingModel()
    {
        var reasoner = new FakeReasoner(); var agent = new PersonalAssistantAgent(reasoner); var runtime = new AgentTestRuntime();
        await runtime.ExecuteCapabilityAsync(agent, AgentConfigurationCapabilities.Update, new { settings = new { llmProviderId = Guid.NewGuid().ToString(), llmModel = "model" } });
        var result = await runtime.ExecuteCapabilityAsync(agent, PersonalAssistantAgent.ConverseCapability, new { messages = new object?[] { null } });
        Assert.False(result.Succeeded); Assert.Null(reasoner.Selection);
    }

    [Fact]
    public async Task UngrantedBusinessAccessIsDenied()
    {
        var error = await Assert.ThrowsAsync<PlatformCapabilityException>(() => new AgentTestRuntime().CreateContext().Platform.ReadBusinessProfileAsync());
        Assert.Equal(PlatformCapabilityErrorCode.Denied, error.Code);
    }

    private sealed class FakeReasoner : IPersonalAssistantReasoner
    {
        public AgentLlmSelection? Selection; public int OutputTokens;
        public Task<string> ConverseAsync(ConversationRequest request, AgentRuntimeContext context, AgentLlmSelection selection, int outputTokens, CancellationToken token)
        { Selection = selection; OutputTokens = outputTokens; return Task.FromResult("Let's prepare your brief."); }
        public Task<CompanyBrief> AnalyzeAsync(RepositoryAnalysisRequest request, AgentRuntimeContext context, AgentLlmSelection selection, int outputTokens, CancellationToken token) => throw new NotSupportedException();
    }
}
