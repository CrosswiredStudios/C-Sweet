using CSweet.Agent.SDK;
using CSweet.Infrastructure.GenAi;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.Testing;
using Microsoft.Extensions.AI;

namespace CSweet.CreatorWorkflow.Tests;

public sealed partial class EpisodeJourney
{
    private StudioSession? studio;
    private sealed record Selection(string SlateHash,int Day,string Source,string Notes);
    private sealed class StudioFactAttribute : FactAttribute
    {
        public StudioFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_CREATOR_LIVE_DIR")))
                Skip="Opt in with a private CSWEET_CREATOR_LIVE_DIR and a configured live model.";
        }
    }

    // Restart the isolated broker from the same public requests. Reuse only exact, recorded
    // model exchanges from this private run directory. No direct edits to agent state.
    private sealed class StudioSession
    {
        internal readonly TestModelEndpoint Endpoint=TestModelEndpoint.FromEnvironment("CSWEET_TEST_MODEL")
            ?? throw new InvalidOperationException("Set CSWEET_TEST_MODEL_URL and CSWEET_TEST_MODEL_MODEL.");
        internal readonly string Root=Directory.CreateDirectory(Environment.GetEnvironmentVariable("CSWEET_CREATOR_LIVE_DIR")!).FullName;
        private string? edition;
        internal void OpenEdition()
        {
            var number=int.Parse(Environment.GetEnvironmentVariable("CSWEET_CREATOR_EDITION") ?? "1");
            Assert.InRange(number,1,99);
            if (number>1) edition=Directory.CreateDirectory(Path.Combine(Root,$"evidence-{number}")).FullName;
        }
        internal readonly Dictionary<string,(Guid Id,string Digest,byte[] Video)> References=[];
        internal bool MasterOnly => Environment.GetEnvironmentVariable("CSWEET_CREATOR_STAGE")=="master";
        internal bool ReplayOnly => Environment.GetEnvironmentVariable("CSWEET_CREATOR_REPLAY_ONLY")=="1";
        internal StudioSession Branch(string key)=>new()
        {
            edition=Directory.CreateDirectory(PathFor("render-"+Hash(key)[..16])).FullName
        };
        internal void OpenContinuity(bool match=false) => edition=Directory.CreateDirectory(PathFor(match ? "match" : "continuity")).FullName;
        internal string PathFor(string name) => Path.Combine(edition ?? Root,name);
        internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        internal string Save(string name,string text)
        {
            string path=PathFor(name);
            if (File.Exists(path)) Assert.Equal(File.ReadAllText(path),text);
            else
            {
                var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                File.WriteAllText(temporary,text);
                File.Move(temporary,path);
            }
            return Hash(text);
        }
        internal string Read(string name) => File.ReadAllText(PathFor(name));
        internal IChatClient Client(string role) => new Journal(this,role,Endpoint.CreateChatClient());
        private sealed class Journal(StudioSession session,string role,IChatClient inner) : DelegatingChatClient(inner)
        {
            public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
                ChatOptions? options=null,CancellationToken token=default)
            {
                var turns=messages.ToArray();
                var key=Hash(JsonSerializer.Serialize(new {role,endpoint=session.Endpoint.ToString(),
                    input=turns.Select(m=>new {role=m.Role.ToString(),m.Text}),options?.MaxOutputTokens}));
                foreach(var message in turns)
                {
                    for(int i=0;i<message.Contents.Count;i++)
                    {
                        if(message.Contents[i] is not AgentMediaAssetReferenceContent grant) continue;
                        Assert.Equal("1",Environment.GetEnvironmentVariable("CSWEET_CREATOR_ALLOW_FRAMES"));
                        var source=session.References[grant.OpaqueReference];
                        Assert.Equal(source.Id,grant.AssetId);
                        Assert.Equal(source.Digest,grant.Sha256);
                        Assert.Equal(source.Digest,Convert.ToHexStringLower(SHA256.HashData(source.Video)));
                        Assert.True(grant.ExpiresAt>DateTimeOffset.UtcNow);
                        var jpeg=await MediaFinisher.ReviewFramesAsync(source.Video,grant.ContentType,token);
                        key=Hash(key+source.Digest+Convert.ToHexStringLower(SHA256.HashData(jpeg)));
                        message.Contents[i]=new DataContent(jpeg,"image/jpeg");
                    }
                }
                var file=$"{role}-{key}.json";
                var original=Path.Combine(session.Root,file);
                var replay=File.Exists(original) ? original : session.PathFor(file);
                if (File.Exists(replay))
                {
                    var prior=JsonDocument.Parse(File.ReadAllText(replay)).RootElement;
                    var text=prior.GetProperty("text").GetString()!;
                    Assert.Equal(key,prior.GetProperty("key").GetString());
                    Assert.Equal(Hash(text),prior.GetProperty("digest").GetString());
                    return new ChatResponse(new ChatMessage(ChatRole.Assistant,text));
                }
                Assert.False(session.MasterOnly || session.ReplayOnly,"Local replay requires retained model exchanges.");
                var reply=await base.GetResponseAsync(turns,options,token);
                var output=reply.Text;
                session.Save(file,JsonSerializer.Serialize(new {key,role,model=session.Endpoint.Model,
                    at=DateTimeOffset.UtcNow,digest=Hash(output),text=output},Web));
                return reply;
            }
        }
    }

    [StudioFact]
    public async Task Live_team_from_original_pitch_to_private_channel_previews()
    {
        studio=new StudioSession();
        var day=Environment.GetEnvironmentVariable("CSWEET_CREATOR_STAGE") ?? "pitch";
        var id=Guid.ParseExact(StudioSession.Hash(studio.Root)[..32],"N");
        var brief=Environment.GetEnvironmentVariable("CSWEET_CREATOR_BRIEF") ??
            "Pitch an original visual STEM series for ages 7–11 and their teachers about surprising things in nature we can SEE in motion. Rank the strongest idea first. Choose vividly distinct, simple subjects suitable for four beautiful six-second macro or landscape shots. Teach one accurate cause and effect with short readable captions. No people, lettering, diagrams, logos or stunts. Use vivid, handcrafted miniature sets.";
        var start=Environment.GetEnvironmentVariable("CSWEET_CREATOR_DATE") ?? DateTime.Today.AddDays(1).ToString("yyyy-MM-dd");
        var command=File.Exists(studio.PathFor("concept.txt")) ? studio.Read("concept.txt") : $"Week | Pocket Lab | {start} | {brief}";
        studio.Save("concept.txt",command);
        var slate=await Chat(command,id);
        Assert.True(slate.Contains($"Script {id:N}"[..19]),slate);
        var slateHash=studio.Save("pitches.md",slate);
        Assert.Empty(jobs);
        if (day=="pitch") return;
        var team=Environment.GetEnvironmentVariable("CSWEET_CREATOR_TEAM")=="1";
        Assert.True(day is "prepare" or "render" || team && studio.MasterOnly);
        if(!team) studio.OpenEdition();
        var selection=JsonSerializer.Deserialize<Selection>(studio.Read("selection.json"),Web)!;
        Assert.Equal(slateHash,selection.SlateHash);
        Assert.InRange(selection.Day,1,7);
        var episode=id.ToString("N")[..12]+"-"+selection.Day;
        if(team)
        {
            studio.OpenEdition();
            var direction=Environment.GetEnvironmentVariable("CSWEET_CREATOR_DIRECTION");
            var outcome=await ReviewedEpisode(episodeCode:episode,develop:$"Develop {episode} | Ida"+
                (string.IsNullOrWhiteSpace(direction) ? "" : " | "+direction));
            var digest=studio.Save("for-approval.md",outcome.Report);
            if(day=="prepare") return;
            Assert.Equal(digest,Environment.GetEnvironmentVariable("CSWEET_CREATOR_APPROVE"));
            var approval=outcome.Report.Split('\n').Last();
            var accepted=await Chat(approval,Guid.ParseExact(digest[..32],"N"));
            Assert.True(accepted.Contains("Private production approved"),accepted);
            Assert.Single(jobs);
            await RunStudioMedia(studio);
            return;
        }
        var script=await Chat($"Script {episode} | {selection.Source} | {selection.Notes}");
        for(int revision=1;revision<=3;revision++)
        {
            var code=episode+"."+revision;
            Assert.True(script.Contains(code),script);
            studio.Save($"script-{revision}.md",script);
            var outcome=await ReviewedEpisode(episodeCode:code);
            studio.Save($"review-{revision}.md",outcome.Report);
            if (outcome.Feedback==null)
            {
                await RunArtist(day=="render",code,outcome.Report);
                return;
            }
            Assert.True(revision<3,outcome.Feedback);
            script=await ReviseFromFinding(code,outcome);
        }
    }
}
