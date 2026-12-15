using System.Text.Json.Nodes;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.GenAi;

namespace CSweet.UnitTests;

public class ReferenceWorkflowTests
{
    private static GenAiOperationConfiguration Template(string name)
    {
        var folder=new DirectoryInfo(AppContext.BaseDirectory);
        while (folder!=null && !Directory.Exists(Path.Combine(folder.FullName,"samples","comfyui"))) folder=folder.Parent;
        var path=Path.Combine(folder!.FullName,"samples","comfyui","minimax-h3",name+".json");
        return new() { OutputSelector="9", TemplateJson=File.ReadAllText(path) };
    }

    private static MediaProduction Video() => new MediaProduction([new(1024,576,Seconds:5)],LocalOnly:true){ReferenceVideo=true};
    private static MediaProduction Swap() => new([new()],LocalOnly:true,ImageTool:"character-swap");

    [Theory]
    [InlineData("reference-to-video",true,false)]
    [InlineData("character-swap",false,true)]
    [InlineData("image-to-video",false,false)]
    [InlineData("image-to-image",false,false)]
    public void Catalog_discovers_only_the_matching_operation(string name,bool video,bool swap)
    {
        var template=Template(name).TemplateJson!;
        Assert.Equal(video,ReferenceWorkflow.IsVideo(template));
        Assert.Equal(swap,ReferenceWorkflow.IsSwap(template));
        var broken=template.Replace("{{source_asset_0}}","wrong.png");
        Assert.False(ReferenceWorkflow.IsVideo(broken));
        Assert.False(ReferenceWorkflow.IsSwap(broken));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void Reference_conditioning_binds_every_still_in_numeric_order(int count)
    {
        var op=Template("reference-to-video");
        var request=new GenAiMediaRequest("Walk under the arches.",Seed:42,Width:1010,Height:570,DurationSeconds:5,Production:Video());
        var files=Enumerable.Range(1,count).Select(i=>$"photo ({i}).png").ToArray();
        var graph=JsonNode.Parse(ComfyUiGenAiProviderAdapter.RenderWorkflow(op,request,files))!;
        var inputs=graph["4"]!["inputs"]!.AsObject();
        Assert.False(inputs.ContainsKey("first_frame"));
        Assert.Equal("1024",inputs["width"]!.GetValue<string>());
        Assert.Equal("576",inputs["height"]!.GetValue<string>());
        Assert.Equal("42",graph["10"]!["inputs"]!["noise_seed"]!.GetValue<string>());
        Assert.Equal("5",graph["15"]!["inputs"]!["value"]!.GetValue<string>());
        Assert.Equal(count,inputs.Count(x=>x.Key.StartsWith("ref_images.")));
        for(int i=0;i<count;i++)
        {
            var id=inputs[$"ref_images.ref_image_{i}"]![0]!.GetValue<string>();
            Assert.Equal(files[i],graph[id]!["inputs"]!["image"]!.GetValue<string>());
            Assert.Contains($"<Picture {i+1}>",inputs["prompt"]!.GetValue<string>());
        }
    }

    [Fact]
    public void Replacement_uses_scene_then_identity_and_finishes_one_result()
    {
        var op=Template("character-swap");
        var request=new GenAiMediaRequest("Keep the room.",Production:Swap());
        var graph=JsonNode.Parse(ComfyUiGenAiProviderAdapter.RenderWorkflow(op,request,["scene.png","identity.png"]))!;
        Assert.Equal("scene.png",graph["5"]!["inputs"]!["image"]!.GetValue<string>());
        Assert.Equal("identity.png",graph["10"]!["inputs"]!["image"]!.GetValue<string>());
        Assert.Equal("11",graph["7"]!["inputs"]!["model"]![0]!.GetValue<string>());
        MediaFinisher.Validate(Swap(),2);
        MediaFinisher.ValidateResults(Swap(),1);
        Assert.Throws<GenAiProviderException>(()=>MediaFinisher.ValidateResults(Swap(),2));
    }

    [Fact]
    public void Dedicated_graphs_reject_incompatible_controls_and_counts()
    {
        foreach(var plan in new[]{Video() with {FirstLast=true},Video() with {GenerateAudio=true},
            Video() with {LocalOnly=false},Video() with {Variants=2},Video() with {ImageTool="reference"}})
            Assert.Throws<ArgumentException>(()=>MediaFinisher.Validate(plan,2));
        foreach(int count in new[]{0,5}) Assert.Throws<ArgumentException>(()=>MediaFinisher.Validate(Video(),count));
        foreach(int count in new[]{1,3}) Assert.Throws<ArgumentException>(()=>MediaFinisher.Validate(Swap(),count));
        var clip=new GenAiMediaRequest("Watch",Production:Video());
        Assert.Throws<GenAiProviderException>(()=>ComfyUiGenAiProviderAdapter.RenderWorkflow(Template("image-to-video"),clip,["a.png"]));
        Assert.Throws<GenAiProviderException>(()=>ComfyUiGenAiProviderAdapter.RenderWorkflow(Template("reference-to-video"),new("Animate"),["a.png"]));
        Assert.Throws<GenAiProviderException>(()=>ComfyUiGenAiProviderAdapter.RenderWorkflow(Template("image-to-image"),new("Swap",Production:Swap()),["a","b"]));
    }
}
