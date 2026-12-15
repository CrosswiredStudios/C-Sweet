# Generative Artist agent and the artist role family

Kai Nakoa 1.5.0 supports direct messages, delegated briefs and assigned project tasks. The agent depends on CSweet.Agent.SDK 5.55.0 and CSweet.WorkManagement.Contracts 5.15.0.

## Spatial guides in 1.5.0

`MediaProduction.Control` specifies one spatial control with kind `pose`, `depth` or `composition`, a prepared-map flag and strength in (0, 2].
Kai selects an operation advertised in `media.production.v1.controlOperations`. The server rechecks the selected local graph, input count,
MIME type, organization and grants. The adapter inserts trusted extraction nodes or passes a prepared guide straight to H3.
A raw still or control video request cannot fall back to an ordinary edit. Old hosts can still handle a prepared pose or depth map at default
strength through a dedicated tagged local still workflow. See the [local H3 setup](../../../samples/comfyui/minimax-h3/README.md).

## Character replacement and reference video in 1.4.0

`ReferenceWorkflow.IsSwap` and `ReferenceWorkflow.IsVideo` identify the dedicated [local workflows](../../../samples/comfyui/minimax-h3/README.md) from the configured graph. `GenericMediaCapabilityHandler` publishes their operation IDs under `characterSwapOperations` and `referenceVideoOperations` in `media.production.v1`. Agents select within those sets. Configure both operations separately and retain the ordinary editing defaults.

`MediaProduction.ImageTool` set to `character-swap` binds a scene, then a replacement character. `MediaProduction.ReferenceVideo` binds one to four ordered still references. `GenAiJobService` checks the workflow and source types in addition to the broker's access checks. `ComfyVideoTools.Render` adds inputs and reference tags in order. `MediaFinisher.ValidateResults` expects a single rendered result for either operation, regardless of source count.

## ComfyUI visual profiles in 1.3.0

The [ComfyUI specialist](https://github.com/CrosswiredStudios/CSweet.Agent.GenerativeArtist.ComfyUI#reusable-visual-profiles) keeps the agent ID `com.csweet.generative-artist`, the `artist` role and the original capability names. Source integrations now reference `CSweet.Agent.GenerativeArtist.ComfyUI`. Use Installed Agents for upgrades.

`CreativeProfiles.Apply` reads the owner's saved `creativeProfiles` configuration. A request such as "Create the teapot beside the lighthouse at dawn. visual:harbor" binds the configured pictures in order. Named images require approval and retained attachments in the requesting conversation. Direct attachments and explicit project assets require matching SHA-256 pins. Project references also require current media grants.

`GenerativeArtistAgent` selects a local reference-capable image edit operation. The platform supplies the actual [H3 Image workflow](../../../samples/comfyui/minimax-h3/README.md). `GenAiTestRunEndpointTests.H3_operator_visual_profile_uses_ordered_product_and_environment` exercises the two-reference adapter. Inspect the output before approval because fine details can vary.

## Runtime and recovery

- The company owner selects a reasoning service and model during installation. Configure the connected provider separately. See the [local H3 workflows](../../../samples/comfyui/minimax-h3/README.md).
- `GenerativeArtistAgent.ChatAsync` reads authorized chat history and identifies the current message. The reasoning model interprets intent and drafts prompts. Code binds the source attachment, dimensions, job key and operation.
- `GenericMediaCapabilityHandler` checks the installation, originating message, chat membership, assigned project and source attachment. `GenAiJobService` saves the scope when it queues the job.
- `GenAiJobWorker` records terminal events with the job. Kai reads the job before posting a disclosed result to its originating chat. An attention review discovers outstanding replies. The job identity deduplicates chat delivery and delegation reporting.
- On a project board without a policy, open **More board actions** and **Orchestration**, enable **Assign each task to one agent**, and publish the assigned task policy. Choose the exact employee for each task and start a sprint when ready to authorize execution. `AssignedTaskPolicy.Create` uses a single execution stage with a completed transition, limits the board to one running task, and sets a two-hour stage timeout. The existing software policy remains available.
- `AgentWorkInbox` releases the worker lease on `AgentWorkResult.WaitForMedia`. `GenAiJobWorker.ResumeAssignmentsAsync` reconciles terminal jobs with pending work after restart. The resumed execution returns the assets as evidence for the original task.
- `MediaJourneyTests` covers agent callbacks. `GenAiPipelineTests` and `AgentWorkInboxTests` cover platform authorization and execution. Run the opt-in H3 test separately from ordinary tests.

## Historical implementation notes for 0.1.0

The sections below describe the original rollout and its follow-up plan.

## Decisions

- The ComfyUI specialist, `CSweet.Agent.GenerativeArtist.ComfyUI` (`com.csweet.generative-artist`), creates
  AI-generated images and video for any business. The Video Game Artist (Clara Hayes,
  `CSweet.Agent.Artist.VideoGame`) stays as the game-tailored artist, with its own personality and
  experience.
- The title "Generative Artist" was chosen so that people working alongside it, including human
  artists, always know its output is AI-generated. Every output carries an AI-generated disclosure.
- All artists share one role family. `artist` is the core role, and domain labels such as
  `game-artist` belong to it. A Producer hiring for `game-artist` can select either agent.

## Role family (SDK 5.53.0)

`RoleTaxonomy.CoreRoleKey` already folds domain labels into core families (`game-engineer` →
`software-developer`, `game-quality-assurance` → `software-qa`). SDK 5.53.0 adds
`game-artist` → `artist`.

Every staffing and hiring path already matches through `RoleTaxonomy`:

| Path | Symbol |
| --- | --- |
| Catalog search | `AgentCatalog.Matches` → `RoleTaxonomy.SatisfiesRole` |
| Candidate family normalization | `AgentCatalog` (role → `RoleTaxonomy.CoreRoleKey`) |
| Hire approval checks | `HiringService` (approved role vs agent and manifest `DeclaredRoleKeys`) |
| Employee role assignment | `OrganizationUserService` |
| Work assignment | `WorkOrchestrationService`, `WorkManagementCapabilityHandler`, `RoleTaxonomy.IsEligible/SelectAssignment` |
| Producer staffing | `AdaptiveDelivery` and `ManagerChat` (requests `RoleCategoryKey = CoreRoleKey(roleKey)`) |

So once a consumer builds against 5.53.0:
- the Producer's `game-artist` seat becomes an `artist` request, and catalog search returns both
  the Generative Artist and the Video Game Artist;
- the Video Game Artist still ranks first on studio work, through the preferred specialization
  `video-game-development`;
- a generic request for `artist` from any business can also return the Video Game Artist. This is
  intended (same family), and specializations decide the order;
- existing persisted `game-artist` resource-change roles keep matching, because both sides fold to
  `artist`;
- `technical-artist` and `game-art-director` stay separate roles.

Changed in `CSweet.Agent.Sdk`: `RoleTaxonomy.CoreRoleKey`, `RoleTaxonomyTests` (artist family
cases), `docs/manifest-reference.md`, version 5.52.2 → 5.53.0 on all authoring surfaces, and
`releases/5.53.0.md`. Verified: 1006 SDK tests run. The role and version-sync tests pass. One
`InferencePollingTests` case failed once under full-suite load; it passes in isolation with and
without the change, so it is a timing flake.

## The agent (version 0.1.0)

Generated from the SDK template (`dotnet new csweet-agent`), without the video-game extension.

- **Role:** `declaredRoleKeys: ["artist"]`; specializations `generative-media`,
  `image-generation`, `video-generation`; `requiresProject: true` (see gap G1).
- **`generative-art.create.v1`:** `{ workstreamId, brief, mediaKind: image|video, workItemId?,
  aspectRatio?, width?, height?, durationSeconds?, seed?, sourceAssetIds? }`. Code maps the
  kind (plus edit when source assets are present) to `MediaOperationTypeKeys`, reads the provider
  catalog, and picks the eligible provider with the lowest installation ID, so redelivery picks the
  same one. It then queues `platform.media-job.request.v1` with the idempotency key
  `generative-art.create:{WorkId}` and returns the job, the prompt used and the provenance.
- **`generative-art.result.v1`:** `{ jobId }` returns status, assets, error, and provenance.
  Media jobs can only be read by the installation that requested them, so other agents get results
  through this capability.
- **Model contract:** the model returns only `{ prompt, negativePrompt }` (`PromptWriter`), with
  `AgentModelJson` correction and length limits. Without a configured reasoning model, the brief is
  used as the prompt.
- **Provenance:** `ArtProvenance { aiGenerated: true, disclosure, createdBy, agentVersion,
  operationTypeKey, providerInstallationId }` on every create and result response.
- **Delegation:** v0.1 replies with a clarification naming the inputs it needs. Parsing free-text
  delegations into a create request is Phase 2.
- **Release:** an `agent-release` workflow ported from the Video Game Artist without the extension
  and dependency-pin steps (the SDK is on nuget.org); it builds and verifies the `.csab` bundle.
  Verified locally against a packed 5.53.0: 20 tests pass, self-test passes, publish + `.csab`
  pack/verify OK.

## Platform gaps found while wiring the agent

**G1. Media requires a project.** `GenericMediaCapabilityHandler.RequestAsync` and `ReferenceAsync`
call `RequireWorkstreamAccessAsync`. "Ask the artist in chat for a picture" outside a project does
not work today. *Options:* (a) keep projects required and let the agent ask which project to use
(this matches `requiresProject`); (b) add an organization-scoped media request for direct chat,
with assets attached to the conversation instead. Proposal: (a) for v0.1, then decide on (b)
together with how chat media is shown.

**G2. Generated assets have no project.** *(Fixed: `GenAiJobWorker.CompleteAsync` copies the job's project and ticket and writes `ProvenanceJson`; scope is set at creation through `GenAiJobScope`.)* `GenAiJobWorker.CompleteAsync` creates `MediaAsset`
without `WorkstreamId`/`WorkItemId`, while `ReferenceAsync` looks the asset up by
`WorkstreamId == request.WorkstreamId`. An agent therefore cannot reference its own output, either
to hand it off or to use it as the source of an edit.
*Fix:* copy `job.WorkstreamId`/`job.WorkItemId` onto each asset and set `ProvenanceJson`
(`{ origin, agentInstallationId, operationTypeKey, providerProfileId, promptHash }`).

**G3. No completion event.** *(Fixed: `GenAiJobEvents.AddCompletedAsync` writes the event on success, failure and cancel, targeted at the requesting installation. The agent must still subscribe to it.)* `WorkstreamEventTypes.MediaJobCompletedV1`
(`com.csweet.media-job.completed.v1`) is declared but never emitted. The agent can only learn of
completion by polling, against the "durable events over polling" rule.
*Fix:* write the event to the outbox in the same transaction as the Succeeded/Failed/Canceled
transition. The agent subscribes and reports to the requester or ticket.

**G4. Pipeline defects.** *(Fixed: see the test bench plan's implementation status.)* The worker hot-polls running jobs, provider errors come back generic,
and lost jobs poll forever. See [GenAI media test bench](genai-media-test-bench.md), Phase 1.
These must land before the agent's first live run.

**G5. Multiple operations of one type.** The generic handler requires exactly one operation
configuration per provider and operation key unless `configuration.operationConfigurationId` is
given, but the provider catalog does not expose operation IDs. It also ignores the owner's
per-type default (`GenAiOperationDefault`).
*Fix:* when several match, use the default, and list operation names and IDs in
`MediaProviderSummary.ConfigurationSchemas`.

**G6. Disclosure inside the file.** The disclosure currently lives in C-Sweet records and responses
only. Embedding it in the file itself (C2PA or XMP/PNG text metadata) is an open question.

## Release sequence

1. Review and publish **CSweet.Agent.SDK 5.53.0**.
2. Bump the SDK pin in the consumers that select or hire by role. Verify each with sibling project
   references disabled:
   - C-Sweet `Directory.Packages.props` (catalog and hiring);
   - `CSweet.Agent.Producer.VideoGame`, currently pinned at 5.52.1 (staffing);
   - `CSweet.Agent.Director.VideoGame` (roster selection).

   Agents that only declare `game-artist` need no change.
3. Create the GitHub repository `CrosswiredStudios/CSweet.Agent.GenerativeArtist.ComfyUI`, push the
   scaffold, and let `agent-release` publish v0.1.0.
4. Add a first-party catalog entry in `src/CSweet.Api/first-party-agents.json`
   (`com.csweet.generative-artist`, `RoleKey: "artist"`) and the matching
   `FirstPartyAgentCatalogConfigurationTests` case. The persona is **Kai Nakoa** (accent `#7C8B2F`);
   generate `assets/branding/portrait-v1.jpg` from the `generative-artist` entry in
   `docs/design/agent-portrait-prompts.json` and bundle a copy as
   `images/agents/generative-artist-v1.jpg` like the other first-party portraits.
5. Land G2, G3 and G4 in C-Sweet before the first live run. *(Implemented; build and test locally.)*
6. Upgrade `CSweet.Agent.Producer.VideoGame` to SDK 5.53.0 and release it, so the Producer assigns `game-artist` tickets to Kai.

## Phase 2

- Chat-driven requests: parse delegations and direct messages into a create request (model
  supplies brief, kind and project choice; code validates against the agent's projects), and post
  finished media back to the conversation.
- Revision loop ("warmer", "same in 16:9") as edits of the previous asset.
- Self-review of outputs once vision capability detection exists.
- Budget: route hosted-provider spend through the existing budget and CFO sign-off rules.

## Kai 0.3.0 production and review

The public agent capability remains generative-art.create.v1. The agent emits a declarative MediaProduction object inside the existing media request. GenericMediaCapabilityHandler advertises media.production.v1 in the catalog. Use an updated host before installing the agent. Legacy requests without a production object keep their existing behavior.

- ExportPlanner reads sizes, frame rate, timeline, encoding, explicit seed, output count and scheduled delay from the brief. CreativeProfiles merges owner guidance and named presets. Tagged techniques select matching workflows, with templates and credentials held by the platform.
- GenAiJobService validates settings, operation and source membership. A delayed start uses the existing ownerless queue expiration. The timeout starts when work begins. Use the work scheduler for delayed assignment pickup.
- GenAiJobWorker sends generation to the provider, or opens authorized inputs locally when Local is set. A video extension extracts a final still, submits an image-conditioned continuation and rejoins the stored source. Edits produce new media assets. The original job and any source assets remain traceable through provenance.
- MediaFinisher validates finite choices for codec, crop, placement, frame extraction and composition. Install FFmpeg and FFprobe on the media worker PATH. The worker uses a private temporary directory, bounded encoding and file sizes, literal text files for titles and an output probe. A failed export is a job failure. Exact output resolution does not imply native generation at that size.
- VisualQuality checks expiring asset grants and asks the configured vision model for findings. PlatformLlmCapabilityHandler verifies access before loading bytes. ReviewFramesAsync supplies a six-frame contact sheet for video. Only eligible direct-chat generation with explicit permission can request one corrective local job. A review-only assignment never renders.
- MediaLibraryPanel lists recent accessible generated media and active jobs. It provides previews, downloads, approval, tags, recipe and source navigation, cancel, crop and exact size controls. Edits prepare a message with the selected authorized source attached. Users can inspect or change that draft before sending. Review state belongs to the stored asset.

### Verification entry points

Run the GenerativeArtist repository test suite, including Category=AgentHarness. The live model subset requires KAI_LIVE, CSWEET_TEST_MODEL_URL, CSWEET_TEST_MODEL_MODEL and KAI_VISION_FIXTURE. Use the production prompt with a dedicated test asset.

In Headquarters, run GenAiPipelineTests, MediaFinisherTests, the media lease and delivery regressions and GenAiTestRunEndpointTests. For actual encoding set CSWEET_EXPORT_FIXTURES to a directory with text-to-image.png, image-to-image.png, text-to-video.mp4 and image-to-video.mp4 from the serial H3 bench. The two test clips should each run approximately 5.17 seconds. MediaFinisherTests also uses a generated sine tone to check audio preservation.

The opt-in MiniMaxH3BenchTests use CSWEET_H3_TEST_ROOT pointing at the repository and require local ComfyUI with the configured H3 models. Run H3_operator_batch_exports_distinct_seeded_variations and H3_operator_extend_clip_from_last_frame individually with an idle queue. The second test uses the existing image-to-video.mp4. Preserve previous bench fixtures before rerunning the full four-operation bench.

## Kai 0.4.0 video framing

GenericMediaCapabilityHandler advertises videoMotion on the media.production.v1 catalog entry. MediaLibraryPanel provides Stabilize and a Follow subject option under Export at exact size. The user can name the subject in the prepared chat message. Stabilization and subject following are local video edits. Only subject following requires visual inference.

VideoFraming uses a conversation attachment or a project-scoped expiring grant, and requests a video-framing invocation. After authorization, file size and digest checks, PlatformLlmCapabilityHandler resolves one video into six separate JPEG inputs through MediaFinisher.SampleFramesAsync. Visual review still uses a contact sheet. For framing, a contact sheet can produce coordinates relative to the sheet instead of the subject's position within each frame.

SubjectPath contains six normalized centers measured from the top left of each sample. MediaFinisher.FollowExpression computes the crop position, interpolates between sample centers on the original timeline and bounds the window to the image. Stabilize selects FFmpeg deshake. Keep one MP4 or WebM within two minutes and 16 megapixels. Visual analysis also requires a file no larger than 25 MiB. Cuts or fast motion between samples can cause drift.

To verify the handoff, set CSWEET_EXPORT_FIXTURES to the retained H3 directory and run Visual_review_samples_six_frames_without_returning_the_video. For the agent live run, set KAI_VIDEO_FIXTURE to image-to-video.mp4.frames in that directory and KAI_MOTION_PLAN to a writable JSON file. Run Following_crop_uses_authorized_samples_and_reuses_job_on_restart with the live model variables. Reuse KAI_MOTION_PLAN in Live_lighthouse_plan_reframes_the_retained_clip. The fixture checks rely on the lighthouse in the original test clip.
