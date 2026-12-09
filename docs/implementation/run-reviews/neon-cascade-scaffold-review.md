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
