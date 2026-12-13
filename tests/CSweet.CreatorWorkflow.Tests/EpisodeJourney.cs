using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Agent.SeriesProducer;
using CSweet.Plugins.Platform.TikTok;
using CSweet.Plugins.Toolchain.MediaProduction;
using CSweet.Contracts.GenAi;
using CSweet.Infrastructure.GenAi;
using CSweet.WorkManagement.Contracts;
using Microsoft.Extensions.AI;

namespace CSweet.CreatorWorkflow.Tests;

[Trait("Category","AgentHarness")]
public sealed partial class EpisodeJourney
{
    private readonly Guid organization = Guid.NewGuid(), owner = Guid.NewGuid(), producer = Guid.NewGuid(),
        room = Guid.NewGuid(), role = Guid.NewGuid(), provider = Guid.NewGuid(), operation = Guid.NewGuid();
    private readonly AgentTestRuntime runtime = new();
    private readonly DateTimeOffset now = DateTimeOffset.Parse("2027-01-01T00:00:00Z");
    private readonly List<CommunicationMessage> history = [];
    private readonly Dictionary<string,CommunicationMessage> sent = [];
    private readonly Dictionary<string,(RequestMediaJobRequest Request, MediaJob Result)> jobs = [];
    private readonly Dictionary<string,(CreateArtifactDocument Request,ArtifactDocument Document)> documents = [];
    private static readonly Guid first = Guid.Parse("01234567-89ab-cdef-0000-000000000001");
    private const string Start = "Week | Pocket Lab | 2027-01-04 | Daily STEM shorts for children and teachers";
    private const string Code = "0123456789ab-1.1";
    private const string Lesson = "Script 0123456789ab-1 | https://www.mathsisfun.com/geometry/square.html | A square has four equal sides and four right angles. Rotation preserves lengths and angles.";
    private static readonly JsonSerializerOptions Web = JsonSerializerOptions.Web;
    private bool authorized = true, supported = true, loseJob, loseFile, loseDocument;
    private int calls, malformed, rejectedRequests;
    private bool rejectMedia;
    private TestModelEndpoint? model;
    private static readonly Script LessonScript = new("Is a tilted square still a square?",
        "Teachers, rotate a square and ask your class what stays the same.", [
            new("Outline a square.","What shape do you see?","Ask the class to name this shape."),
            new("Turn it 45 degrees.","Turn it. Still a square?","Pause halfway. Ask for predictions."),
            new("Mark all four sides and corners.","Four equal sides. Four right angles.","Check the side lengths and angles."),
            new("Return to the start.","Yes! A turn keeps it a square.","What stayed the same as it turned?")
        ]);

    private sealed class ModelClient(Func<ChatMessage[], string> answer) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Assert.Empty(options!.Tools!);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer(messages.ToArray()))));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    // Each callback starts a fresh process equivalent over retained platform effects.
    private AgentTestHost Host() => new(new SeriesProducer
    {
        Model = () => studio?.Client("producer") ?? model?.CreateChatClient() ?? new ModelClient(messages =>
        {
            calls++;
            if (malformed-- > 0) return """{"ideas":[]}""";
            var task = messages[0].Text;
            if (task.Contains("Pitch seven"))
                return JsonSerializer.Serialize(new { ideas = Enumerable.Range(1,7).Select(i =>
                    new Pitch(i == 1 ? "Is a turned square a square?" : $"Question {i}?", "Compare shapes by turning them.")) }, Web);
            if (task.Contains("follow-up episode"))
                return """{"answer":"Count the equal sides and right angles.","followUp":"Which shapes can we rotate?"}""";
            if(task.Contains("actual page excerpts"))
                return """{"supported":true,"first":1,"second":2,"explanation":"Rotation preserves side lengths and angles."}""";
            if(task.Contains("actual sampled frames"))
            {
                Assert.Single(messages[1].Contents.OfType<AgentMediaAssetReferenceContent>());
                if(rejectedInspections.Count>0) return rejectedInspections.Dequeue();
                return JsonSerializer.Serialize(new { findings="Inspected square.",correction=flaws-->0 ? "Keep four equal sides." : "" });
            }
            Assert.Contains("Rotation preserves", messages[1].Text);
            if(task.Contains("infographic heading"))
                return JsonSerializer.Serialize(LessonScript with { Shots=LessonScript.Shots.Select(x=>x with {Label="Geometry"}).ToArray() },Web);
            return JsonSerializer.Serialize(LessonScript, Web);
        })
    }, runtime, new(producer.ToString(),"Producer",null,"Manager",null,[],null,null,null), organization.ToString());

    private static PlatformCapabilityException Lost(string name) =>
        new(name, PlatformCapabilityErrorCode.Conflict, "response lost after commit");

    public EpisodeJourney()
    {
        _ = new OperatingStateFixture(runtime);
        BindTool(CaptionPlanner.Capability,() => new CaptionPlanner());
        BindTool(TikTokHandoff.Capability,() => new TikTokHandoff());
        runtime.RegisterCapability<JsonElement,PersonalTodoClaim>(PersonalTodoCapabilities.Claim,
            (_,_) => Task.FromResult(new PersonalTodoClaim(null)));
        var chat = new CommunicationChat(room,"Editorial",null,true,true,false,false,now,
            [new(producer,"Producer","Agent","Member"),new(owner,"Creator","Human","Member")],null,null,0);
        runtime.RegisterCapability<JsonElement,object>(CommunicationCapabilities.ChatRead,(q,token) =>
            Task.FromResult<object>(q.TryGetProperty("chatId", out _)
                ? new CommunicationMessages(history) : new CommunicationHub(producer,producer,false,true,[chat])));
        runtime.RegisterCapability<JsonElement,OrganizationSnapshotResponse>(PlatformCapabilities.OrganizationSnapshotRead,(_,_) =>
            Task.FromResult(new OrganizationSnapshotResponse(organization,"Active",
                [new(owner,"Creator","Human",authorized ? role : null,null,null,true)],
                [new(role,"CEO","","[]")],[],[],[],now)));
        runtime.RegisterCapability<ReadMediaProviderCatalogRequest,MediaProviderSummary[]>(PlatformCapabilities.MediaProviderCatalogRead,(q,_) =>
        {
            var kind = Assert.Single(q.OperationTypeKeys!);
            var catalog = JsonSerializer.SerializeToElement(new Dictionary<string,object> {
                ["media.production.v1"] = new { localProvider = true, timedCaptions = true, captionBottomInset = supported, motionOperations = new[]{operation}, sequenceOperations = new[]{operation} }
            });
            return Task.FromResult(new MediaProviderSummary[] {
                new(provider,"fixture","1",[kind],catalog,true) { Operations = [new(operation,"Local",kind,true)] }
            });
        });
        runtime.RegisterCapability<RequestMediaJobRequest,MediaJob>(PlatformCapabilities.MediaJobRequest,(q,_) =>
        {
            if (rejectMedia) { rejectedRequests++; throw Lost(PlatformCapabilities.MediaJobRequest); }
            Assert.Equal(room,q.Origin!.ConversationId);
            Assert.Contains(history,m => m.Id == q.Origin.MessageId && m.SenderOrganizationUserId == owner);
            var recipe = Recipe(q);
            MediaFinisher.Validate(recipe, recipe.Local ? 1 : 0);
            if (jobs.TryGetValue(q.IdempotencyKey, out var old))
            {
                Assert.Equal(old.Request.Input.GetRawText(), q.Input.GetRawText());
                return Task.FromResult(old.Result);
            }
            var job = new MediaJob(Guid.NewGuid(),Guid.Empty,null,provider,q.OperationTypeKey,"Queued",[],null,null,1,now,now)
                { Origin = q.Origin, OperationConfigurationId = operation };
            jobs.Add(q.IdempotencyKey,(q,job));
            if (loseJob) { loseJob = false; throw Lost(PlatformCapabilities.MediaJobRequest); }
            return Task.FromResult(job);
        });
        runtime.RegisterCapability<ReadMediaJobRequest,MediaJob[]>(PlatformCapabilities.MediaJobRead,(q,_) =>
            Task.FromResult(jobs.Values.Where(x => (q.JobId == null || x.Result.Id == q.JobId) &&
                (q.IdempotencyKey == null || q.IdempotencyKey == x.Request.IdempotencyKey)).Select(x => x.Result).ToArray()));
        runtime.RegisterCapability<JsonElement,CommunicationMessage>(CommunicationCapabilities.MessageSend,(q,_) =>
        {
            var key = q.GetProperty("idempotencyKey").GetString()!;
            if (sent.TryGetValue(key, out var existing)) return Task.FromResult(existing);
            var id = Guid.NewGuid();
            var message = new CommunicationMessage(id,history.Count+1,q.GetProperty("chatId").GetGuid(),producer,
                "Producer","Agent",q.GetProperty("content").GetString()!,now)
            {
                Attachments = q.GetProperty("attachmentMediaAssetIds").EnumerateArray().Select(a =>
                {
                    var file = jobs.Values.SelectMany(x=>x.Result.Assets).Single(x=>x.Id==a.GetGuid());
                    return new CommunicationAttachment(Guid.NewGuid(),id,file.FileName,file.ContentType,file.Size,file.Sha256)
                        { MediaAssetId = file.Id };
                }).ToArray()
            };
            history.Add(message);
            sent.Add(key,message);
            if (loseFile) { loseFile = false; throw Lost(CommunicationCapabilities.MessageSend); }
            return Task.FromResult(message);
        });
        runtime.RegisterCapability<CreateArtifactDocument,ArtifactDocument>(PlatformCapabilities.ArtifactCreate,(q,_) =>
        {
            Assert.Equal(room, q.OriginConversationId);
            Assert.Equal(owner, q.StewardOrganizationUserId);
            documents.TryAdd(q.IdempotencyKey,(q,new(Guid.NewGuid(),q.Title,q.DocumentType,"Draft",null,null,null,room,null,[])));
            Assert.Equal(q, documents[q.IdempotencyKey].Request);
            if (loseDocument) { loseDocument = false; throw Lost(PlatformCapabilities.ArtifactCreate); }
            return Task.FromResult(documents[q.IdempotencyKey].Document);
        });
    }

    private readonly List<string> serviceCalls = [];
    private void BindTool(string name,Func<CSweetAgentBase> create)
    {
        runtime.RegisterCapability<JsonElement,JsonElement>(name,async (q,token)=>
        {
            var result=await new AgentTestHost(create(),new AgentTestRuntime())
                .ExecuteCapabilityAsync(name,q,cancellationToken:token);
            Assert.True(result.Succeeded,result.Error);
            serviceCalls.Add(name);
            return result.Value!.Value;
        });
    }

    private static MediaProduction Recipe(RequestMediaJobRequest request) =>
        request.Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;

    private async Task<string> Chat(string body, Guid? original = null, Guid? file = null, string? eventText = null,
        MediaJobAsset? uploaded = null)
    {
        var id = original ?? Guid.NewGuid();
        if (history.All(x=>x.Id!=id))
            history.Add(new CommunicationMessage(id,history.Count+1,room,owner,"Creator","Human",body,now) {
                Attachments = file == null ? [] : [new CommunicationAttachment(Guid.NewGuid(),id,"approved.mp4",
                    "video/mp4",uploaded?.Size ?? 1024, uploaded?.Sha256 ?? new string('b',64)) { MediaAssetId = file }]
            });
        var turn = new CommunicationMessageReceivedEvent(provider,room.ToString(),owner.ToString(),eventText ?? body,
            new Dictionary<string,string> { [CommunicationMessageContextKeys.SenderOrganizationUserId] = owner.ToString() },id,1,id);
        var result = await Host().DeliverEventAsync(CommunicationEvents.MessageReceived,turn,id);
        Assert.True(result.Succeeded, result.Error);
        return runtime.Progress.Last().GetProperty("delta").GetString()!;
    }

    private async Task Wake(Guid job)
    {
        var result = await Host().DeliverEventAsync(WorkstreamEventNames.MediaJobCompletedV1,
            new GenericResourceEvent(Guid.NewGuid(), now, new(organization,Guid.Empty,null,null,null,null,null,Guid.NewGuid(),null,null),
                "MediaJob", job, 2,"ignored","Succeeded",JsonSerializer.SerializeToElement(new {})));
        Assert.True(result.Succeeded, result.Error);
    }

    private async Task Review()
    {
        var result = await Host().DeliverEventAsync(AgentAttentionEvents.ReviewDue,
            new AgentAttentionReviewDueEvent(Guid.NewGuid(),now,now.AddHours(1),"Recovery"));
        Assert.True(result.Succeeded,result.Error);
    }

    private MediaJob Complete(string key, MediaJobAsset? file = null)
    {
        var (request,job) = jobs[key];
        file ??= new(Guid.NewGuid(),"test.mp4","video/mp4",1000,new string((char)('a'+sent.Count),64),1080,1920,24);
        var result = job with { Status="Succeeded", Revision=2, Assets=[file] };
        jobs[key]=(request,result);
        return result;
    }

    private async Task StartEpisode(bool human = true)
    {
        Assert.Contains("2027-01-10", await Chat(Start,first));
        Assert.Contains(Code, await Chat(Lesson));
        if (human)
            Assert.Contains("Editorial check passed",await Chat($"Review {Code} | human | Verified square properties and classroom wording"));
    }

    [Fact]
    public async Task Week_to_two_manual_releases_and_private_followup_survives_redelivery()
    {
        await StartEpisode();
        await Chat(Start,first);
        Assert.Equal(2,calls);
        await Chat("Export 0123456789ab");
        await Chat($"Export {Code}");
        Assert.Empty(jobs);
        loseJob = true;
        Assert.Contains("Could not confirm",await Chat($"Render {Code} | Checked with educator"));
        var key = Assert.Single(jobs.Keys);
        await Review();
        Assert.Single(jobs);
        Assert.Equal(4, Recipe(jobs[key].Request).Shots!.Count);
        var master = Complete(key);
        loseFile = true;
        await Wake(master.Id);
        await Review();
        await Wake(master.Id);
        Assert.Single(sent);
        var finish = Guid.NewGuid();
        await Chat($"Finish {Code} | Reviewed and cleared",finish);
        await Chat("replayed",finish);
        Assert.Equal(3,jobs.Count);
        foreach (var cut in jobs.Keys.Skip(1).Reverse().ToArray())
        {
            var job = Complete(cut);
            Assert.Equal(master.Assets.Single().Id, jobs[cut].Request.Input.GetProperty("sourceAssetIds")[0].GetGuid());
            Assert.Equal(4, Recipe(jobs[cut].Request).Captions!.Count);
            await Wake(job.Id);
            await Wake(job.Id);
        }
        Assert.Equal(3,sent.Count);
        Assert.Equal(3,sent.Values.SelectMany(x=>x.Attachments).Select(x=>x.MediaAssetId).Distinct().Count());
        loseDocument = true;
        var approval = $"Approve {Code} youtube | @Lab | Rights and captions checked";
        var choice = Guid.NewGuid();
        Assert.Contains("Could not confirm", await Chat(approval, choice));
        Assert.Contains("Nothing posted",await Chat(approval, choice));
        await Chat(approval);
        Assert.Contains("Nothing posted",await Chat($"Approve {Code} tiktok | @Lab | Rights and lesson checked"));
        Assert.Equal(4, documents.Count);
        Assert.Equal([CaptionPlanner.Capability,CaptionPlanner.Capability,TikTokHandoff.Capability],serviceCalls);
        var views = JsonSerializer.Deserialize<CSweet.Contracts.Plugins.DocumentToolPackage>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"CreatorStudio.csdt")),Web)!.Views;
        Assert.All(documents.Values, d => Assert.Contains(views, v=> v.DocumentType==d.Request.DocumentType));
        Assert.Contains(documents.Values, x=>x.Request.Content.Contains("Made for Kids"));
        Assert.Contains("full YouTube",await Chat($"Posted {Code} tiktok | https://www.tiktok.com/@Other/video/123456789"));
        Assert.Contains("unverified", await Chat($"Posted {Code} youtube | https://www.youtube.com/shorts/abc123xyz45"));
        Assert.Contains("unverified", await Chat($"Posted {Code} tiktok | https://www.tiktok.com/@Lab/video/123456789"));
        Assert.Contains("disabled",await Chat($"Question {Code} youtube | send me a reply"));
        Assert.Contains("Nothing sent",await Chat($"Question {Code} tiktok | Why is this a square?"));
        var progress = await Chat("Show 0123456789ab");
        Assert.Contains("youtube owner reported, unverified", progress);
        Assert.Contains("tiktok owner reported, unverified", progress);
        Assert.Contains("0123456789ab-7", progress);
        Assert.Equal(3,calls);
    }

    [Fact]
    public async Task Changed_caption_or_mismatched_TikTok_handoff_fails_before_effect()
    {
        await StartEpisode();
        runtime.RegisterCapability<JsonElement,object>(CaptionPlanner.Capability,(_,_) =>
            Task.FromResult<object>(new { cues=Enumerable.Range(0,4).Select(i=>new { start=6*i,end=6*i+6,text="Changed words" }) }));
        Assert.Contains("changed the script",await Chat($"Finish {Code} | Reviewed",file:Guid.NewGuid()));
        Assert.Empty(jobs);
        BindTool(CaptionPlanner.Capability,()=>new CaptionPlanner());
        await Chat($"Finish {Code} | Reviewed",file:Guid.NewGuid());
        foreach(var key in jobs.Keys.ToArray()) await Wake(Complete(key).Id);
        runtime.RegisterCapability<JsonElement,object>(TikTokHandoff.Capability,(input,_) =>
            Task.FromResult<object>(new {mode="manual",account="@Other",copy=input.GetProperty("copy"),
                sha256=input.GetProperty("sha256"),instructions="Check the file."}));
        var approval=$"Approve {Code} tiktok | @Lab | checked";
        Assert.Contains("Hold the release",await Chat(approval));
        Assert.Empty(documents);
        BindTool(TikTokHandoff.Capability,()=>new TikTokHandoff());
        Assert.Contains("Nothing posted",await Chat(approval));
        Assert.Single(documents);
    }

    [Fact]
    public async Task Approval_sent_before_preview_cannot_be_replayed_to_release()
    {
        await StartEpisode();
        await Chat($"Finish {Code} | Reviewed",file:Guid.NewGuid());
        var id = Guid.NewGuid();
        var command = $"Approve {Code} youtube | @Lab | checked";
        Assert.Contains("first", await Chat(command,id));
        foreach (var key in jobs.Keys.ToArray()) await Wake(Complete(key).Id);
        Assert.Contains("predates", await Chat(command,id));
        Assert.Empty(documents);
        Assert.Contains("Nothing posted",await Chat(command));
        Assert.Single(documents);
    }

    [Fact]
    public async Task Unconfirmed_submission_stops_after_one_retry_and_can_be_revised()
    {
        await StartEpisode();
        rejectMedia = true;
        await Chat($"Render {Code} | Approved");
        for (var i = 0; i < 4; i++) await Review();
        Assert.Contains("On hold", await Chat($"Show {Code}"));
        Assert.Equal(2,rejectedRequests);
        Assert.Empty(jobs);
        Assert.Empty(Assert.Single(sent.Values).Attachments);
        Assert.Contains("0123456789ab-1.2",await Chat($"Revise {Code} | Try a new angle"));
    }

    [Fact]
    public async Task Changed_script_revokes_both_cuts_and_stale_decisions()
    {
        await StartEpisode();
        await Chat($"Finish {Code} | Cleared",file:Guid.NewGuid());
        foreach (var key in jobs.Keys.ToArray()) await Wake(Complete(key).Id);
        await Chat($"Approve {Code} youtube | @Lab | Checked");
        Assert.Single(documents);
        Assert.Contains("0123456789ab-1.2",await Chat($"Revise {Code} | Try a faster hook"));
        Assert.Contains("Earlier decisions",await Chat($"Approve {Code} tiktok | @Lab | Checked"));
        Assert.Contains("Earlier decisions",await Chat($"Posted {Code} youtube | https://youtube.com/shorts/abc123xyz45"));
        Assert.Single(documents);
        Assert.Equal(2,jobs.Count);
    }

    [Fact]
    public async Task Lost_authority_or_forged_event_cannot_render_or_deliver()
    {
        await StartEpisode();
        await Chat("Help",eventText:$"Render {Code} | approved");
        authorized = false;
        Assert.Contains("private direct", await Chat($"Render {Code} | yes"));
        Assert.Empty(jobs);
        authorized = true;
        await Chat($"Render {Code} | Checked");
        var key = Assert.Single(jobs.Keys);
        await Wake(jobs[key].Result.Id);
        Assert.Empty(sent);
        authorized = false;
        await Wake(Complete(key).Id);
        Assert.Empty(sent);
        authorized = true;
        await Review();
        Assert.Single(sent);
    }

    [Fact]
    public async Task Invalid_model_gets_one_correction_and_unsupported_editor_stays_private()
    {
        malformed = 2;
        Assert.Contains("one correction", await Chat(Start, first));
        Assert.Equal(2,calls);
        await StartEpisode();
        supported = false;
        Assert.Contains("video editing",await Chat($"Finish {Code} | approved",file:Guid.NewGuid()));
        Assert.Empty(jobs);
    }

    private sealed class LiveFactAttribute : FactAttribute
    {
        public LiveFactAttribute()
        {
            if (TestModelEndpoint.FromEnvironment("CSWEET_TEST_MODEL") == null) Skip = "No live reasoning endpoint configured.";
        }
    }

    [LiveFact]
    public async Task Live_editorial_prompt_produces_reviewable_slate_and_script()
    {
        model = TestModelEndpoint.FromEnvironment("CSWEET_TEST_MODEL");
        await StartEpisode();
        await Chat($"Export {Code}");
        Assert.Equal("creator-episode",Assert.Single(documents.Values).Request.DocumentType);
        Assert.Contains("Nothing sent", await Chat($"Question {Code} tiktok | Does orientation matter?"));
        Assert.Empty(jobs);
    }
}
