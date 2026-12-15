using System.Text.Json;
using Microsoft.Extensions.AI;
using CSweet.Agent.GenerativeArtist.ComfyUI;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;

namespace CSweet.CreatorWorkflow.Tests;

public sealed partial class EpisodeJourney
{
    [Fact]
    public Task Producer_brief_reaches_Kai_and_only_an_owner_approved_board_queues_once() => RunArtist(false);

    [VideoFact]
    public Task Concept_to_completed_video_via_editorial_review_Kai_and_both_channels() => RunArtist(true);

    private async Task RunArtist(bool render, string? liveCode=null, string? review=null)
    {
        var code=liveCode ?? Code;
        if (studio==null)
        {
            if (render) await ReviewedEpisode();
            else await StartEpisode();
        }
        var brief = await Chat($"Brief {code}");
        var artist = Guid.NewGuid();
        var chat = Guid.NewGuid();
        var installation = Guid.NewGuid();
        var messages = new List<CommunicationMessage>();
        var accepted = new List<RequestMediaJobRequest>();
        var platform = new AgentTestRuntime();
        var shots = brief.Split('\n').Skip(1).Select((line,index) =>
        {
            var prefix=$"{index+1}. ";
            Assert.StartsWith(prefix,line);
            return line[prefix.Length..];
        }).ToArray();
        if (studio==null) Assert.Equal(LessonScript.Shots.Select(x=>x.Visual),shots);
        else
        {
            Assert.Equal(4,shots.Length);
            foreach (var shot in shots) Assert.Contains(shot,review);
            studio.Save("artist-brief.txt",brief);
        }
        platform.RegisterCapability<JsonElement,CommunicationMessages>(CommunicationCapabilities.ChatRead,
            (_,_) => Task.FromResult(new CommunicationMessages(messages)));
        if (studio!=null)
            platform.RegisterCapability<JsonElement,JsonElement>(PlatformCapabilities.LlmChatStream,async (q,ct) =>
            {
                var input=q.GetProperty("messages").EnumerateArray().Select(m=>new ChatMessage(
                    new ChatRole(m.GetProperty("role").GetString()!),m.GetProperty("text").GetString()!)).ToArray();
                using var client=studio.Client("kai");
                var reply=await client.GetResponseAsync(input,new ChatOptions { Tools=[],MaxOutputTokens=4000 },ct);
                return JsonSerializer.SerializeToElement(new { text=reply.Text,role="assistant" });
            });
        else platform.RegisterCapability<JsonElement,JsonElement>(PlatformCapabilities.LlmChatStream,(q,_) =>
        {
            var prompt = q.GetProperty("messages")[0].GetProperty("text").GetString()!;
            if (prompt.Contains("Classify the current outer request"))
                return Task.FromResult(JsonSerializer.SerializeToElement(new { text = """{"kind":"Other"}""", role = "assistant" }));
            Assert.Contains("sequence of visual prompts",prompt);
            var input = JsonDocument.Parse(q.GetProperty("messages")[1].GetProperty("text").GetString()!).RootElement;
            Assert.Equal(brief,input.GetProperty("brief").GetString());
            Assert.Equal(4,input.GetProperty("count").GetInt32());
            return Task.FromResult(JsonSerializer.SerializeToElement(new { text=JsonSerializer.Serialize(new {shots}),role="assistant" }));
        });
        platform.RegisterCapability<ReadMediaProviderCatalogRequest,MediaProviderSummary[]>(PlatformCapabilities.MediaProviderCatalogRead,
            (q,_) => Task.FromResult(new MediaProviderSummary[] {
                new(provider,"fixture","1",[MediaOperationTypeKeys.VideoGenerateV1],
                    JsonSerializer.SerializeToElement(new Dictionary<string,object>
                    {
                        ["media.production.v1"] = new { localProvider=true,sequenceOperations=new[]{operation} }
                    }),true)
                { Operations=[new(operation,"studio",MediaOperationTypeKeys.VideoGenerateV1,true)] }
            }));
        var media = new List<MediaJob>();
        platform.RegisterCapability<ReadMediaJobRequest,MediaJob[]>(PlatformCapabilities.MediaJobRead,(q,_) =>
            Task.FromResult(media.Where((job,i) => q.JobId.HasValue ? job.Id == q.JobId :
                q.IdempotencyKey == accepted[i].IdempotencyKey).ToArray()));
        platform.RegisterCapability<RequestMediaJobRequest,MediaJob>(PlatformCapabilities.MediaJobRequest,(q,_) =>
        {
            Assert.Equal(chat,q.Origin?.ConversationId);
            Assert.NotEqual(room,q.Origin?.ConversationId);
            Assert.Equal(4,Recipe(q).Shots!.Count);
            Assert.Equal(6,Recipe(q).ShotSeconds);
            accepted.Add(q);
            var queued = new MediaJob(Guid.NewGuid(),Guid.Empty,null,provider,q.OperationTypeKey,"Queued",[],null,null,1,now,now)
                { Origin=q.Origin, OperationConfigurationId=operation };
            media.Add(queued);
            return Task.FromResult(queued);
        });

        async Task<AgentTestHost> ArtistHost()
        {
            var host = new AgentTestHost(new GenerativeArtistAgent(),platform,
                new(artist.ToString(),"Artist",null,"Artist",null,[],null,null,null),organization.ToString(),installation.ToString());
            var configured = await host.ApplyConfigurationAsync(new(installation,"1.0",new Dictionary<string,JsonElement>
            {
                ["llmProviderId"]=JsonSerializer.SerializeToElement(provider),
                ["llmModel"]=JsonSerializer.SerializeToElement(studio?.Endpoint.Model ?? "scripted")
            },[],1,"test"));
            Assert.True(configured.Succeeded,configured.Error);
            return host;
        }

        async Task<string> Ask(string text,Guid id)
        {
            var host = await ArtistHost();
            if (messages.All(m=>m.Id!=id))
                messages.Add(new(id,messages.Count+1,chat,owner,"Creator","Human",text,now));
            var turn = new CommunicationMessageReceivedEvent(provider,chat.ToString(),owner.ToString(),text,
                new Dictionary<string,string> { [CommunicationMessageContextKeys.SenderOrganizationUserId]=owner.ToString() },id,1,id);
            var result = await host.DeliverEventAsync(CommunicationEvents.MessageReceived,turn,id);
            Assert.True(result.Succeeded,result.Error);
            var answer = platform.Progress.Last().GetProperty("delta").GetString()!;
            messages.Add(new(Guid.NewGuid(),messages.Count+1,chat,artist,"Artist","Agent",answer,now));
            return answer;
        }

        var board = await Ask(brief, Guid.NewGuid());
        Assert.True(board.Contains("6 seconds per shot, 1080 x 1920 pixels"),board);
        if (studio!=null)
        {
            Assert.Empty(accepted);
            Assert.Empty(jobs);
            var plan=board.Split("\nTo render locally, reply ");
            Assert.Equal(2,plan.Length);
            Assert.StartsWith("Approve storyboard ",plan[1]);
            var digest=studio.Save("for-approval.md",review+"\n\n## Kai\n\n"+plan[0]+"\n");
            if (!render) return;
            Assert.Equal(digest,Environment.GetEnvironmentVariable("CSWEET_CREATOR_APPROVE"));
        }
        Assert.Empty(accepted);
        if (studio==null)
        {
            var badCode=board.EndsWith("000000000000",StringComparison.Ordinal) ? "111111111111" : "000000000000";
            Assert.Contains("Only the requester",await Ask("Approve storyboard "+badCode,Guid.NewGuid()));
            Assert.Empty(accepted);
        }
        var approval = board.Split("reply ").Last();
        var id = Guid.NewGuid();
        await Ask(approval,id);
        await Ask(approval,id);
        Assert.Equal(id,Assert.Single(accepted).Origin!.MessageId);
        Assert.Empty(jobs);
        if (!render)
        {
            await CheckWorkflow(accepted.Single());
            return;
        }

        var (asset, master) = studio==null ? await RenderMaster(accepted.Single())
            : await LocalMaster(studio,accepted.Single());
        media[0] = media[0] with { Status="Succeeded", Revision=2, Assets=[asset] };
        var deliveries = new Dictionary<string,CommunicationMessage>();
        platform.RegisterCapability<JsonElement,CommunicationMessage>(CommunicationCapabilities.MessageSend,(q,_) =>
        {
            Assert.Equal(chat,q.GetProperty("chatId").GetGuid());
            Assert.Equal(asset.Id,q.GetProperty("attachmentMediaAssetIds")[0].GetGuid());
            var key = q.GetProperty("idempotencyKey").GetString()!;
            if (deliveries.TryGetValue(key, out var sent)) return Task.FromResult(sent);
            var delivery = Guid.NewGuid();
            var notice = new CommunicationMessage(delivery,messages.Count+1,chat,artist,"Kai","Agent",
                q.GetProperty("content").GetString()!,now)
            {
                Attachments = [new CommunicationAttachment(Guid.NewGuid(),delivery,asset.FileName,
                    asset.ContentType,asset.Size,asset.Sha256) { MediaAssetId=asset.Id }]
            };
            messages.Add(notice);
            deliveries.Add(key,notice);
            return Task.FromResult(notice);
        });
        var wake = new { aggregateId = media[0].Id, aggregateType = "MediaJob" };
        var eventId = Guid.NewGuid();
        for (var n=0; n<2; n++)
        {
            var result = await (await ArtistHost()).DeliverEventAsync(WorkstreamEventNames.MediaJobCompletedV1,wake,eventId);
            Assert.True(result.Succeeded,result.Error);
        }
        var delivered = Assert.Single(Assert.Single(deliveries.Values).Attachments);
        Assert.Equal(asset.Sha256,delivered.Sha256);
        // The creator brings the same reviewed bytes into the producer's conversation as a new attachment.
        var upload = Guid.NewGuid();
        Assert.NotEqual(delivered.MediaAssetId,upload);
        if (studio!=null)
        {
            await FinishPrivate(studio,code,asset,master,upload);
            return;
        }
        await Chat($"Finish {Code} | Reviewed the artist's master",file:upload,uploaded:asset);
        Assert.Equal(2,jobs.Count);
        var folder = Directory.CreateDirectory(Path.Combine(Environment.GetEnvironmentVariable("CSWEET_CREATOR_EXPORTS")!,"kai"));
        await ExportCuts(folder,master,upload);
        Assert.Contains("unverified",await Chat($"Posted {Code} youtube | https://www.youtube.com/shorts/abc123xyz45"));
        Assert.Contains("unverified",await Chat($"Posted {Code} tiktok | https://www.tiktok.com/@Lab/video/123456789"));
        Assert.Contains("disabled",await Chat($"Question {Code} youtube | test"));
        Assert.Contains("Follow-up idea",await Chat($"Question {Code} tiktok | What about rectangles?"));
        Assert.Equal(2, sent.Values.Count(m=>m.Attachments.Count>0));
        Assert.Equal(2, documents.Count);
        Assert.Equal(3,serviceCalls.Count);
    }
}
