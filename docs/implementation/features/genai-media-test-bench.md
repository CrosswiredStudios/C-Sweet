# GenAI media test bench and pipeline hardening

Status: **Phases 1 and 2 implemented, awaiting local build and test** (2026-12-09). Phase 3 is not started.

## Implementation status

What shipped, by symbol:

| Item | Where |
| --- | --- |
| D1 poll backoff and queue fairness | `GenAiJobWorker` `Wait(job, GenAiJobPolicy.PollInterval(...))`: 2 s for images, 5 s for video |
| D2 ComfyUI rejections are final and explained | `ComfyUiGenAiProviderAdapter.RejectionAsync`, `DescribeErrorBody`, `DescribeNodeErrors`; `GenAiProviderException` (`CSweet.Application.GenAi`) |
| D3 execution errors | `ComfyUiGenAiProviderAdapter.DescribeExecutionFailure` → `provider_execution_error` / `provider_interrupted` |
| D4 unsupported or mislabeled outputs | `GenAiJobWorker.ValidateOutputsAsync` → `provider_unsupported_output` / `provider_invalid_output`; all outputs are validated before any is stored |
| D5 lost and slow jobs | `PollAsync` checks `/queue` and re-reads history once → `provider_job_lost`; `GenAiJobPolicy.Timeout`/`IsTimedOut` → `provider_timeout` (best-effort provider cancel) |
| D6 real failure messages | `GenAiJobPolicy.Describe`; only unexpected exception types keep the generic message |
| D7 queue-aware cancel | `ComfyUiGenAiProviderAdapter.CancelAsync`: `/queue` delete when pending, `/interrupt` with `prompt_id` when running |
| Test-run API | `/api/genai-test-runs` (`POST`, `POST /preview`, `GET`) in `GenAiEndpoints`; `GenAiJobService.StartOperatorTestAsync`, `RenderPreviewAsync`, `ListOperatorTestsAsync` |
| Preview rendering | `IGenAiProviderAdapter.RenderRequestAsync` (default shows the normalized request; ComfyUI and Replicate render their templates) |
| Job response fields | `GenAiJobResponse` gains `OperationConfigurationId`, `OperationName`, `Origin`, `ProviderJobId`, `AttemptCount`, `StartedAt`, `CompletedAt` (all optional) |
| Test bench UI | `GenAiOperationTestPanel.razor` on `/settings/genai-providers`; strings in `Setup` for all Tier 1 languages |

Fixes found while implementing (not in the original list):
- ComfyUI renames an upload when the name is taken. The adapter now uses the name ComfyUI returns.
  Before, the workflow pointed at the wrong file.
- Source files are opened in request order, so `{{source_asset_N}}` maps to the Nth requested asset.
  Before, it followed database order.
- A job marked running without a provider job ID used to be re-claimed forever. It now fails with
  `provider_submission_lost` instead of risking a second submission.
- `GenericMediaCapabilityHandler` set the project after the job was saved and bumped its revision.
  This raced the worker. Scope is now passed to `StartAsync` as `GenAiJobScope`.

Deviations from the plan:
- **No schema change.** Operator runs use `GenAiJob.OperatorTestInstallationId` (`Guid.Empty`) as
  their installation ID instead of a nullable column plus `RequestedByUserId`/`Origin` columns. No
  installation has that ID, so agent-scoped reads and completion events never see these jobs. The
  requesting user is recorded in the `genai.job.test-run.queued` audit event, and `Origin` is
  derived. A migration can replace the sentinel later if reporting needs it.
- **Runs are not re-runnable from history.** Job requests are cleared on completion, so the panel
  shows recent runs but re-running uses the form.
- **Test runs count against the business's media storage like any other asset (open question 1).**

Tests: `tests/CSweet.UnitTests/GenAiPipelineTests.cs` covers the adapter, policy, validation,
provenance and events. `tests/CSweet.IntegrationTests/GenAiTestRunEndpointTests.cs` covers the
endpoints and authorization. The worker's claim loop uses `ExecuteUpdateAsync`, which the in-memory
provider does not support, so the loop itself is covered by the manual acceptance steps under
Phase 2, not by an automated test.

## Why

C-Sweet already contains a full generative-media pipeline: provider profiles, operation
configurations (ComfyUI API workflows with placeholders), per-type defaults, a durable job queue,
a polling worker, media-asset storage and four agent capabilities. None of it has been run end to
end. No agent package requests `genai.*` capabilities, and the only operator action is **Test
connection**, which checks `GET /object_info` and nothing else.

An owner who connects ComfyUI today cannot answer the questions that matter: does my workflow
render, what JSON did C-Sweet actually send, did ComfyUI accept it, where is the output, and why
did it fail. This plan adds an operator test bench that drives the real job pipeline. It also fixes
the defects found while reading that pipeline, because several of them would make the first manual
test hang or fail with a generic message.

## What exists (code map)

| Concern | Symbol |
| --- | --- |
| Provider and operation entities | `CSweet.Domain.Setup.GenAiProviderProfile`, `GenAiOperationConfiguration`, `GenAiOperationDefault`, `GenAiJob`, `MediaAsset` (`GenAiEntities.cs`) |
| Provider admin API | `GenAiEndpoints.MapGenAiEndpoints` → `/api/genai-provider-profiles` (policy `PluginAdministration`) |
| Job read/cancel API | `/api/genai-jobs/{id}`, `/api/genai-jobs/{id}/cancel` (org membership) |
| Media API | `/api/media-assets/...` including `/{id}/content` with range support |
| Job creation | `GenAiJobService.StartAsync(organizationId, installationId, ...)`: **agent-only** |
| Agent entry point | `PlatformGenAiCapabilityHandler` (`genai.image.generate.v1`, `genai.image.edit.v1`, `genai.video.generate.v1`, `genai.video.edit.v1`, `genai.job.read.v1`, `genai.job.cancel.v1`) |
| Worker | `GenAiJobWorker` (submit, poll, store outputs, retry) |
| ComfyUI adapter | `ComfyUiGenAiProviderAdapter` (+ `Local`/`Cloud`) |
| Template rendering | `GenAiAdapterHelpers.RenderTemplate` (`{{prompt}}`, `{{negative_prompt}}`, `{{seed}}`, `{{width}}`, `{{height}}`, `{{aspect_ratio}}`, `{{duration}}`, `{{edit_strength}}`, `{{source_asset_N}}`) |
| Operator UI | `GenAiProviderSetupStep.razor`, used by onboarding (`Setup.razor`) and `/settings/genai-providers` (`GenAiProviders.razor`) |

`GenAiJob.AgentInstallationId` is a required column with no foreign key. Media assets and quotas
are scoped to an organization; provider profiles and operations are global.

## Defects found by reading the pipeline

Each item below is from source inspection. None has been reproduced against a live ComfyUI yet.
The Phase 1 tests listed for each one are the first proof.

**D1. The worker hot-polls running jobs and starves the queue.** When a poll is not complete,
`GenAiJobWorker.ProcessOneAsync` calls `Release(job)`, which sets `LeaseExpiresAt = null`, and
returns `true`, so the loop skips its delay. The next iteration selects the oldest
Queued/Running job with no lease, which is the same job. The result is an unthrottled loop of DB
queries and `GET /history/{id}` calls for as long as ComfyUI renders. For video this can mean
thousands of requests. Because selection is oldest-first, a newer queued job is not submitted
until the running one finishes.
*Fix:* on an incomplete poll, clear `LeaseOwner` but set `LeaseExpiresAt = now + PollInterval`
(2 s for images, 5 s for video). The existing candidate filter then skips the job and picks up
queued work. No migration.

**D2. ComfyUI validation errors are retried as transient and then hidden.** `POST /prompt`
returns HTTP 400 with `error` and `node_errors` (for example a missing checkpoint or a bad input
type). `SubmitAsync` calls `EnsureSuccessStatusCode()`, which throws `HttpRequestException`.
`IsTransient` classifies that as transient, so the job resubmits up to three times and then fails
with `provider_error: "The GenAI provider could not complete this job."` The actual reason is
discarded.
*Fix:* on any 4xx, read the body and throw a non-transient `GenAiProviderRejectedException`
carrying ComfyUI's `error.message` plus a compact `node_errors` summary (node id, class type,
first message). Persist it as `ErrorCode = "provider_rejected"` and keep the message (capped at
2048 characters). Only 5xx, timeouts and connection failures stay transient.

**D3. Execution errors look like a missing output.** When a node throws during execution,
`/history/{id}` contains `status.status_str = "error"` and an `execution_error` message with
`node_type` and `exception_message`, but no outputs for the selected node. `PollAsync` reports
`output_missing`.
*Fix:* check `status.status_str` first. On `"error"`, fail with `provider_execution_error` and
the node type and exception message.

**D4. Unsupported output formats fail generically.** `MediaAssetService.NormalizeContentType`
accepts PNG, JPEG, WebP, MP4 and WebM only. VideoHelperSuite's *Video Combine* defaults to
`image/gif`. `GuessType` maps `.gif` to `image/png`, so the result fails either the type check or
the signature check. Both throw `InvalidOperationException`, which the worker reports with the
same generic message as D2.
*Fix (Phase 1):* surface the real message (see D6) and name the fix in it, for example "ComfyUI
produced GIF output; set the save node's format to video/h264-mp4 or webp". Supporting GIF as a
media type is a separate decision (open question 3).

**D5. Lost jobs poll forever.** If ComfyUI restarts or its history is cleared, `/history/{id}`
returns `{}` indefinitely and the job stays Running.
*Fix:* after `history` is empty, check `GET /queue`. If the prompt id is neither running nor
pending and history is still empty, fail with `provider_job_lost`. Also enforce a maximum job age
(defaults: 15 min for images, 60 min for video; overridable through the operation's
`DefaultsJson` `timeoutSeconds`) and fail with `provider_timeout`.

**D6. Every non-transient failure gets the same message.** The worker's catch block always writes
`"The GenAI provider could not complete this job."`
*Fix:* write the message of C-Sweet-authored exceptions (`InvalidOperationException`,
`GenAiProviderRejectedException`) through to `ErrorMessage`. Keep the generic text only for
unexpected exception types, and log those with the job id.

**D7. Cancel interrupts whatever ComfyUI is running.** `CancelAsync` posts `/interrupt`, which
stops the currently executing prompt even if it belongs to another job, and does not remove a
queued prompt.
*Fix:* read `GET /queue`. If the prompt is pending, `POST /queue {"delete": [id]}`. If it is the
running prompt, `POST /interrupt`. Otherwise do nothing.

**To verify in the first live run (not yet classed as defects):**
- Placeholders are substituted as strings, so `"seed": "{{seed}}"` reaches ComfyUI as `"123"`.
  ComfyUI's input validation coerces INT/FLOAT strings, so this should work, but the first test
  must confirm it. An unquoted placeholder (`"seed": {{seed}}`) is invalid JSON and is rejected at
  save time. The operation form should say so.
- Video models take a frame count (`length`, `frames`), not seconds. `{{duration}}` alone is not
  enough. Phase 3 adds `{{frame_count}}` and `{{fps}}`.

## The test bench

### Where it lives

On `/settings/genai-providers`, under the operation list of the selected provider, add a **Test
operation** button on each operation row and a **Test runs** panel. Onboarding stays unchanged so
setup remains a short, optional step.

### What the owner can do

1. Pick an operation (any enabled one, not only the default) and an organization. The organization
   defaults to the first one the user belongs to; media and quota are scoped to it.
2. Enter a prompt, plus optional negative prompt, seed, width/height, duration, and source assets
   for edit operations (uploaded through the existing media upload endpoint).
3. **Preview request** renders the workflow with placeholders substituted and shows the exact JSON
   C-Sweet will send, without submitting. This catches template mistakes before using the GPU.
4. **Run** queues a real job through `GenAiJobWorker`. The panel polls the job every 2 s and shows
   the state path (Queued → Running → Succeeded/Failed/Canceled), elapsed time, attempt count,
   ComfyUI prompt id, and error code and message.
5. Results render inline (`<img>` or `<video controls>` from `/api/media-assets/{id}/content`)
   with file name, type, size, SHA-256, **Download** and **Delete**.
6. **Recent test runs** lists the last 20 operator runs with status, operation, duration and a
   thumbnail, with **Run again** (same inputs, new seed unless one was pinned).
7. **Cancel** on a queued or running test run.

### Backend changes

*Domain and migration*
- `GenAiJob.AgentInstallationId` becomes nullable.
- Add `GenAiJob.RequestedByUserId` (`Guid?`) and `GenAiJob.Origin` (`Agent` | `OperatorTest`,
  stored as a string).
- Migration backfills `Origin = Agent` for existing rows. The idempotency unique index stays on
  agent jobs (filter adds `"AgentInstallationId" IS NOT NULL`).

*Service* (`IGenAiJobService`)
- `StartOperatorTestAsync(Guid organizationId, Guid userId, Guid operationConfigurationId, GenAiMediaRequest request)`
  shares validation with `StartAsync` through one private method. It requires an explicit
  operation id and allows disabled-as-default but enabled operations.
- `RenderPreviewAsync(Guid operationConfigurationId, GenAiMediaRequest request)` returns the
  rendered provider payload. This adds `RenderRequest` to `IGenAiProviderAdapter` (ComfyUI and
  Replicate render their templates; OpenAI and Gemini return the JSON body they would post). Source
  asset placeholders render as their file names. Secrets are never included.
- `ListOperatorTestsAsync(Guid organizationId, int take)`.

*API* (new group `/api/genai-test-runs`, policy `PluginAdministration` plus org membership)
- `POST /api/genai-test-runs` `{ organizationId, operationConfigurationId, request }` → `GenAiJobResponse`
- `POST /api/genai-test-runs/preview` `{ operationConfigurationId, request }` → `{ providerType, payload }`
- `GET /api/genai-test-runs?organizationId=&take=20` → `GenAiJobResponse[]`
- Reads, cancels and media continue through the existing `/api/genai-jobs` and
  `/api/media-assets` routes.

*Contracts* (additive): `GenAiJobResponse` gains `OperationConfigurationId`, `OperationName`,
`Origin`, `ProviderJobId`, `AttemptCount`, `StartedAt` and `CompletedAt`. Agents receive the extra
fields too, which is harmless.

*Worker:* `MediaAsset.CreatingAgentInstallationId` stays null for operator runs, and
`ProvenanceJson` records `{ "origin": "operator_test", "userId": ... }`.

### UI changes

- `IGenAiProviderApiClient` gains `StartTestRunAsync`, `PreviewTestRunAsync`, `ListTestRunsAsync`,
  `GetJobAsync`, `CancelJobAsync` and `UploadMediaAsync`.
- A new component, `GenAiOperationTestPanel.razor`, holds the panel. Keep it out of
  `GenAiProviderSetupStep.razor`, which is already 957 lines.
- The operation form shows a placeholder reference (names, types, quoted-string rule) under the
  workflow field.
- Add localization keys for all Tier 1 languages, following the existing `GenAiProviderSetupStep.*`
  key pattern.

## Starter workflow for the first run

This is the API-format export of ComfyUI's default text-to-image graph with placeholders added.
Set `ckpt_name` to a checkpoint that exists in your `models/checkpoints` folder, paste the JSON
into an *Image generation* operation, and set **Output node ID** to `9`.

```json
{
  "3": { "class_type": "KSampler", "inputs": {
    "seed": "{{seed}}", "steps": 20, "cfg": 7, "sampler_name": "euler", "scheduler": "normal",
    "denoise": 1, "model": ["4", 0], "positive": ["6", 0], "negative": ["7", 0], "latent_image": ["5", 0] } },
  "4": { "class_type": "CheckpointLoaderSimple", "inputs": { "ckpt_name": "REPLACE_ME.safetensors" } },
  "5": { "class_type": "EmptyLatentImage", "inputs": { "width": "{{width}}", "height": "{{height}}", "batch_size": 1 } },
  "6": { "class_type": "CLIPTextEncode", "inputs": { "text": "{{prompt}}", "clip": ["4", 1] } },
  "7": { "class_type": "CLIPTextEncode", "inputs": { "text": "{{negative_prompt}}", "clip": ["4", 1] } },
  "8": { "class_type": "VAEDecode", "inputs": { "samples": ["3", 0], "vae": ["4", 2] } },
  "9": { "class_type": "SaveImage", "inputs": { "filename_prefix": "csweet", "images": ["8", 0] } }
}
```

To export your own workflow, open it in ComfyUI, use **Workflow → Export (API)**, replace the
positive prompt text with `{{prompt}}`, and quote any numeric placeholders.

## Phases

Each phase can be built and tested on its own.

**Phase 1: make failures legible (D1–D7).** No UI or schema change.
- `GenAiProviderAdapterTests`: 400 with `node_errors` → non-transient `provider_rejected` with node
  detail; history `status_str: "error"` → `provider_execution_error`; GIF output → clear message;
  empty history plus prompt absent from queue → `provider_job_lost`; cancel of a pending prompt
  calls `/queue` delete, not `/interrupt`.
- `GenAiJobWorker` test with a fake adapter that stays incomplete: over 1 s of worker time, poll
  count stays at or below 1, and a second queued job is submitted while the first is still running.
- Timeout test with a fake clock.

**Phase 2: test bench.** Migration, service, endpoints, contracts, panel, localization.
- Integration tests in `GenAiProviderEndpointTests`: start, preview, list and cancel, with an
  authorization matrix (non-admin → 403; admin outside the org → 403) and an idempotent re-read.
- Manual acceptance against local ComfyUI: starter workflow succeeds and previews inline; a wrong
  `ckpt_name` fails with ComfyUI's message naming node 4; stopping ComfyUI mid-run produces
  `provider_job_lost` or retries, never a silent hang; cancel during render frees the GPU; a video
  workflow saving MP4 plays inline.

**Phase 3: workflow ergonomics.**
- **Import from ComfyUI**: paste an API export, pick the prompt node from the detected
  `CLIPTextEncode` nodes, and the output node is auto-selected from `SaveImage`, `SaveVideo`,
  `SaveAnimatedWEBP` or `VHS_VideoCombine` nodes.
- Inject `{{prompt}}`, `{{seed}}`, `{{width}}` and `{{height}}` automatically.
- Add `{{frame_count}}` and `{{fps}}` placeholders.
- Optionally read `/object_info` to list installed checkpoints for a dropdown.

**Phase 4: agent consumption.** This is a separate plan. It covers which agents get
`genai.*` capabilities (Creative Director for concept art, Engineer for in-game assets), how
outputs attach to work items and repositories, and budget and approval rules.

## Open questions

1. Should test runs count against the organization's media quota, or go to a separate operator
   allowance? Proposal: they count, and the panel shows remaining quota.
2. Should operator test runs be visible to agents (for example in shared media)? Proposal: no;
   they are tagged `OperatorTest` and excluded from agent media lookups.
3. Should GIF be accepted as a media type? Proposal: not now; steer users to MP4/WebP.
4. Is the cloud adapter's `/api/history` and `/api/view` path shape correct for Comfy Cloud? It
   was not verified here; Phase 2 acceptance should include one Comfy Cloud run if an account is
   available.
