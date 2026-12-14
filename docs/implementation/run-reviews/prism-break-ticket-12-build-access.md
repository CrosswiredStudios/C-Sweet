# A managed project reached QA without a usable build or a way to verify its acceptance criteria

Please trace the project pipeline from delivery planning through task integration and QA dispatch. A project can have a certified provider and authorized agents, yet reach QA with no pipeline proposal, no recorded pipeline decision in the project environment, and acceptance criteria the assigned browser cannot verify. The result was avoidable engineering rework.

**Expected outcome.** Before accepting a verification plan, a qualified agent can identify which revision will be tested, how to obtain it, and whether each required observation is possible. When a build or capability is missing, the responsible owner receives a specific action. Independent QA remains mandatory.

## Reproduction from the live run

- Qwen Games, [Prism Break](https://localhost:7125/organizations/4a8deba9-9744-4be5-b8fc-d12f670dedca/projects/489d288a-4a6a-4a0c-b1ba-7ead0d334f9d?tab=work), Sprint 2, ticket `VG489D288A4A-12`. All times Pacific on December 14, 2026 unless noted. Original [run review](qwen-games-prism-break-4a8deba9-2026-12-13.md).
- The December 13 plan used one repository, release readiness `compute-test` and `build: null`. The Node/TypeScript adapter was certified before planning. It lists Phaser and Babylon recipes. The project uses framework-free Canvas and Vite. Compatibility requires verification.
- At inspection the pipeline migrations were applied. The project had zero pipeline definitions, environments, pipeline runs, delivery builds or QA reservations. No owner activation was available for an existing proposal. The observed failure occurred before artifact transfer. There is no evidence of a failed download from an active pipeline.
- At 08:43 the platform integrated `4a5a857ef663` into the story. QA 5.11.0 tested the source snapshot. The static build passed Chromium smoke checks and 3/3 scenario checks. Both local servers responded HTTP 200. The browser probe targeting the dev server on port 5199 hit `ERR_BLOCKED_BY_CLIENT`. The harness allowed only its own build origin. The required browser observations on dev and preview were incomplete.
- At 08:46 QA reported 3/4 criteria met and explicitly described an environment gap without a product defect. The workflow returned the ticket to engineering. The new verifier initially missed `console.error`, leading to a valid technical rejection at 09:08. A corrected revision passed technical review and QA claimed integrated commit `388d3ef33718` at 09:20:09, still without a reservation.

## Where to investigate

1. **Proposal timing.** In the SDK, `HierarchicalProjectDelivery.PrepareCoreAsync` prefers compute testing for a new game plan with a qualified compute reviewer. Headquarters `WorkDeliveryService.SuggestPipelineAsync` needs a release build specification. Technical Director 6.17.0 `ReconcileBuildsAsync` looks for a completed `governed-merge` before its proposal path. This workflow emitted `task-integration`. Check both new plans and existing plans after an upgrade. Keep release readiness and continuous dev/QA builds separate.
2. **Discovery and assignment.** The installed Technical Director can read and propose pipelines. The Producer can read them. Engineer 4.8.0 has build request/read but lacks `platform.pipeline.read.v1` despite SDK instructions to check pipeline status. QA has `platform.pipeline.qa-artifact.v1`. `ProjectPipelines.ReserveAsync` returns no deployment or wait when there is no active web pipeline. Check what each authorized caller can actually discover and consume.
3. **Verification coverage.** A pinned static ZIP proves what was packaged. It cannot alone prove how `npm run dev` and `npm run preview` serve the app, or establish that the source has no asset loader. `GameQaInputWorkspace.PrepareAsync` selects deployment or source. Check how mixed requirements are planned and independently verified on the same revision. Preserve origin isolation.
4. **Routing.** `GameQaExecution.RequiresDecision` requires every validation to succeed. The blocked probe had exit code 1. `DeliveryReport` can turn an unsuccessful report with no findings into a finding using the summary. Distinguish a tooling failure from a failed product assertion using structured evidence. Never waive missing evidence or suppress genuine defects.

## Acceptance tests

- Exercise a new compute-test plan and an upgraded active plan through public callbacks. A compatible provider yields one proposal for owner review, or a specific explanation and named next owner. Respect paused pipelines and explicit source-only decisions. No silent activation or replay of old merges.
- With owner approval, a managed story integration queues one build for the exact commit. QA receives and verifies the matching digest even after restart or duplicate delivery. An older healthy development build cannot substitute for the candidate. Development advances only for eligible branches.
- An authorized developer can identify the healthy development revision, candidate status and any lag. QA can retrieve only its assigned package. Test missing permissions, absent recipes, failed builds and stale assignments.
- Replay the recorded blocked probe. Route an environment-only gap to the authorized resolver and resume QA on the same candidate after resolution. Assert zero engineering retries for this case. A real console error on a page that still animates must fail independently. Verify both source and served-page obligations or identify the coverage gap before dispatch.

## Separate developer issue

At 08:49:54 Adrian launched Chromium against `about:blank` with `--dump-dom` and `--remote-debugging-port=0`. The command SHA-256 matches the failed operation. `PreparedBrowserRuntime.IsBlankPageDump` misses this flag. The five-minute workspace deadline fired at 08:54:54 and a replacement claimed the retry at 08:56:55. Reuse the bounded startup probe and test this variant in both developer cores. Keep the safety deadline. This timeout occurred during rework and did not cause the original QA return.

At 09:22 the second QA review was still running. This is a read-only incident analysis. No company state, approvals, assignments or installed agents were changed.

## Source changes and recovery verification

The intervention was a code and package change. No operator edited the project, retried a ticket,
granted capabilities, applied a migration to the live instance or installed a package. The following
results are local regression evidence. Prism Break's live recovery remains unobserved.

`PipelineAssessment` and `ProjectPipelineWorker` reconcile a missing decision against the existing
plan. The assigned builder checks the catalog through the SDK. A static Vite project needs the
certified Node TypeScript 1.1.0 recipe and a compatible build script. A missing skill, grant,
provider or recipe leaves a specific action in **Delivery → Pipelines and environments**.
See [rollout and adoption](../project-pipelines.md) for the versions and owner controls.

After rollout, check for a single current proposal or a readiness action. The owner must review
and activate the proposed build. Do not replay integrations. Confirm that a pending review pins
its actual integrated commit and that completed tickets retain their original revisions. If a review
still requires browser observations of development and preview services, the manager must arrange
isolated access to those services or obtain an explicit approved change to the requirements.
A static ZIP alone cannot satisfy those observations. Retry a blocked review on the retained
candidate after resolution. Leave any already completed review intact.

### Local regression evidence

| Scenario | Cases | Observed result |
| --- | ---: | --- |
| `ComputePlanAdoptsOnceWithoutReplayingCompletedWork` | 2 | Draft and upgraded active plans recovered after provider availability. One builder lease, one proposal after redelivery, no preapproval builds and unchanged completion. |
| `RecoveryRespectsDecisionsAndMissingQualityGrants` | 4 | Source-only, paused, proposed and missing QA grant states produced no unauthorized runs or reservations. |
| `PlanningAssessmentProposesOnceAcrossRestart` | 4 | A matching Vite catalog produced one proposal. Paused, unknown and unavailable choices produced none. |
| `BlockedPreviewProbePreservesCandidateForInfrastructureDecision` | 1 | A scripted failed probe with no defect produced a blocked decision with commit evidence and no engineering verdict. |
| `Prism_Breakout_QA_retries_the_console_control_and_delivers_one_verified_verdict` | 2 | A corrected harness could pass. A genuine console error still failed the candidate. |
| `Static_submission_recovers_from_blank_page_dump_and_checks_the_actual_build` | 2 | The game engineer and software developer used bounded browser startup checks with the ephemeral debugging-port option. |

The assessment and routing rules ran deterministically. Model replies were scripted.
Live inference was unavailable. The Vite fixture passed offline production packaging on Node 24.15.0
and npm 11.12.1. Office certification is a separate rollout step.
