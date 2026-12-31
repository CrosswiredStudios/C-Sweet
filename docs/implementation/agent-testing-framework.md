# Standalone agent testing framework

The SDK provides `AgentTestRuntime` and the standalone `AgentTestHost` dispatcher. This plan tracks the testing package, authoring templates and CI adoption.

An author working in a single agent checkout should be able to start at the callback that failed, make an edit, and rerun the scenario with `dotnet test`. A new agent author should be able to develop a flow the same way before installing the agent in C-Sweet. Both workflows use the real agent and assert its observable result.

## Test a planning handoff

Run `FreshTeamSprintJourneyTests.Recovered_story_admission_wakes_the_same_task_and_leases_once_after_restart`
with Producer 6.24.19 or later. Set `CSweetGameProducerRepositoryRoot` to the matching checkout when
the default sibling is older. The two cases retain Victor's Story and an earlier escalation, then exercise
Marcus's answer before and after Gabriel defers the task. Each requires one new availability event for
the original task, replays that event after restart and checks the assigned engineer's lease.
The decision options are scripted. The agents, decision broker, dependency reconciliation and outbox
use their production code. The test uses the in-memory database and does not measure live queue latency.

The Neon Breaker first-story regression runs in `CSweet.GameRoleWorkflow.Tests` with
`--filter FullyQualifiedName~Neon_Breaker_ticket_lookup_and_estimation_reach_Adrians_scaffold_lease`.
It replays a synthetic seven-ticket Story on an isolated board. Set `CSWEET_NEON_BREAKER_FIXTURE` to a local capture to exercise a retained Story offline. It seeds the planning judgments
upstream of ticket review, reproduces a summary-only citation, and advances ticket revisions after Adrian first
estimates them. It checks that Adrian cannot claim work before activation and gets the scaffold lease after restart.
The separate `ProjectHealthTests.Neon_Breaker_only_a_final_specialist_return_for_the_exact_failed_request_resolves_its_incident`
cases exercise recovery reporting independently of sprint admission.

Two opt-in model tests exercise the detailed Producer review, initial owner estimate and prerequisite reassessment.
Select one by name. `Neon_Breaker_live_Qwen_ticket_lookup_and_estimation_reach_Adrians_scaffold_lease` sends the
selected fixture to the configured provider. Leave the fixture override unset for synthetic data. `Synthetic_counter_live_Qwen_ticket_lookup_and_estimation_reach_the_first_lease`
uses an invented two-ticket example and never reads the retained fixture. Set `CSWEET_NEON_BREAKER_MODE=live`,
`CSWEET_NEON_BREAKER_URL`, `CSWEET_NEON_BREAKER_MODEL` and `CSWEET_NEON_BREAKER_OUTPUT_TOKENS` for the selected test.

To exercise Gabriel's judgment on the Prism Breaker browser-floor incident, run the game-role workflow suite with
`--filter FullyQualifiedName~Prism_Breaker_live_Producer_reviews_the_browser_observation_source`.
Set `CSWEET_BROWSER_FLOOR_MODE=live` and the existing checkpoint settings `CSWEET_STACK_CHECKPOINT_URL`,
`CSWEET_STACK_CHECKPOINT_MODEL`, and `CSWEET_STACK_CHECKPOINT_OUTPUT_TOKENS`. For an authenticated endpoint,
`CSWEET_STACK_CHECKPOINT_KEY_VARIABLE` names the environment variable containing its key.
Each case replays a fixed technical draft through Victor's callback and sends Gabriel's admission prompt to the provider.
Two cases expect a revision request for missing browser evidence. The control expects publication with the QA dependency intact.
The companion deterministic sprint-start cases exercise the platform's preflight and dispatch rules.
For browser version-floor reports, `BrowserObservationPreflight` matches the measurement in the report brief
to an acceptance criterion on a direct prerequisite. Keep the measurement wording when assigning it to QA.
A completed prerequisite must also have evidence that dispatch can deliver to the report author.

To compare revision strategies against an identical return, set `CSWEET_NEON_CHECKPOINT_RETURNED_TRIAL` to the original trial directory and `CSWEET_NEON_CHECKPOINT_SEED_INDEX` to its starting index. Use a new results directory. The harness reconstructs Victor’s proposal through the callbacks, compares the complete ticket graph, criteria and briefs with the recorded proposal, then replays Gabriel’s original rejection. Comparison accounts for criterion keys derived from each isolated package digest. Replacement decisions, routing, new briefs and subsequent admission decisions use live inference. Exclude the recorded prefix when counting calls.

`CSWEET_NEON_CHECKPOINT_RESUME_CALL` can select a later admission or dependency-routing call in that transcript. The harness checks prior returns before replay, verifies the complete draft at a resumed admission or the leaves, candidate edges and checks at a resumed routing decision, then uses live inference for that call and subsequent decisions.

`Neon_Cascade_split_preserves_every_unchanged_direct_dependency_on_publication` replays the 72-ticket draft, its two recorded splits and the old routing reply that dropped a prerequisite. It checks the inputs Victor can edit and compares every direct edge between unchanged tickets on Gabriel’s published 75-ticket test board against the original graph.

The Neon Cascade regressions also cover recovery of a 44-ticket index after restart and a 72-ticket review in which the model miscounted unchanged tickets. Use `FullyQualifiedName~Neon_Cascade&Category=AgentHarness` to run all deterministic cases. For a fresh live review of a recorded Victor revision, set `CSWEET_NEON_CHECKPOINT_SEED_INDEX` to its reply file. This starts at the revised index and generates new boundary decisions, routing and briefs. Use a fresh results directory and leave the retained-reply settings unset.

Run `dotnet test tests/CSweet.GameRoleWorkflow.Tests --filter FullyQualifiedName~Neon_Cascade_segmentation` to replay the six-task draft that bundled startup, rendering and audio. Both cases replay the historical blanket approval, exercise Gabriel’s return of a bundled ticket, and follow Victor’s revised dependency graph to publication. One case also requires a dependency correction. [Neon Cascade planning history](run-reviews/neon-cascade-task-planning-2026-11-29.md)

For a live trial, select `FullyQualifiedName~Neon_Cascade_live_segmentation_and_admission` and set `CSWEET_NEON_CHECKPOINT_MODE=live`. Supply the provider's OpenAI-compatible API base URL, model ID, output-token ceiling and a fresh local results directory through `CSWEET_NEON_CHECKPOINT_URL`, `_MODEL`, `_OUTPUT_TOKENS` and `_RESULTS` (all with the same prefix). The harness replays the recorded six-task index. The provider handles Victor’s outcome inventory, dependency and evidence routing, implementation briefs, Gabriel’s admission decision, and any requested revisions. Success requires the reviewed tasks to appear on the isolated board. The trial directory retains the requests, responses and published ticket identities. Earlier roadmap decisions and staffing are fixtures. To resume an interrupted trial, `_RETAINED_TECHNICAL` may point to captured technical replies from the same checkpoint. Reuse requires the same model, generation settings, schema and messages after rebinding isolated-board GUIDs. At a returned revision, `_RETAINED_REVISION` selects the source trial’s accepted Victor revision call ordinal. This checkpoint requires every frozen technical reply through handoff. It matches the scope, graph, routes and complete brief pages while excluding the already-consumed parent coordination. The outcome records the source and reuse count. Gabriel’s decisions and all subsequent revisions use live calls. A blocked proposal can end the trial before Gabriel receives it.

Run `FreshTeamSprintJourneyTests.Planning_question_routes_to_the_team_or_to_one_owner_according_to_the_selected_action` in `CSweet.GameRoleWorkflow.Tests`. The Producer submits the original question through C-Sweet's decision broker. The Director's real event handler records direction, the technical lead receives it, and the engineer estimates and claims the first sprint task. The second case selects a change to an accepted requirement and checks the owner card and the recorded human answer after a late recovery attempt.

From the Director checkout, run `dotnet test -c Release --filter FullyQualifiedName~PlanningContextRecoveryTests`. The fixture `prism-planning-capacity.json` contains the original alternatives and final model reply. The same dispatcher accepts a prose question with no private payload. Set `CSWEET_REVIEW_MODEL_URL` and `CSWEET_REVIEW_MODEL` to include the local-model paraphrase and option-order check.

## Test Victor’s technical review

`Glimmer_observations_review_one_capture_and_every_interpretation` checks six and seven copies of one large capture under different Markdown names. It measures provider calls, checks every document's claims, preserves a failing measurement and replays each result on a fresh host. `Repeat_review_prioritizes_only_the_current_comparison_and_detects_regression` exercises valid, stale and malformed comparisons and reintroduces the defect. With the model variables below, `Live_review_rejects_a_defect_and_accepts_the_correction_with_repeated_records` runs the production prompts on a synthetic audio defect and repair.

In the game workflow suite, `Parallel_publications_check_the_current_Story_before_review_and_return_only_the_conflicting_author` exercises publication, queuing, rechecking and author recovery. Its late-conflict case passes the replacement assignment to Victor and checks that a large record leaves room for the corrected source.

From the Technical Director checkout, run the real `work.execution.run` capability with a simulated repository, operating-state store, and inference provider.

```powershell
dotnet test -c Release --filter FullyQualifiedName~TechnicalReviewHarnessTests --logger "console;verbosity=detailed"
```

`PrismBreakReworkAndRestartReuseOnlyUnchangedFileEvidence` generates a 12-file, 226,533-character patch. It checks a defect, a one-file fix, redelivery after replacing Victor, and reintroduction of the defect. It reports file calls, candidate decisions, and model input message characters. The related cases vary the target, planning, validation receipts, and patch integrity. `OversizedReviewNotesStillReachAnEvidenceBoundDecision` checks both verdicts with more than 128,000 characters of reviewer notes. `CrossFileEvidenceCanClearAMisattributedFinding` replays an actual model finding about the wrong file.

For a model-quality check, set `CSWEET_REVIEW_MODEL_URL` to your local OpenAI-compatible API base URL (including `/v1`) and `CSWEET_REVIEW_MODEL` to its served model ID. Run the same command. `LocalModelReviewsSuspendedAndRunningAudio` sends the real reviewer’s prompts and schema for two synthetic source files to that endpoint, with a 4,096-token output allowance per call. It checks the reason and location of rejection, verifies that the correction passes, and reports provider input and output tokens. Scripted scenarios remain available offline. Both paths use an in-memory broker and Git fixture.

`TechnicalReviewPatch` in the agent SDK checks the published SHA-256 over every transport page. `BranchDiffTechnicalReview` inspects file sections, compacts long sets of observations and reconciles outstanding findings against the current requirements and validation receipts. `DeliveryTaskTechnicalReview` binds stored evidence to the task, reviewer, target and planning scope. Exact replay reauthorizes the inputs before returning a retained decision. A changed file invalidates its sections. A changed receipt requires a new candidate decision. If the current requirements, receipts and findings exceed the final evidence budget, Victor reports a review-processing blocker.

## Run Victor's stack decision against a specific model

This checkpoint starts with an accepted pitch, a staffed team, an empty board and a pending Producer planning wake. It runs in memory with the real Technical Director and Producer. It needs the workflow suite and its source-repository dependencies. No C-Sweet instance or database service is needed.

From a C-Sweet checkout, run the following PowerShell command with your OpenAI-compatible API base URL and the model ID served there.

```powershell
./scripts/Test-VictorStackCheckpoint.ps1 -BaseUrl 'http://localhost:8000/v1' -Model 'your-model-id'
```

If you keep the Director repository elsewhere, add `-GameDirectorRepositoryRoot <path>` or set `CSWEET_GAME_DIRECTOR_REPOSITORY`. Use `-SourceRepositoriesRoot` for a different parent directory for the other agents. For an authenticated endpoint, pass `-ApiKeyVariable MY_MODEL_KEY` with the key already set in that environment variable. The fixture uses a 4,096-token output budget by default. Use `-MaxOutputTokens` to match the installation under investigation.

The [starting fixture](../../tests/CSweet.GameRoleWorkflow.Tests/Checkpoints/victor-stack.json) contains the accepted pitch and its observable outcome. Copy it, edit those two fields and pass `-Checkpoint <file>`. Use `-NoBuild` when changing the fixture, model or endpoint. Omit it after editing agent or harness code. Each invocation creates fresh platform state so a previously accepted stack decision cannot satisfy the next trial.

Only Victor's `project_technical_choice` request goes to the selected endpoint. The test uses the app's `PlatformLlmCapabilityHandler` and provider factory, so the structured schema, fixture employee identity, workspace instructions and installation output budget go through the production code. Other model judgments are scripted. The output shows the generated choice, inference time, and the assigned setup ticket that Gabriel published. The assertion checks the accepted stack and setup against that ticket. It allows different engines to pass. One invocation reports one trial. The ordinary `Category=AgentHarness` run exercises the handoff offline.

Each trial allows one generation. If Victor requests a correction, the test fails and includes the first reply in its output. The test result and reply are also saved in `artifacts/TestResults/victor-stack-*.trx` in the checkout that ran it.

This pilot covers the accepted-pitch checkpoint in the game workflow suite. Capturing an arbitrary running company and selecting other live steps are separate roadmap items.

## Evolving the harness

Change or rearchitect the harness when that improves fidelity, reuse or failure diagnosis. Keep the production callback and its tools under test. Preserve the sending agent’s actual output, authorized platform reads, independent verification, restart over retained state and checks on the count and identity of durable effects. Exercise a substitute implementation through the same contract. Keep deterministic failure injection separate from live model decisions and identify which parts of a journey use fixtures.

When changing a runner, demonstrate that it catches the original failure and rejects missing, duplicated or skipped cases. Keep the attempt budget and success criteria visible. The [orchestration baseline](features/work-management/orchestration-baseline.md) describes the live checks and offline report validation.

## Regression coverage for flow fixes

`FreshTeamSprintJourneyTests.Adrian_startup_PR_is_reviewed_against_its_six_published_criteria` uses Adrian’s recorded startup brief, six acceptance criteria, five roadmap goals, and Victor’s original eleven-row reply. It checks Gabriel’s published ticket and passes it to Victor’s technical-review callback. Its five cases cover publication, first-pass approval, a legacy ticket with the five goals still attached, a startup defect, and a missing Chromium receipt. The Git candidate, receipts, and inference provider are simulated.

`FreshTeamSprintJourneyTests.Prism_Breaker_first_epic_assigns_only_the_approved_baseline_to_Adrian` replays Victor's recorded PixiJS stack choice and setup notes. One case plans from scratch. Two cases give Gabriel the original conflicting criterion and follow his revision request back to Victor, including a review that names the draft correction without a candidate index. Each checks the first Story’s playable outcome, clean restore and explicit effects exclusions on the published ticket, then verifies that Adrian claims it once across restart.

The conflicting-draft replay returns the model's `refine` action and counts coordination sessions so a second consultation fails the test. `Certified_build_wakes_Gabriels_retained_draft_before_the_timer` follows Victor's resource request through fulfillment. It covers a stable wait, changing resource facts, and certification immediately before Gabriel saves his wait. The harness delivers C-Sweet's targeted outbox event after restarting the agents and checks that planning reaches one engineer claim before the fallback timer. Both journeys use scripted model answers.

The Qwen Studios regression, `Qwen_estimate_resumes_on_QA_hire_and_preserves_the_owner_offer`, runs the recorded legacy 13-point estimate through Gabriel. It covers QA joining on either side of the defer, one first-attempt engineer claim across restart, and a confirmed impediment that waits for the manager's decision. To run Gabriel's risk assessment against a local model, set `CSWEET_RISK_CHECKPOINT_URL`, `CSWEET_RISK_CHECKPOINT_MODEL` and `CSWEET_RISK_CHECKPOINT_OUTPUT_TOKENS`, then run the test by name. The other model judgments stay scripted.

The Qwen Studios saved-hold regression starts with the existing Ready ticket in a planned sprint, Gabriel's two deferred estimation cards, and the recorded manager decision and follow-through. It exercises a normal due wake, explicit scheduling holds, rejected preflight, and supersession during preflight. To run the scheduling judgment with a local provider, set `CSWEET_HOLD_CHECKPOINT_URL`, `CSWEET_HOLD_CHECKPOINT_MODEL` and `CSWEET_HOLD_CHECKPOINT_OUTPUT_TOKENS`, then run `dotnet test tests/CSweet.GameRoleWorkflow.Tests -c Release --filter FullyQualifiedName~Qwen_saved_hold`. Other model responses use fixtures. [Harness and control cases](../../tests/CSweet.GameRoleWorkflow.Tests/QwenSavedHoldTests.cs)

`Assigned_engineer_schedules_the_full_estimate_without_a_calendar_allocation` exercises a hired engineer with no calendar allocation. The legacy case replays Adrian's saved 21-point estimate and zero offer. The current case verifies that the full estimate reaches older clients as available points. Both go through normal preflight and claim one ticket across restart. Set `CSWEET_ASSIGNED_CHECKPOINT_URL`, `CSWEET_ASSIGNED_CHECKPOINT_MODEL` and `CSWEET_ASSIGNED_CHECKPOINT_OUTPUT_TOKENS` to run the legacy blocker assessment and current effort estimate through a local provider. [Harness](../../tests/CSweet.GameRoleWorkflow.Tests/AssignedAgentEstimateTests.cs)

Every agent-flow fix ships with an accompanying `AgentTestHost` regression. The rule applies to the contributor or AI copilot working on the fix, including when the code change belongs to Headquarters. Reproduce the failing delivery through the SDK dispatcher, script only inputs outside the behavior under test, then drive the receiving agent or platform service until its observable effect is recorded. Keep an ordinary scheduled wake distinguishable from an operator retry. For a restart, keep the platform state, replace the agent instance and redeliver the original event ID.

`FreshTeamSprintJourneyTests` in `tests/CSweet.GameRoleWorkflow.Tests` exercises this boundary for game planning. It starts with a staffed team and an accepted pitch on an empty board. The two cases use scripted technical judgments for different game mechanics and follow the selected stack into the published setup ticket, the active sprint and the assigned engineer's inbox lease. Run both with `dotnet test tests/CSweet.GameRoleWorkflow.Tests -c Release --filter FullyQualifiedName~FreshTeamSprintJourneyTests`. Use the same sibling checkout paths as `scripts/Test-GameStudioWorkflow.ps1`. The Prism Break recovery cases also load the sibling `CSweet.Agent.SoftwareDeveloper` checkout. They start Daniel with his own manifest, interrupt the same command twice, and verify Gabriel sends him one checkpoint-bound repair after a stage-stopped wake or an explicit retry.

## Implementation status

SDK `5.42.0` introduced the shared dispatcher, standalone host and revision-aware operating-state fixture. The Producer pilot covers Brickstorm recovery across restart and duplicate delivery. The Director pilot exercises pitch review from a standalone clone with the packed dependencies. [SDK pull request](https://github.com/CrosswiredStudios/CSweet.Agent.Sdk/pull/12) · [Producer pull request](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/7) · [Director pull request](https://github.com/CrosswiredStudios/CSweet.Agent.Director.VideoGame/pull/12)

The Director pilot measured 3.18 seconds at p95 across 20 warm edits, within the 15-second target. Shared operating state reduced scenario setup from 69 to 52 lines, leaving 22 lines above budget. The original author was familiar with the harness. Independent onboarding, automatic discovery by Codex and Claude Code, and the required CI check are still open. [Pilot measurements](https://github.com/CrosswiredStudios/CSweet.Agent.Director.VideoGame/blob/a566461bde2c0e34eb058d11e3814b999c42856e/docs/pitch-review-harness-pilot.md)

SDK `5.47.0` introduced the evaluation layer. `AgentTestRuntime.Calls` journals attempted
capability calls, including rejections. `AgentEvaluation` checks expected platform calls with
Microsoft Agent Framework's `LocalEvaluator`. `CriterionEvaluator` judges plain-language
criteria with verified quotes. `TestModelEndpoint` configures the agent model and judge
independently. `EvaluationTrials` reports behavior, provider and judge outcomes. See the SDK's
`docs/testing-and-release.md` and [the framework adoption notes](agent-framework-1.28-adoption.md).

The [evaluation rollout plan](agent-performance/01-testing-harness.md) proposes the first
workflow comparisons, calibration cases and release reports. It also explains how to keep
failed assertions distinct from provider errors and verify accepted effects after redelivery.

## First release

| Owner | Deliverable | Acceptance evidence |
|---|---|---|
| SDK | Share the delivery switch and callback routing from `AgentRuntimeWorker<TAgent>` with the test host. Cover configuration, calendar, attention, coordination answer validation and submission, and personal-work draining. Preserve existing `AgentTestRuntime` callers. | Worker and host route the same fixture through the same SDK code. An invalid coordination answer produces no submission. Duplicate delivery of an accepted answer leaves one stored turn. The production worker owns leases, renewals and reconnects. |
| SDK testing package | Ship `CSweet.Agent.Testing` as a separate public NuGet package from the SDK repository. Support a seeded callback, a fresh agent instance over retained fixture state, scripted streaming model responses, and a journal of attempted calls, accepted effects, progress and rejections. | A test identifies the first relevant mismatch. An unconfigured fixture capability fails the scenario even if the agent catches the exception. An explicitly configured platform denial exercises the agent's recovery path. |
| Headquarters and SDK | Share effective model request construction and provider adaptation. Compare outgoing messages, instructions, tools, schema, parameters and returned chunks at a recording HTTP transport. Headquarters resolves authorization and production context. | A named generation can use an explicitly selected OpenAI-compatible profile while the rest stay scripted. Give the Producer adaptive-review call site a stable invocation kind. A missing match fails the run. |
| Producer and Director | The Producer maintainer reconstructs the November 17 Brickstorm checkpoint, marks reconstructed fields, and scripts the blocked Technical Director response. The Director maintainer authors a pitch-review scenario using the same package. Start shared fixtures with operating-state reads and writes, artifact and roster reads, and one coordination session. | The affected Producer revision reproduces the stall. The fix schedules a fresh generation attempt, and redelivery of that attempt creates one session. The Director scenario runs from a standalone checkout with packed dependencies. |
| Evaluation tooling | Configure the model under test and judge independently by endpoint, credential reference, model and parameters. Support one live run by default and explicit repeated trials. Use deterministic state assertions first and an optional plain-language criterion evaluator with human-labeled examples. | Each live trial starts from fresh state. Report passes, behavioral failures, provider errors and judge errors. Verify quoted evidence against the emitted text and allow a missing-evidence result for an omission. Cache validated verdicts by text, facts, criterion, evaluator version and judge settings. |

## Testing ownership and specialist holds

`Partial_document_return_preserves_the_review_until_both_owners_are_reconciled` drives the stopped
document callback with each of the two incomplete assignments. Test direct amendments against
`WorkDeliveryService.ReturnReviewCriteriaAsync` as well. Until all exact linked failures are
accounted for, preserve the document, its review attempt and the open issues. Verify a single
review lease on the retained submission after a valid correction and restart.

In `Second_checkout_stop_requires_confirmed_scope_before_the_last_QA_lease`, retain the specialist's
actual turn. Check the manager's callback and the platform retry command independently. A hold or
outstanding prerequisite must stop both paths, even with another retry key. In the reconfirmation
case, replace the worker, collect a new observation and require the specialist to see it before
retrying. The live test must find a positive recommendation on the session associated with the
single accepted retry. A lease alone is insufficient evidence.

## Testing runtime checks and repeated assessments

Use `AgentTestHost.ActivateAsync` for a worker that reports a tool check before handling work.
`FreshTeamSprintJourneyTests.Second_checkout_stop_requires_confirmed_scope_before_the_last_QA_lease`
passes the QA activation result through `PluginOperationsCapabilityHandler` and
`RuntimeCheckProjection.ApplyAsync`. The negative cases cover a failed check, worker shutdown
after the decision, superseded scope, a hold and an exhausted attempt budget. The restart case
requires the assigned worker to claim exactly one lease after duplicate deliveries.

`Live_second_checkout_stop_requires_ticket_scope_and_one_final_lease` runs the packaged browser
script inside the offline Office replay image. The worker loads a fresh local page with a unique title.
The specialist sees the result and the existing ticket evidence. The specialist, manager and decision
owner make their own judgments. The page establishes local browser access only. A separate checkout
test verifies the assigned product obligations.

For an evidence review, reject the first proposed report, then reuse the unchanged measurements.
The QA case `local-vite-final-replay` requires one launch and one reconciliation while allowing a
second independent audit. The SDK test `Evidence_assessment_shares_corrections_and_results_across_callbacks`
covers the durable inference limit. Record model calls separately from browser launches and leases.

## Planning handoffs and regression scenarios

Use Brickstorm for the first Producer regression and keep the Director pitch review as the independent package-adoption test. The November 17 Prism Break run adds a different failure. After a manual retry, Victor returned a validated Story at 21:42:44 UTC. Gabriel acknowledged it, read an older wait assessment, and deferred again at 21:42:52. The export records an earlier CEO escalation and the later manual retry. The timing of any earlier automatic retry needs a durable scheduling receipt. [Prism Break event snapshot](run-reviews/qwen-games-prism-break-ea3b1a6d-2026-11-17.events.json)

Ship the two first-release scenarios above. Next, prioritize the failed and recovered Story cases below. Schedule the reporting, staffing and page-correction cases as those behaviors change. Each test delivers the real callback for one actor against a scripted counterpart. Seed its own checkpoint and the session, card, roster, board or artifact revisions that actor can read. Between deliveries, change a record or deliver an older wake. Record which actor made each call, which revision supported its decision, who owns the next action, and what was accepted.

| Scenario | Change between deliveries | Observable result |
|---|---|---|
| Brickstorm roadmap recovery | The Technical Director session ends with a generation failure. The Producer has retry budget. Restart the Producer after its card is deferred and deliver the eligible wake twice. | The card records the scheduled retry. One new generation attempt is accepted with the diagnostic and a fresh request key. Duplicate delivery of that attempt reuses the key. |
| Failed Story refinement | Fail the request for a specific Story with retry budget remaining. Keep its approved scope and eligibility intact, seed an older wait assessment, restart the Producer and deliver the due wake twice. | The Technical Director receives one new request for that Story with the prior diagnostic and a fresh idempotency key. The duplicate wake creates no second session. Already admitted Stories keep their board identities. |
| Prism Break Story recovery | Seed a valid earlier wait, then complete the same scoped session with a newer, validated Story artifact. Deliver the completion and an older wake. In a control case, keep a binding hold on that Story in force. | The Producer re-reads the session and reassesses the exact revision. With prerequisites satisfied it admits the Story once. With the current hold it retains the draft and records the specific dependency. A reply from a different session cannot release the hold. |
| Recovery reporting | Present the same specialist failure to the reporting actor in two fixtures. One has a confirmed retry and due time. The other has exhausted its budget and a current blocker with a named owner. | The first produces recovery status with the recorded next action. The second routes an actionable blocker to its owner once. A counter or a specialist's suggestion to escalate is insufficient evidence that a retry was scheduled or that a CEO decision is due. |
| Staffing during ownership review | Complete a hire after a review began. In a second case add a genuine conflict between two approved requirements affecting one Epic. Redeliver the earlier review wake. | Current roster facts resolve the staffing question. The ordinary gap may be tracked while eligible work proceeds. The binding conflict holds its affected scope, and independent work can still advance. |
| Technical Director page correction | Script a page with several uncited entries, then a reply that fixes one problem and introduces another. Exercise exhaustion and a corrected response. | The correction identifies the rule and affected entries that can be checked together. Later prompts retain applicable earlier corrections. Accepted pages survive retry. Exhaustion returns the failed page and useful diagnostic to the requester. An invalid page cannot produce a completed roadmap. |

The Producer already records a failure reason and increments `StoryRetries` in `RetryStory`. The next adaptive pass can still ask the model to select work. Drive the due wake through the public callback and assert the accepted coordination request. That distinguishes recovery of the failed Story from both roadmap regeneration and admission of a Story already returned.

The page-correction scenario builds on `ValidateCommitments`, `ReadPlanningPageAsync`, `AdaptiveRoadmapTests` and `PlanningPagesTests`. Technical Director 6.13.3 already has specific task-list diagnostics. Use focused validator tests for individual rules and one public callback scenario for the correction and handoff. Malformed JSON can prevent field-level checks. Test the errors the validator can actually identify at that point.

### Project state and later coverage

Use phase names to organize game-planning fixtures. For a retry, read the current card and coordination session. For publication, verify the accepted board items against the source revision. A project can be refining one Story while another awaits staffing. A single project-wide stage would discard that distinction. Exercise existing authorized reads first. If an actor cannot discover a fact it needs, record the actor, missing fact, authoritative source and revision. Evaluate a scoped read-only projection against that gap in a separate platform design. Execution continues to require the current grant and claim. `ProjectHealthReader` and `ProjectHealthService.IncidentRequiresOwnerInputAsync` already distinguish some active recovery from requests for owner input. [Project health and owner action](features/producer-project-health.md)

After the pilots, seed an already-published Story and exercise estimation and sprint readiness directly. The Producer's `HandlePersonalTodoAsync` already routes these commitments separately from planning. Keep Shardfall's active-sprint document-review loop as a separate execution scenario. [Planning lifecycle paths](planning-lifecycle-code-trace.md) · [Shardfall execution review](run-reviews/qfn-games-shardfall-sprint-1-flow-2026-11-16.md)

For the upstream brief question, trace one disputed Epic to the approved brief revision and distinguish a requested outcome from a constraint. Brickstorm had 428 numbered sources and 42 commitments. Some rejected entries described manager direction that was absent from the numbered sources. A fixture should preserve both inputs and check which one may support a citation. To evaluate model judgment, hold the fixture and criteria fixed and explicitly select the generation for repeated live trials. The counts alone establish neither scope inflation nor model quality. [Brickstorm incident review](run-reviews/qfn-games-brickstorm-2026-11-17.md)

## Development pipeline for Codex and Claude Code

**User story.** An author asks either coding assistant to implement a flow or fix an agent. Starting in that agent's repository, the assistant discovers how to exercise the behavior, runs the relevant harness scenario, and supplies enough evidence for a reviewer to reproduce the result. The author need not mention the harness in the task prompt.

### Repository instructions and starter project

The SDK maintainer owns the standard verification instructions in `templates/CSweet.Agent.Template/AGENTS.md`, a runnable example test and the authoring guide. Generate a root `CLAUDE.md` that imports the adjacent instructions with `@AGENTS.md`. When adopting an existing repo, merge the verification section into its own `AGENTS.md` and preserve existing Claude-specific guidance around the import. Keep the commands and example available in a standalone checkout. In the C-Sweet contributor guide, point cross-repository work to the affected agent's verification section. [Codex repository instructions](https://developers.openai.com/codex/guides/agents-md/) · [Claude Code project imports](https://code.claude.com/docs/en/memory#share-one-file-with-other-coding-tools)

The verification section should tell contributors when to use the harness, give the repository's exact test command, and link to one small working scenario. Include changes to prompts, callbacks, capability use, handoffs, retries and persisted state. Keep ordinary unit tests for pure logic. Document the fixture location and the explicit live-run command alongside the example.

### Local development and handoff

1. Pick the observable outcome before editing. For an incident, seed the last durable state and retain the failing reply when available. For a new flow, seed the smallest valid starting state and write the expected effect. A provisional capability fixture must identify the contract it assumes.
2. Run the focused scenario against the starting revision and record what failed. Implement the change and rerun the same scenario through the public delivery path. When retries are involved, deliver the wake again and assert the durable effect count.
3. Mark deterministic harness tests with the xUnit trait `[Trait("Category", "AgentHarness")]`. The proposed common command from a generated agent root is `dotnet test --filter "Category=AgentHarness"`. A fully qualified test-name filter selects one scenario during editing. Run the repository's full `dotnet test` suite before handoff. Both commands must work after package restore with Headquarters stopped and model endpoints unavailable.
4. In the PR or handoff, give the scenario name, exact command, result, and durable effect observed. For a fix, include the before-and-after outcome. If execution was blocked, give the command and reason. Record any explicitly requested model or judge run separately from deterministic results.

### Pull requests and releases

Each adopted agent repo gets a PR check named **Agent harness**. Extend the existing read-only PR workflow where available. The pilot entry points are the Producer's `.github/workflows/extension-ci.yml` and the Director's `.github/workflows/ci.yml`. Use the same deterministic test selection as local development and restore pinned released packages with sibling project references disabled. Use the existing exact-version dependency preparation where needed. Run the check on incoming PRs, including changes to prompts, fixtures and instructions. [Agent CI dependency fallback](agent-ci-dependency-fallback.md)

The job writes fresh machine-readable test results for the current revision. It fails on test failure, missing results, or zero executed harness tests, including a filter that selected nothing or a suite whose cases all skipped. Emit the executed count, scenario names and failed assertions. A reviewer checks that the scenario exercises the changed behavior. A nonzero count alone only establishes that tests ran. Endpoint configuration must never enable a live model or judge implicitly in this job.

Make the check required for merge when each repo adopts the harness. Its release workflow must obtain a passing result for the exact revision being packaged, including tag or manual releases. Retain the repo's existing unit tests, self-test, version checks and installed-runtime acceptance. Installed acceptance covers effective grants, broker behavior and the installed package. [SDK testing and release guide](https://github.com/CrosswiredStudios/CSweet.Agent.Sdk/blob/main/docs/testing-and-release.md)

### Rollout and verification

| Stage | Owner and exit condition |
|---|---|
| Package and template | SDK maintainer packs both packages and extends `scripts/verify-authoring-template.ps1` to generate a clean repo, check the instruction import, and execute the example against the packed versions. A deliberately broken assertion fails CI. A run that discovers zero scenarios also fails. |
| Pilot repositories | Producer and Director maintainers adopt the published package and enable the PR and release checks. In separate fresh Codex and Claude Code sessions, give each assistant an ordinary behavioral change without naming the harness. Verify it finds the example, runs the relevant test, and reports the observed outcome. Use local checkouts independent of personal instruction files. |
| Adoption targets | On a named reference machine, target p95 at or below 15 seconds from edit through incremental build and scripted verdict across 20 warm runs. Target 30 minutes and at most 30 nonblank lines of scenario setup for the second maintainer, including custom helpers. Record seed data size separately. Use the pilot measurements above as the baseline for the next maintainer. |
| Existing agent fleet | Inventory maintained agents by repository and SDK version. Track the pinned testing package, first meaningful scenario, instruction files, required PR check, release verification and maintainer. Roll out by repo after the pilots. For Adrian and Daniel, carry shared execution regressions through both suites and run the existing developer-core parity check. |

## Neon Breaker missing QA image

`BrowserRecoveryTests.Neon_Breaker_QA_repairs_only_its_own_missing_image_and_keeps_the_quality_gate` in the video-game QA repository starts at `work.execution.run`. It exercises a QA-authored image request that produced a loopback 404 even though the candidate detector rejected it. The next measurement must run the original assertions against the same build, observe a runner-supplied PNG, and finish without browser errors. Cases include an interrupted repair, redelivery, a detector that misses the image and a missing receipt. A missing product asset still fails.

`image-control.test.cjs` executes the production browser runner in Chromium. The opt-in `Synthetic_missing_image_recovery_uses_the_configured_model` sends only a synthetic ticket through the production prompt. Set `CSWEET_QA_IMAGE_LIVE_URL` to an OpenAI-compatible base URL and `CSWEET_QA_IMAGE_LIVE_MODEL` to the served model name. Setup and final report submission are scripted. The model chooses the recovery tool and the harness verifies its effect. The live test does not read business records.

## Replay a retained correction from an existing hold

`FreshTeamSprintJourneyTests.Saved_hold_requires_two_new_runs_before_acceptance` exercises the startup callback, an additional technical consultation, ordered QA of two originals, the release reviews, and correction reconciliation after restarting the agents. Its five deterministic cases use small fixture archives, scripted model judgments and browser reports. The negative cases cover a technical hold, a changed earlier inventory and reuse of the original QA receipt.

`FreshTeamSprintJourneyTests.Live_saved_hold_reaches_release_acceptance` uses the same workflow with the production prompts. Keep the read-only capture outside source control. Set `CSWEET_RETAINED_CASE` to its folder, `CSWEET_NEON_CHECKPOINT_MODE` to `live` and select the approved model and endpoint with `CSWEET_NEON_CHECKPOINT_MODEL` and `CSWEET_NEON_CHECKPOINT_URL`. Filter the game workflow test project to that exact method. Check that one case ran and none were skipped.

The capture includes `incident.json`, the two original input snapshots (`input26.json` and `input29.json`), and `held29.json`. The latter contains the decided direction, completed session and original reply payload, saved operating states, both verified inventories, earlier stopped execution and prior verification binding. `SavedHoldJourneyTests.cs` maps fixture identities and verifies the exact stored hold key against the reply digest before starting a fresh host. `RetainedCheckoutRunner` requires the isolated browser image and offline package cache. Git promotions and provider receipts use test infrastructure. Observe the distinct checkout IDs and inspect the final assertions after the acceptance line. A failure during reconciliation still fails the journey.

## Replay sprint closeout from a saved board

`BetweenSprintCorrectionTests.Producer_accepts_independent_technical_approval_and_QA_pass_once_after_restart` runs without a capture. It delivers the public manager review callback twice across a restart. The service accepts one resolution after an independent technical approval, QA pass and fresh acceptance.

The two opt-in cases in `SavedSprintJourneyTests.cs` replay the held sprint and the existing successor. Set `CSWEET_CLOSEOUT_CAPTURE` to the absolute path of a private JSON file. Run `Saved_sprint_reconciles_the_full_correction_chain` for scripted estimates. For production inference, set the same `CSWEET_NEON_CHECKPOINT_MODE`, `CSWEET_NEON_CHECKPOINT_MODEL` and `CSWEET_NEON_CHECKPOINT_URL` variables as the saved hold journey. Use an authorized endpoint. Check the result for a pass on each named test.

```powershell
dotnet test tests/CSweet.GameRoleWorkflow.Tests -c Release --filter "FullyQualifiedName~Saved_sprint_reconciles_the_full_correction_chain|FullyQualifiedName~Live_saved_sprint_closes_and_starts_successor" --logger "console;verbosity=detailed"
```

Use a single read-only repeatable-read capture. Keep it outside version control. `FreshTeamSprintPlatform.RestoreCloseoutAsync` loads named entity arrays into an isolated in-memory database. Retain original IDs, status, timestamps, revisions and stored JSON. Include the board and tasks, dependencies and assignments, sprint reports and executions, delivery plans, findings and promotions, reviews and attempts, accepted artifacts and package, project profile, pipeline, project participants, team, decisions and scoped grants. This case expects no separate delivery builds or evaluations.

`PlanningTeam.RestoreCloseout` reads the capture time, active installation identities in `people`, the manager’s operational `states`, unfinished personal `cards`, refinement `sessions` and ordered `turns`. The `wake` array contains the failed periodic review with its source ID, scheduler correlation and capability error. The captured installation used a five-minute period.

The harness restarts the agent between deliveries, advances the saved estimate and readiness timers, and runs the dispatcher. Verify that both original findings resolve, the held sprint gets one completion snapshot, the original successor becomes active and its assigned worker claims the correct stage. Replaying readiness on a fresh host must keep the same execution and plan count without another attempt, model call or lease. The journey stops at pickup. No task output, human decision or production deployment is part of this test.

## Follow-on work

After the pilots, add recorded replay through the first divergence, model comparison across scenarios, and out-of-process support where an agent needs it. Use one existing developer-agent workspace recovery test to establish which filesystem and checkpoint fixtures that work requires.

Inventory retained model-request evidence before implementing capture. Capture is planned for all instance types. In hosted instances the customer enables capture and controls any transfer to C-Sweet. Carry existing content-omission rules into transcripts and exports. Track capture separately from the deterministic pipeline so both new-flow development and incident regression can ship with hand-built fixtures.
