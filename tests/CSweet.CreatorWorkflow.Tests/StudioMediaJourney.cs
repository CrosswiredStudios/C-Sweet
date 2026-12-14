using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Contracts.GenAi;
using CSweet.Infrastructure.GenAi;
using CSweet.WorkManagement.Contracts;

namespace CSweet.CreatorWorkflow.Tests;

public sealed partial class EpisodeJourney
{
    private sealed class TerminalProviderFailure(string ticket) : Exception(ticket);
    private int flaws;

    private void BindInspection(Dictionary<Guid,byte[]> masters)
    {
        runtime.RegisterCapability<ReferenceMediaAssetRequest,MediaAssetReference>(PlatformCapabilities.MediaAssetReference,(q,_) =>
        {
            Assert.Equal(Guid.Empty,q.WorkstreamId);
            Assert.Equal("media.visual-review.v1",q.PurposeTypeKey);
            var job=Assert.Single(jobs.Values,x=>x.Result.Assets.Any(a=>a.Id==q.AssetId));
            Assert.Equal("Succeeded",job.Result.Status);
            Assert.True(Recipe(job.Request).GenerateAudio);
            var file=Assert.Single(job.Result.Assets);
            var reference=Guid.NewGuid().ToString("N");
            if(studio!=null) studio.References.Add(reference,(file.Id,file.Sha256,masters[file.Id]));
            return Task.FromResult(new MediaAssetReference(file.Id,Guid.Empty,q.PurposeTypeKey,
                file.ContentType,file.Sha256,file.Size,reference,DateTimeOffset.UtcNow.AddMinutes(10)));
        });
    }

    private void FailJob(string key,string error)
    {
        var (request,job)=jobs[key];
        jobs[key]=(request,job with {Status="Failed",Revision=2,ErrorCode=error});
    }

    private async Task RunStudioMedia(StudioSession run)
    {
        Assert.Equal("8188",Environment.GetEnvironmentVariable("CSWEET_CREATOR_MEDIA_PORT"));
        var frames=Environment.GetEnvironmentVariable("CSWEET_CREATOR_ALLOW_FRAMES");
        if(run.MasterOnly) Assert.NotEqual("1",frames);
        else Assert.Equal("1",frames);
        var masters=new Dictionary<Guid,byte[]>();
        if(!run.MasterOnly) BindInspection(masters);
        for(int i=0;i<4;i++)
        {
            var key=jobs.Keys.FirstOrDefault(k=>jobs[k].Result.Status=="Queued");
            if(key==null) break;
            var request=jobs[key].Request;
            var plan=Recipe(request);
            Assert.False(Assert.Single(plan.Exports).Mute);
            if(!plan.Local)
            {
                Assert.True(plan.GenerateAudio && plan.ContinuousShots);
                Assert.All(plan.Captions!,x=>Assert.True(x.Callout));
                var branch=run.Branch(key);
                try
                {
                    var (asset,bytes)=await LocalMaster(branch,request);
                    // The existing submission and media are durable. Resume from these on a
                    // separately authorized review without issuing a second provider request.
                    if(run.MasterOnly)
                    {
                        Assert.Equal(asset.Size,bytes.LongLength);
                        Assert.Empty(run.References);
                        Assert.DoesNotContain(jobs.Values,x=>Recipe(x.Request).Local);
                        return;
                    }
                    masters.Add(asset.Id,bytes);
                    Complete(key,asset);
                }
                catch(TerminalProviderFailure error)
                {
                    branch.Save("terminal-error.txt",error.Message);
                    FailJob(key,"provider_execution_error");
                }
            }
            else
            {
                var id=request.Input.GetProperty("sourceAssetIds")[0].GetGuid();
                var channel=key.Split(':')[2];
                Assert.Contains(channel,new[]{"youtube","tiktok"});
                Assert.Equal(4,plan.Captions!.Count);
                run.Save(channel+"-captions.json",JsonSerializer.Serialize(plan.Captions,Web));
                await using var source=new MemoryStream(masters[id],false);
                var output=Assert.Single(await MediaFinisher.ProcessAsync(plan,[new("master.mp4","video/mp4",source)],default));
                var bytes=await Read(output);
                var cut=Asset(channel+".mp4",output,bytes);
                SaveFilm(run,cut,bytes);
                Complete(key,cut);
            }
            var job=jobs[key].Result;
            await Wake(job.Id);
            await Wake(job.Id);
        }
        await Review();
        var summary=Assert.Single(sent,x=>x.Key.StartsWith("studio-end:")).Value;
        Assert.True(sent.Values.Count(x=>x.Attachments.Count==1)==2,summary.Content);
        Assert.Equal(2,jobs.Values.Count(x=>Recipe(x.Request).Local && x.Result.Status=="Succeeded"));
        Assert.InRange(jobs.Count,3,4);
        // Retain an earlier blocked report. Never replace a recorded review with a later outcome.
        var previous=run.PathFor("result.md");
        var report=File.Exists(previous) && run.Read("result.md")!=summary.Content ? "private-previews.md" : "result.md";
        run.Save(report,summary.Content);
    }


    private readonly Queue<string> rejectedInspections=new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rejected_corrective_review_only_returns_the_verified_original_as_held_drafts(bool changed)
    {
        await Chat(Start,first);
        var plan=await ReviewedEpisode(episodeCode:Code,develop:"Develop 0123456789ab-1 | Ida");
        BindInspection([]);
        flaws=1;
        var command=plan.Report.Split('\n').Last();
        var approval=Guid.NewGuid();
        await Chat(command,approval);
        var key=Assert.Single(jobs).Key;
        var original=Complete(key);
        var asset=Assert.Single(original.Assets);
        await Wake(original.Id);
        var correction=Assert.Single(jobs.Keys,x=>x!=key);
        var revised=Complete(correction);
        if(changed) Complete(key,asset with {Sha256=new string('e',64)});
        foreach(var reply in System.Text.Json.JsonSerializer.Deserialize<string[]>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","rejected-visual-review.json")))!)
            rejectedInspections.Enqueue(reply);
        var before=calls;
        await Wake(revised.Id);
        await Wake(revised.Id);
        await Review();
        Assert.Empty(rejectedInspections);
        Assert.Equal(before+2,calls);
        Assert.Equal(2,jobs.Values.Count(j=>Recipe(j.Request).GenerateAudio));
        var edits=jobs.Where(j=>Recipe(j.Value.Request).Local).ToArray();
        Assert.Equal(changed ? 0 : 2,edits.Length);
        foreach(var edit in edits)
        {
            Assert.Equal(asset.Id,edit.Value.Request.Input.GetProperty("sourceAssetIds")[0].GetGuid());
            var result=Complete(edit.Key);
            await Wake(result.Id);
            await Wake(result.Id);
        }
        Assert.Equal(edits.Length,sent.Values.Count(x=>x.Attachments.Count==1));
        var held=Assert.Single(sent,x=>x.Key.StartsWith("studio-end:"));
        Assert.Contains("Held for review",held.Value.Content);
        Assert.Contains("Held for review",await Chat($"Approve {Code} youtube | @Lab | Release"));
        Assert.Empty(documents);
    }

    [Fact]
    public async Task Master_checkpoint_resumes_the_same_job_only_after_review_is_enabled()
    {
        await Chat(Start,first);
        var plan=await ReviewedEpisode(episodeCode:Code,develop:"Develop 0123456789ab-1 | Ida");
        var approval=Guid.NewGuid();
        var command=plan.Report.Split('\n').Last();
        await Chat(command,approval);
        var original=Assert.Single(jobs);
        Assert.True(Recipe(original.Value.Request).GenerateAudio);

        // No frame grant until the local file is released to the visual review stage.
        // A replay and a fresh attention callback must leave the same pending job alone.
        var before=calls;
        await Chat(command,approval);
        await Review();
        Assert.Equal(original.Value.Result.Id,Assert.Single(jobs).Value.Result.Id);
        Assert.Equal(before,calls);
        Assert.DoesNotContain(sent.Values,m=>m.Attachments.Count>0);

        BindInspection([]);
        var completed=Complete(original.Key);
        await Wake(completed.Id);
        await Wake(completed.Id);
        Assert.Equal(before+1,calls);
        Assert.Single(jobs.Values,j=>Recipe(j.Request).GenerateAudio);
        Assert.Equal(2,jobs.Values.Count(j=>Recipe(j.Request).Local));
        Assert.All(jobs.Values,j=>Assert.Equal(approval,j.Request.Origin!.MessageId));
    }

    [Theory]
    [InlineData("lost")]
    [InlineData("failed")]
    [InlineData("correct")]
    [InlineData("hold")]
    [InlineData("canceled")]
    public async Task Explainer_team_uses_the_reviewed_board_and_recovers_once(string incident)
    {
        await Chat(Start,first);
        var plan=await ReviewedEpisode(correction:true,episodeCode:Code,develop:"Develop 0123456789ab-1 | Ida");
        var command=plan.Report.Split('\n').Last();
        Assert.StartsWith("Produce 0123456789ab-1.2 ",command);
        Assert.Contains("Approval must match",await Chat(command+"0"));
        Assert.Empty(jobs);
        BindInspection([]);
        flaws=incident switch {"correct"=>1,"hold"=>2,_=>0};
        loseJob=incident=="lost";
        var approval=Guid.NewGuid();
        await Chat(command,approval);
        await Chat(command,approval);
        await Review();
        var firstKey=Assert.Single(jobs).Key;
        var initial=jobs[firstKey];
        var recipe=Recipe(initial.Request);
        Assert.True(recipe.GenerateAudio && recipe.ContinuousShots);
        Assert.All(recipe.Captions!,x=>Assert.True(x.Callout));
        Assert.All(recipe.Shots!,shot=>Assert.Contains(shot,plan.Report));
        await CheckWorkflow(initial.Request);
        if(incident=="failed") FailJob(firstKey,"provider_execution_error");
        else if(incident=="canceled") jobs[firstKey]=(initial.Request,initial.Result with {Status="Canceled"});
        else Complete(firstKey);
        await Wake(initial.Result.Id);
        await Wake(initial.Result.Id);
        if(incident=="canceled")
        {
            Assert.Single(jobs);
            Assert.Contains(sent.Values,x=>x.Content.Contains("Held for review"));
            return;
        }
        if(incident!="lost")
        {
            var retry=Assert.Single(jobs.Keys,k=>k!=firstKey);
            Assert.Equal(approval,jobs[retry].Request.Origin!.MessageId);
            if(incident!="failed") Assert.Contains("Keep four equal sides.",Recipe(jobs[retry].Request).Shots![0]);
            var result=Complete(retry);
            await Wake(result.Id);
            await Wake(initial.Result.Id);
        }
        var edits=jobs.Where(x=>Recipe(x.Value.Request).Local).ToArray();
        Assert.Equal(2,edits.Length);
        foreach(var edit in edits)
        {
            Assert.False(Recipe(edit.Value.Request).Exports[0].Mute);
            Assert.Equal(approval,edit.Value.Request.Origin!.MessageId);
            var completed=Complete(edit.Key);
            await Wake(completed.Id);
            await Wake(completed.Id);
        }
        await Review();
        Assert.Equal(incident=="lost" ? 3 : 4,jobs.Count);
        Assert.Equal(2,sent.Values.Count(x=>x.Attachments.Count==1));
        Assert.Equal(incident=="hold",Assert.Single(sent,x=>x.Key.StartsWith("studio-end:")).Value.Content.Contains("Held for review"));
    }
}
