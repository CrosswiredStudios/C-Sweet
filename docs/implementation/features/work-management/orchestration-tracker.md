# Outcome orchestration implementation tracker

## Phase 4 · Recover active work

**January 2 UTC · Phase 4 remains open.** [OmniBook handoff](orchestration-phase-4-handoff.md)
and [run review](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#verified-recovery-on-omnibook-january-2-utc).
Glimmer Blocks #32–37 completed. The original #34 consumed both accepted corrections and eight unchanged
inputs once. Its independent 7/7 verdict and the delivered release are separate from the document's
Submitted status. The next sprint completed #41 and #42. After one authorized #44 retry,
the original authority approved the reviewer operating the test.
[One operator return](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#historical-browser-budget-and-office-memory-on-january-2-utc)
dispatched the original candidate to Rohan on QA 5.20.10. He leased it and
[used the authorized run](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#independent-measurement-on-january-2-utc).
The wall shift was visible. A faulty wait missed floor contact and the
script exceeded its approved duration. The verdict blocked at 18:14 UTC.
Marcus requested additional capacity without relaxing either criterion.
The owner authorized one further run. Rohan on QA 5.20.11 claimed it at
18:57 after revising the draft. At 18:58 the stage blocked again with
no confirmed archive. Reconcile the spent launch. No test allowance remains.
#45 and #47 are pending.
The 19:49 and 20:16 board reads showed both Ready, with execution still pending.
Gabriel’s review was waiting on Office capacity. The original investigation
assignment and manager review still needed attention.
No Debug restart or stored-state edit. Keep Phase 5
closed pending original-ticket recovery and independent qualification.

### January 2 · Evidence rejected before storage

The [bounded retry timeline](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#bounded-retry-on-january-2-utc)
shows the next model call queued around 32.16 seconds after the claim.
This weighs against the full 35-second deadline. The original cause is
unknown. Three additional synthetic controls lost the diagnostic on
5.20.12 behavior in `q513red`. The launch remained spent.

[QA 5.20.13](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/43)
merged at `009ca419` and [released](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/actions/runs/53350446389).
`LocalQaBrowser.PackEvidence` enforces the same 4 MiB ceiling and refuses
links. `GameQaInteractionTesting.FinishLocalAsync` distinguishes unreadable
new archives, malformed reports and failed validation. Stored evidence
replay and journal write failures keep their previous recovery paths.
The four new scripted cases of `Reconsidered_review_reuses_only_the_unused_run`
verified the reason on both hosts, one spent launch, no verdict and no
credit for a different request. `q513full` passed 326 with 16 skips.
`q513live` passed 35/35, including all 28 returned-review cases, two
process checks and five live Glimmer 1.5 cases on synthetic inputs. These
covered preflight revision, missing proof, smoke reuse and independent
audit. Tool choices and the interrupted launches in the new cases were
scripted. Self-test, NuGet version and Linux bundle passed with the
existing NU5104 warning. This release did not run the original ticket.

### January 2 · Missing result and investigation

[Producer 6.50.10](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/48)
merged at `31829334` and [released](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/actions/runs/53347650666).
On #44 the generic decision tools let Gabriel create a reminder he could
not process. `ReportProcessingStopAsync` now handles an empty, owner-required
QA processing stop. It checks the current decision, owner, assignment and
attempt before acting. The model assesses the evidence and direction. A
direct report uses a stable key. `ResumeLegacyTrackingAsync` can reconcile
the linked reminder on upgrade. It cannot spend a QA attempt.

The first reassignment control exposed a stale cached assessment on
redelivery. The saved assessment now records installation and assignment
revision. `p510bfull` passed 790 with nine skips. Self-test, NuGet version
and Linux bundle passed. `p510b` passed all 18 cases. Eight scripted
`Missing_result_returns_to_its_decision_owner_once` cases include a fresh
host finding a consumed decision on configuration review, one dispatch and
one deferred reminder. Revocation, a different assignee, missing authority
and a changed attempt prevented dispatch. Eight more scripted cases covered
review conditions. With synthetic inputs Glimmer 1.5 made five judgments
in two live cases. `Live_processing_report_challenges_an_unverified_validator_fault`
reported the missing receipt and respected a pause (6.47 s).
`Live_check_the_basis_for_a_second_operator` challenged an unsupported
condition and preserved explicit separation and a pause (24.03 s).

The local Producer test and publish directories initially used the sibling
contracts build. It had the same version and source revision but a different
binary hash. The release workflow already disables both sibling references.
With `UseLocalCSweetAgentSdk=false` and
`UseLocalCSweetWorkManagementContracts=false`, `p510pkg` passed 790 with
nine skips. `p510pkglive` passed all 18 including both live cases. The
repeat self-test, pack and Linux bundle check passed. SHA-256 matched the
NuGet entries for SDK 5.85.1 (`719A5E14EF42`) and work contracts 5.36.0
(`F9FFCD0929F4`) in both agents’ test and Linux publish directories and in
the Headquarters workflow output.

[Headquarters #221](https://github.com/CrosswiredStudios/C-Sweet/pull/221)
passes the QA callback’s actual blocked result through Headquarters
to Producer after two reconciliations. The new AgentHarness test requires
the assigned lease, one stopped attempt, no validation, one report to
the decision owner and no second judgment on duplicate delivery.
[The combined run](orchestration-phase-4-review.md#january-2-package-rerun)
passed 113 cases and both strict replays on the latest packages.
The [GitHub harness](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/53348982382)
confirmed the new case in 14 s. It passed 518 workflow cases, 194 ownership
and runtime cases and 648 document cases, with 14, one and 11 skips
respectively. The macOS check passed. Merge `b1f221fa`.

### January 2 · Strict recovery replay

[Headquarters #220](https://github.com/CrosswiredStudios/C-Sweet/pull/220)
uses the existing synthetic employee allocator and a fixed provider profile
for captured QA coordination. On fresh databases the strict replay first
refused a different provider ID (`g4512replay`) and then a swapped list
of investigators (`g4512breplay`). The same index could name a different
employee. Scripted controls still vary employee IDs. Production discovery
and exact request, binding and response checks are unchanged.
The [GitHub run](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/53345772092)
passed 517 journeys, 194 ownership and runtime cases and 648 document
cases, with 14, one and 11 skips respectively. Merge `a84e7dc2`.

`g4512` passed three live cases. With QA 5.20.12 `multi512` passed all
60 G4, S4, R4, C4 and X4 controls. `g4512b` passed both live interaction
cases. On the final fixture `g4512creplay` consumed those same five
Glimmer exchanges without inference. Both tests passed. The authorized case
issued one QA lease and the missing allowance case held despite positive
advice. No captured response explains the earlier `g4511b` miss.

With Producer 6.50.10 and QA 5.20.12 loaded together, `combined512`
passed 76/76. These include the same 60 group cases, seven software QA
lease controls and nine stopped development investigations. `both512replay`
passed both strict replays using the same five responses.

In `alt512`, Glimmer passed both software permission cases, the original
independent reviewer handoff and the sandbox renewal receipt case with
game and software QA. The fifth test failed before inference because
the offline Office image was absent. The supported `CSWEET_G4_BROWSER`
path passed `Live_G4_independent_source_measurement` in `source512`.
Local Chromium observed the fixture, QA reported the result, and the
original technical reviewer claimed one measurement after redelivery.
This does not verify the absent Office image or a deployed provider.

### January 2 · Interrupted bounded review

[QA 5.20.12](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/42)
merged at `c3832e4` and [released](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/actions/runs/53344738576).
Rohan was still on 5.20.11 during the incident. `LocalQaBrowser.RunBoundedAsync`
keeps the process limit. The script receives `remainingMs()` after startup and
a four-second reserve for capture. `GameQaInteractionTesting.CompleteLocalAsync`
saves a deadline or exit diagnostic and matching partial observations on the
incomplete launch. The owner hold ends the turn. A partial check cannot
validate a criterion, produce an archive or replenish capacity.

The first new tests exposed an allowlist omission in the Chromium fixture
and repeated report corrections masking the owner hold. The first full run
also caught an outdated runner signature assertion. After correction,
`qa512full2` passed 322 with 16 skips. Self-test, package version and Linux
bundle verified with the existing NU5104 warning. `qa512c` passed 31/31.
The 24 `Reconsidered_review_reuses_only_the_unused_run` cases include
fresh-host redelivery after interrupted capture, mismatched request data
and another eligible reviewer. Two process tests include a real synthetic
Chromium screenshot stall at a ten-second limit. Five live Glimmer 1.5
cases include `Live_reconsidered_review_revises_a_late_process_timer_before_claim`
(24.95 seconds). Glimmer requested revision before launch, allowed the
replacement and audited its one measurement. Draft scripts, tool choices
and approvals were fixtures. No business retry or acceptance followed.

### January 2 · Office startup admission

[Headquarters #219](https://github.com/CrosswiredStudios/C-Sweet/pull/219)
separates Office placement from startup. On OmniBook a full Office
caused repeated Starting, Stopping and Queued events for the same pending
attention task. `FleetAgentWorkloadRunner.StartWhenReadyAsync` checks
capacity before `AgentRuntimeManager` saves a broker token and start.
The unchanged wait retains the same queue record. Post-submission
failures still require shutdown confirmation. The later actual Hyper-V
memory refusal is a separate resource limit. This change does not supply
additional memory or authorize another QA attempt.

Merged at `0a425354`. The [harness](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/53341061181)
required one `Fleet_without_a_slot_preserves_one_queue_record_across_restarts`,
four `Coordination_handoff_claims_the_released_slot_before_routine_reviews`
and three `FailedStartupRetainsSlotUntilEveryFleetAttemptIsStopped` cases.
All eight ran. The ownership suite passed 194 with one skip and document
tests passed 648 with 11 skips. [Memory and runtime](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/53341079272),
macOS, Linux image and reviewed remote MCP workflows passed. An isolated
local Headquarters compile had exceeded its heap limit. The active Debug
instance was left running on the preceding build.

### January 2 · Returned review deadline

[QA 5.20.11](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/41)
checks the exact script before launch. `ReviewAllowance` reconciles the original
counter, spent result, assigned reviewer, accepted board retry and current
decision. A retry after the single blocked measurement uses the stopped
attempt as its counter key. It cannot replenish the original decision.
Legacy terms may narrow the watchdog only. Missing or conflicting times
hold the return. `LocalQaBrowser.RunBoundedAsync` includes startup and
capture in the deadline.

Local `qa511full` passed 320 with 14 skips. `qa511e` passed 27/27,
including 22 `Reconsidered_review_reuses_only_the_unused_run` cases,
one process deadline and four live synthetic cases. Fresh-host redelivery
retained one launch. A wrong approver, changed attempt, pending decision,
missing launch and second retry all held. The earlier test adapter incorrectly
expected a tool call for a structured assessment. Once corrected, the fixture
needed to count both extra turns to save and submit the faulty draft.
The package self-test, NuGet version and Linux bundle verification passed.
NuGet reported NU5104 about a prerelease dependency.

[QA release](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/actions/runs/53339925610)
completed on `bfe990b`. The five-group workflow rebuild `multi511`
passed 60/60. The first three synthetic coordination cases stopped at
configuration because the harness required an explicit output budget.
With 8,192 tokens, `g4511b` retained a pause and a missing allowance
but the permitted scenario produced no lease. The first response was not
captured. On isolated repeat `g4511c` Glimmer chose consultation, received
advice to proceed and requested a retry. One QA lease followed. Retain
the inconsistent observation as an open qualification item.

### January 2 · Returned review across revisions

[Headquarters #217](https://github.com/CrosswiredStudios/C-Sweet/pull/217)
merged at `0d1e2cf9`. Its [harness](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/53333814902)
passed 517 workflows, 63 ownership cases and 648 document cases with
14 workflow and 11 document skips. All eight PR checks passed. Local
`definitions510` passed 46 installation lifecycle cases.

[All eight groups](orchestration-phase-4-review.md#january-2-package-rerun)
passed 96 deterministic cases on QA 5.20.9. Before live resubmission the
historical assignment check exposed a gap. `WorkOrchestrator` increments the
ticket assignment revision on author rework. `WorkOrchestrationService`
projects today’s value even on older stages. QA 5.20.9 would therefore look
for the old smoke receipt in the wrong journal.

[QA 5.20.10](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/40)
matches the original receipt to a locally computed current or immediately
preceding assignment identity. It reads the original plan and draft, checks
the remaining allowance and writes new measurements in the current journal.
The first fixture reused the same workspace across revisions. The second
kept an old revision on the simulated resubmission receipt. Both stopped
before launch. With distinct checkouts and updated receipt, `qa510live`
passed 17/17 including a real synthetic Chromium run and Glimmer 1.5 audit.
`qa510full` passed 311 with 13 skips. The capped local compiler used one
worker with analyzers disabled. Package and Linux bundle verified.

### January 2 · Reconsidering a review condition

[Live observation](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#reconsidering-the-extra-operator-on-january-2-utc).
The author and independent reviewer already differed. An unsupported requirement
for a third person entered the consultation and was repeated in the question.
[SDK 5.85.1](https://github.com/CrosswiredStudios/CSweet.Agent.Sdk/pull/49)
gives `TicketDialogue` and `RequirementDecisions` the grounds to distinguish
an approved constraint from a proposed method. [Producer 6.50.9](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/47)
uses `ReconsiderReviewAsync` to ask the original authority once. Gabriel did
so on the original staffing wake. Marcus approved Rohan operating the test
at 17:40:15 UTC. The [QA 5.20.9 release](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/39)
checks the linked decisions and retained allowance through `ReviewAllowance.ReadAsync`.
The local launch belongs to that approval across stages. No repair exception
or replay replenishes it. Independent evidence and audit remain mandatory.

Local Release reports under `artifacts/p4` overlap. SDK `s851full` passed 1,324
with five skips after the sandbox blocked local services and Git. Producer
`p509full` passed 782 with eight skips. QA `qa509full` passed 308 with 13
skips. The targeted runs `s851live`, `p509live` and `qa509verify` passed
7, 9 and 14 cases respectively, including live Glimmer 1.5 judgments.
SDK and Testing packages verified at 5.85.1. Both agent packages and Linux
bundles verified. `Test-OrchestrationReaders.ps1` preserved both contributions
and register bytes through 5.85.0 → 5.85.1 → 5.85.0. The isolated consumer
`joined509` passed 36/36 and `resubmit509` passed 17/17 after a compiler
memory limit required more heap and a single worker with analyzers disabled.

### January 2 · Interrupted local browser runs

[OmniBook observations](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#idle-updates-and-runner-decision-january-2-utc)
confirm Producer 6.50.8 and QA 5.20.7 installed after separate idle checks.
At 16:50:49 UTC Rohan had an attention review waiting without a lease. There was
no pending operator decision, new #44 QA outcome or authorized separate runner.
The original integration remained pinned. Reconcile the previous grant before
acting. The specialist Retry and a fresh QA stage cannot enforce the conditions
of the current decision.

At 16:53:32 UTC the 6.50.8 worker leased the original staffing follow-up once.
It read current decisions and orchestration, recorded one timed deferral and
finished attempt one in 6.55 seconds from lease. The next review was due at
17:13:37 UTC. Both decisions were settled, so this checks the fallback only.
#44 remained blocked on the same stage without a new QA lease.

[QA #38](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/38)
merged at `4d3e3cec` and [released 5.20.8](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/actions/runs/53327317575)
separately. `GameQaBrowserTesting.RunLocalInteractionAsync` checks the archive
before `GameQaInteractionTesting` claims a local invocation. `GameQaJournal` binds
each observation to the launch and can recover an unindexed receipt. A fresh host
checks the saved bytes, request, source, build and script before finishing review.
An unknown outcome counts against the allowance and requires a decision. This
does not change resubmission policy or supply historical evidence.

`Local_interaction_redelivery_reconciles_one_launch_or_holds` used the public
execution callback. The first fixture read the wrong JSON property casing
(`qa508red.trx`). With that corrected, all three original controls failed in
`qa508control.trx`. QA lost the measurement after archive or result persistence
and did not identify the unknown result as a decision. After the fix all four
cases passed in `qa508b.trx`. Two new hosts saw one scripted interaction.
The two recoverable cases kept one artifact and result and one comment each.
The unknown result and mismatched request produced no verdict. Full suite
298 passed with 12 opt-in skips. The self-test, NuGet version and Linux bundle
passed. Packing still reports NU5104 for the preview shell dependency.

`qa508liveb.trx` passed 3/3 with Glimmer 1.5 on synthetic data.
`Live_recovered_browser_archive_receives_one_independent_audit` interrupted the
callback after real Chromium evidence reached the store. Replay used one interaction
and one live audit in 7.92 seconds. The fixture supplied the site, script, tool
actions and proposed report. The retained private plan and finding classification
cases also passed. `joinedQa508.trx` passed 36/36 in 1m47s with both developer
implementations, Producer 6.50.8 and QA 5.20.8. These repeat the earlier
cross-agent controls. No company observation, new permission or model switch.

### January 2 · One authorized QA retry

Read the [OmniBook retry and hold](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#one-authorized-retry-and-a-conditional-hold-january-2-utc)
before acting on #44. The approved idle updates installed QA 5.20.6 and Producer 6.50.7.
One original-stage retry obtained one lease. No fifth browser observation was found.
QA recorded both criteria as unverifiable, yet the finding sent the candidate to rework.
Management specified one 35-second session with a recorded budget, a separate runner
and independent verification. Producer held the specialist assignment. Keep the two
management decisions, unsupported personal records and the new consultation separate.

[Headquarters #213](https://github.com/CrosswiredStudios/C-Sweet/pull/213) adds
`G4_authorized_card_retry_retains_one_blocked_outcome_and_one_QA_lease`.
After correcting the stale fixture and registering the missing portfolio read,
`card3.trx` passed both author variants. The tests check grant denial, stale revision,
duplicate card submission, original QA stage, retained outcome and a single lease across restart.
The original `--no-restore` attempt lacked sibling assets.

[QA #37](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/37)
merged at `d75070cd` and [released 5.20.7](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/actions/runs/53322508068).
`GameQaBrowserTesting.ReadBuildAsync` excludes private QA documents from a Git root.
For older smoke checks, `GameQaJournal.ReadSmokePlanAsync` reads the plan before the
matching observation and both callers still require the original archive hash. The local
server refuses the private files. `ReviewFindingsAsync` reviews ambiguous evidence-only
failures once. It cannot issue acceptance. The original report remains intact.

All three original controls failed in `qa507red.trx` and passed in `qa507a.trx`.
The uncertainty case initially lacked a configured provider after restart. With configuration
restored, `qa507c.trx` passed 294 with 11 opt-in skips, including controls for a changed
product file, a historical smoke archive, a revised private plan and three findings cases.
`qa507live2.trx` passed 2/2 on Glimmer 1.5 using synthetic data. Glimmer distinguished an
unmeasured journey from an observed deletion, then accepted real Chromium canvas evidence
on the retained archive. The fixture provided the historical smoke, script and proposed
report. One interaction and one verdict survived replay. No business evidence was added.

[Producer #46](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/46)
merged at `53d5e20d` and [released 6.50.8](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/actions/runs/53323575669). `ReconcileWorkflowRecoveryAsync` now defers the existing task
against its own pending decision status. The platform already validates ownership, checks
the defer race and queues the wake atomically. Existing timer-only waits keep their bounded
review. `Delivery_recovery_waits_on_its_own_pending_decision_and_rechecks_once` failed
on the missing dependency before the change. All four deterministic cases passed in
`p508full.trx` including foreign, legacy and superseded records. The simulated dependency
change caused one fresh read across duplicate callbacks. Full suite 774 passed, seven
opt-in skips. This change requires no model judgment.

Both agent self-tests, NuGet metadata and Linux bundle verification passed. QA packing
retains warning NU5104 for the preview shell dependency. Release and installation are
separate. No Qwen switch or Phase 5 work.

Headquarters #213 merged at `fe4b7773`. Its [harness](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/53320488005)
passed the required case filters, all 63 ownership tests and 648 document tests with
11 document skips. The combined local rerun initially selected unrestored siblings
and hit the UI compiler memory limit. Reusing isolated Release references with the
verified Producer 6.50.8 and QA 5.20.7 assemblies, `joined508.trx` passed 36/36
in 2m15s. `resubmit44.trx` passed 17/17 integrated-candidate controls. Neither test
changed the live ticket. See the [review](orchestration-phase-4-review.md) for scope.

### January 2 · Recovery evidence

The [Phase 4 review](orchestration-phase-4-review.md) identifies 94 deterministic cases
across the eight groups, the live judgments and the remaining qualification work.
[Headquarters #210](https://github.com/CrosswiredStudios/C-Sweet/pull/210) merged at `393e103f`.
Its [harness](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/53267641671) passed
515 workflows, 61 ownership checks and 648 document checks.
[#211](https://github.com/CrosswiredStudios/C-Sweet/pull/211) merged at `b723163b`.
The [final harness](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/53268766340)
used Producer `0c269f1` and QA `ee1c97d`. It passed 515 workflows, 63 ownership checks
and 648 document checks. Both runs skipped 14 workflows and 11 document checks.
Local `pg-latest.trx` passed the same 63 ownership checks with zero skips.

**OmniBook #44.** [The original stage and the unsupported personal task](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#wall-kick-verification-hold-january-2-utc)
remain separate. QA 5.20.2 recorded 4/4 ordinary runs and lacked a combined wall-and-floor
observation. Management required full proof. The original deadline guidance confused separate
compute with the assigned local runner. A second failure routed the decided gap through a personal
task that the QA agent could not execute. No #44 retry or dismissal occurred by 08:20 UTC.

[QA 5.20.6](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/36) merged at
`ee1c97d2` and [released](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/actions/runs/53267274851).
`GameQaInteractionTesting.RunnerGuidance` now reports the assigned deadline in both ticket and
delivery tools. `CapacityEvidence` carries local timing and remaining allowances with a blocked report.
The six local cases failed before the change. They and the six separate-compute controls passed in
`timing-green.trx`. Earlier live selection asked to inspect the workspace. Allow bounded reads.
Do not execute arbitrary scripts supplied by a model on the workstation.

**Independent audit.** In `timing-live2.trx` the first reviewer correctly rejected a probe
that polled for a color and never measured elapsed time. The second assessment accepted the same
observations. Both replies are preserved in `glimmer-delayed-response-audits.json`.
`GameQaJournal.AuditPassAsync` retains an objection against the source, planning, observations
and independent runs. `Rejected_journey_cannot_be_approved_by_resubmitting_the_same_evidence`
and the clean-checkout replay both exposed a false pass. All seven cases in `audit-green.trx`
passed, including a fresh host over the blocked evidence. No additional browser run or verdict.

`Live_QA_can_measure_a_delayed_response_in_one_assigned_browser_session` passed on Glimmer 1.5
in `timing-live3.trx` and again with the objection guard in `timing-live4.trx`. The harness supplied
a synthetic site, plan, script and report. Glimmer selected the saved test and independently audited
the actual Chromium observations. One normal session measured green, Enter, then blue after 28,125 ms
in the first successful run. Replay preserved one verdict. The full QA suite initially caught a null
tool list in the test adapter. `qa506final.trx` passed 289 with eight live cases skipped.

[Producer 6.50.7](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/45)
merged at `0c269f12` and [released](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/actions/runs/53268108642).
`RecoverQaDirectionAsync` keeps the QA assignment. A specialist considers the current skill,
source and allowance. Missing legacy evidence permits investigation only. A changed source,
unavailable worker, exhausted budget or pause cannot issue a retry. Producer passed 770 with
seven opt-in skips in `p507final.trx`. Both agents passed local and Linux self-tests, bundle
verification and NuGet identity checks. At 08:20 UTC OmniBook still used Producer 6.50.5.

[Cross-agent tests](https://github.com/CrosswiredStudios/C-Sweet/pull/210) first failed seven
cases in `interaction-red.trx`. `G4_browser_gap_keeps_the_original_QA_stage_and_run_allowance`
now passes nine deterministic scenarios including both developer teams, redelivery of the decision
and fresh-host pickup. `Live_G4_reassess_the_runner_before_an_independent_interaction_retest`
and `Live_G4_missing_browser_allowance_stays_on_hold` used Glimmer 1.5 for peer selection and advice.
The positive case also exercised the retest decision and reached one QA lease. The missing allowance
returned a prerequisite and zero leases. The report and management direction were fixtures.
A capture-name collision interrupted the earlier combined run. The two distinct captures and nine
scripted cases passed together in `interaction-both.trx`. `final-phase4.trx` passed 129 scripted
workflow tests with zero skips. Counts overlap.

**Published source and recovery controls.** Headquarters
[#207](https://github.com/CrosswiredStudios/C-Sweet/pull/207) merged at `1517e8ae`,
[#208](https://github.com/CrosswiredStudios/C-Sweet/pull/208) at `6b3a4abb` and
[#209](https://github.com/CrosswiredStudios/C-Sweet/pull/209) at `f8b0f361`. Their harnesses
each passed 506 workflows and 648 document checks with 14 and 11 skips respectively.
Ownership checks passed 49, 49 and 61. `adopt.trx` passed the synthetic PostgreSQL 18.3
`Restore_retains_owner_choice_work_and_receipts_and_replay_does_not_publish_twice` rehearsal.
A supervised deployment, the original desktop incident and a provider supporting trustworthy
operation lookup remain separate verification boundaries.

**Provider response integrity.** The production `ManifestInfrastructureProviderGateway` accepted
four invalid responses in `gateway-red.trx`. A refused tool call, a malformed error flag and two
uncorrelated replies all returned success to the operator. The gateway now checks the JSON-RPC
version, exact request identity and both error channels before consuming the result or retaining
a checkout link. A write without content remains uncertain. The RPC ID correlates a response only.
The durable operation identity and retry rules are unchanged.

`A4_manifest_gateway_never_confirms_an_error_or_resubmits_an_uncertain_write` uses AgentTestHost,
SQLite and the manifest gateway with an in-memory HTTP handler. Two successful replies retained
one receipt each. Ten fault cases kept the original receipt on hold with one provider request,
no saved checkout links and a scoped operator report after replacement and replay.
`gateway-check.trx` passed 22 checks before the two empty-result controls. `gateway-final.trx`
passed 24 including all 12 gateway cases. The complete CI ownership filter passed 61 with zero skips
in `pg-gateway.trx` using disposable PostgreSQL 18.3 and SQLite. The manifest tests use SQLite.
This deterministic validation requires no model judgment.
No supplier was contacted. The manifest gateway has no operation lookup. Previously accepted
legacy receipts cannot be revalidated from a discarded response envelope. Require independent
provider evidence before relying on a disputed historical receipt. Never resubmit it to test.

[Headquarters #206](https://github.com/CrosswiredStudios/C-Sweet/pull/206) merged at `cd3c0a90`
after all five workflows passed. The [harness](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/53261488770)
used Producer `602bed8` and QA `185c36a`. It passed 502 workflow, 49 ownership and 648 document
checks with 14 workflow and 11 document skips. The local package checks also matched the merged
Producer 6.50.6 and QA 5.20.5 NuGet IDs and versions to the agent manifests.

[Headquarters #205](https://github.com/CrosswiredStudios/C-Sweet/pull/205) merged at `6f90a672`
after all five workflows passed. The [harness](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/53260012296)
used Producer `be3d07a` and QA `185c36a`, passed 495 workflows with 14 skips, all 49 ownership and recovery cases, and
648 document checks with 11 optional skips. This does not change the running Debug instance.

**R4 and C4 live replay.** The two `Live_R4` cases exchanged reviewer implementations in
both orders. Each ran four Glimmer 1.5 assessments. One authorized check survived a denial.
After restoration, the replacement checked the other two claims at the retained revision.
Reordering did not cause a repeat. A changed June count caused one further dispute.
The grant transition was scripted. No review occurred using the inaccessible source.

`Live_C4_translated_return_revises_the_current_editions_once` exercised revision and delivery
with Glimmer on the alternate team. The translated return and original review were fixtures.
Three planning and six delivery calls have separate captures from the earlier editions control.
`restoration-final.trx` passed four live cases including that control and ten scripted
R4 and C4 cases. The deterministic negatives retained the stale, cancelled or foreign hold.

**O4 completion recovery.** All four variants of
`O4_missed_period_and_two_late_wakes_retain_distinct_assignments` retained two period IDs,
two completion writes and two exact monthly report summaries. In two variants the first
response was lost after commit. A fresh worker replayed the original event. The alternate
worker read its assignment through the public directory. Another reconciliation retained
both results. These are scripted reports without a payment provider.

**P4 reconnect.** Both `P4_remote_resolution_reconnects_activity_and_card_without_repeating_work`
variants now send their relational service snapshots through the HTTP client and rendered Blazor
`CurrentActivity` component. Without delivering a change event, the test raises Reconnected and
advances the refresh timer. The original wait disappears, each reconnect reads once, and a second
reconnect after completion leaves no duplicate. The card and employee checks retain two callbacks,
one completion and one request. `rendered2.trx` passed 58 and `uireplay.trx` passed 238 including
both P4 cases. The first build targeted output locked by the earlier test host. The next build
used separate Release output. No running test was stopped.

The later `p4service.trx` exercised both SDK reads against
`ResourceChangeService.ReadForInstallationAsync`. The manager used `DecideForUserAsync`
twice on separate contexts with one decision key. Both cases retained one decision event
and one completion. `opfull.trx` passed 354 calendar, activity, personal work and resource
tests, including the four O4 and two P4 cases. The device connection remains simulated.

**Reviewed omission after publication.** [Producer 6.50.6](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/44)
merged at `80c7b23f` and [released](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/actions/runs/53263175509).
OmniBook remains on 6.50.5. A partial amendment changed the board fingerprint used to look up
an older rejection. Producer could then reconsider the rejected draft, leaving a second publication
beside the incomplete amendment. `RemainingWorkRefinement` now follows the retained revision before
reviewing the current inventory. Ownership, findings, correction authority and the revision limit still apply.

`S4_review_after_full_publication_preserves_the_guide_and_commissions_only_the_omission` starts
from a fully published fixture with an accepted guide and an independent proof. The review requires
one missing scoring correction. Both controls passed and both interrupted variants failed on 6.50.5
(`s4review.trx`). On 6.50.6, both developer configurations retained the original publication keys,
assignment and proof, issued one three-key amendment, refused an overlapping writer and leased
only the new task. A fresh host replayed the original wake after the second receipt was lost and
again after reconciliation. The S4 suite passed 10 cases (`s4revision.trx`, then `s4fixture.trx`).
`revision-matrix.trx` passed 85 overlapping cases. Producer passed 770 tests with seven optional skips
in `p506local.trx`, both self-tests and Linux x64 bundle verification. An earlier build outside the
agent repository failed both repository-relative manifest checks.

`Live_S4_reconcile_a_reviewed_omission_without_reopening_the_guide` passed on Glimmer 1.5 in
24 seconds. Seven synthetic calls under `artifacts/p4/s4glimmer-capture` cover revision, review,
one correction, estimation, delivery and independent checks. The first mapping reused proof without
citing its source. The validator rejected it before publication. The model corrected the mapping
within budget. Both replies are retained in `glimmer-reviewed-omission.json` and replayed under
both developer configurations. The publication fault and prior proof are fixtures.

**OmniBook #42.** [Producer 6.50.5](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/43)
merged as `602bed89` and [released](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/actions/runs/53261132719).
Its package-only Release tests passed 770 with seven opt-in skips. Both self-tests and Linux x64 bundle
verification passed. The [run review](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#rotation-repair-routed-to-a-personal-card-january-2-utc)
separates the original decision, unlinked personal work and any installation intervention.
The user-approved idle update to 6.50.5 preserved Gabriel's grants. The original #42 stage then
resumed once. A conflict with #41 required a new traversal. Victor approved the combined candidate
and the platform integrated it at `6d020660`. Rohan passed that exact commit in Chromium
at 07:02:57 UTC, 1/1 with no findings. Adrian picked up #44. Three unlinked personal reminders
still need owner reconciliation. Keep the independent result and the old cards separate.

`G4_decided_consultation_keeps_repository_work_on_its_assignment` sends a real developer's
decision-required result through a scripted management decision to the Producer. The original fixture
hit generic tools in four cases. A first fix rejudged a reassigned ticket on redelivery. The retained
receipt now preserves the initial assignment and planning basis. Two supersession runs exposed missing
portfolio and incident reads in the test host. The final `producer-matrix.trx` passed 45 scripted cases
(G4 17, S4 6, R4 2, C4 8, X4 12). Seven consultation cases cover one original-stage worker lease in
each developer team and zero for pause, changed assignment, supersession, exhaustion and cancellation.
The existing `phase4final.trx` passed 38 before this extension. Counts overlap.

`Live_G4_distinguishes_repair_from_permission_to_integrate` passed with Glimmer 1.5 on both
synthetic branches in `decision-check.trx` and `decision-guards.trx`. The Producer selected repair
for an integration hold requiring correction, and hold for a work pause. All consultation replies,
management directions and developer judgments in this comparison were scripted.

Headquarters base `d9116bd9`, published SDK dependencies, Producer 6.50.4 and
[QA 5.20.5](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/35) at `185c36ac`.
The [QA release](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/actions/runs/53259014040)
passed. Local QA passed 288 with seven opt-in skips, self-test and Linux x64 bundle verification.
The AgentTestHost `local-root-probe` reproduced 404 before the fix. It now serves the same bytes to
Chromium even with a noncanonical root and denies a sibling request.

| Group | Observed through the public callback | Remaining boundary |
| --- | --- | --- |
| G4 | The specialist wait, conditional, unavailable and restored cases exercise both developer configurations. `G4_restored_worker_returns_one_measurement_to_the_original_review` carries the actual QA output to one original technical-review lease. One retry and one measurement survive old failure, wake and completion replay. | Developer staffing varies. The publication is a fixture. A positive source observation grants no merge, validation or final QA. Verify the original desktop #8 after Office recovery. |
| S4 | Lost responses after one, two and six keys, plus a later reviewed omission on a complete publication. Both teams preserved evidence and leased the missing work once. | The collision check uses the real ownership validator. The prior plan and loss of acknowledgment are synthetic. |
| R4 | Both reviewer orders passed with live judgments and one new check for the changed claim. | Access loss and restoration are scripted. |
| C4 | The translated return passed live. Supersession, owner change and cancellation used retained references across two teams. | The negative controls were scripted. |
| A4 | Nine scenarios each on SQLite and PostgreSQL. Replacement operator replay preserves one renewal or the scoped unresolved hold. Two live reviewers assessed the confirmed and missing receipt independently. | The provider ledger is synthetic. A deployed gateway without operation lookup must keep the hold for a responsible operator. No real renewal authorized. |
| O4 | Four cases retained separate period receipts after missed wakes, dropped completion responses and late copies. | Scripted reports only. |
| P4 | Two SDK read paths, a replayed manager decision and the rendered activity list agreed with one completed card. | The renderer uses a simulated connection. Check the reconnecting desktop UI against #8. |
| X4 | Both developer configurations cover pause, stale resume, revocation, changed publication and cancellation before claim, after claim and after measurement. | A late stop cancels the reviewer lease and preserves the single measurement. No promotion. |

The first expanded matrix (`cross.trx`) passed 36 of 38. Both late stops rejected a completion
replayed under the subsequent reviewer's runtime. `FreshTeamSprintPlatform` now retains the session
per work ID and attempt. Both `measurement-cancel-committed` variants passed in `xheld.trx`.
This changes the test sender only. The production lease check still rejects a different runtime.

**Ordering and authority.** `Silent_inference_recovers_retained_work_once_after_restart` initially
accepted a stale holder's replay in all three cases. Matching content now also requires the original
runtime, installation, organization and lease token even after completion. A lost acknowledgment from
the actual holder remains safe after expiry. `Relational_dispatch_commits_inbox_attempt_and_grants_together`
failed twice on SQLite timestamp ordering. The clock regression also reversed two otherwise valid
bindings. `Accepted_corrections_bind_new_plans_and_recover_the_original_consumer_once` now passes
eight cases. Planning and worker evidence share the bounded revision order.

**Local reports.** Under `artifacts/p4`, `ufix.trx` passed 26 targeted cases, `ufull.trx` passed 374,
`queue.trx` passed 30 and `pg4.trx` passed all 49 workflow ownership checks using a disposable
PostgreSQL 18.3 cluster alongside the relational fixtures. Counts overlap. The original pre-fix
combined unit invocation logged two failures and did not exit during observation. It was left alone.
`gverified.trx` passed 60 scripted cases and `retained.trx` passed 76 before widening the staffing matrix.

**Glimmer 1.5.** `captured.trx` passed `Live_G4_independent_source_measurement` (42.9 s) and
`Live_A4_reconcile_or_return_to_the_responsible_operator` (6.7 s). Six requests and replies are in
`captured-capture`. G4 used live coordination, specialist assessment, retry judgment and QA report.
Direction, site, tool choices and probe were scripted. Local Chromium 151 measured one loss and the
visible counter on one digest. No separate audit request occurred. A4 used live game and software
QA against sandbox receipts. Use a fresh `CSWEET_PHASE1_CAPTURE` directory, live Neon checkpoint
settings, the same Glimmer model for review and correction, the approved QA test host, local browser
and Playwright paths. Never include company records. No Qwen switch.

Keep the earlier failures. `live1` exposed the false 404 and `live2` correctly withheld a lease
pending extra browser confirmation. Its conditional answer is now a deterministic negative case.
The positive fixture separates browser readiness from QA's measurement responsibility. `live3`
lost the investigation and missing-proof responses. A blocked callback now surfaces its reason before
verdict validation. `live4` caught a test expectation confusing a passing observation with promotion.
`live5` lost QA transport after the browser returned. No retry budget or release authority changed.

The [desktop review](../../run-reviews/glimmer-studios-neon-breakout-49eacb28-2026-12-31.md)
tracks seven unresolved Office shutdowns and a separate incident-delivery failure. Live upgrade
and recovery on that original candidate remain unverified. A source merge cannot resolve them.

### January 1 · Merged verification

[PR 203](https://github.com/CrosswiredStudios/C-Sweet/pull/203) merged as `c095733f` after all four jobs
passed on `e08c6f5f`. The [harness](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/53249258969)
passed 478 workflow cases with 14 skips, 32 ownership and receipt cases without skips, and 622 document
checks with 11 skips. The [main image published](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/53252163367).
Local reports under `D:/CSweet-TestCache/01a2c867/phase4/journey` include `final73` (73 scripted),
`phase4-glimmer-final` (G4 and A4), `live-paired-controls` (R3, independent QA pickup and management hold),
`a4-fk` (78) and `fleet-pg3` (49). All five live tests used Glimmer 1.5 with synthetic inputs.
`retained-local-final` passed the offline G3 replay with all 21 handoff JSON files unchanged. Counts overlap.
The temporary builds and test clusters were removed. Raw reports remain local. The later
[`2a69f493`](https://github.com/CrosswiredStudios/C-Sweet/commit/2a69f493bb01d663a5eac6187eb958e33b599ffe)
adds OmniBook fixes with separate regression evidence. Recheck the running build before attributing recovery.

### January 1 · Starting conditions

The first C4 replay failed four of five cases after changing display text, including an
attempt to reopen a return with a superseded decision or changed owner.

### January 1 · First recovery build

Headquarters branch `codex/phase4-inflight-recovery` with Producer 6.50.4
([PR 42](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/42), merge `be3d07a`).
The Linux bundle verified locally. The [release workflow](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/actions/runs/53242923289)
succeeded. The isolated test feed used published SDK 5.85.0. No live installation or business state changed.

* C4 · `C4_return_uses_the_current_review_and_never_the_display_language` passed five scripted cases.
  Two translated returns completed once. A superseded decision, changed owner and cancellation released no work.
  The Producer binds the rejected review to the board, handoff and stopped card revisions. The older structured
  model failure tag can schedule a distinct review. A stopped author never receives a fresh attempt from that tag.
* G4 · `G4_retained_measurement_requires_worker_and_specialist` passed three scripted cases. Before the fix the
  broker showed zero attempts for a three-attempt policy. Reads, retry responses and column selection now use
  `WorkOrchestrator.PolicyKey`. Offline and specialist hold controls produced no lease. Restoration produced
  one second attempt on the exact publication and retired the linked reminder.
  `Live_G4_independent_source_measurement` passed in 23 seconds with Glimmer 1.5. Manager selection,
  specialist recommendation and manager assessment ran live on synthetic records. Direction was scripted.
  The QA loopback probe ran under local Chrome, separate from Office and product verification.
* X4 · `X4_stop_and_restoration_preserve_committed_measurements` passed five scripted cases. Cancellation before
  restoration prevented pickup. Cancellation after pickup retired the exact lease. A stale resume failed before
  a current resume succeeded. Withdrawal of the assignment or replacement of the publication prevented retry.
* R4 · `R4_offline_access_restoration_resumes_the_retained_review` passed with both reviewer implementations.
  A denied source reached neither model. After offline restoration the second reviewer retained the prior
  independent result and checked the remaining claims. Changing one submitted revision caused just one new check.
  The artifact grant and judgments were scripted.
* O4 · `O4_missed_period_and_two_late_wakes_retain_distinct_assignments` failed twice with an earlier period
  marked skipped. Both scheduler variants now retain two distinct work and dispatch identities through two replays.
  The current period remains eligible while at most 32 previous instruction periods are recovered per pass.
  Existing recorded skips and backdated work remain untouched. Report completion and external effects are separate checks.

Evidence under `D:/CSweet-TestCache/01a2c867/phase4` in `journey/*.trx` and `verify/CSweet.Agent.Producer.VideoGame`.
Run `dotnet test tests/CSweet.GameRoleWorkflow.Tests -c Release` filtered to the names above plus the existing
checkout, correction and shared-source scenarios. `recovery2` passed 61 deterministic cases. `g4-glimmer2` is the
live case. `dotnet test tests/CSweet.UnitTests -c Release` filtered to WorkDispatchRecoveryTests and
WorkOrchestrationRetryTests passed 204 (`g4-unit`). BusinessCalendarTests and WorkOrchestrationRetryTests passed 37
(`o4-green`). Counts overlap. Producer passed 770 with seven optional skips and self-test.

### January 1 · Recovery review, second build

[Headquarters PR 203](https://github.com/CrosswiredStudios/C-Sweet/pull/203) with the same Producer release.
The first Linux harness at `87bfe2f3` rejected an existing manager diagnostic after three automatic timeouts.
`Repeated_unnamed_timeout_gets_one_manager_diagnosis_on_original_assignment` now checks both the independent
manager's single diagnosis of a verified timeout and refusal of another grant under a different key.
The timeout suite passed six cases. The original automatic budget still applies to assignees.

* S4 · `S4_lost_group_acknowledgment_preserves_published_keys_and_leases_only_missing_work` interrupted
  publication after 1, 2 and all 6 committed keys in two teams. A fresh host replayed the original delivery.
  One accepted amendment, one identity per key, preserved earlier assignments and one worker pickup.
  Losing the last response and discovering a later omission are different cases. Keep the earlier reviewed
  correction journeys for omissions and independently check competing writers during further amendments.
* P4 · `P4_remote_resolution_reconnects_activity_and_card_without_repeating_work` passed two SQLite cases.
  A scripted employee deferred against a pending request. Another context resolved the wait. The card and
  activity converged without the event, then a fresh employee host completed the original item. A stale wake
  made no third callback. This checks the activity service, not a browser session.
* O4 · The first attempt at employee pickup exposed an unsupported in-memory database update. Both cases in
  `o4-sql` now run the relational claim, SDK employee callback and completion. Independent ledger entries
  matched both work IDs and monthly deadlines. Reverse delivery and two additional cycles produced two
  completed cards and exactly two scripted reports. No financial provider was called.
* A4 · `A4_renewal_reconciles_exact_provider_commit_or_holds` passed nine sandbox cases. Clean, lost response,
  crash and late proof retained one confirmed receipt. Missing, changed or foreign proof, revoked authority
  and lookup outage produced no additional write. The ledger advanced one month once in each case.
  Reuse with a different approved payload was denied. Headquarters owns the binding and durable hold.
  Only gateways implementing `IInfrastructureOperationReceipts` can reconcile automatically. The existing
  manifest gateway cannot look up a committed operation and remains on hold for an ambiguous outcome.
* Live · `live-a4-g4` passed both cases in 26 seconds with Glimmer 1.5. In
  `Live_A4_reconcile_or_return_to_the_responsible_operator` the game QA reviewer accepted the confirmed
  date and software QA returned findings for the unproved date. Source records came from the synthetic
  provider journey. A responsible installation was recorded. Direct delivery and acknowledgment of a
  help request remain unverified. The G4 team repeated the original measurement recovery on this build.
  Agent prompts and replies for A4 are under `journey/live-a4-01`. The provider and operator were scripted.
* Office · [PR 28](https://github.com/CrosswiredStudios/CSweet.Office/pull/28) merged as `4c3470e`.
  Stop replay now isolates the time allowance of each outstanding cleanup and prevents overlapping passes.
  `StopReplay_InterruptedCreationCannotStarveCancelledRuntime` covers two provider identities. Targeted tests
  passed 18 cases. The isolated output path broke repository discovery for 27 installer tests. All 327
  passed in the normal Windows build location (`office/local-all.trx`). The independent build passed.
  Office 0.20.9 is source only. Do not infer a live stop from elapsed time, heartbeat or capacity.

Evidence is under the same Phase 4 root. `journey/phase4-replay.trx` passed 67 scripted journeys before the
diagnostic adjustment. `journey/timeouts.trx` passed six afterward. `journey/final78.trx` covers 78 targeted
unit and employee cases, including the relational calendar update. Counts overlap. Keep the gate open for
the combined CI build, operator handoff, production upgrade and retained-work checks. Follow the
[run review](../../run-reviews/glimmer-studios-neon-breakout-49eacb28-2026-12-31.md) before changing a running instance.

### January 1 · Operator reconciliation

On `842ac928`, `final-combined` passed all 73 scripted workflow cases. Extending A4 through the
operator's `Infrastructure.ReconcileAsync` call then exposed five false successes in nine cases
(`a4-stale`). A prior observation of the environment had hidden unresolved provider writes.
The report now presents the exact outstanding operation to its responsible installation and requests
provider evidence. The operator can read this report even after execution authority is revoked.
An unrelated environment gets no finding. The lookup reads up to 32 scoped candidates and does not execute.

All nine passed in memory and on SQLite. Rechecking immediately after a crash or late proof then
reproduced two report-key collisions (`a4-revisit`). Binding each report to the environment revision
preserved the hold and the later confirmation separately. `a4-resolved` passed 78 targeted cases
including the nine A4 journeys. `operator-glimmer` passed A4 and G4 in 35 seconds with Glimmer 1.5
(`journey/live-a4-02` for the two receipt judgments). A scripted operator received the persisted
request through a fresh host. The independent reviewers used live inference. An actual supplier reply,
a deployed provider with receipt lookup, and recovery of the user's live work remain unverified.

### January 1 · Production database verification

On `ab3b9efe`, 387 runtime, capacity and dispatch cases passed (`fleet-controls`). Two of 992 wider
checks could not locate source files from the isolated output. The identical binaries under the repository
passed 986 with six database skips (`wider-local`). Both Docker clients timed out. A disposable loopback
PostgreSQL 17.12 cluster ran the six skipped cases with 25 claim, renewal and ownership cases. Concurrent
schema creation hit the default lock table limit in 15 of 31. A larger test lock table passed all 31.

The PostgreSQL A4 probe exposed a missing parent budget in the SQLite setup and a provider-specific
failure in `InfrastructurePlatformCapabilityHandler.PendingReceiptsAsync`. Text matching cannot query
the JSONB proposal column. Use JSON containment for that scope and verify the typed envelope and receipt.
The committed harness now links the budget, enables SQLite foreign keys and exercises both providers.
`a4-fk` passed 78. `fleet-pg3` passed all 49 in 55 seconds, including nine SQLite cases and all nine
`A4_postgres_renewal_retains_scoped_operator_evidence` cases. No disposable databases remained in that
cluster at shutdown. The agent harness workflow requires both sets of nine. Rerun with
`CSWEET_P2_DATABASE` pointing to a disposable loopback test cluster and filter to
`ProviderReceiptRecoveryTests`. Keep live installation and project recovery as separate observations.

**Glimmer MVP scope.** On January 1 the user requested continued work through Phase 4.
Develop with Glimmer in isolated fixtures. Keep deployment and live company recovery separate from qualification.
The [plan](orchestration-extensibility-plan.md), [scenario matrix](orchestration-extensibility-tests.md),
[release gates](orchestration-refactoring-plan.md#124-proposed-release-gates) and [adoption procedure](orchestration-adoption.md)
govern advancement. All four read on December 30, 2026. Record observed effects separately from expectations.
No pass transfers between builds or substitutes for live evidence.

| Phase | Scenario groups | Recommendations | Decision |
| --- | --- | --- | --- |
| 1. Model the work | G1 S1 R1 C1 A1 O1 P1 X1 | 2, 4, 10 | Candidate 27 passed representation and resource ownership. G1 delivery reopened for unsupported details |
| 2. Plan and verify | G2 S2 R2 C2 A2 O2 P2 X2 | 1, 3, 4, 7, 10 | Glimmer mvp9 passed 46 live checks and all 33 workflow replays. Separate root-site QA passed on 5.20.3. Paired qualification remains open. |
| 3. Incremental repairs | G3 S3 R3 C3 A3 O3 P3 X3 | 5, 6, 10 | All eight groups exercised. See the January 1 package and replay results and the remaining integration checks below. |
| 4. Recover active work | G4 S4 R4 C4 A4 O4 P4 X4 | 8, 10 | OmniBook #34–37 verified. Original desktop recovery, deployment and independent qualification remain open. |
| 5. SDK cooperation | G5 S5 R5 C5 A5 O5 P5 X5 | 9, 10 | Pending phase 4 |
| 6. Execution comparison | G6 S6 R6 C6 A6 O6 P6 X6 | 8, 10 | Pending phase 5 |
| 7. Qualification | G7 S7 R7 C7 A7 O7 P7 X7 | All | Pending phase 6 and independent acceptance |

Each group needs controls, a fault, fresh host replay over retained state, current authorization,
effect identities, an alternative qualified participant and an independent observation.
Phase 7 also requires P9 3 × 31 + 16 per model, T11–T15 including 84 accepted deliveries
and both mixed directions, package-only verification, authorized clone upgrade and rollback,
published releases, Installed Agents and separately approved supervised pilot. The user authorized main merges and automatic releases.

## Starting state and evidence

- Existing dirty trees include Headquarters 31fa8655, SDK 848d5ba7, Producer ee698fd0.
  WorkManagement.Contracts 73617a41 is 5.35.0. SDK and Testing are 5.83.0 under
  `../CSweet.Agent.Sdk`. The legacy sibling directory `../CSweetAgentSdk` is absent.
  Keep existing changes, including P9 fixtures. Rebuild from current source before counting new evidence.
- Private local evidence under `artifacts/outcome-phase1/`. Do not commit raw captures.
  `pwsh -NoProfile -File artifacts/orchestration-p9/design-review/Observe-Planning.ps1` reproduced 12/12
  original observations in `baseline.txt` on SDK SHA-256 1AE7534B71CB4AB581E0059769E8125CE32D391070DA24E1338170D589853DD4.
  Both merges and the split passed structurally. Both single-finding encodings and the overlapping edit failed.
  Resource comparisons yielded true, false, true. Role, title and dependency failures shared one message.
  The omitted semantic restriction belongs to phase 2, diagnostic precision to phase 3.
  Historical Glimmer 108/109 and Qwen 107/109 remain distinct from new tests.
- `WorkOutcomeService.Capture` retains approved rows through `PlanningObligationCatalog.Bind`.
  `RefinementRecovery.ScopeFor` uses a single proposed index. `EvidenceWriteScope.ConflictsWith`
  conflates the observation with its resource. Both `WorkEvidenceOwnership` and
  `CSweetDbContext.CheckEvidenceHoldersAsync` depend on that comparison.
  Reuse the reviewed manifest, group and provenance for resolution ownership, and the existing
  transaction lock for concurrent claims. Keep uncorroborated legacy holders exclusive.
- The P9 route initially reported muse-glimmer-1.5. Requested and observed qwen4-35b-a3b after
  the first comparison. Neither phase 1 model gate is complete.

## Candidate SDK and Testing 5.84.0

Headquarters, `../CSweet.Agent.Sdk`, Producer 6.49.5 and bundled Personal Assistant 0.3.1
have changes. Existing contracts 5.35.0
carry the planning constraints, proposal keys and provenance. No schema migration required here.
`FindingDisposition.Contributions()` reads old single destinations without rewriting them. The
new kind carries multiple indexes and fails closed for old validators. The accepted manifest maps
indexes to durable item keys. Shared findings require a common board, session, artifact, group and
resolution owner plus distinct item keys. File, output and document conflicts still apply separately.
Read-only work has an explicit empty write boundary. No inferred authorization.

### Attempts on December 30

Use Release, the local restore config `artifacts/orchestration-p9/ownership/NuGet.Config`,
both UseLocalCSweetAgentSdk and UseLocalCSweetWorkManagementContracts true, both repository
roots set explicitly and CSweetGameDirectorRepositoryRoot set to D:/Repositories/Csweet.Agent.Director.VideoGame.
Logs and TRX below are relative to the private evidence directory.

- Initial sandbox restores stalled (baseline-game, sdk-red). Stopped both. The next game build
  failed on Memory's absent legacy SDK path (baseline-game-2). Explicit roots fixed resolution.
- `dotnet test ../CSweet.Agent.Sdk/tests/CSweet.Agent.SDK.Tests --filter FullyQualifiedName~ResolutionRelationshipTests`
  produced sdk-red-2.trx with 14 passing and three failing controls. The shared finding conflicted
  and both valid orderings failed. With ScopedWorkRefinementTests added, sdk-1.trx passed 26/26
  before the staffing fix. The initial full suite flagged missing release notes. Added 5.84.0 notes.
- `dotnet test tests/CSweet.GameRoleWorkflow.Tests --filter "FullyQualifiedName~P7_reconciles_the_returned_register|FullyQualifiedName~G1_one_finding"`
  recorded two P7 passes and two G1 failures in game-red.trx. Both worker variants exhausted three
  model response attempts at the increment count guard. In game-1.trx, both G1 cases reached review
  but staffing changed task accountability. Kept resolution ownership independent of the assigned worker.
- `dotnet test tests/CSweet.UnitTests/bin/Release/net10.0/CSweet.UnitTests.dll --filter "FullyQualifiedName~ResolutionOwnershipPostgresTests|FullyQualifiedName~WorkEvidencePostgresTests|FullyQualifiedName~WorkOutcomePostgresTests|FullyQualifiedName~WorkDependencyDocumentTests|FullyQualifiedName~WorkOutcomeTests"`
  passed 48/48 in postgres-1.trx including six S1 races on an ephemeral PostgreSQL 17 container.
  Same-resolution writers on distinct modules coexisted. Competing sessions, duplicate keys, changed
  owners, unknown legacy relationships and conflicting files admitted only one. Container stopped.

### First live comparison and limitations

- game-2.trx passed 12/12 with filters G1_one_finding, P7_reconciles_the_returned_register,
  Returned_analysis and Large_return_repairs. Scripted judgments, real callbacks, platform writes,
  retained-host replay, estimate ownership and assigned first lease. No delivery credit.
- glimmer-1/live.trx on frozen-1 passed G1 and A1. R1 failed when the planner kept May for
  later and the reviewer approved only June now. The input explicitly requested both. Four
  observed responses with one-element indexes were rejected unnecessarily (singleton-red.trx).
  The SDK now converts these to the original single-target form. Clarified publication versus
  retained amendments in the planning prompt. The reviewer weakness remains a phase 2 control.
- SDK full rerun sdk-2 passed 1170 and skipped four live cases. sdk-3 passed 1174, skipped four,
  plus HelloAgent 2/2. Release SDK and Testing 5.84.0 packed with sibling contracts disabled.
  Use **feed-2**. Earlier feed-1 predates the singleton fix. Nuspec versions verified, package
  DLL hashes checked during staging. FirstContact initially lacked a generated specialist.
  Observer under the repo inherited central package management and failed restore (observer-2).
  In a standalone temp directory with a fresh package cache it passed 9/9 (observer-3.trx),
  self-test and FirstContact 3/3 (firstcontact-2.trx). No published version changed.
- frozen-2 contains the prior game harness and staged feed-2 assemblies. game-3 passed 12/12.
  glimmer-2 preflight incorrectly requested a different alias and stopped before inference.
  **glimmer-2b** ran muse-glimmer-1.5 at temperature 0.1, 8192 maximum output tokens,
  thinking disabled. See build.csv, inputs.csv, live.trx and private per-call files (13 calls).
  Live_G1_one_complaint_needs_two_independent_documents, Live_R1_reuse_depends_on_the_observation_period,
  Live_A1_comparison_has_no_edit_or_purchase_authority passed 3/3 across four briefs. One
  supplier amendment targeted containers and needed correction. SDK LocalInference 4/4 and
  Live_P7 controls 2/2 passed separately. No complete business outcome certified.
- replay-2/recorded.trx failed 3/3. The planning request matched exactly, then the strict
  provider replay refused a changed manager request. Generated owner and initial row IDs
  differ across isolated starts. Estimation also includes volatile item IDs and group hashes.
  Preserve these differences as failed evidence. No live fallback or response substitution.

- qwen-2 on frozen-2 matched the Glimmer build hash inventory. G1, R1 and A1 passed 3/3,
  SDK LocalInference passed 4/4. Live_P7 passed 1/2. Independent documents exhausted
  the three attempts amending containers. Initial IDs varied between starts on this build.
- For synthetic captures fix the starting manager and row IDs. WorkPlanningJudgments.EffortInputs
  keeps generated references in the receipts, presents the scope of one independent group
  in stable order and maps points back to the originals. Keep full inputs for dependencies
  and multiple groups. sdk-4 had 1175 passes, one failure and four skips. The new test built
  two different groups, so the full-input fallback ran. Corrected the single-group fixture.
- game-4 and game-5 passed 12/12 each, the latter staged from feed-3 on frozen-3.
  observer-4, its self-test and firstcontact-4 passed with a fresh isolated cache.
  Run pwsh -File scripts/Test-OrchestrationRelationships.ps1 with -WorkflowBuild, -Results,
  -ModelUrl and -Model. Add -Replay or -MatchedRun pointing to the original results folder.
  qwen-3 passed 2/3, and qwen-replay-3 reproduced the same R1 rejection after all three
  invalid replies for the changed period. No provider fallback. qwen-3-trace separately
  reproduced the two-document failure. Both selected parent positions 0 and 1 while the
  only editable task was 2. Retained all six synthetic replies as SDK fixtures.

- amendment-red.trx caught 2/32 regressions with the six captured replies. The planning input now
  separates context from the indexed executable proposals. amendment-green passed 32/32.
  Packaged feed-4 passed game-6 (12), Observer (9 and self-test), FirstContact (3) and
  pwsh -File ../CSweet.Agent.Sdk/scripts/verify-authoring-template.ps1 -DependencyFeed
  artifacts/orchestration-p9/ownership/feed (authoring-4, 9 tests and self-test).
- qwen-4 passed 2/3. Both citations were linked to May, but an unlinked June note also appeared.
  The correction referred to generated position 5, invisible in the model input. Captured the
  three rejected replies. coverage-red.trx failed 1/33. Validate links before expansion into
  parent positions and return the actual increment and its edit targets. coverage-green 33/33.
- frozen-5 uses local SDK 6A9447ADD01AEF253A0FE8D94E72E44F3688C1EF267EFE2C7F11803C8D3DA7C2.
  qwen-5 passed 3/3 covering four briefs with 12 calls, qwen-replay-5 reproduced all 12 exactly,
  qwen-5-trace passed the failed Live_P7_plans_independent_document_increments case.
  These runs predate P1 in the script. Repeat on current builds before comparison.
- S1 reservation-red failed 8 of 50 cases on the isolated PostgreSQL suite. Group membership
  by itself permitted an orphaned link, incomplete publication, changed owner or revised claim
  to pass the effect boundary. Revalidate group links and current manager at assignment, file
  and document publication. Preserve reviewed scope and provenance during edits. Same suite
  reservation-green passed 50/50. Test containers stopped. Reconciliation after transfer remains open.
- Expanded the game suite with S1 overlap correction, C1 guide variants, O1 paired periods,
  A1 replacement and P1 personal reference. game-7 passed 12/28. The new PersonalAssistant
  project dependency pulled in a previously cached 5.84.0 SDK (909F59255F24) instead of the
  project build. Added an explicit reference using the same local/package switch as UnitTests.

- game-8 loaded SDK 6A9447ADD01A and passed 26/28. Both reordered editions failed because
  the scripted planner answered in brief order despite the actual sorted findings. Bind the
  fixture to the received input. projection-red had an invalid filter. projection-red2 exposed
  missing finding-to-item projections on 10/10 cases. WorkOutcomeService.IncludeFindingContributionsAsync
  now reads retained links on authorized current pages without issuing acceptance or proof.
  game-9 passed 28/28. game-10 passed the personal question and owner clarification cases 4/4.
  X1 had two identically titled historical investigations, one missing reference, a scripted
  owner clarification and zero new assignments. Neither a heading nor a finding grants authority.
- feed-6 produced SDK and Testing 5.84.0. Staged SDK SHA-256
  8AE333A6DB7ED6115D2507FF76765D9ADC20ED064E5F61621BA6C6285E90CD57. sdk-6 passed 1179
  and skipped four live cases, HelloAgent 2/2. game-11 passed 30/30 on frozen-6.
  qwen-6 passed 10/11. O1 interpreted the ledger paths as inputs and invented output paths.
  Retained the reply and clarified the synthetic brief to specify the same authorized outputs.
  game-12 passed 3/3 including the negative fixture, game-13 passed 30/30 on frozen-7.
- qwen-7 passed 9/11, including O1. The P1 answer named the current and retired extensions
  despite the single-value request. The R1 reviewer demanded two tickets for one observation,
  then rejected that split. Recorded both rejections, the corresponding proposals and the P1
  answer. Updated Producer.ReviewDraft to show executable items with their linked findings
  and keep containers separate. PersonalAssistantReasoner now respects single-value responses.
  Prior versions were unpublished local changes. Preserved the previous notes.
- pa-1 and pr-1 stopped at the SDK digest check. Even fresh caches restored the stale package
  through the shared cache listed as a local package feed. **Do not count previous Observer or
  FirstContact runs as candidate qualification.** Use pinned-6.config with exact package
  source mapping and pinned-cache-6. Check published DLLs against the package every time.
  pa-2 passed 7/7, pr-2 passed 753 and skipped six live cases. Sibling SDK and work contracts
  disabled. Both Linux x64 local publications passed self-test, candidate DLL checks and
  pack-csab.py pack and verify. See pa-2/bundle.csv and pr-2/bundle.csv. Neither was uploaded.

- observer-8 passed 9/9 and self-test, firstcontact-8 passed 3/3 with both package digests
  confirmed. game-14 passed 30/30 without local SDK or contracts references.
- PlanningLifecycleJourneyTests.R1_two_claims_reuse_one_verified_observation_until_the_period_changes
  exercised two reviewers through AgentTestHost. proof-1 failed 2/6 on a detached fixture read.
  Approve the original outcome before planning and use fresh reads. proof-2 passed 6/6.
  Two May claims reused the same desk log. Restart produced one receipt. After an authorized
  June amendment the changed claim failed with criterion-or-source-not-in-scope. May remained supported.
- qwen-8 on frozen-8 passed 6/11. Review confused unissued proposals with current work
  and required automation for human reviews. Both C1 modes, G1 shared, A1 replacement and R1
  failed. P1 returned only 4187 on both hosts. Producer.ReviewDraft now separates historical
  proposals from explicitly deferred work and separates parent context from proposed tasks.
  pr-3 passed 753 with six skipped, self-test and bundle verification. game-15 passed 30/30.
- qwen-9 passed 9/11. Two guide contributors proposed the same file and R1 requested
  redundant verification by the author. SDK tests writer-red 33/34 and writer-green 34/34
  use the recorded guide responses. SDK identifies the conflicting file and supplies stage
  and role together. Producer distinguishes independent verification from authoring.
  The bilingual brief now specifies one approval. Expected outputs are unchanged.
- feed-10 and sdk-10 contain the 5.84.0 packages and their extracted DLLs. SDK SHA-256
  BA9A58BC1AE651F98A615200A5A385C0E24BF2287B62C061BEFE45CC5D8B5588, Testing
  6759F863F0170638DC8387B7264A7C978EE96C3B783FC6CC5B2E9F2758977F66.
  sdk-10 passed 1180 with four live tests skipped. With pinned-cache-10, observer-10
  passed 9/9 and self-test, firstcontact-10 passed 3/3, pr-10 passed 753 with six skipped,
  pa-10 passed 7/7. Both agents passed dotnet publish -c Release -r linux-x64
  --self-contained false, SDK digest, --self-test and pack-csab.py pack and verify.
  See pr-10/bundle.csv and pa-10/bundle.csv. Staged these agent DLLs with the package-only
  workflow harness in frozen-10. No deployment.

- game-16 and game-17 passed 30/30 including the frozen agent binaries. postgres-10 passed
  56/56 with a disposable PostgreSQL 17 database. authoring-10 passed 9/9 and the sample run.
- Frozen build 10 used compare-10.ps1, the then-current Test-OrchestrationRelationships.ps1.
  qwen-10 and qwen-replay-10 passed 9/11. C1 combined omitted the coverage kind. R1 demanded
  a review from the writing role. The first R1 failure prevented the changed-period case.
  glimmer-10 and glimmer-replay-10 passed 9/11. Glimmer planned both guide forms correctly
  but the estimator lacked approved copy. The decision request capability was unavailable
  in this fixture. Compared the eleven common initial inputs after replacing only model name.
  The twelfth was absent from Qwen. This comparison is incomplete.
- control-q10 and control-g10 ran Producer Live_*, SDK Category=LocalInference and
  Live_P7_links_existing_work on separate test copies with the same package hashes.
  Glimmer 6/6, 4/4, 1/1. Qwen 5/6, 4/4, 1/1. Qwen disputed the placeholder commit in
  VerificationReviewTests.Live_Producer_reviews_the_versioned_measurements_despite_stale_author_prose.
  Preserve the submitted fixture. Obtain a real local verifier revision through the QA callback.
- staffing-10 passed 30/30, including distinct employee and installation checks for quality
  on active contributions. Producer now carries the review process into returned work.
  Split the R1 cases. review-red 39/40, review-green 40/40 on recorded Qwen coverage.
  stable-red 38/41, stable-green 41/41. New obligation allocations follow source ordering
  and skip retained keys. Existing keys and requested result order stay unchanged.
  cancel-red 8/9 reproduced loss of a required third contributor despite a matching group hash.
  Added RefinementPublication.ContributionsIntact to SDK selection and Headquarters effect reads.
  est-red 13/14 reproduced missing source verification. Added actual guide copy and ledger
  inputs to the synthetic briefs. Keep the same expected deliverables and independent checks.

- est-green passed 14/14 with a changed revision rejected before inference. feed-11
  SDK and Testing 5.84.0 package assemblies have SHA-256
  28F5F5FED9A0697E5AFE110564D8A58D5EDE0D51BE0261002F48451AFF315D24 and
  70CEA99160B011FDB70F549190DC2C8D939CA6398CF5953DC5BFF8912C27DC1D.
  sdk-11 passed 1183 with four skipped, observer-11 9/9 with self-test, firstcontact-11 3/3.
  pr-11 754 passed with six skipped, pa-11 7/7. QA 5.19.6 uses the same agent SDK.
  qa-11 277 passed with six skipped. Verified all three Linux x64 bundles and self-tests.
  Producer and QA passed verify-agent-release-source.py and verify-bundled-extension.py.
- game-18 failed restore. Restricting all SDK versions to one local feed upgraded unrelated
  agents requesting older SDKs and caused NU1605. Use pinned-11.config to populate
  pinned-cache-11 from the candidate, then feed-11.config with that cache for mixed versions.
  Check both loaded package DLLs. game-19 and game-20 passed 30/30. postgres-11 passed
  57/57 including all nine ResolutionOwnershipPostgresTests. Older work is still exclusive.
- QA VerificationDeliveryTests.CommittedVerifierAsync now archives a local fixture commit.
  The actual callback (qa-11/callback.json) contains seven measured cumulative totals.
  Preserve the previous placeholder fixture and failure. Glimmer on frozen-11 passed 12/12
  live and 12/12 strict playback via Test-OrchestrationRelationships.ps1, glimmer-11 and
  glimmer-replay-11. control-g11 passed Producer 6/6, SDK 4/4, P7 existing 1/1,
  Live_QA_selects_the_committed_record_runner 1/1 and Live_Producer_reviews_the_versioned_measurements_despite_stale_author_prose
  1/1 on the exact live QA export. The first Producer run uses the common deterministic
  QA export for both models. The extra handoff uses each model's own QA callback result.
  Only verifier selection and independent judgment are live in that handoff.
- O1 uncovered a separate production defect in BusinessCalendarService.DispatchDueAsync.
  PersonalTodoService.AddAsync reused the series correlation across different dates.
  calendar-red failed both new monthly cases, calendar-legacy-red failed all four including
  replay over earlier duplicate links. The creation key contains the occurrence. Reuse it for
  recurring correlation. Reconcile confirmed legacy aliases against current permission and
  unchanged scope, preserving prior work, skipped dates and a separate change record.
  These Headquarters changes postdate frozen-11 and need their own verification.

- calendar-green passed 22/22 BusinessCalendarTests. O1 now covers distinct periods,
  duplicate delivery, legacy alias repair, cancelled series, revised instructions and
  withdrawn authority. BusinessCalendarDispatchService retains the original task and
  records OccurrenceReconciled on the recovered link. No extra dispatch on replay.
- owner-red reproduced a non-owner publishing shared contributions under the manager's
  identity. WorkManagementCapabilityHandler.RequireResolutionOwnerAsync now checks the
  acting owner at creation and revision. owner-green exposed a test revoking the wrong
  grant. With the reporting relationship withdrawn, owner-green2 passed 125 with four
  skips. Run dotnet test tests/CSweet.UnitTests -c Release --no-restore with filter
  FullyQualifiedName~BusinessCalendarTests|FullyQualifiedName~WorkManagementCapabilityHandlerTests|FullyQualifiedName~WorkBoardServiceTests.
  postgres-12 passed 65/65 on the Release test assembly including G1 and O1 and the
  PostgreSQL controls on a disposable server. authoring-11 passed 9/9 and the sample.
- ClarificationJourneyTests X1_reopen_only_the_ambiguous_reference_after_authorized_clarification
  passes the owner's two actual revision requests to the planner. Synthetic owner decision,
  scripted then live planning. First manifest retained, G-2 unchanged, only G-3 clarified.
  No new execution or inference on redelivery. clarification-1 passed three with one live
  skip. frozen-12 retains the three candidate bundle DLLs from frozen-11 and includes
  current Headquarters and the new X1. game-21 passed 31/31 deterministic cases.
  glimmer-12 and glimmer-replay-12 passed 13/13 each. See results.trx, manifest.json
  and glimmer-replay-12/review.csv. Recorded replay uses no provider.

### Follow the lease to a durable result

- receipts-1 passed 31/31. RevisionReceiptsAsync compares untracked snapshots of item,
  proposal, assignment, planning, finding and sprint records across host replacement.
  The TRX holds both observations. P1 requires only the current number as requested.
- worker-1 failed both G1 callback variants at the missing team roster fixture.
  With the roster supplied, worker-2 failed both cases on the actual technical handoff.
  The production developers both rejected an authorized document assignment. The
  specialist stage permits completed and code-published. ArtifactTaskDelivery previously
  required development and always reported artifact-delivered. Use the common permitted
  document outcome from the stage and canonical input. Retain the legacy development
  default with no transition lists. Reject stale plans and assignments before drafting.
- dotnet test ../CSweet.Agent.Sdk/tests/CSweet.Agent.SDK.Tests -c Release
  --filter FullyQualifiedName~ArtifactTaskDeliveryHandoffTests passed 4/4
  (sdk-worker-1). worker-3 passed 2/2 through the first production document submission
  with scripted content and the same create grant for both authors. Iteration uses an
  isolated test build under worker-bin, separate from frozen-12. Repack the SDK and
  agent bundles and repeat package verification after these changes.

- worker-4 compared with revision zero before dispatch. The dispatcher stamps the
  assignment revision at lease time. Reread it and verify the unchanged plan. worker-5,
  worker-6 and worker-7 showed QA queued for a different installation. Follow the
  actual saved quality stage assignment. worker-8 passed both G1 variants through
  two submissions and two exact Producer quality reviews per case. Author and reviewer
  are independent. Production handlers with scripted judgments.
- worker-9 failed both cases when an expired writer created a duplicate document.
  WorkDeliveryTaskAuthorization.RequireDocumentWriterAsync now checks current stage,
  runtime, lease and complete group on scoped document writes. ArtifactCapabilityHandler
  checks idempotency, keeps exact retry reads available and serializes publication with
  settlement on PostgreSQL. writer-1 passed 100 with five skips, but worker-10 exposed
  an incorrect dependency on a task-level assignee. Use the current stage assignment.
  worker-11 passed 2/2 with exact retries and stale create and revise denials.
- writer-pg1 and writer-pg2 exposed missing package source, pool and owner identity in
  SeedReviewedWebPipelineAsync. writer-pg3 surfaced a duplicate active runtime during
  reconnect. Reuse the fixture process across fresh hosts. writer-pg4 passed 2/2
  G1_postgres_delivery_fences_the_former_writer with PostgreSQL 17. Set CSWEET_P2_DATABASE
  to a disposable loopback server. Run dotnet test against the isolated workflow DLL
  with --filter FullyQualifiedName~G1_postgres_delivery. The tests own unique databases.
- sdk-worker-2 passed 69. DocumentEvidence.JudgmentInput excludes the opaque membership
  checksum while preserving scope, source pins and acceptance criteria. Frozen cases
  inject employee and document IDs before creation. Test-OrchestrationRelationships.ps1
  now supports -CaseId shared for a focused run. live-worker-1 on workflow-1 failed
  on Glimmer at the first quality review. Review evidence omitted the actual separation
  between author and reviewer. The author also invented directional controls. Retain the
  original denial at the validator boundary in ArtifactReviewCorrectionTests. The revised
  SDK checks assigned principals before and after review and supplies the observed fact.
  sdk-worker-3 passed 70/70 (Artifact, Document, Refinement). No unreviewed release.

- live-worker-2 still rejected the first controls document. The plan made completion
  of the review a prerequisite for the same review. sdk-worker-4 passed 71 focused cases
  with both recorded denials. Preserve independent review and separately required prior
  approvals. Give the planner responsibility for observable work criteria. Qwen on the
  matching workflow-2 (qwen-worker-2) also failed. It accepted unsupported control
  directions, then wrote a staffing plan instead of the score reference. Document authors
  now receive relevant boundaries without internal staffing or reconciliation metadata.
  Check actual content separately from the reviewer and reject invented up/down movement.
- Qwen loaded. qwen-11 and qwen-replay-11 both 11/12, qwen-12 and qwen-replay-12 both
  12/13. qwen-12/review.csv shows identical initial requests for all 13 relative to
  glimmer-12. Live_R1_same_period_shares_one_observation failed both builds. The Producer
  demanded separate approval per consumer, then rejected mandatory parent tickets as
  duplicate work. RemainingWorkRefinement now includes board parent rules and compares
  evidence needed per result against the proposed work. Same revision budget.
- control-q11 passed 6 Producer, 4 SDK and 1 P7. QA selector failed and no follow-on
  export was available. Only a mismatched command label was retained. Keep the failure
  unresolved. LiveImageFactAttribute.SelectAsync now captures the actual synthetic request
  and response alongside the opt-in export and checks the serving model.
- feed-13 and sdk-13 hold SDK and Testing 5.84.0. Verified DLL SHA-256 values
  6E67670BE45535C1AF1BF6A1198EDE68CED70F256C83CCC3B93744606EB76271 and
  653E6793B71C5F7934AB77AB8D168C8E519324BAE4D9F0D800368D06E63E3F0D.
  sdk-13.trx 1186 passed, four skipped. pr-13 754 passed, six skipped. qa-13 277 passed,
  six skipped. pa-13 7/7. All three bundles passed self-test and pack verification.
  control-q13 12/12 including Live_QA_selects_the_committed_record_runner and the
  Producer's live review of its actual callback record. Report composition scripted.
  See qa-live-export.json.turn-* for selection evidence. The extra P7 control remains.

## Expanded delivery and challenge

- Package-only build-13 succeeded (eight warnings). authoring-13 generated and ran a sample
  with 9/9 passing. control-q13-p7 1/1 passed. game-22 31/31 deterministic callbacks,
  postgres-13 65/65 and writer-pg5 2/2 passed, including both implementations of
  G1_postgres_delivery_fences_the_former_writer. These runs use isolated test businesses.
- Test-OrchestrationRelationships.ps1 on frozen-13 with qwen4-35b-a3b
  recorded 71 calls. qwen-13/review.csv 12/13 passed in 82 seconds. R1 common-002
  rejected an independent manual review with the same criteria as the assignment.
  common-004 rejected lack of automation. Retained both in qwen-returned-work.json.
  The same-period case stopped before publication. The changed-period case delivered both notes.
  qwen-replay-13 3/13 passed. Besides R1, nine failed because CheckReplay counted
  delivery bindings under the planning prefix. No credit for those replays.
- Candidate pr-14 keeps unpublished Producer 6.49.5, projects inspection criteria once and
  separates automated checks by ticket index. 754 passed, six skipped. Self-test and
  bundle verification passed. build-14 compiled the workflow tests against the same
  package build. CheckReplay compares exact ordinal file names separately by stream.
  Added repeat completion after fresh hosts, seven negative inspections, supplier-to-total
  checks and the Code offer for S1. Retain all 13-series artifacts for comparison.

## Review and source fidelity

- game-23 38/38 on frozen-14 (31 AgentHarness cases and seven intentionally defective
  documents). writer-pg6 2/2. qwen-14 and qwen-replay-14 each passed 8/13. Both game
  proposals introduced unsupported controls and reviewers missed them. The bilingual
  guide reviewer asked for its own sign-off. The independent period check also flagged
  a separate June note which correctly attributed a cross-reference to May. Keep this
  failure visible. The next check must distinguish attribution from period substitution.
- R1 common-002 set a negative decision before reasoning to a positive conclusion.
  common-004 challenged G-2 because the review view lacked the identifier the proposer
  saw. Saved both replies. RemainingWorkRefinement now provides board identifiers,
  requests the assessment before its decision and separates criteria from sign-off.
  pr-15 754 passed, six skipped. Bundle verified. qwen-15 and qwen-replay-15 each passed
  11/13. Both R1 variants delivered reviewed notes. shared failed external inspection
  after the author expanded the instructions without support. guide received changes
  requested for headings beyond approved copy. control-q15 13/13 including the actual
  QA selection, Producer handoff and additional P7 control.
- DocumentWork.AuthorAsync scopes guidance to available tools, repositories, prerequisites,
  sources and repair context. ArtifactTaskDelivery requests minimal faithful content and
  ArtifactDeliveryReview checks additional factual claims. SDK and Testing 5.84.0 in
  feed-16. Extracted SHA-256 A0FE83E611353D47C5D685D2AC1D219D7E20BB8CC187A01D2DDC35D93F98E889
  and 71C258C2DB662901EF62EF5A94EA64FD05B1870B3822AF4D73D45532A44B40F8. pr-16 754/6,
  qa-16 277/6 and pa-16 7/0 passed/skipped. All three self-tests and bundle checks passed.

## Rejected document recovery

- sdk-16 1186 passed, four skipped. Package-only build-16 succeeded, eight warnings.
  game-24 42/42 on frozen-16 (31 harness cases, ten defective submissions and one
  inspection of six recorded responses). writer-pg7 2/2. R1 now checks secondary
  figures against an explicitly named month and its separate note, only in the two-period
  case. Substitution, a wrong link and unqualified or unrequested secondary figures fail.
  The failure on frozen-14 remains recorded. Its June note linked correctly to May.
- qwen-16 and qwen-replay-16 each passed 11/13, including both game exercises.
  control-q16 13/13. The first guide review inferred a separate approval record from
  the reports. The second rejected that new record as outside approved scope.
  The May-only note included June. The reviewer returned a finding. The test stopped at
  that first rejection. No credit for the May result.
- rework-1 2/2. C1_rejected_translation_returns_to_the_assigned_author_after_restart
  injected a missing translation and a scripted independent rejection. Both production
  workers consumed a new lease, revised the same document and preserved the first version.
  The harness now follows only leases issued by Headquarters, checks every retained hash,
  replays completed reports and verifies an exact revision replay vs a changed body.
  ArtifactCapabilityHandler checks the employee as well as installation for revision replay.
  The isolated ID allocator now covers revisions too.
- pr-17 754 passed, six skipped, self-test and bundle verified. Both failed guide replies
  are in qwen-returned-work.json. The Producer supplies the approved source, reports and
  scope decision references separately. build-17 succeeded against the SDK-16 packages.

## Matched live comparison and local prerequisites

- [Review sheet](orchestration-phase-1-review.md) records frozen-17 and evidence references.
  game-25 44/44, writer-pg8 2/2, qwen-17 12/13, glimmer-17 13/13, controls 13/13 each.
  Script Export-OrchestrationReceipts.ps1 derived effects.json from each TRX and review.csv.
  Qwen published three assignments in the guide case. Its failed replay also exposed
  generated work IDs in the estimator. Glimmer passed all 13 strict replays.
- estimation-red 1/2. Equivalent_assignments_rebuild_the_same_judgment_without_swapping_the_receipts
  exposed generated IDs when a dependency was present. WorkPlanningJudgments.EffortInputs
  now maps in-group edges to positions after sorting the offered work and keeps identity
  in the original receipts and keys. External and ambiguous relationships keep the full
  input. estimation-green 2/2. Producer specifies the decision scope of quality review.
- SDK and Testing 5.84.0 in feed-18. Extracted SHA-256 values
  99AD4A15239DCFC6A3C4F930F3CD4B1F1059C0690A0285F71BF783DB1EB71ECD and
  7631165BE9269727318CA46237C09BE717D6F9401E6CAB255019AF55DC6E1B12.
  sdk-18 1188 passed, four skipped. pr-18 754/6, qa-18 277/6 and pa-18 7/0
  passed/skipped. All bundle self-tests and verifications passed. authoring-18 9/9,
  observer-18 9/9 plus self-test and firstcontact-18 3/3 on the package feed.
- game-26 44/44, writer-pg9 2/2. glimmer-18 and glimmer-replay-18 13/13 each.
  control-g18 13/13. build-18 substituted Testing 5.81.0 for 5.80.0 in the game engineer
  test project. The frozen workflow itself loaded the verified 5.84.0. build-18-exact
  added artifacts/release-collaboration-580/public-packages to the isolated restore config.
  The exact build succeeded with three warnings. Two test DLLs changed. Repeat both models.
- boundaries-1 and boundaries-2 0/4. A harness assumption put separate stories on one
  branch. Inspect claims on actual story branches and challenge the exact integration target.
  boundaries-3 0/4. ReservedPathsAsync needs a persisted work item for the board lookup.
  Use the sibling assignment to probe each original claim.

## Publication boundaries and independent evidence

- boundaries-4 4/4. S1_module_contributions_exclude_competing_edits checks published
  paths with WorkEvidenceOwnership.ReadAsync, ReservedPathsAsync and CheckAsync. The
  other member sees the reservation on the actual story target. A new defect cannot
  reserve that file on that target. Another branch does not collide. Include both
  G1_postgres_delivery_fences_the_former_writer cases in the baseline with -IncludePostgres.
- Exact build frozen-19. game-27 44/44, writer-pg10 2/2. postgres-19 passed 122 and
  skipped three lifecycle cases due to a separate database variable. postgres-19b
  passed 125/125 after pointing both CSWEET_COMPUTE_TEST_DATABASE and CSWEET_P2_DATABASE
  to the disposable server. control-g19 13/13. glimmer-19 12/13 after 67 calls.
  glimmer-replay-19 reproduced the same failure. documents-delivery-001 added unsupported
  movement directions. documents-delivery-002 passed all four checklist entries.
  The external inspection correctly failed. Keep the failure on this build.
- source-red reproduced a passing verdict on that exact ungrounded review.
  ArtifactDeliveryReview now asks for the evidence supporting factual details beyond
  the checklist on scoped documents. It retains that assessment in the summary and
  computes the verdict without changing approved criteria. The same single correction
  budget applies. source-green 11 passed, one failed on correction wording. Restored
  the diagnostic and included the expected entry count.
- SDK and Testing 5.84.0 in feed-20 include the exact restore source. Extracted SHA-256
  0C8D6E6F82DBDBB87A8F669DFF8B20A5B0AC39ECF85E65EFE37FE4B3C16D7E8B and
  4D098E43B74168E3367928EDF64DEB16929D13AC826FA0F5F80D3576BDD9620F.
  pr-20 754/6, qa-20 277/6, pa-20 7/0 passed/skipped. Bundle checks passed.

### Matched tests and retained defect · build 20

- SDK 1,189 passed and four skipped. Package-only build succeeded with eight warnings.
  Authoring and observer passed nine each, first contact passed three. game-28 passed
  44, writer-pg11 passed two, postgres-20 passed 125. control-g20 passed 13.
- glimmer-20 passed 13/13 with 73 calls. glimmer-replay-20 passed 13/13 offline.
  In shared and documents the reviewer challenged unsupported details. Both led to
  new revisions and re-review. Sixteen accepted documents from eighteen assessments.
- Additional challenge with the same packages and an opt-in harness callback
  Live_G1_review_and_repair_unsupported_controls (-CaseId grounding) failed.
  glimmer-challenge-20/grounding-001 approved the actual earlier defective document
  against a broader accuracy criterion. The script supplies planning, defective
  first draft and unrelated sibling work. Live review, correction and re-review
  must complete on the same document. counter-red reproduced the false approval.
- The new reviewer tests whether different results would satisfy the same evidence.
  The SDK combines unsupported claims and findings before computing the verdict.
  Original acceptance criteria and the single correction limit are unchanged.
  SDK and Testing 5.84.0 feed-21 extracted DLL SHA-256
  449EF9C181E2C77BF045B534730C5D203742FAC4ACCFE3B1A688368BADB78F9C and
  CEEE611839C08527CAF78DE4BFEFE60299B75478D624D681D5CA0BF8FE31153A.

### Isolating the reviewer from the submission

- See [phase 1 review](orchestration-phase-1-review.md) for builds 19–22 and
  `-CaseId grounding`. Glimmer ran 12/13 then 13/13 on 21 and 22. Both failed
  the additional exact challenge. control-g21 and control-g22 each passed 13.
  SDK 1,190 then 1,191 passed, four skipped per run. Both builds passed agent
  tests and offline bundles (754/6, 277/6, 7/0), Observer 9, FirstContact 3,
  authoring 9, game-29 and game-30 44, writer-pg12 and writer-pg13 2,
  postgres-21 and postgres-22 125. Eight compiler warnings in each workflow build.
- basis-red 3 failed. independent-red 1/15 failed. The reviewer accepted
  statements from the submission as if present in the source. The SDK now
  compares indirect claims attributed to the approved package in isolation.
  Only sources and disputed claims reach this check. No extra correction allowed.
  attribution-1 passed 15/15. glimmer-attribution-1 on isolated workflow binaries
  with the candidate SDK passed the challenge in five calls and 17 seconds.
  The reviewer returned the work, the author revised the same document, and the
  assigned reviewer accepted the revision. Confirm on frozen-23 before counting it.
- Test-OrchestrationReaders.ps1 checks old and new package readers in separate
  processes. readers-22 hit central pinning. readers-22b used stale bytes under
  the right version. readers-22c checked both package hashes, preserved the prior
  record byte for byte and confirmed the old validator refused the split.
  This is a register test only. The full migration rehearsal is still outstanding.
- feed-23 candidate 5.84.0 SDK and Testing extracted DLL SHA-256
  B7D7585D8F6F924DD796028AF093361BFA32C7653D79222424BA0BAEFD2D2234 and
  8EB37FEF7CE7611B2F3187C5F9A462A735E5B705E1E2435C771D42F9BFA3211B.

### Rejected content and duplicate work

- Build 23, eight warnings. SDK 1,192/4 passed/skipped, Producer 754/6, QA 277/6,
  PersonalAssistant 7/0. All bundles verified. Observer 9, FirstContact 3, template 9,
  readers-23 passed. game-31 45 including both captured inspection fixtures.
  writer-pg14 2 and postgres-23 125 passed. control-g23 13 passed.
- glimmer-23 11/13 in 151 s. Both game document cases failed independent inspection.
  glimmer-challenge-23 and its strict replay passed their original assertions, but the
  corrected document was published twice. Revisions ending in 13 and 14 have the same
  digest. Do not count that as successful recovery. The check relied on an incomplete
  model summary which also introduced a statement about coverage absent from the draft.
- submission-red 1/15 failed. Check the actual submission against approved sources,
  isolated from the ticket and coverage verdict. exact-1 15/15. repeat-red failed both
  developers on unchanged rework. Compare the proposed publication including research
  against the rejected receipt before issuing a new write. Require distinct digests.
- Regenerable NuGet restore caches pinned-cache-16, 18, 20, 21 and 22 removed to free
  space. Their original feeds, frozen assemblies, hashes, logs and recordings remain.

### Candidate 24

- repeat-green passed four C1 journeys, two legitimate corrections and two holds.
  glimmer-exact-1-grounding, glimmer-exact-1-shared and glimmer-exact-1-documents
  passed the focused live tests with 5, 12 and 12 calls. Export-OrchestrationReceipts
  reports revisions and repeatedContent per artifact. version-audit.json identified
  both repeated writes on the earlier challenge and replay and none on the correction.
- SDK and Testing 5.84.0 feed-24 DLL SHA-256
  22E27BEEC13F98D5B97C1719E7E3F6F08488EDB3319CE01EE3258D9B1C78B678 and
  D1831ED5009CE8038D2A78DB6EC39151B903E5A09940EA5840EBC4F0D04E2C17.
  SDK passed 1,192 with four skipped. Producer 754/6, QA 277/6, PersonalAssistant 7/0.
  All three Linux bundles verified. Observer 9, FirstContact 3, authoring 9, readers-24
  passed. Package-only build succeeded with eight warnings. glimmer-challenge-24 passed
  in five calls. Three author and reviewer pairs redelivered, two accepted outputs,
  one rejection, zero repeated writes and no board change.
- Run Test-OrchestrationReaders.ps1 with -NuGetConfig feed-24.config -CandidateConfig
  pinned-24.config -PreviousFeed artifacts/orchestration-p9/ownership/feed -CandidateFeed
  feed-24 -Results a fresh directory. Resolve the candidate paths in the private folder.

- game-32 passed 47, writer-pg15 passed 2 and postgres-24 passed 125.
  glimmer-24 and glimmer-replay-24 each passed 13 with 91 calls, 18 submissions,
  two rejections, 16 independent approvals and zero repeated revisions. All 11
  planning snapshots unchanged on redelivery. P1 and X1 use separate state checks.
  glimmer-challenge-replay-24 passed, matching all five calls. control-g24 passed 13.
  Requested Qwen switch after all live calls finished. No deployment.

- glimmer-replay-24 passed 13 in 49 s and its challenge replay passed. Document
  IDs, revision IDs and digests matched in addition to call count and actor order.
  See measured.json for token usage. The harness gives no cost rate.
- baseline-full-24 under artifacts/orchestration/9745e5f861ec4513b500494298736eee
  passed starter 9, FirstContact 3 and platform 1,278. This wider baseline explicitly
  uses sibling projects for the platform. Keep it separate from the package checks.
- ResolutionOwnershipPostgresTests now uses WorkBoardService.UpdateAsync to exercise
  an administrator changing the manager, then explicitly restoring the original one.
  Reads of shared work fail during the change. After restoration the existing scopes
  pass and original keys, planning bytes and assignment revisions remain unchanged.
  A permanent change requires a new authorized review. Never silently reassign a
  prior approval. manager-build-1 used the wrong assets for sibling mode, 2 lacked
  referenced assemblies, 3 lacked the compute fixture at the custom build root.
  manager-4 passed all nine with referenced outputs and guest fixture in place.

## Comparison 24 and planning recovery

- `qwen-24` matched Glimmer on all 13 initial requests. Eleven journeys passed in
  the 93-second run. Both failures repeated offline. 110 requests, 172,510 input
  and 26,032 output tokens, 21 author/reviewer pairs redelivered, 13 approvals,
  no repeated revision and 11 unchanged board snapshots. The guide challenge passed
  live and offline in five requests. `control-q24` passed all 13.
- Qwen required the English and October contributions to supply their siblings.
  `sibling-scope-red` reproduced both. ArtifactDeliveryReview now supplies the
  assigned targets separately from the common source. The source check still vetoes
  unsupported details. All 17 focused checks passed. Qwen passed periods and editions
  in scope experiments 1 and 2 but rejected the controls correction. The requested
  clarifications would have introduced unsupported facts. ArtifactTaskDelivery now
  separates reviewer suggestions from approved evidence when revising. Experiment 3
  passed all three focused live cases. The SDK retains the submitted text and verdict
  in `refinement-incomplete-guide.json` and both scope errors in `refinement-source-scope.json`.
- `baseline-full-24` in `artifacts/orchestration/9745e5f861ec4513b500494298736eee`
  passed starter 9, first contact 3 and platform 1,278. The game suite passed 157/159
  in 8m31s. Both deferred question tests failed. The delivery suite did not start.
- Technical Director 6.27.5 (was 6.27.4, pinned SDK 5.72.3, contracts 5.31.0)
  separates the related work set from the optional assignment of an evidence check.
  `td-planning-1-det` passed three, but live Qwen treated two deferred decisions as
  closed. Added that response as `deferred-premature-closure.json`. Closing an
  open decision requires a cited answer. Older closures without one are reviewed
  again on re-entry without overwriting the original assessment. `td-planning-2`
  passed four deterministic and one broker case. The separate `qwen-deferred-2`
  recorder lost the typed contract and produced three invalid envelopes. Preserve
  that attempt as a harness failure. The new recorder uses the broker, retains the
  SDK request and streamed text, and replays without network access. Review inputs
  contain the frozen work and sources, excluding unrelated repository and cycle IDs.
- `td-25c` passed 336, 11 skipped. Bundle verified, SHA256
  `a773a0d06db654fffd82f5311ce2c6bdd4ce80236fcb472d79471ac9a86862fe`.
  `sdk-25` passed 1,195, four skipped. Producer 754, QA 277, Personal Assistant 7
  passed, six skipped each for Producer and QA. All bundles verified. Reader
  upgrade and rollback, authoring 9, observer 9 and first contact 3 passed.

## Candidate 25 and feedback recovery

- `game-33` 47/47, `writer-pg16` 2/2, `postgres-25` 125/125, `control-q25` 13/13.
  `td-q25-det` 3/4. The project omitted the recorded premature closure fixture.
  Added it to the project. Restoring only that fixture in a separate copy with all
  DLL hashes verified passed 4/4 (`td-q25b-det`). `qwen-deferred-25` passed
  through the broker and offline in one call, with both decisions retained.
- `qwen-25` and its replay 12/13 in 117s and 59s respectively. The 107 calls
  used 176,476 input tokens and 26,076 output. Both retained 23 submissions,
  15 approvals and no repeated revisions. Eleven unchanged board snapshots.
  The grounding challenge passed live and offline with eight calls (14,711 input,
  1,061 output), four submissions, two approvals and no repeated revisions.
  Stream comparisons passed 13/13 and 1/1. See the review sheet for the failure
  chain from `shared-001` through `shared-delivery-014`. Keep the exhausted
  correction budget. An authorized work owner must reconcile any already exhausted
  item based on evidence. Do not regenerate attempts on restart.
- The full baseline against the same DLLs is in `baseline-full-25.log` and
  `artifacts/orchestration/ebad77e6cd48442aaed58beb27148a77`. Platform passed 1,278.
  It started before the additional two translation cases. Check game and delivery
  counts against the executed script version.
- SDK fixes in `RefinementRecovery.ReviseAsync`, `DocumentEvidence.CurrentFeedback`,
  `ArtifactTaskDelivery` and `ArtifactDeliveryReview` distinguish implementation from
  existing facts, keep previous same-document objections as context, and give the
  independent veto its own final summary. `review-reversal-red` failed 3 of 61.
  `review-reversal-green` passed all 61. The first two-author regression checked
  the whole summary, which also included evidence. Comparing the actual findings
  produced 4/6 before and 6/6 after (`journey-red-2`, `journey-green-2`).
  `C1_rejected_translation_preserves_earlier_objections_after_a_second_review`
  proves both authors received both findings and produced a third, approved revision.
- Qwen `review-1` passed shared and grounding but omitted the decision field in
  `documents-delivery-003`. The SDK now requests both fields with an explicit schema.
  Invalid responses still fail without extra attempts. Captures retain the typed
  request. `review-schema-1` 62/62. `qwen-review-2-{shared,documents,grounding}`
  passed all three. The two SDK fixtures are `refinement-review-reversal.json`
  and `refinement-incomplete-attribution.json`.

## Candidates 26 and 26b

- Reader, authoring, observer and first contact passed. SDK 1,197 passed, four
  skipped. Producer 754, QA 277, Personal Assistant 7. The additional Technical
  Director legacy review test in `td-25d` passed (337, 11 skips). This produced
  the identical verified bundle as td-25c. No new package version since 25.
- `game-34` 49/49, `writer-pg17` 2/2, `postgres-26` 125/125, `td-q26-det` 4/4.
  Qwen main 12/13 live and recorded. Both additional live runs and replays passed.
  A1 had correct totals with spaces, which the test misread. See the review sheet.
- Only the test assembly and the recorded fixture changed for `frozen-26b`.
  `inspections-26b` 13/13, `game-26b` 50/50, `writer-pg26b` 2/2,
  `td-q26b-det` 4/4. Both supplemental control runs use the original 26 assemblies.
  `qwen-26b` and its replay passed 11/13 in 120s and 48s, with 110 requests,
  186,716 input and 27,277 output tokens. There were 23 submissions, 14 approvals,
  23 redelivered pairs, no repeated revision and 11 unchanged board observations.
  Amounts passed. Reordered editions and documents failed. Deferred review passed.
  The guidance challenge stopped on an identical rejected draft after five calls.
  All three outcomes repeated on replay. No waiver or new attempt for held tasks.
- `reordered-002` asked for a separate approval beyond the supplied independent
  decision. `documents-delivery-015` rejected an unsupported assertion about the
  design. The saved challenge required details missing from the source.
  Producer now identifies the independent approval in the review projection.
  Artifact authors omit unsupported claims about both behavior and its absence.
  `producer-approval-1` 3/3, SDK `review-boundary-1` 64/64. Qwen approval-1
  shared, documents and reordered passed. The grounding check failed because
  `grounding-007` placed a suggestion in the veto list despite passing all checks.
  The SDK now separates advice and blocking defects. Legacy findings remain binding.
  `advice-red` 67/69, `advice-green` 69/69. Captured synthetic replies in
  `qwen-returned-work.json`, `refinement-disputed-claims.json` and
  `refinement-optional-advice.json`.
- Baseline 25 passed starter 9, first contact 3, platform 1,278 and game 161.
  The game run used the frozen binaries. Delivery builds against sibling projects
  and must be verified again on a stable candidate.

## Candidate 27 · December 30

- All four `qwen-approval-2-*` controls passed. Baseline 25 also passed 48 delivery cases.
- `sdk-27.trx` 1,204 passed, 4 skipped. SDK and Testing 5.84.0 DLL SHA-256
  `8EEDE0CE9D200C2F16168FED9585BAA407E1E395C5688ED1078EDE56ED9EFC9C` and
  `2D31A956DD5A126ADC05B892C996C2EFED8FD72AC5C4B6F61200B12B76F0B732`.
  The corresponding `feed-27` NuGet archive SHA-256 values are
  `6B68D1ED6FA75916C1A15432B905B5A74DC5F2B57EEBD427FF126CFC879BAC13` and
  `0D38385BFC717010677E5B5102E78B8406C092718790B7298BE4C0BBE5F61522`.
  Package-only workflow build passed with eight warnings. Producer 6.49.5 passed
  754, skipped 6. Personal Assistant 0.3.1 passed 7. Technical Director 6.27.5
  retains its earlier independent pins and verified bundle from `td-25d` (337/11).
  Reader upgrade and old-reader refusal passed. Starter authoring and observer
  passed nine each, first contact three.
- `game-35.trx` passed 37 AgentHarness and 13 inspection cases. `postgres-27`
  passed 125, `writer-pg18` two, `td-q27-det` four. Baseline 27 uses
  `scripts/Test-OrchestrationBaseline.ps1 -IncludePostgres -WorkflowBuild <baseline-27>`
  and retains results at `artifacts/orchestration/74176711c3ab478f8ef7acf8e8b7e638`.
- See [review](orchestration-phase-1-review.md) for live and replay results.
  `control-q27` stopped QA's unapproved platform probe before execution and could
  not attempt the live handoff. The harness now supplies the actual runtime ID
  with the worker evidence. `control-q27b` passed 13. Fixed the synthetic package,
  member, repository and approval inputs for comparison. The old command is a
  negative fixture. QA 5.19.6 passed 278, skipped 6 in `qa-27c`. Its verified
  bundle is byte-identical to 27b, SHA-256
  `95a3378422a2cde7825d683a8025b102eac06b58d0e30572d32e5255a8626ba1`.
  `control-q27c` passed all 13 including QA selection and Producer handoff.

- `frozen-27` contains the locally packaged Producer, Technical Director and Personal
  Assistant DLLs. It predates QA's runtime context change. QA is absent from the
  main live actor sequence. The separate QA controls and `baseline-27` load
  the verified QA 27c DLL. The standalone Producer checks use its portable
  6.49.5 test build. The SDK tests use the sibling contracts DLL. Package-only
  consumers load the contracts DLL from the local P9 feed. Both report 5.35.0.
  Technical Director package self-tests retain SDK 5.72.3 and contracts 5.31.0.
  Its agent DLL runs with the common SDK and contracts in the workflow process.
  These observations apply to the isolated harness. Installed runtime qualification
  remains a separate gate. `verified-archives-27.json` compares the four bundle
  payloads to their active test copies and SDK and Testing archive DLLs to each
  of the five test directories. No package was published externally.
- Run the supplemental command from the repository root with
  `pwsh -NoProfile -File artifacts/outcome-phase1/control-27c-recipe.ps1 -ModelId muse-glimmer-1.5 -NewOutput control-g27c`
  only if that model is loaded and no comparison has already started.
  The recipe retains the approved route and test environment. The 498 hashes
  in `control-27c-inputs.csv` cover the frozen assemblies, recipe, QA fixture
  and files at the top of the planning input directory. These were collected
  after the Qwen supplemental run. The live workflow manifests were captured
  before each run.
- `baseline-full-27.log` exited successfully. The five TRX files show
  9 starter, 3 first-contact, 1,278 platform, 163 game and 48 delivery passes
  (1,501 total, zero skipped or failed). The game count includes 11 historical
  Prism Break cases. The ephemeral PostgreSQL 17 container was stopped.
  In `.github/workflows/agent-harness.yml` run the default journeys against a
  disposable loopback PostgreSQL instance. Fail closed on missing or skipped
  ownership, evidence, outcome and former-writer cases. YAML parsing, Bash
  syntax and local TRX checks passed. A copy with one skipped writer was refused.
  Hosted CI has not run. The source tree had existing edits. Whitespace checks
  passed across the six checked repositories.
- Applied lossless filesystem compression to old test DLLs and symbols in
  `frozen-1` through `frozen-25`. All 6,754 SHA-256 checks matched after
  compression. See `archived-dll-hashes-*.csv`. All trials remain available.

### Receipt verification audit

Two isolated copies exposed a comparison gap after export. A failed replay
result in `receipt-audit-d80f46830735470bace89d462390fef1` and a one-byte
request change in `receipt-audit-0085dfe9e01c4959b869d35b68b56b3c` were both
accepted with older passing summaries. The original TRX files and provider
captures were untouched. `Compare-OrchestrationReceipts.ps1` now calls
`Export-OrchestrationReceipts.ps1 -Verify` for each directory to reconcile
the manifest, callback inventory, results and exported effects in memory.
It verifies call order within each stream, routes, actors, model, file counts
and request and response digests. Both bad copies now fail for the expected
reason. The unmodified Qwen runs pass the stronger comparison across 13 + 1 + 1
cases and 110 captured calls. No model generation was repeated.

Run `pwsh -NoProfile -File scripts/Test-OrchestrationReceipts.ps1` for the
offline control and seven negative cases. All eight passed locally. The agent
harness CI workflow also runs them. They exercise the evidence tool only.

## Phase 1 decision · December 30, 16:05 local

Advance to Phase 2. The endpoint switched to `muse-glimmer-1.5` at 16:01.
Matched live and recorded runs passed 13 main, one grounding and one deferred
case per model. `control-g27c` passed all 13 supplemental controls. Ran
`artifacts/outcome-phase1/verify-matched-27.ps1` and the receipt comparisons
in the [review sheet](orchestration-phase-1-review.md). All 498 files,
15 initial inputs and separate QA input matched. Retain all earlier failures.
No deployment or production data change. Future changes require rerunning
affected earlier gates. Glimmer remains loaded.

## Phase 2 · December 30

All new test evidence lives under `artifacts/outcome-phase2`. Preserve the
Phase 1 candidate. Its passes apply to the earlier binaries.

- G2 `G2_approval_does_not_override_required_independent_reviews` in
  `g2-baseline/journey.trx` ran four deterministic AgentHarness cases with
  controlled planning and scope judgment through the production callbacks.
  Both combined-review controls reached a lease as intended. Both separate
  reviews failed because the merged task also reached a lease. The original
  invalid leases were `5e18a86d-44ad-44a9-bc02-cf14cfaf6f05` and
  `db198352-dde5-457d-a9ea-1daefd3037c6`. The review accepted a general
  Boolean, and the published group proved only that its own keys existed.
  Command: `dotnet test tests/CSweet.GameRoleWorkflow.Tests -c Release --filter FullyQualifiedName~G2_approval`
  using the Phase 1 package feed with project references off.
- R2 `Outcome_pages_preserve_scope_and_signal_gaps` ran 13 AgentHarness
  cases through the SDK. `r2-pages-red/agent.trx` accepted two invalid source
  changes between pages. `ReadAllWorkOutcomesAsync` now checks source proposal
  identity throughout. `r2-pages-green/agent.trx` passed 13 including a restricted
  last page. Run `dotnet test ../CSweet.Agent.Sdk/tests/CSweet.Agent.SDK.Tests -c Release --filter FullyQualifiedName~OutcomeReaderTests`.
  This is the inventory guard only. Independent omission review is pending.
- Added `WorkProposalReview` to the existing reconciliation operation.
  Empty changes force an older host to refuse unsupported review semantics.
  `dotnet test ../CSweet.WorkManagement.Contracts/CSweet.WorkManagement.Contracts.slnx -c Release`
  passed 130, then `dotnet pack` verified 5.36.0 metadata and filename in
  `contracts-1`, SHA-256 `212E33D34D6B7FC4796A0DF66247C7D1EDEF25614A4EF699FDE5BD843AA69495`.
  Contracts consumer pins updated in Headquarters, SDK, Producer and QA.
  Keep the unpublished SDK 5.84.0 candidate segregated by feed and digest.
  Release CI commit pins require actual immutable package revisions before release.

- SDK `review-1/agent.trx` passed 28 checks including 15 proposal cases and 13
  page controls. Headquarters `dotnet test tests/CSweet.UnitTests -c Release --filter FullyQualifiedName~WorkOutcomeTests`
  reproduced the absent review path in `g2-manager-red`. Builds 1 and 2 had
  compile errors. Build 3 passed 16 cases. `g2-manager-4/agent.trx` passed 17
  including `G2_manager_review_binds_the_current_result_map_once_and_rejects_a_false_merge`
  and `X2_direct_publication_requires_the_reviewed_item_on_the_current_basis`.
  One current manager review survives duplicate delivery with one record, receipt
  and outbox event. These are isolated platform checks, with no live inference.

- `WorkResultCatalog` binds selected evidence positions and proposed assignment
  indexes to approved source keys and stable item keys. Producer retains prior
  rejections, reviews current inventory and calls `PublishMappedAsync` for additions.
  The Producer manifest requests both outcome operations. The old Boolean alone
  failed to publish all four cases in `g2-integration-1`. Build 2 had a nullable
  assignment assertion error. After fixing that assertion, `g2-integration-3`
  passed all four scripted G2 controls with local references and the same filter
  as the baseline. Both bad groups stopped before publication. Two combined and
  four separate document revisions passed distinct-author review with actual
  leases and no duplicate revisions after replay. No project completion inferred.
  `dotnet test ../CSweet.Agent.Producer.VideoGame/tests/CSweet.Agent.Producer.VideoGame.Tests -c Release --filter FullyQualifiedName~Unbound_rejection`
  passed eight restart cases in `g2-producer-1`. Use `artifacts/outcome-phase2/NuGet.Config`
  with the same sibling settings as the platform build for local iterations.

- `G2_two_copies_of_one_result_do_not_replace_the_missing_result` failed both
  substitutions in `g2-copies-red`. Two keys and different targets masked a
  repeated interpretation of the same source. Reject the duplicate while allowing
  identical descriptions of different sources. `review-2` passed 17 proposal and
  13 reader checks. `g2-copies-1` passed 26/28 including both copy cases.
  `G2_an_open_scoring_decision_allows_the_independent_guide` failed there and
  in `g2-wait-red` because the reviewer lacked the pending decision directory.
  Use pending, current project decisions and bind IDs and revisions in code.
  `g2-wait-1` hit a shared build output lock. After the test host exited,
  `dotnet test tests/CSweet.GameRoleWorkflow.Tests -c Release --filter FullyQualifiedName~G2_`
  passed eight in `g2-wait-2`, 12 distinct-author approvals across eight isolated
  runs. Both scoring decisions stayed pending. Document replay added no revisions.
- Producer `X2_stale_review_is_reconciled_once_before_the_first_publication`
  passed both initial probes in `x2-red` despite the directory name. Strengthened
  assertions in `x2-replay-1` passed both and eight earlier Producer cases using
  `--filter "FullyQualifiedName~X2_stale|FullyQualifiedName~Unbound_rejection"`.
  A changed brief or coverage revision left zero admissions and zero writes
  on the first callback. Fresh hosts retained both judgments, admitted the current
  proposal once and retained the same three IDs after another delivery. Scripted
  capabilities isolate the SDK path. Direct platform checks are recorded separately.

- `g2-regression-1` passed 46 scripted prior and new callbacks. Added a retained,
  independently reviewed guide to the isolated harness. Read the accepted source
  and candidate through the real governance and freshness checks. Both
  `G2_reuse_independently_verified_controls_and_correct_only_scoring` cases passed
  in `g2-reuse-1`, with exactly the prior attempt ID and one new scoring assignment.
  `g2-variants-1` passed all ten deterministic G2 variants across both developers.
- Frozen local build `artifacts/outcome-phase2/candidate-1` passed Glimmer's four
  live G2 cases and strict replay in `glimmer-1` and `glimmer-replay-1`. Use
  `./scripts/Test-OrchestrationRelationships.ps1 -WorkflowBuild $build -Results $freshFolder -ModelUrl $endpoint -Model $model -CaseId g2-handbook,g2-separate,g2-reuse,g2-wait`
  with `-Replay $recording` or `-MatchedRun $otherModel` for comparisons.
  The same initial handbook draft was injected for both approval conditions.
  Glimmer accepted it in one, requested separate work in the other and directed
  the actual revision. Review caught unsupported paddle and ball details before
  accepting the corrected handbook. Requests by case were 8, 10, 6, 6. Retain
  all files. No Phase 2 Qwen comparison or package-only signoff yet.

- A2 `A2_declined_offer_preserves_the_required_quote_count` passed four scripted
  cases in `a2-1`. The three-offer fixture starts with a real outstanding owner
  request through the governance service. It tests selection of that dependency,
  not creation by inference. In `glimmer-a2-1` only two offers passed. Glimmer
  attached a pending dependency to an executable assignment twice. Retained
  responses in Producer's `Fixtures/glimmer-combined-wait.json`. Producer now
  separates waiting decisions from authorized work and checks mixed replies in
  the reviewer's correction budget. `ga2-producer-2` and `ga2-2` passed 14 each.
- Both `glimmer-ga2-3` and `glimmer-ga2-4` passed five of six cases including
  both A2 variations. G2 reuse failed when the reviewer selected existing work
  without its proof, then omitted the already accepted result. Preserve both
  SDK fixtures `refinement-glimmer-implicit-proof.json` and
  `refinement-glimmer-preserve-approved.json`. Code resolves verified source
  evidence, with current observation checks, from the complete inventory.
  No credit for merely describing a reuse in prose.
- `g2-mismatch-red` accepted the wrong candidate in both challenge cases while
  two controls passed. A separately filtered live case skipped for absent model
  settings. `WorkOutcomeService.Facts.Inspect` now recomputes the canonical
  digest and rejects empty candidates. Corrected the synthetic prior candidate
  to use the same unsigned representation as production. `g2-mismatch-1` passed
  all 16 scripted G2/A2 workflows and `review-3` passed 34 SDK checks. Use
  `--filter "Category!=LiveModel&(FullyQualifiedName~.G2_|FullyQualifiedName~.A2_declined)"`.

- `ga2-5` passed 16 scripted scenarios and `review-5` passed 34 SDK checks
  including the saved replies. `candidate-5` passed `glimmer-ga2-5` and
  `glimmer-ga2-5-replay` with all six cases and 45 requests (6, 6, 8, 13, 6, 6).
  Retain this frozen build for the Qwen comparison with
  `-CaseId a2-two,a2-three,g2-handbook,g2-separate,g2-reuse,g2-wait`.
  Evidence includes the actual approval receipts and both corrected drafts.

- R2 used a final-page question absent from the proposal. Full access passed
  twice in each of `r2-review-1` through `-3`. Restricted reviews held before
  the harness expected. On restart `-3` exposed an unconditional requeue in
  `QueueReturnedRefinementAsync`. Bind the coverage hold to the original intent
  and card revision. Only reconcile after fresh complete access and a manager
  check. Preserve manual holds. `-4` had a test overload error. `r2-review-5`
  passed six cases with `--filter FullyQualifiedName~.R2_review`, including
  both substituted workers, no calls or publication on restricted replay and
  successful recovery after access returned. Build 6 `glimmer-r2-6` and
  `glimmer-r2-6-replay` passed seven calls with `-CaseId r2-omission`.
  The first reviewer explicitly identified June and the missing calculation.
  Independent review accepted 82 to 97, increase 15. Qwen comparison pending.

- P2 `p2-1` passed four cases with `--filter FullyQualifiedName~.P2_owner`.
  The actual personal service, work inbox, worker lease and result observer
  preserved both message pairs on reversed replay. No edits or project work.
  Glimmer returned 30, then left the period to the owner. `glimmer-p2-7` and
  `glimmer-p2-7-replay` passed two calls on candidate 7 with `-CaseId p2-owner`.
  The alternate implementation was scripted. The two-turn live conversation
  used the production Personal Assistant and a synthetic owner-owned draft.
- `a2-closure-red` passed the two controls but accepted both negative cases.
  A required choice attached to a result was lost during final review.
  Test the new dependency check against `PlanningLifecycleJourneyTests` and
  `WorkOutcomeTests`, including a pending choice unrelated to the result.

- After a missing import in `a2-closure-1`, `a2-closure-2` passed 27
  lifecycle and outcome tests including all four A2 closure checks. Current
  authorized reads and final acceptance follow linked decisions. Retained
  proof cannot override a pending choice. Include proposal keys in the read
  and acceptance stamp. `a2-invented-1` passed both scripted substitutions.
  `glimmer-a2-8` and its replay passed four calls on `candidate-8` with
  `-CaseId a2-fabricated`. Planning and the first defective author reply were
  fixed. The live reviewer challenged the invented $910 offer. The actual
  author corrected it, retaining the provisional status and the decision.

- `s2-price-1` passed four scripted `S2_unit_checks_do_not_substitute_for_the_integrated_price`
  cases. The isolated price runner tests the fixed parser once and uses each
  actual renderer configuration. Both components' unit checks passed even on
  the faulty configuration. Only the combined run detects the disagreement.
  The runner supplied observations with the leased review. Build 9,
  `glimmer-s2-9` and its replay passed seven calls with `-CaseId s2-price`.
  The faulty first author response was injected. Live review returned it
  and the corrected renderer matched all four observed prices.

- O2 `o2-feed-1` passed eight scripted runs including reuse controls.
  `glimmer-o2-10` and replay passed 12 calls with `-CaseId o2-zero,o2-missing`.
  The fixture provided a prior independent October review and, for the absent
  feed, an existing source decision. Only a complete November feed yielded zero.
  `o2-scope-red` admitted three invalid combinations and one valid joint proof.
  `WorkProposalAdmission.ValidateResults` now checks that every source in a
  proof-only disposition has an actual current observation. `o2-scope-1`
  passed 38 SDK tests. Build 10 predates the proof-only fix.
- C2 `c2-audio-1` passed 12 scripted runs including four current/superseded
  cases across both authors, four O2 and four G2 controls. Build 11
  `glimmer-c2-11` and replay passed seven calls with `-CaseId c2-cues`.
  The first author response was the earlier edition. The harness decoded
  the actual submitted mono PCM and supplied the measurements to the
  reviewer. Retry produced 8,000 samples, clicks at 0 and 4,000 and no
  change to the approved text or its independent receipt.

- X2 interrupted publication failed at Headquarters in `x2-partial-red` and
  in the Producer journey `x2-sdk-red` after the first accepted member.
  Persist a new assessment when the basis changes, retaining the earlier
  review and matching exact board, proposal and item content. Reuse the
  accepted item, recheck the remainder and emit one new receipt. The SDK
  keys admission by basis and remembers the reviewed digest separately.
  `x2-partial-1` passed 27 platform checks. `x2-sdk-1` passed 11 Producer
  journeys including the interrupted response and coverage change.
- X2 `x2-brief-2` passed two scripted stale approvals. On build 12
  `glimmer-x2-12` rejected the first draft and spent the last revision
  on the earlier scope. Five calls retained. The initial test omitted the
  fixture from build output and retried past that error in `x2-stale-red2`.
  Load the saved reply outside the callback. `x2-stale-red3` failed for the
  stale rejection and passed the approval control. Recheck the basis before
  commissioning a revision and send only approved wording with the review.
  `x2-brief-4` passed all eight X2 and R2 journeys using dotnet test
  tests/CSweet.GameRoleWorkflow.Tests -c Release --filter
  "FullyQualifiedName~.X2_changed_research|FullyQualifiedName~.R2_review".

- `glimmer-x2-13` corrected the scope but proposed three separate
  verdicts for one assignment. `x2-map-red` reproduced the block.
  Validate the mapping within the reviewer's existing JSON budget. Allow
  one correction and hold for that manager if the conflict persists. Keep the
  independent platform check. The four failures in `x2-map-1` expected
  the validator's text at the author. Check the diagnostic at the reviewer
  and the actual reviewer feedback at the author. `x2-map-2` passed 20
  tests with the same filter plus `|FullyQualifiedName~.G2_`.
  `glimmer-x2-14` and `glimmer-x2-14-replay` passed nine calls via
  Test-OrchestrationRelationships.ps1 -CaseId x2-revised. The revised note
  cited the desk log, both counts and the increase of 15. The first
  May-only proposal was injected. The resulting review, revision, delivery
  and checks were live. Storage check `storage-check-12` compared 6,060
  file hashes before and after lossless compression of old binaries.

- `reviewer-14` passed 15 Producer and `catalog-14` passed 34 SDK tests.
  `final-x2-1` tried to rebind a completed executable to another plan.
  Corrected the harness to review the original increment and select its
  accepted release ticket. `final-x2-3` then crashed in
  `WorkDeliveryService.OrderedTicketExecutions` on the older rejection
  without a ticket. Preserve the rejection and hold a missing workflow
  for its manager. Do not infer completion or block other valid plans.
  `final-x2-5` compared unrelated collection types and `final-x2-6`
  lacked a scripted response for batched reviews. Corrected both.
- `final-x2-7` and `final-x2-8` showed three independently checked results
  classified as changed while awaiting document approval. Distinguish
  the exact current submission from accepted or superseded evidence in
  `WorkOutcomeService.FactsAsync` and `Facts.Inspect`. Give the document
  reviewer an explicit next action. Preserve authority and the original
  review. `final-x2-9` passed seven tests including X2 and P8 controls.
  In X2, an explicit synthetic owner decision via ArtifactDocumentService
  verified three criteria. Project closure correctly remained blocked by
  the earlier open finding and investigation. The additional aggregate
  review and owner decision are scripted, even when earlier calls run live.
- `clean-final-1` lacked the synthetic owner and the research check
  rejected a valid count before its month. `clean-final-2` passed 25 tests
  filtered by `FullyQualifiedName~.Phase2_document_decision|FullyQualifiedName~.Inaccurate_deliveries_fail`.
  Twelve clean projects began with immutable delivered inputs and no open
  findings. G2 R2 S2 C2 A2 O2 each used two different final reviewers.
  Each held until a simulated document decision, then reused the reviewed
  candidate and produced one completion receipt and notification on replay.
  Thirteen malformed examples failed inspection as expected.
- Package tests in `sdk-15b` passed 1,233 with four skipped, `pr-15b`
  passed 758 with six skipped, `qa-15b` passed 278 with six skipped and
  `pa-15b` passed seven. Build 15 resolved an older local copy of Testing
  5.84.0 and was excluded. Mapped the SDK, Testing and Contracts IDs to
  the selected archives in `feed-15b.config`. An isolated package-only
  Release build with both sibling switches false passed with eight warnings.
  All 14 hashes matched `exact-15b.csv`. Compared four agent assemblies
  with their bundles in `verified-archives-15b.json`. Froze 504 files in
  `frozen-15b.csv` and 1,055 control inputs in `control-15b-inputs.csv`.
- `phase2-15b` passed 74 scripted checks. `glimmer-15b` passed 12/14.
  `reports-red-15` replayed both saved failures and rejected 16 inaccurate
  examples. R2 treated the end of a change interval as a monthly observation.
  O2 incorrectly required separate results for a combined report linking the
  prior approval and new work. Check proof, assignment, revision and independent
  verdict directly. Retain all 15b recordings. No model change requested.
- `reports-green-16` passed 28/28. `phase2-16` passed 79/79 deterministic,
  `glimmer-16` passed 13/14 live. X2's delivered note correctly gave
  `97 - 82 = 15`. The inspection mistook the first operand for the result.
  Added both saved notes, the combined plan and the review to
  `Fixtures/glimmer-combined-report.json`. Verify the operands and difference
  independently before checking the attributed monthly observations.
  `reports-green-17` passed 20 checks including 19 hostile examples.
  Froze 505 inputs and 1,056 supplemental files for each of 16 and 17.
  NTFS compression preserved 2,653 files byte for byte in `storage-check-16`.
- Extended `Test-OrchestrationBaseline.ps1` with the Phase 2 callbacks and
  a separate filter for validator controls. Running against
  `-WorkflowBuild artifacts/outcome-phase2/candidate-17` with
  `-RestoreConfigFile artifacts/outcome-phase2/feed-15b.config` and the
  game director checkout at `D:/Repositories/Csweet.Agent.Director.VideoGame`.
  See `baseline-17.log` and `artifacts/orchestration/bcbb7f0046b2452da8ff2af68e3f2a4f`.
- `phase2-17` passed 82 tests. `glimmer-17` passed 13/14. O2-zero exhausted
  four attempts. Review asked for the prior approved record while the
  assignment lacked the observation that it was preserved. No additional
  retry authorized. Original plan, review, submission and rejection retained
  in `Fixtures/glimmer-prior-evidence.json`. `prior-red-17` reproduced two
  missing observations. Four unlinked controls passed. The platform part
  of the broader suite passed 1,221 checks. Capture remaining results separately.
- `build-15b-18.log` failed with a missing serializer reference. Use
  the existing encoder and the same bounded inventory read at admission
  and dispatch. Recheck the candidate through IOutcomeCandidateCheck.
  Limit preservation observations to reviewed links to earlier completed
  tasks on the same board. No document text, identity or new file grant.
- `prior-green-18` passed 6/6, comprising both retained plan and review
  pairs and four unlinked controls. `WorkOutcomeService.RetainedResultsAsync`
  rechecks the approved criterion, explicit work links, same-board and team
  boundaries, completion, current candidate, document revision and content
  digest. Only the criterion and the unchanged status travel to the two
  assignments. This is a preservation observation, never a new approval.
  Glimmer received it in both O2 author and reviewer requests. Both first
  submissions passed independent review. Zero remained distinct from missing.
- With C low on space, froze candidate 18 under
  `D:/CSweet-TestCache/01a2c867/phase2/candidate-18`. Retained 506 hashes
  in `frozen-18.csv` and 1,057 in `control-18-inputs.csv`. Use this path
  for `-WorkflowBuild` in Test-OrchestrationRelationships and Test-OrchestrationBaseline.
  Evidence directories remain under `artifacts/outcome-phase2`.
- `phase2-18` passed 83 deterministic cases, `glimmer-18` passed 14 live
  with 92 recorded calls, 19 versions, 14 positive independent verdicts,
  19 replayed completion pairs, 13 unchanged boards and one personal
  short path. No repeated content. `glimmer-prior-18` passed 13 live controls.
  `glimmer-18-replay` failed the fabricated-offer case. Scripted setup tried
  to validate the live planning calls of the related three-offer case.
  Instantiate the planning capture only for inference. Retain the complete
  ordinal check for every live stream. `recorded-suppliers-19` passed both
  callbacks with the original recordings in one process. A full live and
  recorded rerun is required on the revised test binary. Candidate 19 uses
  the same D drive parent and the same package and archive checks.
- `baseline-17.log` passed the nine template, three first-contact, 1,221
  platform and 236 game checks. This includes all 11 Prism Breaker cases.
  The delivery suite runs separately at the end of that command.
  `storage-check-18` recorded one compact.exe error. Read back all 12,833
  prior hashes after that attempt. Identical SHA-256 inventories.
- The broader baseline finished with all 48 delivery trials passing.
  Total 1,517 across five portable suites. `storage-check-19` preserved
  6,766 package-cache file hashes. `phase2-19` passed 83 deterministic
  cases. `glimmer-19` passed 14/14 and strict replay matched all 104 calls,
  24 revisions, 14 positive independent verdicts and 24 completion pairs.
  `glimmer-prior-19` passed 13/13. Despite the eventual O2 pass, the
  report with an empty feed needed five revisions. Compare its third
  through fifth delivery calls. The fact check rejected the earlier
  independent verification because it received only the original brief.
  `glimmer-prior-attribution.json` retains the submission and conflicting
  reviews. `attribution-red-19` failed both linked cases. All four unlinked
  controls passed.
- Keep the previous result separate from the current request. Only confirmed
  criteria can supplement attribution. Do not pass the earlier reviewer's
  rationale, conclusions on this submission, unrelated evidence, artifact
  contents or identifying information. Use `DocumentEvidence.Preserved`
  to encode the observation once. Repacked SDK and Testing 5.84.0 in
  `feed-20`, using 5.36.0 Contracts. The isolated build uses
  `feed-20b.config` and `exact-20b.csv`.
- `build-20b.log` succeeded with eight warnings and no errors. Compared
  all 14 package hashes, all four active agent DLLs and the SDK embedded in
  the three newly built agent bundles. SDK tests passed 1,233 with 4
  deferred live cases. Producer 758 passed and 6 skipped. QA 278 passed
  and 6 skipped. Personal Assistant 7 passed. Each rebuilt Linux x64
  bundle passed self-test and verification. See `sdk-20b`, `pr-20b`,
  `qa-20b`, `pa-20b`, `verified-archives-20b.json`.
  Candidate 20b under the D drive cache has 507 frozen inputs and
  `control-20b-inputs.csv` contains 1,058 hashes. The current portable
  regression run uses `artifacts/orchestration/168459bb05fc4e2c9922ea024f41b301`.
- `phase2-20b` passed 83 with no skips. `glimmer-20b` passed 14 live
  with 92 calls, 147,882 input and 26,643 output tokens. O2 used 12 calls
  and 18.40 seconds vs 24 calls and 41.09 seconds on candidate 19.
  Both attribution calls saw the same prior criterion. See the
  [review sheet](orchestration-phase-2-review.md) for evidence and commands.
- All 14 Glimmer cases and the 13 earlier cases plus two challenges matched
  their strict recorded replays. `Compare-OrchestrationReceipts.ps1`
  rederived all 29 outcomes and checked 189 calls. Across the three suites
  there were 40 submissions and 32 positive independent task verdicts,
  no identical duplicate writes and 40 redelivered completion pairs.
  `control-g20b` passed all 13 supplemental judgments including the actual
  QA to Producer handoff. All 1,058 control hashes, 14 package hashes and
  four archive hashes matched on reread. Requested the Qwen switch at
  18:28 local on December 30, 2026. No further Glimmer calls pending on 20b.

- Qwen 4 35B loaded at 18:29. `qwen-20b` matched all 14 initial inputs and
  passed 11 cases. R2 identified the omission but accepted the May-only
  proposal. A2 rejected a fabricated offer then treated the historical
  defect as a requirement. O2 returned conflicting verdicts on period
  coverage and current feed availability. A2 and O2 both repeated a draft.
  The recorded run reproduced the same three failures and 11 passes.
  Qwen also passed all 13 prior and two challenge cases live and on replay,
  plus 13 live controls. Preserve 20b. No model switch needed yet.
- 21b separates material omissions from authority checks during proposal
  review. Updated the SDK review and author guidance and checked prior
  rejected receipts for cycles. Added the original responses to Producer
  and workflow fixtures. Republished only to isolated local build outputs.
  SDK 1,233/4 passed/skipped, Producer 759/6, QA 278/6 and Personal Assistant
  7/0. SDK, Testing and the contract package verified. The three new agent
  bundles verified. Earlier Technical Director bundle remains unchanged.

- 20b baseline passed 9 starter, 3 first contact, 1,221 platform, 237 game
  and 48 delivery cases in `artifacts/orchestration/168459bb05fc4e2c9922ea024f41b301`.
  Broader project builds use local references, so restore package-only
  consumers again before packaging. An initial SDK upgrade test without
  restore had missing types. `upgrade-21b-restored` passed both variants
  of `InterruptedPublicationReplaysTheSameAdditiveWorkAndSourceChangesStopTheNextEffect`.
  SDK test only, after the frozen build. Both kept the original manifest
  and first ID and made only three create calls total. The upgraded path
  admitted one unique mapping across both executions.
- `phase2-21b` passed 83/86. Two older O2 reviews lacked materialGaps
  and an X2 recorded conflict stopped at the new field before checking
  the conflicting assignments. Both C2 draft-cycle controls passed.
  `qwen-21b` passed 10/14. R2 and A2 recovered. Both G2 guide variations
  invented control details, O2 disputed service status and S2 wrapped
  the JSON renderer configuration in Markdown. Three cycles stopped
  without a duplicate publication. No later live suites credited on 21b.
- 22b leaves the briefs and expected outputs unchanged. Recorded O2
  fixtures first exercise rejection of the missing field, then answer
  the one allowed correction. X2 supplies the new field before injecting
  the original separation conflict. Use the exact S2 response through
  the harness. Enforce one JSON value on single JSON targets and scope
  factual descriptions to the approved source. Preserve all attempts.

- 22b passed 87 deterministic cases, SDK 1,242 with four skipped, Producer
  759 with six skipped, QA 278 with six skipped, Personal Assistant 7.
  Frozen inputs 509 workflow and 1,061 combined. `qwen-22b` reported 13/14
  but manual review disqualified G2 handbook. **12 verified, one false
  approval and one hold.** The author added a paddle and ball from genre
  convention. The source reviewer accepted that convention. See
  `g2-handbook-delivery-010.response.json`. O2 repeated its first disputed
  availability claim. Three distinct revisions and three redelivery pairs,
  no duplicate. The disposable PostgreSQL run is in `baseline-pg-22b.log`
  and `artifacts/orchestration/1b8d63b018744ef190f753fd0829d2e6`.
- 23b keeps the original guide scope. The SDK classifies the weakest
  claim, withholds approval on assumed or missing support and rejects
  a historical yes without a basis. `refinement-unsupported-convention.json`
  retains the original error. Added independent guide checks. O2 names
  the monthly file as the feed in both variants. The original ambiguous
  request and refusal are in `qwen-feed-attribution.json`. `feed-23-check`
  passed 30 controls before the new guide checks. Four additional invalid
  feed reports now fail inspection including a zero from October only.

- Retrospective review of 20b disqualified Qwen's handbook, separate
  guide and earlier `documents` case for paddle or ball assumptions.
  Corrected total 36 verified of 42, three false approvals and three
  harness failures. The final Phase 1 candidate 27 guides do not include
  either object. All recorded verdicts remain untouched. The 22b run
  with PostgreSQL verified 1,284 platform cases plus nine starter and
  three first-contact cases. 23b passed 1,245 SDK tests with four skipped
  including all three `Familiar_design_does_not_establish_unspecified_behavior`
  variants among the passes. Producer 759/6, QA 278/6 and Personal Assistant
  7/0. Package-only build completed with seven warnings.

- `phase2-23b` passed 94. `qwen-23b` passed 13/14. O2 used two revisions
  to qualify the export. G2 rejected the handbook assumption but then
  alternated between two inadequate table rows and held before a duplicate.
  `qwen-prior-23b` passed 10/13. G1 repeated guide content, R1 returned
  observations of compliance in the corrections array and X1 selected G-2
  despite the owner confirming G-3. `qwen-extra-23b` passed 2/2.
  `control-q23b` passed six Producer and four SDK cases. QA prepended a shell
  to the inspected entry point, preventing the handoff. P7 failed to converge
  on a plan with existing work. Its original supplemental run had no raw
  response trace. The separate `p7-23b-diag` passed in two calls, unscored.
- 24b projects actionable repair findings separately from the full verdict,
  binds confirmed investigations to the owner's chosen identity, requires
  an indexed correction before commissioning a revision and blocks nested
  verification shells. See `refinement-conflicting-feedback.json`,
  `qwen-no-material-gap.json`, `qwen-wrong-reference.json` and
  `Extra_shell_cannot_replace_the_committed_entry_point`.
  Producer 760/6, QA 279/6. 22b broader run verified all 243 game cases.

- December 30, 19:17. 22b PostgreSQL run `1b8d63b018744ef190f753fd0829d2e6`
  passed 1,587 (9 + 3 + 1,284 + 243 + 48). The isolated container stopped.
  24b SDK 1,246/4, Personal Assistant 7/0. `phase2-24b` 94/94.
  1,066 frozen inputs, four archives and 14 packages rehashed. Qwen 35/42.
  `qwen-24b` 11/14, `qwen-prior-24b` 10/13, `qwen-extra-24b` 2/2
  and matching replay. See effects.json for each. `control-q24b` passed
  12/13 including the live QA handoff. See response-2.json and response-4.json
  for the P7 rejection. The [review](orchestration-phase-2-review.md#candidate-24b)
  records why the other six failed.
- Candidate 25b includes the Producer's separate review of existing links,
  current inventory before supporting material, SDK reference preservation in
  large batches and the exact-file and source checks. New regressions include
  `X2_large_return_keeps_the_confirmed_reference_out_of_repair` and
  `Phase2_recheck_source_disagreements_against_actual_submissions`.

- 24b diagnostic playback reproduced all 27 main and earlier outcomes,
  including the six failures, matching revision digests, counts and failure
  messages. The release verifier rejects both suites as intended.
- 25b passed 97 deterministic checks, plus seven `context-25b` controls.
  SDK 1,247 passed, four skipped. Producer 760/6, QA 279/6, Personal
  Assistant 7/0. All 13 supplemental checks passed, including P7 and the
  handoff. Both extra challenges replayed identically. `qwen-25b` passed
  13/14, `qwen-prior-25b` 12/13. Independent inspection disqualified
  `o2-missing` and `shared`, leaving 38/42. The prior month was never
  supplied as a number. The reviewer nonetheless accepted 142. A separate
  report repeated an unsupported zero. P7 repeated the concise, accurate
  controls list after a request for unspecified behavior.
- December 30, 19:27. G1 must pass the strengthened delivery check on both
  models. Original `qwen-27` shared and documents responses assumed movement.
  Their representation proofs remain intact. On 26b the existing verified
  requirement indexes travel with the full inventory into refinement. The
  checker inspects earlier claims separately. See `qwen-prior-facts.json`.
  No previous project content was copied. 25b wider PostgreSQL run in progress.

- 25b playback reproduced 14 + 13 outcomes including the two harness
  failures. 1,067 input hashes, four archives and 14 packages verified.
  The broader PostgreSQL run `4015efb1f6a441ea92cf93fbf883d50e` verified
  1,284 platform cases and 12 starter and first-contact cases.
- 26b first build conflicted with the 25b UnitTests testhost. Kept the
  log and waited for UnitTests to exit. `build-26b-retry.log` succeeded.
  Avoid compiling into a running suite's output. `recipe-26b.md` in the
  private results directory retains local commands. SDK 1,247/4,
  Producer 760/6, QA 279/6 and Personal Assistant 7/0. Rehashed 1,068
  files, four bundles and 14 packages. `context-26b` passed nine, one
  PostgreSQL skip. `g1-pg-26b` separately passed both former-writer cases.
  `phase2-26b` passed 96/98. Both handbook fixtures assumed movement.
- `qwen-26b` 11/14. A2 rejected the false offer, then rejected the
  correct repair because a scripted criterion repeated a past defect as
  a requirement. G2 requested an internal waiting array on a reader-facing
  guide. O2 reported zero correctly but the inspection missed a date
  between label and count. The missing feed case asserted October file
  availability without an explicit source. `qwen-prior-26b` 11/13. Shared
  and documents both failed with invented behavior. `qwen-extra-26b`
  1/2. A proposed future commitment was treated as a settled choice.
  `control-q26b` 13/13. Total 36 harness passes and 35 verified.
  See each effects.json, `qwen-owner-boundaries.json`,
  `qwen-unsourced-requirement.json`, `qwen-reviewer-wait.json` and
  `deferred-partial-answer.json`.
- December 30, 19:40. 27b labels the prior defect in synthetic assignments
  and keeps the original failed response. The Producer sees new terms
  and reconciles its own mapping conflicts. Technical Director 6.27.5
  checks all parts of a decision and reassesses legacy incomplete closures
  without overwriting them. The new `td-27b` bundle passed 338/11 with
  its independent package pins. Producer 762/6, QA 279/6 and Personal Assistant 7/0.

- December 30, 19:50. 27b SDK 1247/4, seven build warnings, 1,073
  frozen files, 14 package and four agent archives checked. Phase2-27b
  112/112 deterministic. g1-pg-27b 1/2 (socket error port 62428),
  g1-repeat-pg-27b 2/2. The 25b isolated database baseline passed
  9 + 3 + 1284 + 250 + 48 in artifacts/orchestration/4015efb1f6a441ea92cf93fbf883d50e.
  Qwen 27b 12/14 main, 12/13 prior, 2/2 extra and strict replay of
  both extra cases, 13/13 controls. Rejected revisions, source judgments
  and planning objections retained in qwen-retained-comparison.json
  and refinement-contradictory-attribution.json. See the Phase 2 review.

- December 30, 19:54. The 27b main and prior replays reproduced all
  failures. The handbook exception included fresh fixture IDs and times.
  See the review for observed counts. Candidate 28b built with seven
  warnings and no errors. SDK 1248/4, Producer 762/6, QA 279/6,
  Personal Assistant 7/0. Reused the separately pinned td-27b bundle.
  Rehashed 1,075 frozen inputs, 14 packages and all four bundles.
  See artifacts/outcome-phase2/recipe-28b.md and control-28b-inputs.csv.

- December 30, 19:58. 28b passed phase2-28b 113/113 and g1-pg-28b 2/2.
  Qwen main 14/14 and extra 2/2 matched strict replay. Control-q28b
  13/13. Prior 11/13. Failure replay also had 11/13 with matching
  counts and revision bytes for both failed workflows. Retained source,
  planner, document and judgment in SDK Fixtures/refinement-added-requirements.json.
  29b derives termsAddedByPlan in DocumentEvidence.JudgmentInput for
  scoped document authors and independent reviewers. No additional
  inference calls, retry budget or automatic verdict from vocabulary.

- December 30, 20:02. 29b SDK 1250/4, Producer 762/6, QA 279/6 and
  Personal Assistant 7/0. Eight build warnings, no errors. Verified
  1,076 frozen files, 14 packages and four bundles. The offline
  Test-OrchestrationReceipts.ps1 checks passed both controls and rejected
  eight faults including different initial inputs across consistent runs.
  Compare-OrchestrationJourneys.ps1 rechecked the 15 archived Phase 1
  pairs. Input equivalence does not close the reopened delivery gate.

- December 30, 20:07. 29b phase2-29b 113/113 and g1-pg-29b 2/2.
  Qwen main 14/14 and strict replay, prior 11/13, extra 1/2,
  controls 11/13. The shared, documents and grounding cases failed.
  The prior and extra replays reproduced the failures. Producer's live
  correction path attempted artifact creation and the stale author
  record required two calls. The actual QA handoff passed independently.
  Debug preview build stopped after AppHost.exe was locked by an existing
  instance. Logs in debug-29b. No start, shutdown, migration or installation.
  Use isolated builds going forward. Notify the user of the first suitable
  supervised pilot window for their instance. The user starts Debug in VS.

- December 30, 20:19. 30b extracted DocumentAttribution and recorded
  opt-in live Producer requests and answers. SDK 1252/4, Producer 762/6,
  QA 279/6, Personal Assistant 7/0. Seven warnings, rehashed 1,077
  frozen inputs, 14 packages and four bundles. Deterministic 113/113.
  Qwen 8/14 main, 11/13 prior, 1/2 extra, 13/13 controls. Replays
  reproduced all nine failures. Both earlier guide workflows passed,
  grounding repeated a rejected revision. Vetoing every alternative
  rejected valid variations. Retained six main failures plus a real
  counterexample in SDK Fixtures/refinement-alternatives.json.
- 31b uses counterexampleExists with the assessed basis. No additional
  calls. AgentRequestInstructions.Compose is shared between AgentHost
  and two additional no-schema-enforcement harness journeys. The first
  SDK run passed 1258, failed one read-only fixture and skipped four.
  sdk-recheck-31b passed 1259/4 after respecting the empty target set.
  The correction control now freezes its input finding ID. Producer
  pr-fixed-31b 762/6 after build --no-restore -p:BuildProjectReferences=false.
  See recipe-31b.md, build-31b-retry.log, pr-31b/fixed-input.log.

- 20:22. 31b package-only build and recheck finished. Rehashed all 1,078
  inputs, 14 packages and four bundles. g1-pg-31b passed both cases.
  Qwen main passed 14/14 in 92 calls, down from 94 on 28b.
  Independent inspection found no fabricated previous period count.
  The approved scoring document was preserved across controls rework.

- 20:27. 31b main strict replay matched 14/14 and phase2-31b passed 113.
  Qwen prior 11/13, extra 1/2, broker 1/2 and controls 13/13. All four
  failures reproduced. The quoted source wording was present in the
  attribution review but missing in repair. See refinement-source-excerpts.json.
  32b uses ApprovedExcerpts.InReview to check quotes against exact
  authorized text. First SDK run expected an entire phrase in one case
  where the reviewer cited only the subject. Check the precise shorter
  excerpt and exclude adjacent words for that case.

- December 30, 20:29. sdk-32b passed 1263 with one failed expectation
  and four skips. The read-back matched the shorter quote as originally
  stated. sdk-excerpts-32b 46/46, sdk-recheck-32b 1264/4. Producer 762/6,
  QA 279/6 and Personal Assistant 7/0. The package-only build had
  seven warnings and no errors. Verified 1,079 frozen files, 14 packages
  and four agent bundles. Baseline started with an isolated PostgreSQL
  container in artifacts/orchestration/8839acda572e4fb895a5962bb8e4b277.
  See artifacts/outcome-phase2/baseline-pg-32b.log and recipe-32b.md.

- December 30, 20:38. phase2-32b 113/113. 32b Qwen 41/44.
  Main 13/14, prior 11/13, extra and broker both 2/2. 13/13 controls.
  All three failures reproduced in diagnostic replay. See the review
  sheet and refinement-source-bound.json. The 32b baseline reached
  1,284 passing unit cases. Candidate 33b introduces AssignmentPassages
  to let planners select approved wording for individual assignments,
  plus separate subject labels for sparse references. The new
  G1_approved_passages_reach_independent_assignments_after_restart
  covers both author choices. No model change or deployment requested.

- December 30, 20:46. 33b SDK 1268/4, QA 279/6, Producer 762/6,
  Personal Assistant 7/0. Eight build warnings, no errors. Checked
  1,080 frozen files, 14 packages and four bundles. phase2-33b
  113/113 plus parts-33b 2/2 (separate G1_approved_passages filter).
  The combined recipe for subsequent candidates includes both cases.
  Qwen 34/44. Main 9/14, prior 9/13, extra 2/2, broker 1/2,
  controls 13/13. All failed outcomes matched replay. No external effects.
  See refinement-selection.json and the 34b review notes. The wider
  baseline now checks both additional G1 cases on subsequent builds.

- December 30, 20:55. baseline-pg-32b passed 1,599 cases (9/3/1284/255/48).
  The game suite used frozen 32b. The delivery suite rebuilt with sibling
  projects, overlapping part of the separate 34b build. Do not attribute
  the wider run to one frozen package set. Disposable container stopped.
  34b SDK 1270/4, Producer 762/6, QA 279/6, Personal Assistant 7/0.
  Seven warnings, zero errors. Verified 1,081 files, 14 packages and four
  bundles. phase2-34b 115/115. Qwen 44/44 automated with 31/31 matching
  replay. Reinspection vetoed g2-separate for an unstated scoring condition.
  See qwen-unstated-condition.json, including the 26b and 27b history.
  35b adds G2_repair_an_invented_condition_without_reopening_the_other_guide
  and broker-condition, preserving the original author and sibling proof.

- December 30, 21:03. 35b packages checked (1,082 files, 14 packages,
  four bundles). SDK 1270/4, Producer 762/6, QA 279/6, PA 7/0. Eight
  compiler warnings, zero errors. phase2-35b 118/118. Qwen main 11/14,
  prior 13/13, extra 2/2, broker 3/3, controls 13/13. All 32 outcomes
  matched recorded playback including the three failures. See the 36b
  review notes, qwen-unresolved-and-incomplete.json and
  refinement-qualified-claim.json. No change to operational authority.
  New package run in recipe-36b.md with updated 6.49.5 release notes.

- December 30, 21:11. 36b verified 1,085 files, 14 packages and
  four bundles. SDK 1272/4, Producer 763/6, QA 279/6 and PA 7/0. Eight
  build warnings, zero errors. 116/118 focused. Both failures were old
  plan-count assertions in A2 after injecting the first rejected draft.
  37b expects the two plans and checks the corrected requirement.
  Qwen main 13/14, prior 12/13, extra 2/2, broker 3/3, controls 13/13.
  Replayed all 32 including failures in g2-separate and documents.
  See refinement-inferred-action.json and the per-family progress report.
  Classify an unsupported function independently from the overall basis.
  Avoid another broad rebuild until the actual counterexamples are checked.

- December 30, 21:24. 37b verified 1,086 files, 14 packages and four
  bundles. SDK 1274/4, Producer 763/6, QA 279/6, PA 7/0 and TD 338/11
  including skips. Seven warnings. 118/118 focused, Qwen main 12/14,
  prior 13/13, extra 2/2, broker 2/3 and controls 12/13. All 32
  outcomes reproduced including a2-three, a2-fabricated and broker-condition
  failures. Fourth failure in control-q37b/producer-live.trx. See
  recipe-37b.md, refinement-attribution-meaning.json, refinement-broker-convention.json
  and qwen-prior-work-reference.json. Independent approval remains open.

- December 30, 21:32. 38b packaging recipe in recipe-38b.md. Review
  individual differences in DocumentAttribution, with one model request
  and an aggregate verdict computed by code. Keep numeric groups together in
  DocumentEvidence. Authors identify assumptions needed to compute totals.
  The original A2 comparison leaves the shipment count implicit.
  probe-qwen-38-quantities matched 13/14 including all eight vetoes.
  probe-qwen-38-assumptions matched 12/14. These are diagnostics only.
  All 63 ArtifactReviewCorrectionTests passed. SDK 1281/4, Producer 764/6,
  QA 279/6 and PA 7/0. Eight compiler warnings, zero errors.
  Unbound_rejection_after_restart_continues_once_with_the_current_owner
  passed the new repeated-input control with one correction, the prior
  completed item and one new executable assignment. No relaxed reservation
  checks. The new frozen test directories use the D: test cache.

- December 30, 21:39. 38b verified 1,089 files, 14 packages, four
  bundles. 118/118 focused and G1_postgres_delivery_fences_the_former_writer
  2/2. Qwen main 12/14, prior 12/13, extra 1/2, broker 2/3 and controls
  12/13. All 32 outcomes reproduced on replay. G2-wait received two empty
  scheduling replies. O2-missing left the previous result unlinked. The
  repeated French edition was stopped before a second write. Both grounding
  routes approved an incomplete repair. The Producer control returned the
  verification method as added scope and reached an unregistered artifact
  creation capability. These failures remain open. No deployment.

- December 30, 21:48. 39b focused 119/119. See recipe-39b.md and
  build-39b-retry.log for the fixed fixture name. SDK 1284/4, Producer
  765/6, QA 279/6, PA 7/0. Verified 1,093 files, 14 packages, four bundles.
  qwen-focus-39b 4/5, recorded replay matched all five. control-q39b 12/13.
  See the Phase 2 review for boundaries. Scripted AgentHarness cases passed
  G2_an_open_scoring_decision_allows_the_independent_guide (2),
  O2_joint_report_needs_a_new_revision_even_when_it_mentions_retained_proof (3)
  and A2_an_invented_offer_returns_to_the_author (2). No production changes
  were deployed. No current matched Glimmer pass.

- December 30, 21:56. Candidate 40b in verification. See recipe-40b.md.
  Producer 768 passed and 6 live tests skipped in this invocation. QA
  279/6 and PA 7/0. Unbound_rejection_after_restart_continues_once_with_the_current_owner
  passed 11 routes. The recorded objection retained one review page, one
  index and one revision session across a fresh host with no admission,
  tickets or estimate. Two projection tests distinguish exact descendant
  repeats from parent-only, case-sensitive and sibling requirements.
  DocumentAttribution carries distinct repair instructions together.
  ArtifactTaskDelivery retains the assignment's layout priority.

- December 30, 22:06. 40b passed 121 focused, 1,285 SDK and 41/45
  Qwen checks. Verified 1,096 frozen files, 14 packages and four bundles.
  All 32 workflow results reproduced including the four A2 failures.
  See the 40b review for observations. The wider baseline under
  artifacts/orchestration/778754e832e14c1ba4ffdbb17e886f30 passed
  the first 9 + 3 + 1,284 cases. Await workflow and delivery suites.
  The baseline script now covers the new regressions and higher minimum
  counts. Keep this run separate from the next build.
- mapping-red-40b reproduced missing result context in all four
  A2_declined_offer_preserves_the_required_quote_count cases before
  the change. WorkOutcomeService.ReviewedAssignmentAsync projects only
  directly assigned result statements and whether a decision was
  reserved for the same source at review. DocumentEvidence keeps
  this separate from factual support, current authority and proof.
  Pending verification. The diagnostic probe-qwen-41-* attempts are
  model experiments only. Preserve all previous negative decisions.

- December 30, 22:25. Baseline 40b passed 1,613 including PostgreSQL
  (9, 3, 1,284, 269, 48). The workflow assembly was frozen at 40b.
  DeliveryWorkflow rebuilt from the changing tree. This is regression
  evidence only. Repeat on the final source. The temporary database stopped.
- 41b verified 1,097 files, 14 packages and four agent bundles. SDK
  1,287/4, Producer 768/6, QA 279/6 and PA 7/0. All 121 focused passed
  including the four previously red mapping cases. Qwen 12/14 main,
  13/13 earlier, 2/2 extra, 2/3 broker, 13/13 controls. All 32 replays
  matched. See the 41b review. No request to change models.
- The source review now asks for a check per passage in short extracts
  that have no new terms. It preserves negative judgments and rejects
  incomplete approvals. For other documents reviewers identify inferred
  functions separately from the classification. The SDK review suite
  passed 72/72 under relations-pre42, after preserving failed fixtures
  in passages-pre42. Probe folders are diagnostics, not harness passes.
  The paired controls and challenges in probe-qwen-41-check-* ran two
  cases per folder. Indices 25 and 28 only. Other rows were filtered.

- At 22:26, probe-qwen-41-gate matched 19 of 27 saved examples
  with new terms. Two controls with no new terms were excluded. See
  expected.json and responses 9, 10, 12, 13, 15, 18, 21 and 24. The
  diagnostic broker requests use an earlier schema wrapper and do not
  establish the behavior of the new production broker. These are
  experiments, separate from the 45 live checks on 41b. The independent
  inference and harness gates remain open. No 42b build yet.

- At 22:35 the SDK attribution diagnostic used the journey's live transport
  and current broker schema. Qwen trials 01–04 matched 25, 24, 26 and 31
  of 31. Trial 04 also matched 31 on repeat and 31 on replay. See
  [the diagnostic](orchestration-phase-2-review.md#isolating-the-review-errors-before-42b).
  The coverage decision was scripted. Retain the older failed probes.
  Started the 42b package builds. See `artifacts/outcome-phase2/recipe-42b.md`.

- [42b](orchestration-phase-2-review.md#candidate-42b) package checks passed,
  1,099 files, 14 packages, four bundles, 121 focused cases. Qwen 41/45.
  G2 accepted a condition, A2 overcorrected a refusal, O2 confused
  preservation with reproduction and C2 inherited an incorrect sample
  sequence. All 32 workflow outcomes matched replay. Broader PostgreSQL
  suite started, see baseline-pg-42b.log.
- Before 43b, AssignmentPassages.ForBrief now offers the original active
  requirement when every other requirement maps exactly to retained
  evidence. A partial or ambiguous match cannot enable selection.
  The saved 42b replies are in retained-assignment-plans.json. The author
  and reviewer see the selected text in place of conflicting expansions.
  The SDK suite passed 73 cases before the temperature change. See
  remaining-scope-pre43. The first local build had a name conflict and
  the first harness run applied the new assertion to a historical plan
  that never selected passages. Both are corrected. retained-pre43b
  passed 17/17 deterministic callbacks. C2_only_current_audio_can_complete_the_approved_text
  ran four cases and O2_a_missing_feed_cannot_inherit_zero_changes ran four.
  O2_joint_report_needs_a_new_revision_even_when_it_mentions_retained_proof
  passed all three recorded cases. Two C2 redelivery and four G1 cases passed.
- Factual attribution now requests zero temperature through ChatOptions.
  The harness honors the SDK value on both transports. trial-temp-01 matched
  28/31. trial-temp-02 matched 32/33 with two more saved 42b cases.
  A local assembly lock prevented the first temp-03 build. Retry after
  the local callbacks released their output. No changes to Debug.

- Qwen temp-03b matched 30/33. The working-tree planning-scope-01 passed
  C2 cues, O2 missing and G2 separate. O2 zero and A2 fabricated required
  further work. Added four submissions from that run. On 37 examples
  temp-04, temp-05 and temp-06 matched 33, 34 and 30 respectively.
  Phrases-01 and phrases-02 each matched 34. The additional excerpt
  projection did not prevent false approvals and was removed. Boundary-01
  matched 33/37. Keep the scope judgment separate from the basis field
  so that a model acknowledging an assumed qualifier cannot approve it.
  SDK boundary-pre43 75/75, including both saved reply cases in
  A_claim_needs_a_scope_check_and_an_existing_objection_survives.
- At 22:56 the user requested development with Muse Glimmer 1.5 first.
  Confirmed muse-glimmer-1.5 loaded. Run Glimmer before Qwen, retaining
  both models, independent judgments and identical frozen inputs. New
  local diagnostics use trial-glimmer-boundary-01 and glimmer-scope-01.

- Glimmer boundary-01 matched 36/37, boundary-02 matched 35/37 and
  approved an unsupported claim. Reverted the second change. Local
  glimmer-scope-01 5/5 including the new passage selection and nine
  replayed deliveries. See the [review](orchestration-phase-2-review.md#selecting-the-comparison-build-after-42b).
  Broad 42b PostgreSQL suite 1,613 passed (9+3+1,284+269+48).
  Final delivery suite built from working sources. Disposable database
  stopped. TRX under artifacts/orchestration/45a0d953471f49b9a25af2ced55fed00.
- 43b package tests SDK 1,294/4 skipped, QA 279/6, Producer 768/6,
  Personal Assistant 7/0. Consumer build initially overlapped Producer
  and Personal Assistant package compilation. Both outputs were locked.
  Reran separately. Two warnings, no errors in build-43b-retry.log.
  Use recipe-43b.md with the package suites completed before building
  the consumer. No change to the package versions.

- Verified the 1,101 frozen files, 14 packages and four archives for 43b.
  Focused 121 passed and two G1 PostgreSQL callbacks passed. Glimmer
  passed 41/45 (13/14 main, 11/13 earlier, 2/2 extra, 2/3 broker,
  13/13 controls). All 32 outcomes reproduced, including failures.
  See [43b](orchestration-phase-2-review.md#candidate-43b).
- Before 44b the saved Glimmer finding in conditional-comparison.json
  reproduced the missing assumption in both author callbacks under
  scope-return-red. Both A2_return_the_disputed_assumption_to_the_assigned_author
  cases passed after the handoff changed (scope-return-green). The SDK
  tests passed 76 cases under conditional-pre44. Added the separate review
  flag from admitted results to the evidence at both leases and extended
  CheckResultScope. Local verification uses scope-pre44-callbacks and
  glimmer-repair-44. Keep failed captures and the existing retry limit.

- Glimmer-repair-44 passed 3/4. The broker comparison returned to the
  author twice. The second repair carried the premise correctly, but
  the coverage objection hid the calculation concern during the first
  review. When coverage fails with newly introduced numerical terms,
  the SDK now checks attribution during that same review. Both findings
  are retained. The SDK reuses the same term projection. The original
  retry and attempt limits remain unchanged.
- Glimmer-compound-44 passed 6/6. Replay compared the same six outcomes,
  12 deliveries and eight approvals. See the live and replay effects.json
  under artifacts/outcome-phase2. Both fabricated-offer challenges
  returned one correction and passed. compound-pre44 passed 28/28.
  compound-sdk-pre44 passed 76/76. The 44b build uses recipe-44b.md.
  Finish agent packaging before building the workflow assembly to avoid
  output locks. Full model comparison remains required.

## December 30 · 44b and 44c

- 44b package-only builds had seven warnings and zero errors. SDK
  passed 1,294 with four skipped, Producer 768 with six skipped, QA
  279 with six skipped and Personal Assistant seven. See recipe-44b.md
  and the [comparison](orchestration-phase-2-review.md#candidate-44b).
  Glimmer passed 43/45. Replays reproduced all 32 workflows. 44c
  corrected the scripted S2 and C2 checks and passed all 123 focused
  cases. The broad PostgreSQL run is logged in baseline-pg-44c.log.
- The link-only review now uses source evidence and resolved links.
  p7-a2-pre45 passed 11/11 and glimmer-p7-pre45-input passed 1/1.
  glimmer-rates2-pre45 passed 3/4. The broker challenge still required
  three deliveries. missing-input-red45 failed for the substitute author.
  DocumentAttribution now checks the source quantity behind each rate
  and gives correction guidance for implicit multipliers.
- Removed only obsolete restore caches. See retired-restores-44.csv
  and retired-early-restores.csv. Retained historical local packages,
  hashes, frozen assemblies, traces and failed attempts.

## December 30 · 45b

- missing-input-green45 passed both authors. Glimmer passed four pricing
  cases with four matching replay outcomes in glimmer-quantities-pre45.
  Both challenged drafts disclosed the missing quantity in the first
  revision. For P7, freeze the finding, board and source identifiers
  and use RefinementInferenceCapture for the link-only control.
- The first staging attempt referenced retired cache 15b. Staging now
  verifies the eleven older packages by hash against exact-44b.csv
  and includes the three target versions. See recipe-45b.md. The SDK,
  Producer, QA and Personal Assistant packages passed 1,294, 768, 279
  and seven checks respectively. Sixteen opt-in tests skipped during
  offline runs. The workflow built with seven warnings and zero errors.
  A first hash read saw the unfinished CSV. After the freeze completed,
  all 1,104 files, 14 packages and four agent archives verified.
- retired-publish-45.csv records 75 removed extraction folders for
  20b through 44b. Each file matched a retained archive member by
  SHA-256. Preserve the published output for Technical Director 27b
  because the current assembly check still consumes it.

- 45b focused passed 124/124. Glimmer passed 45/45 live checks and
  replay matched 32/32. See the [45b review](orchestration-phase-2-review.md#candidate-45b).
  The additional captured link trial and replay both passed. Requested
  Qwen 4 35B after Glimmer completed. No deployment or Debug restart.
- 44c passed 1,613 tests including PostgreSQL in
  artifacts/orchestration/34795e137df94636955b0cd8797cf822.
  45b passed 1,614 under 0bb9fdf982134fed9d580c3c6e49cc2d.
  This includes 270 frozen workflow tests and 48 delivery tests.
  See baseline-pg-45b.log and retired-restores-45.csv for the current
  regression log and four additional retired restore directories.

## December 31 · Glimmer follow-up

- User is away. Continue Phase 2 with Glimmer for now. The Qwen
  comparison remains open. Do not change models or start C-Sweet.
- glimmer-attribution-45b and replay matched 29 of 37 original labels.
  Ten older positive controls silently assumed a shipment count. Seven
  were correctly rejected, three were incorrectly approved. One report
  went beyond present absence to make claims about past receipt and
  future verification. Preserve 45b as a baseline. Require disclosure
  for all ten and add four supported controls, making 41 examples.
  The independent check failed first in premises-red46. Strengthen
  CheckDocument for both conditions. Preserve the original submissions.
- In artifacts/outcome-phase2, glimmer-premises46 passed 40/41,
  glimmer-clauses46 passed 38/41 and glimmer-period46 passed 39/41.
  Removed the clause projection. Two byte-identical requests on
  example 17 produced different assumptions at zero temperature.
  DocumentAttribution now separates required quantities from arithmetic.
  glimmer-quantified46 and replay passed 41/41. input-sdk46-final
  passed 77/77. quantified46 passed 66/66. All diagnostics use scripted
  coverage and live attribution, with examples independent of the gate.
- glimmer-events46 passed 3/5. Both failed challenges required a third
  draft. Case o2-history was added to check a real recovery after a
  report of earlier receipt without evidence. A coverage objection
  prevented the reviewer from assessing nonnumeric additions. A2 grouped
  two different multipliers under one verdict. See compound-review.json.
  Collect both reviews when new claims are present and separate units.

- joint46 passed 66/66 including both authors for
  O2_missing_file_does_not_establish_its_history. The first SDK check
  returned a historical coverage answer as an attribution, now separately
  scripted. joint-sdk46-final passed 77/77. glimmer-joint46 passed 5/5
  with five matching replays. Each challenged report needed one return.
  glimmer-units46 passed all 41 diagnostics. Isolating the two unverified
  time claims separately then exposed one false approval in two probes.
  The full diagnostic now has 43 examples. glimmer-basis46 passed 41/43.
  The SDK now distinguishes the evidence for a state from the evidence
  for a prior event. Preserve the prior responses in
  refinement-temporal-evidence.json and check each independently.

- state-sdk46 passed 79/79. glimmer-state46 passed 43/43 live
  attribution judgments with scripted coverage. Both the source replay
  and the offline replay on frozen 46b passed 43/43. All 37 earlier
  sources and submissions are unchanged. Ten expected verdicts were
  tightened and six controls added.
- 46b freeze verified against control-46b-inputs.csv, exact-46b.csv
  and verified-archives-46b.json (1,108 files, 14 packages, four
  bundles). The package suites passed with SDK 1,297, Producer 768,
  QA 279, Personal Assistant 7 and Technical Director 338. Respectively
  4, 6, 6, 0 and 11 skipped. The Technical Director tests were restored
  against feed-46b.config to remove a stale restore path.

- 46b focused tests passed 126/126. Glimmer passed 13/14 main workflows.
  See glimmer-46b and glimmer-46b-replay. The G2 wait case treated the
  scoring decision as a hold on independent controls. Its fifth call
  diverged on replay. Keep that failure. The other 32 planned live
  checks were not run on this build.
- 47b reuses the 46b SDK, contracts, QA, Technical Director and assistant
  packages. Producer 6.49.5 is still unpublished. The publication now
  references the review that separated the assignments. Both estimate
  paths and the scheduling check use the assigned result. A missing
  reporting manager no longer breaks a pending decision wake. The
  assessment sees work and evidence without session or employee IDs.
  See scope47 (10 passed), scope-facts47 (11 passed), pr-47b (769 passed,
  six live tests skipped) and verified-archives-47b.json. Rechecked
  1,109 frozen files, 14 package hashes and four agent bundles.

- The 46b baseline passed the first 1,568 checks. Its final working-tree
  delivery build overlapped a package build and failed with CS1704.
  47b passed 131 focused cases but had four mixed project dependency
  manifests. Retain both attempts. The new package-reference check
  also stopped an incremental build with one stale manifest.
- Diagnostic workflows-pg-47b passed 277/277. The 131 focused tests
  passed on 47b and again on clean 47c, including both G2 held-decision
  cases and five staffing controls. Keep these counts separate.
- 47c is a clean package rebuild. Run -PackageOnly for the baseline.
  Verified the origin and hashes of its dependencies and frozen inputs.
  No model trials on 47b or 47c yet. See the phase review for the
  isolated run details. The retired-*.csv ledgers cover 60 obsolete
  restore directories and 79 extracted duplicate publishes, 44,916,604,680
  bytes of generated files. Original evidence and bundles remain.

- 47c passed the full package-only PostgreSQL baseline. All 1,621 cases
  passed (9 starter, 3 first-contact, 1,284 platform, 277 frozen
  workflows and 48 delivery tests). The frozen workflow assembly hash
  matches the report. See baseline-pg-47c.log and
  artifacts/orchestration/d6bf0bb8909c4c28bf5d3df7c9ab2133. Of 131
  focused cases in phase2-47c, 129 overlap. The two additional A2
  disputed-assumption variants passed with different authors.
  The isolated database was stopped. No C-Sweet instance was started.
- Receipt audit on 47c. Test-OrchestrationReceipts.ps1 reproduced
  acceptance of two matching traces missing the quality observation.
  Compare-OrchestrationReceipts.ps1 now rejects all five new defects.
  Rechecked 32 Glimmer and 18 Qwen historical outcomes successfully.
  See the phase review's offline audit. glimmer-state46-replay47c passed
  43/43 isolated cases. No further live requests were sent.

- December 31, 08:36. The user explicitly authorized sending the synthetic
  workflow prompts, fixtures and agent outputs to the designated private inference endpoint.
  Verified 1,109 frozen inputs, 14 packages, four bundles and the dependency
  manifests for 47c before starting. The endpoint reported muse-glimmer-1.5.

- 08:43. Glimmer passed 46/46. All 33 live workflows matched strict
  replay. No repeated content in 52 submissions. The 13 supplemental
  checks and the separate replay of the existing-work link passed.
  The assignment in g2-wait reached independent acceptance on the first
  attempt with scoring still reserved. All frozen hashes rechecked.
  See the 47c Glimmer section of orchestration-phase-2-review.md.

## December 31 laptop handoff

Continue development from `main`. The original desktop snapshots are on
`handoff/phase2-47c` in the eight repositories below. Technical Director
also has `handoff/phase2-47c-planning`. Its merge keeps indexed manager
directions and checks for incomplete answers on restart. Do not treat
the new agent builds as the binaries used for Glimmer's 47c result.

| Repository | Integrated version or scope | Desktop snapshot |
|---|---|---|
| C-Sweet | Headquarters, harness, UI, Personal Assistant 0.3.1 | 0ff1eee1 |
| CSweet.WorkManagement.Contracts | 5.36.0 | 0ab7c26 |
| CSweet.Agent.Sdk | SDK and Testing 5.84.0 | 54ab0fc |
| CSweet.Agent.Producer.VideoGame | 6.50.1 | daaa266 |
| CSweet.Agent.QA.VideoGame | 5.20.1 | 3501ef9 |
| CSweet.Agent.TechnicalDirector.VideoGame | 6.30.1 | 26cd710 and 5e7416c |
| CSweet.Agent.SoftwareArchitect | 1.3.0 with the newer SDK | 1a90faa |
| CSweet.Agent.SoftwareDeveloper | 2.17.0 with the same regression fix | 5c1e0c8 |

For a fresh checkout, use PowerShell from a new empty directory with Git
and the .NET 10 SDK installed. Keep the repositories alongside one another.

```powershell
$repos = @(
  'C-Sweet', 'CSweet.WorkManagement.Contracts', 'CSweet.Agent.Sdk',
  'CSweet.Agent.Producer.VideoGame', 'CSweet.Agent.QA.VideoGame',
  'CSweet.Agent.TechnicalDirector.VideoGame', 'CSweet.Agent.SoftwareArchitect',
  'CSweet.Agent.SoftwareDeveloper', 'CSweet.Agent.Engineer.VideoGame',
  'CSweet.Agent.Director.VideoGame', 'CSweet.Agent.CreativeDirector.VideoGame',
  'CSweet.Agent.GameDesigner', 'CSweet.Agent.ChiefOfStaff',
  'CSweet.Agent.UiUxAccessibilityDesigner.VideoGame', 'CSweet.Memory',
  'CSweet.Isolation', 'CSweet.Office.Contracts'
)
foreach ($repo in $repos) {
  $folder = if ($repo -eq 'C-Sweet') { 'csweet' } else { $repo }
  git clone --branch main "https://github.com/CrosswiredStudios/$repo.git" $folder
  if ($LASTEXITCODE) { throw "Failed to clone $repo" }
}
Set-Location csweet
dotnet test tests/CSweet.GameRoleWorkflow.Tests -c Release --filter 'Category!=LiveModel&(FullyQualifiedName~PlanningDirectionJourneyTests|FullyQualifiedName~Unsupported_answer_cannot|FullyQualifiedName~Unassigned_planning_check|FullyQualifiedName~Related_planning_questions)'
```

The six scripted cases check the planning handoff, preservation of open
decisions and worker pickup. For the live comparison, see
[reproducing the comparison](orchestration-phase-2-review.md#reproducing-the-comparison).
Keep raw prompts and test outputs private. The desktop archive
`artifacts/C-Sweet-47c-private-handoff.zip` contains the frozen assemblies,
inputs, captures and checksums. Transfer it separately if running matched
Qwen on another computer. Without those files, run both models on one
new frozen build and retain each model's replay.


## December 31 Glimmer MVP

The [47c Qwen results](orchestration-phase-2-review.md#qwen-live-results-on-47c)
reproduced four failures on the same build that passed Glimmer. All 33
workflow replays agreed with the originals, including the failures.
At the user's request, develop and evaluate the MVP with Muse Glimmer 1.5.
Record Qwen incompatibilities for later. Do not spend development cycles
tuning for Qwen or require a switch for the MVP. Keep the original paired
qualification requirement visible and report each model separately.

The server reported muse-glimmer-1.5. On mvp1, Glimmer passed
46/46 live checks. All 33 workflow replays matched, with 51
redelivered pairs and no repeated revision content. All 131 focused
checks passed. The package-only PostgreSQL baseline passed all 1,621
cases, including 129 of those focused checks. The integrated agents used SDK and
Testing 5.84.0 and WorkManagement.Contracts 5.36.0. The unqualified
5.84.1 experiment remains on [separate archive branches](orchestration-phase-2-review.md#qwen-compatibility-archive). See the
[merged results](orchestration-phase-2-review.md#glimmer-verification-on-mvp1).

## December 31 · Root-site trial

The [production run](../../run-reviews/glimmer-studios-neon-breakout-49eacb28-2026-12-31.md)
exposed verification and follow-up defects. Added [required variations](orchestration-extensibility-tests.md#neon-breakout-8)
to G2/S2, G3/X3, G4/P4, G5 and G7. QA 5.20.2 and Technical Director 6.30.2
use the original SDK 5.84.0 and work contracts 5.36.0. See [commands,
scope, failing controls and results](orchestration-phase-2-review.md#root-site-verification).

## January 1 · Glimmer comparison after the root-site trial

See [the review record](orchestration-phase-2-review.md#january-1-glimmer-comparison).
Producer 6.50.2 retains the reviewed boundary when judging scheduling risks.
SDK and Testing 5.84.2 distinguish an added trigger from a conditional
calculation and expose candidate history to review. The published 5.84.3 SDK
(`8bc3305`) separates past and future assertions from arithmetic, binds
the shared checklist to the assigned contribution and retains the
unlinked-history failures. Producer `5525c29` pins this build. The bundled Personal
Assistant is 0.3.2. Work contracts remain 5.36.0. The unreleased 5.84.1
prototype remains separate. The [live run](../../run-reviews/glimmer-studios-neon-breakout-49eacb28-2026-12-31.md)
is still blocked. Its recovery is a separate G4/P4 observation.

The [mvp9 comparison](orchestration-phase-2-review.md#glimmer-verification-on-mvp9)
matched 52 redelivered pairs without repeated revision content. Both
NuGet packages are available. SDK PR 47 merged at `2c4424b8` and Producer
PR 40 at `74bb8542`. The separate QA selection exposed two restrictions
in the workstation fixture. [Both captured turns](orchestration-phase-2-review.md#root-site-inspection-after-mvp9)
now pass under a deny-all shell policy. QA 5.20.3 passed 287 checks.
QA PR 33 merged at `bea246ed`. The 36 scripted review journeys also
passed against this release with SDK 5.84.3 and Producer 6.50.2. The
isolated baseline passed all 1,623 tests. Published Producer 6.50.2, QA
5.20.3 and Technical Director 6.30.2 bundles passed SHA-256 and CSAB
checks. All eight PR checks passed before Headquarters PR 199 merged
at `121d2cc2`. Installed versions and the live deployment are separate.

## January 1 · Phase 3 initial observations

The local probes use the frozen mvp9 SDK. These are structural
reproductions, without inference or a new lease. They establish which
faults the validator conflates. They do not identify the original Qwen
mistake. Private scripts and logs are in
`D:/CSweet-TestCache/01a2c867/phase3/diagnostics`. From the Headquarters
root run `Observe-Retained.ps1`, which also invokes `Observe-Amendments.ps1`
and the earlier `mvp9/Observe-Planning.ps1`.

* **G3.** A valid edit to scoring retained the controls proposal.
  `RefinementRecovery.ApplyAmendments` gave the same response for a
  duplicate, a missing description, an absent target and a non-executable
  target. On the retained plan, the valid pair passed. Replacing the second
  target with parent 0 or missing index 18 produced the same rejection.
  The six inputs still matched their initial hashes. The fixture has 24
  historical records, 19 findings and 18 proposed items, 12 executable.
* **S3.** `ScopedWorkRefinement.Validate` rejected a role outside the
  offer, empty title, self-dependency, invalid parent, outdated prerequisite
  and two-item cycle. All six returned the same broad message. The cycle
  tripped the earlier-index rule. Combined incremental validation is unproven.

## January 1 · Omnibook #32

The user reported a downstream document failure before the art worker
received an assignment. The original plan status on that machine has not
been observed. This is an additional [R3/O3 control](orchestration-extensibility-tests.md#omnibook-32--r3-and-o3).
The synthetic tests do not establish recovery on the Omnibook.

`WorkArtifactRepositoryInput.RequireDocumentAuthorityAsync` is shared
between sprint preflight and the current platform read at dispatch.
`RetainedDocumentAuthority` checks the original rejected candidate, resolved
findings and completed correction links through an exact accepted successor.
The original plan remains stopped. No grant, execution or receipt is
created by the check. A committed correction signals the existing worker.
The normal sprint scan recovers missed hints and pre-upgrade holds.

The first fixture lacked the executor grant and its reader returned a
payload without the assigned attempt identity. After fixing both controls,
`Playthrough_report_keeps_prior_Story_evidence_and_leases_once_after_restart`
failed 3 of 25 cases on the original code. Each stopped at the active
plan predicate. The final scripted AgentHarness run passed 34 of 34
including two successive corrections. Preflight matched pickup. Each
retained case had one dispatch and one claimed attempt after repeated
pulses and fresh readers. The probe reads the evidence and issues no
publication. No model judgment changed. Broader regression results
were 52 repository inputs, 22 dependency documents, 35 quality and 194
dispatch recovery, 303 total. Run `dotnet test tests/CSweet.UnitTests`
with filter `FullyQualifiedName~ArtifactRepositoryInputTests|FullyQualifiedName~WorkDependencyDocumentTests|FullyQualifiedName~WorkDependencyQualityTests|FullyQualifiedName~WorkDispatchRecoveryTests`.
The before and after files are `issue32-controlled.trx` and
`issue32-exact.trx` under `D:/CSweet-TestCache/01a2c867/phase3/operator`.

**Live observation, January 2 03:14–03:33 UTC (January 1 Pacific).** In
Glimmer Games (`d712e838-ca35-4414-ab5a-b61fcb0f0c4f`), Glimmer Blocks task
`54d70495-44c2-423a-8c9c-ed5030c9f98e` (#32) recorded
`stage.prerequisite.restored` at 03:14:11 and one dispatched attempt. Marcus
Bennett claimed its `work.execution.run` at 03:14:55. The live lease binds
the original specialist stage `0de095db-1d4a-45f8-85f5-8d070f702c69` and
assignment revision 1. This confirms live recovery through worker pickup;
it does not establish completion of the art specification.

At the 03:32:45 activity snapshot, the same first attempt was `Unconfirmed`.
Its lease expired at 03:35:43, while last reported task progress remained
03:15:19. The worker renewed its MCP session at 03:30:56. Basalt model
`muse-glimmer-1.5` run `d6d52ac1-0e6a-4e01-9cc9-08e0292ef3d2` remained
Running from 03:14:58 with no recorded response or completion; the live
stream inspector showed Waiting for model and no output. The employee
timeline from 03:14 had no next page. The exact provider-versus-platform
waiting point remains unverified: available console logs did not establish
it and no structured AgentHost telemetry was available in the dashboard.
The checked-in `PlatformLlmJobOptions.GenerationTimeoutSeconds` default is
zero; the live effective override was not inspected. Session renewal proves
liveness, not task progress. No retry, reassignment, restart or stored-state
repair was performed. Investigate inference dispatch/first-output liveness
and preserve the original task and retry budget during recovery.

**Follow-up, January 2 03:55 UTC.** A local AgentHost heap capture located
the pending HTTP SSE read. The original attempt failed with retryable
`runtime.lease_renewal` at 03:40:38, contemporaneous with the capture; the
diagnostic pause may have contributed. The company dispatched a second
specialist attempt, retained assignment revision 1, submitted the art bible
at 03:42:10 and completed #32 after a 5/5 quality pass at 03:42:59.
The new provider-silence/restart fix was not deployed. See the
[run review](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md)
for evidence, intervention attribution and regression coverage. Do not
requeue the completed ticket to verify the source fix.

## January 1 · Field repair and first live journeys

The initial experiments used candidate SDK and Testing 5.85.0. `RefinementField`
identifies the rejected field in the offered rows. `RefinementRepair`
reserves a call before inference, saves the provisional response, patches
one field and runs the full validation again. `DecisionBatches` reads
old snapshots and retains choices by item, with a shared allowance for
the occurrence. A restart, reshuffle or smaller batch must not refund
an interrupted call. Use the accountable owner's state across delegates.
No judgment grants permission to publish.

Local evidence is in `D:/CSweet-TestCache/01a2c867/phase3`. The first SDK
run passed 1,313 with four optional skips and the pending 5.85.0 release
notes check failing. Notes added. 52 focused checks passed before adding
the parent dependency control. Both candidate nupkg versions checked.
Cross-agent tests use Release, published work contracts and a separate
local package feed. Initial filters on the file name and a concurrently
built stale binary discovered zero tests. Neither counts.

* G3 used the two production developer implementations. The synthetic
  24-row, 19-finding run reopened only finding 2 after an unoffered link.
  History remained intact and a new task got the Sprint 3 lease. The actual
  retained files stayed local. In the two-document variation the first
  Glimmer capture reached delivery but reassigned an unrelated amendment.
  That is a semantic failure. With one candidate, ask whether the subjects
  match and let code bind the target. Glimmer declined the unrelated edit.
  The retained draft stayed unchanged. `live-g3-02` and its replay passed.
* S3 exercised role, title, self and cycle failures at the public contributor
  callback, replay and Producer receipt. The first live repair selected
  a parent as prerequisite. Exclude containers and assert no such edge.
* R3 injected May's count into the June citation. Glimmer independently
  rejected the June note, the developer corrected it to 97, and QA passed.
  May retained a single revision. Shared-source change still needs a live test.
* P3 used a read-only personal draft. Glimmer asked once for the period,
  produced one 45-day label and acknowledged the paraphrase. Redelivery
  added no work. The original draft stayed unchanged.

`journey/combined03.trx` passed 20 cases in 39 seconds with the container
check. Filters on `CSweet.GameRoleWorkflow.Tests` were `G3_repair_`,
`R3_return_only` and `PublicRefinementJourneyTests` except
`LivePublicRefinement`. `journey/personal03.trx` passed 9 in four seconds
for `P3_reuse_` and `P2_owner_receives`. Captures under `live-03` and
`live-p3-01` use muse-glimmer-1.5. The invalid first proposals and R3
planning were scripted. G3 amendment repair, review and delivery, S3
field repairs, R3 author correction and reviews, and P3 chat ran live.

## January 1 · Phase 3 package and replay results

The scope is the Glimmer MVP. The user deferred Qwen qualification and
requested a pause after Phase 3. All evidence below is isolated from the
running company. No ticket, installed payload, decision or live business
record was edited. The Omnibook source plan state and actual #8 recovery
remain unobserved. Keep Office startup churn separate.

| Group | Observation and replay |
| --- | --- |
| G3 | `G3_repair_only_the_disputed_reference_before_sprint_three` exercised both developers. In the large synthetic case, only item 2 returned after an invalid w99. The 18 pending choices required 19 answers across five calls. Glimmer selected w0 for the disputed choice. For the two-document case it declined an unrelated edit, preserved the previous proposal and completed independent review of both deliveries. |
| S3 | `PublicRefinementJourneyTests` exercised the contributor callback, actual Producer receipt, fresh-host replay and four Glimmer field repairs. The cycle and self-reference received distinct feedback. The invalid drafts never reached publication. |
| R3 | `R3_return_only_the_unsupported_month_to_the_author` retained May. The author corrected June from 82 to 97 after independent rejection. `R3_shared_source_invalidates_only_its_dependent_reviews` replaced the desk log with revision 2 showing 93. Three initial reviews and exactly two more rejected June and reconfirmed May. The unrelated door log needed no second call. |
| C3 | `C3_repeated_edit_preserves_the_other_edition` checked both orderings and developers. Only the repeated French edit was returned. The English edit and both planned paths survived. Glimmer handled the disputed field on the reordered case. |
| A3 | Producer `Planning_wait_survives_advice_and_restart_until_execution_changes` and `Live_A3_replace_the_withdrawn_reviewer` exercised refusal after local selection. The sandbox accepted no effect from the refused call. The actual rejection appeared once in the new decision. Two route selections produced one session and one linked card through redelivery. An early fixture gave two people the original planner role, randomly changing the outline owner. A separate controls reviewer keeps the planner stable. |
| O3 | `O3_interrupted_location_review_and_X3_exhaustion_preserve_other_locations` charged the interrupted call before the replacement saw a revised South record. North and West kept their choices. The replacement used the other production review implementation. |
| P3 | `P3_reuse_the_supplied_detail_without_reissuing_the_result` exercised a paraphrased reply and redelivery. One clarification, one authorized 45-day result and no draft mutation. |
| X3 | Repeated South failures exhausted the original three-call limit across a reviewer switch and smaller batch. `X3_exhausted_repair_returns_the_specific_gap_to_the_requesting_owner` verified the owner-facing reason and one blocked response on replay. Neither hold counts as a delivery. |

The R3 shared-source and O3/X3 tests use the SDK owner's retained-state
fixture with public QA and Software QA callbacks. The fixture supplies
source revisions and assignment changes. It does not simulate a live
company recovering by itself. In G3, C3 and S3 the bad proposals are
scripted. Large-batch and edition routing outside the disputed field
is scripted. A3 uses a scripted sprint judgment and platform refusal.
The two recipient selections ran live. O3 and X3 use deterministic
faults and scripted reviewer answers.

### Neon Breakout #8 · instrument correction

The first restart trial incorrectly accepted a canvas-only run after the
test script stopped before measuring the framebuffer. The old repair
list contained only failed checks, so it omitted the unreached one.
`GameQaInteractionTesting.InterruptedCriteria` retains the affected
criterion and partial observations. The existing comparison reviews
actual corrected measurements before allowing a pass. An unavailable
measurement remains unverified. A genuine candidate change still fails
the independent input check.

`Instrument_repair_keeps_prior_proof_and_budget_across_restart` passed
both cases. Four launches including smoke, one result comment and no
extra launch or comment on redelivery. Glimmer accepted the complete
run and rejected the fragment even with an injected preflight miss.
The QA tools and browser reports here are fixtures. This is separate
from the earlier real Chromium root-site trial. The local logs include
`qa/restart2.trx` (false pass) and `qa/liveAudit2.trx` (4 passed).

### Releases and reproducibility

* [SDK #48](https://github.com/CrosswiredStudios/CSweet.Agent.Sdk/pull/48)
  published SDK and Testing 5.85.0 from c29d8fe6. Release tests passed
  1,322 with four opt-in skips plus two sample checks. Template tests
  passed nine and its self-test passed. Both restored packages matched
  the official NuGet downloads byte for byte.
* [Producer 6.50.3](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/releases/tag/v6.50.3)
  passed 771 with six opt-in skips including a live routing pass in the
  executed count. [Technical Director 6.30.3](https://github.com/CrosswiredStudios/CSweet.Agent.TechnicalDirector.VideoGame/releases/tag/v6.30.3)
  passed 348 with 14 opt-in skips.
  [QA 5.20.4](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/releases/tag/v5.20.4)
  passed 288 with seven opt-in skips, plus the separate live run above.
  All three automatic releases include a Linux x64 bundle and checksum.
  Bundled Personal Assistant 0.3.3 passed seven tests. All four Linux
  publish directories passed self-test and CSAB packing and verification.
  The bundles have not been installed into the user's company.
* [Headquarters #201](https://github.com/CrosswiredStudios/C-Sweet/pull/201)
  merged as e4798432 with Linux, macOS and MCP checks green.
  [Headquarters #202](https://github.com/CrosswiredStudios/C-Sweet/pull/202)
  contains the workflow and package changes. Work contracts stay at 5.35.0.
* Under `D:/CSweet-TestCache/01a2c867/phase3/journey`,
  `public-final.trx` passed 60 deterministic cases. `public-live-final.trx`
  passed seven Glimmer cases in 33 seconds. `public-replay-final.trx`
  passed the same seven in 20 seconds with 33 captured responses from
  `public-live-final`. An earlier replay substituting a loopback URL failed
  the request binding check. Replaying the unchanged endpoint identity
  passed without modifying the recordings.
* `history2.trx` passed 61 cases in 68 seconds, including the local-only
  `G3_repair_retained_history_without_external_inference`. To reproduce
  that case, set only `CSWEET_RETAINED_INPUT` to the absolute path of
  `artifacts/planning-handoff`. Run that name as the test filter.
  With no model endpoint the real handoff snapshot supplied 24 history
  records, 18 proposed items and 19 findings. The scripted fault p99
  reopened only finding 2. All 19 published dispositions matched their
  expected targets, the proposals stayed unchanged, and one new executable
  item received its first Sprint 3 lease. Original assignments, planning
  revisions and sprint membership survived. All six fixture hashes matched
  before and after. A lease does not prove the resulting game was fixed.
  After adding this offline test, all seven synthetic live cases passed
  again in 33 seconds and all seven replays in 20 seconds. See
  `history-live.trx`, `history-replay.trx` and `history-capture`.
* Run `dotnet test tests/CSweet.GameRoleWorkflow.Tests -c Release` with
  sibling references disabled and filter
  `FullyQualifiedName~Live_G3_repair_|FullyQualifiedName~Live_C3_repair_|FullyQualifiedName~Live_R3_return_only|FullyQualifiedName~Live_R3_shared|FullyQualifiedName~Live_S3_correct_individual|FullyQualifiedName~Live_P3_reuse`.
  Use a fresh empty synthetic input directory, the approved Glimmer endpoint
  and model for both correction and review. Set `CSWEET_PHASE1_CAPTURE`
  for the first run and only `CSWEET_PHASE1_REPLAY` for the second.
  Keep the two endpoint settings identical. Do not point these live tests
  at a company export.
* `scripts/Test-OrchestrationReaders.ps1` passed seed, upgrade and rollback
  with published 5.84.3 and 5.85.0. Both contributions and split bytes
  survived. The 5.83.0 package was unavailable from NuGet and the combined
  feed excluded it. An isolated copy of the original P9 baseline passed
  legacy readback and correctly refused the unsupported split.
  These are serialized reader checks, separate from a deployment rollback.

## Next action

At the Phase 3 boundary, use [#202](https://github.com/CrosswiredStudios/C-Sweet/pull/202)
for integration results and release provenance. The local Docker
client stalled before returning a test container ID. A bounded status read
also timed out. Stopped only the waiting test client. Use the isolated
GitHub runner for PostgreSQL coverage. Do not restart the user's Docker
service. Keep the incident variations in [the matrix](orchestration-extensibility-tests.md#neon-breakout-8).
Pause before Phase 4 per user direction. Leave Qwen for paired qualification.
On resumption start with an isolated G4/P4 recovery trial before observing
the preserved company. Use Installed Agents for any live update.
