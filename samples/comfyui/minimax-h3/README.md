# MiniMax H3 for local ComfyUI

Configure an enabled local ComfyUI profile reachable by Headquarters. Use the API format JSON in each file as a separate operation template. Set the output selector to `9`. Select each operation as the default for its type if appropriate for the enterprise.

| Template | Operation | Input |
| --- | --- | --- |
| text-to-image.json | ImageGeneration | Prompt |
| image-to-image.json | ImageEditing | Prompt and one image |
| image-to-video.json | VideoEditing | Prompt and first frame |
| text-to-video.json | VideoGeneration | Prompt |

Install the model files named in each workflow under the matching ComfyUI diffusion_models, text_encoders, vae and loras folders. The still workflows use H3 Image. The silent video workflows use the H3 FL2VA model and 8-step LoRA. The tested size is 1024 by 576. Video uses 24 fps and rounds to a supported frame count, so a five-second request produces 124 frames. Use one pipeline at a time.

To run the opt-in test against a local backend at 127.0.0.1 port 8188, set `CSWEET_H3_TEST_ROOT` to the absolute Headquarters checkout path and run `dotnet test tests/CSweet.IntegrationTests --filter FullyQualifiedName~H3_operator_bench_runs_serially`. It uses isolated test-bench records and a real local adapter. Outputs and receipts go to `artifacts/h3` or a fresh subdirectory there. It does not change enterprise profiles.

## Local image tools

Use the existing SaveImage output on the local image operations. Install these files in the ComfyUI models directory. The adapter composes the built-in processing nodes at submission time and leaves saved operations unchanged.

| Tool | Source | Destination under models | SHA-256 |
| --- | --- | --- | --- |
| Foreground extraction | [Comfy-Org BiRefNet](https://huggingface.co/Comfy-Org/BiRefNet/blob/884af709e9b795d89dafbf97f29c8d6a2386f5c6/background_removal/birefnet.safetensors) | `background_removal/birefnet.safetensors` | `9ab37426bf4de0567af6b5d21b16151357149139362e6e8992021b8ce356a154` |
| AI enlargement | [Comfy-Org Real-ESRGAN](https://huggingface.co/Comfy-Org/Real-ESRGAN/blob/5fd49b7b278836f48af63ecd314d0f98ab336105/RealESRGAN_x4plus.safetensors) | `upscale_models/RealESRGAN_x4plus.safetensors` | `37f9a931c215f040aa6d50f711f2cb115f713c46df1d0d6469a8bd7bfe9a60bb` |

Set `production.localOnly` to true and choose PNG or WebP. For `imageTool` use `cutout`, `upscale2x` or `upscale4x`. Without a source, cutout adds foreground extraction to the generation graph. With one source the adapter uses only the uploaded image, selected tool and configured SaveImage node. Real-ESRGAN runs at 4x for both factors. The 2x option downsamples with Lanczos. Both preserve the source alpha mask. Limit enlargement inputs to 1,048,576 pixels and 2048 per side. Cutout inputs can be up to 16,777,216 pixels and 8192 per side.

With the same environment variable, run `dotnet test tests/CSweet.IntegrationTests --filter FullyQualifiedName~H3_operator_image_tools`. The serial test generates a transparent subject, makes an opaque JPEG fixture, extracts its foreground and enlarges the resulting PNG twice independently. Inspect the files and receipts under `artifacts/h3/image-tools`.
