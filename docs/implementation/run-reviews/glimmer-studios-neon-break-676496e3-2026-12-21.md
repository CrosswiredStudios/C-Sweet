# Glimmer Studios · Neon Break · December 21, 2026

[Event ledger](glimmer-studios-neon-break-676496e3-2026-12-21.events.json) · [Run index](README.md)

## Sprint 2 observation at 7:48 p.m. Pacific

Organization `676496e3-6fe9-4541-b4a7-4dd230aaf317` began at 3:01 p.m.
Project `1f147b4f-a632-4b4f-82fe-30db718495da` uses the desktop web brief in
message `cf1970c5-9ba0-4d58-9275-9c6e213e4885`. The owner requested a brick breaker
with code-generated graphics, effects and chiptune audio, and excluded profiling and stress
testing. The production brief is accepted at revision `2eb69052-6bcd-419e-8573-b7046617540a`.

The run used Director 0.19.1, Producer 6.36.1, Technical Director 6.27.6,
Engineer 4.12.2 and QA 5.13.1 with `muse-glimmer-1.5`. The roster also included
Chief of Staff 2.22.0 and Creative Director 4.3.2. The installation audit shows
Producer 6.37.0 deployed at 7:47 p.m. The affected Producer recovery methods are unchanged.
The initial observation covers the recorded incident through 7:48 p.m.

Sprint 1 completed the feasibility work. Sprint 2 started at 4:46 p.m. and #13 completed
at 5:03 p.m. Task #14, **Create shared browser scenario harness**, is the only blocked
task. Every remaining sprint item (#15, #16, #17, #20 and #23) directly requires #14.
All five show Ready on the board and Pending in execution. None can start.

## Why four QA reviews failed

Adrian repaired a genuine omission in the first observation record. Victor verified the
measured results for both positive and negative fixtures before integration. The later
QA disagreement persisted across three distinct integrated commits and one unchanged
resubmission. Each QA verdict credited one of two criteria.

- Adrian's final validation ran `node .csweet/browser-scenarios.cjs fixture --record harness-observations.md` successfully.
  His later edits clarified the record's scope and strengthened its regression checks.
- Rohan's final independent review of `348d3159ba172555ad450d17c607b57e2e9e10d0`
  confirmed 4/4 positive fixture checks, correct rejection of 7 against expected 42,
  generation of the measured sections and a stable API. The site root also passed 8/8
  shell checks. The failing comparison paired the fixture record with the root run.
- In QA, `GameQaBrowserTesting.Tool` requires the reserved deployment's `site` directory.
  `GameQaInteractionTesting.ScenarioTool` runs the default entry point.
  `QaScenarioAssessment.Review` compares that run with every active record discovered by
  `BrowserScenarios.ActiveRecords`. It expected `neon-arena-shell` where
  `site/harness-observations.md` recorded `fixture-passing`.
  `ValidateScenarioEvidence` prevents a pass with this mismatch. Text in Markdown cannot
  redirect that run. The same risk applies to other deployments with multiple entry points.

## Where management follow-through stopped

At 6:02 p.m. `WorkReworkPolicy.Evaluate` stopped rework after the baseline and three
consecutive reviews without improvement. Headquarters notified Gabriel. His recovery
callback completed. The last attempt was **Completed** with verdict **failed**, while
its stage became **Blocked**. The attempt ID, stage ID and outcome code all match.

`WorkOrchestrationService.ReadCompletedOutcome` can read that result, but the agent
broker's `WorkManagementCapabilityHandler.ReadLatestOutcome` additionally requires the
disposition to equal the stage status. The Producer's decision facts show the summary,
error and `LatestOutcome: null` for that exact stage. This also affects other completed
reviews stopped by policy. In `DeliveryRecovery.cs`, `EscalateDecisionBlockersAsync`
handles completed `changes_requested` and `rejected` outcomes but omits `failed`.
`ContinueStoppedDecisionAsync` also expects a blocked disposition.

With no structured outcome, `AdaptiveSprintReview.cs` requested planning direction.
Marcus decided at 6:17 p.m. to hold retries, keep the brief and gates intact, and have
Rohan and Victor reconcile the evidence. Gabriel received the decision. The only resulting
coordination asked Victor to review the existing plan. Victor returned unchanged scope.
The decision ID was attached to planning and staffing work, absent from the delivery
recovery card. No QA investigation, specialist reconciliation record or new lease followed.

Gabriel reported that his recovery steps did not apply. Marcus's `VerifyDeliveryAsync`
asked him to recheck and waited for a worker start. Gabriel replied with project status.
The two follow-up cards still waited after restart. The incident report described intended
work. It requested no owner decision.

## Engineering intervention outside the company run

The initial investigation used read-only access. The Headquarters fix remains local.
The two agent releases were published separately from company recovery.

- Headquarters exposes the accepted negative review through
  `WorkManagementCapabilityHandler.ReadLatestOutcome` while retaining the blocked
  stage, attempt identity checks and existing rework budget.
- QA 5.13.2 uses `QaScenarioPlan` to repeat the SDK evaluation at the deployment root
  and at the nested entry points identified by generated records. It checks the build
  digest and compares each contract to the matching evaluation. Changes to the tested
  site or a failed check still prevent acceptance.
- Producer 6.38.0 uses `ReconcileReviewAsync` from the scheduled delivery recovery
  card and stopped-stage callbacks. The matching observation from decision
  `08152a9c-7bf3-4c7d-87b3-ae45ae50d401` supplies the prior direction even though its
  saved outcome is null. QA and technical review receive separate requests. The
  Producer records both assessments on the original ticket and asks for a fresh
  decision. A hold keeps the ticket blocked. An authorized return uses the existing
  managed retry for the same stage, attempt, commit and assignment revision.

## Isolated verification

The test company used the earlier decision shape, retained failed review, assignment
revision 6 and an existing recovery card. The initial live trial had incomplete author
evidence and a technical reply containing unexecuted tool requests. The Director held
the work. The revised handoff includes both commit identities and the validation
commands and results. It requests a correction once if the response contains tool calls.

- `Retained_failed_review_recovers_through_two_investigations_and_one_authorized_lease`
  has four scripted cases covering the public recovery callback, specialist replies, manager decision,
  redelivery and a missed decision event. Scripted authorizations produce one retry,
  one reconciliation comment and one original-author lease. A hold or changed
  assignment produces no lease. The missed-event case also replays the unexecuted
  tool requests from the first live trial and verifies one correction.
- `Live_retained_failed_review_resumes_without_a_manual_retry` ran with
  `muse-glimmer-1.5` in one case for QA, technical advice, the Director's decision and its
  scope check. The initial hold was scripted. The Director authorized one return for
  correction and independent retesting. The assigned engineer claimed the original
  test ticket with its QA findings intact.
- `Browser_QA_uses_the_assigned_VM_with_no_compute_calls_and_redelivery_keeps_one_verdict`
  covers three scripted browser cases. A separate real Chromium run,
  `Generated_record_and_independent_browser_use_the_same_entry_and_digest`, used
  synthetic pages with eight root checks and four fixture checks. The SDK-generated
  record matched the independent fixture evaluation.

The final automated checks passed 72 Headquarters cases, 10 workflow cases,
253 QA cases and 711 Producer cases. The live decision and Chromium cases passed
separately. Eight other opt-in model tests were skipped. Both Linux agent bundles
passed verification and self-tests. Both NuGet packages matched the manifest versions.

## Published releases

[QA 5.13.2](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/releases/tag/v5.13.2)
was published from `d8e9546`, followed by
[Producer 6.38.0](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/releases/tag/v6.38.0)
from `cf7b672`. Both GitHub release and extension workflows passed. Both release
pages listed the expected Linux x64 bundle and matching SHA-256 checksum file.
Publishing did not install either agent, restart Headquarters or retry the ticket.

## Before the update on December 21

At 8:28 p.m. Pacific, the live item remained blocked at quality traversal 5 with
one policy stop and zero retry events on stage `abfe7ed4-7efd-40f0-a0d1-7b2a8c7cf5cf`.
There was no manual retry, state edit, reassignment or product change.

## Deployment and autonomous recovery on December 23

Headquarters recorded deployments of QA 5.13.2 and Producer 6.38.0 at 7:49 a.m.
Pacific. The subsequent actions were the company's own. Gabriel recorded Rohan's
and Victor's assessments on #14. Marcus authorized one return for a site-scoped
record, keeping the fixture separate and independent QA required. Gabriel requested
one retry of the stopped quality stage at 7:58:32. Adrian claimed the original
ticket at 7:59:14 and submitted `8751ec83` at 8:10:58. The event ledger identifies
the retry and worker lease. There was no duplicate return from that stop.

## New engineering stop on December 23

At 8:14 a.m. Victor returned the submission from technical review.
`site-harness-observations.md` described the same `arena-sampled#1` event with
1,101 distinct colors in Measured and 1,084 in the recorded table and capture.
The checks on the earlier submission had passed without enforcing that agreement.
No fresh independent QA verdict followed.

Adrian claimed revision 8 and changed the report, its generator and its verifier.
The retained checkpoint `1762d4681c81a5a7bdb6e1cb8d1266b0d8e151f1` shows 1,084
in both sections and includes a mismatched-measurement test case. This was a
read-only inspection of saved work. The checkpoint has no final validation receipts.

The project generator `node tests/regenerate-site-observations.mjs` writes the
same marked block as the SDK scenario recorder. It replaces text through the end
marker with a string ending in a newline while retaining the original newline.
Across `ddddb52`, `c27f27a` and `1762d46` the count stayed at 1,084, but the
quoting of `js/main.js` and nested key order alternated and another blank line
appeared. Repeating the command can change the candidate even with identical data.

In Engineer 4.12.2, `BrowserSubmission.VerifyAsync` runs project checks separately
from SDK capture. `WorkspaceValidation.VerifyAsync` rejected the changed source
fingerprint. The verifier assigned `-1` to signal a mutation regardless of Node's exit status.
`VerifyWithRepairAsync` allows at most two repairs. At 8:22:50 the author
returned `application-validation-failed` on specialist traversal 7, attempt 1.
That stopped publication before technical review or QA could run again.

## Follow-up and next evidence

The Engineer's `AssignedDevelopmentService` saves the checkpoint before reporting
the failed validation. Its blocked result contained an empty output and no evidence
reference. The Producer's `ReviewProofRepair`, `CheckpointRepair` and
`CorrectableDeliveryRetry` cover incorrect proof commands, repeated timeouts and
draft corrections. The generic validation failure matched none of them.
Gabriel escalated at 8:46. Marcus's `VerifyDeliveryAsync` requested a
recheck with new evidence before a retry. Gabriel's `ManagerChat` returned the
project's approval status at 8:48. No repair assignment resulted. At 8:53 Marcus
reported no correlated retry, no running tasks and five waiting successors. His
follow-up task watches for a worker start or a terminal outcome. The 9:03 a.m.
recheck scheduled another check for 9:18. No new message, retry or worker lease
appeared. The same stage was still blocked on attempt 1.

Keep the original assignment and checkpoint. The shared developer core needs to
separate generation from read-only checks and preserve a specific diagnosis if a
check rewrites evidence. A bounded recovery should send that diagnosis to the
author through an authorized retry. Verify one new lease, stable evidence under
final verification, renewed technical review, independent QA and successor pickup.
The investigation left the company, game repository, installed packages and ticket unchanged.

## Engineering changes prepared on December 23

The planning contract told the engineer to build a shared scenario runner. The
original project generator wrote only Measured, while the SDK wrote the marked
block from another Chromium run. During repair the project generator began
writing both sections. This explains both the first disagreement and the later
format changes with matching values.

- Technical Director 6.27.7 uses `ImplementationBrief.BrowserOwnership` in planning.
  Producer 6.39.0 checks proposed work for competing writers. A feature supplies
  scenarios, events and assertions. The SDK owns the measured record for each target.
- Engineer 4.13.0 and Software Developer 2.12.0 separate preparation, SDK capture
  and read-only project checks in `BrowserSubmission.VerifyAsync`. A project
  command that changes the candidate cannot satisfy a validation. The verifier
  marks the command internally. A blocked result after bounded repair carries
  the checkpoint, assignment revision and source fingerprint.
- Producer `VerificationRecovery.Repair` accepts a matching first attempt with
  remaining budget, including the exact legacy verifier failure left by the prior
  agent. It uses the same retry key on redelivery and binds the request to the
  observed assignment. Startup and reconnect read managed active sprints, and
  workflow recovery can rediscover the stop if the original notification was lost.

### Isolated verification

| Scenario | Cases | Observed result |
|---|---:|---|
| `Browser_plan_reuses_the_runner_and_publishes_one_adapter` and its live variant | 2 | Victor's actual brief passed through Gabriel to one published ticket and worker lease. One case used live inference for the brief and admission. |
| `Evidence_writer_requires_a_read_only_check_before_publication` | 2 per developer | A persistent writer blocked with retained evidence. Switching to a read-only verifier allowed publication. |
| `Live_repair_chooses_a_read_only_check_and_publishes` | 1 per developer | Both developer profiles selected the read-only command from two fixture scripts using live inference. The harness ran it and verified publication. |
| `First_build_returns_real_input_events_before_further_edits` | 1 per developer | Real Chromium replaced the stale record before the project checked the event. The historical record remained excluded. |
| `Verification_mutation_after_upgrade_leases_the_same_worker_once_and_returns_to_review` | 2 | A startup with the prior diagnostic and a normal delivery with the structured outcome each produced one retry, one lease on the same assignment and a publication picked up by the technical reviewer. A fresh host replayed the stop without a duplicate retry. |

The live judgments used `muse-glimmer-1.5` with synthetic projects. Other model
turns were scripted. The recovery fixture used a retained workspace and the
legacy result shape. The live project was neither changed nor executed by these tests.
The four agents passed their local package self-tests, bundle verification and
NuGet version checks. The developer parity check covered 98 files per profile.

### Release intervention on December 23

The four GitHub release workflows succeeded. The published tags matched the
reviewed commits. Each downloaded Linux x64 bundle passed the repository verifier
and matched the published checksum.

| Release in publication order | Commit |
|---|---|
| [Technical Director 6.27.7](https://github.com/CrosswiredStudios/CSweet.Agent.TechnicalDirector.VideoGame/releases/tag/v6.27.7) | `1fb48d3` |
| [Software Developer 2.12.0](https://github.com/CrosswiredStudios/CSweet.Agent.SoftwareDeveloper/releases/tag/v2.12.0) | `2fdeb94` |
| [Engineer 4.13.0](https://github.com/CrosswiredStudios/CSweet.Agent.Engineer.VideoGame/releases/tag/v4.13.0) | `064dd38` |
| [Producer 6.39.0](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/releases/tag/v6.39.0) | `758ec9e` |

### Installed Agents update on December 23

At 10:21:57 a.m. Pacific, before the Producer release, the original stage
`57b511b5-d6dd-47da-91ef-a81527defc89` was blocked on revision 8 with one
attempt, zero retry events and checkpoint `1762d468`. Publishing left the
installed agents and ticket untouched.

The owner updated the agents through Installed Agents. Headquarters logged
Technical Director 6.27.7 at 10:35:32, Producer 6.39.0 at 10:35:35 and Engineer
4.13.0 at 10:35:42. All three were deployed before the Producer established
its new session at 10:39:53. Software Developer 2.12.0 is the parallel release
for the other developer profile. Glimmer Studios uses the Video Game Engineer.

### Autonomous recovery of the engineering stop

- At 10:39:57 Gabriel invoked `retry_blocked_work_stage` with key
  `producer-verification-repair:57b511b5d6dd47da91efa81527defc89:8`.
  Headquarters recorded one retry on the original specialist stage.
- At 10:39:58 Adrian claimed attempt 2 on the same revision and workspace
  `e5591e0c-b75e-4f19-9ad0-32e2cb6281a3`. No manual retry was needed.
- The first new checkpoint `9db7027` has parent `1762d468`. By 10:41:45
  Adrian had removed the second generator. Checkpoint `7709f4f1` derived the
  measured section from the SDK capture. Both sections recorded 1,084 distinct
  colors and 684 border pixels for `arena-sampled#1`.

### Attempt 2 stopped on the wrong browser output

At 10:48:41 a.m. Pacific, Headquarters accepted a blocked result on the same
stage. The original automatic retry worked. The worker could pass both verifiers
locally, but submission replaced the fixture results with the site capture.
The three submissions during this lease repeated the same transition.

| Correct checkpoint | After submission checks | Fixture report after capture |
|---|---|---|
| `7709f4f1` | `e5ed4ebb` | Site, 8/8 |
| `2fba7917` | `a9489439` | Site, 8/8 |
| `77057c8d` | `166fda03` | Site, 8/8 |

All three correct checkpoints have Git tree `587e9d4`, with 4/4 fixture checks
and 8/8 site checks. All three subsequent checkpoints have tree `876ac47`.
On the last pass the only changed files were the two reports.
The retained command was
`node .csweet/browser-scenarios.cjs site --record harness-observations.md --record site-harness-observations.md`.
It exited 0. Then `node tests/verify-observations.mjs` exited 1 because it
required `fixture-passing` and `fixture-result` but found `neon-arena-shell`
and site events. This happened before publication.

In both developer profiles, `BrowserSubmission.VerifyAsync` calls
`BindActiveRecords` before the read-only assertions. When there is one target,
it adds every unassigned active report to that target. A single SDK writer
therefore wrote results from the wrong entry point. The fixture report requires
`fixture/` and the site report requires `site/`. A future repair needs to
preserve that mapping across final verification and checkpoint recovery.

Headquarters alerted Gabriel. He processed the recovery event and two attention
reviews by 10:50:21. `VerificationRecovery.Repair` handles a first-attempt
mutation. Attempt 2 returned a failed assertion with an empty output object
and no structured evidence. No stage retry was scheduled. The general
`UnhandledBlockerEscalation` has a 20-minute grace period and raises a decision
to management. It does not itself restart execution.

There was one retry request, one new worker lease, one blocked result and zero
new publications. Technical review and independent QA did not run again.
All five successors remained pending without a lease. Verification was
read-only against the live company and its retained Git history.

### Browser target recovery prepared on December 23

At 11:10:02 a.m. Pacific, Marcus observed the second stop. Gabriel escalated it
at 11:11:10. At 11:12:56 the same stage was still blocked on attempt 2,
revision 8, checkpoint `166fda03`. The retained summary and diagnostic matched
the regression fixture exactly. The previous publication on `8751ec83`
contains two passing SDK receipts, one per entry point. Neither the retained
workspace nor the live assignment was edited during this investigation.

**Local intervention.** Engineer 4.13.1 and Software Developer 2.12.1 use
`BrowserRecordBindings` for both tool calls and submission. On recovery,
`BrowserScenarioCheck.Session.RecoverRecordsAsync` uses the accepted publication
for the assigned repository and base commit to refresh each active record with
its own SDK run. The SDK still owns generation. Project assertions read the
result. The Producer 6.39.1 policy in `BrowserRecordRecovery.Repair` checks the
accepted second stop, previous separate receipts, current stage and remaining
attempts. The request key includes the stage and assignment revision.

**Isolated verification.** Both developer profiles used real Chromium on
synthetic projects. The assignment and publication callbacks ran through
`AgentTestHost`. Inference was scripted except for the live selection below.

| Regression | Cases | Observed result |
|---|---:|---|
| `Overwritten_record_is_restored_before_work_and_published_with_its_own_target` | 1 per developer | The first project check saw two corrected records. One publication carried both scoped receipts. |
| `Live_author_verifies_separate_browser_records_after_recovery` | 1 per developer | With inspection complete and two commands offered, `muse-glimmer-1.5` chose the read-only check. The harness ran it and confirmed publication. |
| `Browser_target_upgrade_resumes_attempt_two_once_and_hands_both_receipts_to_review` | 2 | Startup and reconnect each produced a single retry, the assigned worker's lease on attempt 3, and a technical reviewer lease with both receipts. A fresh host replayed the stop without a duplicate. |
| `Only_a_current_second_stop_with_two_verified_targets_gets_one_stable_repair` | 1 | Rejected stale stages, exhausted budgets, unrelated diagnostics and missing publication evidence. |

The broader regression run passed eight workflow cases, including the previous
mutation and review stops. The full agent suites passed 1,763 cases with 30
skips. Separate targeted runs exercised both live developer choices. The
unrelated optional live Producer artifact review needed a second model call
and failed its one-call assertion. The local Linux bundles, self-tests and
NuGet versions passed verification. The developer parity check matched 99 files.

### Browser target release intervention on December 23

All three GitHub release workflows succeeded. Each latest release tag matched
the reviewed commit. The downloaded Linux x64 bundles passed the repository
verifier, their manifests matched source, and their SHA-256 digests matched
both the release checksums and GitHub's asset digests.

| Release in publication order | Pacific time | Commit | Linux tests passed / skipped |
|---|---|---|---|
| [Engineer 4.13.1](https://github.com/CrosswiredStudios/CSweet.Agent.Engineer.VideoGame/releases/tag/v4.13.1) | 11:24:41 a.m. | `bc99cd0` | 526 / 11 |
| [Software Developer 2.12.1](https://github.com/CrosswiredStudios/CSweet.Agent.SoftwareDeveloper/releases/tag/v2.12.1) | 11:36:46 a.m. | `5c0109f` | 526 / 11 |
| [Producer 6.39.1](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/releases/tag/v6.39.1) | 11:38:29 a.m. | `7c482de` | 713 / 6 |

Linux CI encountered a race deleting a temporary Chromium profile in
`Ticket24_browser_callback_cannot_exit_successfully_before_cleanup`.
Both repositories now allow up to one second for test teardown. The browser
exit assertions and runtime sources stayed unchanged. Engineer's follow-up
test commit `039ec66` passed CI separately, preserving its published tag.

At 11:39:09 a.m. Pacific, Glimmer Studios still ran Engineer 4.13.0 and Producer
6.39.0. The original stage was blocked on revision 8 with two attempts, one
earlier retry and checkpoint `166fda03`. Publication caused no manual retry.

### Installed Agents intervention on December 23

Headquarters recorded the owner's updates to Engineer 4.13.1 at 11:58:15 a.m.
Pacific and Producer 6.39.1 at 11:58:19 a.m. Both package digests matched the
releases. Glimmer Studios has no Software Developer installation. Adrian Silva,
the Video Game Engineer, owns #14. Verification used read-only observations.

### Autonomous recovery of #14 on December 23

Gabriel connected at 12:02:27 p.m. Pacific and requested one new retry five
seconds later. Headquarters accepted it on the original engineering stage
(`57b511b5`, traversal 7). Adrian claimed attempt 3 at 12:04:29 on assignment
revision 8. The existing retry budget, workspace and task identity were preserved.

Before Adrian's first model call, the retained Git history advanced from
`166fda03` through `fd1f2cf4` to `cb4e7b15`. The fixture report now names
the fixture command (4/4, value 42). The site report names the site command
(8/8, 1,084 distinct colors). The previously failing fixture verifier passed.
All five negative controls rejected the intended bad inputs.

Adrian published that same commit at 12:06:49 with eight passing checks,
including separate receipts for the two browser commands. Headquarters accepted
the submission at 12:06:52. Victor claimed technical review at 12:07:08.

### Review correction on December 23

At 12:10:44 Victor confirmed the measurements matched and all eight rows were
present. He requested a change because `tests/verify-site-observations.mjs`
only checked a row if it existed. Headquarters dispatched revision 9 through
the normal review process. Adrian claimed it at 12:12:22 and retained
`cb4e7b15` as his starting point.

At 12:14:13 Adrian published `ff46ad61`. Only the site verifier changed.
His recorded diagnostic shows that `--missing-table-row` now exits 1 for
the omitted canvas width row, while the complete report exits 0. Both
browser reports stayed identical to revision 8. Eight submitted checks passed.

### Verified completion and Sprint 2 pickup

Victor approved revision 9 at 12:17:20 p.m. Pacific. Headquarters merged it
into the story as `a4d12903` with the same Git tree as `ff46ad61`. The
reserved build succeeded on its first attempt. Rohan claimed QA at 12:18:05,
downloaded that build and passed **both acceptance criteria** in Chromium.

- The site passed 8/8 and the fixture passed 4/4. The first independent
  journey passed 7/7, including the expected failure for 7 against 42
  and the corresponding generated record.
- The extension journey passed 5/5. Rohan registered new scenarios through
  the delivered harness and confirmed the existing scenario still worked.

At 12:20:42 Headquarters marked both #14 and its execution **Completed**.
Adrian claimed **#15, Implement start flow with initial state**, 544 ms later.
Its workspace started from the exact merge that passed QA. At the first check
after completion, #16, #17, #20 and #23 were Ready.

The rollout produced one automatic retry on the blocked stage, one publication
per revision, one integration and one accepted QA verdict. The two QA comments
summarize that same verdict. Each dispatched attempt had one worker lease.
No one manually retried the task, changed company records or edited the game
on the agents' behalf.

## Sprint 2 throughput on December 23

The fixed sample runs from #14 completion at 12:20:42.139 p.m. Pacific
through Adrian's sixth submission at 12:57:52.149 p.m., just before he
claimed #20. This isolates normal execution from the earlier blocked period.
The later review observations below extend past that window. The live check
was read-only. Routine notifications and acknowledgments are grouped here.

### Where the 37m 10s went

Adrian held a sprint assignment for 37m 05s, with under five seconds between
assignments in total. A lease alone does not prove useful work. The six
accepted engineering results show how much work returned to the same tickets.

| Assignment in order | Time held | Model calls | Next result |
|---|---:|---:|---|
| #15 start flow | 7m 14s | 91 | Victor found the repeat-click test stopped recording too soon. |
| #17 ball physics | 4m 50s | 48 | Integrated as `e348ba1a`. Rohan passed 3/3 at 12:44:41. |
| #16 paddle input | 12m 34s | 133 | Conflicted with #17 before review. |
| #15 test correction | 3m 52s | 57 | Corrected the test and hit a separate conflict with #17. |
| #16 conflict resolution | 5m 16s | 58 | Submitted `1811395b` for review. |
| #15 conflict resolution | 3m 19s | 53 | Submitted `e7e66fba` for review. |

Returns took 12m 27s (34% of engineering time), including 8m 35s for two
conflicts. Both involved `js/main.js`, `site/js/main.js` and
`site-harness-observations.md`. The assignments overlapped the review and
integration of a change to those files. Check the current story target at
pickup and before expensive validation, and consider overlapping file edits
when sequencing ready work. Keep the final integration check and exact-build QA.

### What the inference display can show

The company started 531 requests to `muse-glimmer-1.5`. Of those, 523 belonged
to sprint leases and eight to the Producer. One was still in flight at cutoff.
The union of provider request intervals covered 23m 15s (62.6%) of wall time
for all agents and 21m 53s (58.9%) for the sprint leases. Intervals include
response latency. They do not measure hardware utilization. The 95th percentile
from queue entry to provider start was 0.40s and the maximum was 0.79s.

Adrian's median model call lasted 0.74s. In 359 of 440 calls the log either
lacked a generation start or had less than one second from that start to
completion. `CurrentActivityService.ReadGeneration` requires a running
request and a fresh positive sample spanning at least one second.
`ModelGenerationTracker.Observe` also ends its measurement on tool calls.
This explains why the live rate can disappear during active work. The
longest company-wide gap between provider requests was 52.7s. In that
interval #16 synced ten times, published and cleaned up, and #15 began setup.

| Engineering time, mutually exclusive | Duration |
|---|---:|
| Provider requests | 13m 49s |
| Rest of model jobs, including queue and setup | 2m 14s |
| Audited platform operations outside model jobs | 3m 09s |
| Remaining time, including local actions and validation | 17m 54s |

The last row is a residual. The available logs cannot split all local
execution from waiting. The 520 workspace syncs alone took 150s on the
platform. `AssignedDevelopmentService` wires checkpoint uploads into planned
checks, shell batches and both browser tools. Measure these paths in the
worker before combining redundant uploads. Preserve recoverable checkpoints.

| Agent | Calls started | Reported input / output for calls completed in window | Completed platform calls | Attention reviews claimed | Sessions connected |
|---|---:|---:|---:|---:|---:|
| Adrian | 440 | 29,039,698 / 172,494 | 730 | 5 | 0 |
| Victor | 50 | 938,904 / 140,546 | 373 | 7 | 5 |
| Rohan | 33 | 1,343,822 / 20,935 | 767 | 13 | 5 |
| Gabriel | 8 | 196,090 / 33,487 | 2,021 | 10 | 7 |
| Director | 0 | 0 / 0 | 434 | 11 | 6 |
| Chief of Staff | 0 | 0 / 0 | 342 | 9 | 5 |
| Creative Director | 0 | 0 / 0 | 20 | 10 | 5 |

Platform calls include background work and one failed incident report
following a revision change. Adrian used one already-connected session.
His input total includes 27,557,760 cached tokens. The counts exclude
`llm-queue` projections from inference totals.

### Review capacity and background work

The installed Engineer, Technical Director and QA manifests each allow one
concurrent job. The sprint default is two per assignee. `WorkOrchestrator`
uses the lower limit. Victor's reviews of #15, #17 and #16 took 6m 28s,
6m 07s and 8m 39s respectively, including work after the fixed sample.
About 94% of that combined time had a provider request in flight.
Review did catch a test that could not detect a repeated start on #15.

The Office node advertises four concurrent workloads. All four were assigned
for 23m 11s of the sample. Of 33 newly connected sessions, 29 ended within
the sample without claiming a sprint execution. Some handled required
coordination. Median queue-to-connection time was 83s. For #16, Victor's
previous idle runtime began shutting down at 12:54:20. The review was
dispatched at 12:54:32. The replacement queued at 12:55:22, gained an Office
slot at 12:56:50 and claimed work at 12:57:19. Prioritize runnable ticket
handoffs over routine background wakes and measure cold starts separately.

One Producer event from December 21 (`ee3e88ad`) failed to defer personal
planning task `b19de40d`. Its fingerprint produced 87 resolved incidents by
1:04 p.m. Pacific. The three latest followed Ready transitions at 12:25:50,
12:42:50 and 1:00:20, then cleared after successful handling. The original
event still has just one attempt. `ProjectHealthReader.PersonalWakeProcessingRecovered`
checks for a currently running task with a wait reason. That evidence can
disappear on the next Ready transition. `ProjectHealthService` compares new
failures with open incidents. Preserve the later successful callback as
recovery evidence across future transitions. No direct sprint blockage from
those incidents was established.

### Measurement sources

Join `WorkExecutionAttempts` to `AgentWorkAttempts` by agent work item, then
to `AgentRunLogs` by lease. Pair queue entries by `QueueJobId`. Clip at the
sample boundary and union overlapping time ranges from `ProviderStartedAt`
to `CompletedAt`. Match capability start and end events by `ParentEventId`
and attribute the start to its lease. Use `ExecutionWorkloadAssignments`
and `AgentRuntimeInstances` for Office timing. The event ledger records
handoffs and accepted results separately from these timing aggregates.

### What queued next

The first three technical reviews generated 240,376 output tokens, including
220,282 provider-reported reasoning tokens. Victor's 8m 39s review of #16
ended at 1:05:58 p.m. with a request for independent verification. The
submission passed 49 site checks. The additional question concerned whether
each keyboard move reports the immediately preceding position in `previousX`.
The ticket requires correct movement, clamping and an event identifying
the input source. The delivery specification does not explicitly require
that extra field. Distinguish a possible event defect from a requirement
that must block acceptance. Record the impact on a criterion or consumer
before committing to another full verification pass.

Victor claimed #15 at 1:06:01 after about eight minutes in the review queue.
Rohan claimed the requested verification for #16 at 1:07:26. At 1:08:39
both were active. Adrian had submitted #20 at 1:02:19 and it awaited
technical review. #23 still needed #15. At this point no further Sprint 2
implementation was available to Adrian.

As a cross-check, extending the sample through 1:08:39 gives 616 model
requests in 47m 57s. At least one company request was in flight for
33m 37s (70.1%). The sprint leases alone accounted for 32m 13s (67.2%).
The 95th percentile from queue entry to provider start was 0.39s.
The increase in activity coincided with long review calls and a growing
queue of submissions. Track elapsed time to acceptance and repeat work
alongside the live generation rate.

### Sprint 2 integration follow-up, December 23

At 2:00:37 p.m. Pacific the installed agents had returned both affected
work items to technical review. The author published #16 revision 4 at
1:45:37 and review was running. #23 encountered a conflict against the
Story containing #20 at 1:39:21. Its author resubmitted revision 2 at
1:48:54 and review was pending. #20 was back in implementation after
independent QA. #14 remained complete. These are observations from
persisted outcomes. Neither resubmission establishes review or QA success.

**Local engineering work.** The changes to Headquarters, the Technical
Director, the Producer and both developer agents were tested on synthetic
work and temporary repositories. No live work item, grant, branch,
assignment, installation or approval was changed by the investigation.
The resubmissions above predate installation of these builds. They cannot
be used to measure their effect on conflict frequency or completion time.

The retained-work harness starts after two failed author attempts and a
trusted integration result. On startup or reconnect the Producer requested
one retry of the existing revision. Replaying the notification after a
second restart produced no duplicate retry or lease. Both developer
implementations used the SDK to refresh the conflicting observations
from two separate entry points. The harness delivered the replacement to
technical review. This check ends at reviewer pickup.

### Local verification for conflict recovery

| Scenario | Cases passed | Observed outcome |
| --- | ---: | --- |
| `Existing_integration_conflict_recovers_once_after_restart_and_returns_verified_candidate` | 2 | Producer restart, one authorized retry, both real developer implementations, one review lease per case |
| `Live_integration_repair_verifies_both_targets_and_resubmits` | 2 | The model selected the read-only command. Each developer ran it and resubmitted both SDK receipts. |
| `Browser_target_upgrade_resumes_attempt_two_once_and_hands_both_receipts_to_review` | 2 | The older two-target recovery still reached review. |
| `Parallel_publications_check_the_current_Story_before_review_and_return_only_the_conflicting_author` | 10 | The assigned author received related work. The preflight distinguished conflicts from clean changes and enforced access restrictions. |
| `Review_response_recovery_preserves_the_checked_publication_and_retry_limit` | 4 | Replays preserved the publication and honored attempt limits. |
| `Adaptive_planning_while_engineering_holds_the_lease` | 4 | Scripted timing, independent planning, multiple candidates and redirection |
| `Live_adaptive_planning_while_engineering_holds_the_lease` | 3 | The agents deferred dependent work and selected independent work. |
| `Live_Neon_research_separates_runnable_evidence_and_replays_the_same_slices` | 1 | Technical planning separated research from executable proof and reused accepted slices. |

The six live cases used `muse-glimmer-1.5`. Model responses outside the
specific decisions above were scripted. No live model was asked to resolve
the company's source conflicts. The Git tests used temporary repositories.
Both developer suites passed 526 tests each, the Producer passed 714 and
the Technical Director passed 330. Their default runs skipped 41 optional
cases in total, including live and environment-specific tests. The selected
live judgments above were run separately.
