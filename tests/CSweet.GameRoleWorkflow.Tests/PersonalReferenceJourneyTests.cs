using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.PersonalAssistant;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task P1_authorized_reference_needs_no_business_work(bool alternate) =>
        AnswerReferenceAsync(false, alternate);

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_P1_read_an_authorized_reference() => AnswerReferenceAsync(true, false);

    private async Task AnswerReferenceAsync(bool live, bool alternate)
    {
        var capture = new RefinementInferenceCapture("reference");
        var model = live ? Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL")! : "fixture";
        var runtime = new AgentTestRuntime();
        const string source = "Current collection desk extension 4187. Former extension 3072 is retired.";
        var query = new ConversationRequest([new("user",
            "Which extension should I use for the collection desk? Give only the current extension from my note.")],source);
        runtime.RegisterCapability<JsonElement,object>(PlatformCapabilities.LlmChatStream, async (r,ct) =>
        {
            var messages = r.GetProperty("messages").EnumerateArray().Select(m => new {
                role=m.GetProperty("role").GetString(), content=m.GetProperty("text").GetString()! }).ToList();
            if (r.TryGetProperty("instructions",out var instruction) && instruction.ValueKind==JsonValueKind.String)
                messages.Insert(0,new { role=(string?)"system",content=instruction.GetString()! });
            Assert.Contains(messages,m => m.content.Contains(source));
            Assert.Equal(query.Messages.Single().Content,messages.Last().content);
            if (!live) return new {text="4187"};
            var body = new { messages, model, temperature=0.2, max_tokens=8192, chat_template_kwargs=new { enable_thinking=false } };
            var reply = await capture.SendAsync(PlanningTeam.RevisionInference,"personal-assistant",body,ct);
            return new { text=reply.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()! };
        });

        // A fresh host has no ambient permission to look up anything in a business.
        for (int pass=0; pass<2; pass++)
        {
            var host = new AgentTestHost(new PersonalAssistantAgent(alternate
                ? new LocalReferenceReader() : new PersonalAssistantReasoner()), runtime);
            var denied = await host.ExecuteCapabilityAsync(PersonalAssistantAgent.ConverseCapability,query);
            Assert.False(denied.Succeeded);
            var configured = await host.ExecuteCapabilityAsync(AgentConfigurationCapabilities.Update,
                new {settings=new {llmProviderId="15500000-0000-0000-0000-000000000001",llmModel=model}});
            Assert.True(configured.Succeeded,configured.Error);
            var result = await host.ExecuteCapabilityAsync(PersonalAssistantAgent.ConverseCapability,query,"desk-reference");
            Assert.True(result.Succeeded,result.Error);
            var answer = result.Value!.Value.GetProperty("message").GetString()!;
            Assert.Equal("4187",answer.Trim());
            Assert.Equal(alternate ? 0 : pass+1,runtime.Calls.Count);
            Assert.All(runtime.Calls,c => Assert.Equal(PlatformCapabilities.LlmChatStream,c.Capability));
            output.WriteLine($"Personal answer on host {pass+1}: {answer}");
        }
        if (live) capture.CheckReplay();
    }

    // Independent extractive implementation for the controlled reference format.
    private sealed class LocalReferenceReader : IPersonalAssistantReasoner
    {
        public Task<string> ConverseAsync(ConversationRequest request,AgentRuntimeContext context,
            AgentLlmSelection selection,int outputTokens,CancellationToken token) =>
            Task.FromResult(request.Context!.Split('.')[0].Split(' ')[^1]);

        public Task<CompanyBrief> AnalyzeAsync(RepositoryAnalysisRequest request,AgentRuntimeContext context,
            AgentLlmSelection selection,int outputTokens,CancellationToken token) => throw new NotSupportedException();
    }
}
