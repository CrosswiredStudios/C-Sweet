using System.Text.Json;
using System.Text.Json.Nodes;

namespace CSweet.Application.GenAi;

/// <summary>Recognize dedicated operations by graph wiring, never by the display name.</summary>
public static class ReferenceWorkflow
{
    public static bool IsVideo(string? template) => Matches(template, true);
    public static bool IsSwap(string? template) => Matches(template, false);

    public const string ControlNode = "MiniMaxH3FunControlNetApply";

    public static bool HasControl(string? template) => template?.Contains(ControlNode, StringComparison.Ordinal) == true;

    // Follow the selected output back to the guide. Unconnected nodes do not prove support.
    public static bool IsControl(string? template, bool video, string? output)
    {
        if (!HasControl(template) || string.IsNullOrEmpty(output)) return false;
        try
        {
            if (JsonNode.Parse(template!) is not JsonObject graph ||
                graph.Count(n => n.Value?["class_type"]?.ToString() == ControlNode) != 1) return false;
            JsonObject? Inputs(JsonNode? node, string type) =>
                node?["class_type"]?.ToString() == type ? node["inputs"] as JsonObject : null;
            JsonObject? Follow(JsonObject? inputs, string key, string type) =>
                inputs?[key] is JsonArray { Count: 2 } link && link[1]?.GetValue<int>() == 0 &&
                link[0] is JsonValue id ? Inputs(graph[id.GetValue<string>()], type) : null;
            var save = Inputs(graph[output], video ? "SaveVideo" : "SaveImage");
            var frames = video ? Follow(save, "video", "CreateVideo") : Follow(save, "images", "ImageFromBatch");
            var decode = Follow(frames, video ? "images" : "image", "VAEDecode");
            var sampler = Follow(decode, "samples", "SamplerCustomAdvanced");
            var guider = Follow(sampler, "guider", "BasicGuider");
            var patch = Follow(guider, "model", ControlNode);
            var prompt = Follow(guider, "conditioning", "MiniMaxH3ReferenceToVideo");
            return patch != null && Follow(Follow(sampler, "sigmas", "BasicScheduler"), "model", ControlNode) == patch &&
                Follow(patch, "control_video", "LoadImage")?["image"]?.ToString() == "{{source_asset_0}}" &&
                Follow(patch, "model_patch", "ModelPatchLoader")?["name"]?.ToString()
                    .StartsWith("minimax_h3_fun_controlnet_union_", StringComparison.Ordinal) == true &&
                prompt?["prompt"]?.ToString() == "{{prompt}}" &&
                !prompt.Any(n => n.Key.StartsWith("ref_images.", StringComparison.Ordinal)) &&
                (!video || template!.Contains("{{duration}}", StringComparison.Ordinal));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException or FormatException or OverflowException)
        {
            return false;
        }
    }

    private static bool Matches(string? template, bool video)
    {
        var type = video ? "MiniMaxH3ReferenceToVideo" : "MiniMaxH3ImageConditioning";
        if (template == null || HasControl(template) || !template.Contains(type, StringComparison.Ordinal)) return false;
        try
        {
            if (JsonNode.Parse(template) is not JsonObject graph) return false;
            var nodes = graph.Where(x => x.Value?["class_type"]?.ToString() == type).ToArray();
            if (nodes.Length != 1 || nodes[0].Value?["inputs"] is not JsonObject inputs ||
                inputs["prompt"]?.ToString().Contains("{{prompt}}", StringComparison.Ordinal) != true ||
                inputs["vae"] is not JsonArray {Count:2}) return false;
            bool Source(string key, int index) =>
                inputs[key] is JsonArray {Count:2} link && link[1]?.ToString() == "0" &&
                link[0] is JsonValue id && graph[id.GetValue<string>()] is JsonObject loader &&
                loader["class_type"]?.ToString() == "LoadImage" &&
                loader["inputs"]?["image"]?.ToString() == "{{source_asset_" + index + "}}";
            return video
                ? Source("ref_images.ref_image_0", 0) && inputs.Count(x => x.Key.StartsWith("ref_", StringComparison.Ordinal) &&
                    x.Key != "ref_image_size") == 1 && template.Contains("{{duration}}", StringComparison.Ordinal)
                : Source("images.image_1", 0) && Source("images.image_2", 1) &&
                    inputs.Count(x => x.Key.StartsWith("images.", StringComparison.Ordinal)) == 2 &&
                    template.Contains("h3_image_character_swap", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { return false; }
    }
}
