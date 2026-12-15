using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;

namespace CSweet.Infrastructure.GenAi;

internal static class ComfyVideoTools
{
    // Each new H3 clip starts from the preceding decoded frame, never an unrelated variation.
    internal static void Chain(JsonObject graph, string output, int count, int seconds)
    {
        static GenAiProviderException Invalid() => new("invalid_workflow",
            "Continuous shots require one H3 text-to-video node and a SaveVideo output with a fixed frame rate.");
        var roots = graph.Where(x => x.Value?["class_type"]?.GetValue<string>() == "MiniMaxH3ImageToVideo").ToArray();
        if (roots.Length != count || count is < 2 or > 12) throw Invalid();
        var root = roots.SingleOrDefault(x => !x.Key.StartsWith("variant",StringComparison.Ordinal)).Key;
        if (root == null || graph[root]?["inputs"] is not JsonObject initial || initial.ContainsKey("first_frame")) throw Invalid();
        for (var i = 1; i < count; i++)
        {
            var previous = i == 1 ? "" : $"variant{i-1}_";
            if (graph[previous+output]?["inputs"]?["video"] is not JsonArray {Count:2} video ||
                graph[video[0]!.GetValue<string>()]?["inputs"] is not JsonObject create ||
                create["images"] is not JsonArray {Count:2} frames ||
                create["fps"] is not JsonValue rate || !rate.TryGetValue<double>(out var fps) || fps is < 1 or > 60 ||
                graph[$"variant{i}_{root}"]?["inputs"] is not JsonObject target) throw Invalid();
            var id = $"csweet_tail_{i}";
            if (graph.ContainsKey(id)) throw Invalid();
            graph[id] = new JsonObject
            {
                ["class_type"]="ImageFromBatch",
                ["inputs"]=new JsonObject { ["image"]=frames.DeepClone(), ["batch_index"]=(int)Math.Round(seconds*fps)-1, ["length"]=1 }
            };
            target["first_frame"]=new JsonArray(id,0);
        }
    }

    internal static string Render(string workflow,string output,IReadOnlyList<string> uploads,MediaProduction plan)
    {
        var graph=JsonNode.Parse(workflow)!.AsObject();
        GenAiProviderException Invalid() => new("invalid_workflow","Use the standard H3 video workflow with SaveVideo and CreateVideo.");
        JsonObject Inputs(JsonNode? node,string type) =>
            node?["class_type"]?.GetValue<string>()==type && node["inputs"] is JsonObject inputs ? inputs : throw Invalid();
        JsonObject Linked(JsonNode? link,string type) =>
            link is JsonArray {Count:2} ? Inputs(graph[link[0]!.GetValue<string>()],type) : throw Invalid();
        JsonArray Add(string type,object inputs)
        {
            var id="csweet_"+type;
            if (graph.ContainsKey(id)) throw Invalid();
            graph.Add(id,JsonSerializer.SerializeToNode(new { class_type=type,inputs }));
            return new JsonArray(id,0);
        }
        var create=Linked(Inputs(graph[output],"SaveVideo")["video"],"CreateVideo");
        if (plan.ReferenceVideo)
        {
            var nodes = graph.Where(p => p.Value?["class_type"]?.GetValue<string>()=="MiniMaxH3ReferenceToVideo").ToArray();
            if (nodes.Length!=1 || uploads.Count is <1 or >4 || plan.FirstLast || plan.GenerateAudio) throw Invalid();
            var inputs = Inputs(nodes[0].Value, "MiniMaxH3ReferenceToVideo");
            if (Linked(inputs["ref_images.ref_image_0"],"LoadImage")["image"]?.GetValue<string>()!=uploads[0]) throw Invalid();
            for (int i=1;i<uploads.Count;i++)
            {
                var id = $"csweet_reference_{i}";
                if (graph.ContainsKey(id)) throw Invalid();
                graph.Add(id,JsonSerializer.SerializeToNode(new { class_type="LoadImage", inputs=new { image=uploads[i] } }));
                inputs.Add($"ref_images.ref_image_{i}",new JsonArray(id,0));
            }
            var labels = string.Join(" ",Enumerable.Range(1,uploads.Count).Select(i=>$"<Picture {i}>"));
            inputs["prompt"] = $"Use {labels} as visual references. " + inputs["prompt"]!.GetValue<string>();
        }
        if (plan.FirstLast)
        {
            var nodes=graph.Where(p=>p.Value?["class_type"]?.GetValue<string>()=="MiniMaxH3ImageToVideo").ToArray();
            if (nodes.Length!=1 || uploads.Count!=2) throw Invalid();
            var inputs=Inputs(nodes[0].Value,"MiniMaxH3ImageToVideo");
            if (Linked(inputs["first_frame"],"LoadImage")["image"]?.GetValue<string>()!=uploads[0] ||
                inputs.ContainsKey("last_frame")) throw Invalid();
            inputs["last_frame"]=Add("LoadImage",new { image=uploads[1] });
        }
        if (plan.GenerateAudio && !create.ContainsKey("audio"))
        {
            var decode=Linked(create["images"],"VAEDecode");
            if (decode["samples"] is not JsonArray {Count:2} samples) throw Invalid();
            var vae=Add("VAELoader",new { vae_name="minimax_h3_audio_vae_fp32.safetensors" });
            create["audio"]=Add("VAEDecodeAudio",new { samples,vae });
        }
        return graph.ToJsonString();
    }
}
