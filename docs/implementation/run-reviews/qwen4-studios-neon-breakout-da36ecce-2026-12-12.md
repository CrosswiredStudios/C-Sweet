# Qwen4 Studios · Neon Breakout

December 12, 2026 · [Observation ledger](qwen4-studios-neon-breakout-da36ecce-2026-12-12.events.json)

This focused incident review covers organization `da36ecce-3668-4c85-9790-365a1106b74c`
and project `27fe46a1-888b-45dc-8f59-4fc57d97423a`. At the first observation, installed
versions, inference settings, creation time and pitch approval time were unavailable.
The immediate need was an engineer for a Chromium playfield and a playable core loop.
Later sections track delivery evidence and interventions as the sprint progressed.

## Owner intervention and company response

The owner reported a GitHub limit, an ineffective retry and an unavailable request when
choosing Adrian. The exact failed response was no longer visible. The owner requested a
staffing correction before inspection. At approximately 9:41 a.m. Pacific the Overview
listed the correction under Gabriel Reyes. The hiring history showed an engineer in
revision 3, a subsequent QA change in revision 4 and an approved replacement in revision 5.
At approximately 9:51 a.m. Evelyn Brooks had recommended Adrian Silva for one open position.
At 9:54 a.m. the active org chart showed Adrian Silva once as Video Game Engineer and
Overview showed zero pending items. The observer submitted no correction or hiring action.
The replacement and hire appeared independently of the source changes.

## Prevention and verification

The old Marketplace lookup required the originating request to stay Approved, even after
an unrelated addition superseded it. The original error response was unavailable, so the
connection to this run remains an inference. The hiring worker separately enforces GitHub's
retry time. A second potential gap occurs when a correction cancels an opening and a later
approval retains the role without increasing planned headcount.

`HiringService.ResolveHiringApprovalAsync` and `ResourceChangeService.RestoreCorrectedVacancy`
cover these cases. Isolated callback tests observed one fulfillment on replay for equivalent
plans and one new recommendation for an approved correction. No stored company work was
edited by the observer. The identity of the person who confirmed the hire was unverified.

## Post-hire delivery coverage

Evelyn's 9:45 a.m. replacement recommendation retained the project but omitted the
approved request, role key and team. The 9:52 a.m. fulfillment for Adrian carried the
same omissions. Gabriel's 10:01 a.m. roster read returned revision 5 with five members,
excluding Adrian. Production Sprint 1 remained planned with four unassigned items.
The engineering stage on VG27FE46A188-11 lacked an eligible owner.

### Intervention and recovery boundary

The observer inspected the dashboard and timeline and changed source and isolated tests.
No employee, membership, sprint or stored company record was changed in the running instance.
After upgrade, the outstanding staffing request can surface an available employee for
human review. Check for one membership, project enrollment and a new roster read after
approval. Sprint dispatch still requires the Producer's readiness checks. Live recovery
of the sprint has not been verified.

## December 12 · Foundation build rework

The 11:10–11:23 a.m. Pacific inspection found Production Sprint 1 active with one of
four sprint tasks complete. The team included Adrian. The transition from the earlier
roster gap was not observed. Live run records identify Engineer 4.7.23, Technical
Director 6.15.45, Producer 6.24.20 and Director 0.16.5.

On `VG27FE46A188-11`, Adrian published `aa92c23094b1` at 10:47 a.m. Victor returned
it at 10:59 because the playfield event hardcoded the paddle and ball counts and the
dependency checker skipped the HTML entry point. Adrian’s new count check failed
before his changes and passed afterward. Seeding a dependency in the entry document
still produced a passing check. He reversed the seed, changed the script commentary
and received a failed replacement result for the checker itself. A search located
the function. The next model call attempted to reread `scripts/verify-foundation.mjs`.

### Token evidence

Basalt request `51b7d1979e23` and C-Sweet run `7a7b2e83-d96b-4800-8a7f-9d3217bae6c9`
agree on `qwen4-35b-a3b`, 115,977 input tokens, 128,000 output tokens and a
`length` stop at 11:07:55. The installation had 256,000 context tokens and a
128,000 output allowance per call. The engine logged 95,984 and 32,016 generated
tokens in two passes. The two inspectors retained only 67 reported reasoning tokens,
one file-read call and no answer text. The raw stream was unavailable. The evidence
cannot distinguish repeated generation from a tool parsing or termination problem.

The preceding 23 completed rework calls used 97,359 output tokens, including 91,085
reasoning tokens. The original implementation used 35,646 output tokens across 45 calls.
The final input contained 341,281 characters of earlier reasoning out of 411,788
message characters, excluding instructions and tool schemas. `DevelopmentEfficiency.ToolHistory`
preserves reasoning for provider compatibility while shortening older tool results.
Both earlier reads of the script in this final input omitted the function body.
This helps explain the reread. It does not establish why generation continued.

### Block and recovery

`PlatformLlmCapabilityHandler` rejects a length stop as `llm.output_incomplete`.
`GameEngineerHarness.IsContextCapacityFailure` handles context failures separately.
`AssignedDevelopmentService.ExecuteAsync` returned a generic Blocked outcome with
no checkpoint evidence and only the human-readable message. The work callback
completed and Headquarters accepted one block. Gabriel acknowledged the event and
reported incident `c139d51d-18dc-468e-8969-09c284951a36`. The Producer’s
`RetryCorrectableDeliveryFailuresAsync` has no matching recovery for this outcome.
At 11:23:22 a.m. project health escalated the unresolved incident to Marcus Vale after
15 minutes. The stage stayed blocked with no new attempt or published revision.
Tasks #13–17 awaited #11.

Revision 2 retained checkpoint `1402b67053fb9f130adb7ef890436e3a7356b3e7` at
11:05:49 with no final validations. The next check is a single new lease on the
same stage, restoration of those edits, correction of the dependency check, validation
and one revised candidate for independent review. Verify the manager-authorized retry
preserves this checkpoint. No recovery was attempted by the observer.

For prevention, investigate provider termination after tool calls. In Adrian and
Daniel’s shared execution code, consider a bounded fresh session from a verified
checkpoint after incomplete output, retaining the failure code and review findings.
Preserve required reasoning within a continuing tool exchange. Increasing output
alone reduces the input budget in `ContextBudget`. This was a read-only investigation
of company state. No changes to settings, runtime, task or source behavior were made.

### December 12, 2026 · Local prevention work

After the investigation, the owner requested improvements to context retention
and recovery. The local Video Game Engineer 4.7.24 and Software Developer 2.6.24
builds use `CompletedExchangeStrategy` to preserve visible decisions and bounded
observations from completed exchanges with at least 1,024 reasoning characters.
The two most recent groups remain intact. In a six-exchange synthetic test, four
of six 65,000-character traces were retired while the first source read still
contained the target function. This measures the fixture only.

`GenerationGuard` checks for exact repetition in streamed reasoning before the
first usable output and detects incomplete responses. It cannot see output hidden
by the provider. `ReserveOutputRecoveryAsync` records one recovery against the
existing budget after the workspace save succeeds. The model receives the assignment,
plan, edited paths and current checks in a fresh session. A repeated failure returns
the diagnostic and checkpoint to the assignment owner.

Each agent passed these scripted `AgentTestHost` checks through the execution callback.

- `Completed_exchange_retains_source_and_decision_in_the_next_model_request`
  passed one case. The next request contained source and a visible decision, and
  the fixture produced one validated candidate.
- `Incomplete_generation_resumes_once_from_saved_edits_or_blocks_with_evidence`
  passed four cases. Partial tool output, a typed broker failure and a repeating
  stream each recovered with one validated candidate. A second failure blocked.
  Redelivery to a new host returned the same evidence with no further inference
  or publication.

`Live_developer_inspects_retained_source_after_incomplete_generation` passed
one case per agent on Basalt with `qwen4-35b-a3b`. The production recovery
prompt exposed only read tools in the fixture. Each agent selected `player.py`,
and the harness verified that the tool returned the retained edit. The interruption
and subsequent validation and submission steps were scripted. The full Release
suites each passed 491 tests with seven unrelated optional tests skipped.
The developer parity check matched 93 files. Both NuGet packages and Linux
bundles passed local verification.

The builds and local package checks did not install either agent, change token
limits, authorize another attempt or alter company work. A published release and
Installed Agents update are required before testing recovery of the original ticket.
Keep the original stage and revision 2 checkpoint for the authorized retry.

### December 12, 2026 · Follow-up at 2:49 p.m. Pacific

The owner requested a retry on #11 at 12:15:59 p.m. through a board move. The second
attempt on the same stage returned one revised candidate at 12:19:03. Technical
review approved it and #11 completed at 12:25:57. Adrian's 4.7.24 run records
cover #11 and #13. The latter completed at 1:10:24. This was an owner-initiated
recovery. The records do not show the new automatic output retry firing.

#### #14 · Recorded Chromium verification baseline

The original assignment names Rohan Desai (QA 5.10.8) as author and Gabriel Reyes
(Producer 6.24.20) as reviewer. There were no engineering calls on #14. Four QA
executions and four reviews on commit `bb588310eac6` completed between 1:10 and
1:30 p.m. All four reviews scored all four criteria satisfied and returned one
material finding about procedure step 4. The ticket requires a versioned baseline
from a single harness run with its measurements checked against that revision.
The 83 QA and six Producer inference calls reported 3,345,372 input tokens and
126,941 output tokens in total. The largest single output was 7,807 tokens.

The first report incorrectly cited the approved production plan and source
documents as proof of publication. Subsequent reports withdrew the claim but
said QA could not publish the record. The QA model writes its report **before**
`SpecialistAgent.CompleteStandaloneQaAsync` saves the document, checks its
content and hash, and submits the exact revision. Each attempt created a distinct
submitted QA report. The last was artifact `193bbf8c`, revision `eca40038`,
digest `41de59c743`. None was accepted.

The document contains harness output inside a diagnostic excerpt supplied by the
model. The final excerpt says seven assertions passed but lists five rows. The
preceding revision `c614da90` included the HTTP and third-party resource checks
as well. These were separate runs. The excerpts cannot be combined into one
record. No separate baseline artifact was found. The platform verified the stored
report matched the submitted text. That alone cannot verify a complete, unchanged
copy of the harness output.

The Producer uses SDK 5.53.1 `ArtifactDeliveryReview.ExecuteAsync`. It read the
correct revision, checked the digest and returned the same identifiers. Its
judgment repeated the report's claim about missing publication and directed
another owner to publish the baseline. The transition sent the finding back to
the same QA report writer. `WorkReworkPolicy.Evaluate` saw four distinct hashes
with unchanged scores and finding counts. It stopped after three consecutive
rework cycles at 1:30:07. Incident `07616602` reached the owner at 1:31:30.
At the last read all eight work items were complete, with no retry queued.
Tasks #15 through #17 depend on #14 directly or transitively.

#### Prevention and recovery

Preserve one full measured section from the actual runner alongside its source
commit and run identity. Have the agent save that record, read back the returned
revision and compare it to the original measurements. Give the reviewer the
verified output reference separately from approved input documents and the
model's narrative. Check other repository-backed QA artifact assignments and
reviewers using the shared SDK. Preserve independent review and the retry limit.

The owner report suggests another focused round. Change the evidence handoff
first. An authorized retry of the original blocked stage through
`WorkOrchestrationService.RetryAsync` can then carry the retained finding to the
next author stage. Verify one new author lease, one complete record for the
correct commit, independent review of that revision and release of the #15
dependency. The observer made no live changes and submitted no decision.

#### Engineering intervention for #14

The owner authorized the two releases, their installation and one retry of the
original blocked review. [QA 5.10.9](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/28)
adds `VerificationRecorder` for standalone repository-backed QA. The author can
select the committed runner and retain its complete output against one source
and attempt. `CompleteStandaloneQaAsync` reads back the submitted revision.
[Producer 6.24.21](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/22)
checks the receipt against that revision in `WithSubmissionEvidenceAsync`.
The reviewer still judges the actual measurements, their traceability and
any missing checks. Standard code review, retry limits and token budgets are unchanged.

`Run-VerificationHandoff.ps1` passed the QA harness's submitted document and
outcome into the Producer harness. Eight cases passed. The live model selected
the record tool and independently assessed the submitted revision despite the
old publication disclaimer. Scripted cases exercised reply loss, restart,
redelivery, failed capture, substituted revisions and altered measurements.
The restart accepted one artifact, one submission and one comment. This
synthetic check is separate from the company's delivery evidence.

The operator used Installed Agents for QA at 3:17:49 p.m. Pacific and Producer
at 3:18:12. Both installations matched the published merge commits. At 3:19:24
the operator selected Retry on the blocked quality stage. The single
`stage.retry.requested` event, `c2aedb97`, records `resumedAcceptedReview=true`.
The intervention preserved the work item, candidate and earlier reviews. It
did not include any edits to stored state or any approval of company work.

#### Company response after the retry

At 3:19:29 Rohan claimed the new author assignment. Incident `07616602`
resolved at 3:19:34. At 3:21:00 QA submitted revision
`ad8e7a75-160a-4b84-9eaa-5bbc4046d2cc` of artifact
`6fc7aacc-64f7-414e-83cf-970aa2b73370` on the original commit `bb588310eac6`.
The recorded command was `node scripts/verify-harness.mjs`. Its single live
Chromium run captured eleven events, including nine loop ticks. All seven
checks appear in the measured section and passed. Independent recalculation
matched both the full document hash and the 1,573-character output hash.

Gabriel claimed the review at 3:22:13 and passed that exact revision at
3:22:24 with four satisfied criteria and zero findings. The review explicitly
cited the platform submission and measurements. The ticket reached Done with
one new lease per role, two accepted outcomes, one artifact, one revision and
one comment per role. The document remained submitted for review in the
document library. The task verdict and formal document approval are separate.

QA used 18 inference calls, peaking at 49,843 input tokens in one call. Its
15,742 generated tokens included 5,810 reasoning tokens. The Producer used one
review call with 22,873 input and 3,108 generated tokens. Workflow tickets #15
and #16 completed within two seconds of #14. At 3:23 p.m. #17 was waiting for
the project test workspace, and Production Sprint 1 remained active.

## Release review and corrective scheduling for #17

At 3:33 p.m. Pacific, Victor requested changes on the integrated release.
His three findings concerned Chromium evidence bound to an earlier revision,
the game loop continuing after a stop inside a tick, and the scope of the
release criteria compared with the baseline checks. Passing #14 established
the baseline for its candidate. The integrated revision still needed review.

Gabriel retained the original rejection and created #18 and #19 for repairs,
#20 for preparation and #21 for fresh acceptance. The platform rejected his
173-character preparation identifier against a 160-character limit. By
5:17 p.m., 38 attempts from Producer 6.24.21 had failed validation. Sprint 1
also held the only execution slot while waiting for the repairs. Neither
failure required a larger model context.

### Operator intervention

Producer [6.24.22](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/23)
shortens oversized identifiers deterministically and rechecks the retained
assignment. The local Headquarters fix releases the execution slot for the
assigned repair tasks while preserving the pending acceptance and completed
work. The original verdict remains intact until a new acceptance supersedes
it. No operator retry or direct work-state edit was made for #17.

At 5:19 p.m. Pacific, Installed Agents updated Gabriel to the published
6.24.22 release. Headquarters still required a Visual Studio Debug restart.

### Autonomous recovery

At 5:20 p.m., Gabriel created one preparation task using a 95-character
identifier. At 5:21 p.m., Sprint 1 was still Active, #18 and #19 were Ready
with no execution or lease, and #20 and #21 remained in the backlog.
The next evidence of recovery is a corrective sprint and worker pickup.

### Restart and sprint preparation

The user restarted Debug from Visual Studio. At 8:37 p.m. Pacific,
Headquarters moved Sprint 1 to AwaitingAcceptance, emitted one
`sprint.correction.assigned` event and retained the original rejection.
Gabriel finished preparing Sprint 2 by 8:49 p.m. The sprint contained
only #18 (three points) and #19 (five points).

Both the assignment maintenance task and the sprint readiness task then
reported "Reconcile the multiple pending delivery plans." The Producer
counted the paused original and its assigned active repair as two competing
plans. Neither ticket reached a worker. The earlier restart test covered
preparation and the platform gate separately and missed this staffing check.

### Producer preflight intervention

[Producer 6.24.23](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/24)
checks the corrective relationship, blocked execution, board, project,
manager and repair bindings before reusing the assigned plan. The exercise
`Retained_preflight_starts_only_the_linked_repair_once_after_restart`
delivered the readiness callback to fresh hosts, observed a platform refusal,
then one start after approval and no repeat on duplicate delivery.

### Autonomous work after preflight

The Installed Agents update completed at 9:45 p.m. Pacific. Sprint 2 started
once at 9:57 p.m. Adrian claimed #18 at 9:59 p.m., published the loop fix
and its test, and Victor approved it. The platform integrated the change at
`f2d936818d1b`. Rohan passed seven of eight checks. His diagnostic requests
for missing files had added console errors to the retained browser run.
The corrected script needed a fresh independent run because the stage had
spent its permitted attempts.

At 10:09 p.m. Adrian picked up rework. The assignment branch changed from
`r1` to `r2`, but the clean base and final checkpoint were both the integrated
commit. After validation, `AssignedDevelopmentService` treated a different
branch name as requiring a publication. The server rejected the empty branch
at 10:14 p.m. No new publication was recorded.

### Interventions and recovery

The separate hold on #19 arose during repository input authorization.
Its predecessor report belonged to the paused original plan. Headquarters
now checks the linked correction and authorizes the promoted source from
the repair plan. The owner restarted Debug from Visual Studio. The board
then showed a prerequisite wait for #20, with no premature worker lease.

With the owner's permission the operator used **Resubmit existing candidate**
once at 10:19 p.m. The platform retained the failed verdict and reused the
original integration receipt. This was a manual intervention. Rohan claimed
fresh QA at 10:21 p.m., passed all eight criteria at 10:24 p.m., and #18
completed with one publication and one integration receipt.

The remaining handoffs were automatic. #20 promoted `a152ec26cf7c` at
10:24:21 p.m. Rohan claimed #19 six seconds later. Gabriel reviewed the
report, #19 completed at 10:27 p.m., and #21 began fresh acceptance.

### Preventing a repeat

[Engineer 4.7.25](https://github.com/CrosswiredStudios/CSweet.Agent.Engineer.VideoGame/pull/26)
and [Software Developer 2.6.25](https://github.com/CrosswiredStudios/CSweet.Agent.SoftwareDeveloper/pull/24)
return the exact integrated candidate with fresh validation when only the
assignment branch changed. They retain publication for a newer Git tip.
Counting the integration stages includes an operator resubmission in the
existing limit. A repeated rejection of the unchanged build requires a
decision unless the manager directs another attempt.

Two cases in `Unchanged_ticket_recovers_only_its_exact_published_commit`
reproduced the empty publication before the change. All six cases passed
per agent after the fix with scripted model responses. The live QA pass
above followed the manual resubmission. The new developer path was tested
in the harness. In Headquarters,
`Corrective_report_waits_for_its_own_promoted_source_and_reauthorizes_the_exact_receipt`
verified one worker claim after promotion, repeat reads of the same files,
and rejection after branch movement or loss of permission.

### Sprint order and the board

The operator introduced an exception in `SprintAcceptance.AllowsStart` to
break a circular wait. The original sprint needed the assigned repairs for
acceptance, while their sprint could not start until acceptance. The owner
requested recovery and had not specified allowing a second numbered sprint
before sign-off. The owner questioned this behavior after Sprint 2 closed.

At 10:38 p.m. Pacific the scheduler had no active sprint. Sprint 1 was
`AwaitingAcceptance`, Sprint 2 was `Completed`, and Sprint 3 was `Planned`.
#21 drew on #16 from the original delivery and #20 and #19 from the repair.
`SprintAcceptance.ReadAsync` does not attach this mixed review to one sprint.
Victor had approved build readiness and was running technical review.
`WorkBoardWorkspacePresentation.SelectSprint` fell back to Sprint 1 under
the fixed Active sprint label. The original rejection had not been retried.

Both developer releases were published. Installed Agents applied 4.7.25 to
Adrian at 10:36 p.m. His package was active with configuration pending the
next start. Daniel was absent from this studio.

### Rejected follow-up and operator decision

Victor requested changes on #21 at 10:38:47 p.m. Pacific with 12 findings.
The next draft (#22–25) treated the prior report #19 as output again.
Activation conflicted with the existing delivery binding. The earlier
exception for a repair sprint let Sprint 2 finish before Sprint 1 had
sign-off, and mixed-sprint evidence left #21 outside either sprint's
acceptance check.

The owner chose to delete and recreate the business personally. No further
retry, deletion or sprint reassignment was performed for this intervention.
Same-sprint recovery is verified separately in the test harness. This run
does not demonstrate autonomous resolution of #17.
