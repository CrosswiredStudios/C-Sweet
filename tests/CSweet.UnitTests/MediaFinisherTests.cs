using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;
using CSweet.Infrastructure.GenAi;
using CSweet.Domain.Setup;
using System.Text.Json;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace CSweet.UnitTests;

public class MediaFinisherTests
{
    [Fact]
    public void Caption_inset_requires_a_sized_captioned_export_and_stays_in_the_lower_half()
    {
        var sized = new MediaExport(320, 640, Seconds: 6);
        MediaProduction Recipe(MediaExport export) => new([export], Local:true, Captions:[new(0, 3, "Test")]);
        MediaFinisher.Validate(Recipe(sized), 1);
        MediaFinisher.Validate(Recipe(sized with { CaptionBottomInset = 320 }), 1);
        foreach (var invalid in new[] { sized with { CaptionBottomInset = -1 }, sized with { CaptionBottomInset = 321 },
            new MediaExport { CaptionBottomInset = 1 } })
            Assert.Throws<ArgumentException>(() => MediaFinisher.Validate(Recipe(invalid), 1));
        Assert.Throws<ArgumentException>(() => MediaFinisher.Validate(
            new([sized with { CaptionBottomInset = 120 }], Local:true), 1));
    }

    [Fact]
    public void Rejects_unsafe_or_unbounded_recipes()
    {
        Assert.Throws<ArgumentException>(() => MediaFinisher.Validate(new([new()], Combine:"extend"), 0));
        Assert.Throws<ArgumentException>(() => MediaFinisher.Validate(new([new(Reverse:true)], Combine:"extend"), 1));
        Assert.Throws<ArgumentException>(() => MediaFinisher.Validate(new([new()], DelayMinutes:1441), 0));
        foreach (var e in new MediaExport[] { new(8192,8192), new(1), new(Format:"../../file"),
            new(Color:"blue,split"), new(Speed:0), new(Fps:500), new(Font:"file=/etc"), new(CropX:-1) })
            Assert.Throws<ArgumentException>(() => MediaFinisher.Validate(new([e]), 0));
        Assert.Throws<ArgumentException>(() => MediaFinisher.Validate(new([new()], Local:true), 0));
        Assert.Throws<ArgumentException>(() => MediaFinisher.Validate(new([new(),new()], Variants:3), 0));
    }

    [Fact]
    public void Subject_follow_rejects_untrusted_or_conflicting_motion_settings()
    {
        var points = Enumerable.Repeat(new SubjectPoint(.5,.5),6).ToArray();
        var valid = new MediaExport(96,96,SubjectPath:points);
        MediaFinisher.Validate(new([valid],Local:true),1);
        foreach (var invalid in new[] { valid with { SubjectPath = points[..5] },
            valid with { SubjectPath = [..points[..5],new(double.NaN,0)] },
            valid with { SubjectPath = [..points[..5],new(1.1,0)] },
            valid with { Fit="contain" }, valid with { Rotate=90 }, valid with { Loop=true,Seconds=3 } })
            Assert.Throws<ArgumentException>(()=>MediaFinisher.Validate(new([invalid],Local:true),1));
        Assert.Throws<ArgumentException>(()=>MediaFinisher.Validate(new([valid]),1));
    }

    [FixtureTheory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Subject_follow_keeps_a_moving_target_centered_even_after_trim(int start)
    {
        var folder = Directory.CreateTempSubdirectory("follow-video-");
        try
        {
            async Task Ffmpeg(params string[] args)
            {
                var info = new System.Diagnostics.ProcessStartInfo("ffmpeg")
                    { UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=folder.FullName };
                foreach (var value in new[] { "-nostdin","-v","error" }.Concat(args)) info.ArgumentList.Add(value);
                using var process = System.Diagnostics.Process.Start(info)!;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await process.WaitForExitAsync(timeout.Token);
                Assert.Equal(0,process.ExitCode);
            }

            // The 16px target travels 40 pixels per second on a 400px canvas.
            await Ffmpeg("-f","lavfi","-i","color=black:s=400x120:r=24:d=6",
                "-f","lavfi","-i","color=white:s=16x16:r=24:d=6",
                "-filter_complex","[0][1]overlay=x=72+40*t:y=52","-c:v","libx264","target.mp4");
            var points = Enumerable.Range(0,6).Select(i=>new SubjectPoint(.25+.1*i,.5)).ToArray();
            await using var clip = File.OpenRead(Path.Combine(folder.FullName,"target.mp4"));
            var result = Assert.Single(await MediaFinisher.ProcessAsync(
                new([new(120,120,Start:start,SubjectPath:points)],Local:true),
                [new("target.mp4","video/mp4",clip)],default));
            await using var content = result.Content;
            await using (var file = File.Create(Path.Combine(folder.FullName,"follow.mp4")))
                await content.CopyToAsync(file);
            await Ffmpeg("-i","follow.mp4","-f","rawvideo","-pix_fmt","gray","frames.raw");
            var pixels=await File.ReadAllBytesAsync(Path.Combine(folder.FullName,"frames.raw"));
            Assert.Equal((6-start)*24*120*120,pixels.Length);
            for (int f=12;f<(6-start)*24-12;f+=6)
            {
                var row=(f*120+60)*120;
                var white=Enumerable.Range(0,120).Where(i=>pixels[row+i]>200).ToArray();
                Assert.InRange(white.Length,14,18);
                Assert.InRange(white.Average(),56,62);
            }
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("cutout",false,"RemoveBackground")]
    [InlineData("cutout",true,"RemoveBackground")]
    [InlineData("upscale2x",true,"ImageUpscaleWithModel")]
    [InlineData("upscale4x",true,"ImageUpscaleWithModel")]
    public void Image_tools_bind_uploaded_names_and_preserve_the_selected_output(string tool,bool edit,string expected)
    {
        var operation = new GenAiOperationConfiguration { OutputSelector="9", TemplateJson = """
            {"1":{"class_type":"Sampler","inputs":{"seed":"{{seed}}"}},"9":{"class_type":"SaveImage","inputs":{"images":["1",0],"filename_prefix":"art"}}}
            """ };
        var request = new GenAiMediaRequest("test",Seed:37,
            Production:new([new()],Variants:edit ? 1 : 2,LocalOnly:true,ImageTool:tool));
        const string upload = "source (2).png";
        using var json = JsonDocument.Parse(ComfyUiGenAiProviderAdapter.RenderWorkflow(operation,request,edit ? [upload] : []));
        var graph = json.RootElement;
        JsonElement Inputs(string node) => graph.GetProperty(node).GetProperty("inputs");
        Assert.Equal("art",Inputs("9").GetProperty("filename_prefix").GetString());
        Assert.Equal("csweet_JoinImageWithAlpha",Inputs("9").GetProperty("images")[0].GetString());
        Assert.Equal(!edit,graph.TryGetProperty("1",out _));
        Assert.Equal(tool=="upscale2x",graph.TryGetProperty("csweet_ImageScaleBy",out _));
        Assert.Equal(edit ? "csweet_LoadImage" : "1",Inputs("csweet_"+expected).GetProperty("image")[0].GetString());
        if (edit) Assert.Equal(upload,Inputs("csweet_LoadImage").GetProperty("image").GetString());
        else Assert.Equal("variant1_csweet_JoinImageWithAlpha",Inputs("variant1_9").GetProperty("images")[0].GetString());
        var alpha = Inputs("csweet_JoinImageWithAlpha").GetProperty("alpha");
        Assert.Equal(tool=="cutout" ? "csweet_InvertMask" : "csweet_LoadImage",alpha[0].GetString());
        Assert.Equal(tool=="cutout" ? 0 : 1,alpha[1].GetInt32());
    }

    [FixtureTheory]
    [InlineData("text-to-image.png")]
    public async Task Opaque_input_cannot_pass_cutout_validation_by_adding_padding(string source)
    {
        var path = Path.Combine(Environment.GetEnvironmentVariable("CSWEET_EXPORT_FIXTURES")!,source);
        await using var data = File.OpenRead(path);
        var error = await Assert.ThrowsAsync<GenAiProviderException>(() => MediaFinisher.ProcessAsync(
            new([new(640,640,Fit:"contain")],LocalOnly:true,ImageTool:"cutout"),[new(source,"image/png",data)],default));
        Assert.Contains("foreground",error.Message);
    }

    [Fact]
    public void Variants_use_one_workflow_and_unique_reproducible_branches()
    {
        var operation = new GenAiOperationConfiguration { TemplateJson = """
            {"1":{"inputs":{"seed":"{{seed}}"}},"9":{"inputs":{"image":["1",0]}}}
            """ };
        var request = new GenAiMediaRequest("test", Seed:23, Production:new([new()],Variants:3));
        using var graph = JsonDocument.Parse(ComfyUiGenAiProviderAdapter.RenderWorkflow(operation,request,[]));
        Assert.Equal(6,graph.RootElement.EnumerateObject().Count());
        Assert.Equal("25",graph.RootElement.GetProperty("variant2_1").GetProperty("inputs").GetProperty("seed").GetString());
        Assert.Equal("variant1_1",graph.RootElement.GetProperty("variant1_9").GetProperty("inputs").GetProperty("image")[0].GetString());
    }

    private sealed class LiveMotionPlanAttribute : FactAttribute
    {
        public LiveMotionPlanAttribute()
        {
            if (Environment.GetEnvironmentVariable("CSWEET_EXPORT_FIXTURES") == null ||
                Environment.GetEnvironmentVariable("KAI_MOTION_PLAN") == null)
                Skip = "Set CSWEET_EXPORT_FIXTURES and KAI_MOTION_PLAN from the live lighthouse framing harness.";
        }
    }

    [LiveMotionPlan]
    public async Task Live_lighthouse_plan_reframes_the_retained_clip()
    {
        var root=Environment.GetEnvironmentVariable("CSWEET_EXPORT_FIXTURES")!;
        var json=await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("KAI_MOTION_PLAN")!);
        var plan=JsonSerializer.Deserialize<MediaProduction>(json,JsonSerializerOptions.Web)!;
        var export=Assert.Single(plan.Exports);
        Assert.True(plan.Local);
        Assert.Equal(6,export.SubjectPath!.Count);
        // In the retained lighthouse sheet the tower is about one quarter from the left.
        Assert.All(export.SubjectPath,p=>Assert.InRange(p.X,.15,.34));
        await using var source=File.OpenRead(Path.Combine(root,"image-to-video.mp4"));
        var output=Assert.Single(await MediaFinisher.ProcessAsync(plan,[new("clip.mp4","video/mp4",source)],default));
        await using var content=output.Content;
        Assert.Equal(540,output.Width);
        Assert.Equal(960,output.Height);
        Assert.InRange(output.DurationSeconds!.Value,5.1,5.25);
        using var video=new MemoryStream();
        await content.CopyToAsync(video);
        var bytes=video.ToArray();
        var samples=await MediaFinisher.ReviewFramesAsync(bytes,"video/mp4",default);
        var folder=Directory.CreateDirectory(Path.Combine(root,"exports"));
        await File.WriteAllBytesAsync(Path.Combine(folder.FullName,"follow.mp4"),bytes);
        await File.WriteAllBytesAsync(Path.Combine(folder.FullName,"follow.review.jpg"),samples);
    }

    [Fact]
    public void ProductPhotoBandsRejectInvalidColorsDimensionsAndMultilineText()
    {
        var band=new MediaTitleBand("Tea: 50% off","Shop today","302347",true);
        var export=new MediaExport(1080,1350,Format:"png") { TitleBand=band };
        void Check(MediaExport e) => MediaFinisher.Validate(new([e],Local:true),1);
        Check(export);
        Assert.Throws<ArgumentException>(()=>Check(export with { TitleBand=band with { Color="black,split" } }));
        Assert.Throws<ArgumentException>(()=>Check(export with { TitleBand=band with { Headline="A\nB" } }));
        Assert.Throws<ArgumentException>(()=>Check(export with { Width=null,Height=null }));
        Assert.Throws<ArgumentException>(()=>Check(export with { Format="mp4" }));
    }

    private sealed class CommercialProofAttribute : FactAttribute
    {
        public CommercialProofAttribute()
        {
            if (Environment.GetEnvironmentVariable("KAI_COMMERCIAL_PROOF")==null)
                Skip="Supply the artist plans, product.png and three H3 motion clips.";
        }
    }

    [CommercialProof]
    public async Task CommercialFinishesRealShotsAndReplacesOnlyTheMiddleClip()
    {
        var root=Environment.GetEnvironmentVariable("KAI_COMMERCIAL_PROOF")!;
        async Task<string> Finish(string planName,string name,params string[] files)
        {
            using var doc=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root,planName+".json")));
            var plan=doc.RootElement.GetProperty("production").Deserialize<MediaProduction>(JsonSerializerOptions.Web)!;
            Assert.True(plan.LocalOnly);
            var sources=files.Select(file=>new GenAiAdapterOutput(file,file.EndsWith(".png")?"image/png":"video/mp4",
                File.OpenRead(Path.Combine(root,file)))).ToList();
            try
            {
                var result=Assert.Single(await MediaFinisher.ProcessAsync(plan,sources,default));
                await using var stream=result.Content;
                Assert.Equal("video/mp4",result.ContentType);
                Assert.Equal(1280,result.Width);
                Assert.Equal(720,result.Height);
                Assert.InRange(Math.Abs(result.DurationSeconds!.Value-(files.Length==1?5:15)),0,.06);
                await GenAiJobWorker.ValidateOutputsAsync([result],default);
                stream.Position=0;
                await using var target=File.Create(Path.Combine(root,name+".mp4"));
                await stream.CopyToAsync(target);
                return name+".mp4";
            }
            finally { foreach(var file in sources) await file.Content.DisposeAsync(); }
        }
        var open=await Finish("subtle","open","subtle-render.mp4");
        var demo=await Finish("balanced","demo","balanced-render.mp4");
        var end=await Finish("still","end","product.png");
        await Finish("cut","first-cut",open,demo,end);
        var replacement=await Finish("dynamic","demo-v2","dynamic-render.mp4");
        await Finish("cut","final-cut",open,replacement,end);
    }

    private sealed class PhotoTheoryAttribute : TheoryAttribute
    {
        public PhotoTheoryAttribute()
        {
            if (Environment.GetEnvironmentVariable("KAI_PHOTO_PROOF")==null)
                Skip="Supply the product photo harness plans, original.png and styled-source.png.";
        }
    }

    [PhotoTheory]
    [InlineData("original","original.png")]
    [InlineData("styled","styled-source.png")]
    public async Task ProductPhotoFinishesFourRealLayoutsFromOneArtistPlan(string mode,string file)
    {
        var root=Environment.GetEnvironmentVariable("KAI_PHOTO_PROOF")!;
        using var doc=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root,mode+".json")));
        var plan=doc.RootElement.GetProperty("production").Deserialize<MediaProduction>(JsonSerializerOptions.Web)!;
        Assert.Equal(mode=="original",plan.Local);
        MediaFinisher.Validate(plan,1);
        await using var source=File.OpenRead(Path.Combine(root,file));
        var outputs=await MediaFinisher.ProcessAsync(plan,[new(file,"image/png",source)],default);
        Assert.Equal(4,outputs.Count);
        await GenAiJobWorker.ValidateOutputsAsync(outputs,default);
        foreach (var result in outputs)
        {
            await using var stream=result.Content;
            Assert.Contains(plan.Exports,e=>e.Width==result.Width && e.Height==result.Height);
            Assert.Equal("image/png",result.ContentType);
            stream.Position=0;
            await using var output=File.Create(Path.Combine(root,$"{mode}-{result.Width}x{result.Height}.png"));
            await stream.CopyToAsync(output);
        }
        Assert.Equal(4,outputs.DistinctBy(o=>(o.Width,o.Height)).Count());
    }

    private sealed class FixtureTheoryAttribute : TheoryAttribute
    {
        public FixtureTheoryAttribute()
        {
            if (Environment.GetEnvironmentVariable("CSWEET_EXPORT_FIXTURES") == null)
                Skip = "Set CSWEET_EXPORT_FIXTURES to a directory of local H3 test bench results.";
        }
    }

    [FixtureTheory]
    [InlineData("text-to-video.mp4")]
    [InlineData("image-to-video.mp4")]
    public async Task Visual_review_samples_six_frames_without_returning_the_video(string file)
    {
        var root = Environment.GetEnvironmentVariable("CSWEET_EXPORT_FIXTURES")!;
        var bytes = await File.ReadAllBytesAsync(Path.Combine(root,file));
        var samples = await MediaFinisher.SampleFramesAsync(bytes,"video/mp4",CancellationToken.None);
        Assert.Equal(6,samples.Count);
        var directory=Directory.CreateDirectory(Path.Combine(root,file+".frames"));
        for (int i=0;i<samples.Count;i++)
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName,$"{i}.jpg"),samples[i]);
        var sheet = await MediaFinisher.ReviewFramesAsync(bytes,"video/mp4",CancellationToken.None);
        Assert.True(sheet.Length < bytes.Length);
        Assert.Equal(0xff,sheet[0]);
        Assert.Equal(0xd8,sheet[1]);
        await File.WriteAllBytesAsync(Path.Combine(root,file+".review.jpg"),sheet);
    }

    [FixtureTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Completion_persists_exact_exports_and_one_notification_on_replay(bool local)
    {
        var root = Environment.GetEnvironmentVariable("CSWEET_EXPORT_FIXTURES")!;
        var source = Path.Combine(root, "text-to-image.png");
        var folder = Directory.CreateTempSubdirectory("finish-job-");
        try
        {
            await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            var store = new FileMediaAssetStore(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string,string?> { ["CSweet:GenAi:MediaRoot"] = folder.FullName }).Build(),
                Options.Create(new MediaAssetStorageOptions()));
            var parent = Guid.NewGuid();
            var request = new GenAiMediaRequest("Exact delivery",Seed:321,SourceAssetIds: local ? [parent] : null,
                Production: new([new(480,320),new(240,160,Format:"webp")],local));
            var job = new GenAiJob { Id=Guid.NewGuid(), ConversationId=Guid.NewGuid(), MessageId=Guid.NewGuid(),
                AgentInstallationId=Guid.NewGuid(), OrganizationId=Guid.NewGuid(), Status=GenAiJobStatus.Running,
                OperationType=local ? GenAiOperationType.ImageEditing : GenAiOperationType.ImageGeneration,
                RequestJson=JsonSerializer.Serialize(request,new JsonSerializerOptions(JsonSerializerDefaults.Web)) };
            db.Add(job);
            await db.SaveChangesAsync();
            for (var pass = 0; pass < 2; pass++)
            {
                db.ChangeTracker.Clear();
                await GenAiJobWorker.CompleteAsync(db, store, await db.GenAiJobs.SingleAsync(),
                    [new("source.png","image/png",File.OpenRead(source))], CancellationToken.None);
            }
            Assert.Equal(GenAiJobStatus.Succeeded,(await db.GenAiJobs.SingleAsync()).Status);
            var results = await db.MediaAssets.OrderBy(x => x.Width).ToListAsync();
            Assert.Equal(new int?[]{240,480}, results.Select(x => x.Width));
            Assert.Equal(2,folder.GetFiles("*",SearchOption.AllDirectories).Length);
            Assert.Single(db.AgentPlatformEventOutbox);
            Assert.All(results,a => {
                Assert.Contains("321",a.ProvenanceJson);
                if (local) Assert.Contains(parent.ToString(),a.ProvenanceJson);
            });
        }
        finally { folder.Delete(true); }
    }

    [FixtureTheory]
    [InlineData("extend")]
    [InlineData("crossfade")]
    public async Task Preserves_audio_when_the_second_clip_is_silent(string mode)
    {
        var root = Environment.GetEnvironmentVariable("CSWEET_EXPORT_FIXTURES")!;
        var folder = Directory.CreateTempSubdirectory("audio-join-");
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("ffmpeg")
                { UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=folder.FullName };
            foreach (var value in new[] {"-v","error","-nostdin","-i",Path.Combine(root,"text-to-video.mp4"),
                "-f","lavfi","-i","sine=frequency=440:duration=5","-c:v","copy","-c:a","aac","sound.mp4"})
                start.ArgumentList.Add(value);
            using var process = System.Diagnostics.Process.Start(start)!;
            await process.WaitForExitAsync();
            Assert.Equal(0,process.ExitCode);
            await using var first = File.OpenRead(Path.Combine(folder.FullName,"sound.mp4"));
            await using var second = File.OpenRead(Path.Combine(root,"image-to-video.mp4"));
            var a = new GenAiAdapterOutput("sound.mp4","video/mp4",first);
            var b = new GenAiAdapterOutput("continuation.mp4","video/mp4",second);
            var result = Assert.Single(mode == "extend"
                ? await MediaFinisher.AppendAsync(new([new(320,180,Seconds:2)],Combine:"extend"),a,b,default)
                : await MediaFinisher.ProcessAsync(new([new(320,180)],true,"crossfade"),[a,b],default));
            await using var stream=result.Content;
            Assert.InRange(result.DurationSeconds!.Value,mode=="extend"?7.1:9.7,mode=="extend"?7.25:9.95);
            Directory.CreateDirectory(Path.Combine(root,"exports"));
            await using var file=File.Create(Path.Combine(root,"exports",mode+"-audio.mp4"));
            await stream.CopyToAsync(file);
        }
        finally { folder.Delete(true); }
    }

    [FixtureTheory]
    [InlineData("stabilize", "video/mp4", 320, 180)]
    [InlineData("crop", "image/png", 800, 800)]
    [InlineData("text", "image/webp", 640, 360)]
    [InlineData("pad", "image/jpeg", 320, 240)]
    [InlineData("trim", "video/mp4", 320, 480)]
    [InlineData("last", "image/png", 320, 180)]
    [InlineData("gif", "image/gif", 160, 90)]
    [InlineData("crossfade", "video/mp4", 320, 180)]
    [InlineData("grid", "image/png", 1024, 512)]
    [InlineData("overlay", "image/png", 512, 512)]
    [InlineData("loop", "video/mp4", 256, 144)]
    [InlineData("reverse", "video/webm", 256, 144)]
    [InlineData("exact", "video/mp4", 512, 288)]
    public async Task Local_export_on_real_H3_files(string mode,string mime,int w,int h)
    {
        var root = Environment.GetEnvironmentVariable("CSWEET_EXPORT_FIXTURES");

        var image = mode is "crop" or "text" or "pad" or "grid" or "overlay";
        GenAiAdapterOutput Input(string name) => new(name,image ? "image/png":"video/mp4",File.OpenRead(Path.Combine(root!,name)));
        List<GenAiAdapterOutput> sources = [Input(image ? "text-to-image.png" : "text-to-video.mp4")];
        if (mode is "grid" or "overlay" or "crossfade") sources.Add(Input(image ? "image-to-image.png" : "image-to-video.mp4"));
        var export = mode switch {
            "stabilize" => new MediaExport(w,h,Stabilize:true),
            "crop" => new MediaExport(w,h,CropX:10,CropY:10,CropWidth:490,CropHeight:460),
            "text" => new(w,h,Format:"webp",Text:"Title '100%': %{metadata:test}",MaxBytes:500000),
            "pad" => new(w,h,"contain","jpg",Rotate:90,Flip:"horizontal"),
            "trim" => new(w,h,Seconds:1,Start:.5,Fps:30,Speed:1.5,Mute:true),
            "last" => new(w,h,Frame:"last"),
            "gif" => new(w,h,Format:"gif",Seconds:1),
            "loop" => new(w,h,Seconds:6,Loop:true),
            "reverse" => new(w,h,Format:"webm",Seconds:1,Reverse:true),
            "exact" => new(w,h,Seconds:5),
            _ => new(w,h)
        };
        try
        {
            var plan = new MediaProduction([export],true,sources.Count==1 ? "single":mode);
            var result = Assert.Single(await MediaFinisher.ProcessAsync(plan,sources,CancellationToken.None));
            await using var stream = result.Content;
            Assert.Equal(w,result.Width);
            Assert.Equal(h,result.Height);
            Assert.Equal(mime,result.ContentType);
            if (export.Seconds is double seconds) Assert.Equal(seconds,result.DurationSeconds!.Value,1);
            await GenAiJobWorker.ValidateOutputsAsync([result],CancellationToken.None);
            stream.Position = 0;
            Directory.CreateDirectory(Path.Combine(root!,"exports"));
            await using var file = File.Create(Path.Combine(root!,"exports",mode+Path.GetExtension(result.FileName)));
            await stream.CopyToAsync(file);
        }
        finally { foreach (var s in sources) await s.Content.DisposeAsync(); }
    }
}
