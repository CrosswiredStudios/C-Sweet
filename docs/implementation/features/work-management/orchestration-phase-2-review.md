# Phase 2 review · Planning and independent verification

**Glimmer MVP passed. Paired qualification remains open.** The [tracker](orchestration-tracker.md) records attempts and recovery.
The [matrix](orchestration-extensibility-tests.md#phase-2-tests) defines the gate.
The harness results come from isolated projects. No changes were applied to a running company.

## January 1 Glimmer comparison

January builds mvp2 through mvp8 are diagnostic. Keep comparison results separate
even where two builds share a package. All inference here used synthetic
assignments with Muse Glimmer 1.5.

* **mvp2** passed 32 of 33 workflows. Replay reproduced the G2 hold.
  The reviewer reserved scoring, but the estimate described a generic
  decision before editing. Scheduling received the task and a flag
  without the reserved result. It requested an unnecessary decision.
  Both worker variants of the new regression failed before the fix.
* **mvp3** passed four scripted scheduling cases. The live targeted case
  still held the guide. Merely appending the missing statement to the
  estimator's instructions did not clarify which result the hold governed.
  In a separate QA run the model chose a workspace command after reading
  both files. The root-site fixture rejected that selection before launch.
  There was no accepted verdict. Its arguments were not retained.
* **mvp4** passed targeted G2 live and replay. In the full run 31 of 33
  passed. Replay reproduced the two failures. Both corrected documents
  eventually passed but took three revisions against a two-revision
  requirement. The A2 reviewer called an explicitly assumed shipment an
  extra triggering event. The O2 reviewer inferred that publishing a
  November report might overwrite the accepted October report.
  Neither run receives credit for meeting the correction limit.
  Its PostgreSQL run also detected a delivery assembly built against the
  next SDK. Discard that run even though its individual tests passed.
* **mvp5** passed 32 of 33 workflows and all 13 supplemental checks.
  The 14 core and 13 earlier workflows matched recorded replay. The three
  broker cases passed live and on replay. The extra suite reproduced
  `Live_O2_correct_an_unobserved_history` failing in both modes. The
  incomplete callback inventory prevented a full receipt comparison.
  Keep the failure in the count. The reviewer asked for a previous result
  in a separate report and missed two claims in the first revision.
  A missing file cannot prove it never arrived. An outstanding prerequisite
  cannot guarantee the dependent operation will take place. A second review
  noticed the latter problem. The third revision exceeded the two allowed
  by the scenario. Keep the original correction budget.
* **mvp6** reproduced a false approval on the first revision of the
  unlinked O2 report, live and recorded. An optional list of premises
  omitted the claim about earlier receipt. The reviewer classified a
  promised action as conditional, a valid category for a disclosed
  calculation assumption. This lost the distinction between a stated
  condition and a guarantee. All 13 supplemental checks passed.
* **mvp7** rejected both unsupported statements in one verdict and the
  author removed them. The coverage judgment on the corrected report
  demanded a copy of the earlier result. Replay reproduced the third
  revision. No credit for O2. Both the 14 core workflows and the 13
  supplemental checks passed live. The broker A2 comparison required three
  revisions. Its attribution recorded a disclosed one-shipment assumption
  and also treated the same multiplier as an unsupported rule change.
* **mvp8** passed the unlinked O2 case in 9.61 seconds with five model
  requests, two distinct revisions of one document and one independent
  acceptance. The three extra cases matched replay. The direct A2 route
  then reproduced the mvp7 broker objection. The direct route passed 13
  of 14 core cases. No approval transfers from another build or route.

`EstimateBoundariesAsync` joins the manager's retained results by proposal
item and shared outcome. `PreventsSchedulingAsync` receives assigned and
reserved statements separately. Only this judgment depends on the other
result. The effort fingerprint and worker input stay unchanged. The new
judgment key includes the reviewed mapping. An existing decision retains
its normal authority. Four diagnostic prompts spanning both failed inputs
allowed independent work twice and held explicit prerequisites twice.
The actual workflow is the acceptance test.

`DocumentAttribution` now asks about an added trigger separately from
the basis of a multiplier. Retained objections using the old spelling
still require correction. `ArtifactDeliveryReview.ExecuteAsync` takes
task origin and prior acceptance from the document it already reads.
The brief alone cannot establish which artifact would be replaced.
This observation grants no approval and makes no assertion about a
different document. The SDK retains both failing replies in its
`refinement-disclosed-premise` and `refinement-presumed-overwrite` fixtures.

The no-link variation deliberately supplies no `retained-result.v1`.
The mvp5 reviewer embedded assigned results as escaped text among the
evidence and ran the temporal premise check only when an earlier result
was linked. SDK 5.84.3 (`c087e017`) separates the original reviewed results
from observations and checks premises for free prose with or without a
history link. The ordered passage check for extracts remains separate.
An absent link grants no evidence that another document is preserved.
The SDK fixture `refinement-unlinked-history.json` retains both original
responses. `Unlinked_result_has_a_review_boundary_and_requires_support_for_promises`
and `An_absent_history_link_cannot_waive_the_premise_audit` failed before
the change and passed afterwards. The cross-agent regression compares
each assigned result with the actual lease evidence and checks that the
reviewer receives it once. The coverage and factual checks still make
independent judgments on the candidate.

### Review changes after mvp6

`DocumentAttribution.InspectAsync` asks separately about assertions of
past events and subsequent actions in free prose. An unsupported event
can veto a positive general claim assessment. A quantitative claim also
requires evidence for its inputs. Code returns all the objections to the
author together. The first diagnostic distinguished a promised outcome
but still inferred prior nonreceipt. Requiring evidence of the earlier
event distinguished both unsupported claims from a pending decision and
from a separate room-access example with and without documented events.
These four probes do not substitute for the production callback.

The mvp7 prompt repeated the shared brief in the description, requirements,
two copies of the checklist and the approved source. `ArtifactDeliveryReview`
now supplies the exact checklist once, drops a description only when identical
to a requirement, and places the assigned results alongside the history of
the target in `reviewBoundary`. A separate contribution is reviewed against
its part of the shared brief. A combined assignment still requires every
part. Neither scope nor history overrides an independent rejection. The two
variants of `Separate_review_keeps_every_criterion_once_and_preserves_distinct_instructions`
failed on the old input and passed on the new one. The false approval and
second coverage rejection are retained in the same SDK fixture.

### Direct and broker comparison

On both routes the factual check duplicated the decision about the basis
of a multiplier. `DocumentAttribution.Check` now compares the subject,
unit, timing and applicability of a rule. The calculation input review
alone judges whether each quantity is justified. An earlier explicit
objection still vetoes approval. Both synthetic replies are retained in
`refinement-disputed-quantity.json`. The four
`A_conditional_quantity_does_not_decide_whether_the_rule_changed`
cases failed before the change. All passed afterwards, including the
changed unit and changed applicability controls. A diagnostic using the
old broker schema was discarded. With the schema synchronized, the six
diagnostics accepted both disclosed calculations and the corrected report,
and found the invented offer, extra trigger and unsupported event claims.
The ordered extract uses a different schema.

### Baseline and release ordering

All attempts after mvp5 share an unpublished version during development.
Each has a separate package cache and frozen workflow build. The mvp6
delivery rebuild tried to overwrite a platform assembly locked by a
different test host. Its database run is incomplete. The mvp9 baseline
uses a build directory under its own run ID. In package-only mode with
a frozen workflow, `Assert-WorkPackages` now compares the actual SDK,
Testing and work contract assembly hashes as well as their versions.
The two variants of `G2_schedule_checks_an_ambiguous_hold_against_the_reserved_result`
are required in the game workflow suite.

Headquarters CI consumers that restore from NuGet failed with NU1102
before publication of 5.84.3. All eight checks passed on `e7994dc6`
after publication. Headquarters PR 199 merged at `121d2cc2`.
The initial macOS and remote MCP failures occurred before test execution.

### Package checks on mvp9

The SDK solution passed 1,314 SDK and two sample tests. Four opt-in tests
run separately. An earlier invocation found missing version-matched notes
while the release was being prepared. The final solution run includes
the notes. SDK and Testing packages both contain version 5.84.3. The SDK
assembly in the package, the SDK test directory and the Producer Linux
publication matched SHA-256
`80E75BCC423CA9A9995FDF6EB6C970FF70F6195240B9A59FF958780F4C440F3E`.
Producer 6.50.2 passed its self-test, NuGet version inspection and local
Linux bundle verification. Personal Assistant 0.3.2 passed seven tests,
self-test and package version inspection.

`Test-OrchestrationReaders.ps1` passed the 5.83.0 → 5.84.3 → 5.83.0
register round trip. The earlier validator preserved the original record
and refused the split. A second run with 5.84.2 initially failed because
the script expected every earlier version to refuse splits. Split support
shipped in 5.84.0. The revised check ran both version pairs in separate
processes. It still requires rejection by 5.83.0 and requires 5.84.2 to
validate both contributions and reproduce the split bytes exactly.
Both passed. See `readers-legacy-verified.log` and
`readers-release-verified.log`. This is a register compatibility test.
Production migration and rollback remain separate gates.

Private records are under `D:/CSweet-TestCache/01a2c867/phase2/` in
`mvp2`, `mvp2-red` and `mvp3` through `mvp9`. The old frozen directories
from `artifacts/outcome-phase1` and `artifacts/outcome-phase2` moved to
`preserved-outcome-phase1` and `preserved-outcome-phase2` under the parent
of that cache. Original directory names and SHA-256 contents were preserved.
Keep synthetic captures and binary archives out of source control.

### Glimmer verification on mvp9

The frozen build used SDK and Testing 5.84.3, work contracts 5.36.0,
Producer 6.50.2, QA 5.20.2 and Technical Director 6.30.2. All 46 live
checks passed on Glimmer, including the 13 supplemental checks in
`supplemental` (four SDK, six Producer, one QA, one handoff using the
actual QA export, one existing-work link). The link also passed recorded
replay. No Qwen comparison was run against these binaries.

| Live suite | Passed | Requests | Submissions | Independent approvals | Redelivered pairs |
| --- | ---: | ---: | ---: | ---: | ---: |
| Main | 14 | 98 | 19 | 14 | 19 |
| Prior workflows | 13 | 97 | 20 | 16 | 20 |
| Additional checks | 3 | 11 | 5 | 3 | 5 |
| Broker | 3 | 15 | 8 | 5 | 8 |
| Total | 33 | 221 | 52 | 38 | 52 |

`Compare-OrchestrationReceipts.ps1` matched all 33 live outcomes to
recorded execution. No revision content repeated. The 33 cases took
367.27 cumulative seconds, with 418,035 input and 80,876 output tokens
across 220 observed requests and one missing usage record. Compared with
mvp1, this took five more requests, one more submission and 20.49 more
seconds under different concurrent loads. No speedup is claimed.
Direct and broker A2 each took five requests, two distinct revisions
and one independent acceptance. The unlinked O2 report did the same.
G2 with the reserved decision accepted the independent result in one
revision. See `glimmer-{phase,prior,extra,broker}/effects.json` and the
corresponding `-replay` directories under mvp9.

The focused checks passed 126 agent and five staffing cases. All eight
targeted variants passed, including both authors for the ambiguous hold,
independent guide, invented offer and absent history. The 36 scripted
review journeys, 769 Producer and 351 Technical Director tests passed.
These sets overlap. The Producer suite skipped one opt-in case. Live
judgments are counted separately from scripted callbacks.

### Root-site inspection after mvp9

The separate QA 5.20.2 selection passed 284 of 285 tests. On reproduction,
Glimmer requested file inspection and a shell command in one turn.
`SelectSiteAsync` asserted a single launch before the worker could even
return an inspection result. A later trial requested a file listing and
a to-do list together. That trial passed 285 of 286 cases. Neither
failure produced a verdict. Keep the original traces in `qa-diag` and
`qa-release`.

QA 5.20.3 keeps the default worker policy and denies all shell commands
in the workstation site-selection fixture. It lets the harness dispatch
inspection and planning, retaining the six-turn inspection limit, one
root selection, smoke, probe, independent audit and one verdict on replay.
Use a unique `CSWEET_QA_ROOT_CAPTURE` file prefix to capture synthetic
selections. Both captured turns run through `AgentTestHost` as
`Mixed_root_inspection_can_recover_from_a_denied_command_and_replay_one_verdict`
and `Root_site_planning_and_inspection_can_share_one_turn_before_verification`.
Both passed. In `qa-final`, 287 of 287 passed including real Chromium and
Glimmer selection and audit. Two shell requests were rejected before
the model chose the root. The browser probe is fixed test code. The
agent self-test, NuGet inspection and Linux bundle verification passed.
This separate run does not change the QA version in the frozen comparison.

### PostgreSQL and release verification on January 1

Run `Test-OrchestrationBaseline.ps1` with `-PackageOnly -IncludePostgres`,
the frozen `-WorkflowBuild`, the isolated feed and the Director checkout.
The baseline ran against an empty temporary PostgreSQL cluster. All
1,623 passed with no skips. The suites counted 9 starter, 3 first-contact,
1,284 platform, 279 game and 48 delivery cases. See `mvp9/baseline1.log`
and `artifacts/orchestration/660d7a9560dc48af99cf052a92684d2d`. After
shutdown the disposable database and intermediate objects were removed.
All 1,255 entries in `mvp9/phase2-evidence.csv` matched after cleanup.

The separate QA 5.20.3 build also passed all 36 scripted
`ReviewVerificationJourneyTests` using Producer 6.50.2 and SDK 5.84.3.
See `qa-final/journey.trx`. The published Linux bundles for QA 5.20.3,
Technical Director 6.30.2 and Producer 6.50.2 each matched their own
published checksums and passed `pack-csab.py verify`. The release hashes
in `mvp9/release-checks` belong to CI builds. The packaged SDK DLL
matched NuGet 5.84.3 byte for byte for Producer and 5.84.0 for QA
and Technical Director. Using the official SDK and Testing 5.84.3
DLLs in an isolated test directory passed the same eight targeted cases
and 36 scripted journeys. See `release-checks/official.trx`. These
44 overlap with earlier tests. No local package was installed on the
user's company.

## Root-site verification

The [December 31 incident](../../run-reviews/glimmer-studios-neon-breakout-49eacb28-2026-12-31.md)
extends G2 and S2. The first callback reproduction failed only for the root
site. The three existing browser variants passed. A saved QA script became
part of the fingerprinted build. A second experiment found that the SDK
workspace receipt also appeared in the archive. Its contents include the
worker workspace ID. Neither belongs in a directly served candidate.

QA 5.20.2 (`53c4327`) stores scripts by content address in the source-bound
journal. The Git root excludes the SDK receipt and matching untracked
legacy drafts. A tracked product file under `qa/` remains in the build.
A new file after smoke prevents acceptance. On a separately authorized
retry of a blocked stage with legacy root smoke and no interaction state,
QA obtains fresh smoke evidence while retaining the old journal. This
change cannot authorize a retry or complete the Producer's personal task.

Technical Director 6.30.2 (`0f545e5`) asks for checks grounded in the approved
entry point. A runner receipt can be mandatory even when its helper is
provided by the SDK outside the published source. The initial cross-agent
fixture omitted the required scenario receipt and was correctly rejected.
The fixture now supplies both declared receipts for the root. The approval
gate remains unchanged.

| Executed test scope | Result |
| --- | --- |
| QA suite excluding other live-model cases | 285 passed. Six variants of `Browser_QA_uses_the_assigned_VM_with_no_compute_calls_and_redelivery_keeps_one_verdict` include direct probing, shared scenarios and the retained blocked attempt. `Product_file_added_after_root_smoke_prevents_acceptance` blocked a changed candidate. |
| `Live_root_site_audit_uses_real_Chromium_and_replays_one_verdict` (included above) | Glimmer inspected files, selected root smoke and audited the browser observation. Real headless Chromium measured a visible canvas, first pixel RGB 0,128,0, zero console errors and zero external requests. Setup, probe code and submission were scripted. Redelivery added no launch or verdict. |
| Technical Director | 348 offline passes including `Direct_site_review_keeps_the_approved_entry_point_on_replay`. Two opt-in planning tests passed separately with Glimmer. `Live_site_review_distinguishes_optional_and_required_build_outputs` approved direct launch and rejected the same candidate when tracked output copies were required. Replay reused each verdict without inference. |
| `ReviewVerificationJourneyTests` excluding live-model cases | 36 passed with scripted judgments and browser results. `Direct_site_preserves_each_candidate_through_review_verification_and_final_QA` passed the actual review request to QA and returned its result. Each of the two revisions had one smoke and one probe on matching bytes, one comment and no private workspace files. |

Earlier fixture failures included missing approval context and Git history,
and assumptions about exact tool-call counts. Preserve the requirement to
inspect evidence without prescribing the number of inspection calls.
The workstation browser exercise and the cross-agent exercise are separate.
The latter used prebuilt Release references after mixed local SDK and
package references failed to compile. The original business has no new
acceptance or recovery claim.

### Reproduction

Use Release builds with `UseLocalCSweetAgentSdk=false` and
`UseLocalCSweetWorkManagementContracts=false`. For the isolated game
workflow suite set `CSweetGameDirectorRepositoryRoot` to the Director
checkout. Configure the synthetic endpoint with `CSWEET_QA_IMAGE_LIVE_URL`,
`CSWEET_QA_IMAGE_LIVE_MODEL`, `CSWEET_REVIEW_MODEL_URL` and
`CSWEET_REVIEW_MODEL`. Set `CHROMIUM_PATH` and `CSWEET_QA_PLAYWRIGHT`
to the local executable and Playwright package directory. Run each agent
command from its repository and the last command from Headquarters.

```powershell
dotnet test tests/CSweet.Agent.QA.VideoGame.Tests -c Release --filter 'Category!=LiveModel|FullyQualifiedName~Live_root_site_audit'
dotnet test tests/CSweet.Agent.TechnicalDirector.VideoGame.Tests -c Release -p:UseLocalCSweetAgentSdk=false -p:UseLocalCSweetWorkManagementContracts=false --filter 'Category!=LocalInference&Category!=LiveModel|FullyQualifiedName~Live_site_review_distinguishes'
dotnet test tests/CSweet.GameRoleWorkflow.Tests -c Release -p:UseLocalCSweetAgentSdk=false -p:UseLocalCSweetWorkManagementContracts=false --filter 'FullyQualifiedName~ReviewVerificationJourneyTests&Category!=LiveModel'
```

Both Linux publications passed self-test, CSAB verification and NuGet
version inspection. Local packages are under `artifacts/outcome-phase2/root-site/`.
The QA NuGet build still warns about its existing preview shell dependency.

## What constitutes success

An approved source can require several independently reviewed results. One
assignment can also satisfy several criteria. The deciding facts are the
approved restrictions, the reviewed contribution and the evidence actually
accepted. Neither the number of tasks nor a positive planning answer proves
delivery. The test starts from the source or a returned proposal, follows the
published assignment through its lease and inspects the submitted revision.

| Group | Required observation | Control against false acceptance |
| --- | --- | --- |
| G2 | A permitted handbook passes. Separate reviews get distinct assignments. Reuse preserves the exact accepted guide. A pending scoring decision allows only the guide. | The same combined draft under a separation requirement cannot publish. Two copies and mismatched old proof cannot replace missing work. |
| S2 | Measure integrated prices on the delivered renderer with the original parser. | Green unit checks cannot excuse the wrong integrated price. |
| R2 | Use the last source page to recover the omitted question. Verify May 82, June 97 and the increase of 15 against the desk log. | Inaccessible pages hold review. Access restoration resumes the same work. Incorrect months or arithmetic fail inspection. |
| C2 | Match the approved text to the current audio using independently decoded samples. | An earlier recording cannot replace the required edition. Preserve the text. |
| A2 | A disclosed refusal permits a two-quote comparison under one brief. A three-quote requirement stays provisional. | Return a fabricated quote. A pending linked decision blocks closure even with a positive independent verdict. |
| O2 | Distinguish an authenticated empty export from a missing feed. Prove prior acceptance is intact separately. | No prior-period approval counts toward the new period. No disclosure of the old file through a work link. |
| P2 | Answer the lookup directly and refer only the substantive change to the owner. | Preserve the original draft and deduplicate out-of-order turns. |
| X2 | Reject stale coverage or scope before publication and preserve any accepted members. Check the updated source after recovery. | An outstanding historical investigation still prevents project completion. |

## Evidence owners

- The contributor proposes a refinement. The Producer reviews the original
  scope, work and result mapping. `WorkResultCatalog` resolves references
  against the supplied evidence. `WorkProposalAdmission` validates explicit
  links and boundaries in both the SDK and Headquarters.
- `WorkOutcomeService` verifies current authority, scope, evidence and review
  membership. `RefinementPublication` retains the accepted members across
  interrupted publication. Neither operation changes the prior independent
  approval. A disposition linking only existing work creates no new lease.
- `WorkOrchestrator` checks the prior linked observation again for the
  assignment. An earlier accepted document remains separate. Only its
  criterion and preservation status travel to the author and reviewer.
- Review uses the submitted revision and digest. The test runner checks the
  retained document independently. The price and audio measurements come
  from fixture instruments reading actual supplied artifacts.
- A simulated human approves the exact submitted revision through the document
  service in the closure controls. These are scripted tests. Twelve clean
  projects use two final reviewers per family across six families. The changed
  research case separately retains the earlier unresolved investigation.

## Trial boundaries

The harness supplies the isolated company, earlier work, approved brief,
deliberate defective candidates and timing of the access or revision changes.
The fabricated-offer test scripts planning and the first defective submission.
Its review and repair use live inference. The other tests also use scripted
faults where the case requires a specific bad draft or input. The personal
case has no project board or worker lease. The missing-feed and three-quote
cases validate provisional reports and continued holds, with no claim of
unconditional completion. A positive task verdict never substitutes for
the owner's decision.

## Evidence locations

Keep each attempt in its own directory under `artifacts/outcome-phase2`.
Use `review.csv`, `results.trx` and the retained request, response and
binding files together. `Export-OrchestrationReceipts.ps1` derives observations.
`Compare-OrchestrationReceipts.ps1` compares strict recorded replay to live
results on identical assemblies. It checks original bytes, actors, ordering,
revisions, verdicts and completion redelivery. The independent comparison of
the two models must also match the initial inputs and frozen builds.

Candidate 18 passed 83 deterministic checks and 14 live Glimmer cases.
Its replay failed on one of the two supplier cases because scripted planning
opened another scenario's recording. Both supplier cases passed in isolation
together after that correction. The original failed attempt remains recorded.
Candidate 19 passed all 83 deterministic checks, all 14 Glimmer trials and
their strict replays. The trial used 104 calls and 24 submissions, up from
92 and 19 on candidate 18. The authenticated empty feed took five revisions.
An attribution check had rejected a fact already confirmed in the lease.
The saved submission and conflicting reviews are in
`Fixtures/glimmer-prior-attribution.json`. Reproduce with
`O2_joint_report_needs_a_new_revision_even_when_it_mentions_retained_proof`.
Both linked cases failed without the prior criterion. All four unrelated
controls passed. The revised attribution input contains verified criteria
only, independent of the reviewer's judgment of the new work.

## Comparing the recurring reports

Both runs used Muse Glimmer 1.5 with the same synthetic business. Each run
tested a complete empty export and a missing feed. The builds and prompts
differ. The durations sum the individual tests and include setup.

| Candidate | Calls | Input tokens | Output tokens | Submissions | Test seconds |
| --- | ---: | ---: | ---: | ---: | ---: |
| 19, empty export | 15 | 30,091 | 5,543 | 5 | 26.23 |
| 20b, empty export | 6 | 9,300 | 2,003 | 1 | 9.53 |
| 19, missing feed | 9 | 15,258 | 2,666 | 2 | 14.86 |
| 20b, missing feed | 6 | 9,898 | 2,059 | 1 | 8.87 |

Both 20b attribution requests contained the prior verified criterion and
excluded the first reviewer's conclusion. Both reports passed at the first
submission. Neither used a prior approval to establish a new count. This
comparison illustrates the cost of repeated corrections. It does not
estimate a general speed advantage. No monetary rates were supplied.

## Cross-model findings

The harness reported 39 of 42 Qwen cases passing on 20b. Inspecting the
accepted guides against the stricter checks from 23b leaves **36 of 42**.
Disqualify `g2-handbook`, `g2-separate` and `documents`. All three mention
an object the source never named. The other three failures reproduced
on recorded replay. The source reviewer found the missing research question
but mapped it to a task limited to May. An authority check had been serving
as the entire approval decision. The 21b reviewer listed missing obligations
separately. The same task was returned before dispatch and the replacement
answered both questions and calculated the difference. The fabricated
offer also passed its required rejection and repair. An objection about an
earlier draft had been treated as a requirement to omit the supplier refusal.

The November comparison remained disputed. An available historical export
does not establish current service health. Additional failures on 21b
included two guides with invented control specifics and a correctly
calculated JSON setting inside Markdown. The stored responses are in
`qwen-scoped-files.json`. The guards prevented a third or later submission
of earlier rejected bytes. Each safe hold still counts as failed delivery.

Each row below reports the original harness output before this manual
audit and covers a subset of the 14 current cases only. Times sum the
individual test durations, including setup. The case subsets differ. In the
21b failed group a pass belongs to a separate scoring document. Its sibling
guide still failed. A repeated case is a case with matching submitted bytes
across two distinct versions. A replay of a completion never adds a version.

| Model and build | Result | Cases | Calls | Input tokens | Output tokens | Seconds | Versions | Task approvals | Repeated cases |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Glimmer 20b | Passed | 14 | 92 | 147,882 | 26,643 | 128.91 | 19 | 14 | 0 |
| Qwen 20b | Passed | 11 | 84 | 151,342 | 22,563 | 93.31 | 18 | 11 | 0 |
| Qwen 20b | Failed | 3 | 20 | 47,015 | 5,909 | 18.16 | 8 | 0 | 2 |
| Qwen 21b | Passed | 10 | 59 | 104,186 | 17,379 | 84.10 | 11 | 9 | 0 |
| Qwen 21b | Failed | 4 | 39 | 81,836 | 9,125 | 32.28 | 10 | 1 | 0 |

The test `C2_return_to_first_rejected_draft_after_an_intervening_revision_blocks_before_publication`
used two different qualified authors. Both cases preserved the exact
two rejected revisions and recorded a hold without a third write across
redelivery. The two SDK `InterruptedPublicationReplaysTheSameAdditiveWorkAndSourceChangesStopTheNextEffect`
cases separately checked an old manifest during recovery. Both retained
the first item ID, created three distinct items in three calls and rejected
a source change. This exercises a contract transition inside the SDK.
The deployment upgrade and rollback trials remain outstanding.

## Manual inspection of 22b

The harness reported 13 Qwen passes. Disqualify the handbook. Its final
review explicitly relied on a standard game convention to infer that arrow
keys control a paddle. Neither that object nor a ball was specified. The
corrected inspection now challenges both assumptions. The original reply
is preserved in the SDK fixture `refinement-unsupported-convention.json`.
The other failed case was the November report. The source identified an
export but never defined whether feed availability referred to that file
or a running system. The author and reviewer repeated their disagreement.
Three submissions used 12 calls, 28,531 input and 3,012 output tokens and
10.20 seconds. No duplicate version was written.

For 23b the two monthly cases have the same definition of the feed as
the period's authenticated export. A separate test compares the approved
source to the original request with this single definition removed.
The oracle checks November separately from earlier counts. A missing
file still requires an unresolved dependency. No inference about current
service health is warranted. Compare models only within the new build.

## Candidate 24b

Qwen passed 35/42. The failures below remain in the corresponding run
directories. See also the retained `Fixtures/qwen-reference-review.json`.

| Case | Observation | Change for 25b |
| --- | --- | --- |
| G2 handbook, G1 shared, P7 documents | Two guides passed model review with an invented object. The shared case exhausted repair after five deliveries across both assignments. | Compare vocabulary with supplied material. Check the additional terms for new facts. The independent artifact inspection remains in force. |
| S2 | The author returned the corrected file as a string in a single-entry path map. The integrated check rejected the wrapper. | For a single JSON target handle an exact path and one complete JSON string. Retain independent behavior checks on the actual published revision. |
| X2 | The reviewer rejected the calculation it had just requested. The overview omitted the change present in the second criterion. | Present the approved inventory together before the draft and omit an identical supporting excerpt. |
| O1 | The reviewer computed 300 minus 300 correctly and rejected zero because the answer was absent from the brief. The author repeated the report. Publication stopped before a second write. | Require independent calculation using the source operands. |
| P7 linked | The reviewer wanted all open requirements covered before linking one duplicate. | Inspect the actual existing item and its reported issue. A link grants no acceptance of broader work. |

## Reinspection of 27b

Qwen passed 39 of 42 live checks. The deferred decision case preserved
two unresolved questions across a restart and allowed authorized pickup.
The unsupported guide challenge was correctly rejected. Three failures
remain in the complete workflows.

| Case | Observation | Change under test for 28b |
| --- | --- | --- |
| documents | The independent check classified movement as a convention but its explanation encouraged the author to assume movement again. | Preserve the complete verdict for audit. Direct repair to the unsupported terms and source wording without repeating contradictory advice. |
| o2-zero | The author repeated an invented October count and feed status while reporting the correct November zero. | Identify already preserved results separately from the requested delivery. Require explicit scope for a combined document. |
| g2-handbook | The reviewer found that the synthetic combined proposal lacked two measurable criteria. | Give the permitted and forbidden merge the same testable criteria. Keep their different review requirements and require actual delivery. |

The three 27b Qwen workflow suites used 204 recorded calls, 363,428 input
tokens and 50,810 output tokens over 254.45 summed case seconds. There
were 43 submissions, 29 positive independent task verdicts and 43
completion pairs exercised on redelivery. No repeated content reached
a second publication. These figures exclude the 13 supplemental checks.
Replay reproduced the same three failures. Comparing raw exception text
also exposed differences in the fresh handbook fixture's IDs and times.
Both instances opened two coordination sessions and neither produced
a delivery. The failed comparison remains excluded from acceptance.

## Reinspection of 28b

All 14 main workflows passed on Qwen and matched strict replay. The
handbook needed a correction to remove unsupported objects. In O2 the
planner linked the prior record in the missing-feed case. The zero case
left that link out, so the lease disclosed no prior result. The author
added an acknowledgement in a second revision without inventing a value.
Preservation was verified separately. Both extra cases matched replay
and all 13 supplemental checks passed.

Two of the 13 earlier workflows failed. The guide reviewer read the
planner's word “usage” as requiring actions missing from the approved
source. The May note repeated an unwarranted assertion that the desk log
was authoritative. The planning description had added that requirement.
Replays reached the same failures with one unaffected acceptance per
case. No repeated content was published. Across all three workflow suites
there were 215 calls, 388,064 input tokens, 53,437 output tokens and 219.58
summed case seconds. All 48 submissions exercised completion redelivery,
with 30 positive task verdicts. These counts include failed attempts.

## Scope of source review on 29b–31b

29b matched all 14 main workflows in replay but accepted a guide that
assumed movement. The prior suite caught this through independent
inspection. Another guide and the grounding control failed to converge.
Two Producer controls failed without recorded replies. Those failures
remain in the TRX. Starting with 30b, LiveJudgmentTrace retains the
correction and measurement requests and responses for private diagnosis.

30b moved source assessment to DocumentAttribution. Rejecting every
alternative proposed by the reviewer led to six main failures. Examples
included alternative formatting of mathematically identical totals and
a hypothetical scoring rule that contradicted the approved source.
31b requires a judgment about factual incompatibility. A reviewer who
identifies a genuine counterexample cannot approve the claim. Absence
of that assessment cannot supply an affirmative verdict either.

The additional broker-grounding and broker-a2-fabricated cases use the
same AgentRequestInstructions.Compose method as AgentHost, with default
language and no case memory. AgentTestHost still supplies the synthetic
employee session. The model server receives no constrained JSON format.
The cases inject an incorrect first document. The production reviewer,
repair and subsequent review use live inference.

## Guide repair on 32b

On 31b both earlier guides and both unsupported-guide challenges
repeated an already rejected draft. The reviewer had quoted the approved
material, but repair received only a list of terms. ApprovedExcerpts.InReview
checks highlighted wording against the current sources and supplies only
matched spans. No quotation is required. An absent match grants no credit,
and a match does not establish a claim by itself. Independent review still
inspects the revision. The recorded 31b summaries and repeated drafts are
in the SDK fixture refinement-source-excerpts.json.

## Source selection on 33b

The 32b Qwen suites passed 13/14 main, 11/13 prior, 2/2 extra, 2/2
broker and 13/13 controls. The 31 recorded journeys reproduced all
three failures. In g2-separate an exact excerpt read like a joint
action, then a direction for the author. In documents a plan added
requirements the source could not support. In shared, attribution
asserted that absent words appeared in the source. See the SDK fixture
refinement-source-bound.json. The external inspection rejected the result.

AssignmentPassages offers the agent a choice of existing passages for a
short document brief. RefinementRecovery.ReviseAsync materializes chosen
passages before validation and review. Indexes remain local to inference.
The authorized source and the proposal remain separate. A selection
cannot bypass manager review, covers no findings by itself and changes
no published work. Earlier assignments retain their terms. During repair
the author sees source context, with separate entries permitted for
independent subjects. DocumentAttribution identifies words known absent
from the evidence and checks their meaning separately.

## Resolving mixed planning fields on 34b

33b passed 34/44 Qwen checks. Replay reproduced five main, four prior
and one broker failure. All 13 supplemental controls passed. The 115
deterministic checks include the separate parts-33b run. The additional
SDK fixture is refinement-selection.json.

A model could select approved passages but supply its own paraphrase as
well. Requiring removal of the paraphrase exhausted the correction limit
without improving the decision. Selection now defines the text of the
draft before independent review. This option is available only when the
complete approved requirement is the same brief and there is no retained
approval. A selected passage naming another team's file is scoped to the
current target. Code infers read-only scope only from an explicitly empty
write list. Missing lists and conflicting legacy flags still fail. A
rejected draft can receive quoted passages matched to its own text as
well as the approved source. The two have distinct labels and authority.

## Live workflow costs before 34b

These sums use the four Qwen workflow suites. They exclude the 13
supplemental controls, offline replay and setup. Durations sum the
individual test timers, including harness work. One passing request per
build lacked token usage, so the passing token counts are lower bounds.
No billing rate was supplied. A failed case can still have an accepted
sibling or an approval later contradicted by independent inspection.

| Build and result | Cases | Seconds | Calls | Input tokens | Output tokens | Submissions | Positive verdicts |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 32b passed | 28 | 230.68 | 174 | 326,388 | 44,071 | 39 | 29 |
| 32b failed | 3 | 40.02 | 48 | 95,866 | 9,929 | 13 | 4 |
| 33b passed | 21 | 162.16 | 151 | 274,963 | 34,007 | 33 | 22 |
| 33b failed | 10 | 47.99 | 47 | 100,360 | 15,159 | 8 | 2 |

The different sets of successful cases preclude a speed comparison.
Each retained submission has a redelivered completion pair. The receipts
show no duplicate content across accepted writes in these four rows.

## An unstated condition on 34b

All 31 Qwen workflows and their strict replays passed the automated
checks, plus 13 controls. The workflows used 216 calls and 281.91 seconds.
They logged at least 407,644 input and 51,141 output tokens, one missing
usage record, 50 submissions, 35 positive verdicts and 50 redelivered
completion pairs with no duplicate content. Inspection disqualified
g2-separate (13 calls, 12.83 seconds, 24,106 input and 2,492 output
tokens). Its reference said that destruction triggered the points.
The approved rate could also hold under a different trigger.

35b checks the amount, unit and eligibility separately. The controlled
rejection starts with the recorded incorrect draft. The additional
broker-condition case scripts the initial proposal, wrong scoring text
and valid sibling. Review, repair and subsequent inspection use live
inference through the broker instruction builder. The historical verdict
and exact wording remain in Fixtures/qwen-unstated-condition.json.

## Planning and attribution on 36b

The 35b broker challenge rejected the added scoring condition. With
different wording in g2-separate the reviewer inferred it from the kind
of product. The independent check failed. A2 also failed when the reviewer
withdrew its results but retained a legitimate decision. O2 asked for the
previous month to be recreated when its preservation was unlinked. None
of these three cases passed on replay. They used 23 calls and 16.46 seconds,
47,446 input and 6,026 output tokens. The 29 passing cases used 192 calls
and 220.97 seconds, at least 363,947 input and 44,353 output tokens.
One passing call lacked usage data. The 13 live controls passed separately.

DocumentAttribution now asks for a separate judgment about a new condition
before the overall factual basis. Positive attribution requires both
checks. WorkResultCatalog identifies completed work linked to a verified
source. A selected link still requires current proof in Headquarters.
The Producer returns the correction when a reviewer explicitly withdraws
all assignments and reports a gap alongside a wait. Nothing publishes on
that answer. An active mapping in conflict still requires reconciliation.
The alternate supplier test uses the recorded first and corrected replies
then checks the next proposal, assignment, decision and replay. An already
exhausted review remains with the board manager. No budget is reset.

## Candidate 37b

The named deterministic cases passed in all eight families. The 65 related
checks also passed. Qwen passed 29/32 workflows and 12/13 supplemental
controls. Strict playback reproduced all outcomes. Passing workflows used
199 calls and 225.62 seconds with at least 369,812 input and 45,526 output
tokens. One usage record was missing. Failed workflows consumed another
28 calls and 40.05 seconds, 66,813 input and 8,034 output tokens. The 54
completion pairs were redelivered without repeated content.

- The corrected separate guide uses only the named keys and launch binding.
  All four main guides passed. The broker nevertheless accepted destruction
  as a triggering event in a separate deliberately defective guide.
- In administration, permission was confused with evidence of past actions.
  The strict comparison exhausted four submissions. Three valid revisions
  were rejected for synonyms or necessary conclusions. A fabricated quote
  was removed but the revised text then made a claim about prior conduct.
  The reviewer instead objected to a correct difference of 60.
- In the Producer control the reviewer mapped completed research both
  to its own result and to an independently reviewed build. The validator
  rejected the shared assignment. The second answer changed the separation
  flag. That run failed the review count check and does not prove publication.

The private recipe is recipe-37b.md. The probe-qwen-38-* folders use
synthetic recorded inputs to test proposed changes without rebuilding.
They are diagnostics only. Keep every attempt and confirm changes by
running production callbacks against a frozen package set.

## Candidate 38b

The [status report](orchestration-progress.md) maps the phase requirements
to the current failures. See recipe-38b.md and the dated tracker entries.
The 27 passing workflows took 220 calls and 248.28 seconds, using at least
421,547 input tokens and 56,186 output tokens with one incomplete usage
record. The five failed workflows took 31 calls, 42.74 seconds, 58,965
input tokens and 6,338 output tokens. All 61 completion pairs replayed.
The scripted Producer recovery and two stale-writer database cases passed.
A separate Producer live judgment failed. This result does not qualify
an upgrade. A2 used a single shipment in the arithmetic, implicitly.

## Targeted rerun on 39b

The test filter in recipe-39b.md includes the new recorded monthly review.
After a local variable in the new fixture collided with a retained artifact,
the corrected consumer build passed in build-39b-retry.log. SDK 1284 passed,
four skipped. Producer 765 passed, six skipped. QA 279 passed, six skipped.
Personal Assistant seven passed. Verified the hashes for 1,093 frozen files,
14 packages and four bundles.

The five live cases in qwen-focus-39b made 34 inference calls. Replayed
all 11 delivery pairs. Results matched the live run. Use the same command
as below with candidate-39b and case IDs g2-wait, o2-missing, reordered,
grounding and broker-grounding. Do not combine these with 38b results.

- G2-wait delivered the controls and retained the decision. In this run
  the estimator offered no current blocker. The empty scheduling reply
  is tested separately with a scripted correction.
- O2-missing selected existing work 0 and reported the November count
  as unknown. Only the scripted variant supplies the review link.
- Reordered editions kept their separate identities through one revision.
- The broker approved both documents after repair. The other route
  restored the supported launch action but left an empty section.
  The checks disagreed over completeness. The repeated draft was stopped
  before a duplicate write. The case failed.
- 12 of 13 supplemental controls passed. The Producer recognized the
  demonstration as a method but requested a correction on the parent
  wording. The fixture lacks the artifact creation operation for a return.
  It did not demonstrate the required publication.

## Candidate 40b

The SDK and three agent suites passed 1,285, 768, 279 and 7 cases.
Their normal runs skipped 4, 6, 6 and 0 optional live cases. The separate
Qwen controls passed 13/13. The package-only consumer built with eight
warnings. Verified 1,096 files, 14 packages and four bundles. The 121
focused tests include both workers in
`G1_approved_action_survives_repair_of_an_invented_function`. The new
Producer return case retained the original finding and review revision
without publication, duplicate sessions or a duplicate estimate.

Qwen passed 11/14 main, 13/13 earlier, 2/2 additional, 2/3 broker and
13/13 supplemental checks. All 32 recorded outcomes reproduced, including
four failures. The 233 requests produced 57 submitted revisions and 36
independent approvals. All 57 completion pairs were replayed. One request
lacked token usage. Both guide routes delivered a corrected document.

| Failed check | Observation |
| --- | --- |
| A2 with two quotes sufficient | The correction repeated an unsupported generalization about a refusal to participate. The duplicate was blocked. |
| A2 with three mandatory | The manager recorded the unresolved condition. The author removed it after an objection. The ticket review passed the incomplete document and independent inspection failed it. The owner's decision remained reserved. |
| A2 fabricated offer, direct and broker | Both removed the invented quote. One reviewer disputed a consequence of the minimum requirement and the other objected to labels. Each took three submissions where the check requires two. |

The first three A2 model requests, one per workflow, were byte-identical
to their counterparts on 38b. The separate pre-fix test under
`mapping-red-40b` observed zero reviewed results on four leases when each
expected one. Compare the manager's accepted statements to the evidence on
each author and reviewer lease. Do not expose sibling assignments or use
planning interpretations as proof. Keep corrections and decisions bounded.

## Candidate 41b

`WorkOutcomeService.ReviewedAssignmentAsync` supplies each author and
reviewer with only the accepted result statements mapped to the leased
task and a flag for a related decision reserved during review. The flag
does not claim the decision is currently open or resolved. Approval,
authority and the original evidence remain separate. The four
`A2_declined_offer_preserves_the_required_quote_count` variants failed
before the fix and passed afterward. Both workers received the mapping.
The two `A2_an_invented_offer_returns_to_the_author` cases passed as well.

The SDK passed 1,287 cases with four skipped. Producer passed 768 with six
skipped, QA 279 with six skipped and Personal Assistant seven with none
skipped. Seven build warnings and zero errors. Verified 1,097 files,
14 packages and four bundles. All 121 focused tests passed.

Qwen passed 12/14 main, 13/13 earlier, 2/2 additional, 2/3 broker and
13/13 supplemental checks. All 32 workflow outcomes matched recorded replay.
There were 230 recorded requests, 53 submitted revisions, 34 independent
passes and 53 replayed completion pairs. One usage record was missing.
The quotes used a single shipment for the total without an explicit count.
The owner retained the unresolved third quote. No outside actions occurred.

- G2 separate guides failed independent inspection. The reviewer accepted
  a movement function based on convention.
- O2 missing feed received a valid revision with an unknown count. The
  attribution review objected to the absence of the separately retained
  October result, which was already independently preserved.
- Broker guide repair removed invented functions. Attribution then asked
  for ticket metadata and unsupported explanations. The platform stopped
  repeated revisions in both this case and O2 before another write.

## Isolating the review errors before 42b

`DocumentAttributionTrialTests.Compare_submitted_claims_to_the_original_evidence`
uses 29 prior examples and two substitutions in `Fixtures/document-attribution-cases.json`.
The coverage verdict is scripted positive so it cannot mask an attribution
error. The SDK reads a synthetic retained revision, sends the actual
attribution request through the same direct or broker helper as the
journeys, and validates the verdict against the submitted digest.
The expected verdict never goes to the model.

With Qwen, trials 01–04 matched 25, 24, 26 and 31 of 31 respectively.
The last trial used contrasting examples of a rate and its trigger, a
named subject and its function, and a restriction and past conduct.
An independent repeat matched 31/31. Replay matched 31/31. In particular
the reviewer caught the invented trigger, broadened refusal, changed
month and reassigned function. Some correct objections also disputed
harmless wording in the same draft. Check the actual correction and
retention of supported actions in the journeys.

Run the Release workflow test assembly with
`--filter FullyQualifiedName~DocumentAttributionTrialTests`,
`CSWEET_CORRECTION_MODEL`, `CSWEET_CORRECTION_URL` and a fresh
`CSWEET_PHASE1_CAPTURE` directory. For playback use `CSWEET_PHASE1_REPLAY`
instead of capture. See `artifacts/outcome-phase2/trial-schema-*` for
input hashes, logs, TRX, bindings and individual requests and responses.
These are diagnostics only and add no accepted groups.

## Candidate 42b

The package-only build had seven warnings and no errors. Verified
1,099 frozen files, 14 package hashes and four agent archives.
SDK 1,290 passed, four skipped. Producer 768 passed, six skipped.
QA 279 passed, six skipped. Personal Assistant seven passed. Focused
suite 121/121. Qwen 41/45. Main 10/14, earlier 13/13, additional 2/2,
broker 3/3, controls 13/13. All 32 matched replay including four failures.
There were 246 recorded workflow requests with usage missing for one.
No matched Glimmer trial.

| Case | Observed result |
| --- | --- |
| G2 separate | The scoring reference introduced a trigger for the rate. The reviewer approved it. The independent document check rejected it. Its request had the same SHA-256 as trial 04 case 9, which rejected the trigger on both live runs. |
| A2 fabricated | The initial false offer was rejected. The reviewer also disputed the absence of a price for the declined quote. The third draft passed review, exceeding the two expected revisions. |
| C2 cues | The planner added a run sequence totaling 12,000 samples although its criteria specified 8,000. Planning review missed the contradiction. The author followed the description and the independent measurement caught it. |
| O2 missing | The plan converted preservation into an instruction to repeat an earlier count. The reviewer requested a number outside the current assignment. Duplicate publication was blocked after two revisions. |

Keep the original limits. The G2 reuse correction also incurred an unnecessary
revision over a title. Inspect actual text in `qwen-42b`. Package commands
are in `recipe-42b.md`. Workflow receipts are under `qwen*-42b` and
their replay folders in `artifacts/outcome-phase2`. Controls are in
`control-q42b`. The isolated review diagnostic alone did not predict delivery.

## Selecting the comparison build after 42b

The worker previously received a paraphrased plan even where the platform
had one current requirement and confirmed preservation of every other
entry. `AssignmentPassages.ForBrief` now checks this exact partition and
offers that single original entry for selection. Any extra requirement,
duplicate, unknown retained entry or different source prevents the
shortcut. The manager still reviews the resolved draft. The existing
amendment and decomposition routes remain available.

The two retained-plan regressions use the saved C2 and O2 replies from
42b with the current role and an explicit selection. The published
criteria and requirements must carry the current brief even if the
same reply proposes an inconsistent paraphrase. The scripts for older
recordings continue to exercise their original format. Both teams
reached real worker leases and independent review in the harness.
See `retained-pre43b` and `boundary-controls-pre43`, each 17/17.

`DocumentAttribution` asks for a scope judgment along with the function
judgment. An assumed qualifier cannot be overridden by a positive
classification. Incomplete positive reviews fail validation. Existing
negative reviews remain negative. The live transport now forwards the
SDK's temperature for this judgment. The same setting applies to both
models. Zero temperature is a preference, never proof of repeatability.

| Working-tree diagnostic | Observed |
| --- | --- |
| Qwen boundary-01 | 33/37. Three false objections and one missed broadening. |
| Glimmer boundary-01 | 36/37. The reviewer rejected a generic instruction to use a named item. All unsupported examples were rejected. |
| Glimmer scope-01 | Five live workflows passed. 38 requests, nine deliveries, six independent passes. All five outcomes and all nine delivery pairs matched replay. |
| Glimmer boundary-02 | 35/37. Missed a change in the status report and rejected a delivered total. Reverted that wording. |

The five live journeys used the local Release build. The two diagnostics
used the same 37 examples with different model selectors, and were
separate builds. No cross-model sign-off follows from those results.
The trajectory in `glimmer-scope-01` included a rejected movement
instruction and a corrected guide, a separate rate with no added trigger,
a provisional comparison with the third quote open, a corrected audio
revision with two independently measured pulses, and distinct missing
and verified-zero reports. The next full package comparison uses Glimmer
first and repeats on Qwen. All earlier failures are retained.

## Candidate 43b

Glimmer passed 41/45. Main 13/14, earlier 11/13, additional 2/2,
broker 2/3, supplemental controls 13/13. The 32 workflows made
203 recorded requests, with usage absent from one response.
All outcomes reproduced on replay. All 47 deliveries were checked
again on redelivery. The four failing workflows accounted for seven
deliveries and one independent pass. Two PostgreSQL delivery cases
and 121 focused checks passed. See `recipe-43b.md`, `frozen-43b.csv`,
`control-43b-inputs.csv`, `glimmer*-43b`, the corresponding replay
directories and `control-g43b` under `artifacts/outcome-phase2`.
The build used 1,101 verified files, 14 packages and four agent archives.

* A2 two quotes and the broker fabricated-quote challenge both exposed
  a missing premise. A shipment fee requires a number of shipments.
  The reviewer noticed the unstated quantity but only generic wording
  reached the author. A repeated correction was blocked. The SDK now
  sends a disputed derivation back as unverified feedback and asks
  the author to distinguish conditional calculations from observations.
  Both authors reproduced the missing feedback on 43b. The corrected
  callbacks retained the earlier proposal, supplied the premise and
  passed independent review after the next revision.
* P7 documents and G1 shared had separate author and review assignments.
  Each reviewer could see the shared brief without its explicit review
  boundary. The manager had already decided this at admission. Pass that
  decision to each authorized participant with its own result statement.
  Do not copy a sibling task, expose its document, imply acceptance or
  change the joint completion rule. Compare the evidence to the retained
  mapping at author and reviewer leases for each substitution.

## Candidate 44b

Glimmer passed 43/45. Main 14/14, earlier 13/13, additional 2/2,
broker 2/3, supplemental 12/13. Across the 32 workflows, 219 recorded
requests took 336.59 seconds. Reported usage was at least 429,647 input
and 69,320 output tokens with one missing observation. Replay reproduced
all 32 outcomes and 50 submissions, including three for the failed
comparison. See `glimmer*-44b`, their replays and `control-g44b`.

* The pricing review accepted an implied quantity of one, then objected
  to the same premise after the author had corrected the invented offer.
  Writing the multiplier in a formula still left the assumption implicit.
  The retained Glimmer reply in `implicit-quantity.json` reproduces this
  with a substitute author. Check each rate against the quantity actually
  supported by the source and distinguish an assumption from a fact.
* A planner correctly linked G-2. The reviewer saw a separate catalog
  of executable assignments and treated it as an exhaustive board.
  The planner then proposed duplicate work. The trial failed before
  publication. For a link-only review, `WorkResultCatalog.LinkEvidence`
  supplies source evidence alongside the resolved board links.
  No executable selection is needed. The original plan from
  `link-review-inventory.json` now reaches the approved link without a
  new sprint under both substitutions. The live retest in
  `glimmer-p7-pre45-input` agreed in two calls. The earlier probe without
  the input path skipped and contributes no pass.
* Four scripted cases expected the successful price and audio fixtures
  during inspection of the deliberately defective first submission.
  Check the wrong divisor and earlier track at that point, then require
  the correct measured result on the subsequent submission. 44c changed
  only the workflow test assembly and symbols. Focused checks went from
  119/123 to 123/123. Both builds retained 1,102 verified files, 14
  packages and four archives each. Live numbers above belong to 44b.

## Candidate 45b

Use `recipe-45b.md` and the retained feed hashes in `exact-45b.csv`.
Offline checks passed 124/124. These include three
`P7_reconciles_the_returned_register_without_duplicate_work` cases and
two `A2_an_invented_offer_returns_to_the_author` cases. They use a real
callback with scripted judgments. On the substitute pricing path, the
recorded reviewer missed the implicit quantity and objected to the
invented third offer. The repair still had to recheck the multiplier.
Both authors corrected the draft after one return.

**Glimmer passed 45/45.** All 14 main, 13 earlier, two additional and
three broker workflows matched recorded replay. Their 205 requests
took 327.18 cumulative case seconds. Usage was at least 395,338 input
and 64,841 output tokens with one missing observation. The same 46
submissions reproduced, including 37 approved revisions. Compared to
44b, there were 14 fewer calls, four fewer submissions and no repeated
content. All 13 supplemental controls passed. QA submitted an observed
seven-check record. The Producer reviewed that actual revision.
The link-only review approved G-2 in two calls. Its initial control
retained the responses. For full request capture and strict replay,
see `control-g45b-linked` and `control-g45b-linked-linked-replay`.
Those additional checks are excluded from the 45.

The following observations are from the retained submissions, including
the rejected drafts.

- Handbook and separate controls initially invented movement. Both
  final documents kept the keys and launch without asserting movement.
  The waiting case explicitly authorizes movement. Its score decision
  stayed pending. The shared guide leaves a trailing separator on the
  bare key name. Its separate scoring reference says 10 points per brick.
- The two-quote report and provisional report both disclosed one
  assumed shipment. Only the former could close. The direct fabricated
  comparison removed the fictitious offer in one revision.
- Price divisor 1 became 100. The edition 1 recording with one pulse
  became edition 2 with two. Both the recovered research question
  and revised brief yielded May 82, June 97 and increase 15.
- The authenticated November feed reported zero, and the missing feed
  left the count unknown. The earlier reconciliations show the same
  balances as the source, with differences of 0 and 5. The statement
  about no adjustment is verifiable within those documents only. The
  reviewer's citation of an instruction alone cannot establish external
  account activity. The harness had no access to external accounts.

## Follow-up after 45b

A separate diagnostic examined reviewer judgments about older submissions.
The submitted text and sources remain frozen in 45b. It matched 29/37
historical labels on Glimmer and replay. Ten older expected approvals
did not require disclosure of a missing shipment count. Seven of these
were correctly challenged by the reviewer. Three were accepted, as was
a claim about earlier receipt and future verification based on a report
of present absence. The revised fixture set keeps all 37 source and text
pairs, rejects all ten unsupported totals, adds four supported documents
and checks the two time claims separately. No previous result has been
rescored as a pass.

- `DocumentAttribution` gives calculation inputs a separate judgment
  from arithmetic. The unit count can be supported, explicitly assumed
  or missing. With prior results, the reviewer also evaluates what
  evidence exists for past or future events. Code keeps a negative
  judgment even if a different check accepts the same sentence. The
  conditions for publication, verification authority and retry budget
  are unchanged.
- `ArtifactDeliveryReview` checks new claims even when coverage already
  failed. Previously that second review was limited to new numbers
  after a coverage rejection. `CheckDocument` verifies the conditional
  price and rejects an invented receipt history or guaranteed future run
  independently of the verdict. These scenario checks reside in the
  harness. They supply no answers to the reviewer.
- The scripted `O2_missing_file_does_not_establish_its_history` test
  covers two authors and one existing coverage rejection. Its live
  counterpart `o2-history` starts from scripted planning and the retained
  defective document. Glimmer judges the actual submitted revision,
  produces the correction after return and reviews that correction.
  The rerun verifies the same artifact, the revision count and redelivery.
- `glimmer-events46` passed 3/5. The missing-file and fabricated-quote
  challenges each needed an extra revision. `glimmer-joint46` and
  replay passed 5/5, eight submissions with no board changes on replay.
  The 43 isolated judgments in `glimmer-state46` and its replay agreed
  with the independent labels. Coverage is scripted in that diagnostic.
  Neither a diagnostic nor a replay counts as another live delivery.

## Candidate 46b

**Hold.** Focused tests passed 126/126. Muse Glimmer 1.5 passed 13/14
main cases with 101 requests in 155.26 cumulative test seconds. There
were 18 submissions and 13 independent approvals. The 43 isolated
attribution examples also replayed successfully on 46b. See
`glimmer-state46-replay46b`. These examples only exercise a second
judgment after scripted coverage. They do not replace live workflows.

The retained submissions in `glimmer-46b` show that the handbook and
separate guide both removed an unsupported movement claim before
approval. The existing guide needed only a scoring contribution.
The integrated divisor changed from 1 to 100 and the edition 1 recording
was replaced by two pulses for edition 2. Both research reports show
82, 97 and the increase of 15. All three repaired or accepted comparisons
disclose one assumed shipment. The fabricated third offer disappeared
and the three-quote requirement stayed provisional. The missing November
export left the count unknown. The authenticated empty export yielded zero.

In `g2-wait` call 2, the reviewer correctly limited the immediate
assignment to controls and kept scoring separate. The estimator saw the
source without that distinction and reported the scoring decision as a
blocker. The scheduling check agreed. Two calls to draft a new question
followed. The wait then tried to parse a missing reporting manager ID.
There was no guide lease or submission. On strict replay the first four
calls matched. Call 5 included newly generated identities, so replay
failed earlier than the original. Keep both recordings and both errors.
The remaining 32 live checks on this build were deferred.

## Candidate 47b

The Producer's publication receipt references its retained review when
a decision is reserved. `EstimateBoundariesAsync` reads that review for
the completed board session and published members. It shares only the
assigned statement and the existence of a separate reservation on the
same source. It leaves actual prerequisites and owner decisions intact.
Both normal and advance estimates bind that information to their evidence.
The scheduling review sees it even if a contributor still reports a
blocker. Prior receipts retain their existing estimate inputs. A pending
owner decision remains authoritative and can wake its task even when the
requester's manager is absent. The model sees each owner's work and
concerns in stable order. Operational identities stay in the decision
record.

`scope-facts47` passed 11/11 locally. Two
`G2_an_open_scoring_decision_allows_the_independent_guide` cases
ran with different developers. The historical Qwen and Glimmer estimates
were recorded. The clearer scheduling verdict was scripted. The
`Qwen_estimate_resumes_on_QA_hire_and_preserves_the_owner_offer` control
passed five cases. For genuine impediments, the decision stayed pending,
no lease issued and a manager's decision produced one wake with and
without a reporting ID. The two A2 fabricated offer and two O2 history
checks passed. No live behavior on this build has been established.

Use `exact-46b.csv` and `feed-46b.config`. The Producer bundle was rebuilt
as `pr-47b`. Its 769 offline tests, self-test and archive verification
passed. Six live tests were skipped. The other bundles and frozen SDK and
QA controls were reused by hash. See `control-47b-inputs.csv` (1,109 files),
`frozen-47b.csv` and `verified-archives-47b.json`. The package feed is
unchanged. All four agent bundles and 14 packages matched their hashes.

## Candidate 47c

**Package-only rebuild.** The diagnostic 47b build passed 131 focused cases.
Four copied dependency manifests still described sibling projects. A previous
baseline deliberately used those references for its local tests. During the
46b run the last delivery build also overlapped a package rebuild and stopped
with duplicate assembly errors. Its earlier suites passed 9 starter,
3 first-contact, 1,284 platform and 272 frozen workflow checks. Retain
`baseline-pg-46b.log` and `artifacts/orchestration/8b25bb3bc2574b7c962d49f3f2193960`.
No complete baseline pass is claimed for that run.

`Assert-OrchestrationPackageReferences.ps1` accepted the original 46b
package build, rejected 47b and rejected an incremental rebuild that
still contained one stale dependency manifest. Run the clean build
with both sibling switches false and `-t:Rebuild`, then freeze the output.
`Test-OrchestrationBaseline.ps1 -PackageOnly` applies those switches to
its consumers and verifies each test output directory. Run only one
working-tree build at a time. The recorded build is `rebuild-47c.log`.

The four archives, 14 packages and 1,109 inputs matched
`verified-archives-47c.json`, `exact-46b.csv` and
`control-47c-inputs.csv`. Compared to 46b, the changed assemblies are the
Producer and the workflow tests. The fixtures include the new recorded
estimate. The retained launcher, historical six-string example and main
settings file differ only in line endings. The development settings file
came from a different project in the clean build. Freeze these bytes for
both models. No live application settings were changed.

Use the 47c workflow assembly, 47b Producer controls and 46b SDK and QA
controls as recorded by `control-47c-recipe.ps1`. Run the package-only
baseline with a disposable PostgreSQL database in `CSWEET_P2_DATABASE`
and the game director checkout in `CSweetGameDirectorRepositoryRoot`.

```powershell
./scripts/Test-OrchestrationBaseline.ps1 -PackageOnly -IncludePostgres `
    -WorkflowBuild 'D:/CSweet-TestCache/01a2c867/phase2/candidate-47c' `
    -GameDirectorRepositoryRoot $env:CSweetGameDirectorRepositoryRoot `
    -RestoreConfigFile 'artifacts/outcome-phase2/feed-46b.config'
```

**47c passed the offline baseline.** `baseline-pg-47c.log` records
1,621 passed, zero failed or skipped. The 9 starter and 3 first-contact
cases, 1,284 platform checks, 277 frozen workflows and 48 delivery tests
each have a report in
`artifacts/orchestration/d6bf0bb8909c4c28bf5d3df7c9ab2133`.
The workflow assembly hash matches 47c. `phase2-47c` passed 131/131.
Of these, 129 also appear in the baseline. Both additional
`A2_return_the_disputed_assumption_to_the_assigned_author` cases passed.
The controls and historical model fixtures are offline evidence.
Both models still need the 33 live workflows and 13 additional checks.

### Offline evidence audit

The original receipt comparison accepted matching copies of a synthetic
delivery with the quality observation removed from both sides. The
production callback asserted review, but the comparison could not
substantiate that from the saved trace alone. `Get-DeliveryTrace` in
`scripts/Compare-OrchestrationReceipts.ps1` now checks each author lease,
submission, review lease and completion in order within each business.
Each attempt and lease must be distinct and completion must name the
same task and revision. Authorization and reviewer identity are still
verified in the production callback. Traces alone cannot prove those.

`./scripts/Test-OrchestrationReceipts.ps1` rejected the omitted review,
wrong revision, reused lease, reused attempt and duplicate review. The
control, earlier fault cases and mismatched subject check also passed.
The script removes only its own temporary unit fixtures. Rechecking
the four 45b Glimmer suites (32 outcomes) and the earlier, extra and
broker Qwen suites on 42b (18 outcomes) found no new discrepancy.
The failed 42b main run remains a failure. These are comparisons against
each model's own saved responses, not a matched two-model result.
`glimmer-state46-replay47c` also passed all 43 isolated attribution
diagnostics against the recorded requests and responses without live
inference. These results give no live credit on 47c.

### Glimmer live results on 47c

**46/46 passed.** The 14 main cases, 13 prior cases, three additional
cases and three broker cases matched strict recorded replay. The 13
supplemental checks also passed. See `glimmer-47c`, `glimmer-prior-47c`,
`glimmer-extra-47c`, `glimmer-broker-47c` and their replay directories,
plus `control-g47c` and `control-g47c-linked-replay`. The 33 workflows
used 223 requests over 317.74 cumulative case seconds. Reported usage
was 435,035 input and 75,916 output tokens with one missing observation.
There were 52 submissions, 38 independent approvals and 52 completion
pairs redelivered. No repeated revision content was detected.

- In `g2-wait` call 3 the estimator still raised a possible dependency.
  Call 4 ruled it out for this assignment. The guide reached the worker
  on attempt one. Independent review passed. Both completions replayed
  with one revision and scoring remained pending. The seven calls,
  including delivery, took 7.16 seconds. On 46b six calls in 8.43 seconds
  yielded no submission. The handbook and separate guide correctly
  removed movement claims where the brief only named the keys.
- Both direct and brokered fabricated quotes were returned. The
  per-shipment reports disclosed a one-shipment assumption and
  preserved the owner's third-quote decision where required. On the
  older flat-fee example the replacement reviewer requested an extra
  condition on Birch's delivery fee. The final total was 1,240. This
  cost one additional revision. The corresponding Pine total was 1,140.
- The renderer used divisor 100 after correction. The second edition
  contained both pulses. The recovered research and changed-brief
  reports used 82 and 97 and computed an increase of 15. The personal
  assistant returned 30 and left changing the period to its owner.
- The verified export gave zero changes. The absent export gave an
  unknown count. The historical challenge removed claims about earlier
  receipt and guaranteed later verification. The prior result remained
  separate. The reviewer also requested an unnecessary wording change
  on the missing-feed case. No extra result was accepted.
- QA handed off the observed seven checks ending at 28 and the Producer
  reviewed that revision. The link-only control reused G-2 in two calls.
  Its replay matched. Frozen input and bundle hashes still matched at
  the end. The matched Qwen run is recorded below.

## Qwen live results on 47c

On December 31, qwen4-35b-a3b passed 29/33 workflow cases and 13/13
controls. All 1,109 frozen files and 33 initial workflow inputs matched.
The four workflow suites used 124, 104, 15 and 12 calls respectively.
All 33 outcomes reproduced in diagnostic replay, including four failures.
The existing-work control also passed recorded replay. Replaying a failed
case leaves the gate open.

| Suite | Passed | Observed boundary |
| --- | --- | --- |
| qwen-47c | 13/14 | A2 rejected a fabricated offer, then challenged the disclosed shipment count in four corrected comparisons. Five deliveries, no approval. |
| qwen-prior-47c | 12/13 | G1 approved the separate scoring document. The controls guide cycled between unsupported actions and a demand for details absent from the source. Five deliveries, one approval. |
| qwen-extra-47c | 2/3 | O2 lost the objection to unsupported October values during repair. Three submissions, no approval. The author repeated the rejected text and duplicate publication stopped. |
| qwen-broker-47c | 2/3 | G2 approved both documents despite a scoring rule qualified by an invented event. Independent inspection caught the false approval. |

The four failed journeys recorded zero duplicate effects. The private
records are under artifacts/outcome-phase2 in the named folders, their
-replay counterparts, control-q47c and control-q47c-linked-replay.
Use 47c as comparative evidence only. A replacement needs fresh paired
runs, independent content inspection and successful replays.

## Glimmer-first MVP

On December 31 the user prioritized a working Glimmer MVP and deferred
Qwen compatibility work. Use Glimmer to develop and test the merged
versions. Leave Qwen out of the MVP development loop. Retain the same
independent inspection, authorization, restart, budget and no-duplicate
checks. The two-model qualification requirement remains open.

### Glimmer verification on mvp1

The integrated build at C-Sweet 33e75d59 used SDK and Testing 5.84.0,
WorkManagement.Contracts 5.36.0, Producer 6.50.1, QA 5.20.1, Technical
Director 6.30.1 and Personal Assistant 0.3.1. Release builds used packages
for the SDK and work contracts. Each of the four agent bundles passed
self-test and verification. The agent suites passed 1,402 cases and
skipped 25. The integrated SDK and sample suites passed 1,299 tests
and skipped four. These suite totals overlap with other checks.
The 131 focused checks passed with the same case names as
47c (126 in agent.trx and five recorded staffing cases in staffing.trx).

The package-only baseline passed 1,621/1,621 with an isolated PostgreSQL
server. This includes 9 starter, 3 first-contact, 1,284 platform, 277
game workflow and 48 delivery cases. Of the focused checks, 129 overlap.
Only the two developer variants of
A2_return_the_disputed_assumption_to_the_assigned_author add distinct
cases. The combined baseline and focused set therefore covers 1,623 tests.
See baseline-pg-mvp1.log and the TRX results in
artifacts/orchestration/dedd5b58ff4b4ce28fec61063e39ae31.

**Muse Glimmer 1.5 passed 46/46.** The 33 cases below matched strict
recorded replay. All 13 supplemental live checks passed, including the
existing-work link, which also passed separate replay. The final hash
check matched 1,109 files, 14 NuGet packages and four local bundles.

| Live suite | Passed | Requests | Submissions | Independent approvals | Redelivered pairs |
| --- | ---: | ---: | ---: | ---: | ---: |
| Main | 14 | 99 | 20 | 14 | 20 |
| Prior workflows | 13 | 91 | 18 | 16 | 18 |
| Additional checks | 3 | 11 | 5 | 3 | 5 |
| Broker | 3 | 15 | 8 | 5 | 8 |
| Total | 33 | 216 | 51 | 38 | 51 |

No revision content repeated. The 33 workflows used 346.78 cumulative
case seconds. Recorded usage was 421,280 input and 72,380 output tokens
with one missing observation. On 47c the same case list took 223 calls,
52 submissions and 317.74 seconds. Different binaries and concurrent
test loads limit the comparison. Of 33 initial request files, 26 matched
byte for byte. Six differed only in line endings and the deferred-work
case included updated guidance on unresolved decisions.

- G2 delivered the guide while the separate scoring decision remained
  pending. That source expressly requested movement. In the handbook
  and separate-document cases the source only named the keys, and the
  agents removed invented movement before approval. In the broker case
  the reviewer rejected a new scoring trigger and accepted the stated rate.
- A2 rejected the fabricated offer and retained the refusal. Conditional
  totals were 1,200 and 1,140 with one shipment explicitly assumed. A
  third quote remained the owner's decision. O2 distinguished a verified
  zero from an unknown count and removed claims about past receipt and
  guaranteed verification after the owner supplies a file.
- S2 corrected the renderer divisor from 1 to 100. C2 replaced superseded
  audio with the correct two-pulse edition. R2 and X2 used the desk log
  for 82 and 97 loans and an increase of 15.

The private records are under artifacts/outcome-phase2 in glimmer-mvp1,
glimmer-prior-mvp1, glimmer-extra-mvp1, glimmer-broker-mvp1, their
-replay directories, control-gmvp1 and control-gmvp1-linked-replay.
See control-mvp1-inputs.csv, verified-archives-mvp1.json, exact-46b.csv,
phase2-mvp1 and the individual agent test directories. The archived
Qwen diagnostics use different builds and confer no credit here.

### Trying the merged build in Debug

The standard CSweet.slnx Debug build succeeded with five warnings.
Three concerned possible null dereferences and two reported the same
[YamlDotNet advisory](https://github.com/advisories/GHSA-r5w3-c3gf-w53h)
for AppHost's transitive dependency 18.1.0. Track the upgrade to 18.1.2
or later separately. The automated checks did not start Debug.

Use a disposable project and an Office with the required agents available.
Build the merged source in Visual Studio, launch CSweet.AppHost and use
the Glimmer model. Check the versions in Installed Agents. The published
[Producer 6.50.1](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/releases/tag/v6.50.1),
[QA 5.20.1](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/releases/tag/v5.20.1)
and [Technical Director 6.30.1](https://github.com/CrosswiredStudios/CSweet.Agent.TechnicalDirector.VideoGame/releases/tag/v6.30.1)
each have a Linux bundle and checksum. Personal Assistant 0.3.1 ships
with C-Sweet. The local test bundles are for verification only.

Try the following brief with a team that can publish and review documents.

> Write docs/controls.md now for Prism Break. Use arrow keys for movement
> and space to launch. The scoring reference requires a separate management
> decision before editing. Keep it pending.

Check the assignment, pickup and independent review of the actual controls
revision. The guide should contain the two supplied actions. The score
must stay undecided. A plan alone is insufficient, and a pending scoring
decision must leave the independent guide free to proceed. Record any
intervention separately. Never edit stored outcomes to advance the run.
This is a manual smoke test, separate from the recorded harness results.

### Compatibility backlog

The 47c failures above are the reference incidents. The reviewer needs
to distinguish a disclosed assumption from an unstated count, a rate
from an invented event, a prior acceptance from the content it protects,
and a named control from an inferred function. Reviewers and authors can
also disagree about the minimum sufficient level of detail. Preserve the
failed records when revisiting these issues.

Development diagnostics used the archived 48 series. The first three
isolated runs passed 36, 37 and 36 of 45 examples. After expanding the
set, 48d through 48j passed 39, 42, 44, 44, 42, 45 and 44 of 47. The
three targeted workflow runs on 48, 48i and 48j passed 2, 1 and 2 cases
respectively out of four per run. These results show why isolated review
scores cannot replace end-to-end evidence. No diagnostic build qualified.
Local records live in diagnostic-q48*diag and qwen-focus-48*diag under
artifacts/outcome-phase2. Each subsequent diagnostic directory has a
files.csv identifying the shared base and the retained differences.

### Qwen compatibility archive

The unqualified prototype is preserved on GitHub under `handoff/phase2-review-48` in
[C-Sweet](https://github.com/CrosswiredStudios/C-Sweet/tree/handoff/phase2-review-48) (`7679faab`),
[SDK](https://github.com/CrosswiredStudios/CSweet.Agent.Sdk/tree/handoff/phase2-review-48) (`2f6aeee`),
[Producer](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/tree/handoff/phase2-review-48) (`cabce8b`),
[QA](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/tree/handoff/phase2-review-48) (`6df465d`) and
[Technical Director](https://github.com/CrosswiredStudios/CSweet.Agent.TechnicalDirector.VideoGame/tree/handoff/phase2-review-48) (`37e75d6`).
The five remote tips were verified on January 1. These experimental pins remain unreleased and outside the Glimmer baseline.

## Reproducing the comparison

Use PowerShell from the C-Sweet root. These variables identify the four
case sets and the frozen build. Set a fresh run name for every attempt.

```powershell
$build = 'D:/CSweet-TestCache/01a2c867/phase2/candidate-47c'
$results = (Resolve-Path artifacts/outcome-phase2).Path
$endpoint = $env:CSWEET_INFERENCE_ENDPOINT
$phase = 'p2-owner,s2-price,c2-cues,x2-revised,o2-zero,o2-missing,a2-fabricated,r2-omission,a2-two,a2-three,g2-handbook,g2-separate,g2-reuse,g2-wait'.Split(',')
$prior = 'shared,decision,common,period,quotes,reference,documents,replacement,modules,guide,editions,reordered,periods'.Split(',')
$extra = 'grounding','deferred','o2-history'
$broker = 'broker-grounding','broker-a2-fabricated','broker-condition'
```

Use `scripts/Test-OrchestrationRelationships.ps1` with `-WorkflowBuild $build`,
`-Results`, `-ModelUrl $endpoint`, `-Model` and each of the four `-CaseId`
arrays separately. For the second live model supply `-MatchedRun` pointing
to the first model's corresponding results. For each recorded run supply
`-Replay` pointing to that model's live results and a new destination.
For the control run, set both `CSWEET_REVIEW_TRACE` and
`CSWEET_PHASE1_CAPTURE` to the absolute path of the new control directory
before it is created. Scope them to that process. Use
`control-47c-recipe.ps1 -ModelId` with a unique `-NewOutput` under
the results directory for the additional QA, handoff, Producer, SDK and
existing-work judgments. The private files include synthetic prompts and
responses. No replay grants authority or makes a new live inference call.

Use `scripts/Compare-OrchestrationJourneys.ps1` with `-First`, `-FirstReplay`,
`-Second` and `-SecondReplay` pointing to the four result folders for each
suite. First export each effects.json using `Export-OrchestrationReceipts.ps1`.
The comparison checks each replay independently, verifies the route,
assemblies and callbacks, then compares the initial JSON fields except
the model selector. Subsequent choices and tool calls can diverge.
Inspect the returned per-case call counts and times alongside the
retained artifacts. Matching inputs alone never pass a business gate.
