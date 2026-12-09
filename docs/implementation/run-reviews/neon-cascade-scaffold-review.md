# Neon Cascade scaffold review

QFN Games ticket `VG5625543340-8` required a Vite and TypeScript scaffold that renders a dark full-screen WebGL2 canvas from a clean checkout. Victor rejected Adrian's second publication, commit `fe0443f0149c17faec0c762634489aba3e3bc2d3` against `b6070709e1e05488d051493fba429bee51c6cf15`. The recorded rejection is in the Technical Director tests at `Fixtures/neon-scaffold-r2-rejection.json`.

The two objections required an existing listener or an invalid saved evidence file. The review identified operations that could consume those inputs. It did not establish that the clean candidate supplied either input.

## Independent browser checks

These checks used a disposable Linux Chromium test container with networking disabled during execution. Only dependency manifests were used during the separate cache fill, with package scripts disabled.

| Input | Observation |
| --- | --- |
| Unchanged publication | Dependency restore and build passed. Both preview and dev rendered a 1280 × 720 dark WebGL2 canvas. The verifier exited zero and the saved evidence SHA-256 remained `c26f74f2815df2b94acfb7cda14759485d812dffd8a6aef2adc8c11d633ee527`. |
| Unchanged publication, independent probe | A separate Playwright probe opened the candidate preview, inspected the canvas bounds and WebGL2 drawing buffer, and read the centre pixel directly. The canvas filled the viewport, the buffer was 1280 × 720, and RGBA was `[4, 6, 12, 255]`. The probe did not consult the page's status object. |
| Disposable negative control | An exception injected before the first frame left the build green. Both browser paths reported the missing WebGL2 frame and the verifier exited nonzero. No change was made to the published source. |

## Agent regressions

- `Scaffold_review_routes_hardening_failure_and_missing_evidence` drives Victor's public callback in three cases and repeats delivery with a fresh host over retained state. It checks approval with advisories, rejection on a failed WebGL2 observation, and a blocked review requesting a focused independent check.
- `Scaffold_review_live_distinguishes_unsupported_state_from_failed_WebGL2` supplies the two recorded allegations and controlled observations. Basalt's `qwen3.8-flash-next` judges the final action through the production reviewer. It approved the passing control and rejected the failing one.
- `Adrian_startup_PR_is_reviewed_against_its_six_published_criteria` includes an advisory approval that is reported through the broker. The ticket advances beyond technical review, and the review comment retains the advisory. The correction-loop case exercises the path back to Adrian when required repairs remain.
- `Replay_published_ticket_with_local_model` accepts a fixture containing the exact candidate patch, source, target, changed files, planning and validation receipts. This exercises all file judgments with live inference. The recorded clean-container runs above were independent checks and were not inserted into the original publication receipts.

## Full replay result

The final cold replay approved the unchanged second publication for integration. All four
criteria passed. It covered all 87,437 patch characters across 13 file sections with
zero cached sections, 17 model calls and five source reads in 496 seconds. The remaining
advisory concerned independent framebuffer measurement. Victor traced the reported values
to `src/main.ts`, including its real WebGL2 context and pixel readback. Integration and
independent QA remain downstream.

An intermediate replay had rejected the same candidate after seeing the measurement
consumer without its producer. `ReviewTestSources.IsTest` now recognizes verification
scripts in the scripts directory, and `CandidateEvidenceReader.SelectAsync` follows
the writer as well as the assertion before deciding whether an input is reachable.

The SDK release suite passed against its pinned WorkManagement.Contracts package.
An optional run against the newer sibling source still fails
`WorkManagementCatalog_ExactlyMatchesSharedContract` because that sibling declares
`work.item.cancel` outside the pinned SDK catalog. This review change adds no capability.

## Revision 3 verifier timeout

The retained checkpoint was `5f6e7856e8ef7455fb6fbe7e5f2051ebfa342d57`.
`GameEngineerHarness.CreateShell` sets `CI=true`. Replaying that setting with the
same prefilled npm cache and Chromium image reproduced the hang. The previous
successful independent run had omitted it.

The timestamped trace passed dependency restore, build and Chromium startup, then
stopped at the preview port announcement. Vite 8.4.2 printed ANSI formatting
inside both `Local:` and the port number. `announcedPort` expected plain text.
The preview returned HTTP 200 with the run's ownership header while the verifier
was still waiting. Preview and dev each reached their 60-second readiness
deadline. On failure `startServer` threw before returning the child to its caller.
The detached servers survived, and the parent process remained alive after
printing its failed verdict.

The [tested patch against revision 3](neon-cascade-verifier-r3.patch) logs step
boundaries to stderr and a per-run temporary file. It strips terminal formatting
before parsing, bounds the HTTP readiness probe and stops its own child on a
failed startup. The strict port, nonce, WebGL2 and evidence assertions still run.
In the controlled CI replay preview became ready in 553 ms, dev in 523 ms and
the full gate passed in 3.98 seconds. The evidence digest remained unchanged.
All 13 server-binding controls passed, including the colored wrong-port case.
With a deliberately incorrect header and a shortened fixture deadline, the
verifier exited 1 and connections to both ports were refused after exit.

The live retry history also explains why repeating the board action can stall.
Gabriel issued an automatic repair direction after the repeated command timeout.
On attempt 6 Adrian inspected source and ran the original command before editing
the verifier. Attempt 7 had zero implementation calls before it timed out on
the unchanged checkpoint. `WorkOrchestrator.ManagerDirectionsAsync` considers
the latest three retry events before filtering out empty reasons at the time of the incident. All three were
board retries with no reason. Without a direction,
`GameEngineerHarness.RunImplementationAsync` can execute the retained verification
plan before its first model call. A ticket comment alone cannot change that order.


### Automatic recovery

Headquarters now attaches the timed-out command and the matching saved workspace to
the next execution assignment. Empty board retries preserve the last actionable
manager directions. Adrian and Daniel can inspect source and run focused diagnostics
before the full verifier. Rerunning it on identical source requires an explicit
recheck with an observed environmental change. A successful check on the submitted
source is still required for a planned package verifier.

The agent harness exercises the parser with colored output on both the expected
port and a different port. The broker journey covers the first automatic retry,
the Producer's repair after a repeat, and duplicate delivery after reconnect.
