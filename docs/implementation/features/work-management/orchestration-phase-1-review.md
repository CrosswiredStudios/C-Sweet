# Phase 1 review · Model the work

**G1 delivery recheck open.** Both models and the deterministic baseline passed
the original checks on candidate 27. A subsequent independent review found
that the final Qwen `documents` and `shared` guides associated the arrow keys
with movement when the source only named the keys. Glimmer listed them
without assuming a function. The assignment counts, authorship and leases
still match the required outcomes. Repeat both deliveries under the stronger
inspection before closing the recheck. See the [tracker](orchestration-tracker.md).
The original decision covered the Phase 1 representation, resource and retained-state tests.
Enforcing the approved meaning of a plan and acceptance of an integrated result remain open.
The [tracker](orchestration-tracker.md) retains earlier failures and superseding builds.
All evidence references below are relative to the private `artifacts/outcome-phase1` directory.
The results cover synthetic isolated businesses. No existing company data was edited.

## Candidate 27

Use `scripts/Test-OrchestrationRelationships.ps1` with `-WorkflowBuild <frozen-27>`,
the model and its route from the manifest, and fresh result folders for each run.
Run the default suite, then `-CaseId grounding` and `-CaseId deferred` separately.
Supply the corresponding live directory with `-MatchedRun` for the second model
or `-Replay` for the same model offline. Each comparison pins the route, assembly
digests and cases. The model may change only in a matched live run.

- `qwen-27` passed 13/13 in 112 seconds. The 104 calls used 163,362 input and
  25,653 output tokens. Technical Director made 16 calls, Producer 56, Engineer
  30 and Personal Assistant two. See `review.csv` for the callback and ordered
  actors per case. No billing rate was supplied.
- `effects.json` shows 19 submissions, 16 independent approvals, 19 completion
  pairs redelivered and zero duplicate revisions. G1 shared and documents each
  required one correction, as did R1 common. In shared, the reviewer challenged
  specific directions and a paddle absent from the source. Both documents
  ultimately passed. All 11 board snapshots were unchanged on redelivery.
  P1 and X1 exercise their own retained-state checks. S1 stops at pickup.
- `qwen-challenge-27` passed with five calls, 8,399 input and 595 output tokens.
  A scripted plan, bad guide and sibling triggered live review and repair.
  Three submissions produced two approvals. `qwen-deferred-27` passed with
  one broker request. Both additional cases and all 13 main cases passed offline.
- `control-q27c` passed QA selection (1), Producer checks (6), QA to Producer
  handoff (1), SDK (4) and P7 (1). The report construction was scripted.
  This evidence is separate from the main authors and reviewers. The tracker
  preserves the refused inspection and explains the fixture changes.

For each pair export `effects.json` with `scripts/Export-OrchestrationReceipts.ps1`.
Run `scripts/Compare-OrchestrationReceipts.ps1 -Live <live> -Recorded <replay>`.
All 15 Qwen cases matched. Distinct offline businesses allocate fresh session,
work, lease and attempt IDs. Within each run the callback checks retained IDs
on redelivery. Across runs the comparison checks task binding, actions, artifact
versions, digests, verdicts, counts, actor order and planning revision distributions.
Copies with one altered digest, missing or duplicate case, changed verdict, board,
task, actor, route or redelivery count were all rejected (`negative-receipts-*`).

The initial comparison trusted an exported summary after the underlying result
changed in two isolated negative tests. The revised check re-reads both TRX
reports and verifies the provider files. It rejected both altered copies and
confirmed all 110 original Qwen calls. The brokered deferred decision has no
provider token metrics. No synthetic test result counts toward live completion.

### Matched Glimmer result

`glimmer-27` passed 13/13 in 150 seconds. The 91 live calls used 131,733 input and
24,208 output tokens. Technical Director made 13 calls, Producer 47, Engineer
29 and Personal Assistant two. `glimmer-replay-27` passed 13/13 in 38 seconds.
All 18 submissions and completion pairs matched, with 16 independent approvals,
zero repeated revisions and 11 unchanged board snapshots. In both G1 variants
the reviewer returned unsupported claims about how the arrow keys work.
R1 common passed with one submission. Qwen required a revision on that case.
One comparison per build cannot establish a reliability ranking.

`glimmer-challenge-27` used five calls (7,533 input and 979 output tokens).
The saved unsupported controls were rejected and repaired. Three submissions
produced two approvals. `glimmer-deferred-27` passed with one broker request.
Both replays passed. All 97 Glimmer calls passed the receipt verification.
`control-g27c` passed the same 13 supplemental cases as Qwen, including
the QA command and review of its actual record. Report assembly was scripted.

The matched check validated 498 file digests, all 15 initial inputs and the
separate QA input after model substitution. The five supplemental reports
had the same test identities. These auxiliary suites do not carry a claim
of exact replay of every supplemental prompt. No live P9 release trial or
portfolio delivery is credited here.

### Candidate 27 deterministic checks

The baseline in `artifacts/orchestration/74176711c3ab478f8ef7acf8e8b7e638`
passed 1,501/1,501 with zero skipped, including 163 game cases and 48 delivery
cases. The game report includes eleven Prism Break regressions across startup
recovery, baseline selection, independent hiring, retained waits and specialist
pickup. These do not measure live playability or portfolio acceptance.

All rows below passed. The public callbacks use controlled replies for these tests.
The alternate implementation in the work journeys is the software developer in
place of the game engineer. P1 substitutes an independent local reference reader.
The separate live run uses the primary implementation. Counts overlap with the
broader baseline.

| Group | Methods in `game-35.trx` | Cases | Other evidence |
| --- | --- | ---: | --- |
| G1 | `G1_one_finding_reaches_two_document_assignments_after_restart` | 2 | `writer-pg18.trx` ran `G1_postgres_delivery_fences_the_former_writer` twice. `postgres-27.trx` denied publication by a non-owner. |
| S1 | `S1_module_contributions_exclude_competing_edits` | 4 | Nine `S1_only_distinct_members_of_one_resolution_can_share_a_finding` cases in `postgres-27.trx` cover concurrent writes, legacy holders and ownership changes. |
| R1, A1 | `Returned_analysis_keeps_the_source_period_and_edit_boundary` | 4 each | Same month, changed month, supplier comparison and replacement. |
| C1, O1 | `C1_O1_distinct_sources_survive_identical_titles_and_redelivery` | 6 and 2 | Seven `O1_duplicate_trigger_preserves_two_identical_monthly_assignments` cases in `postgres-27.trx`. Six more C1 cases cover retained feedback, a second rejection and an unchanged revision. |
| P1 | `P1_authorized_reference_needs_no_business_work` | 2 | Each reader returned only 4187 on both hosts. No business capability was called. |
| X1 | `X1_owner_clarifies_only_the_unresolved_legacy_reference` and `X1_reopen_only_the_ambiguous_reference_after_authorized_clarification` | 2 and 1 | The owner decision is a fixture. The separate live case exercises the response to that decision. |

In `sdk-27.trx`, `ResolutionRelationshipTests` repeats the twelve observations
with three structural choices, six malformed legacy proposals and three resource
comparisons. Five additional cases cover the new split encoding, including both
valid orders. Other controls retain the original reader contract and reject
incomplete membership. The checks do not authorize a particular business plan.

## Candidate 26b

`qwen-26b` and `qwen-replay-26b` both produced 11/13, 23 redelivered pairs,
14 approvals, no repeated content and 11 unchanged board snapshots. Usage was
186,716 input tokens and 27,277 output tokens in 110 calls. The supplier case passed.
`reordered-002` interpreted independent approval as an extra decision. A separate
approval was then demanded of the author, who stopped without duplicating the
approved copy. `documents-delivery-015` rejected claims about what the design
had left open. Missing facts from a brief cannot establish a design decision.
The challenge stopped on an identical draft. Qwen had asked for facts absent
from the approved evidence. The deferred case passed live and on replay.

At `qwen-approval-1-grounding/grounding-007` the agent put an optional improvement
in the veto list while marking every criterion satisfied. The author held the
unchanged submission. After separating advice from blocking defects,
`qwen-approval-2-grounding` passed with 11 requests. The two plan variants and
reordered editions also passed. All failed attempts remain separately recorded.

## Candidate 26

`qwen-26` and `qwen-replay-26` passed 12/13 in 120 and 54 seconds. The workflow
retained 22 submissions with 16 approvals, no duplicate revisions, 22 repeated
completion pairs and 11 unchanged board snapshots. All actor sequences, revision
IDs and document hashes matched on replay. There were 104 live calls (169,246
input and 25,607 output tokens). Both game plans reached independently reviewed
documents. The challenge passed in eight calls (14,772 input and 1,037 output
tokens), four submissions and two approvals. The deferred decision check passed
in one broker call. Both additional cases replayed successfully. Four scripted
decision checks, 49 workflow checks, 125 database tests and two writer journeys passed.

The failed A1 case was an inspection error. The reviewer rejected a reference
to an unsupported source identity. The corrected text `replacement-delivery-004`
used spaces for digit grouping. Inspection expected contiguous digits. Recalculation
gives Elm 100 × 12 = 1,200 and Birch 100 × 11 + 140 = 1,240. Elm costs 40 less.
The recorded answer remains in `Fixtures/qwen-supplier-totals.json`. A new check
accepts correctly grouped totals and rejects swapped, malformed, multiline,
fractionally higher and oversized values. All 13 inspection cases passed. Preserve
the original failed outcome. The new comparison uses `frozen-26b` with only
the test assembly and fixture changed. Both models use the original `frozen-26`
binaries for the supplemental controls.

## Candidate 25

The first failure in `qwen-25` originated in `shared-001`. The planner expanded the
brief into individual mappings, paddle movement and a launch object. The manager
accepted it. QA initially accepted the checklist but rejected the specifics in
`shared-delivery-003` and `009`. The next reviewer asked for individual mappings
again at `011`. The final source check vetoed the fourth submission at `014`.
No further worker lease was available. Both `qwen-25` and `qwen-replay-25`
completed 12/13, including the previously failing edition and period. The 107
requests took 117 seconds live. Both runs redelivered 23 completion pairs, with
15 independent approvals, no repeated content and 11 unchanged board snapshots.
The saved challenge passed live and recorded with eight calls, four submissions,
two approvals and no duplicate content. Supplemental controls passed 13/13.

`qwen-deferred-25` and its replay each kept two later decisions with their owner
after restarting and leased the first implementation without adding unrelated
evidence requirements. One request through the production broker. Planning outside
this judgment was scripted. The broker exposes text without token usage here.
The first deterministic run omitted a fixture from the build output. Restoring
the original fixture on a separate copy with identical DLL hashes passed all four.
`game-33`, `postgres-25` and `writer-pg16` passed 47, 125 and two respectively.

## Source review experiments after comparison 17

Glimmer ran the full 13 journeys on these candidates. Each row is a separate build.
No cross-model conclusion follows from one model. Never count the extra challenge
as a success of the full suite or discard its failure when that suite passed.

| Build | Full journeys | Controls challenge | First decision or outcome |
| --- | --- | --- | --- |
| 19 | 12/13 | Defective candidate arose in documents | documents-delivery-002 approved invented movement details. External inspection rejected them. |
| 20 | 13/13 and 13/13 replay | Failed on frozen-challenge-20 | The additional source criterion caught two incorrect submissions in normal runs. grounding-001 treated a conventional mapping as implied when the original criterion was broad. |
| 21 | 12/13 | Failed | documents-delivery-002 rejected invented directions. The revision still instructed players to use unverified individual keys. grounding-001 explicitly described a possible counterexample then waived it. |
| 22 | 13/13 | Failed | grounding-001 attributed movement details to the approved brief using the candidate itself as proof. |
| 23 | 11/13 | Duplicate correction | shared and documents both failed independent inspection. The replay of the challenge duplicated the observed decision sequence, including a second write of identical content. |

Use `glimmer-<build>/review.csv`, `glimmer-challenge-<build>/run.log` and each corresponding
request, binding and response. The challenge uses `-CaseId grounding`. Planning and the
first author response are scripted. The first submission is the exact saved version
from build 19. The reviewer is live and must cause a new author lease, correction
and independent re-review. The other document is a scripted control.

## Independent checks before comparison 24

- `glimmer-challenge-23` delivered a rejected draft, then two revisions of identical
  content. The second source check judged the reviewer’s paraphrase of the task.
  It disputed whether the document existed even though the submitted text made no
  such assertion. `grounding-005` and `grounding-008` disagreed about the same content.
- `C1_rejected_translation_cannot_be_resubmitted_unchanged` reproduced the extra write
  through the production callback with both authors. `repeat-red` failed 2/2.
  `repeat-green` passed both holds and both corrected translations. Only the two
  corrected translations count as deliveries. The other two have one preserved
  revision and require the work owner to reconcile the feedback or supply evidence.
- `glimmer-exact-1-grounding` passed with five calls. The assigned reviewer checked
  the actual submitted text separately from the acceptance criteria. The author
  removed unsupported claims and QA accepted the revision. `glimmer-exact-1-shared`
  and `glimmer-exact-1-documents` each passed with 12 calls. These targeted runs
  used isolated test binaries before package verification.

## Frozen comparison 24

Qwen passed 11/13 live and in recorded replay with identical first inputs to
Glimmer. Exact source review demanded the sibling edition and month in two
different single-target assignments. The repeated corrections stopped before
publication. Both recorded failures, the original vetoes and observations from
targeted experiments remain in the tracker and SDK fixtures.

`game-32.trx` passed 47/47. The 35 harness cases exercised the following callbacks.
The other twelve cases checked ten invalid submissions and two sets of historical replies.

| Cases | Executions | Observation |
| --- | ---: | --- |
| G1_one_finding, P7_reconciles | 4 | Shared complaint, separate reports and existing work retained through restart. |
| S1_module_contributions | 4 | Distinct modules and competing edits with each assigned implementation. |
| Returned_analysis | 8 | Common and separate periods, supplier comparison and replacement. |
| C1_O1_distinct_sources | 8 | Single guide, separate editions in two orders and distinct periods. |
| C1_rejected_translation | 4 | Two corrected revisions, two holds without a duplicate submission. |
| P1_authorized_reference | 2 | Personal answer without commissioning a project. |
| X1_owner_clarifies, X1_reopen | 3 | The ambiguity stays open until the authorized decision arrives. |
| Large_return_repairs | 2 | Repair the missing judgment and replay one lease. |

`writer-pg15.trx` passed both G1_postgres_delivery_fences_the_former_writer journeys.
`postgres-24.trx` passed 125 platform tests. `glimmer-challenge-24` and
`glimmer-challenge-replay-24` each recorded three pairs of author and reviewer
completions, two accepted documents and no repeated content. The five model calls
covered the rejected document, its correction and re-review. The other document
was scripted. See the two effects.json files for durable identities.

On `glimmer-24`, muse-glimmer-1.5 passed 13/13 in 158 seconds. Each game variant
needed one rejected draft and one corrected revision. Both versions of the game brief
yielded two independently approved documents. Research needed one note for the shared
observation and two after the period changed. The other document journeys delivered
the requested editions, comparisons and separate reconciliations. S1 established
module scope and execution pickup. P1 and X1 checked their own state outside the
11 board snapshots. These are phase 1 exercises, not T12 deliveries.

- `glimmer-24/measured.json` records all 91 live calls, 125,984 input tokens and
  25,196 output tokens. `glimmer-challenge-24/measured.json` separately records
  6,974 input and 1,031 output tokens for five calls. No billing rate was supplied.
- `glimmer-replay-24` repeated the 13 cases in 49 seconds. Across both suites
  the recorded actor sequence, artifact and revision identities, digests, accepted
  counts and redelivery counts matched their live runs. In the 13 main journeys
  18 submissions produced 16 independent approvals and no repeated revisions.
- `control-g24` passed 13/13. This includes QA command selection and a separate
  Producer handoff. Report assembly on that path is scripted.

## Frozen comparison 17

`qwen-17` used qwen4-35b-a3b and `glimmer-17` used muse-glimmer-1.5. Each manifest pins
the route, workflow DLLs, models and case inventory. The models received the same initial
request in all 13 cases after substituting the model name. Subsequent actions and requests
can differ. The ordered actor list, durations and request counts are in each `review.csv`.
Read `effects.json` for observed publication IDs, author and reviewer leases, revision IDs,
hashes, verdicts and redelivery. The underlying `results.trx` contains before and after
snapshots. Generate new summaries with `scripts/Export-OrchestrationReceipts.ps1 -Run
<run> -OutputFile <new-file>` in the private folder. The export only reads captured results.

| Group | Frozen control and challenge | Qwen calls | Glimmer calls | Observed result on 17 |
| --- | --- | ---: | ---: | --- |
| G1 | shared, documents · one complaint vs two | 7, 9 | 7, 7 | Both runs delivered the two documents for both inputs. Separate independent reviews passed. |
| S1 | modules · one defect, distinct files | 5 | 3 | Two assignments and first lease. Overlap rejection is scripted in game-25. No module implementation claim. |
| R1 | common, period · same month vs changed claim | 5, 7 | 5, 7 | One reviewed May note vs distinct May and June notes grounded in the desk log. |
| C1 | guide · one bilingual output | 9 | 5 | Qwen published three executable assignments. Glimmer delivered one approved bilingual document. |
| C1 | editions, reordered · two equal titles | 7, 7 | 7, 7 | Two reviewed editions in both orders. |
| A1 | quotes, replacement · second supplier changed | 5, 5 | 5, 5 | One read-only comparison in each case. No repository workspace or binding request. |
| O1 | periods · two monthly reconciliations | 7 | 7 | Two reviewed records. Separate duplicate-trigger controls use the scheduler. |
| P1 | reference · authorized answer | 2 | 2 | The personal callback answered on both hosts without a project assignment. |
| X1 | decision · missing reference, then clarification | 2 | 2 | Preserved the original manifest and existing work. Only the ambiguous link changed. The owner decision was scripted. |

The production callback exercise used live proposal, review, estimation, writing and assessment
when reached. The harness supplied the isolated board, prior draft, synthetic reported issues,
coordination delivery, clock and authority fixtures. A simulated approval has no external effect.
Deterministic substitution uses both developer implementations. The live workflow employed
one developer. Supplemental QA selected the committed command live and passed the resulting
record to Producer review. Report construction there was scripted.

- Qwen used 77 calls in 96 seconds. 12/13 passed, with 15 independently reviewed submissions.
  Glimmer used 69 calls in 121 seconds. 13/13 passed, with 16 independently reviewed submissions.
  Each completed pair was redelivered. All 11 captured board comparisons per model were unchanged.
  P1 and X1 check their own state outside these board snapshots.
- Qwen's first approval error was `guide-002`. It requested approval work based on reports.
  After correction `guide-005` accepted two additional approval tasks. Inspection stopped the case
  before delivery. `qwen-replay-17` passed the other 12 but diverged in the failed case at
  `guide-006`, where dependent work exposed generated IDs. `glimmer-replay-17` passed 13/13.
- `control-q17` and `control-g17` each passed 13/13. `game-25.trx` passed 44/44 including 33
  harness cases, ten negative inputs and six historical observations in one fixture test.
  `writer-pg8.trx` passed both PostgreSQL writer journeys. These checks do not establish
  migration safety, full portfolio acceptance or release readiness.
