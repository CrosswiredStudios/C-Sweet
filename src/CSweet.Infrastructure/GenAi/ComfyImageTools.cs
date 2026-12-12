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
        var creative = tool is "inpaint" or "outpaint" or "replace-background" or "reference";
        if (tool switch {
            "inpaint" => uploads.Count != 2,
            "reference" => uploads.Count is < 1 or > 4,
            "cutout" => uploads.Count > 1,
            "outpaint" or "replace-background" or "upscale2x" or "upscale4x" => uploads.Count != 1,
            _ => true })
            throw new GenAiProviderException("invalid_source", "Use a single image for an edit.");

        // For source-only operations keep the owner's output node but never re-synthesize the subject.
        // For new artwork keep the entire generation graph and process its final pixels.
        if (!creative && uploads.Count == 1)
            graph = new JsonObject { [output] = graph[output]!.DeepClone() };

        JsonArray Add(string type, object inputs)
        {
            var id = "csweet_" + type;
            while (graph.ContainsKey(id)) id += "_";
            graph.Add(id, JsonSerializer.SerializeToNode(new { class_type = type, inputs }));
            return new JsonArray(id, 0);
        }

        if (creative)
        {
            var conditioning = graph.Select(n=>n.Value).Where(n=>n?["class_type"]?.GetValue<string>()=="MiniMaxH3ImageConditioning").ToArray();
            if (conditioning.Length != 1 || conditioning[0]?["inputs"] is not JsonObject inputs ||
                inputs["images.image_1"] is not JsonArray source)
                throw new GenAiProviderException("invalid_workflow","Choose an H3 Image editing workflow with one source input.");
            if (tool == "reference")
            {
                var labels = new List<string>();
                for (int i=1;i<uploads.Count;i++)
                {
                    var key = $"images.image_{i+1}";
                    if (inputs.ContainsKey(key)) throw new GenAiProviderException("invalid_workflow","Use a single-source image template.");
                    inputs[key] = Add("LoadImage",new { image=uploads[i] });
                    labels.Add($"<Picture {i+1}>");
                }
                if (labels.Count>0) inputs["prompt"] = inputs["prompt"]!.GetValue<string>() + " References in order: " + string.Join(" ",labels);
                return graph.ToJsonString();
            }
            JsonArray area, destination=source;
            if (tool=="outpaint")
            {
                destination=Add("ImagePadForOutpaint",new { image=source,left=128,right=128,top=0,bottom=0,feathering=0 });
                area=new JsonArray(destination[0]!.GetValue<string>(),1);
                inputs["images.image_1"]=destination.DeepClone();
            }
            else if (tool=="inpaint")
            {
                var painted=Add("LoadImageMask",new { image=uploads[1],channel="red" });
                // Feather inward only. Multiplication leaves every unpainted pixel unchanged.
                var soft=Add("ImageBlur",new { image=painted,blur_radius=12,sigma=6.0 });
                var inner=Add("MaskComposite",new { destination=soft,source=soft,x=0,y=0,operation="multiply" });
                area=Add("MaskComposite",new { destination=painted,source=inner,x=0,y=0,operation="multiply" });
            }
            else
            {
                var model=Add("LoadBackgroundRemovalModel",new { bg_removal_name="birefnet.safetensors" });
                var foreground=Add("RemoveBackground",new { bg_removal_model=model,image=source,resolution=1024 });
                area=Add("InvertMask",new { mask=foreground });
            }
            // Keep all unselected pixels from the original at native dimensions.
            var composite=Add("ImageCompositeMasked",new { destination,source=pixels,mask=area,x=0,y=0,resize_source=true });
            save["images"]=tool=="inpaint" ? Add("JoinImageWithAlpha",new { image=composite,
                alpha=new JsonArray(source[0]!.GetValue<string>(),1) }) : composite;
            return graph.ToJsonString();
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
