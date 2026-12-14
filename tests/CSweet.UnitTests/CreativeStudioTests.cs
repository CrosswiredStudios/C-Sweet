using System.Text.Json;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.GenAi;

namespace CSweet.UnitTests;

public class CreativeStudioTests
{
    private static GenAiOperationConfiguration Edit() => new() { OutputSelector="9", TemplateJson="""
        {"5":{"class_type":"LoadImage","inputs":{"image":"{{source_asset_0}}"}},
         "4":{"class_type":"MiniMaxH3ImageConditioning","inputs":{"images.image_1":["5",0],"prompt":"<Picture 1> {{prompt}}"}},
         "9":{"class_type":"SaveImage","inputs":{"images":["8",0]}}}
        """ };

    [Theory]
    [InlineData("inpaint","LoadImageMask")]
    [InlineData("replace-background","InvertMask")]
    [InlineData("outpaint","ImagePadForOutpaint")]
    public void Masked_edits_composite_over_original_pixels(string tool,string mask)
    {
        var request = new GenAiMediaRequest("edit",Production:new([new()],LocalOnly:true,ImageTool:tool));
        using var doc=JsonDocument.Parse(ComfyUiGenAiProviderAdapter.RenderWorkflow(Edit(),request,
            tool=="inpaint"?["source.png","mask (2).png"]:["source.png"]));
        var graph=doc.RootElement;
        var composite=graph.GetProperty("csweet_ImageCompositeMasked").GetProperty("inputs");
        Assert.Equal(tool=="inpaint"?"csweet_MaskComposite_":"csweet_"+mask,composite.GetProperty("mask")[0].GetString());
        if (tool=="inpaint") Assert.Equal("csweet_LoadImageMask",
            graph.GetProperty("csweet_MaskComposite_").GetProperty("inputs").GetProperty("destination")[0].GetString());
        Assert.Equal("8",composite.GetProperty("source")[0].GetString());
        Assert.Equal(tool=="outpaint"?"csweet_ImagePadForOutpaint":"5",composite.GetProperty("destination")[0].GetString());
        if(tool=="inpaint") Assert.Equal("mask (2).png",graph.GetProperty("csweet_LoadImageMask").GetProperty("inputs").GetProperty("image").GetString());
    }

    [Fact]
    public void Multiple_images_use_the_supplied_order_and_unique_nodes()
    {
        var request = new GenAiMediaRequest("combine",Production:new([new()],LocalOnly:true,ImageTool:"reference"));
        using var doc=JsonDocument.Parse(ComfyUiGenAiProviderAdapter.RenderWorkflow(Edit(),request,["face.png","pose.png","style.png"]));
        var graph=doc.RootElement;
        var inputs=graph.GetProperty("4").GetProperty("inputs");
        var images=Enumerable.Range(1,3).Select(i=>graph.GetProperty(inputs.GetProperty("images.image_"+i)[0].GetString()!)
            .GetProperty("inputs").GetProperty("image").GetString()).ToArray();
        Assert.Equal(new[]{"face.png","pose.png","style.png"},images);
        Assert.Contains("<Picture 3>",inputs.GetProperty("prompt").GetString());
        Assert.Throws<GenAiProviderException>(()=>ComfyUiGenAiProviderAdapter.RenderWorkflow(Edit(),request,["1","2","3","4","5"]));
    }

    [Fact]
    public void Local_generation_waits_while_run_is_polling_or_claimed_across_companies()
    {
        var now=DateTimeOffset.UtcNow;
        var local=new GenAiOperationConfiguration{ProviderProfile=new(){ProviderType=GenAiProviderType.ComfyUiLocal}};
        var running=new GenAiJob{OrganizationId=Guid.NewGuid(),OperationConfiguration=local,Status=GenAiJobStatus.Running,LeaseExpiresAt=now.AddSeconds(2)};
        var waiting=new GenAiJob{OrganizationId=Guid.NewGuid(),OperationConfiguration=local,Status=GenAiJobStatus.Queued};
        var other=new GenAiJob{OperationConfiguration=new(){ProviderProfile=new(){ProviderType=GenAiProviderType.OpenAi}},Status=GenAiJobStatus.Queued};
        var jobs=new[]{running,waiting,other}.AsQueryable();
        Assert.Same(other,Assert.Single(GenAiJobWorker.Runnable(jobs,now)));
        Assert.Contains(running,GenAiJobWorker.Runnable(jobs,now.AddSeconds(3)));
        Assert.DoesNotContain(waiting,GenAiJobWorker.Runnable(jobs,now.AddSeconds(3)));
        running.Status=GenAiJobStatus.Queued;
        running.LeaseOwner="worker";
        Assert.DoesNotContain(waiting,GenAiJobWorker.Runnable(jobs,now));
        running.Status=GenAiJobStatus.Canceled;
        Assert.Contains(waiting,GenAiJobWorker.Runnable(jobs,now));
    }

    [Fact]
    public void Continuous_shots_depend_on_previous_frames_and_stay_inside_owner_limits()
    {
        var op = Edit();
        op.TemplateJson = """
            {"4":{"class_type":"MiniMaxH3ImageToVideo","inputs":{"prompt":"{{prompt}}"}},
             "8":{"class_type":"VAEDecode","inputs":{"samples":["4",1]}},
             "14":{"class_type":"CreateVideo","inputs":{"images":["8",0],"fps":24}},
             "9":{"class_type":"SaveVideo","inputs":{"video":["14",0]}}}
            """;
        var plan = new MediaProduction([new(Seconds:120)],LocalOnly:true,
            Shots:Enumerable.Repeat("lighthouse",12).ToArray(),ShotSeconds:10) { ContinuousShots=true };
        MediaFinisher.Validate(plan,0);
        var request = new GenAiMediaRequest("sequence",Seed:12,Production:plan);
        Assert.Throws<InvalidOperationException>(()=>new MediaResourcePolicy().Estimate(request,null));
        var priced = new MediaResourcePolicy(UsdPerRender:0.02m,SecondsPerRender:50,MaxRenders:12).Estimate(request,null);
        Assert.Equal(600,priced.EstimatedSeconds);
        Assert.Equal(.24m,priced.EstimatedCostUsd);
        using var doc=JsonDocument.Parse(ComfyUiGenAiProviderAdapter.RenderWorkflow(op,request,[]));
        var graph=doc.RootElement;
        for (var i=1;i<12;i++)
        {
            var link=graph.GetProperty($"variant{i}_4").GetProperty("inputs").GetProperty("first_frame");
            Assert.Equal($"csweet_tail_{i}",link[0].GetString());
            var inputs=graph.GetProperty(link[0].GetString()!).GetProperty("inputs");
            Assert.Equal(i==1 ? "8" : $"variant{i-1}_8",inputs.GetProperty("image")[0].GetString());
            Assert.Equal(239,inputs.GetProperty("batch_index").GetInt32());
        }
        Assert.Throws<ArgumentException>(()=>MediaFinisher.Validate(plan with { Shots=null },0));
        Assert.Throws<GenAiProviderException>(()=>ComfyUiGenAiProviderAdapter.RenderWorkflow(Edit(),request,[]));
    }

    [Fact]
    public void Shot_branches_have_their_own_prompt_and_seed()
    {
        var op=Edit();
        op.TemplateJson="""{"1":{"inputs":{"prompt":"{{prompt}}","seed":"{{seed}}"}},"9":{"inputs":{"video":["1",0]}}}""";
        var shots=new[]{"establishing","close up","reveal","tracking","pan","credits"};
        var plan=new MediaProduction([new(Seconds:30)],LocalOnly:true,Shots:shots);
        MediaFinisher.Validate(plan,0);
        var request=new GenAiMediaRequest("sequence",Seed:82,Production:plan);
        using var doc=JsonDocument.Parse(ComfyUiGenAiProviderAdapter.RenderWorkflow(op,request,[]));
        Assert.Equal(12,doc.RootElement.EnumerateObject().Count());
        var last=doc.RootElement.GetProperty("variant5_1").GetProperty("inputs");
        Assert.Equal("credits",last.GetProperty("prompt").GetString());
        Assert.Equal("87",last.GetProperty("seed").GetString());
        Assert.Throws<ArgumentException>(()=>MediaFinisher.Validate(plan with { LocalOnly=false },0));
        Assert.Throws<ArgumentException>(()=>MediaFinisher.Validate(plan with { Captions=[new(0,3,"one"),new(2,6,"two")] },0));
        Assert.Throws<ArgumentException>(()=>MediaFinisher.Validate(plan with { Shots=["only one"] },0));
    }

    [Fact]
    public void Motion_uses_the_last_upload_and_audio_from_the_same_latent()
    {
        const string workflow="""
        {"5":{"class_type":"LoadImage","inputs":{"image":"a.png"}},
         "4":{"class_type":"MiniMaxH3ImageToVideo","inputs":{"first_frame":["5",0]}},
         "8":{"class_type":"VAEDecode","inputs":{"samples":["7",0]}},
         "14":{"class_type":"CreateVideo","inputs":{"images":["8",0]}},
         "9":{"class_type":"SaveVideo","inputs":{"video":["14",0]}}}
        """;
        var plan=new MediaProduction([new()],LocalOnly:true,FirstLast:true,GenerateAudio:true);
        using var doc=JsonDocument.Parse(ComfyVideoTools.Render(workflow,"9",["a.png","b.png"],plan));
        var graph=doc.RootElement;
        Assert.Equal("b.png",graph.GetProperty("csweet_LoadImage").GetProperty("inputs").GetProperty("image").GetString());
        Assert.Equal("7",graph.GetProperty("csweet_VAEDecodeAudio").GetProperty("inputs").GetProperty("samples")[0].GetString());
        Assert.Throws<GenAiProviderException>(()=>ComfyVideoTools.Render(workflow,"9",["b.png","a.png"],plan));
    }

    [Fact]
    public void Keyframe_canvas_rounds_up_to_paired_patches_but_export_remains_exact()
    {
        var op=Edit();
        op.TemplateJson="""{"4":{"class_type":"MiniMaxH3ImageToVideo","inputs":{"height":"{{height}}"}}}""";
        var request=new GenAiMediaRequest("sea",Width:768,Height:432,Production:new([new(768,432)]));
        using var graph=JsonDocument.Parse(ComfyUiGenAiProviderAdapter.RenderWorkflow(op,request,[]));
        Assert.Equal("448",graph.RootElement.GetProperty("4").GetProperty("inputs").GetProperty("height").GetString());
        Assert.Equal(432,request.Production!.Exports[0].Height);
    }

    [Fact]
    public void Owner_estimates_replace_caller_claims_and_enforce_caps()
    {
        var op=Edit();
        op.DefaultsJson="""{"mediaPolicy":{"usdPerRender":0.4,"maxJobUsd":1,"secondsPerRender":40,"projectMaxRenders":1,"minimumFreeVramGiB":4}}""";
        var policy=MediaResourcePolicy.Read(op);
        var req=new GenAiMediaRequest("test",Production:new([new()],Variants:2),EstimatedCostUsd:0);
        var estimate=policy.Estimate(req,null);
        Assert.Equal(0.8m,estimate.EstimatedCostUsd);
        Assert.Equal(80,estimate.EstimatedSeconds);
        Assert.Throws<InvalidOperationException>(()=>policy.Estimate(req,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>policy.Estimate(req with { Production=new([new()],Variants:3) },null));
        using var stats=JsonDocument.Parse("""{"devices":[{"type":"cuda","vram_free":4294967295}],"queue_running":[],"queue_pending":[1]}""");
        Assert.False(policy.Fits(stats.RootElement));
        Assert.False(MediaResourcePolicy.Idle(stats.RootElement));
        op.DefaultsJson="""{"mediaPolicy":{"maxJobUsd":3}}""";
        Assert.Throws<InvalidOperationException>(()=>MediaResourcePolicy.Read(op));
    }

    [Fact]
    public void Workflow_fingerprint_changes_when_the_owner_edits_the_template()
    {
        var first=Edit();
        var hash=GenAiJobService.WorkflowDigest(first);
        Assert.Equal(hash,GenAiJobService.WorkflowDigest(Edit()));
        first.OutputSelector="10";
        Assert.NotEqual(hash,GenAiJobService.WorkflowDigest(first));
    }
}
