extern alias Technical;
extern alias Producer;
using System.Reflection;
using CSweet.Agent.Testing;
using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;
using TechnicalAgent=Technical::CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent;
using ProducerAgent=Producer::CSweet.Agent.Producer.VideoGame.SpecialistAgent;
namespace CSweet.GameRoleWorkflow.Tests;

public sealed class PublicRefinementJourneyTests
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    [Trait("Category","AgentHarness")]
    [Theory]
    [InlineData("Classic Breakout","game-engineer")]
    [InlineData("Interacting power-ups","game-designer")]
    [InlineData("Turn-based tactics","external-tactics-specialist")]
    public async Task ActualTechnicalAndProducerCallbacksUseTheSamePublicProtocolWithoutRequiringASharedRoleLayout(string outcome,string role)
        => await RunAsync(outcome,role,false);

    [Trait("Category","AgentHarness")]
    [LiveRefinement, Trait("Category","LiveModel")]
    public async Task LivePublicRefinement() => await RunAsync("A browser canvas with keyboard movement, a start button and a mute toggle. The mute toggle currently changes nothing. Verify keyboard and pointer input.", "game-engineer",true);

    public sealed class LiveRefinementAttribute : FactAttribute
    {
        public LiveRefinementAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL_URL")) ||
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL")))
                Skip = "Configure a test inference provider for the synthetic browser scenario.";
        }
    }

    [Theory,Trait("Category","AgentHarness")]
    [InlineData("roleKey","software-developer")]
    [InlineData("title","software-developer")]
    [InlineData("self","software-developer")]
    [InlineData("cycle","software-developer")]
    [InlineData("roleKey","external-document-author")]
    [InlineData("title","external-document-author")]
    [InlineData("self","external-document-author")]
    [InlineData("cycle","external-document-author")]
    public Task S3_disputed_field_only_reaches_the_owner_after_combined_validation(string fault,string role) =>
        RunAsync("Document the invoice export", role, false, fault);

    [LiveRefinement,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public async Task Live_S3_correct_individual_fields()
    {
        foreach (var fault in new[] { "roleKey", "title", "self", "cycle" })
            await RunAsync("Document the invoice export","software-developer",true,fault);
    }

    [Theory,Trait("Category","AgentHarness")]
    [InlineData("software-developer")]
    [InlineData("external-document-author")]
    public Task X3_exhausted_repair_returns_the_specific_gap_to_the_requesting_owner(string role) =>
        RunAsync("Document the invoice export",role,false,"roleKey",true);

    private static async Task RunAsync(string outcome,string role,bool live,string? fault=null,bool exhaust=false)
    {
        var project=Guid.NewGuid();var board=Guid.NewGuid();var document=Guid.NewGuid();var revision=Guid.NewGuid();
        var owner=new AgentCoordinationParticipant(Guid.NewGuid(),Guid.NewGuid(),"Plan owner","Producer");
        var contributor=new AgentCoordinationParticipant(Guid.NewGuid(),Guid.NewGuid(),"Qualified contributor","External capable specialist");
        var input=new WorkRefinementRequest(project,board,"Refine only the approaching approved outcome",new(document,revision,"approved"),
            [new("Epic","general.epic.v1",false,null),new("Story","general.story.v1",false,"Epic"),new("Task","general.task.v1",true,"Story")],
            [new(role,"Artifact","author")],["Preserve accessibility and platform constraints"]);
        var draft=new WorkRefinementDraft("The workload for "+outcome+" calls for "+role+" for its approaching deliverable",[
            new("Epic",outcome,"Approved outcome",["Parent paraphrase"],null,[],null),
            new("Story","Approaching slice","Independent scope",["The approved outcome is verifiable"],0,[],null),
            new("Task","Deliver the slice","Implementation and exact document evidence",["The approved outcome is verifiable"],1,[],role){ Verifications=[new("browser-interaction"){CriterionIndexes=[0]}] }]);
        var capture=new RefinementInferenceCapture("s3-"+fault);
        if (fault!=null)
        {
            var items=draft.Items.ToArray();
            items[2]=items[2] with {Title="Document invoice export", Description="Write the invoice export guide and verify a sample export.",
                Verifications=[],AcceptanceCriteria=["The approved outcome is verifiable"]};
            items[2]=fault switch {
                "roleKey"=>items[2] with { RoleKey="unavailable" },
                "title"=>items[2] with {Title=" "},
                "self"=>items[2] with {PrerequisiteIndexes=[2]},
                _=>items[2] with {PrerequisiteIndexes=[3]} };
            if(fault=="cycle") items=[..items,items[2] with {Title="Audit the guide",PrerequisiteIndexes=[2]}];
            draft=draft with {Items=items};
        }
        var replies = new List<RespondToAgentCoordinationRequest>();
        var states=new Dictionary<string,AgentOperatingStateResponse>();var calls=0;
        var runtime=new AgentTestRuntime()
            .RegisterCapability<WorkBoardReference,WorkBoardDetail>(WorkItemCapabilities.Read,(_,_)=>Task.FromResult(JsonSerializer.Deserialize<WorkBoardDetail>("{}")! with {
                Board=JsonSerializer.Deserialize<WorkBoardSummary>("{}")! with {Id=board,WorkstreamId=project,ManagerOrganizationUserId=owner.OrganizationUserId},Items=[]}))
            .RegisterCapability<JsonElement,ArtifactDocument>(PlatformCapabilities.ArtifactRead,(r,_)=>Task.FromResult(new ArtifactDocument(document,"Approved "+outcome,"scope","Accepted",revision,null,revision,null,null,
                [new(revision,1,null,"Deliver "+outcome+". Preserve accessibility and platform constraints.","approved","Accepted",DateTimeOffset.UtcNow,null,null)]) {WorkstreamId=project}))
            .RegisterCapability<AgentOperatingStateReadRequest,AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,(r,_)=>Task.FromResult(new AgentOperatingStateReadResponse(states.GetValueOrDefault(r.StateKey))))
            .RegisterCapability<AgentOperatingStateWriteRequest,AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite,(r,_)=>Task.FromResult(states[r.StateKey]=new(Guid.NewGuid(),r.StateKey,r.SchemaId,r.SchemaVersion,r.Status,r.SourceRevisions,r.ConditionCodes,r.DecisionFingerprint,r.OpenCommitmentCorrelations,r.AttentionReviewId,r.Payload,1,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow)))
            .RegisterCapability<JsonElement,object>(PlatformCapabilities.LlmChatStream,async (r,ct)=> {
                calls++;
                if (fault!=null)
                {
                    if (calls==1) return new {text=JsonSerializer.Serialize(draft,Json)};
                    Assert.InRange(calls,2,exhaust ? 3 : 2);
                    Assert.Empty(replies);
                    var content=r.GetProperty("messages").EnumerateArray().Last().GetProperty("text").GetString()!;
                    var field=fault is "self" or "cycle" ? "prerequisiteIndexes" : fault;
                    Assert.Contains("items[2]."+field,content);
                    Assert.Contains(fault switch { "cycle"=>"Dependency cycle","self"=>"Self-dependency",
                        "roleKey"=>"Unavailable role", _=>"Empty title" },content);
                    Assert.DoesNotContain("Approaching slice",content);
                    if(live) return await FreshTeamSprintJourneyTests.PlanningTeam.SendDocumentReviewAsync(
                        r,false,true,capture,"contributor",ct);
                    object value=fault switch { "roleKey"=>exhaust?"unavailable":role,"title"=>"Invoice export guide",_=>Array.Empty<int>() };
                    return new {text=JsonSerializer.Serialize(new {value})};
                }
                if(!live) return new {text=JsonSerializer.Serialize(draft,Json)};
                using var client = new HttpClient { Timeout=TimeSpan.FromMinutes(12) };
                using var response = await client.PostAsJsonAsync(Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL_URL")!.TrimEnd('/')+"/chat/completions", new {
                    model=Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL"),temperature=0,max_tokens=22000,
                    response_format=new { type="json_object" },
                    messages=r.GetProperty("messages").EnumerateArray().Select(m=>new {role=m.GetProperty("role").GetString(),content=m.GetProperty("text").GetString()})
                },ct);
                response.EnsureSuccessStatusCode();
                var json=await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                return new {text=json.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()};
            }).RegisterCapability<RespondToAgentCoordinationRequest,AgentCoordinationSession>(CommunicationCapabilities.CoordinationRespond,(reply,_)=>{
                replies.Add(reply);
                return Task.FromResult(JsonSerializer.Deserialize<AgentCoordinationSession>("{}",Json)!);
            });
        async Task<TechnicalAgent> Configured()
        {
        var agent=new TechnicalAgent();
        await (Task)typeof(CSweetAgentBase).GetMethod("ApplyPlatformConfigurationAsync",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(agent,
            [new AgentRuntimeConfiguration("1.0",new Dictionary<string,JsonElement> {["llmProviderId"]=JsonSerializer.SerializeToElement(Guid.NewGuid().ToString()),["llmModel"]=JsonSerializer.SerializeToElement(live ? Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL") : "scripted-review")}),null,CancellationToken.None])!;
        return agent;
        }
        var transcript=new List<AgentCoordinationTurn>{new(Guid.NewGuid(),0,owner.OrganizationUserId,"Continue","Scoped request",DateTimeOffset.UtcNow,
            new(ScopedWorkRefinement.RequestType,"1.0","public-refinement-question",1,true,JsonSerializer.SerializeToElement(input,Json),"request-digest"))};
        var request=new AgentCoordinationTurnRequest(Guid.NewGuid(),1,1,"Refine approved work","Source-bound planning",[],contributor,owner,false,transcript) {
            SourceKind="Board",BoardSource=new(board),WorkContext=new(Guid.NewGuid(),project,null,board,null,null,null,Guid.NewGuid(),null,null)};
        var delivery=Guid.NewGuid();
        var sent=await new AgentTestHost(await Configured(),runtime).DeliverCoordinationTurnAsync(request,delivery);
        Assert.True(sent.Succeeded,sent.ToString());
        var answer=Assert.Single(replies);
        if(exhaust)
        {
            Assert.Equal("Blocked",answer.Disposition);
            Assert.Null(answer.Artifact);
            Assert.Contains("items[2].roleKey",answer.Content);
            Assert.Contains("unavailable",answer.Content);
            Assert.Equal(3,calls);
            replies.Clear();
            Assert.True((await new AgentTestHost(await Configured(),runtime).DeliverCoordinationTurnAsync(request,delivery)).Succeeded);
            var repeated=Assert.Single(replies);
            Assert.Equal(answer.Content,repeated.Content);
            Assert.Equal(answer.IdempotencyKey,repeated.IdempotencyKey);
            Assert.Equal(3,calls);
            return;
        }
        Assert.Equal("Completed",answer.Disposition);Assert.Equal(ScopedWorkRefinement.AnswerType,answer.Artifact!.Type);
        var attempts=calls;
        replies.Clear();
        Assert.True((await new AgentTestHost(await Configured(),runtime).DeliverCoordinationTurnAsync(request,delivery)).Succeeded);
        Assert.Equal(answer.Artifact.Payload.GetRawText(),Assert.Single(replies).Artifact!.Payload.GetRawText());
        Assert.Equal(answer.IdempotencyKey,replies.Single().IdempotencyKey);
        Assert.Equal(attempts,calls);
        if(fault!=null)
        {
            var repaired=answer.Artifact.Payload.Deserialize<WorkRefinementDraft>(Json)!;
            ScopedWorkRefinement.Validate(repaired,input);
            Assert.Equal(2,calls);
            Assert.Equal(role,repaired.Items[2].RoleKey);
            Assert.Equal(draft.Items.Count,repaired.Items.Count);
            Assert.Equal(draft.Items[2].Description,repaired.Items[2].Description);
            Assert.Empty(repaired.Items[2].PrerequisiteIndexes);
            if(fault=="cycle") Assert.Equal([2],repaired.Items[3].PrerequisiteIndexes);
            if(live) capture.CheckReplay();
        }
        else if(!live) { Assert.Equal(1,calls); Assert.Contains(role,answer.Artifact.Payload.GetRawText()); }
        replies.Clear();
        transcript.Add(new(Guid.NewGuid(),1,contributor.OrganizationUserId,"Completed",answer.Content,DateTimeOffset.UtcNow,
            new(answer.Artifact.Type,"1.0",answer.Artifact.Key,1,true,answer.Artifact.Payload,"answer-digest")));
        var receipt=await new AgentTestHost(new ProducerAgent(),runtime).DeliverCoordinationTurnAsync(request with {Self=owner,Counterpart=contributor,IsFinalization=true,TurnOrdinal=2});
        Assert.True(receipt.Succeeded,receipt.ToString());
        Assert.Equal("Completed",Assert.Single(replies).Disposition);Assert.Equal(attempts,calls);
        // No hire, approval, delivery acceptance or board-mutation capability was registered: advice alone grants none.
    }
}
