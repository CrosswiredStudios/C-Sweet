# Creator workflow harness

Start with an educational channel concept and end with two playable MP4s and two account-specific checklists. This suite uses real agent callbacks, the tracked delegation service, leased chat turns, both service plug-ins and the C-Sweet FFmpeg processor. It needs no installed employee or social account.

## Run the proof

Use .NET 10, FFmpeg with libx264 and drawtext, and ffprobe. Put these six checkouts under one parent.

| Checkout | Role in the run |
| --- | --- |
| [CSweet.Agent.Content.SeriesProducer](https://github.com/CrosswiredStudios/CSweet.Agent.Content.SeriesProducer/releases/tag/v0.3.1) | Series Producer 0.3.1 owns the episode, research, review requests, approval and delivery. |
| [CSweet.Agent.Content.EditorialReviewer](https://github.com/CrosswiredStudios/CSweet.Agent.Content.EditorialReviewer/releases/tag/v0.1.2) | Editorial Reviewer 0.1.2 checks the script and graphics against the supplied evidence. |
| [CSweet.Agent.GenerativeArtist](https://github.com/CrosswiredStudios/CSweet.Agent.GenerativeArtist/releases/tag/v1.2.0) | Kai 1.2.0 supplies a storyboard with sound cues. |
| [CSweet.Plugins.CreatorStudio](https://github.com/CrosswiredStudios/CSweet.Plugins.CreatorStudio/releases/tag/v1.0.0) | CreatorStudio.csdt 1.0.0 provides three optional document views. |
| [CSweet.Plugins.Toolchain.MediaProduction](https://github.com/CrosswiredStudios/CSweet.Plugins.Toolchain.MediaProduction/releases/tag/v0.1.0) | Media Production 0.1.0 provides creator.media.captions.v1. |
| [CSweet.Plugins.Platform.TikTok](https://github.com/CrosswiredStudios/CSweet.Plugins.Platform.TikTok/releases/tag/v0.1.0) | TikTok Handoff 0.1.0 provides creator.tiktok.prepare.v1 for adult-facing manual releases. |

From the C-Sweet checkout, substitute your repository parent in the commands below.

```powershell
./scripts/Test-CreatorWorkflow.ps1 -RepositoriesRoot D:\Repositories
dotnet test tests/CSweet.UnitTests -c Release -m:1 -p:CSweetCreatorRepositoriesRoot=D:\Repositories --filter 'FullyQualifiedName~DocumentToolTests|FullyQualifiedName~Caption_inset|FullyQualifiedName~GenAiPipelineTests'
```

The [runner](../../scripts/Test-CreatorWorkflow.ps1) requires all checkouts, builds the production projects from source and writes a fresh directory under `artifacts/creator-workflow`. For a specific empty directory, pass `-OutputPath`. A pre-populated local NuGet feed can be supplied with `-RestoreSource`. Run `dotnet test -c Release --filter Category=AgentHarness` at each executable repository root for its own regression tests.

The main solution also builds without the external checkouts. [CreatorRepositories.props](CreatorRepositories.props) uses a supplied `CSweetCreatorRepositoriesRoot`, the common source root or sibling checkouts. If no producer is available, direct test discovery reports a missing-repositories skip. Passing an explicit invalid root fails the build. Running the workflow project directly requires `CSWEET_CREATOR_EXPORTS` to enable the FFmpeg cases. The runner sets and restores this variable.

## What to inspect

- Open `kai/youtube.mp4` for the child-facing explanation and `kai/tiktok.mp4` for the teacher prompts. Each silent H.264 file contains four six-second shots at 1080 × 1920 and 30 fps. Compare each file with its sibling Markdown checklist. The runner checks the SHA-256, media streams, dimensions, duration and frame count.
- The two files at the output root use the producer's own master request. The cross-agent path uses the exact producer brief and Kai's approved storyboard. Each shot selects a known animation by its visual instruction. Unknown instructions fail. The tests decode four frames from each cut to check rotation, angle marks, visible subtitles and differing caption regions.
- The creator explicitly shares the artist brief and returns a reviewed video as a new attachment. The harness carries the same bytes with a different attachment identity. The agents cannot silently reuse media from another private conversation.
- [ReviewJourney.cs](ReviewJourney.cs) uses the real tracked delegation and personal work services over an isolated in-memory database. It confirms the assigned reviewer holds the chat-turn lease, replays an acceptance and a completed delivery in fresh hosts, and requires a matching terminal update. The fixture stores actual response text for the turn before calling `ChatTurnService.CompleteAsync`. The producer reads the verified result on Show and rejects earlier render messages.
- The fixture supplies the owner commands, organizational identities, chat and media storage, provider responses and sample post links. Model judgments for the slate, script, review, storyboard and reply are scripted. The geometry footage is deterministic. There is no live generation, source fetching, upload, public reply or account verification. To opt in to live producer and reviewer prompts, set `CSWEET_TEST_MODEL_URL` and `CSWEET_TEST_MODEL_MODEL`. If needed, `CSWEET_TEST_MODEL_API_KEY_VARIABLE` names the variable containing the secret.

## Live episode with two creator decisions

### Team workflow

Use the live test command below with `CSWEET_CREATOR_TEAM=1`. Keep the same private run directory and model settings throughout. The harness retains exact exchanges and uses fresh hosts over simulated communication, grant and job ledgers. The tracked review service, public research broker, inference, local ComfyUI worker and FFmpeg run directly. No Headquarters instance or installed agent is modified.

1. Run `pitch`. Record the owner's choice in `selection.json` using only `slateHash` (lowercase SHA-256 of pitches.md) and `day` (1–7 from the slate). An optional `CSWEET_CREATOR_DIRECTION` replaces the initial style brief for development.
2. Set `CSWEET_SEARCH_PORT` to a local SearXNG port and run `prepare`. The producer selects public pages, evaluates agreement, writes both tracks and passes the exact script to the reviewer. The reviewer sees the producer's notes, not the raw pages. The producer can revise twice and asks the artist for a plan only after clearance. A separate edition number retains earlier failures without overwriting the original selection. The journal may replay identical model requests and public reads from the same run.
3. Present `for-approval.md` and identify the configured vision endpoint. Require explicit approval for the plan, local sound generation, one correction, two private previews and transmission of sampled frames. Only then set `CSWEET_CREATOR_APPROVE` to the file's lowercase SHA-256, `CSWEET_CREATOR_ALLOW_FRAMES=1`, `CSWEET_CREATOR_MEDIA_PORT=8188` and run `render`. Keep the same edition. The worker needs the video and audio VAEs and H3 weights named by `LocalMediaJourney.H3` and `ComfyVideoTools.Render`.

When production is approved and permission for frame sharing is still pending, run `master` with the approved file digest, port 8188 and `CSWEET_CREATOR_ALLOW_FRAMES=0`. This checkpoint requires cached research and planning exchanges, uses the local H3 worker and stops before visual inference. After explicit permission, run `render` in the same directory and edition. The existing ticket and verified master carry over.

An interrupted run reopens a recorded provider ticket and verifies retained media. An ambiguous submission without a ticket stops. An empty terminal provider execution error or a material visual finding can consume one recovery. A second defect holds release even if private drafts exist. See `result.md`, both caption JSON files and the two MP4s in the edition folder. Six sampled frames establish limited visual evidence. The audio checks establish stream presence and signal, not semantic correspondence.

If a second visual review fails validation after its one format correction, `SeriesProducer.ProduceStudio` can use the previously inspected master for private previews. It verifies the original request, provider job, asset and digest again. An unavailable or changed asset prevents delivery. The release hold stays in place.

For recovery from retained masters and model exchanges, `CSWEET_CREATOR_REPLAY_ONLY=1` disables new model calls and requires the existing provider ticket and MP4. Run the same team render command with the original approval and edition. A different recovered outcome goes in `private-previews.md` to preserve the original `result.md`. Keep the retained journal private.

### Legacy manual evidence workflow

`EpisodeJourney.Live_team_from_original_pitch_to_private_channel_previews` is an opt-in, staged test. Set the same reasoning endpoint variables as above and choose a new private directory. Run only this test at each stage. A passing pitch or prepare stage verifies that checkpoint only.

```powershell
$env:CSWEET_CREATOR_LIVE_DIR = Join-Path (Get-Location) 'artifacts/creator-live/my-show'
$env:CSWEET_CREATOR_STAGE = 'pitch'
dotnet test tests/CSweet.CreatorWorkflow.Tests -c Release -m:1 -p:CSweetCreatorRepositoriesRoot=D:\Repositories --filter FullyQualifiedName~Live_team
```

1. Review `pitches.md`. The default concept is a miniature STEM show. Set `CSWEET_CREATOR_BRIEF` and `CSWEET_CREATOR_DATE` (ISO date) before the first run to change it. The journal binds the concept to its original directory.
2. After a human selects an idea, save `selection.json` there with `slateHash` (lowercase SHA-256 of pitches.md), `day` (1–7), `source` (public HTTPS research URL) and `notes` (verified single-line facts up to 800 characters). Source checking is external to the agents. Set `CSWEET_CREATOR_STAGE` to `prepare` and rerun. Each tracked review uses the exact producer packet. The harness relays the finding into at most two revisions and requires clearance before forwarding the brief to Kai. A failed review stops the run. Keep the original evidence and findings. For corrected evidence or changed prompts set `CSWEET_CREATOR_EDITION` to a new integer 2–99 and put the selection in its new `evidence-N` subdirectory.
3. Read `for-approval.md`. Only after the creator approves that exact plan for private production, set `CSWEET_CREATOR_APPROVE` to its lowercase SHA-256 and `CSWEET_CREATOR_STAGE` to `render`. Keep the same edition. Run with a dedicated offline ComfyUI on 127.0.0.1 port 8197 and the H3 weights named in [LocalMediaJourney.cs](LocalMediaJourney.cs). The adapter sends the four approved prompts to a local sequence workflow. The finisher trims the 576 × 1024 source clips and exports a silent 1080 × 1920 master and two captioned previews. Review the rendered frames for factual and visual fidelity before any use.

The live test uses port 8197 by default. Set `CSWEET_CREATOR_MEDIA_PORT` to `8188` for an existing local ComfyUI worker. Keep the chosen port on resume. The ordinary geometry runner excludes this test even if a previous shell left live settings in place.

For a confirmed terminal failure on the isolated worker, preserve the job ID, status and output count from its history in `provider-failure.json` (fields `job`, `status`, `outputs`). One retry requires status `error`, zero outputs and `CSWEET_CREATOR_RETRY_FAILED_JOB` equal to that job ID. If the retry worker exits, independently verify termination and an empty output directory before failover. Only then set `CSWEET_CREATOR_EXITED_JOB` to the retry job ID and select the alternate local worker. The same approval and exact graph are required. Never clear markers to force another submission.

If the last two clips lose the subject when generated separately, set `CSWEET_CREATOR_CONTINUITY` to an exact, nonempty subject description copied from the approved opening shot. Rerun on the same worker while its original outputs are still available. This optional pass renders only shots three and four with that shared context. The harness keeps the original media intact and stores this pair's master and captioned previews under `continuity`. For a persistent jump into the final shot, `CSWEET_CREATOR_END_MOTION` can supply the exact motion described in the approved notes. With the same continuity setting, this uses the last displayed frame of shot three as the first frame of shot four. It keeps both earlier versions and writes the final pass under `continuity/match`. A new script or storyboard needs fresh review and approval.

The journal contains private agent outputs. Keep it out of source control. The isolated broker replays recorded model answers keyed by their requests, keeps the provider job ID and refuses blind retries after ambiguous submissions. Check the worker history if a submission was interrupted. The harness relays owner-authorized messages and the same media bytes between isolated conversations. The test does not authorize release, access social accounts or add autonomous cross-chat forwarding to installed agents.

## Operating a real pilot

After approved releases, install the two service providers in the business and bind their capabilities when installing the producer. Configure the agents' reasoning models. Enable a local seeded video workflow with duration control and a video edit operation with timed captions and bottom inset support. Import the optional .csdt through Settings → Plugins. Inspect the appropriate sources and finished visuals with a qualified educator.

The human CEO begins a private producer conversation with `Week | Pocket Lab | 2027-01-04 | Geometry for children and teachers`. Select one pitch with `Script DAY | source URL | verified facts`. Send `Review CODE | exact employee name` to share that script with the reviewer. Retrieve the result with `Show CODE`. A revision request blocks production. On clearance use `Brief CODE` with Kai, review and approve Kai's storyboard, then attach the reviewed master to `Finish CODE | educator findings`. Alternatively use `Render CODE | educator findings` and inspect the producer's master before Finish. Each final video requires its own fresh `Approve CODE youtube | @handle | review note` or TikTok equivalent. This creates a checklist. The owner publishes in each app and can record unverified links with Posted. See the producer repository's README for complete commands and recovery.

## Earlier manual workflow verification record

The workflow regression run passed 12 scripted cases and two live model cases. The separate opt-in episode passed with live generation and private previews. Each workflow row below represents one AgentHarness case.

| Cross-repository case | Observed result |
| --- | --- |
| `Concept_to_completed_video_via_editorial_review_Kai_and_both_channels` | One leased review, approved storyboard, delivered master, two decoded videos, matching checklists, simulated receipts and private follow-up. |
| `Independent_review_binds_the_script_and_requires_a_new_production_decision` | A lost delegation response recovered without a second assignment or early render. |
| `Editorial_correction_blocks_all_media_and_cannot_authorize_the_revision` | The actual correction went back to the producer and the replacement needed its own leased review. |
| `Changed_caption_or_mismatched_TikTok_handoff_fails_before_effect` | Substituted caption text and an account change were rejected. A corrected service response recovered. |
| `Produced_recipes_export_two_distinct_vertical_cuts_with_real_ffmpeg` | Producer-only master path rendered both tracks with separate file hashes. |
| `Week_to_two_manual_releases_and_private_followup_survives_redelivery` | Replays retained a single master and exactly two release checklists. |
| `Producer_brief_reaches_Kai_and_only_an_owner_approved_board_queues_once` | The exact brief reached Kai. An invalid code queued nothing. One approval and replay queued a single job with all four correct branch prompts. |
| `Unconfirmed_submission_stops_after_one_retry_and_can_be_revised` | Exactly two attempts, one hold and no accepted jobs. |
| `Lost_authority_or_forged_event_cannot_render_or_deliver` | No unauthorized effect. Restored access allowed one delivery. |
| `Changed_script_revokes_both_cuts_and_stale_decisions` | Old approvals and receipts failed after revision. |
| `Invalid_model_gets_one_correction_and_unsupported_editor_stays_private` | Invalid model output was bounded and an unsupported operation produced no job. |
| `Approval_sent_before_preview_cannot_be_replayed_to_release` | Only a fresh decision created a checklist. |
| `Live_team_from_original_pitch_to_private_channel_previews` | The producer proposed seven pitches. After a real selection, the reviewer checked the chosen script and Kai produced a storyboard. With explicit creator approval, a local H3 render went through the real finisher and both deliveries were verified. |
| `Live_editorial_prompt_produces_reviewable_slate_and_script` | The live model produced a valid slate, script and private follow-up. |
| `Live_reviewer_judgment_is_bound_to_the_delegated_script` | The live reviewer returned a decision for the exact delegated packet. |

| Repository-local AgentHarness case | Cases passed | Observed result |
| --- | ---: | --- |
| `Unreviewed_or_changed_script_never_exposes_artist_brief` | 1 | The producer required a current decision across fresh hosts. |
| `Only_a_sourced_packet_from_an_independent_coordinator_is_accepted` | 2 | The reviewer accepted a scoped packet and declined an unrelated instruction once each. |
| `Oversize_finding_is_corrected_once_and_survives_execution_replay` | 1 | One corrected finding survived delivery to a fresh host. |
| `Caption_track_preserves_words_boundaries_and_timing` | 1 | The media service preserved words and cue times. |
| `Invalid_track_yields_no_cues` | 3 | Long words, control characters and unsupported durations failed. |
| `Only_adult_reviewed_files_get_a_manual_handoff` | 4 | One adult handoff succeeded. Invalid audience, digest and account were refused. |

The focused platform tests include `Creator_tools_match_the_optional_producer_contract_and_leave_documents_after_removal`. It checks all four executable manifests, installs the document package, opens all three views, removes them and verifies the underlying documents survive.
