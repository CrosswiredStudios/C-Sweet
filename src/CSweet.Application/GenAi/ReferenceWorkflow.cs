using System.Text.Json;
using System.Text.Json.Nodes;

namespace CSweet.Application.GenAi;

/// <summary>Recognize dedicated operations by graph wiring, never by the display name.</summary>
public static class ReferenceWorkflow
{
    public static bool IsVideo(string? template) => Matches(template, true);
    public static bool IsSwap(string? template) => Matches(template, false);

    private static bool Matches(string? template, bool video)
    {
        var type = video ? "MiniMaxH3ReferenceToVideo" : "MiniMaxH3ImageConditioning";
        if (template == null || !template.Contains(type, StringComparison.Ordinal)) return false;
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
