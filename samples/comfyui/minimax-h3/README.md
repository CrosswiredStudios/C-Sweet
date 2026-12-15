# MiniMax H3 for local ComfyUI

Configure an enabled local ComfyUI profile reachable by Headquarters. Use the API format JSON in each file as a separate operation template. Set the output selector to `9`. Keep image-to-image and image-to-video as the normal editing defaults. Add character-swap and reference-to-video as separate enabled operations on the same local provider. The catalogue recognizes these dedicated templates by their nodes and input links.

| Template | Operation | Input |
| --- | --- | --- |
| text-to-image.json | ImageGeneration | Prompt |
| image-to-image.json | ImageEditing | Prompt and one image |
| image-to-video.json | VideoEditing | Prompt and first frame |
| control-to-image.json | ImageEditing | One still guide and a spatial control |
| control-to-video.json | VideoEditing | One still guide held across the video |
| character-swap.json | ImageEditing | Scene and replacement identity |
| reference-to-video.json | VideoEditing | One to four ordered stills |
| text-to-video.json | VideoGeneration | Prompt |

Install the model files named in each workflow under the matching ComfyUI diffusion_models, text_encoders, vae and loras folders. Ordinary still workflows use H3 Image. Spatial controls use H3 Ref2VA. Ordinary silent video and first-frame animation use H3 FL2VA and its 8-step LoRA. The tested size is 1024 by 576. Video uses 24 fps and rounds to a supported frame count, so a five-second request produces 124 frames. Use one pipeline at a time.

To run the opt-in test against a local backend at 127.0.0.1 port 8188, set `CSWEET_H3_TEST_ROOT` to the absolute Headquarters checkout path and run `dotnet test tests/CSweet.IntegrationTests --filter FullyQualifiedName~H3_operator_bench_runs_serially`. It uses isolated test-bench records and a real local adapter. Outputs and receipts go to `artifacts/h3` or a fresh subdirectory there. It does not change enterprise profiles.

## Character replacement and reference video

Use output selector `9` on both additional operations. Keep the model files under `models/diffusion_models`, the LoRAs under `models/loras`, and the existing H3 Image and video text encoders and VAEs in their usual folders. The dedicated workflows follow the Comfy Desktop MiniMax H3 Image character swap and MiniMax H3 reference-to-video templates.

| Component | SHA-256 |
| --- | --- |
| [h3_image_character_swap_v1.safetensors](https://huggingface.co/akatz-ai/MiniMax-H3-Image-Character-Swap-LoRA/blob/ddbf0193e2d7982e7c71ba8a119bfb981ebb4fd5/h3_image_character_swap_v1.safetensors) | `68378574bede5ca9d7d69df8bb8f8d9f7860d07ea45b26d9c67a7babf50d330f` |
| [minimax_h3_ref2v_turbo_4step_v0.1_comfyui_bf16.safetensors](https://huggingface.co/Comfy-Org/MiniMax-H3/blob/4b53a35191437de05370da548e59aeabe2a5a09a/loras/minimax_h3_ref2v_turbo_4step_v0.1_comfyui_bf16.safetensors) | `5b9ab5ade15d0775676d01a907268a69a1468dc6033b3b0d3ded5502f3ebb84c` |

- For `character-swap`, use H3 Image with the swap LoRA. Give the scene first and a clear original character portrait second. Kai can also resolve the second image from an approved identity profile. The model redraws the scene, so check details before publishing.
- For `reference-video`, use the `minimax_h3_ref2va_pruned_int8_convrot.safetensors` diffusion model. `MiniMaxH3ReferenceToVideo` accepts one still in the saved template. The adapter adds the remaining inputs in order. The model can choose a new composition. For first-frame animation, use image-to-video instead. Use a separate job for audio or transitions.
- Run `H3_operator_swaps_character_then_renders_reference_video` with `CSWEET_H3_TEST_ROOT` set on an idle, dedicated local server. The test unloads idle models before switching to video. Set `KAI_REFERENCE_PROOF` to the directory exported by Kai's live `Character_and_video_routes_preserve_input_order_after_restart` tests to exercise the actual prompts and production settings. The bench assigns fresh source IDs inside its test organization. Files and job receipts are retained under `artifacts/h3/characters`.

## Local image tools

Use the existing SaveImage output on the local image operations. Install these files in the ComfyUI models directory. The adapter composes the built-in processing nodes at submission time and leaves saved operations unchanged.

| Tool | Source | Destination under models | SHA-256 |
| --- | --- | --- | --- |
| Foreground extraction | [Comfy-Org BiRefNet](https://huggingface.co/Comfy-Org/BiRefNet/blob/884af709e9b795d89dafbf97f29c8d6a2386f5c6/background_removal/birefnet.safetensors) | `background_removal/birefnet.safetensors` | `9ab37426bf4de0567af6b5d21b16151357149139362e6e8992021b8ce356a154` |
| AI enlargement | [Comfy-Org Real-ESRGAN](https://huggingface.co/Comfy-Org/Real-ESRGAN/blob/5fd49b7b278836f48af63ecd314d0f98ab336105/RealESRGAN_x4plus.safetensors) | `upscale_models/RealESRGAN_x4plus.safetensors` | `37f9a931c215f040aa6d50f711f2cb115f713c46df1d0d6469a8bd7bfe9a60bb` |

Set `production.localOnly` to true and choose PNG or WebP. For `imageTool` use `cutout`, `upscale2x` or `upscale4x`. Without a source, cutout adds foreground extraction to the generation graph. With one source the adapter uses only the uploaded image, selected tool and configured SaveImage node. Real-ESRGAN runs at 4x for both factors. The 2x option downsamples with Lanczos. Both preserve the source alpha mask. Limit enlargement inputs to 1,048,576 pixels and 2048 per side. Cutout inputs can be up to 16,777,216 pixels and 8192 per side.

With the same environment variable, run `dotnet test tests/CSweet.IntegrationTests --filter FullyQualifiedName~H3_operator_image_tools`. The serial test generates a transparent subject, makes an opaque JPEG fixture, extracts its foreground and enlarges the resulting PNG twice independently. Inspect the files and receipts under `artifacts/h3/image-tools`.

## Pose, depth and composition

Enable both control templates as separate local editing operations with output selector `9`. Keep ordinary edit defaults.
Both require the reference-to-video base weights and Turbo LoRA. Install the following additional files under ComfyUI models.

| Relative path | Repository | Verified SHA-256 |
| --- | --- | --- |
| `model_patches/minimax_h3_fun_controlnet_union_pruned_int8_convrot.safetensors` | Comfy-Org/MiniMax-H3 | `9c645c0a308c8af361efd43b409710f6f8fec0db297c29503e141a84991fed0c` |
| `checkpoints/sdpose_wholebody_fp16.safetensors` | Comfy-Org/SDPose | `63d01f9a7494560693b24767f4469d59c9d3266b31ff0a253e74d1e611442721` |
| `diffusion_models/rt_detr_v4-x-hgnet_fp16.safetensors` | Comfy-Org/SDPose | `581f9af9bbabb664d1891cbccd823308b176ecd409146f954dfa39af3bec2476` |
| `geometry_estimation/depth_anything_3_mono_large.safetensors` | Comfy-Org/Depth-Anything-3 | `9b44eda5bedba5b4e125686fdb79d1db309c1b9785277576eb930f885b008f96` |

`ReferenceWorkflow.IsControl` checks the path from the selected output through the sampler and the H3 Union patch to the guide.
`ComfyControlTools.Render` uses SDPose and person detection for pose, Depth Anything 3 Mono for depth, or Canny edges for composition.
With `preserveEdges` enabled for a raw pose photo, the adapter uses ImageBlend in screen mode to combine the skeleton with Canny contours from the same source. The resulting map helps place hands on objects and may retain background outlines. The provider catalogue advertises `poseContact` alongside the eligible local control operations. The existing templates and weights are sufficient.
A prepared skeleton, depth map or edge map bypasses extraction. For prepared maps only the Union patch is needed in addition to the base weights.
One still drives the whole clip. Stills use the middle frame of a 39-frame sequence. Match the guide's aspect ratio to limit center cropping.
The guide influences geometry, with no identity guarantee. Use an unobstructed person for pose and a prepared skeleton if detection misses the person.

To test serially on an idle local backend, set `CSWEET_H3_TEST_ROOT` to the checkout and `KAI_CONTROL_SOURCE` to a PNG with a visible person.
Run `H3_operator_spatial_controls` in CSweet.IntegrationTests. Optionally point `KAI_CONTROL_PROOF` at Kai's four live harness request files.
For pose contact and motion, run `H3_operator_pose_contact_and_dynamic_motion` separately. Set `KAI_CONTROL_PROOF` to the folder containing `pose-contact.json`, `pose-contact-video.json` and `composition-dynamic-video.json` from the live Kai harness to replay the actual agent requests.
The test binds a new asset in its test organization and retains outputs and job receipts under `artifacts/h3/controls`.
