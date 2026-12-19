# Mistral Games and Neon Breakout: Overdrive

Organization `4d1369ab-4897-4190-9cdd-efde881d4539`, project `8e5932a7-21cb-4c86-b73c-231485500560`.
The [event ledger](mistral-games-neon-breakout-4d1369ab-2026-12-18.events.json) uses UTC. Times below are Pacific on December 18, 2026.

## Observations from 14:37 through 15:28

The owner requested a desktop web proof of concept with generated graphics and audio.
The owner selected broad automatic hiring, preferred first-party agents and wanted creative
milestone reviews. Hiring delegation conveys no software authority. Software delegation
settings and inference costs were outside this incident sample.

Installed versions were Evelyn Brooks 2.21.0, Marcus Vale 0.18.0, Naomi Chen 4.3.0,
Gabriel Reyes 6.30.0, Victor Lin 6.21.0, Adrian Silva 4.9.1 and Rohan Desai 5.11.1.
The timeline combines scoped artifact approvals, conversations, installation records,
project and personal boards, sprint state and the two failed capability deliveries.
It is a targeted review of pipeline tracking, with no claim of complete audit coverage.

| Milestone | Pacific time | From creation | From approved pitch |
|---|---|---|---|
| Business created | 14:37:15 | 0 | Before pitch |
| Pitch approved | 14:43:30 | 6m 15s | 0 |
| Project opened | 14:45:42 | 8m 27s | 2m 12s |
| GDD approved | 14:46:53 | 9m 37s | 3m 22s |
| Production brief approved | 14:51:12 | 13m 57s | 7m 42s |
| First project epic | 14:59:00 | 21m 45s | 15m 30s |
| First executable project task | 15:09:45 | 32m 30s | 26m 15s |
| Production Sprint 1 active | 15:15:53 | 38m 37s | 32m 22s |
| Production Sprint 1 completed | 15:21:07 | 43m 52s | 37m 37s |
| Production Sprint 2 active | 15:23:18 | 46m 02s | 39m 47s |
| Production Sprint 2 completed | 15:27:27 | 50m 11s | 43m 57s |
| First pipeline run and final delivery | Neither observed | — | — |

## Cause and independent progress

Marcus read an empty pipeline as an active project supervisor and team member. At
14:46:58 and 14:52:27 the platform rejected his attempt to defer the personal tracker
until a project change or a four-hour review. `ReadDependencyVersionAsync` required
management of a draft or active delivery plan. No plan existed at either attempt.
The repeat guard stopped the tracker at revision 5. The two alerts described a real
denial. No build had run and no package request was waiting on this task.

The company continued hiring and planning. Gabriel managed the plan created at 15:15:50.
Its creation could not supply the missing subscription or make Marcus its manager.
The first two production sprints covered feasibility, capacity and review. The team
completed them independently. No game build or approval is inferred from sprint status.

## Platform intervention at 15:25:54

The reviewer ran the new project-scoped Headquarters reconciliation while the original
Debug instance remained available. This was an upgrade intervention. The agents did
not independently correct the authorization bug. The read-only preview matched one
verified rejection. The reconciler restored task `6a458d4f-28a8-43ee-9bde-4a252dcfd205`
at revision 6 with no lease, observed version `missing` and the original 18:52:27 review.
It dismissed both matching alerts and preserved the messages and ticket history.
The next read showed one tracker, one restoration and zero premature dependency wakes.
Repeating the preview returned zero eligible changes.

The expected next evidence is a change or scheduled review followed by a claim on the
same task and a fresh project read. The studio retains responsibility for the repository
pipeline. No project work, software decision, agent package or deployment was supplied
on its behalf.

### Later observation through 15:34

The original AgentHost still used the previous permission check. At 15:31 the reviewer
started the project-scoped `PipelineWaitReconciliation` with `--follow-host` for the
remaining lifetime of that process. Five successive checks recorded no further changes.
The updated server runs reconciliation on startup and every 30 seconds. The integration
tests exercised a missed change and a later fresh defer with the retired permission check.
No new pipeline or build was observed in this business during the observation window.

At 15:28:32 Victor requested source, build and execution evidence in the release
technical review. The three executable tasks had covered feasibility, review of the
feasibility document and confirmation of build capacity. The vertical-slice story
`49c84dfc-5c8d-40c8-bcfa-686472e18b5a` was ready with no executable implementation
task. Production Sprint 3 remained planned. This is a separate planning problem.

Gabriel recorded correction `e967f771-100f-48e6-b199-e9cbb60e4dae` as `NeedsPlanning`.
The SDK's `DeliveryCorrectionCoordinator.PrepareDeclaredRepairsAsync` retains a
refinement decision for that correction and candidate. Producer 6.30.0 calls the same
coordinator from `ReconcileCorrectivePlanningAsync`. With no eligible source task, it
returns a block. `WorkDeliveryService.CoordinateCorrectionAsync` requires an existing
source for the repair path. A routine retry cannot supply one. At 15:30:54 the
refinement stopped, followed by Marcus's separate management review at 15:31:32.

The delivery manager needs a way to refine an approved story into new executable work
when no prior task owns a finding. Preserve the original finding, require independent
review of the new candidate, and route any expansion beyond the approved scope through
the existing decision process. The reviewer left that decision and the team's work intact.

## Staffing and planning review at 15:42 Pacific

The planning calls in `AgentRunLogs` used `mistral-5-nano`. Both hires succeeded on
their first attempt. The original staffing request was superseded by a later staffing
plan that kept the engineer and added QA. Both employees joined the Video Game Team
and became active project participants.

| Employee | Hiring fulfilled | Work observed |
|---|---|---|
| Adrian Silva | 15:01:01 | Project assignment delivered and onboarding completed. No engineering stage assigned at this check. |
| Rohan Desai | 15:13:02 | Completed the quality stage on VG8E5932A721-10 at 15:21:07. Its two criteria covered the staffing proposal. |

Gabriel's 14:59:54 planning guidance described the roster before Adrian joined.
At 15:07:29 he explicitly corrected the stale staffing assumption. Victor replaced the
request for an engineer with a task to confirm Adrian's assignment or capacity.
Rohan reviewed the resulting document. Neither that document nor the quality check
assigned Adrian a coding task.

The saved story split identifies the planning defect. Epic criterion 0 combined recording
the technology choice with demonstrating the selected technology in a playable build.
Story 1 declared `DeliversRunnableBuild = false` and selected criteria 0 and 3. Story 2
declared a runnable build and also selected criterion 0. The technical director's
`BindSlices` checks index validity and coverage, then copies the whole selected criterion.
`BindStoryTasks` carried the same obligation onto the research task. The SDK's
`HierarchicalProjectDelivery.PrepareCoreAsync` carried the story criteria into acceptance.
Gabriel treated playable proof as future work when reviewing the research. Victor
required it immediately when reviewing the increment. A single run establishes this
contradiction and the missing validation, without establishing a model-specific regression.

The blocked correction and ordinary planning proceeded separately. At 15:30:28 Gabriel
asked Victor to prepare Story 2 for Adrian. At 15:37:46 Victor saved eight engineering
task drafts. At 15:41:54 the session was still active with six completed planning calls
and another in progress. The board had no executable Story 2 child or engineering stage
for Adrian. The next verification is publication, assignment and the engineer claiming
the work. The reviewer made no changes to the company.

Prevent recurrence by separating the technology decision from proof of execution,
checking which story can supply each required form of evidence during planning,
and returning conflicts to the planner before sprint admission. Keep the playable
proof on the implementation story and preserve the open finding until verified.

## Intervention at 15:54 Pacific

Victor returned the eight-task proposal at 15:42:48. It remained a draft while the
research gate was blocked. The installed Producer kept the original correction in
`NeedsPlanning` with no repair source. Its personal planning and escalation cards
were blocked. The reviewer used the isolated AgentHost reconciliation command for
this rejection after a read-only preview identified a single eligible transfer.

`WorkDeliveryService.ReconcileDeferredEvidenceAsync` checked revision 7, the original
candidate, completed artifact work, one failed criterion, the shared accepted proposal
and its unique directly dependent story. The transaction at 15:54:49 recorded
`delivery.evidence.deferred` once, moved the release workflow to scope revision 2
and retained the previous execution, finding, task records and the requirement on
VG8E5932A721-8. A repeated preview reported no eligible change. The reviewer did
not approve the research, edit the stored proposal, publish work, grant software access
or replace an installed agent.

## Autonomous recovery after the intervention

Victor independently approved the four remaining research criteria at 15:55:58.
Rohan approved quality at 15:57:23. Gabriel approved the research at 15:58:37.
There was one completed attempt for each stage of the new release execution.
The plan completed at revision 14. The earlier finding remains deferred and the build still needs proof.

At 16:05:02 Gabriel requested revisions to the same implementation draft. His
review identified a mismatch between a one-level proposal and broader story
criteria, bundled tasks and missing design inputs. The follow-up references
the original draft and its digest. The agents own this design decision and publication.
The two old personal cards were still blocked when the planning lease resumed.
They are separate from the completed delivery correction and were left intact.

At 16:21:05 Victor returned a revised draft with 22 engineering tasks. Gabriel
reviewed it and requested changes to tasks 5, 8 and 18 at 16:24:56. Story 2
requires both a one-level demonstration and broader outcomes also assigned to
Story 3. Gabriel explicitly distinguished those outcomes in his next request.
At 16:26:51 Victor had the refinement lease. Adrian and Rohan were both active
and Ready. No executable Story 2 children, engineering lease or successful build
had been verified. Keep the original requirement until the company demonstrates it.

## Isolated verification

The live Mistral Nano fixture used the new Technical Director slicing prompt and
reloaded the retained decision after restart. The Producer fixture used the live
scope judgment on a proposed addition and checked the actual accepted board commands
in a test host. All platform records in these tests were isolated. Only the earlier
operator deferral affected this business. The two new agent bundles were checked
locally and the installed agents continued to run their previously approved versions.

The final slicing prompt also distinguishes a narrow demonstration from the complete
product. Automatic approval review rejected the live rerun after this wording change
because it could not verify the endpoint or exclude disclosure of project data.
The earlier live result covers the initial prompt. The final wording was tested locally.

| Scenario | Cases | Result |
|---|---:|---|
| `Only_a_pinned_document_rejection_with_a_successor_can_receive_a_fresh_review` | 7 | Transfer, replay, changed scope, authority and deferred closure checks passed. |
| `Prism_Breaker_kickoff_keeps_setup_on_the_runnable_spike` | 2 | The real Technical Director proposal keeps the execution requirement off the document story and task. |
| `Unbound_rejection_after_restart_continues_once_with_the_current_owner` | 7 | Scripted approval, publication and replay yielded one set of additions. Changed ownership or scope prevented the effect. |
| `Live_Neon_research_separates_runnable_evidence_and_replays_the_same_slices` | 1 | Live classification persisted and a new agent reused it. |
| `Live_corrective_scope_judgment_publishes_only_the_missing_implementation` | 1 | A live scope decision led to one Epic, one Story, one Code task and one estimation identity in the isolated host. |
| `Neon_rejects_unclassified_and_unowned_execution_before_saving_the_revised_plan` | 1 | The scripted planner corrected both errors within its existing three attempts and reused the saved result. |

The focused platform suite passed 48 cases. The extended planning and refinement
suite passed 120 cases with 12 opt-in cases skipped. A separate broader selection
also ran `DeepSeekExecutionJourneyTests`. Six cases missed their compaction,
eviction or message-size assertions in the two developer roles. They exercise
developer execution independently of the two agents changed here.
