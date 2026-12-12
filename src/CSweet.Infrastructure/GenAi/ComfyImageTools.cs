using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Application.GenAi;

namespace CSweet.Infrastructure.GenAi;

/// <summary>Compose only built-in nodes. No workflow fragments, filenames or model paths from the agent.</summary>
internal static class ComfyImageTools
{
    internal static string Render(string workflow, string output, IReadOnlyList<string> uploads, string tool)
    {
        var graph = JsonNode.Parse(workflow)!.AsObject();
        if (graph[output]?["class_type"]?.GetValue<string>() != "SaveImage" ||
            graph[output]?["inputs"] is not JsonObject save || save["images"] is not JsonArray { Count: 2 } pixels)
            throw new GenAiProviderException("invalid_workflow", "Choose a ComfyUI workflow with a SaveImage output.");
        if (uploads.Count > 1 || tool is not ("cutout" or "upscale2x" or "upscale4x") ||
            uploads.Count == 0 && tool != "cutout")
            throw new GenAiProviderException("invalid_source", "Use a single image for an edit.");

        // For source-only operations keep the owner's output node but never re-synthesize the subject.
        // For new artwork keep the entire generation graph and process its final pixels.
        if (uploads.Count == 1)
            graph = new JsonObject { [output] = graph[output]!.DeepClone() };

        JsonArray Add(string type, object inputs)
        {
            var id = "csweet_" + type;
            while (graph.ContainsKey(id)) id += "_";
            graph.Add(id, JsonSerializer.SerializeToNode(new { class_type = type, inputs }));
            return new JsonArray(id, 0);
        }

        var image = uploads.Count == 1 ? Add("LoadImage", new { image = uploads[0] }) : pixels;
        JsonArray mask;
        if (tool == "cutout")
        {
            var model = Add("LoadBackgroundRemovalModel", new { bg_removal_name = "birefnet.safetensors" });
            var foreground = Add("RemoveBackground", new { bg_removal_model = model, image, resolution = 1024 });
            // JoinImageWithAlpha expects Comfy's transparency mask (one means invisible).
            mask = Add("InvertMask", new { mask = foreground });
        }
        else
        {
            mask = new JsonArray(image[0]!.GetValue<string>(), 1);
            var model = Add("UpscaleModelLoader", new { model_name = "RealESRGAN_x4plus.safetensors" });
            image = Add("ImageUpscaleWithModel", new { upscale_model = model, image });
            if (tool == "upscale2x")
                image = Add("ImageScaleBy", new { image, upscale_method = "lanczos", scale_by = 0.5 });
        }
        graph[output]!["inputs"]!["images"] = Add("JoinImageWithAlpha", new { image, alpha = mask });
        return graph.ToJsonString();
    }
}
