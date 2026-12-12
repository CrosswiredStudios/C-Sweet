# Qwen Games · Prism Breaker delivery review

December 11, 2026 · [Selected event ledger](./qwen-games-prism-breaker-029f94b2-2026-12-11.events.json) · [Evidence collection guide](../live-run-analysis-playbook.md)

**Fix the restart after manager approval first.** The Director answered in 11 seconds. The Producer claimed that decision event in 1.94 seconds, yet the original planning task took **15m 06s** to become Ready. Meanwhile the owner saw multiple recovery notices for a problem the team had already worked around. Resume the exact waiting task, prevent incompatible handoffs, and reserve the owner's attention for decisions and evidence.

## What happened

Times in the report are Pacific, all in the afternoon. The [ledger](./qwen-games-prism-breaker-029f94b2-2026-12-11.events.json) uses UTC. The last column measures from the Director's recorded acknowledgement of pitch approval. Business creation time was unavailable. The earliest roster event checked was Evelyn's account at 2:11:39.

| Local time | Verified event | Since approval |
|---|---|---:|
| 2:17:52 | Owner gave Marcus the desktop web proof of concept brief. Code-generated graphics and audio, no external deadline. | Before |
| 2:18:04 | Pitch ready for review. The next 15m 14s include the owner's review window. | Before |
| 2:33:18 | Marcus acknowledged approval of revision one. | 0 |
| 2:36:56 | Marcus reported design document acceptance. | 3m 38s |
| 2:39:02 | Production brief coordination with Gabriel completed. | 5m 44s |
| 2:40:22 | Production Sprint 1 created as Planned. Adrian joined 52s later. | 7m 04s |
| 2:43:29 | First roadmap Epic created. All twelve appeared within two seconds. | 10m 11s |
| 2:43:48 | First Story request. Eleven requests eventually blocked on the same validation failure. | 10m 30s |
| 3:15:29 | First compatible request in the observed recovery. | 42m 11s |
| 3:19:10 | Victor returned validated briefs. Marcus admitted that draft at 3:19:34. | 45m 52s |
| 3:23:38 | Victor returned a revised draft. | 50m 20s |
| 3:25:11 | Marcus admitted the revised draft. | 51m 53s |
| 3:32:24 | Twelve Ready Epics, zero executable tickets, empty Planned sprint, zero open decisions. | 59m 06s |
| 3:40:16 | The original planning task finally became Ready. Availability was published at 3:40:18. | 1h 06m 58s |
| 3:41:01 | Gabriel claimed that task's availability, 44.6s after Ready. Victor assessed the direction with unchanged scope and Gabriel resumed at 3:41:18. | 1h 07m 43s |
| 3:42:03 | Gabriel executing. Still twelve Epics and no Sprint 1 items. | 1h 08m 45s |

By 3:32 the business had gone **74m 32s from the owner's brief without an engineer lease**. The 31m 41s between the first Story request and the compatible one included concurrent advisory and toolchain work. It is an exposure window, not a guaranteed saving. Distinguish proposal returned, planning admission, ticket publication, sprint activation, worker claim, verified build and final acceptance in every comparison.

At 3:40:23, business usage reached 174 requests and 3,561,851 reported tokens, including 82 unattributed calls with 1,834,075 tokens. These totals overlap the earlier sample. Four calls had unknown usage. The first planning pickup after admission took 15m 50s in total. No manual retry was issued during this investigation.

### People and actual usage

The live business was Qwen Games, organization prefix `029f94b2`, project `a5177dc5`. All seven agent accounts showed Basalt with `qwen4-35b-a3b`. Versions are from sampled live capability or claim records, which can change during a run. Counts are business-wide as of 3:24:06.

| Employee | Observed package | Role in this run | Calls | Reported tokens |
|---|---|---|---:|---:|
| Evelyn Brooks | 2.20.1 | Chief of Staff, onboarding and staffing | 14 | 16,013 |
| Marcus Vale | 0.16.3 | Director, owner contact and decision authority | 52 | 811,157 |
| Naomi Chen | 4.2.4 | Creative Director, design and brief review | 3 | 56,352 |
| Gabriel Reyes | 6.24.17 → 6.24.18 | Producer, board and delivery planning | 55 | 1,391,584 |
| Victor Lin | 6.15.42 | Technical Director, decomposition and evidence | 26 | 561,743 |
| Adrian Silva | 4.7.21 | Engineer, available on roster | 0 | 0 |
| Samir Haddad | 3.1.4 | Audio Designer, available on roster | 0 | 0 |

Evelyn and Marcus report to the owner. The other five report to Marcus. No dedicated QA agent appeared on this roster. Check qualified independent coverage against the first slice before it needs QA. A missing job title alone does not prove a staffing gap. Zero inference does not mean no callbacks.

Of 150 requests, 145 had complete usage, one was pending and four had unknown usage. Input was 2,152,415 tokens and output 684,434. No prices were attached. Gabriel, Marcus and Victor accounted for **97.4%** of reported tokens. Efficiency attributed 61 calls to the project and classified 59 calls (1,241,244 tokens, **43.8%** of business usage) as unknown. The balance includes separate work and business overhead. Do not sum parent and child totals or treat all unknown usage as project work.

## Where the handoffs broke

### 1. A recovered draft loses its wake condition

The second successful session `b52fe8f4` returned a different draft from `d4b808c3`. Both admissions match their respective session and artifact digest. The two decisions are legitimate separate reviews. They both reference original direction `d12864a6` revision 2.

* At 3:25:00 Gabriel requested admission `1bcfea08`. At 3:25:01 his task `198a8e01` deferred until approximately 3:40:01. Its reason named the **prior** decision. Both `wait.dependency` and `workContext.decisionId` were null.
* At 3:25:11 Marcus chose `continue-current-plan` with rationale. At 3:25:12.998 Gabriel claimed the event. Its correlation key matches admission `1bcfea08` revision 2. During 3:25:12–16 he made 40 capability calls. Subsequent incident and attention reviews left the original task deferred. It was still revision 108 at 3:39:59. Its own `work.item.ready` record at 3:40:16.897 and revision 109 confirm 905.834 seconds from approval to readiness. This aligns with timer recovery. Queue time after that point is separate.
* In Producer 6.24.18, `StoryRequestRecovery.cs / ReconcileRecoveryDirectionAsync` returns a string on the pending path. `AdaptiveSprintReview.cs / ReviewAdaptivePlanAsync` returns a wait without `Dependency`. Ordinary review effects use `PersonalTodoDependency(DecisionDecidedV1, effect.Id, effect.Status)`. `ProgressivePlanning.cs` and `SpecialistAgent.cs` already propagate it to [PersonalTodoService.DeferAsync](../../../src/CSweet.Infrastructure/WorkManagement/PersonalTodoService.cs). That service locks and rechecks the dependency and records its decision ID. A general attention review is a poor substitute for this existing path.

**Change** — Return the pending admission ID and status with the explanation. Carry that exact dependency through deferral. Re-read current authorization, original direction revision, board, Story, session and digest before advancing. A hold needs a named missing fact and owner. A superseded or wrong-draft answer cannot grant admission. Recover existing unbound waits once by matching current records. Never parse prose to grant authority. Keep a bounded reconnect scan and the timer as fallback.

**Prove it** — Extend [PlanningDecisionWakeJourneyTests](../../../tests/CSweet.GameRoleWorkflow.Tests/PlanningDecisionWakeJourneyTests.cs) with a returned, previously escalated Story. Use Victor's actual output and Marcus's actual decision. Run answer-before-defer, answer-after-defer, duplicate after restart, hold, stale revision and wrong digest. Require one available outbox event for the original task, one accepted publication and the assigned engineer's lease after prerequisites. Ensure later revisions do not inherit an old admission.

### 2. A contract mismatch masqueraded as eleven planning failures

Of 21 Gabriel–Victor sessions through 3:24, 13 concerned `roadmap-epic-1.story-1`. All 11 blocked requests referenced a legacy `video-game.story-review.v1` document, using only three document IDs across groups of 2, 5 and 4. None carried the dedicated `storyReview` field. The two completed requests had that field and three references including a `video-game.story-review.handoff.v1` revision. This distinction is visible in the request artifacts and project inspection. Victor's generic rejection covered several validation checks. It does not establish a corrupt hash.

Victor was 6.15.42 in samples from each attempt. Gabriel was 6.24.17 at 3:12:27 and 6.24.18 by 3:14:49. Producer commit `22a3367` already supplies compatible reviews and recovers the former format. The local default Producer checkout and the live package differ. The single retryable transport 502 at 3:16:03 was separate and the session subsequently completed.

**Change** — Keep the repair. Test what actually ships. Run the pinned sender against each supported installed receiver before publication, including retained old requests after upgrade. Return typed validation reasons for unsupported type, missing reference, access, scope, stale revision and digest mismatch. Stop identical deterministic resends after one verified correction attempt. Permit another attempt on changed evidence or a compatible package. Transient transport errors retain bounded backoff. Use the existing coordination and incident records, preserving audit and recovery ownership.

### 3. Incident reporting competes with delivery

At the first Overview read there were zero pending owner actions, seven informational cards including five identical recovery summaries, 47 unread messages across Marcus and Evelyn, and no lead update in the project tile. The badge includes prior onboarding. It is not a count of errors or unanswered requests. The owner chose milestone updates. The Director conversation still included implementation identifiers, repeated refresh notices and an internal review exchange. The inspection health counters omitted the stalled personal planning task.

Between **3:24:07 and 3:32:36**, Marcus made 18 distinct calls. I joined each running model receipt's `source.AgentWorkItemId` to the timeline's claimed work `entityId`. Eight originated in owner-report requests, five in incident changes and five in routine attention reviews. The 13 incident calls carried 1,084,900 prompt-message **characters**, counted across requests. The observed start records all said `Unknown` for attribution. This does not establish final billing or that every call was avoidable. The Director's reported token total grew by 460,039 between snapshots. The business still had no sprint tasks.

[ProjectHealthService.Coalescing](../../../src/CSweet.Infrastructure/Core/ProjectHealthService.Coalescing.cs) consolidates failed work under a coordination session. A replacement session has a new identity. [ProjectHealthService.Presentation](../../../src/CSweet.Infrastructure/Core/ProjectHealthService.Presentation.cs) uses refresh copy for changed hashes. The SDK's `ManagerIncidentCoordinator.DispatchAsync` already skips an unchanged saved report for the same incident and state hash. Extend these mechanisms across verified replacements.

* Preserve separate audit attempts. Group the visible issue by project, board, obligation, operation, responsible parties and typed failure. Link successive attempts explicitly. Keep distinct scope, evidence and authority changes visible. Never merge solely by title.
* Derive routine status and the name of the next actor from current records. Ask for model judgment only on a material change requiring a choice. Do not regenerate a narrative because a timestamp or retry counter moved. Resolve the obsolete alert once the relevant replacement validates, while retaining any separate publication blocker.
* Ensure actionable choices and authorized delivery work receive service ahead of repetitive presentation jobs. Monitor queue delay by class before changing concurrency. Preserve fairness for unrelated projects.
* Gabriel's **2,950-event sample** from 3:08:09 to 3:25:59 included 1,055 executed capabilities, including 232 operating-state reads, 137 artifact gets, 95 coordination reads and 74 board reads. Two more attention claims produced 85 executed capabilities in the following sample. Measure duplicate keys and revisions first. Batch reads and reuse immutable revisions within one authorized callback. Recheck mutable authority, current versions and leases before effects. Counts alone cannot establish cache savings.

## The experience to build

The human should be able to delegate in one conversation, inspect real progress in one place, and intervene without disrupting the rest of the team.

1. **Delegate.** Evelyn reuses company hiring and spending preferences. Marcus captures outcome, constraints, definition of done, review cadence and exceptions together. Offer editable defaults and show what still needs approval. Preserve explicit spending, external publishing, access and scope decisions. In this run the owner made five recorded chat selections with Evelyn and four with Marcus, in addition to pitch approval. Consolidate routine preference collection, especially cadence and format.
2. **Start the smallest useful demonstration.** Naomi and Marcus agree what the player should see. Gabriel owns the next deliverable and assigns one accountable person per unresolved dependency. Victor plans the current slice in detail and keeps later obligations traceable on the roadmap. For this brief, separate the runnable Chromium scaffold from the first interactive paddle-and-ball demonstration. Check repository, approved runtime, package access and independent validation capacity concurrently where authorized. Do not block the scaffold on later panel recruitment, forecasts or full-game art. Do not silently drop required evidence.
3. **Show one project update.** Replace the five repeats with a single existing project card. For the 3:32 snapshot, useful copy would be “Marcus approved the setup plan at 3:25. Gabriel hasn't placed it on the board yet. Next automatic check at 3:40. You don't need to act.” Link the exact internal attempts under Details. Use a distinct “Needs you” section with one recommendation, alternatives, impact of waiting and a direct decision control. An agent-owned delay can be visible without creating a CEO task.
4. **Build and review.** Let independent workers claim work once real prerequisites pass. Run cheap, approved checks on each candidate before technical review. Review changed behavior and unresolved findings using precise evidence. Preserve independent QA and invalidate affected proof on change. In the [earlier Prism Break benchmark](./prism-break-sprint-2-ticket-16-benchmark.md), #15 spent about 11h 41m waiting for recovery and #16 had five technical returns. A [focused evidence trial](./prism-break-ticket-21-evidence-reads.md) cleared one corrected finding in 18.7s and retained the broken control in 19s. These are separate historical runs, not projections for this company.
5. **Review the product.** Use the [existing demo feedback journey](../../../tests/CSweet.GameRoleWorkflow.Tests/PlayableDemoJourneyTests.cs) to deliver a verified build, controls, what changed and limitations. Keep “accept”, “request a change”, and “discuss a pivot” bound to the build the owner saw. Preserve their exact words. Route defects to rework, enhancements to the backlog and material changes to authority review. A technical setup milestone gets a progress note, not a playable invitation.
6. **Finish explicitly.** Use Producer `FinalProductPlanning.cs / ReconcileFinalProductAsync` to reconcile the approved source, open obligations, corrections and accepted deliveries. Surface a final build link, verification evidence, exceptions and the authorized completion decision. Distinguish accepted build, permission to publish and project closed. Do not infer closure from the last ticket or start another sprint after completion.

## Diagnostic tooling and rollout

**First deliverable** — Add “Why is this waiting?” to the project and each planning card. Extend [WorkstreamInspectionEndpoints.InspectAsync](../../../src/CSweet.Api/Core/WorkstreamInspectionEndpoints.cs) with an authorized projection of the last accepted transition, next expected transition, employee, blocker, exact decision or resource revision, next wake and elapsed time. Show a mismatch if a resolved dependency still leaves work waiting, or a planned sprint has no executable items. Distinguish missing evidence, queued work and an expired lease. Ready Epics must not count as executable capacity.

**Second deliverable** — Add a read-only diagnostic export alongside the inspector. Join delegation, project, accepted scope revision, board, Story, coordination attempts, decisions, personal work, outbox, claim, stage, candidate, validation and closure. Include event delivery and handled times, installed package versions at each attempt, model, usage coverage and reason codes. Reuse [InferenceSourceAttribution](../../../src/CSweet.Infrastructure/Analytics/InferenceSourceAttribution.cs), [WorkEfficiencyService](../../../src/CSweet.Infrastructure/Analytics/WorkEfficiencyService.cs) and [WorkFlowMetricsBuilder](../../../src/CSweet.Infrastructure/WorkManagement/WorkFlowMetricsBuilder.cs). Map authorized incident work to its project at invocation when unambiguous. Keep business-wide attention separate. Exclude raw prompts, message bodies, credentials and artifact contents by default. Export counts, stable references and bounded, paged history with coverage flags. This should work with the command-window host and require no Visual Studio session.

**Pilot acceptance criteria** — Proposed targets for comparable local runs. Establish baselines before enforcing them.

| Priority | Test or measure | Initial target |
|---|---|---|
| P0 · Producer and Headquarters | Admission recorded → original task available | p95 under 30s on a connected host, one accepted wake, zero unauthorized starts |
| P0 · Producer and Technical Director | Identical deterministic contract failure | Zero unchanged retries after classification, one compatible replacement after upgrade |
| P1 · Headquarters, SDK and Director | Same unresolved cause across replacement sessions | One current card, zero repeated owner prompts for unchanged facts, full audit retained |
| P1 · Analytics | Calls attributed to work, project or known business purpose | Under 5% unknown for the measured cohort, no guessed attribution |
| P1 · Producer and delivery team | Approval → first executable ticket → first lease → first playable build → final acceptance | Track p50/p95, missing milestones and completion rate together. Initial experiment aims to halve median approval-to-lease time without raising QA escapes, rework or owner effort. |

Replay the retained bad handoff and the two distinct admission decisions first. Compare the current and changed paths with identical approved scope and resources. Then run matched fresh companies with the same model and package matrix. Report participant time, dependency wait, ready-but-unclaimed time, service, review and recovery separately. Count overlapping waits only once on the critical path. Keep unfinished runs visible. A useful release gate is one continuous journey from delegated pitch through a real worker claim, a failed candidate, verified correction, owner feedback and final closure with a restart in the middle.

## Verification and limits

Read-only business inspection through signed-in Chrome, with no changes to live work, approvals, agents, models or deployment. Sources included the roster, owner chats with Evelyn and Marcus, Gabriel's sessions with Victor and Marcus, project inspection, board, sprint, personal tasks, inference, efficiency and activity. Event-level coverage includes Victor back to onboarding (1,995 entries at capture), the stated Producer sample plus follow-up and the Director interval above. This is not an exhaustive audit of every employee. Project inspection alone returned zero communications and 500 audit rows. Use the hub and paginated timelines as well. The exact running Headquarters build was not verified.

I ran `Category=AgentHarness` with isolated Release outputs on C-Sweet `decf0be1`, Producer `22a3367` (6.24.18), Technical Director `4721084` (6.15.42) and the local Director working tree (0.16.4, ahead of the 0.16.3 observed event). Local source and installed packages are separate evidence. The harness exercised scripted judgments. Live judgments in this report are observations from the existing Qwen run. No extra live model trials were submitted.

| Suite or scenario | Outcome |
|---|---|
| DeliveryWorkflow | 28 passed, including 8 leadership restart cases and 2 real Git integration → failed QA → reviewed repair → Done cases (`ReviewCorrectionRealIntegrationFailedQaReviewedReworkAndPassedQaReachDone`). |
| GameRoleWorkflow | 148 passed, 7 failed, 3 skipped. The skipped cases need a PostgreSQL test database, an integrated replay submission and a configured live browser-evidence trial respectively. |
| `Director_decision_wakes_the_original_planning_task_without_waiting_for_its_timer` | Both ordinary decision races passed. Neither exercises the recovered admission branch identified here. |
| `Fresh_team_starts_Sprint_1_and_engineer_claims_stack_setup_once_after_restart` | Both cases passed. |
| `Prism_Breaker_retained_planning_wait_avoids_repeat_advice_and_still_leases_ready_work` | One passed. Scripted comparison reduced advice and routing counts from three each to one each, preserving one engineer lease. |
| `Whole_story_ticket_is_refined_and_independent_authors_claim_parallel_work` and `Active_sprint_feedback_reaches_the_assigned_engineer_and_Marcus_delivers_the_revised_demo` | One passed each. These are separate journeys. |

**Failures to resolve before using the suite as a release gate**

* [NeonBreakerRecoveryTests](../../../tests/CSweet.GameRoleWorkflow.Tests/NeonBreakerRecoveryTests.cs) reached the active sprint, lease and reuse assertions. Its oversized ownership case then expected a paged snapshot. The tested Producer persists a pinned document under `game.review-document.v1`. Verify the correct revision, digest, size and restart reuse for the shipped representation. Retain a migration fixture for any supported former representation.
* [DeepSeekExecutionJourneyTests](../../../tests/CSweet.GameRoleWorkflow.Tests/DeepSeekExecutionJourneyTests.cs) failed three checks each for Adrian and Daniel. The compaction and eviction fixtures did not demonstrate those behaviors. Targeted reads reduced requests from 11 to 6 in each role, but serialized message characters fell by about 49% against a strict greater-than-50% requirement (362,121 → 185,355 and 348,976 → 178,185). The publication and validation checks ran first. Instrument actual context budget, tool-pair removal and fixed request overhead before changing thresholds. These scripted provider cases do not establish a live Qwen failure.

All seven failures reproduced on a focused second run of the same binaries.
