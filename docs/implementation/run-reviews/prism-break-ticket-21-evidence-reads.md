# Prism Break #21 evidence-read benchmark

Victor reviewed the missing-operand finding in the wall-reflection verifier using the local Basalt model `qwen3.8-flash-next`. Revision five accepted a published equality check with a missing observed value. Revision six corrected it. The focused trial asked the model to judge that behavior without revealing the expected verdict.

| Focused trial | Outcome | Elapsed | Live calls | Source reads requested | Input tokens, total | Output tokens, total | Largest input |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Original reviewer, revision six | Review processing blocked | 88.6 s | 1 | 0 | 13,190 | 31,136 | 13,190 |
| Targeted reads, revision six | Correctly cleared the finding | 18.7 s | 4 | 4 | 9,440 | 5,858 | 5,079 |
| Targeted reads, revision five | Correctly retained the finding | 19.0 s | 4 | 6 | 12,753 | 6,149 | 6,211 |

`Review_one_recorded_finding_from_source_references` ran the technical-review callback through `AgentTestHost`. In each arm the file-section responses supplied only file references. Evidence selection, source interpretation and the final judgment went to the real local model. The original reviewer attempted to summarize a whole chunk of test code and returned its historical processing error. Each arm ran once, sequentially, with temperature zero and the replay adapter's 32,768-output-token ceiling per request. The table measures a single disputed finding.

The first tool-enabled prototype reached the right revision-six decision in 45.6 seconds, using 36 requests and 320,866 cumulative input tokens. It exposed the same evidence tools again on final-schema retries. The revised reader batches selections, follows references for up to three rounds, and retains the selected excerpts across corrections of the same decision. The final call handles the verdict separately. The tool reads the candidate side of the authorized diff and cites numbered lines. Source outside its hunks requires a separate retrieval path.

## Inputs and independent checks

The Git candidates were `3265bfb` and `323956467fe0f9d160f91063dbe7ec53162ace3f`. The revision-six target was `9883f739a4138c2da971d3af96effc1e7cc44fbc`. The trial reconstructed the published review format using `InternalGitRepositoryStore.ReviewPatchAsync`'s Git options, including full context for changed tests. Basalt's tokenizer counted **171,547 tokens** in the revision-six patch. Its four scenario records accounted for 107,826 tokens. The historical board handoff was unavailable. The harness used an isolated assignment, a retained sprint package reference and no historical validation receipts.

Five revision-six Node checks independently exercised usable numeric operands and the refusal of missing or unusable operands. All five passed against revision six. Against revision five, the positive control passed, three behavioral checks failed and one check called a helper the earlier version did not export. These trials exercised source snapshots without changing the board.

For a repeat run, use `CSWEET_REVIEW_MODEL_URL`, `CSWEET_REVIEW_MODEL` and `CSWEET_REVIEW_FIXTURE`. The focused fixture includes `expectedFindingOutcome`. It is read only by the test assertion. Set `CSWEET_REVIEW_USAGE_LOG` to a fresh file to retain provider token counts. Use `Replay_published_ticket_with_local_model` for the cold full-review comparison. It sends the file-section judgments to the model as well.

## Cold technical review

`Replay_published_ticket_with_local_model` sent every section judgment, evidence selection and final decision for the revision-six patch to Basalt. Victor **rejected** the candidate after **17m 54s**, using 37 model calls, 221,132 input tokens and 400,422 output tokens in total. The first 33 calls took about 16m 50s. The next three calls requested five source reads, and the final judgment completed about 64 seconds after the initial pass. This fixture used the wall-reflection acceptance criterion in the candidate's scenario record.

Victor found that the new `scripts/scenario.mjs` dispatcher could exit successfully without running the selected check. An independent Windows control placed the exact dispatcher in a path containing a space and supplied a runner that printed a marker and exited 23. Direct invocation printed the marker and returned 23. Invoking the dispatcher with `wall-reflection` printed nothing and returned 0. This confirms the lead reason for rejection. The additional model findings were not independently scored.

Use the targeted reader for disputed findings. For the next benchmark, measure whether Victor can reuse previously reviewed scenario records across revisions and still catch the dispatcher defect. The cold run spent about 94% of its time before the first source lookup. No board transition, package publication or installation was part of the trial.

The deterministic AgentTestHost regression `Prism_Breaker_reads_the_disputed_assertion_and_returns_both_remaining_blockers` passed one case. It resolved a disputed claim by reading the caller assertion and retained both supported blockers. The offline Victor suite passed 281 cases and skipped five opt-in cases. The live cases used here were the focused source-reference trial and the cold technical review. The 6.15.35 package, Linux bundle and agent self-test were verified locally.

## Dispatcher fix and Victor rollout

A separate game checkout based on revision six contains commit `2b003338cf174ea009f4e25fdd4a1a9d6970c2db`. The dispatcher compares the canonical file URL produced by `pathToFileURL(process.argv[1])` with `import.meta.url`. The regression runs the package’s real `scenario` command from a temporary directory containing spaces. A passing check requires both the wall-reflection runner’s marker and its exit code of 23.

The regression failed on the original dispatcher and passed after the fix on Windows. In an offline Linux worker, a clean package restore and build passed. The `preverify-wall-reflection` lifecycle hook ran the same regression before the wall-reflection verifier. Chromium returned 63 checks and 11 events across all five trajectories. The test is also discovered by the project's ordinary `npm test` command.

To require a distinct pre-publication receipt from Adrian, include the following line in the ticket's approved requirements after applying the fix to its assigned workspace.

```text
Verification: `npm run test:dispatcher` must exit 0.
```

Victor’s targeted reader shipped in [release 6.15.35](https://github.com/CrosswiredStudios/CSweet.Agent.TechnicalDirector.VideoGame/releases/tag/v6.15.35) through [PR 16](https://github.com/CrosswiredStudios/CSweet.Agent.TechnicalDirector.VideoGame/pull/16). The merge and release workflows passed. Installation on an employee and publication of the game candidate are separate operations in C-Sweet.

Adrian’s `Prism_Breaker_submission_cannot_omit_the_failing_ticket_command` passed one deterministic AgentTestHost case. An approved verification command with a failing result prevented submission. The live API returned HTTP 401 to this session and the desktop connector could not open the signed-in app. The dispatcher commit is available in the isolated game checkout. Applying it to the assigned workspace, updating the approved requirements, and installing Victor through Installed Agents remain pending.

## Revision-pair experiment

`Prism_Break_21_compares_retained_and_cold_review_of_the_same_revision` runs revision five, then revision six on a fresh host over the same retained platform state, then revision six on a fresh platform. All three use the same model, target, requirements and two explicit criteria. They check the wall scenario and its missing-operand finding. The fresh-platform control also lacks the previous open findings, so the whole-review timing includes the cost of reconciling those findings in the retained arm. The SDK reads prior findings after the file-section pass.

Use a fresh fixture directory. Set `CSWEET_REVIEW_PREVIOUS_FIXTURE` and `CSWEET_REVIEW_FIXTURE` to the successive publications, along with the local model settings above. Each arm writes its outcome and usage beside the fixtures. Every section judgment that the platform does not reuse, the source selection and each final verdict use real inference.

The first paired run reused a five-minute fixture assignment. It expired during revision five, so the retained revision-six review stopped before its first model call. That run is excluded from the comparison. [Release 6.15.36](https://github.com/CrosswiredStudios/CSweet.Agent.TechnicalDirector.VideoGame/releases/tag/v6.15.36) gives each replayed publication its own assignment and deadline. `New_publication_receives_a_review_assignment_after_the_previous_deadline` passed one deterministic AgentTestHost case. The offline Victor suite passed 282 cases and skipped six opt-in cases. Package verification, self-test and both release-commit workflows passed.

All four scenario-record files changed between the revisions. Inside each revision they contain four byte-identical copies of one capture. Basalt counted 12,912 tokens per copy in revision five and 12,932 in revision six. The build ID and capture hash both changed between revisions. For revision six, presenting that capture once would remove 38,796 repeated source tokens while preserving four document references and their distinct surrounding assertions.

### Measured results

| Review | Time | Live calls | Reused sections | Input tokens | Output tokens | Source reads requested |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Revision five | 15m 29s | 36 | 0 of 32 | 212,202 | 378,028 | 4 |
| Revision six with revision-five evidence | 18m 19s | 28 | 9 of 33 | 203,439 | 485,384 | 5 |
| Revision six from a fresh platform | 21m 48s | 38 | 0 of 33 | 238,726 | 568,415 | 3 |

Reusing evidence saved 3m 29s (16%) and 10 inference calls on revision six in this single sequential comparison. Token counts are totals reported by Basalt across calls. The figures measure technical review only. The fixtures reconstruct the two publications from repository evidence and contain no historical validation receipts.

All three reviews rejected their candidate. Victor correctly identified the missing operand on revision five, then recognized its correction in both revision-six reviews. Neither revision-six review raised the independently reproduced dispatcher defect. The retained review questioned the trajectory coordinate parser. The fresh review accepted the wall-trajectory criterion and raised a numeric ordering concern. Those additional findings were not independently scored. The paired AgentTestHost case executed once and failed its dispatcher assertion. The earlier 17m 54s cold trial caught the dispatcher on a different set of criteria.

Require `npm run test:dispatcher` during Adrian’s pre-review to catch this failure before submission. Keep Victor’s targeted reads for disputed findings. The next timing experiment should supply each capture once per build, retain the individual scenario assertions, and compare both elapsed time and independently verified defects on the same candidate.

The [revision-five result](../../../artifacts/review21-evidence-trial/revision-pair-fresh-assignment/revision-five.json), [retained revision-six result](../../../artifacts/review21-evidence-trial/revision-pair-fresh-assignment/revision-six-warm.json), [fresh revision-six result](../../../artifacts/review21-evidence-trial/revision-pair-fresh-assignment/revision-six-cold.json), and [test report](../../../artifacts/review21-evidence-trial/revision-pair-fresh-assignment/pair.trx) are available in the local checkout.

## One read per Chromium capture

Victor 6.15.37 identifies byte-identical serialized Chromium records within an authorized patch. Each distinct capture, build and diff side has its own record. Victor reads the capture in sections and supplies the resulting judgments wherever those sections recur. The original diff positions, each document's own assertions, questions and measured failures stay available. Searching the candidate still matches the underlying text and returns reviewed capture evidence when an entire matching capture has already been inspected.

Both fresh replays used the same revision-six fixture and criteria as the 21m 48s historical fresh review. All file judgments, evidence selection and final verdicts used Basalt's `qwen3.8-flash-next`. The first implementation took 16m 10s across 36 calls, with 181,774 input tokens and 402,427 output tokens reported by Basalt. It accepted the missing-operand correction and rejected the candidate for other findings. The final build also retains blockers when combining multiple capture judgments and supplies them on later source lookups.

| Fresh revision-six review | Time | Live calls | Input tokens | Output tokens |
| --- | ---: | ---: | ---: | ---: |
| Previous release, 6.15.36 | 21m 48s | 38 | 238,726 | 568,415 |
| Final release, 6.15.37 | 16m 37s | 36 | 181,780 | 422,629 |

The final release saved 5m 11s (23.8%) and 56,946 input tokens on this fixture. Both versions started with empty review state. The new review covered all 33 sections and made five source reads. Matching the logged inference intervals against the fixture and its SHA-256 digests showed one complete, nonoverlapping read of the candidate capture shared by four documents and one of the previous build's capture shared by three. Each complete capture was read in two segments. On the final run Victor cleared the missing-operand finding and rejected the candidate over malformed trajectory coordinates. Victor did not report the dispatcher defect. This trial measured independent technical review, with no live board transition. [Verified benchmark data](../../../artifacts/review21-evidence-trial/capture-reuse-r6/final/benchmark.json) · [Final replay](../../../artifacts/review21-evidence-trial/capture-reuse-r6/final/capture-reuse.trx)

The deterministic AgentTestHost case `Prism_21_reads_each_distinct_Chromium_capture_once_and_reviews_every_document_assertion` passed. It verified raw content coverage across eight document references, independent handling of a changed build, changed content and opposite diff side, all eight document assertions, a retained capture failure and a targeted source lookup. The final pinned-package suite passed 283 cases and skipped six opt-in cases offline. Self-test, NuGet package version and Linux bundle verification passed.

The change merged in [Victor PR 18](https://github.com/CrosswiredStudios/CSweet.Agent.TechnicalDirector.VideoGame/pull/18). Both release-commit workflows passed and the published [6.15.37 tag](https://github.com/CrosswiredStudios/CSweet.Agent.TechnicalDirector.VideoGame/releases/tag/v6.15.37) points to merge commit `7acd1629f8e1a7ea04fb063ae3783d5a9e6e2faa`. The benchmark did not verify installation on the live employee.

### Adrian's submission gate

The isolated `Prism_21_dispatcher_gate_reruns_the_omitted_approved_command` replay used Adrian's production execution callback, scripted development actions, real npm and Chromium, the #21 dispatcher and the marker/exit-23 regression. The model's submitted validation list omitted the dispatcher command in every arm. On Windows the fixture resolves the Node executable explicitly for both package scripts. Its first bare-`node` attempt failed during environment setup and is excluded.

| Dispatcher | Approved `npm run test:dispatcher` | Submission outcome | Publications |
| --- | --- | --- | ---: |
| Original revision six | Required | Command exited 1 because the runner never emitted its marker. Adrian blocked before review. | 0 |
| Corrected dispatcher | Required | Command exited 0 and Adrian attached the receipt to the publication. | 1 |
| Original revision six | Omitted | Adrian published with no dispatcher receipt. | 1 |

All three AgentTestHost controls passed. This is a developer submission benchmark. Victor was invoked separately on the historical review fixture for timing. The reconstructed original plan has no dispatcher requirement. [Broken dispatcher](../../../artifacts/review21-evidence-trial/capture-reuse-r6/dispatcher-node-broken.trx) · [Fixed dispatcher](../../../artifacts/review21-evidence-trial/capture-reuse-r6/dispatcher-node-fixed.trx) · [Requirement omitted](../../../artifacts/review21-evidence-trial/capture-reuse-r6/dispatcher-undeclared.trx)

## Self-correction on the original plan

The December 7 replay used the board's exported planning revision 1. Its verification instruction names `npm run scenario -- wall-reflection`. The harness resumed Adrian from the broken revision-six source tree (`323956467fe0`) against the original target (`9883f739`). All agents ran in isolation from the business. The replay used actual Basalt inference with `qwen3.8-flash-next`. [Plan](../../../artifacts/scenario-dispatch-replay/input/ticket.json)

Adrian's pre-review check restored the checkpoint under a path containing a space. The public command returned zero, but Node's coverage showed that the expected wall-reflection runner had never executed. Adrian corrected the entry-point URL comparison, fixed the same issue in the ball-motion verifier and added a dispatch regression. On the published checkpoint the clean command reached the wall runner and exited zero. Substituting a uniquely marked runner that exits 23 made the dispatcher return 23. The check establishes that the command reaches the selected module and reports its failure. The original gameplay criteria still require independent review and QA. [Publication and measured receipt](../../../artifacts/scenario-dispatch-replay/adrian-live-1/result.json)

The production developer callback took 16m 08s to publish. The isolated worker took 16m 15s including setup and used 142 model calls. Adrian and Daniel each passed all three deterministic controls in `Named_scenario_must_execute_and_propagate_runner_failure`. A skipped runner and a swallowed failure each produced zero publications. Correct dispatch produced one publication with a measured receipt. [Timing](../../../artifacts/scenario-dispatch-replay/adrian-live-1/timing.json) · [Adrian test run](../../../artifacts/scenario-dispatch-replay/test-adrian/engineer-final.trx) · [Daniel test run](../../../artifacts/scenario-dispatch-replay/test-daniel/developer.trx)

| Stage | Time | Observed outcome |
| --- | ---: | --- |
| Victor, first attempt | 13m 44s | A model HTTP request failed. Victor returned a blocked processing result. |
| Victor, retry of the same publication | 21m 53s | After 38 completed inference calls, Victor recognized the fixture execution and rejected the candidate on four separate findings. |
| Adrian, repair from Victor's verdict | 4m 33s | After 65 model calls, Adrian returned a blocked result when the expected source text at line 771 differed from the file. He retained a checkpoint and produced no second publication. |

Victor flagged non-finite numeric strings being accepted as evidence, a malformed payload passing a zero-payload check, a symlink escaping the built-page server's file root, and a wall-bounds check that used the same fields for both expected and actual values. These are Victor's review findings. The replay independently demonstrated the dispatcher fix. [Review verdict](../../../artifacts/scenario-dispatch-replay/journey-recovery/submission-1/review.json) · [Review test and timing](../../../artifacts/scenario-dispatch-replay/journey-recovery/submission-1/review.trx) · [First review attempt](../../../artifacts/scenario-dispatch-replay/journey/submission-1/review.json)

The automatic handback used the actual review findings and the same approved requirements. The developer's blocked result ended the journey before a second technical review, integration or QA. Ticket #21 did not reach Done and #22 received no worker lease. There is no pickup-to-Done duration. The two measured wall-clock endpoints from the initial worker start to the end of rework span 59m 07s, including time between attempts. [Repair outcome](../../../artifacts/scenario-dispatch-replay/journey-recovery/submission-1/repair/result.json) · [Final stage](../../../artifacts/scenario-dispatch-replay/journey-recovery/final-stage.json)

The scheduler check was calibrated separately against #16's earlier passing QA and the exported #18 dependency. The production orchestrator withheld the engineer lease before QA acceptance, validated the saved result against its exact repository and merge commit, completed #16 and leased #18. One AgentHarness case passed. This calibration used the isolated team's staffing and approved artifact-package identities. [Scheduler calibration](../../../artifacts/scenario-dispatch-replay/scheduler-calibration/historical-16-to-18.trx)
