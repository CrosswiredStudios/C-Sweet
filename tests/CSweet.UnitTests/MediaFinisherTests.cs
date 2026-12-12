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
