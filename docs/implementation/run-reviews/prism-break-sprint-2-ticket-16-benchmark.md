# Prism Break Sprint 2, ticket #16 benchmark

The latest #16 replay reached independent QA and Done in **1h 55m 12s** using the same local model. The historical pickup-to-Done time was **3h 45m 27s**. The [end-to-end result](#end-to-end-result) includes the timeout, repairs, same-commit re-review and QA.

Ticket #16, “Add reusable browser scenario runner harness,” had five technical rejections and 19 recorded findings across six submissions. It is the benchmark for repeated development and review. During the benchmark, #17 and #18 also reached Done. #18 had the longest elapsed time. The table measures from the board activity moving the item into Ready to the first developer lease, then to completed execution. Times are rounded to the nearest minute.

| Sprint 2 task | Ready to first pickup | Pickup to Done | Ready to Done | Technical rejections | QA failures |
| --- | ---: | ---: | ---: | ---: | ---: |
| #15 | 1m | 12h 26m | 12h 28m | 1 | 0 |
| #16 | 12h 28m | 3h 45m | 16h 14m | 5 | 0 |
| #17 | 16h 15m | 3h 43m | 19h 59m | 2 | 1 |
| #18 | 16h 46m | 4h 35m | 21h 21m | 2 | 0 |

#15 spent approximately 11h 41m waiting for recovery after pickup. On #16, developer leases accounted for 8.6 minutes of first implementation and 120.2 minutes of rework. Technical review leases accounted for 44.2 minutes and QA for 4.3 minutes. #17 accumulated 81.5 minutes of developer time after returns, 38.9 minutes of technical review and 19.4 minutes of QA. Those stage totals sum actual leases. Elapsed time also includes scheduling, recovery and handoffs.

## Recorded submissions

| Revision | Candidate | Victor's board verdict | Result from independent Chromium controls |
| --- | --- | --- | --- |
| 1 | `39e0cb7d858c` | Rejected | Partial update lost seed, reset lost the installed fixture and widening the paddle violated bounds. The supplied verifier passed all three deliberately broken pages. |
| 2 | `a7b61b433fed` | Rejected | Public state checks passed. The verifier detected hidden events and still passed a late media fetch. |
| 3 | `2e46521d73af` | Rejected | Late fetch still passed. The boolean-coordinate control failed at reset comparison without a specific integer assertion. |
| 4 | `5612ba4a7a76` | Rejected | The verifier now identified the integer field mismatch. The late fetch still passed. |
| 5 | `532de7c54e37` | Rejected | All three broken pages were rejected at relevant assertions. The CLI still consumed a following flag as the directory argument. |
| 6 | `ce39ee69d60c` | Approved | Clean page passed, all three broken pages failed at relevant assertions, and the parser identified the invalid directory argument. |

All 18 executions (three passes through six revisions) used Vite and real Chromium. Each clean page passed its own verifier. The complete check per revision, including a fresh build, took a median of 0.42–0.85 seconds with dependencies installed and Chromium already launched. The review history informed the controls. These timings measure early feedback on saved source, and do not predict how long it takes a developer to implement or repair it.

The live independent `Replay_published_ticket_with_local_model` replay of revision 1 used Victor's production callback and the configured Qwen model. It rejected the candidate in 452 seconds over 11 calls. It reported three findings, including partial updates losing the seed and a boot-order test that could pass when startup was absent. The original board review reported seven findings. Matching the verdict does not establish identical review coverage.

## Fresh author trials

The board's first submission used Adrian 4.7.15. Later board attempts and both fresh author trials use 4.7.16. Victor used 6.15.34. The inference ledger identifies `qwen3.8-flash-next` for all three sprint participants. The test host sends the production agent's requests to that model on the configured Basalt endpoint. It supplies an isolated platform and disposable Git publication. Project commands and Chromium run locally inside the isolated worker.

With the original plan, `Assigned_engineer_publishes_from_the_recorded_ticket` produced commit `606f7a1401c0` on its first assignment in 19m 40s (133 live requests). An independent clean install and build passed, all 26 project tests passed, and the standalone browser verifier exited 0. When challenged with four independently introduced defects, that verifier caught the changing seed, lost events and ignored reset. It still exited 0 when a call to `emit` fetched a prohibited audio asset. Chromium confirmed that each defect executed.

`Replay_published_ticket_with_local_model` passed the full 63,063-character submission through Victor's normal review callback. Victor rejected it in 10m 53s over eight real calls, with five findings. These included order-sensitive reset comparison, malformed state handling and prematurely disabling the hook if the canvas lacked a size at installation. The review did not identify the late audio request. Developer and reviewer service time together was 30m 33s to a rejection. Independent browser controls and review covered different defects.

Two setup runs are excluded from timing comparisons. The first failed before inference because workspace limits had not been configured. The second used the wrong npm cache path for the production shell and was abandoned. The measured runs perform a clean offline restore against the production cache path before invoking Adrian.

The second author trial appended four paragraphs of worked examples to the same original assignment. It stopped before publication at 28m 52s, after 102 completed model requests, with `workspace.command.timeout`. A retained source snapshot independently passed a clean build, 23 project tests and its standalone verifier. It caught the same three injected defects and also missed the audio fetch during `emit`, despite explicit instructions to watch requests through the final interaction. Five disconnected responses to long generations were logged in this arm, and none in the original arm. Elapsed time includes that transport overhead. The recorded terminal failure was the workspace command. These two trials give no basis for predicting a cycle-time improvement from a longer written plan.

In a fresh runtime, Adrian received that draft, the exact failing browser observation and a request to repair it. He published `ccc24ad74798` in 16m 13s over 114 live calls. Independent clean install, build, 24 project tests and the standalone command passed. The external gate saw all four injected faults execute. Each failed the candidate's verifier at the corresponding check, including the prohibited URL. The clean wrapper passed. This sequence cost 45m 04s of developer callback time before review, including the unsuccessful first attempt.

The recovery overlapped the original candidate's review on the shared model. The recovery client used the platform's default of permitting long individual generations. Its isolated worker hit the 512-thread/process limit during project tests. The operator increased only the disposable worker's limit to 1,024 and terminated the identified hung child, causing that invocation to fail. Adrian reran validation, and the separate clean verification used the resulting published archive. These changes and the retained draft make this a diagnostic recovery measurement. It cannot isolate the time effect of better instructions.

Victor rejected the recovery after 26m 45s and 18 live calls. He flagged missed requests during initial navigation, incomplete ball bounds and a network observer that could return before consuming all events. An independent Chromium control confirmed the first finding. A request injected into the page head escaped both the original-plan and recovery verifiers. A different audio URL injected during `emit` escaped the original-plan verifier and was correctly rejected by the recovery. The combined author and review service time for this sequence was 1h 11m 49s to a rejection.

Victor covered the recovery's entire 215,541-character patch. Four files changed only in line endings. Comparing the original and submitted text line-by-line with Python `SequenceMatcher` counted 5,202 changed lines, or 2,318 after making CRLF and LF equivalent. Preserving existing line endings would reduce the diff a reviewer needs to inspect. A timing improvement from this change alone has not been measured.

One final clean-start trial supplied the four-case runnable gate at planning time, named the public interface and asked Adrian to preserve existing line endings. It used the corrected client, a 1,024-thread/process limit and a 40-minute trial budget. Victor's recovery review overlapped part of this trial on the shared endpoint. After 99 completed model requests, the workspace still matched the starting files and contained no new implementation files. At the 40-minute cutoff, the retained checkpoint had added `src/scenario/scenario-harness.ts` only. There was no standalone verifier, published candidate or review handoff. Across 118 completed live requests, 39m 03s elapsed waiting for the model endpoint, including any provider-side queue time. One more request was in flight at cutoff. This trial shows that supplying an executable acceptance test alone did not make this model converge faster.

There was one fresh run per plan, with historical failures informing the examples. Across the three clean-start author trials and one recovery, Adrian published twice. Victor independently reviewed both fresh publications and rejected both. No fresh candidate reached integrated QA or Done, so the benchmark establishes earlier defect detection and a successful specific repair, without an end-to-end speedup. The two fresh publication reviews and one historical replay all used live inference. The browser probes and command exit checks are deterministic. No model upgrade or production workflow change was part of this experiment.

## Checks on other tickets

| Ticket | Deliberate failure or independent observation | Recorded result in isolated execution |
| --- | --- | --- |
| #15 | Invert the WebGL2 context guard, preserving the acquisition and throw in the file. Run the ticket's own verifier. | Both clean revisions passed. The rejected revision also passed the inverted guard. The approved revision identified the missing fail-closed guard and exited 1. |
| #17 | Serve extensionless audio with an audio MIME type during the real mouse-unlock case. Count requests on both origins independently of the game's audit. | All three clean revisions passed. Revision 1 passed both forbidden fetches. Revision 2 caught the same-origin fetch and missed the cross-origin fetch. Revision 3 caught both. These controls do not cover the subsequent QA failure. |
| #18 | Read pixels from the actual WebGL2 framebuffer at a fixed 960×540 viewport. Compare the paddle color's extent with the planned 96×16. | Revision 1 drew 192×32. Revision 2 drew 96×16. The check addresses geometry only. |

## First change to try

For overall board elapsed time, address the #15 recovery wait first. For Adrian–Victor rework, run a ticket-specific counterexample automatically against the pending submission and return the observed failure to Adrian before scheduling Victor. The developer can use the same command while implementing. For #16, start observation before navigation, exercise the last interaction, and verify that a forbidden request at either point fails the runner. `check-submission.mjs --gate --boot-probe` exercises those boundaries. The clean case distinguishes a working verifier from one that rejects every build. Keep independent review for the wider implementation and for finding gaps in the checks themselves.

For #17, exercise the trusted input while introducing an extensionless audio response on each origin, and verify the browser finishes the clean interaction without a request failure. For #18, compare the rendered paddle's measured pixel extent with 96×16 at the planned viewport. #18 also incurred a subsequent integration conflict after technical approval, adding 22 minutes of author-stage time and an 11-minute second approval. A pixel check could surface the first review issue earlier, while the conflict would still need resolution. A matched author-to-QA trial would be needed to put minutes saved against either ticket.

The local replay inputs and raw measurements are under `artifacts/prism-sprint2-benchmark`. The repeatable harness is in `tests/CSweet.TicketReplay.Tests`. All trial publications use disposable repositories.

## #15 recovery correction

Adrian 4.7.14 blocked at 05:58:45 UTC on December 6 when its negative-control validator could not match the named assertion. Version 4.7.15 added in-attempt recovery for that evidence mismatch. The first package import was at 17:39:06 UTC, the manual board retry at 17:39:52, the next worker claim at 17:40:33 and publication at 17:44. Almost all of the 11h 41m wait preceded availability of the fix.

Headquarters now recognizes that legacy diagnostic on a blocked specialist execution when a verified newer executor becomes available. It retains the existing owner and normal lease checks. The regression `Prism_15_blocked_proof_returns_to_the_same_worker_once_after_executor_update` passed once, including replay after restart, in 18 seconds. All 21 executor-update unit cases passed, including mixed product findings and the wrong stage. These timings measure the tests, not recovered board time.

## #16 automatic pre-review trial

This trial started at the original source tree with Adrian using `qwen3.8-flash-next`. On publication, a fresh worker restores the submitted Git commit, builds it, runs its project tests and exercises its verifier against six browser cases. The fault cases cover an unstable seed, lost events, an ignored reset and forbidden media requests both at startup and at the last interaction. The clean case must pass. Both media failures must identify the planted URL.

Two calibrations ran independently of the fresh result. The gate rejected the previous recovery submission in 26.7 seconds. Five checks behaved as expected, but its verifier accepted the forbidden initial request. On the historically accepted integrated commit `791c321a5153`, Rohan passed both criteria and returned runtime browser evidence in 10m 58s over 37 real model calls. This QA calibration overlapped the first fresh developer attempt on the shared model endpoint.

The first fresh attempt timed out before publication in 34m 46s over 151 model calls. The submitted verifier's browser cleanup referred to a variable outside its scope. Its Node process and Chromium remained alive until the five-minute command limit. The next assignment resumed the retained checkpoint in a fresh worker with the observed failure and the location of the cleanup bug. All elapsed-time comparisons include the first attempt.

The resumed author published `c57db7a8b833` in 11m 30s (124 model calls). Its clean case and all five negative controls passed the independent gate in 17.5s. Victor reviewed the 57,173-character patch in 8m 09s (eight calls) and rejected three defects outside that gate's coverage. The verifier could read the initial state after mutation, brick fixtures discarded their supplied alive status, and reset left the previous custom fixture active for the next partial update.

The harness automatically returned Victor's original verdict and the retained source to Adrian. Correcting the findings and producing their focused regression evidence took 28m 16s (192 calls). The new publication `c3022ee4e724` passed the six independent checks in 21.4s. The production reviewer receives the full published patch on each round in this replay.

Victor then rejected that revision in 10m 27s. He said the final request check used `prohibited` without assigning it. The actual script assigns `const prohibited = findProhibitedRequest(allRequests);` inside that check, and the independent late-media case exited 1 with the injected URL. The gate had withheld failed submissions from review, but its results were missing from the reviewer's implementation evidence.

The matched re-review used the identical patch, source and target SHAs, original publication, criteria and prior review history. It added one independent validation receipt to the eight existing ones. After 13m 22s and nine model calls, Victor approved the unchanged source and cited the Chromium controls. This reproduces a false rejection and one successful way of resolving it. A single pair of stochastic judgments cannot establish the probability of approval. The ordinary repair branch also ran on the shared endpoint during this comparison.

### End-to-end result

**The fresh replay reached Done in 1h 55m 12s, compared with 3h 45m 27s from first pickup to Done on the board.** The observed difference was **1h 50m 15s (48.9%)**. The replay clock ran continuously from the initial author launch at 03:20:24 UTC on December 7 to the independent QA receipt and terminal record at 05:15:36. The historical interval was 17:56:18 to 21:41:45 UTC on December 6. The board's additional 12h 28m in Ready is excluded.

| Stage on the successful path | Elapsed | Live Qwen calls |
| --- | ---: | ---: |
| Adrian, first attempt ending in command timeout | 34m 46s | 151 |
| Adrian, checkpoint repair and first publication | 11m 30s | 124 |
| Independent pre-review on first publication | 17.5s | 0 |
| Victor, three findings | 8m 09s | 8 |
| Adrian, fixes and proof for those findings | 28m 16s | 192 |
| Independent pre-review on second publication | 21.4s | 0 |
| Victor, incorrect missing-assignment finding | 10m 27s | 9 |
| Victor, same second publication with gate receipt | 13m 22s | 9 |
| Rohan, integrated candidate QA | 4m 34s | 31 |

Adrian, Victor and Rohan used the same local `qwen3.8-flash-next` endpoint. The independent gate used Git, npm and Chromium. The stage rows exclude handoff and experiment setup gaps that are included in the elapsed total. In the ordinary repair branch, Adrian spent another 13m 12s and 129 calls on a third publication. It passed the gate in 21.5s. That branch overlapped the matched re-review and was stopped during its technical review after the second publication reached Done.

The accepted source was `c3022ee4e724`. The harness created a two-parent merge with its exact tree, `2f1a5a700b6038d17ff7c1397a78d469690089ef`. Rohan passed **2/2 original criteria**, reported browser interaction evidence for that commit, and exercised the build, project tests, standalone scenario verifier and deliberately broken pages. The terminal record is `artifacts/prism-sprint2-benchmark/evidence-journey/stage.json`. This is a disposable harness completion. A matched full-sprint queue and repeated model trials would be needed to estimate a typical board-wide speedup.

**Carry the independent receipt into Victor's review whenever the gate passes.** The two gate runs on the successful path together cost 39 seconds. The same source was rejected without the receipt and approved with it. Victor also caught the three fixture and verifier defects that passed the gate on the first publication.
