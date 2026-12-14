using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.GenAi;
using CSweet.WorkManagement.Contracts;

namespace CSweet.CreatorWorkflow.Tests;

public sealed partial class EpisodeJourney
{
    // The only network destination for media is the explicitly configured offline worker.
    private sealed class LocalClients : IHttpClientFactory, IDisposable
    {
        private readonly HttpClient client=new(new HttpClientHandler { AllowAutoRedirect=false,UseProxy=false });
        public HttpClient CreateClient(string name) => client;
        public void Dispose() => client.Dispose();
    }

    // The provider renders all four branches of Kai's actual production plan in one job.
    // H3 works on a 17k+5 frame grid. The finisher trims 158 frames to six seconds.
    private const string H3 = """
        {
          "1":{"class_type":"UNETLoader","inputs":{"unet_name":"minimax_h3_fl2va_pruned_int8_convrot.safetensors","weight_dtype":"default"}},
          "2":{"class_type":"LoraLoaderModelOnly","inputs":{"model":["1",0],"lora_name":"minimax_h3_fl2v_turbo_8step_v1.0_comfyui_bf16.safetensors","strength_model":1.0}},
          "3":{"class_type":"CLIPLoader","inputs":{"clip_name":"qwen3vl_32b_minimax_h3_nvfp4_awq.safetensors","type":"minimax","device":"default"}},
          "4":{"class_type":"VAELoader","inputs":{"vae_name":"minimax_h3_video_vae_int8_convrot.safetensors"}},
          "5":{"class_type":"MiniMaxH3ImageToVideo","inputs":{"clip":["3",0],"vae":["4",0],"prompt":"{{prompt}}","width":576,"height":1024,"length":158}},
          "6":{"class_type":"BasicGuider","inputs":{"model":["2",0],"conditioning":["5",0]}},
          "7":{"class_type":"BasicScheduler","inputs":{"model":["2",0],"scheduler":"simple","steps":8,"denoise":1}},
          "8":{"class_type":"RandomNoise","inputs":{"noise_seed":"{{seed}}"}},
          "9":{"class_type":"KSamplerSelect","inputs":{"sampler_name":"res_multistep"}},
          "10":{"class_type":"SamplerCustomAdvanced","inputs":{"noise":["8",0],"guider":["6",0],"sampler":["9",0],"sigmas":["7",0],"latent_image":["5",1]}},
          "11":{"class_type":"VAEDecode","inputs":{"samples":["10",0],"vae":["4",0]}},
          "12":{"class_type":"CreateVideo","inputs":{"images":["11",0],"fps":24}},
          "13":{"class_type":"SaveVideo","inputs":{"video":["12",0],"filename_prefix":"creator/shot-{{duration}}s","format":"mp4","format.codec":"auto"}}
        }
        """;

    private static void CheckBranches(string graph,MediaProduction recipe)
    {
        using var nodes=JsonDocument.Parse(graph);
        var body=nodes.RootElement.GetProperty("prompt");
        for (int i=0;i<4;i++)
        {
            string prefix=i==0 ? "" : $"variant{i}_";
            var shot=body.GetProperty(prefix+"5").GetProperty("inputs");
            Assert.Equal(recipe.Shots![i],shot.GetProperty("prompt").GetString());
            if(recipe.GenerateAudio)
            {
                var audio=body.GetProperty(prefix+"12").GetProperty("inputs").GetProperty("audio")[0].GetString();
                Assert.Equal("VAEDecodeAudio",body.GetProperty(audio!).GetProperty("class_type").GetString());
                if(i>0 && recipe.ContinuousShots) Assert.Equal($"csweet_tail_{i}",shot.GetProperty("first_frame")[0].GetString());
            }
            var export=body.GetProperty(prefix+"13").GetProperty("inputs");
            Assert.Equal(prefix+"12",export.GetProperty("video")[0].GetString());
        }
    }

    private static async Task<(MediaJobAsset,byte[])> LocalMaster(StudioSession run,RequestMediaJobRequest request) =>
        await CheckWorkflow(request,run) ?? throw new InvalidOperationException("No master returned.");

    private static async Task<(MediaJobAsset,byte[])?> CheckWorkflow(RequestMediaJobRequest request,StudioSession? run=null)
    {
        using var clients=new LocalClients();
        var adapter=new ComfyUiLocalGenAiProviderAdapter(clients);
        var port=Environment.GetEnvironmentVariable("CSWEET_CREATOR_MEDIA_PORT") ?? "8197";
        Assert.Contains(port,new[]{"8197","8188"});
        var profile=new GenAiProviderProfile { ProviderType=adapter.ProviderType,BaseUrl=$"http://127.0.0.1:{port}" };
        var config=new GenAiOperationConfiguration { TemplateJson=H3, OutputSelector="13" };
        var recipe=Recipe(request);
        MediaFinisher.Validate(recipe,0);
        Assert.Equal(6,recipe.ShotSeconds);
        var submission=new GenAiMediaRequest(recipe.Shots![0],Seed:412738,Width:576,Height:1024,
            DurationSeconds:recipe.ShotSeconds,Production:recipe);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(45));
        var ct=timeout.Token;
        await adapter.ValidateOperationAsync(profile,config,ct);
        var graph=await adapter.RenderRequestAsync(profile,config,submission,[],ct);
        CheckBranches(graph,recipe);
        if (run==null) return null;
        run.Save("production.json",JsonSerializer.Serialize(recipe,Web));
        run.Save("workflow.json",graph);
        var ticket=SelectTicket(run,port);
        if(run.ReplayOnly)
        {
            Assert.True(File.Exists(run.PathFor(ticket)) && File.Exists(run.PathFor("master.mp4")),
                "Replay requires an existing ticket and retained video.");
        }
        var job=await SubmitOnce(run,adapter,profile,config,submission,ticket,ct);
        var subject=Environment.GetEnvironmentVariable("CSWEET_CREATOR_CONTINUITY");
        if (!string.IsNullOrWhiteSpace(subject))
        {
            Assert.Contains(subject,recipe.Shots![0]);
            Assert.True(File.Exists(run.PathFor("master.mp4")));
            run.OpenContinuity();
            if (File.Exists(run.PathFor("workflow.json")))
            {
                using var detail=JsonDocument.Parse(run.Read("workflow.json"));
                var prompt=detail.RootElement.GetProperty("prompt").GetProperty("5").GetProperty("inputs").GetProperty("prompt");
                Assert.Equal(SubjectPrompt(subject,recipe.Shots[2]),prompt.GetString());
            }
        }
        var motion=Environment.GetEnvironmentVariable("CSWEET_CREATOR_END_MOTION");
        if (!string.IsNullOrWhiteSpace(motion))
        {
            Assert.False(string.IsNullOrWhiteSpace(subject));
            Assert.True(File.Exists(run.PathFor("master.mp4")));
            Assert.Contains(motion,run.Read("../selection.json"));
            run.OpenContinuity(match:true);
            run.Save("motion.txt",motion);
        }
        const string name="master.mp4";
        if (File.Exists(run.PathFor(name)))
        {
            var saved=await File.ReadAllBytesAsync(run.PathFor(name),ct);
            var cached=JsonSerializer.Deserialize<MediaJobAsset>(run.Read(name+".json"),Web)!;
            Assert.Equal(cached.Sha256,Convert.ToHexStringLower(SHA256.HashData(saved)));
            return (cached,saved);
        }
        var clips=(await ReadClips(adapter,profile,config,job,ct)).ToArray();
        try
        {
            Assert.Equal(4,clips.Length);
            if (!string.IsNullOrWhiteSpace(subject))
            {
                var details=string.IsNullOrWhiteSpace(motion)
                    ? await DetailShots(run,adapter,profile,config,submission,subject,ct)
                    : await MatchCut(run,adapter,profile,config,submission,subject,motion,ct);
                Assert.Equal(2,details.Count);
                await clips[2].Content.DisposeAsync();
                await clips[3].Content.DisposeAsync();
                clips[2]=details[0];
                clips[3]=details[1];
            }
            var output=Assert.Single(await MediaFinisher.ProcessAsync(recipe,clips,ct));
            var master=await Read(output);
            var asset=Asset(name,output,master);
            SaveFilm(run,asset,master);
            return (asset,master);
        }
        finally
        {
            foreach(var clip in clips) await clip.Content.DisposeAsync();
        }
    }

    private static string SubjectPrompt(string subject,string shot) => $"Subject of this entire shot: {subject}. {shot}";

    // A pair of follow-up shots may refer to the subject only as "it" or "the model".
    // Re-establish the exact approved subject in the provider context for those two clips.
    private static async Task<IReadOnlyList<GenAiAdapterOutput>> DetailShots(StudioSession run,
        ComfyUiLocalGenAiProviderAdapter adapter,GenAiProviderProfile profile,GenAiOperationConfiguration config,
        GenAiMediaRequest submission,string subject,CancellationToken ct)
    {
        var full=submission.Production!;
        var plan=full with { Shots=full.Shots!.Skip(2).ToArray(),Exports=[full.Exports.Single() with {Seconds=12}] };
        MediaFinisher.Validate(plan,0);
        var request=submission with { Production=plan,Prompt=plan.Shots![0], Seed=submission.Seed+2 };
        var template=System.Text.Json.Nodes.JsonNode.Parse(H3)!;
        template["5"]!["inputs"]!["prompt"]=SubjectPrompt(subject,"{{prompt}}");
        config.TemplateJson=template.ToJsonString();
        run.Save("workflow.json",await adapter.RenderRequestAsync(profile,config,request,[],ct));
        var job=await SubmitOnce(run,adapter,profile,config,request,"provider-job.txt",ct);
        return await ReadClips(adapter,profile,config,job,ct);
    }

    // Condition the final shot on the preceding shot's last used frame.
    private static async Task<IReadOnlyList<GenAiAdapterOutput>> MatchCut(StudioSession run,
        ComfyUiLocalGenAiProviderAdapter adapter,GenAiProviderProfile profile,GenAiOperationConfiguration config,
        GenAiMediaRequest submission,string subject,string motion,CancellationToken ct)
    {
        var pair=await ReadClips(adapter,profile,config,run.Read("../provider-job.txt"),ct);
        Assert.Equal(2,pair.Count);
        await pair[1].Content.DisposeAsync();
        var path=run.PathFor("reference.png");
        if (!File.Exists(path))
        {
            var info=new System.Diagnostics.ProcessStartInfo("ffmpeg") { UseShellExecute=false, CreateNoWindow=true };
            foreach (var a in new[]{"-v","error","-nostdin","-ss","17.95","-i",run.PathFor("../master.mp4"),
                "-frames:v","1","-vf","scale=576:1024",path}) info.ArgumentList.Add(a);
            using var ffmpeg=System.Diagnostics.Process.Start(info)!;
            await ffmpeg.WaitForExitAsync(ct);
            Assert.Equal(0,ffmpeg.ExitCode);
        }
        var frame=await File.ReadAllBytesAsync(path,ct);
        var digest=Convert.ToHexStringLower(SHA256.HashData(frame));
        var id=Guid.ParseExact(digest[..32],"N");
        var filename=digest+".png";
        var template=System.Text.Json.Nodes.JsonNode.Parse(H3)!;
        template["14"]=System.Text.Json.Nodes.JsonNode.Parse("""{"class_type":"LoadImage","inputs":{"image":"{{source_asset_0}}"}}""");
        var inputs=template["5"]!["inputs"]!;
        inputs["first_frame"]=new System.Text.Json.Nodes.JsonArray("14",0);
        inputs["prompt"]="Time-lapse. "+SubjectPrompt(subject,motion)+" {{prompt}}";
        config.TemplateJson=template.ToJsonString();
        var request=submission with { Production=null,Prompt=submission.Production!.Shots![3],Seed=submission.Seed+4,SourceAssetIds=[id] };
        run.Save("workflow.json",await adapter.RenderRequestAsync(profile,config,request,[filename],ct));
        await using var stream=new MemoryStream(frame,false);
        var job=await SubmitOnce(run,adapter,profile,config,request,"provider-job.txt",ct,
            new Dictionary<Guid,GenAiAdapterInput> { [id]=new(id,filename,"image/png",stream) });
        var last=Assert.Single(await ReadClips(adapter,profile,config,job,ct));
        return [pair[0],last];
    }

    private static string SelectTicket(StudioSession run,string port)
    {

        var attempt="provider-job.txt";
        var retry=Environment.GetEnvironmentVariable("CSWEET_CREATOR_RETRY_FAILED_JOB");
        if (port=="8188")
        {
            // A second local worker cannot look up the first worker's job IDs.
            // Failover needs explicit acknowledgement of the exited private worker.
            attempt="provider-8188.txt";
            if (!File.Exists(run.PathFor(attempt)) && File.Exists(run.PathFor("submitting")))
            {
                Assert.Equal(run.Read("provider-retry.txt"),Environment.GetEnvironmentVariable("CSWEET_CREATOR_EXITED_JOB"));
                Assert.False(File.Exists(run.PathFor("master.mp4")));
            }
        }
        else if (File.Exists(run.PathFor("submitting-8188")))
            throw new InvalidOperationException("Use the original local worker on port 8188.");
        else if (File.Exists(run.PathFor("provider-retry.txt"))) attempt="provider-retry.txt";
        else if (!string.IsNullOrEmpty(retry))
        {
            // An operator can authorize one retry after preserving a terminal, empty
            // result from /history. A timeout or a missing job is never evidence of failure.
            using var record=JsonDocument.Parse(run.Read("provider-failure.json"));
            var failure=record.RootElement;
            Assert.Equal(run.Read(attempt),retry);
            Assert.Equal(retry,failure.GetProperty("job").GetString());
            Assert.Equal("error",failure.GetProperty("status").GetString());
            Assert.Equal(0,failure.GetProperty("outputs").GetInt32());
            Assert.False(File.Exists(run.PathFor("master.mp4")));
            attempt="provider-retry.txt";
        }
        return attempt;
    }

    private static async Task<string> SubmitOnce(StudioSession run,ComfyUiLocalGenAiProviderAdapter adapter,
        GenAiProviderProfile profile,GenAiOperationConfiguration config,GenAiMediaRequest request,string ticket,CancellationToken ct,
        IReadOnlyDictionary<Guid,GenAiAdapterInput>? sources=null)
    {
        if (File.Exists(run.PathFor(ticket))) return run.Read(ticket);
        var marker=ticket switch
        {
            "provider-retry.txt"=>"retrying",
            "provider-8188.txt"=>"submitting-8188",
            _=>"submitting"
        };
        // Fail closed after an ambiguous submission. Never spend twice on restart.
        using (File.Open(run.PathFor(marker),FileMode.CreateNew,FileAccess.Write)) { }
        var accepted=await adapter.SubmitAsync(profile,config,request,sources ?? new Dictionary<Guid,GenAiAdapterInput>(),null,ct);
        run.Save(ticket,accepted.ProviderJobId);
        return accepted.ProviderJobId;
    }

    private static async Task<IReadOnlyList<GenAiAdapterOutput>> ReadClips(ComfyUiLocalGenAiProviderAdapter adapter,
        GenAiProviderProfile profile,GenAiOperationConfiguration config,string job,CancellationToken ct)
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(5),ct);
            var result=await adapter.PollAsync(profile,config,job,null,ct);
            if (!result.IsComplete) continue;
            if(result.Failed && result.ErrorCode=="provider_execution_error" && result.Outputs.Count==0)
                throw new TerminalProviderFailure(job);
            Assert.False(result.Failed,result.ErrorMessage);
            return result.Outputs;
        }
    }

    private static void SaveFilm(StudioSession run,MediaJobAsset file,byte[] bytes)
    {
        var path=run.PathFor(file.FileName);
        Assert.Equal(1080,file.Width);
        Assert.Equal(1920,file.Height);
        Assert.InRange(file.DurationSeconds!.Value,23.95,24.05);
        if (!File.Exists(path))
        {
            var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllBytes(tmp,bytes);
            run.Save(file.FileName+".json",JsonSerializer.Serialize(file,Web));
            File.Move(tmp,path);
        }
        Assert.Equal(file.Sha256,Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
    }

    private async Task FinishPrivate(StudioSession run,string code,MediaJobAsset asset,byte[] master,Guid upload)
    {
        var result=await Chat($"Finish {code} | Script reviewed. Owner authorized private previews only.",file:upload,uploaded:asset);
        Assert.True(jobs.Count==2,result);
        var hashes=new HashSet<string> { asset.Sha256 };
        foreach (var channel in new[]{"youtube","tiktok"})
        {
            var key=Assert.Single(jobs.Keys,k=>k.EndsWith(":"+channel,StringComparison.Ordinal));
            var request=jobs[key].Request;
            Assert.Equal(upload,request.Input.GetProperty("sourceAssetIds")[0].GetGuid());
            var plan=Recipe(request);
            Assert.True(plan.Local);
            Assert.Equal(4,plan.Captions!.Count);
            run.Save(channel+"-captions.json",JsonSerializer.Serialize(plan.Captions,Web));
            await using var source=new MemoryStream(master,false);
            var output=Assert.Single(await MediaFinisher.ProcessAsync(plan,[new("master.mp4","video/mp4",source)],default));
            var bytes=await Read(output);
            var cut=Asset(channel+".mp4",output,bytes);
            Assert.True(hashes.Add(cut.Sha256));
            var completed=Complete(key,cut);
            await Wake(completed.Id);
            await Wake(completed.Id);
            var notice=Assert.Single(sent.Values,m=>m.Attachments.Any(a=>a.MediaAssetId==cut.Id));
            Assert.Equal(cut.Sha256,Assert.Single(notice.Attachments).Sha256);
            SaveFilm(run,cut,bytes);
        }
        Assert.Equal(2,sent.Values.Count(m=>m.Attachments.Count>0));
        Assert.Empty(documents);
    }
}
