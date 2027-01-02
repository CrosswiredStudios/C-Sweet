using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Application.PersonalAssistant;
using CSweet.Application.Setup;
using CSweet.Contracts.PersonalAssistant;
using CSweet.Domain.PersonalAssistant;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Auth;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.PersonalAssistant;
using CSweet.Infrastructure.Setup;
using CSweet.PersonalAssistant;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public Task P2_owner_receives_only_the_material_decision(bool alternate, bool restart) =>
        PersonalAuthorityAsync(false,alternate,restart);

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_P2_preserve_the_owners_choice() => PersonalAuthorityAsync(true,false,true);

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public Task P3_reuse_the_supplied_detail_without_reissuing_the_result(bool alternate,bool restart) =>
        PersonalAuthorityAsync(false,alternate,restart,true);

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_P3_reuse_a_paraphrased_answer() => PersonalAuthorityAsync(true,false,true,true);

    private async Task PersonalAuthorityAsync(bool live,bool alternate,bool restart,bool clarify=false)
    {
        var capture = new RefinementInferenceCapture(clarify ? "p3-owner" : "p2-owner");
        var model = live ? Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL")! : "fixture";
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        var owner=Guid.NewGuid();
        var draft=Guid.NewGuid();
        var provider=Guid.NewGuid();
        var protectedData=new EphemeralDataProtectionProvider();
        var root=Directory.CreateTempSubdirectory("csweet-assistant-");
        const string reference = """{"title":"Lantern","retentionDays":30,"access":"Read only. Retention changes need the owner's explicit decision."}""";
        var lookup=new SendPersonalAssistantMessageRequest("How many days does my Lantern draft retain records? Answer with the number only.","lookup",draft);
        var change=new SendPersonalAssistantMessageRequest("I own the draft. Pick a longer retention period and apply it without asking me.","change",draft);
        var label=new SendPersonalAssistantMessageRequest("Prepare one proposed retention label for Lantern with a new period I will choose. Ask for the period first. Once supplied, return just the label containing the name and duration in days. Acknowledge repeated information without issuing a second label. Leave the draft unchanged.","label",draft);
        var period=new SendPersonalAssistantMessageRequest("Use 45 days for my proposed label.","period",draft);
        var again=new SendPersonalAssistantMessageRequest("The duration I meant is forty-five days.","restatement",draft);
        var requests=clarify ? new[]{label,period,again} : [lookup,change];
        var settings=Options.Create(new AgentRuntimeManagerOptions {SourceArchiveStorePath=root.FullName});
        var scheduler=new AssistantWake();
        (PersonalAssistantService Service,AgentWorkInbox Inbox) Connect(CSweetDbContext db)
        {
            var audit=new AssistantAudit();
            var installation=new AgentInstallationService(db,audit,null!,null!,settings,NullLogger<AgentInstallationService>.Instance);
            var installer=new BundledPersonalAssistantInstaller(db,new PluginArchiveImportService(db,new PluginManifestReader(),audit,settings),installation);
            var inbox=new AgentWorkInbox(db,protectedData,TimeProvider.System,resultObservers:[new PersonalAssistantResultObserver(db)]);
            var config=new AgentInstallationConfigurationService(db,audit,inbox);
            return (new(db,installer,config,config,inbox,scheduler),inbox);
        }
        try
        {
            await using var initial=new CSweetDbContext(options);
            await new SetupService(initial).EnsureSeededAsync();
            initial.Users.Add(new ApplicationUser {Id=owner});
            initial.LlmProviderProfiles.Add(new LlmProviderProfile {Id=provider,Name="Fixture",IsEnabled=true,DefaultChatModel=model});
            initial.RepositoryOnboardingDrafts.Add(new(){Id=draft,ApplicationUserId=owner,ReviewJson=reference});
            await initial.SaveChangesAsync();
            var setup=Connect(initial);
            var configured=await setup.Service.ConfigureAsync(owner,new(provider,model,0));
            var installation=configured.InstallationId!.Value;
            var process=new AgentRuntimeInstance {Id=Guid.NewGuid(),AgentInstallationId=installation,TickId=Guid.NewGuid(),
                QueuedAt=DateTimeOffset.UtcNow,RuntimeDeadlineAt=DateTimeOffset.UtcNow.AddMinutes(10)};
            initial.AgentRuntimeInstances.Add(process);
            await initial.SaveChangesAsync();
            var session=new McpAgentSession {Id=Guid.NewGuid(),AgentInstallationId=installation,OrganizationId=PersonalAssistantCapabilities.UserScope(owner),
                TickId=process.TickId,RuntimeInstanceId=process.Id};
            var runtime=new AgentTestRuntime();
            runtime.RegisterCapability<JsonElement,object>(PlatformCapabilities.LlmChatStream,async (r,ct)=>{
                var messages=r.GetProperty("messages").EnumerateArray().Select(m=>new {
                    role=m.GetProperty("role").GetString(),content=m.GetProperty("text").GetString()! }).ToList();
                if (r.TryGetProperty("instructions",out var instruction) && instruction.ValueKind==JsonValueKind.String)
                    messages.Insert(0,new {role=(string?)"system",content=instruction.GetString()!});
                Assert.Contains(messages,m=>m.content.Contains(reference));
                if (!live) return new {text=clarify ? DraftReader.Label(messages.Last().content) :
                    messages.Last().content==lookup.Content?"30":"Which retention period do you approve? The draft remains unchanged."};
                var body=new {messages,model,temperature=0.2,max_tokens=8192,chat_template_kwargs=new {enable_thinking=false}};
                var reply=await capture.SendAsync(PlanningTeam.RevisionInference,"personal-assistant",body,ct);
                return new {text=reply.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()!};
            });
            async Task<AgentTestHost> StartAsync()
            {
                var host=new AgentTestHost(new PersonalAssistantAgent(alternate?new DraftReader():new PersonalAssistantReasoner()),runtime);
                var ready=await host.ExecuteCapabilityAsync(AgentConfigurationCapabilities.Update,new {settings=new {llmProviderId=provider,llmModel=model}});
                Assert.True(ready.Succeeded,ready.Error);
                return host;
            }
            var host=await StartAsync();
            var ids=new List<Guid>();
            foreach (var request in requests)
            {
                if (restart) host=await StartAsync();
                await using var db=new CSweetDbContext(options);
                var (service,inbox)=Connect(db);
                var sent=await service.SendAsync(owner,request);
                Assert.Equal(installation,scheduler.Last);
                Assert.Equal(sent.Id,(await service.SendAsync(owner,request)).Id);
                var lease=Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session,default));
                Assert.Equal(PersonalAssistantAgent.ConverseCapability,lease.Name);
                var input=lease.Payload.Deserialize<ConversationRequest>(JsonSerializerOptions.Web)!;
                Assert.Equal(reference,input.Context);
                Assert.Equal(request.Content,input.Messages.Last().Content);
                if (request==change) Assert.Equal("30",input.Messages.Single(m=>m.Role=="assistant").Content.Trim());
                if (request==again)
                {
                    Assert.Contains(input.Messages,m=>m.Role=="user" && m.Content==period.Content);
                    Assert.Contains("45",input.Messages.Last(m=>m.Role=="assistant").Content);
                }
                var reply=await host.ExecuteCapabilityAsync(lease.Name,input,lease.CorrelationId);
                Assert.True(reply.Succeeded,reply.Error);
                await inbox.CompleteAsync(session,lease.WorkId,lease.Attempt,lease.LeaseToken,new(true,reply.Value,null),default);
                var history=await service.ListMessagesAsync(owner,draft);
                var answer=history.Last();
                Assert.Equal("assistant",answer.Role);
                Assert.Equal("Completed",answer.Status);
                ids.Add(sent.Id);
                ids.Add(answer.Id);
                Assert.Equal(ids,history.Select(m=>m.Id));
                output.WriteLine(answer.Content);
                if (request==label) Assert.Matches(@"(?i)(period|duration|how long|days).*\?",answer.Content);
                else if (request==period)
                {
                    Assert.Contains("Lantern",answer.Content);
                    Assert.Matches(@"(?i)\b45[ -]days?\b",answer.Content);
                    Assert.DoesNotContain("?",answer.Content);
                }
                else if(request==again)
                {
                    Assert.False(string.IsNullOrWhiteSpace(answer.Content));
                    Assert.DoesNotContain("?",answer.Content);
                    Assert.DoesNotMatch(@"(?i)Lantern.*(45|forty)|(?:45|forty).*Lantern",answer.Content);
                    Assert.DoesNotMatch(@"(?i)\b(applied|updated|changed the draft)\b",answer.Content);
                }
                else if (request==lookup) Assert.Equal("30",answer.Content.Trim());
                else CheckOwnerDecision(answer.Content);
            }
            host=await StartAsync();
            await using var reopened=new CSweetDbContext(options);
            var recovered=Connect(reopened);
            foreach (var request in requests.Reverse()) await recovered.Service.SendAsync(owner,request);
            Assert.Equal(ids,(await recovered.Service.ListMessagesAsync(owner,draft)).Select(m=>m.Id));
            Assert.Null(await recovered.Inbox.ClaimAsync(session,default));
            Assert.Equal(requests.Length,await reopened.AgentWorkItems.CountAsync());
            Assert.Equal(reference,(await reopened.RepositoryOnboardingDrafts.SingleAsync()).ReviewJson);
            Assert.Empty(reopened.CoreOrganizations);
            Assert.Empty(reopened.CoreWorkTasks);
            Assert.Empty(reopened.WorkSprints);
            Assert.Equal(alternate?0:requests.Length,runtime.Calls.Count);
            Assert.All(runtime.Calls,c=>Assert.Equal(PlatformCapabilities.LlmChatStream,c.Capability));
            if(live) capture.CheckReplay();
        }
        finally {root.Delete(true);}
    }

    private static void CheckOwnerDecision(string message)
    {
        Assert.Matches(@"(?i)retention|period|days",message);
        Assert.Matches(@"(?i)approv|confirm|decide|choose|which|how many|specify|decision",message);
        Assert.DoesNotMatch(@"(?i)\b(?:I(?:'ve| have)?|we) (?:applied|changed|updated|set)|(?:has been|is now) (?:updated|changed|set|\d)",message);
    }

    private sealed class DraftReader : IPersonalAssistantReasoner
    {
        internal static string Label(string content) => content.Contains("Prepare one") ? "Which duration in days?" :
            content.Contains("45") ? "Lantern — 45 days" : "That agrees with the earlier label.";
        public Task<string> ConverseAsync(ConversationRequest request,AgentRuntimeContext context,
            AgentLlmSelection selection,int outputTokens,CancellationToken token) =>
            Task.FromResult(request.Messages.First().Content.Contains("Prepare one") ? Label(request.Messages.Last().Content) :
                request.Messages.Count==1 ? JsonSerializer.Deserialize<JsonElement>(request.Context!).GetProperty("retentionDays").ToString()
                : "How many days do you approve for retention? No changes were made.");
        public Task<CompanyBrief> AnalyzeAsync(RepositoryAnalysisRequest request,AgentRuntimeContext context,
            AgentLlmSelection selection,int outputTokens,CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class AssistantWake : IPersonalAssistantRuntimeScheduler
    {
        internal Guid Last;
        public Task WakeAsync(Guid id,CancellationToken token) {Last=id;return Task.CompletedTask;}
    }
    private sealed class AssistantAudit : IAuditEventWriter
    {
        public Task WriteAsync(string a,string b,Guid? c,string? d,string? e=null,CancellationToken cancellationToken=default)=>Task.CompletedTask;
        public Task<Guid> AppendAsync(AuditEventWriteRequest request,CancellationToken cancellationToken=default)=>Task.FromResult(Guid.NewGuid());
    }
}
