using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;

namespace CSweet.Infrastructure.GenAi;

internal static class ComfyVideoTools
{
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
