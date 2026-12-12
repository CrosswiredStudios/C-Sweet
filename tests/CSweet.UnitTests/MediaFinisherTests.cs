using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;
using CSweet.Infrastructure.GenAi;
using CSweet.Domain.Setup;
using System.Text.Json;

namespace CSweet.UnitTests;

public class MediaFinisherTests
{
    [Fact]
    public void Rejects_unsafe_or_unbounded_recipes()
    {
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
