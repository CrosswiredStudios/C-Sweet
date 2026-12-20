using System.Text.Json;
using CSweet.Agent.Content.EditorialReviewer;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.CreatorWorkflow.Tests;

public sealed partial class EpisodeJourney : IDisposable
{
    private CSweetDbContext? database;
    public void Dispose() => database?.Dispose();

    [Fact]
    public async Task Producer_delegates_once_to_the_released_reviewers_full_display_name()
    {
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "manifests", "EditorialReviewer.json")));
        var name = manifest.RootElement.GetProperty("name").GetString()!;
        Assert.Equal("Julian Costa", name);
        await ReviewedEpisode(reviewerName: name);
        Assert.Contains("Storyboard a silent", await Chat($"Brief {Code}"));
        Assert.Empty(jobs);
    }

    [Fact]
    public async Task Independent_review_binds_the_script_and_requires_a_new_production_decision()
    {
        await ReviewedEpisode();
        Assert.Contains("Storyboard a silent",await Chat($"Brief {Code}"));
        Assert.Empty(jobs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task External_reviewer_can_copy_the_requested_verdict_without_producer_code(bool correction)
    {
        var outcome=await ReviewedEpisode(correction:correction,external:true,reviewerName:"Studio externo");
        Assert.Contains("Compruebe los ángulos.",outcome.Report);
        Assert.Equal(!correction,(await Chat($"Brief {Code}")).StartsWith("Storyboard",StringComparison.Ordinal));
        Assert.Empty(jobs);
    }

    // This participant only sees the public delegation. It never imports the producer's
    // packet builder, computes a digest or uses a built-in reviewer's response formatter.
    private sealed class ExternalReviewer(bool correction) : CSweetAgentBase
    {
        public override string AgentId => "example.external.reviewer";
        public override string Version => "1.0.0";
        public override Task<DelegationIntent> ClassifyDelegationIntentAsync(CommunicationMessageReceivedEvent incoming,
            AgentRuntimeContext context,CancellationToken token) => Task.FromResult(new DelegationIntent("Other",null,null,null,null));
        public override Task<DelegationResponse> HandleDelegationReceivedAsync(DelegationSnapshot d,
            AgentRuntimeContext context,CancellationToken token) =>
            Task.FromResult<DelegationResponse>(new DelegationResponse.Acceptance("Revisaré la lección."));
        public override async Task HandleDelegationExecutionAsync(DelegationSnapshot d,CommunicationMessageReceivedEvent msg,
            AgentEventEnvelope envelope,AgentRuntimeContext context,CancellationToken token)
        {
            Assert.Contains("two lines separated by LF",d.IntendedOutcome);
            Assert.Contains("500",d.IntendedOutcome);
            var choices=d.IntendedOutcome.Split('"').Where((_,i)=>i%2==1).ToArray();
            Assert.Equal(2,choices.Length);
            var line=Assert.Single(choices,x=>x.EndsWith(correction ? " revise" : " clear",StringComparison.Ordinal));
            await using var stream=context.CreateTurnStream(msg.ConversationId,msg.TurnId,msg.Attempt,"Restricted");
            await stream.CommitAsync(line+"\nCompruebe los ángulos.",token);
        }
        public override Task<Guid?> ResolveDelegationWorkAsync(DelegationSnapshot d,string response,
            AgentRuntimeContext context,CancellationToken token) => Task.FromResult(d.WorkItemId);
        public override Task<DelegationResponse.FinalOutcome?> ReviewDelegationOutcomeAsync(DelegationSnapshot d,
            AgentRuntimeContext context,CancellationToken token) =>
            Task.FromResult<DelegationResponse.FinalOutcome?>(d.ExecutionEvidence is { Status:"Completed" } e &&
                e.TurnId==d.ExecutionTurnId ? new(e.Content,true) : null);
    }

    [Fact]
    public async Task Editorial_correction_blocks_all_media_and_cannot_authorize_the_revision()
    {
        var rejected=await ReviewedEpisode(correction:true);
        Assert.Contains("Revision required",await Chat($"Finish {Code} | cleared",file:Guid.NewGuid()));
        Assert.Contains("Revision required",await Chat($"Review {Code} | human | override"));
        Assert.Equal("Explain the right angles.",rejected.Feedback);
        Assert.Contains("1.2",await ReviseFromFinding(Code,rejected));
        Assert.Contains("reviewer employee name",await Chat("Brief 0123456789ab-1.2"));
        var second=await ReviewedEpisode(episodeCode:"0123456789ab-1.2");
        Assert.Null(second.Feedback);
        Assert.Contains("Storyboard a silent",await Chat("Brief 0123456789ab-1.2"));
        Assert.Equal(2,sent.Count);
        Assert.Empty(jobs);
    }

    [LiveFact]
    public async Task Live_reviewer_judgment_is_bound_to_the_delegated_script()
    {
        await ReviewedEpisode(live:true);
    }

    private sealed record ReviewOutcome(string Report,string? Feedback);

    private Task<string> ReviseFromFinding(string code,ReviewOutcome outcome)
    {
        Assert.NotNull(outcome.Feedback);
        return Chat($"Revise {code} | {outcome.Feedback.Replace('|',' ')}");
    }

    private async Task<ReviewOutcome> ReviewedEpisode(bool correction=false, bool live=false, string? episodeCode=null,string? develop=null,string reviewerName="Ida",bool external=false)
    {
        var code=episodeCode ?? Code;
        database?.Dispose();
        var db=database=new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var reviewer=Guid.NewGuid();
        var installation=Guid.NewGuid();
        var chat=new Conversation { Id=room,OrganizationId=organization,Kind=ConversationKind.DirectHumanAgent,
            AgentOrganizationUserId=producer,IsPrivate=true };
        foreach (var user in new[]{owner,producer})
            chat.Participants.Add(new() { Id=Guid.NewGuid(),OrganizationUserId=user });
        db.AddRange(new Organization { Id=organization,Name="Pocket Lab" },chat,
            new OrganizationUser { Id=owner,OrganizationId=organization,DisplayName="Creator",EmployeeType=EmployeeType.Human,IsActive=true },
            new OrganizationUser { Id=producer,OrganizationId=organization,DisplayName="Producer",EmployeeType=EmployeeType.Agent,
                ReportsToOrganizationUserId=owner,AgentInstallationId=Guid.NewGuid(),IsActive=true },
            new OrganizationUser { Id=reviewer,OrganizationId=organization,DisplayName=reviewerName,EmployeeType=EmployeeType.Agent,
                ReportsToOrganizationUserId=producer,AgentInstallationId=installation,IsActive=true });
        await db.SaveChangesAsync();
        var turns=new ChatTurnService(db);
        var tracking=new TrackedDelegationService(db,new PersonalTodoService(db,TimeProvider.System),TimeProvider.System,turns);
        var reviewerRuntime=new AgentTestRuntime();
        _=new OperatingStateFixture(reviewerRuntime);
        void Bind(AgentTestRuntime platform,Guid actor)
        {
            platform.RegisterCapability<ReadDelegationRequest,IReadOnlyList<DelegationSnapshot>>(DelegationCapabilities.Read,
                (q,ct)=>tracking.ReadAsync(organization,actor,q,ct));
            platform.RegisterCapability<DelegateWithTrackingRequest,DelegationSnapshot>(DelegationCapabilities.Create,async (q,ct)=>
            {
                var actual=history.Single(m=>m.Id==q.SourceMessageId);
                Assert.Equal(producer,actual.SenderOrganizationUserId);
                Assert.Equal(actual.Content,q.Instruction);
                if (!await db.CoreConversationMessages.AnyAsync(x=>x.Id==actual.Id,ct))
                {
                    db.CoreConversationMessages.Add(new ConversationMessage { Id=actual.Id,ConversationId=actual.ChatId,
                        Role=ConversationRole.Assistant,SenderOrganizationUserId=actual.SenderOrganizationUserId,
                        Content=actual.Content,CreatedAt=actual.CreatedAt,Sequence=actual.Sequence });
                    await db.SaveChangesAsync(ct);
                }
                var result=await tracking.CreateAsync(organization,actor,q,ct);
                if (loseDelegation) { loseDelegation=false; throw Lost(DelegationCapabilities.Create); }
                return result;
            });
            platform.RegisterCapability<DelegationResponseRequest,DelegationSnapshot>(DelegationCapabilities.Respond,
                (q,ct)=>tracking.RespondAsync(organization,actor,q,ct));
            platform.RegisterCapability<PendingTrackingRequest,IReadOnlyList<PendingTrackingUpdate>>(DelegationCapabilities.Pending,
                (q,ct)=>tracking.PendingAsync(organization,actor,q.Limit,ct));
            platform.RegisterCapability<PublishDelegationReportRequest,DelegationSnapshot>(DelegationCapabilities.Publish,
                (q,ct)=>tracking.PublishAsync(organization,actor,q,ct));
        }
        Bind(runtime,producer);
        Bind(reviewerRuntime,reviewer);
        runtime.RegisterCapability<JsonElement,OrganizationSnapshotResponse>(PlatformCapabilities.OrganizationSnapshotRead,(_,_) =>
            Task.FromResult(new OrganizationSnapshotResponse(organization,"Active",
                [new(owner,"Creator","Human",role,null,null,true),new(reviewer,reviewerName,"Agent",null,producer,installation,true)],
                [new(role,"CEO","","[]")],[],[],[],now)));
        if (episodeCode==null) await StartEpisode(human:false);
        loseDelegation=studio==null && develop==null;
        if(develop!=null)
        {
            BindArtist();
            await BindResearch(db);
        }
        else
        Assert.Contains("reviewer employee name",await Chat($"Brief {code}"));
        var requestId=develop==null ? Guid.NewGuid() : Guid.ParseExact(StudioSession.Hash(develop)[..32],"N");
        var command=develop ?? $"Review {code} | {reviewerName}";
        if (loseDelegation) Assert.Contains("Could not confirm",await Chat(command,requestId));
        var queued=await Chat(command,requestId);
        Assert.True(queued.Contains($"Awaiting {reviewerName}"),queued);
        var handled=new HashSet<Guid>();
        while (handled.Count<3)
        {
        var pending=await tracking.ReadAsync(organization,producer,new());
        Assert.True(pending.Any(x=>!handled.Contains(x.Id)),string.Join("\n",sent.Values.Select(x=>x.Content[..Math.Min(230,x.Content.Length)])));
        var d=Assert.Single(pending,x=>!handled.Contains(x.Id));
        Assert.True(handled.Add(d.Id));
        Assert.Equal(reviewer,d.RecipientId);
        Assert.Single(sent.Values,m=>m.Content==d.Instruction);
        if (studio==null) Assert.Contains(LessonScript.Shots[1].Kids,d.Instruction);
        var early=Guid.NewGuid();
        if (studio==null && develop==null) Assert.Contains("Awaiting",await Chat($"Render {code} | checked",early));
        Assert.Empty(jobs);

        var reviews=0;
        var endpoint=live ? TestModelEndpoint.FromEnvironment("CSWEET_TEST_MODEL") : null;
        AgentTestHost Reviewer() => new(external ? new ExternalReviewer(correction) : new EditorialReviewer
        {
            Model=()=>studio?.Client("reviewer") ?? endpoint?.CreateChatClient() ?? new ModelClient(input=>
            {
                reviews++;
                Assert.Equal(d.Instruction,input[1].Text);
                Assert.Contains("Rotation preserves",input[1].Text);
                return correction && handled.Count==1 ? """{"verdict":"revise","reason":"Explain the right angles."}""" :
                    """{"verdict":"clear","reason":"Check that right angle markers rotate with the square."}""";
            })
        },reviewerRuntime,new(reviewer.ToString(),reviewerName,null,"Reviewer",null,[],null,null,null),
            organization.ToString(),installation.ToString());
        var wakeId=Guid.NewGuid();
        for(var i=0;i<2;i++)
            Assert.True((await Reviewer().DeliverEventAsync(DelegationCapabilities.Received,new DelegationWake(d.Id),wakeId)).Succeeded);
        d=Assert.Single(await tracking.ReadAsync(organization,reviewer,new(d.Id)));
        Assert.Equal("Active",d.ExecutionStatus);
        var leased=await turns.ClaimNextAsync("editorial-worker");
        Assert.NotNull(leased);
        Assert.Equal(d.ExecutionTurnId,leased);
        var turn=await db.ChatTurns.SingleAsync(x=>x.Id==leased);
        Assert.Equal("editorial-worker",turn.LeaseOwner);
        Assert.Equal(reviewer,turn.TargetAgentOrganizationUserId);
        Assert.True(turn.LeaseUntil>DateTimeOffset.UtcNow);
        var incoming=new CommunicationMessageReceivedEvent(provider,d.RecipientConversationId.ToString(),producer.ToString(),
            d.Instruction,null,leased.Value,turn.Attempt,d.ExecutionMessageId!.Value);
        var delivery=Guid.NewGuid();
        for(var i=0;i<2;i++)
            Assert.True((await Reviewer().DeliverEventAsync(CommunicationEvents.MessageReceived,incoming,delivery)).Succeeded);
        if (studio==null && !live) Assert.Equal(external ? 0 : 1,reviews);
        var result=reviewerRuntime.Progress.Last().GetProperty("delta").GetString()!;
        Assert.StartsWith("Editorial v1 ",result);
        var message=new ConversationMessage { Id=Guid.NewGuid(),ConversationId=d.RecipientConversationId,Role=ConversationRole.Assistant,
            SenderOrganizationUserId=reviewer,Content=result,ChatTurnId=turn.Id,CreatedAt=DateTimeOffset.UtcNow };
        db.CoreConversationMessages.Add(message);
        await db.SaveChangesAsync();
        await turns.CompleteAsync(turn.Id,message.Id,false);
        var changed=new WorkTrackingWake(d.WorkItemId!.Value,d.Id);
        var changedEvent=Guid.NewGuid();
        for(var i=0;i<2;i++)
            Assert.True((await Reviewer().DeliverEventAsync(DelegationCapabilities.Changed,changed,changedEvent)).Succeeded);
        d=Assert.Single(await tracking.ReadAsync(organization,producer,new(d.Id)));
        Assert.Equal(result,Assert.Single(d.Updates,u=>u.Kind=="Completed").Summary);
        var updated=await Host().DeliverEventAsync(DelegationCapabilities.Changed,changed);
        Assert.True(updated.Succeeded,updated.Error);
        Assert.Equal("Completed",Assert.Single(await tracking.ReadAsync(organization,producer,new(d.Id))).Status);
        if(develop!=null)
        {
            var replay=await Host().DeliverEventAsync(DelegationCapabilities.Changed,changed);
            Assert.True(replay.Succeeded,replay.Error);
            Assert.Empty(jobs);
            studio?.Save($"review-{handled.Count}.md",d.Instruction+"\n\n"+result);
            if(result.Split('\n')[0].EndsWith(" revise",StringComparison.Ordinal)) continue;
            var plans=sent.Values.Where(x=>x.Content.Contains("\n\nProduce ")).ToArray();
            Assert.True(plans.Length==1,string.Join("\n",sent.Values.Select(x=>x.Content[..Math.Min(200,x.Content.Length)])));
            Assert.Single(serviceCalls,x=>x=="generative-art.storyboard.v1");
            Assert.Equal(handled.Count,await db.ChatTurns.CountAsync());
            return new(plans.Single().Content,null);
        }
        var report=await Chat($"Show {code}");
        if (live || studio!=null)
        {
            Assert.DoesNotContain("No valid review",result);
            correction=result.Split('\n')[0].EndsWith(" revise",StringComparison.Ordinal);
            Assert.Equal(!correction,(await Chat($"Brief {code}")).StartsWith("Storyboard",StringComparison.Ordinal));
        }
        Assert.Contains(correction ? "Revision required" : "Editorial check passed",report);
        if (studio==null) Assert.Contains("Earlier decisions",await Chat("replay",early));
        Assert.Empty(jobs);
        Assert.Single(await db.TrackedDelegations.ToListAsync());
        Assert.Single(await db.ChatTurns.ToListAsync());
        var reason=result.Split('\n',2)[1];
        Assert.Contains(reason,report);
        return new(report,correction ? reason : null);
        }
        throw new InvalidOperationException("Review limit reached.");
    }
    private bool loseDelegation=true;
}
