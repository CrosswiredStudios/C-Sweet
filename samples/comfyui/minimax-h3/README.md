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
