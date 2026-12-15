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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pose_contact_keeps_skeleton_and_edges_on_the_same_authorized_source(bool video)
    {
        var op = Template(video ? "control-to-video" : "control-to-image");
        op.OperationType = video ? GenAiOperationType.VideoEditing : GenAiOperationType.ImageEditing;
        var guide = new SpatialControl("pose", Strength:1.25) { PreserveEdges = true };
        var plan = new MediaProduction([new()], LocalOnly:true) { Control = guide };
        var input = new GenAiMediaRequest("Market", Width:1024, Height:576, DurationSeconds:video ? 5 : null, Production:plan);
        var graph = JsonNode.Parse(ComfyUiGenAiProviderAdapter.RenderWorkflow(op, input, ["guide.png"]))!;
        Assert.Equal("guide_contacts",graph["17"]!["inputs"]!["control_video"]![0]!.ToString());
        Assert.Equal("ImageBlend",graph["guide_contacts"]!["class_type"]!.ToString());
        var blend = graph["guide_contacts"]!["inputs"]!;
        Assert.Equal("screen",blend["blend_mode"]!.ToString());
        Assert.Equal(.65,blend["blend_factor"]!.GetValue<double>());
        Assert.Equal("guide_skeleton",blend["image1"]![0]!.ToString());
        Assert.Equal("guide_edges",blend["image2"]![0]!.ToString());
        foreach (var id in new[] { "guide_edges", "guide_points", "guide_people" })
            Assert.Equal("5",graph[id]!["inputs"]!["image"]![0]!.ToString());
        Assert.Equal("guide.png",graph["5"]!["inputs"]!["image"]!.ToString());
        Assert.Equal(1.25,graph["17"]!["inputs"]!["strength"]!.GetValue<double>());
        Assert.Throws<ArgumentException>(() => (guide with { Prepared=true }).Validate(plan,1));
        Assert.Throws<ArgumentException>(() => (guide with { Kind="depth" }).Validate(plan,1));
    }

    [Theory]
    [InlineData("pose","SDPoseDrawKeypoints")]
    [InlineData("depth","DA3Render")]
    [InlineData("composition","Canny")]
    public void SpatialControl_wires_one_guide_and_honors_prepared_maps(string kind, string node)
    {
        foreach (bool video in new[] { false, true })
        {
            var op = Template(video ? "control-to-video" : "control-to-image");
            op.OperationType = video ? GenAiOperationType.VideoEditing : GenAiOperationType.ImageEditing;
            Assert.True(ReferenceWorkflow.IsControl(op.TemplateJson, video, "9"));
            Assert.False(ReferenceWorkflow.IsControl(op.TemplateJson, !video, "9"));
            Assert.False(ReferenceWorkflow.IsControl(op.TemplateJson, video, "8"));
            Assert.False(ReferenceWorkflow.IsVideo(op.TemplateJson));
            Assert.False(ReferenceWorkflow.IsSwap(op.TemplateJson));
            var plan = new MediaProduction([new()], LocalOnly:true) { Control = new(kind, Strength:.75) };
            var request = new GenAiMediaRequest("Snow", Width:1010, Height:570, DurationSeconds:video ? 5 : null, Production:plan);
            string Render(GenAiMediaRequest input) => ComfyUiGenAiProviderAdapter.RenderWorkflow(op, input, ["source (1).png"]);
            var graph = JsonNode.Parse(Render(request))!.AsObject();
            var patch = graph["17"]!["inputs"]!;
            if (!video)
            {
                Assert.Equal(39, graph["4"]!["inputs"]!["length"]!.GetValue<int>());
                Assert.Equal(19, graph["19"]!["inputs"]!["batch_index"]!.GetValue<int>());
            }
            if (kind == "pose")
                Assert.Equal(.2, graph["guide_skeleton"]!["inputs"]!["score_threshold"]!.GetValue<double>());
            Assert.Equal(.75, patch["strength"]!.GetValue<double>());
            Assert.Equal("1024",graph["4"]!["inputs"]!["width"]!.ToString());
            Assert.Equal("source (1).png", graph["5"]!["inputs"]!["image"]!.ToString());
            Assert.Equal(node, graph[patch["control_video"]![0]!.ToString()]!["class_type"]!.ToString());
            var raw = JsonNode.Parse(Render(request with { Production = plan with { Control = new(kind, true) } }))!;
            Assert.Equal("5",raw["17"]!["inputs"]!["control_video"]![0]!.ToString());
            Assert.DoesNotContain(node, raw.ToJsonString());
            Assert.Throws<GenAiProviderException>(() => Render(request with { Production = null }));
            var disconnected = JsonNode.Parse(op.TemplateJson!)!;
            disconnected["11"]!["inputs"]!["model"]![0] = "6";
            op.TemplateJson = disconnected.ToJsonString();
            Assert.False(ReferenceWorkflow.IsControl(op.TemplateJson, video, "9"));
            Assert.Throws<GenAiProviderException>(() => Render(request));
        }
    }

    [Fact]
    public void SpatialControl_rejects_unbounded_or_incompatible_requests()
    {
        var plan = new MediaProduction([new()], LocalOnly:true) { Control = new("depth") };
        MediaFinisher.Validate(plan, 1);
        foreach (var invalid in new[] { plan with { LocalOnly=false }, plan with { Local=true }, plan with { Variants=2 },
            plan with { ReferenceVideo=true }, plan with { ImageTool="reference" }, plan with { FirstLast=true },
            plan with { Control=new("unknown") }, plan with { Control=new("pose", Strength:double.NaN) },
            plan with { Control=new("depth", Strength:2.1) }, plan with { Control=new("composition", Strength:0) } })
            Assert.Throws<ArgumentException>(() => MediaFinisher.Validate(invalid, 1));
        Assert.Throws<ArgumentException>(() => MediaFinisher.Validate(plan, 0));
        Assert.Throws<ArgumentException>(() => MediaFinisher.Validate(plan, 2));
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
