using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;

namespace CSweet.Infrastructure.GenAi;

internal static class ComfyControlTools
{
    public static string Render(string workflow, SpatialControl guide)
    {
        var graph = JsonNode.Parse(workflow)!.AsObject();
        var patch = graph.Single(n => n.Value?["class_type"]?.ToString() == ReferenceWorkflow.ControlNode)
            .Value!["inputs"]!.AsObject();
        patch["strength"] = guide.Strength;
        if (guide.Prepared) return graph.ToJsonString();

        var image = patch["control_video"]!;
        JsonArray Add(string id, string type, object inputs)
        {
            id = "guide_" + id;
            if (graph.ContainsKey(id))
                throw new GenAiProviderException("invalid_workflow", "Reserved control node ID in template.");
            graph.Add(id, JsonSerializer.SerializeToNode(new { class_type = type, inputs }));
            return new JsonArray(id, 0);
        }

        JsonArray Edges() => Add("edges", "Canny", new { image, low_threshold = .3, high_threshold = .65 });

        JsonArray Pose()
        {
            var checkpoint = Add("pose", "CheckpointLoaderSimple", new { ckpt_name = "sdpose_wholebody_fp16.safetensors" });
            var detector = Add("detector", "UNETLoader", new { unet_name = "rt_detr_v4-x-hgnet_fp16.safetensors", weight_dtype = "default" });
            var boxes = Add("people", "RTDETR_detect", new { model = detector, image, threshold = .5, class_name = "person", max_detections = 2 });
            var points = Add("points", "SDPoseKeypointExtractor", new
            {
                model = checkpoint, vae = new JsonArray(checkpoint[0]!.ToString(), 2), image, batch_size = 16, bboxes = boxes
            });
            var skeleton = Add("skeleton", "SDPoseDrawKeypoints", new
            {
                keypoints = points, draw_body = true, draw_hands = true, draw_face = true, draw_feet = true,
                stick_width = 4, face_point_size = 2, score_threshold = .2, draw_head = true
            });
            if (!guide.PreserveEdges) return skeleton;

            // Screen keeps the bright joint colors and fills the black background with
            // softer contours, anchoring props without copying the source appearance.
            return Add("contacts", "ImageBlend", new
            {
                image1 = skeleton, image2 = Edges(), blend_mode = "screen", blend_factor = .65
            });
        }

        JsonArray Depth()
        {
            var model = Add("depth", "LoadDA3Model", new { model_name = "depth_anything_3_mono_large.safetensors", weight_dtype = "default" });
            var geometry = Add("geometry", "DA3Inference", new
            {
                da3_model = model, image, resolution = 504, resize_method = "upper_bound_resize", mode = "mono"
            });
            return Add("map", "DA3Render", new JsonObject
            {
                ["da3_geometry"] = geometry, ["output"] = "depth", ["output.normalization"] = "v2_style",
                ["output.apply_sky_clip"] = false
            });
        }

        patch["control_video"] = guide.Kind switch
        {
            "pose" => Pose(),
            "depth" => Depth(),
            "composition" => Edges(),
            _ => throw new GenAiProviderException("invalid_workflow", "Unknown spatial control.")
        };
        return graph.ToJsonString();
    }
}
