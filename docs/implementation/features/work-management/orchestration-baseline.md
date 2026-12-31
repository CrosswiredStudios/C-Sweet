# Orchestration baseline and regression gate

P0 preserves the starting behavior from the [reliability review](../../workflow-reliability-review-2026-12-28.md). Use the [implementation sequence](orchestration-refactoring-plan.md#10-implementation-sequence) to identify which assertions should change. A passing characterization test reproduces the observed defect. When the fix lands, keep the input and reverse only the affected defect expectation. Continue testing historical records separately from new admission rules.

## Run the gate

From the platform checkout run `./scripts/Test-OrchestrationBaseline.ps1`. Use `-GameDirectorRepositoryRoot` if the Director is outside the sibling checkout directory. Use `-RestoreSource` for an alternate local NuGet feed. The script requires .NET 10, the game workflow suite's sibling repositories, Git, Node and a Chromium installation that the test process can launch. A blocked browser is a failed run. Keep both developer implementations in the suite.

Each run creates a unique `artifacts/orchestration` directory containing test reports, the generated SDK project, its isolated template registry and the agent manifest inventory. The runner checks the exit code, test outcomes and minimum counts for required cases. It uses the public package in the new project, then explicit local SDK and contract references across the cross-repository build. Keep the raw files local. Test runs use disposable work and scripted judgment. No launch of Debug, company mutations, installations in a business or live inference are needed.

## Failure and control pairs

On December 29, 2026 the baseline at platform revision `d0c1d8bd` plus the new tests passed 508 distinct cases with zero failures or skips. That includes 7 generated starter tests, 452 platform cases and 49 cross-agent journeys. A separate repeat of 136 platform cases tagged `AgentHarness` passed. Those 136 are already in the platform total. The first sandbox attempt could not launch Chromium in either developer implementation. Both passed with browser startup available and identical assertions. All model decisions in the counted tests were deterministic.

| Starting point | Defect observed before refactoring | Control or release check | Owner |
|---|---|---|---|
| `Queue_publication` and `P2_retained_queue_and_unrelated_completed_score_review` | A queue with only an `other` exit is legal at publication. The server emits `ready`. Two fresh contexts lose the unrelated terminal transition. | Changing only the exit to `ready` advances both items without worker attempts. Retain the malformed historical run when publication is fixed. | P1 policy, P2 scheduler |
| `Independent_review_loop` | A bounded inspection detour hides an unlimited author and review cycle. | A bare unlimited cycle fails and a genuinely bounded return passes. | P1 policy |
| `Brick_review_submission_is_reconciled_once_after_host_restart` | Empty collections, empty strings and whitespace satisfy the old scoring proof check. | Missing evidence and a numeric item fail. A valid observation reaches exactly one review. Replay the real lease through two fresh hosts, complete through the inbox and inspect accepted events. | P1 contracts and runtime |
| `P3_audio_choice_can_be_attached_to_a_completed_items_unrelated_QA_reminder` | A fresh sound budget question from a manager can be shown on the failed personal reminder for completed keyboard QA. | The same question belongs on the actual release issue. Neither case answers it or alters completed QA. This is a synthetic reproduction of the #11 and #20 mismatch. | P3 decisions |
| `P5_all_active_plans_are_examined_across_two_pulses_without_a_pause` | The P0 probe missed the second business on successive pages until plan 1 was paused. | P5 visits the second business in the first page, then all 101 plans after a restart. Every plan stays active at its original revision. | P5 scheduling |
| `P7_scoring_file_ownership_from_prose` | A read-only mention and a longer filename both conflict with the reviewed target. | A declared shared writer conflicts, a distinct declaration succeeds and publication still rejects an out-of-scope edit. Re-read after the other task closes. | P7 planning and workspace |

## State, integrations and waits

The table maps the write paths used by the fixtures. The [ownership rules](orchestration-refactoring-plan.md#32-one-fact-one-writer) apply to replacement paths too.

| State | Writer and closure boundary | Outstanding condition and next check |
|---|---|---|
| Policy and assignment | `WorkOrchestrationService.SavePolicyRevisionAsync`, `PublishPolicyRevisionAsync`, `PreflightCoreAsync` and `StartAsync`. A running sprint keeps its original revision and assignment snapshot. | Invalid graph, unsupported proof, unstaffed stage or missing input. Recheck the exact revision and resource before admission. |
| Delegation, personal work and replies | `TrackedDelegationService`, `PersonalTodoService` and `AgentCoordinationService.RespondAsync`. An accepted reply wakes the originating participant. | Unavailable participant, incompatible reply, missing permission or stale decision. Re-read the original session, actor and authority. |
| Attempt, inbox and lease | `WorkOrchestrator` and `AgentWorkInbox.ClaimAsync` / `CompleteAsync`. Delivery acknowledgment and accepted stage output have separate receipts. | Permit, Office capacity, detached work, interrupted runtime, overdue lease or retry delay. Reconcile accepted effects first. |
| Source, build and evidence | Workspace broker, `WorkEvidenceOwnership`, Git provider and `ProjectPipelineWorker`. Keep one publication per operation and independent QA observations. | Repository lock, changed target, missing grant or source, failed dependency restore, pending build or missing evidence. Check the exact candidate and provider receipt. |
| Incident and decision | `ProjectHealthService` writes the report and attention projection. `ExecutiveDecisionService` records an authorized answer. | Resolve a specific prerequisite. A retired reminder cannot decide outstanding product scope. |
| Task, sprint and delivery | `WorkOrchestrator` advances stages. It and `WorkSprintService` can close sprints. `SprintAcceptance` and `WorkDeliveryService` reconcile candidates and corrections. | Outstanding verification, failed integration, returned finding, unanswered approval or scope change. A completed sprint can still leave obligations. |
| Project completion | `WorkstreamDeliveryCompletionService.CompleteAsync` and `WorkstreamManagedActionExecutor` use `WorkstreamDeliveryCompletionValidator`. | Verify the approved scope and final candidate on both routes. Deployment and external effects keep separate authority. |

## Reproducible inputs and coverage limits

Use an original brick-breaking project with scoring, paddle input, independent QA and a release sound decision. The starting controls include a new setup brief, an incompatible offline requirement, saved capacity holds, a returned plan, missed notifications, retained browser evidence and a verified release candidate. The two deterministic Sprint 3 cases use a reduced board with a completed scoring task, an open investigation and the same review handed to two different qualified developer implementations in separate runs. Each must preserve previous work, activate exactly one third sprint, estimate just the new work and lease it once. The retained release cases test independent acceptance separately.

Baseline package pins are SDK and Testing 5.74.0 and work contracts 5.31.0. The tested source manifests include Director 0.21.0, Producer 6.48.5, Technical Director 6.27.4, Engineer 4.17.1, Software Developer 2.16.1, QA 5.19.1, Chief of Staff 2.22.0, Game Designer 3.3.2, Creative Director 4.3.2 and Accessibility Designer 3.2.2. The machine-readable matrix records offered operations, requested access and manifest digests. It describes the test team. A deployment comparison must read the target business's actual installations, current grants and provider bindings again.

At P0 the starter exercised its declared action and rejected an unsupported action. It inherited a blocked coordination callback. The P1 tests below cover first contact with an independently built consumer.

For later trials preserve the [historical Prism Break observations](../../run-reviews/qwen-games-prism-break-30eabad9-2026-12-26.md) separately from synthetic results. The original return had 19 findings and a first lease on #27. This gate cannot certify closure of that full set, production throughput or autonomous model judgment. Use the [registered trial matrix](orchestration-refactoring-plan.md#123-trial-matrix-and-evidence) for the live comparison. Freeze model revisions, authorized inputs, time and cost ceilings, hidden checks and a disposable deployment target before counting live trials. The baseline has zero external model budget and no production target.

### Deterministic trial register

The test methods own these fixtures and assertions. The assertions stay outside agent inputs. Each variant starts in its own disposable environment. Keep the production retry limits and reject missing or skipped variants. No case can substitute a scripted answer for a live trial.

| Work requested | Input and interruption | Check after the callback |
|---|---|---|
| Staff and start an original browser brick game | `FreshTeamSprintJourneyTests` with a fresh brief or an incompatible provider | Follow the actual handoff to the first worker lease. Stop the incompatible handoff without scheduling the affected task. |
| Revisit a saved scheduling decision | [Saved hold](../../../../tests/CSweet.GameRoleWorkflow.Tests/QwenSavedHoldTests.cs) and `qwen-saved-capacity-hold.json`. Vary approval, pause, review, invalid preflight and replacement during preflight. | Only current, eligible work can start. No decision is silently overruled. |
| Address a returned plan | [Sprint 3 revision](../../../../tests/CSweet.GameRoleWorkflow.Tests/CorrectionRevisionJourneyTests.cs) with a finished scoring task and an open investigation | Check the original task, assignment, sprint and new lease identity with each developer. |
| Resume a browser verification | [Author recovery](../../../../tests/CSweet.GameRoleWorkflow.Tests/BrowserRecordRecoveryJourneyTests.cs) after an upgrade or an integration conflict | Keep earlier evidence, verify both targets and hand the candidate to review once after restart. |
| Verify the retained correction | [Independent QA](../../../../tests/CSweet.GameRoleWorkflow.Tests/RetainedCorrectionJourneyTests.cs) with revocation, missing evidence, outdated commits or an interrupted finalization | Confirm that only an eligible candidate proceeds and no duplicate acceptance occurs. |

## P1 policy checks

The [policy validator](../../../../src/CSweet.Infrastructure/WorkManagement/WorkOrchestrationPolicyValidator.cs) now checks the exits emitted by queues and manager decisions. Terminal stages must have no exits. The same rules apply when registering a workstream profile, saving, publishing and starting work. Removing every transition with a traversal limit must leave a graph without cycles. A failure reports a specific path. The small-graph test compares 729 combinations with a separate check. These are iterations in a single test.

Managers have two read-only checks under `/api/organizations/{organizationId}/work/boards/{boardId}/orchestration`.

| Request | Result |
|---|---|
| `POST /policy/preview` with the save request | Returns `isValid`, structured `errors` and a `definition` for valid proposals. Its fingerprint, schema version, stage outcomes and execution requirements can be compared with the audited revision. Saving and publishing repeat validation. |
| `GET /policy/audit` | Reports the published revision and up to 25 open sprint executions, including pauses and pending acceptance. Pass `nextAfterExecutionId` as `afterExecutionId` for the next page. The result includes validation errors for each distinct revision in scope, even if a new revision superseded it. An unresolved reference returns `policy.missing_revision`. |

The [queued assignment regression](../../../../tests/CSweet.UnitTests/WorkDispatchRecoveryTests.AssignedTasks.cs) verifies rejection before dispatch, then publishes a corrected revision in the isolated board. Replaying start produces one attempt and one claim. The previous revision remains intact. An audit never rewrites a running sprint, transfers a pin or adds an attempt. The P2 tests below cover malformed stages on retained revisions.

### Verification on December 29, 2026

Before the production change, the stricter assertions in `Queue_publication`, `Independent_review_loop` and `Queue_policy_rejects_unrunnable_exits_before_dispatch_and_leases_the_repaired_task_once` all failed. All three passed after the change. No test in the two complete runs below failed or skipped.

| Local run under `artifacts/orchestration` | Starter | Platform | Cross-agent | Distinct total | Tagged `AgentHarness` subset |
|---|---:|---:|---:|---:|---:|
| P0 · `e7cff6cf49aa4947a4b3ef6e0fea1ae9` | 7 | 452 | 49 | 508 | 185 |
| P1 policy checks · `14aa93cd655f4704942fc57e6fb8898c` | 7 | 493 | 49 | 549 | 186 |

All P0 cases were present on rerun, accounting for the corrected expected result in the detour case. The two manifest inventories matched byte for byte. The targeted rerun of 137 tagged platform cases is part of the 549. A separate 11 cases in `ProfileArtifactMetadataTests` and `ProjectIntakeMigrationTests` passed outside that total.

| Harness method | P1 cases | Observed result |
|---|---:|---|
| `Queue_policy_rejects_unrunnable_exits_before_dispatch_and_leases_the_repaired_task_once` | 1 | No work issued for the malformed policy. One lease on the replacement. |
| `Returned_plan_starts_third_sprint_and_leases_only_new_work_once` | 2 | Each developer kept the completed task and leased the new task once. Test durations were 2.59 and 2.24 seconds at baseline, then 2.51 and 2.14 seconds. These are harness timings only. |
| `Browser_target_upgrade_resumes_attempt_two_once_and_hands_both_receipts_to_review` | 2 | Both developer implementations resumed the retained attempt with browser evidence. |
| `Existing_integration_conflict_recovers_once_after_restart_and_returns_verified_candidate` | 2 | Both implementations returned a verified candidate after the restart. |
| `Brick_review_submission_is_reconciled_once_after_host_restart` | 6 | Each accepted result reached one review across redelivery. The three empty or blank proof cases still reached review. |

The first increment covered graph admission and inspection. The empty-proof results above describe that intermediate build.

### P1 proof, authority and cooperation

The shared packages are WorkManagement.Contracts 5.32.0, Agent.SDK 5.75.0 and Agent.Testing 5.75.0. The QA verification target is 5.19.2. A package version in a project file does not prove which assembly executed. The runners compare the DLL metadata to the platform pins and the corresponding agent manifests before crediting results.

- `WorkOrchestrationPolicyValidator.Analyze` sorts stages and exits before hashing the rules with the schema version. Exact schema text is significant. The audit reads the original pins, including superseded policies. It leaves every running assignment intact. `TrustedActionCatalog` registers platform executors with their legal outcomes. New actions must register an implementation, a success outcome and any alternatives.
- `WorkSchema` checks both schema definitions and submitted data. Unknown constraints fail even on unused properties. Required evidence rejects missing, empty and blank values. The SDK validates against the contract on the assigned task. `CorrectTaskResultAsync` has at most one opportunity to repair the representation. It has no authority to execute the work again. The inbox independently reads the protected assignment and checks the response, including results from older clients. The scheduler checks the pinned policy at acceptance. Verification and compute receipts keep their specialized validation paths.
- `WorkArtifactProof` checks the candidate against the retained task, employee, installation, team, project, revision and actual content digest before review. Submission of a well-formed reference alone cannot advance the task. The author owns the candidate. The reviewer does not rewrite it.
- `TeamOfferProjection` shows versioned offers separately from outbound permissions. `TeamDiscovery` reads one roster revision and reports eligibility gaps. A missing or revoked execution grant is a staffing problem. Review the selected installation or reassign the stage. The scheduler rechecks eligibility before creating an attempt. A permission hold preserves the original task and attempt budget. Rechecking after restored authority does not authorize a second execution.
- The generated specialist and `samples/FirstContact` compile separately against packages. Only the test host loads the specialist. The requester submits its own question through the SDK. A simulated roster puts an incompatible peer first. The recipient processes the same turn with two new hosts. One response identity is accepted. Missing permission and unavailable runtime produce zero requests. This covers the package portion of T11. Real installation, notification loss, lease fencing and multi-model trials remain separate gates.

### Live verification

After the deterministic baseline and Release builds for the SDK and QA test projects, use [Test-OrchestrationLive.ps1](../../../../scripts/Test-OrchestrationLive.ps1) with `-ModelUrl`, `-Model` and `-PlanningInput`. Use only a server authorized to receive the saved planning inputs. Keep the snapshot and generated reports out of source control. The runner checks the model list, shared package versions and the manifests for QA, Producer, Technical Director, Engineer and Software Developer. Each suite runs in a separate process. Every selected live judgment requires model inference.

To audit a saved run offline, pass `-VerifyReports <run-directory>` to the same script. It checks all three TRX files, including exact test names, unique test and execution identities, assembly names and both developer variants. Missing, skipped, failed and duplicated results fail the check. This mode checks coverage only. It cannot establish which model answered, prove the source revision or replace a fresh run after changes.

| Suite | Cases | What the live decision covers |
| --- | ---: | --- |
| SDK | 4 | Review of focused measurements and continuous journeys, grouping correction work, distinguishing a status inquiry from planning |
| QA | 4 | Eight clean checkout obligations, development launch, correction strength and selection of the record runner |
| Workflow | 6 | Third sprint from a returned plan, routing a software report with and without a hold, tooling review and two integration repairs |

The live runs use production callbacks for the selected judgments. The harness supplies controlled company state, tools and transport where the scenario requires them. A successful planning case proves the new lease and preservation of completed work in the isolated replay. It does not certify a complete company run or change the live business. The P1 verification record below covers the prerequisite for P2.

### Verification record for the P1 candidate

The isolated December 29 run `b7c9a0e7d94744aa815ccded103e4033` repeated the same cases as `340e792118c8457fa58d7050885df0ac` after the QA change. It generated nine passing starter tests and three passing independent first-contact cases. The platform suite passed 546 cases including 150 confirmed with a separate `Category=AgentHarness` filter. All 49 cross-agent cases passed. The baseline total was 607 with zero skips. Counts below are subsets.

| Test | Passed | Durable outcome |
| --- | ---: | --- |
| `Queue_policy_rejects_unrunnable_exits_before_dispatch_and_leases_the_repaired_task_once` | 1 | Preview and save agree. Incompatible pins and absent grants prevent pickup. The corrected policy produced one lease. Its audited fingerprint matched the preview. |
| `Audit_pages_retained_pins_without_changing_work_or_disclosing_foreign_graphs` | 2 | Both SQLite pages retain old pins and exclude foreign definitions. |
| `Unsupported_nested_constraints_prevent_a_publishable_definition` | 2 | Nested unsupported constraints fail before publication. |
| `TrustedMergeOutputSurvivesPersistenceAndScopedBrokerRead` | 3 | Completed, blocked and failed merge receipts survive a fresh scoped read. |
| `Brick_review_submission_is_reconciled_once_after_host_restart` | 6 | The valid observation reaches review once. Five invalid submissions cannot advance, including compatibility submissions that omit the local check. |
| `Brick_review_repairs_only_the_result_once_within_the_attempt` | 2 | One callback and one correction. Only the valid repair advances. |
| `Brick_document_requires_current_scoped_proof_before_review` | 8 | Only the current candidate with the correct author, scope and content reaches review. |
| `Brick_review_rechecks_execution_permission_before_dispatch_and_resumes_once` | 3 | Invalid offers or permissions hold across two restarts with zero attempts. Restoring authority yields one attempt and one review. |
| `Returned_plan_starts_third_sprint_and_leases_only_new_work_once` | 2 | Both developer implementations preserved completed work and received one new first-attempt lease with a result contract. |
| `Browser_target_upgrade_resumes_attempt_two_once_and_hands_both_receipts_to_review` | 2 | Both implementations retained the earlier work and passed the resulting evidence to review. |
| `Existing_integration_conflict_recovers_once_after_restart_and_returns_verified_candidate` | 2 | Both repairs satisfied the contract on the actual lease and reached independent review. |

Separate package suites passed 126 contract tests, 1,111 deterministic SDK tests (81 tagged harness cases) and 275 deterministic QA tests (54 tagged harness cases). The seven reports contain 2,119 passing non-live cases, excluding repeat counts from filtered runs. The browser record test used Chrome and Playwright. The generated agent self-test, QA self-test, Linux bundle verification and package-only API build passed. The compiler crashed during earlier builds. The successful isolated platform build used restricted CPU affinity with optional analyzers disabled. NuGet reported the existing preview dependency on the QA shell package.

### Live repeatability and regression evidence

An earlier run mixed SDK 5.70.0 into the standalone QA checks and failed the eight-obligation audit. The runner also detected a stale QA assembly in the workflow suite. After rebuilding and restoring inference, run `live-92701087a056474a998e9e9776c897df` passed all 14 checks. Repeating the full run in `live-3d95b0fe86bd4ad98f2abaa5560291a4` exposed an intermittent failure in `VerificationDeliveryTests.Live_QA_selects_the_committed_record_runner`. It passed only once in three further isolated trials. The five-turn selection limit belongs to the test. The failure showed that the model was spending turns on conflicting planning instructions.

`GameQaHarness.CreateOptions` now selects the tools and instructions together. Source-backed standalone artifact assignments have an approved plan, a working note and a durable journal. They no longer ask for another plan or offer a separate to-do list. Ordinary QA work keeps its planning tools. The entry point inspection, source identity, evidence validation and independent review requirements are unchanged.

All three deterministic record-delivery cases detected the old tool list and passed with the new one. They cover lost submission, rejected capture and mismatched content. Five consecutive fresh live trials selected the committed verifier within the original limit. In this scenario the model chooses the tools, then a fixture supplies the report and audit reply. The agent records the full seven checks, verifies the submitted revision and replays delivery across restarts with one artifact, one submission, one readback and one comment.

### P1 verification result

Both runs below used `muse-glimmer-1.5` after the QA change. The standalone and workflow copies of QA 5.19.2 matched byte for byte. The live workflow also loaded Producer 6.48.5, Technical Director 6.27.4, Engineer 4.17.1 and Software Developer 2.16.1. The two runs had identical case names and distinct execution IDs. No cases were skipped.

| Run under `artifacts/orchestration` | QA | SDK | Workflow | Sprint 3 replay |
| --- | ---: | ---: | ---: | --- |
| `live-0482de6fef2442a8bb2ad4fae7cb785d` | 4/4 | 4/4 | 6/6 | 23.7 seconds, first attempt |
| `live-7c1639adac264211b30cdbbbec339079` | 4/4 | 4/4 | 6/6 | 20.0 seconds, first attempt |

In both runs, `Live_returned_plan_starts_third_sprint_and_leases_only_new_work` retained 24 board records and 19 findings. The producer published the revision, Sprint 3 became active and the engineer claimed the single new executable task with the pinned result contract. Replay required no additional planning calls. Both developer implementations also verified both integration targets and resubmitted. These timings measure isolated scenarios with controlled inputs and platform services. Surrounding fixture decisions remain scripted. No live company state was changed.

The two live archives passed offline validation. Separate controls failed as intended for missing and skipped results, a duplicate developer variant, a mismatched assembly and a reused execution identity. The earlier failure remains recorded above. The live checks and baseline satisfy the P1 harness gate.

### Deployment order

Verification used local packages and isolated production agent builds. Publish WorkManagement.Contracts 5.32.0 first, then Agent.SDK and Agent.Testing 5.75.0. Rebuild and restart Headquarters in Visual Studio once the dependencies are available. Deploy the published QA 5.19.2 release through Installed Agents. These checks do not publish packages, update installations or require a fresh business.

## P2 · Isolating sprint transitions

`WorkOrchestrator.PulseAsync` pages active executions and `CandidatesAsync` reads at most 64 candidate IDs at a time for each reconciliation pass. Discovery grants no authority. `TryStepAsync` starts with a fresh EF identity map in the scope shared with the inbox and action executors. It checks the active execution, policy, item, stage and traversal. On PostgreSQL, a scheduler claims the item before reading its cursor. The claim spans provider work without holding a database transaction open. A competing scheduler leaves a busy item to its current worker. A failed transaction loses its tracked objects before the next item runs.

Recovery, attempt acceptance, queue and terminal transitions, trusted actions, readiness and dispatch have separate save boundaries. The inbox retains its dispatch transaction. Capacity is checked again immediately before reservation under a PostgreSQL transaction lock. The final sprint join re-reads current work under its own lock, rechecks delivery acceptance and saves completion, snapshot and wakes together. The execution revision protects these writes against concurrent edits. Existing manager approvals, activation and replanning stay atomic.

### Faults and waits

`RecordFaultAsync` discards the failed unit and checks that the recorded cursor still matches. It writes `stage.faulted` with a diagnostic ID, the board manager, policy pin, task revision and attempt context. Where a stage exists, the existing authorized notification path routes the incident. The operator log carries the exception. The ticket carries a short explanation. A faulted stage is excluded from automatic retries. Provider or storage interruptions log an operational failure and preserve the last committed cursor for a later pass. A completed predecessor stays committed if its dependent fails at dispatch.

`RefreshPrerequisitesAsync` names the outstanding tickets and keeps waiting work out of dispatch. Only completed prerequisites release a wait. Failure or cancellation calls for a manager to replace the prerequisite, change scope or cancel the affected work. A dependent wait does not create another incident.

### Repairing the retained queue defect

Use the board orchestration API under `/api/organizations/{organizationId}/work/boards/{boardId}/orchestration`. The assigned manager can inspect `GET /policy/audit` for the execution, its current revision and the pinned policy. Saving and publishing a valid revision alone leaves ongoing work unchanged.

After reviewing the correction, the manager can call `POST /executions/{executionId}/repair-queue` with `pinnedRevisionId`, `publishedRevisionId` and `executionRevision`. `WorkOrchestrationService.RepairRetainedQueueAsync` checks the board, manager, active pin and current publication. The permitted change corrects a single outgoing outcome per affected queue to `ready` while retaining the destination and traversal bound. All stages, other edges, concurrency limits and retry budgets must agree. The repair applies only to faulted queues with no attempts. A conflicting change requires a new review. Replaying the same approved request returns the original receipt. The scheduler takes over on the next pulse. No business data migration or new agent release is required for P2.

### Running the P2 checks

- Use `Test-OrchestrationBaseline.ps1 -IncludePostgres` with the same local package feed and checkout roots as P1. Set `CSWEET_P2_DATABASE` to a disposable loopback PostgreSQL server that allows database creation. The test creates and removes its own unique database. Without that switch the portable run omits PostgreSQL and cannot establish the two-host guarantee.
- `OrchestrationIsolationPostgresTests` installs a deferred PostgreSQL trigger that raises a commit failure once. The test requires that precise failure, verifies rollback of the failed item's refresh, checks the sibling's committed refresh and races two new connections through recovery and replay.
- `Test-OrchestrationLive.ps1` requires 15 cases. The original 14 stay in the suite. `Live_returned_plan_isolates_a_retained_queue_during_pickup` adds an invalid historical cursor, an independent score review and its own waiting control in the isolated fixture before pickup. The logger accepts one expected failure only for that specific queue and step. All other errors fail the test. The scheduler must save the fault, retain the named wait, finish the independent item and give the developer one real lease for the producer's task across replay. Use `-VerifyReports <directory> -P1Archive` only for historical 14-case archives.

### P2 verification on December 29, 2026

The first complete deterministic run passed 612 cases in `f3a38769243d44eabfa207914feb8396`. Expanding coverage to 15 more suites exposed 30 failing tests among 179 additional cases. The old fixtures omitted worker grants or artifact team scope, called a private reconciliation method or asserted against an earlier EF object after a fresh read. These cases now use the required authority, the public scheduler entry point and persisted results. All 179 passed separately. The baseline now includes them.

| Regression | Cases | Observed result |
| --- | ---: | --- |
| `P2_retained_queue_and_unrelated_completed_score_review` | 2 | The valid queue advances. The retained bad exit produces one fault across two passes, no attempt, a named wait and one unrelated completion. The repair rejects an unauthorized caller, stale revision and changed concurrency limit. Approved repair plus replay yields one receipt, one released wait and a completed sprint. |
| `P2_stopped_prerequisite_holds_only_its_dependents_across_pages` | 2 | A cancelled or failed prerequisite keeps its dependents waiting across page boundaries. Other work continues. |
| `Terminal_completion_is_durable_even_when_a_dependent_dispatch_fails` | 1 | The missing installation blocks the dependent. Its predecessor stays complete and the fault ID survives replay. |
| `P2_rollback_keeps_the_sibling_and_two_hosts_close_the_recovered_sprint_only_once` | 1 | A genuine commit failure leaves one item pending and its sibling complete. Two competing schedulers recover once and emit one completion event, snapshot and refresh. Also passed three independent repetitions. |
| `P2_returned_plan_leases_beside_a_retained_fault` | 2 | The production producer and each of two developer implementations use the same contract. Each replay keeps one accepted work ID, one isolated fault and zero attempts on the three retained controls. |
| `Live_returned_plan_isolates_a_retained_queue_during_pickup` | 1 per live run | The producer acts on the saved project history. The developer leases only the new work on attempt one. The test rechecks the fault, independent completion, named wait and work ID after another scheduler pass. |

The first database test did not reliably inject the rollback. Requiring the injected error at commit exposed a race in which competing schedulers could both write a refresh before the execution revision check. The item claim now precedes the cursor read. A separate lock serializes closure. A database outage still requires restoration of the database service before a worker can persist progress.

An early concurrent build could not replace a DLL held by the Windows test runner. `Test-OrchestrationLive.ps1` now takes private copies before inference, records C-Sweet assembly hashes and verifies the copies on completion and offline review. The verifier rejected a missing test assembly, a changed inventory and the failed QA report. Reports from before snapshots are identified as report-only checks.

### Live evidence and test boundaries

Each run uses the approved model `muse-glimmer-1.5` and the production agent code in an isolated harness. The SDK and QA decisions described in P1 still run live. The workflow suite adds the seventh case above. The harness supplies the board, the malformed historical cursor, service responses and browser measurements. It scripts setup and tool sequences where necessary to reach the judgment under test. No live business, installation or project record is changed. A lease demonstrates pickup. This check does not run an entire sprint through delivery.

The first run `live-99d76ea407f4460ea0ed3aa537edd1a9` passed 15 of 15. The repeat `live-12bf64b018b7472896b36be3e8866b9b` passed 14 of 15. In `Live_independent_audit_checks_all_eight_clean_checkout_obligations`, QA challenged a synthetic checkout claiming zero tracked files and a placeholder lock hash. The fixture now includes its setup inputs, hashes the archived files and passes through the candidate identity. It checks the resulting receipt and surfaces unexpected follow-up requests outside the agent error boundary. The browser remains simulated in this audit. The live reviewer, criteria, validation and retry limits are unchanged. The five deterministic launch cases and the full 275-case non-live QA suite passed. QA 5.19.2 passed its self-test, package build and Linux bundle verification.

### Final P2 runs

- The expanded baseline `cd365c41e43c4227a9c67fa4ef3a9a1d` passed 791 of 791 with no skips. The total comprises 9 starter, 3 independent consumer, 728 platform including PostgreSQL and 51 cross-agent cases. Comparing platform test names confirmed that the expanded run retained all earlier cases.
- The two consecutive live runs below passed after the fixture correction. Offline review checked 62 assembly hashes and all 15 test identities in each. A rebuild between runs changed only the workflow and unit test assemblies in this inventory. All production assemblies matched across runs. The QA and SDK suites used local packages, and the workflow suite used sibling SDK project builds. The latter differed in file hash. The compiled method bodies matched in all 18,235 SDK and 253 testing methods checked.

| Run under `artifacts/orchestration` | QA | SDK | Workflow | Sprint 3 control | Sprint 3 with retained fault |
| --- | ---: | ---: | ---: | ---: | ---: |
| `live-28574492990e481b8ff84bdc19b269f3` | 4/4 | 4/4 | 7/7 | 22.9 s | 48.3 s |
| `live-ab74846855404cee9e069d7a1ae3f0c8` | 4/4 | 4/4 | 7/7 | 22.4 s | 36.9 s |

Both planning paths in both runs retained 24 records and 19 findings. Each reached one lease for the new bottom-plane change on attempt one. Durations include inference and are observations from the harness, not scheduler benchmarks.

### Build and rollout

The isolated Headquarters Release build succeeded with `UseLocalCSweetAgentSdk=false` and `UseLocalCSweetWorkManagementContracts=false`. The API assets file confirmed package resolution for Agent.SDK 5.75.0 and WorkManagement.Contracts 5.32.0. Verification used restricted CPU affinity with optional analyzers disabled. The existing nullable warning in `BuildPackageRestore.cs` remains. QA packaging retained the preview shell dependency warning.

P2 needs a Headquarters rebuild and restart to affect a running company. It adds no database migration or new production agent version. The QA edits in P2 are harness-only. Follow the P1 deployment order above for any pending package publications and the QA update through Installed Agents. No release or installation was performed by this verification.

## P3 · Decision integrity

### Scope and recovery

- `ProjectHealthService.CurrentIncidentStateAsync` follows the affected operation and its explicit source references. Project history outside that evidence chain cannot create a question or change its fingerprint. `DecisionTargetAsync` supplies one current prerequisite, source revision, permitted effect and any required respondent. A named human request and a clarification about the blocked work use this path. Native approval and dependency requests keep their own answer paths.
- SDK `ManagerIncidentCoordinator.BindReport` attaches the current target to the agent’s judgment. The model sees the requirement and decides whether to ask and how to explain the options. Headquarters independently checks the link, evidence, assignments and active grants. A missing or inconsistent link produces a status for the manager. A direction alone gives no new rights to spend money, approve work or execute an operation.
- `WorkItemMutationEngine.RetireCompletionTrackersAsync` acts only on explicit completion observers. It checks the organization, board, workstream and completed source. It records the source revision and an audit event without changing the completed work. Claimed work, independent checks and ambiguous reminders retain their own assignments. `ReviewReminderAsync` routes missing linkage to the accountable manager. A shared title or ticket number never closes work.
- `IncidentRequiresOwnerInputAsync` and `ExecutiveDecisionService.CurrentIncidentDecisionAsync` protect delivery, inbox, overview and answers. A stale incident menu cannot become a standalone question while the overview refreshes. The client disables stale submissions. The platform withdraws obsolete pending choices and dismisses the associated action notification. Saved answers retain their original disposition.
- `ReadResolutionAsync` and `UpdatePresentationAsync` check the authenticated turn, reporter and current prerequisite. A delayed report cannot reopen an answered question on unchanged evidence. A separate follow-up must still belong to that manager, turn and project to record further progress. The initial reply remains replayable while current. Recovery stays open until the source actually clears.
- Existing reports from the old evidence policy require fresh assessment. Old clients without the new binding cannot publish an owner action. Install the matching manager releases promptly after Headquarters. There is no data migration or manual task reset. Avoid interpreting a suppressed reminder as successful verification.

### Verification boundaries

`IncidentScopeJourneyTests.cs` exercises both production implementations through `AgentTestHost`. The deterministic theory `P3_manager_binds_only_the_reserved_direction_and_replays_once` deliberately submits the wrong audio judgment on both reminders. The live cases `Live_producer_separates_reminders_from_the_release_decision` and `Live_director_separates_reminders_from_the_release_decision` check the model’s raw classification before SDK fallback. The isolated board has completed keyboard work (#11), an unmatched cleanup reminder (#17), a release budget decision (#20) and unrelated history. The simulated owner chooses to keep the existing budget. These trials do not commit funds, modify a running company or finish the entire sprint.

The first P3 live run (`live-86beb9e29b0e4acbacbd9de19e5aca78`) passed 16 of 17. The QA verifier-selection trial rejected a compound shell inspection. Both file tools and the general shell had advertised inspection. QA now directs directory and file inspection to read-only tools and reserves the general command for separate checks. The command allowlist, verifier checks and turn budget are unchanged. Run `live-f2edcc57411c4ca69697aaf69523d0d0` then passed 17 of 17 through the authenticated manager turn. The final gate extends this through the manager’s saved result and redelivery.

### Final P3 runs

The deterministic gate in `artifacts/orchestration/b86febff0c90465aa0133e7c5bdc526c` passed 815 of 815 with no skips. The counts are 9 starter tests, 3 independent first-contact checks, 748 platform tests and 55 agent journeys. Both manager implementations passed the deterministic restart test. Each accepted three separate reports, produced one valid human choice, started one turn for the right manager and saved one reply. Redelivery on a new host produced no duplicate inference, action or turn.

Both live runs used `muse-glimmer-1.5`. Offline verification checked all 17 test identities, zero skips and 62 matching C-Sweet assembly hashes per run. Times include model calls.

| Directory under `artifacts/orchestration` | QA | SDK | Workflows | Producer | Director | Sprint 3 control | Sprint 3 with retained fault |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `live-38f8b517f49846078f6d86107bdfa8c3` | 4/4 | 4/4 | 9/9 | 5.1 s | 6.8 s | 23.9 s | 40.3 s |
| `live-5a6dd66649854aea8990b7643937075b` | 4/4 | 4/4 | 9/9 | 4.8 s | 7.1 s | 18.9 s | 38.8 s |

Both Sprint 3 scenarios reached one first-attempt lease for new work in each run, preserving 24 records and 19 findings. The two manager cases exercised eight live judgments per run, covering two reminders, the genuine requirement and the authenticated reply for each manager. Every persisted reply matched the actual model response.

### P3 release checks

- The P0 audio reproduction is now `P3_audio_choice_belongs_only_to_the_release_prerequisite`. Its two controls distinguish an unrelated reminder from the release task. The first pre-fix run failed one of two. The suite also checks two independent questions, withdrawal, authority loss, a status change before application and redelivery of a previously answered question. The three `ProjectHealthPostgresTests` cases include transaction rollback, concurrent answers and scoped evidence.
- SDK tests passed 1,111 cases plus two HelloAgent cases. Four model checks deferred in that invocation ran separately in the live gate. The individual production agent suites passed 1,924 cases. Five deferred live methods expanded to ten passing cases across Producer, Director and Chief of Staff. The Producer reviewed an artifact exported by a fresh isolated QA replay. A separate Chrome startup timeout cleared on rerunning the full 275-case QA suite with more CPU capacity.
- All six agent manifests, package versions, self-tests, Linux bundles and release notes were checked. Both SDK package versions and cache hashes were checked against the locally packed files. The API assets file resolved `CSweet.Agent.SDK` 5.76.0 and `CSweet.WorkManagement.Contracts` 5.32.0 from packages with sibling references disabled. The API build passed with one existing nullable warning in `BuildPackageRestore.cs`. QA packaging retained NU5104 for the preview shell dependency. Platform compilation used bounded CPU affinity and optional analyzers disabled.
- To reproduce, build the SDK and affected agents in Release, then run `Test-OrchestrationBaseline.ps1 -IncludePostgres` with a disposable PostgreSQL endpoint in `CSWEET_P2_DATABASE`. Run `Test-OrchestrationLive.ps1` with `-PlanningInput`, `-ModelUrl` and `-Model` for the approved isolated setup. Both scripts take `-GameDirectorRepositoryRoot` for a Director checkout outside the sibling directory. Use `-VerifyReports` with the saved live directory for offline verification. For historical runs add `-P1Archive` or `-P2Archive` as appropriate.
- The live gate exercises the specific decisions documented in P1 and P2 plus classification and reply generation for both P3 managers. Fixtures provide the workspace, services, test board, owner answer and the tool observations specified in those trials. Production inference supplies the judgments under test. A manager’s stored response proves receipt and handling of direction. The integration does not interpret prose as evidence of completed delivery or payment.

### P3 deployment order

Use published WorkManagement.Contracts 5.32.0, then SDK and Testing 5.76.0. Rebuild and restart Headquarters from Visual Studio once those packages are available. Publish verified agent releases and apply the applicable updates through Installed Agents. QA 5.19.2 includes the unreleased earlier phases.

| Agent | Version |
| --- | --- |
| Video Game Producer | 6.48.6 |
| Video Game Director | 0.21.1 |
| Chief of Staff | 2.22.1 |
| Video Game QA | 5.19.2 |
| Software Product Manager | 4.4.1 |
| RealtyLeadsAI Acquisitions Manager | 0.1.3 |

Only install updates for agents in use. All verification here was local to the harness and package output. No publishing, live installation or change to company data was performed.

## P4 · Recovery and receipts

The nine repositories through P3 were merged and their builds published. The Headquarters image workflow passed once NuGet served all three dependencies. Deployment to a local company is separate.

### What a recovery read can establish

- A project manager or the assigned employee can call `PlatformCapabilityClient.ReadStageRecoveryAsync` with a task or delivery execution ID and the exact current stage ID. Headquarters checks organization, project, active assignment, board visibility and capability grants. A stale traversal or unrelated item is rejected. The SDK rejects an old host that returned unrelated or missing stage facts.
- `WorkOperationFacts` distinguishes a receipt from an intent, a current provider operation from a timer, and a known failure from an unknown response. The operation key identifies a stage occurrence and its inputs. The basis also reflects current authority, assignment, attempts and observed result. A read cannot release a hold, renew a lease or spend a retry.
- Use `AttemptsUsed` and `MaximumAttempts` from the owning policy. An absent maximum means this observation does not specify a limit. The caller cannot infer unlimited retries. A prerequisite wait leaves the existing work budget intact.
- For a denied document read, the personal investigation refers to the underlying stage. Its recovery event is evidence that the platform responded. A confirmation additionally requires the worker's authenticated read of the pinned revision inside the successful successor attempt. The original decision is retained.

### Restart boundaries

| Interruption | What the next host checks |
| --- | --- |
| Git inspection, checkpoint, publication or review lock | `LastBusyCallAsync` verifies the broker's typed outcome, authenticated start, lease, runtime and target. Current grants, retained source and remaining attempts still apply. The compatibility path for old audits remains limited to previous diagnostic forms. |
| Publication | `WorkspacePublicationJournal` records intent and a unique send claim. A prepared intent can resume. A proven pre-write lock releases the send claim. Core saves the provider response before replying. A local projection or cleanup failure can then reuse that response. A send without confirmation stays suspended pending independent reconciliation. |
| Office and build waits | `OperationReconciliation` reads exact operations in their current environment generation. The scheduler rereads the existing wait when a result arrives or a timer expires. It rechecks candidate, recipe, provider, build outputs and provenance before continuing. Unknown results cannot be treated as successful builds or product defects. |
| Replacement and revoked permission | An old lease cannot consume the new assignment. Replacement, inventory, approved dependency scope and authority are checked against current records. Expired or revoked access stays stopped. |

A receipt concerns its own operation only. Successful compilation grants no QA verdict. In particular, an uncertain provider result may require an operator to inspect the external system if no authenticated confirmation survived. Never clear the journal to force a replay.

### Regression coverage

Run `scripts/Test-OrchestrationBaseline.ps1 -IncludePostgres` with the isolated database, package feed and Director checkout described above. It includes `AgentDeliveryJourneyTests` for Office capacity, approved restores, worker replacement, software holds and the real Git review and QA loop. The production Game Designer journey checks lost access and proof of the next read. Both developer implementations must keep one logical repair across repeated wakeups and reach independent review with the two validation records.

Run `scripts/Test-OrchestrationLive.ps1` against the approved inference endpoint and saved planning inputs. P4 adds the second checkout interruption and the final authorized QA lease. To verify a historical seventeen-case archive use `-VerifyReports <directory> -P3Archive`. Archive flags are disallowed on a fresh run.

### Building the QA compatibility run

The published QA project keeps its own release pins. Its standalone test project can resolve those older packages even when a sibling root is supplied. To test a candidate, pack Contracts, SDK and Testing into the isolated feed, then supply its NuGet configuration with the following test-only import. The platform live script independently validates the resolved versions in the three output directories and freezes the assemblies before inference.

```powershell
dotnet test ../CSweet.Agent.QA.VideoGame/tests/CSweet.Agent.QA.VideoGame.Tests -c Release `
    "-p:RestoreConfigFile=$candidateConfig" `
    "-p:CustomAfterMicrosoftCommonTargets=$PWD/scripts/OrchestrationQaCandidate.targets" `
    -p:OrchestrationSdkVersion=5.77.0 -p:OrchestrationTestingVersion=5.77.0 `
    -p:OrchestrationWorkVersion=5.33.0 --filter "Category!=LiveModel"
```

### Test boundaries and deployment

The isolated harness runs production callbacks. The deterministic suite controls broker faults, model replies, test credentials, provider confirmations, Office placement and time. The live suite runs the production prompts for the named judgments against the approved endpoint. It still uses controlled projects, saved planning inputs, surrounding fixture decisions and simulated services. A simulated GitHub acknowledgement tests the broker receipt path without creating a remote pull request. These checks do not exercise a running company, a live Office fleet or a real external provider outage.

For deployment, publish Work Management Contracts 5.33.0 and verify NuGet availability before publishing SDK and Testing 5.77.0. Rebuild Headquarters and AgentHost together and restart from Visual Studio. The new selector is optional. Existing employees can benefit from platform recovery without new P4 agent packages. A new agent using the selector must request `work.recovery.read.v1` and have current board access. Keep the existing Installed Agents flow for any earlier releases still pending.

### Final P4 deterministic run

`artifacts/orchestration/d7157e80e0a44104882406a02a242cbe` passed all 1,201 cases with no skips. The reports cover nine starter tests, three independent first-contact tests, 1,073 platform tests, 68 game-role journeys and 48 delivery journeys. The database was a disposable loopback PostgreSQL instance.

- `ReviewPatchPublicationTests` passed five cases including an interrupted confirmation, a lost response and a PostgreSQL review-patch round trip. `P4_core_retains_provider_confirmation_before_returning_to_the_agent_host` passed both internal and GitHub adapter cases.
- `Busy_inspection_resumes_the_saved_workspace_once` passed 17 cases, `Review_lock_retry_preserves_direction_and_budget` passed 12, and `Only_a_busy_QA_repository_inspection_spends_a_retry` passed seven. Each requires the proper assignment and a bounded retry.
- `P4_stage_facts_bind_exact_candidate_and_current_authority` passed nine cases. `AuthorSource_access_follows_the_lease_and_recovers_the_original_stage_once` passed 13. A replacement employee, a wrong candidate or a revoked grant cannot turn an earlier observation into authority.
- The expanded suite initially caught a scheduler error. A recorded dispatch denial awaiting review was treated as a pending provider request. `ReadyForReview` now lets the agent evaluate that denial while the existing broker enforces the actual restore grant. All 16 `Owner_recovers_a_scoped_restore_after_verified_dispatch_history` cases passed. The test fixtures now supply current Office placement, execution grants and the tracked QA employee after a restart.

### Live P4 trials on December 29, 2026

Both runs used `muse-glimmer-1.5` and the same saved Prism Break inputs. The verifier checked the 62 assembly hashes and all 18 test identities in each archive. All 36 execution IDs were distinct. The baseline rebuilt the unit test support DLL between runs. All production hashes matched across runs. The package and project-reference builds used inside each run have different file hashes. Their method names and IL bytes matched across 3,026 QA, 18,278 SDK, 253 Testing and 9,865 Contracts method bodies.

| Run under `artifacts/orchestration` | QA | SDK | Workflow | Sprint 3 | Sprint 3 with a retained fault | Second checkout stop |
| --- | --- | --- | --- | --- | --- | --- |
| `live-f16bae550de44a9f9320cc1d8182f1ab` | 4/4 | 4/4 | 10/10 | 16.3 s | 31.4 s | 17.1 s |
| `live-400d0ce9842044cf9d7e5d9e799ff8d4` | 4/4 | 4/4 | 10/10 | 17.1 s | 31.4 s | 17.3 s |

All four planning trials started Sprint 3, preserved 24 records and 19 findings, and leased new work on attempt one. Each checkout recovery required scope from the manager before the final QA lease. The Engineer and Software Developer each resumed the same stage on attempt three, proved both targets and handed the result to independent review. These timings include live inference and apply to the isolated test scenarios.

The separate contract suite passed 127 tests. SDK verification passed 1,115 deterministic tests plus the two HelloAgent tests. Its four deferred model cases passed in both live runs. The QA suite passed 275 deterministic tests against the candidate packages. The isolated Release API build succeeded with sibling SDK and contract references disabled. It reported the existing nullable warning in `BuildPackageRestore`.

## P5 scheduling and capacity

### Operation and upgrade

Apply `FairWorkScheduling` with the normal Headquarters database upgrade and run the matching API and AgentHost builds together. Drain older schedulers before enabling these workers. Older binaries do not honor the new claims. No agent action, project reset or manual retry is needed. The migration adds nullable scheduling times and a generation starting at zero. The first scan includes existing active records, even when no notification arrives. Removing the migration discards rotation history, so stop all new workers before any schema rollback.

- `WorkSchedule.PageAsync` reads IDs, business IDs and generations from active execution and plan records in active businesses. Each page holds at most 100 candidates. It rotates across businesses, then boards, then plans. A delivery plan uses its first current board in ID order, with the project as fallback until a board exists. The plan still reconciles all its declared scopes in dependency order. The database computes turns from active keys, including live claims. It only hydrates a selected graph after a claim succeeds.
- `WorkSchedule.ClaimAsync` conditionally updates a single generation with PostgreSQL row locking and skips busy rows. Examination advances the turn even when no work is created. `RequireCurrentAsync` fences dispatch against expired authority. Release only affects the same generation. Failed hosts leave a 60-second expiry. Idle plans are due for a safety check after five seconds. An explicit wake can shorten that wait. Neither a wake nor a claim grants execution rights.
- `WorkPulse.RunAsync` gives sprint and delivery separate loops, scopes and coalesced wake channels. Each loop can run four businesses at once, one visit per business at a time. It stops starting visits after 45 seconds. A visit has a cooperative 30-second cancellation budget. Cancellation cannot forcibly interrupt a provider that ignores its token. The platform event dispatcher runs the staffing recovery scan separately, with its own scope, a 30-second budget and a rotating 50-row page. Onboarding and ordinary events use due time and stable ordering.
- `WorkOrchestrator.OrderReadyWork` gives a waiting stage precedence over new critical work after five minutes. Ordinary peers retain the worker distribution, dependency and repair preferences. `WorkCapacity.AvailableAsync` counts the durable dispatching and running stages across both paths. PostgreSQL serializable transactions reject competing writes that would oversubscribe the same capacity. A losing transaction rolls back its grants, attempt, inbox and wake. The next pulse reads current state. Runtime activation follows commit. Office still enforces resource requirements and owns the actual environment reservations.
- `LeaseClock.LeaseTimeAsync` uses PostgreSQL time in production and the configured test clock in controlled fixtures. A lease renewal changes the expiry concurrency token. A reclaim based on a pre-renewal read must reload the winner. The normal attempt number and lease token continue to fence late replies.

### Evidence boundaries

The EF memory provider exercises rotation, order and public agent callbacks. Its fixtures use explicit wakes and can omit the organization row. PostgreSQL tests exercise the production discovery SQL, disabled business check, generation, lock, expiry, migration and simultaneous writers. The race fixture synchronizes two transactions after both read the last available slot. It uses the production admission check and persists independent attempt IDs. Agent handoff and activation are verified separately through the production callbacks.

In a local PostgreSQL 17 query-plan check, 100,000 synthetic plans included 1,001 active rows across 20 businesses. The first-page query used a sequential scan before the scheduling index and an index scan afterwards. One warm run measured 18.171 ms and 11.281 ms respectively. These measurements cover discovery alone. The window functions still rank the active keys, so the page size bounds returned IDs and graph loads, while database cost grows with the active population.

### Regressions covered

- `Active_prefix_cannot_hide_the_last_business_or_a_peer_after_restart` opens a fresh host and connection for each page. It verifies the last business on the first page and all plans within two or eleven pages. No plan has to pause, consume an attempt or change revision.
- `Only_one_host_can_claim_and_stale_release_cannot_undo_recovery` races two hosts, expires the winning claim in the test database, then checks replacement, stale fencing, wake and business suspension. `A_locked_tenant_cannot_delay_the_other_business_and_is_revisited_after_release` holds a real PostgreSQL row lock during a hosted pulse.
- `Simultaneous_capacity_release_allows_one_durable_permit` covers global, business, board, stage, hard column and worker limits. `Victor_waits_for_real_Office_capacity_then_claims_one_review_after_restart` follows the original callback and verifies the activation, revision and corresponding unique outbox key. The compute suite verifies competing environment requests and dispatch claims.
- `P2_returned_plan_leases_beside_a_retained_fault` and its live counterpart now fill the first page with 100 older active boards before scheduling the producer's new assignment. The tests verify the deferred board has no dispatch on the first page. A fresh dispatcher must lease the published work on its first attempt while retaining the unrelated fault, its dependency and the completed control.
- The first full P5 run exposed a 30-second visit cancellation with 65 dependents of a stopped prerequisite. `WorkOrchestrator.CandidatesAsync` excludes pending terminal and queue cursors with a failed or cancelled prerequisite from advancement. The independent readiness pass still writes the reason on every held item. The test retains its two-pass assertions and the same time budget.

### Live trials on December 29, 2026

Both final runs used the same production assemblies and `muse-glimmer-1.5` with the approved saved Prism Break planning inputs. The offline verifier checked each archive and the assembly lists matched. All 36 execution IDs were distinct. An earlier passing run preceded the prerequisite query revision and is excluded from these totals.

| Archive under `artifacts/orchestration` | QA | SDK | Cross-agent | Sprint 3 | Sprint 3 behind 100 active boards |
| --- | --- | --- | --- | --- | --- |
| `live-7714bdbf35fb4e3593240a9d5a9fb7ed` | 4/4 | 4/4 | 10/10 | 20.3 s | 25.6 s |
| `live-e65a6da9a96d49b48b05fc929215c904` | 4/4 | 4/4 | 10/10 | 20.0 s | 28.3 s |

Each of the four planning trials reached an active third sprint and one first-attempt lease for the new assignment. All preserved 24 records and 19 findings. Planning, management judgment, review and agent repair decisions ran through the production prompts. The harness supplied the retained project inputs, simulated platform faults and verified the subsequent durable effects. The PostgreSQL contention cases use controlled barriers and no model. These results cover isolated test businesses. They do not indicate a deployment or a change to the user's running business.

### Final deterministic gate

`Test-OrchestrationBaseline.ps1 -IncludePostgres` recorded 1,329 passing cases with no skips in `artifacts/orchestration/ecd4973d2a5c48779a7bb04091a5ae54`. The starter passed 9, first contact 3, platform 1,201, game workflows 68 and delivery 48. The 11 scheduling PostgreSQL cases passed, including all six simultaneous limits. Both 65-dependent cases passed within the unchanged visit budget. All three Office recovery variants passed. The separate package-only Release API build used SDK 5.77.0 and WorkManagement.Contracts 5.33.0. It retained the existing nullable warning in `BuildPackageRestore`.

Use `Test-OrchestrationLive.ps1 -VerifyReports` with each live archive directory for offline verification. P5 changes Headquarters and AgentHost. It does not change the installed agent packages.

## P6 required outcomes

### Scope and authority

`WorkOutcomeService` reads the original project outcome and every success criterion. It keeps repeated criteria distinct and separates open findings from approved scope. Planning, starting another sprint and accepting a lease carry no proof value. Existing projects need no data rewrite. Empty or damaged criteria produce explicit gaps. A document's contents still require human or agent judgment to identify requirements that were never recorded in governance. The reader does not infer approval from prose.

`WorkstreamManagedActionExecutor` retains the before and after inventories when an approved change edits scope. `PlanningObligationCatalog.Bind` supplies stable keys for unchanged entries. Removed obligations stay visible until an exact authorized replacement or withdrawal. New keys never reuse a retired identity. A replacement can name several successors and several predecessors can reference the same successor. Changes in management transfer the current responsibility without rewriting earlier judgments.

`ReadWorkOutcomesAsync` accepts a project, optional retained revisions and a cursor. Pages hold 1 to 50 entries. `ReadAllWorkOutcomesAsync` checks the project, revisions, uniqueness and expected count. Inspect `IsComplete` before drawing conclusions. An incomplete or historical inventory cannot establish current coverage. A complete inventory may still contain unverified obligations. The accountable manager and active supervisors can inspect scoped links. A team member gets the current brief with an explicit restricted result. An installation needs the read capability in either case.

`ReconcileWorkOutcomesAsync` requires the separate write capability and the current accountable manager. Copy the reviewed basis, reference exact records and supply a stable mutation key. Unmentioned links stay intact. A stale basis returns current references without writes. A replay returns its original receipt. A changed payload under the same key is rejected. A PostgreSQL project row lock serializes competing commands. The revision header, changed links, receipt and workstream wake commit together. Reconnect by reading current state. A wake grants no authority.

### Evidence and completion

Each binding references accepted source revisions, published planning sessions, project work, issues, findings or actual review attempts. The verifier checks the completed plan, current scope and review, candidate digest, exact criterion, positive review verdict, reviewer, document lineage, build and compute state as applicable. Source control inspection cannot recover a promotion or trigger a build. An unavailable independent check leaves the outcome unverified. Rechecking the facts does not execute the work again.

`WorkOutcomePolicy` uses the existing decision protocol. The decision type, authority action, selected option, obligation, approved basis, decision revision and issuing authority must agree. An alternative, quorum, expiry or disposition requires that decision. The default rule requires every supplied review, with a minimum of one. Repeated observations by the same reviewer count once. The historical binding retains the selected policy and issuer when the live decision is superseded.

`WorkstreamDeliveryCompletionValidator` keeps all existing guards. Both the direct capability and approved change path record the observation in their existing completion event. A legacy lifecycle-only close records missing final evidence. P6 is observational. A completed project may have unverified outcomes. P8 owns enforcement.

### Running and upgrading

The additive migration is `20261229190000_RequiredOutcomes`. Run it before using the new readers. Older agents retain existing callbacks and grants. Keep the journal and receipt tables if rolling application binaries back. Reversing the migration drops coverage history. Publish Work Management Contracts 5.34.0 ahead of Agent SDK and Testing 5.78.0, then rebuild Headquarters and AgentHost against those packages. No installed agent package changes in this phase.

### P6 deterministic verification

The isolated baseline `796db61cca374112b3a1c5305db025bc` passed all 1,350 cases. The generated starter ran 9, first contact 3, platform 1,222, game workflows 68 and delivery 48. There were no skips. Reports are under `artifacts/orchestration`.

- `OutcomeReaderTests.Outcome_pages_preserve_scope_and_signal_gaps` ran nine SDK harness cases. The reader detected stale, incomplete, repeated, mixed-project and restricted pages.
- `WorkOutcomeTests` ran 14 cases. `Coverage_survives_restart_replay_and_reassignment_without_conferring_approval` used a fresh host and database context for every delivery. It observed one accepted link change, one receipt and one wake on replay. The decision journey submitted a real broker request, failed without authority, then consumed the authorized response. The repository test simulated a changed branch and observed exactly two inspections with no promotion.
- `WorkOutcomePostgresTests` ran three cases on disposable PostgreSQL 17. The additive migration replayed on an existing project, preserved its original revision and matched the EF snapshot. Concurrent identical and competing commands each produced one accepted mutation and one event.
- `PlanningLifecycleJourneyTests` ran four cases. `SprintReworkAndAcceptanceLeadToOneExplicitFinalProductAndEvidenceBoundClosure` verified the accepted review, then challenged its verdict, reviewer, candidate, freshness, quorum and source. The existing closure still succeeded with a recorded quorum gap. `Legacy_managed_closure_observes_missing_evidence_without_changing_status_rules` checked the approved lifecycle path.
- `Returned_plan_starts_third_sprint_and_leases_only_new_work_once` and `P2_returned_plan_leases_beside_a_retained_fault` ran four scripted scenarios across the game and software developers. Both implementations retained the goal, both test findings and all previously completed work.

The first P6 baseline `dd7668d02a63420cbe6aee1242599301` hit the scheduler's 30-second visit limit in the cancelled-prerequisite case while other suites and a Release build were running. The same case had timed out during P5 development. Both cases passed separately. `OrchestrationVisitCollection` now isolates these wall-clock checks from unrelated test classes. The full rerun measured 2.24 seconds for the cancelled prerequisite and 2.35 for the failed prerequisite. Neither production scheduling limits nor concurrency within the scenarios changed. These timings do not constitute a production load test.

Separate checks passed 127 contracts tests, 1,124 SDK tests, two HelloAgent tests and 275 production QA tests. The four SDK live cases run in the live gate. The Release API built from the local candidate feed with both sibling overrides disabled. `BuildPackageRestore` retained its prior nullable warning. Package filenames, NuGet versions and dependency pins were checked. Local packages and focused reports are in `artifacts/orchestration-p6`.

### P6 live verification

The production-agent harness used the saved Prism Break inputs and live `muse-glimmer-1.5` inference. Each pass ran four QA, four SDK and ten workflow cases. `Test-OrchestrationLive.ps1 -VerifyReports` checked all three archives. The 54 execution IDs were distinct, no live cases were skipped and each archive verified 62 assembly hashes. The first pass preceded the timing isolation and decision fixture changes. Only the two test assemblies changed. Both final passes used identical assembly manifests.

| Local archive under `artifacts/orchestration` | Passed | Sprint 3 pickup | With retained queue |
|---|---:|---:|---:|
| `live-3ff1c3ed1e03462dbff39281e7d29d7f` | 18/18 | 23.2 s | 35.0 s |
| `live-3c0e8d0053b342f48cd0096f0693f1ef` | 18/18 | 19.8 s | 31.5 s |
| `live-2b87e88e380d40a8a9bce6e6cb86611c` | 18/18 | 20.9 s | 33.1 s |

`Live_returned_plan_starts_third_sprint_and_leases_only_new_work` and `Live_returned_plan_isolates_a_retained_queue_during_pickup` each reached an active third sprint and one new assignment on attempt one. In all six trials the prior 24 records retained their statuses, sprint assignments and revisions. The approved goal retained its key and all 19 original findings matched by ID and text. The read did not award proof for the lease.

Planning, review and correction judgments used live prompts. The harness performed SDK outcome reads through the real governance handler before planning and after pickup. P6 introduced no new agent prompt or automatic write grant. Reconciliation, decision authority, negative verdicts, stale inputs and replay were checked with controlled fixtures. The software developer substitution used the existing local 2.16.1 source. The checks cover isolated businesses and one inference model. They do not establish autonomous final acceptance of the game, cross-model equivalence or deployment to the running business.

## P7 adaptive planning

P7 starts at Headquarters `79b7a003` with Work Management Contracts 5.34.0. It uses SDK and Testing 5.79.0, Producer 6.49.0 and Technical Director 6.29.0. The Technical Director test checkout is based on `44199680`. Set `CSweetGameTechnicalDirectorRepositoryRoot` to the selected worktree before running either gate if it differs from the standard sibling checkout. Both scripts read that checkout's manifest. Historical 18-case live archives use `-VerifyReports <directory> -P6Archive`.

### What changed

- `RefinementRecovery.ReviseAsync` accepts a legacy single increment or an array. It builds local dependencies and parents, checks the kinds and executable roles, and binds ordered findings to the owner's decisions, existing work, earlier findings, retained proposals or new items. A reviewed empty result requires explicit coverage. A register does not resolve findings.
- `SpecialistAgent.RefinementKinds` reads the authorized board type catalog for new planning requests. The Producer requests `work.item.types.read.v1`. A retained request keeps its original profile choices. The platform checks the registered type and parent when creating the item.
- `RefinementPublication` records accepted keys, the responsible owner, source basis, links and retained proposal indexes before creation. The accepted proposal document remains the source of the full item descriptions. `PublishReviewedAsync` rereads source, correction and board, checks accepted keys and creates only missing items. The Producer filters incomplete groups and Headquarters checks membership before assignment. A changed proposal needs a new review. Issued work remains on the board.
- `DeliveryCorrectionCoordinator.ReconcileAvailableAsync` separates independent corrections from retained reviews and competing claims. `WorkPlanningJudgments.EstimateAsync` reuses effort for unchanged inputs when the earlier assessment has no collective assumptions or blockers. The Producer checks current assignment, planning revision and estimate provenance before applying the response.
- `EvidenceWriteScope` uses explicit claims. A path in prose conveys no ownership. Headquarters binds legacy paths to the delivery repository and target when available. The save boundary serializes competing reservations and checks assigned document writers against the expected revision. Source publication rechecks the workspace and passes the allowed and reserved paths to the Git provider. The final comparison uses the full diff and includes removed paths for renames. The tests for explicit document and generated-output identities are distinct from the live planning exercise using document file paths.

### Verification

- The deterministic orchestration run `fab76d36c82f465dbd41ff5da1cf3453` passed 1,374 cases. This includes 9 generated-agent checks, 3 independent requester checks, 1,244 platform checks, 70 game journeys and 48 delivery journeys. `WorkEvidencePostgresTests.Reservations_are_serialized_across_connections_and_release_on_completion` raced independent connections for equal and distinct paths. The competing writer succeeded after the first ticket completed.
- `Returned_plan_starts_third_sprint_and_leases_only_new_work_once` ran twice with different qualified workers. The alternate team used both allowed revisions. Rejected drafts created no work. `P7_reconciles_the_returned_register_without_duplicate_work` ran twice with zero or two increments. `P2_returned_plan_leases_beside_a_retained_fault` also passed on both teams.
- The SDK passed 1,130 deterministic checks plus two HelloAgent checks. Four inference cases ran in the live suite. Producer passed 751, Technical Director passed 337 and QA passed 275 in their respective filtered package checks. Fourteen additional opt-in tests across the first two agent repositories were skipped by their fixtures. They are outside the live gate. The separate Producer `Live_corrective_scope_judgment_publishes_only_the_missing_implementation` passed with the production review prompt.
- The package-only Headquarters Release build passed with the existing nullable warning in `BuildPackageRestore`. Both agent bundles passed their published-output self-tests and bundle verification. SDK and Testing package metadata, restored package hashes and SDK DLL hashes in both agent publishes were checked. All builds, local packages and model runs used disposable or isolated test state. No business was migrated and no installed agent was changed.

### Scope of the evidence

The historical journey begins with the saved rejected proposal, owner feedback, source documents, board and findings. The live runs use production revision, approval, estimation and technical review prompts. The harness injects an incomplete candidate containing only a placeholder comment to test independent rejection. It passes the real review result back to orchestration and checks the same ticket's repair lease after restart. This is a negative review case. It does not establish that the underlying game defect was fixed or the release was accepted. The original 19 findings stay open. Branch publication, controlled failures, the second rejection, two-connection races and replay have deterministic fixtures. The document scenario reaches an assigned worker. Independent document review is also exercised by the separate software-report journey. The live gate covers one model and the tested workflows. P8 owns the final project acceptance check.

### P7 production-agent live results

The 20-case gate ran three times with `muse-glimmer-1.5`. Each pass verified 4 QA cases, 4 SDK cases and 12 cross-agent cases. Offline verification found 60 distinct execution IDs, no skipped cases and the same 62 assembly hashes in each run. The local reports are under `artifacts/orchestration`.

| Run | Passed | Historical revision through technical rejection and repair pickup | Historical pickup alongside a retained fault |
|---|---:|---:|---:|
| `live-6a7e3d88a88f47649da4cb1f317d4ad5` | 20/20 | 20.78 s | 17.89 s |
| `live-5a3a9fe013c243419edc56ef0548a3d6` | 20/20 | 18.99 s | 18.96 s |
| `live-9832158088454506a821142a11a08eac` | 20/20 | 22.53 s | 18.23 s |

All six historical cases reached Sprint 3 with one first-attempt lease for the new item and 24 prior records preserved. The three extended cases also reached the first repair traversal after a real technical rejection. `Live_P7_links_existing_work_without_an_empty_sprint` kept the prior ticket and issued no new estimate or sprint. `Live_P7_plans_independent_document_increments` published two independent sets of targets and bound each finding to the corresponding work. These timings measure isolated test duration.

## P8 acceptance

The input is Headquarters `0bdd95e5` plus the P8 changes. The isolated check uses Work Management Contracts 5.34.0, SDK and Testing 5.79.0, Producer 6.49.0, Technical Director 6.29.0 and QA 5.19.2. P8 changes Headquarters, the UI and the test harness. There is no new agent or schema migration. Rebuild Headquarters and the UI. For P7, update the Producer and Technical Director through Installed Agents and review the Producer's new board type read permission. A manager can keep existing accepted work and submit the final review against it.

### What qualifies as complete

- `WorkOutcomeService.WithApprovedCriteriaAsync` checks the accepted project source and carries the approved outcome and criteria into the final ticket at both creation boundaries. A plan can omit a requirement. The independent reviewer must still address it. `WorkDeliveryService.IncludeFinalDocumentsAsync` brings exact document revisions forward from completed input releases on the same project.
- `WorkstreamDeliveryCompletionValidator.ValidateAsync` checks the current source and plan, open work, prior findings, deferred evidence and all mandatory outcomes. `WorkOutcomeService.FinalAsync` binds the current release execution to a nonempty candidate and the latest completed review attempts. Previously unlinked criteria can use that proof. Explicit bindings, authorized scope decisions, evidence requirements and expiry still apply. `Facts.Inspect` checks the reviewer, the actual verdict, each criterion, document authorship and revision, quality evidence and the candidate. A successful execution callback can return a rejected product.
- Direct completion and approved managed changes use this check. A manager must resolve a change to scope separately. Cancelling work does not count as evidence. The general project status control cannot close a governed project by bypassing delivery. Old completed projects do not receive synthetic receipts.
- `AcceptanceStampAsync` compares authoritative facts before and after evaluation. The PostgreSQL transaction locks the project and checks the revision. A changed basis requires another read. The accepted transition persists a `$acceptance` outcome record and notification with the project change. Only the direct command uses a project-completion mutation receipt. The managed path uses the existing action audit binding. Acceptance grants no launch or deployment authority.
- `DeliveryAcceptanceReviewWorker` scans up to 20 eligible completed projects per five-minute pass. A later invalidation records one linked `$acceptance-review` with an outbox event. The overview shows the original verification time and when review is needed. The check preserves the receipt and never runs a build, reopens a sprint or repeats a delivery. A transport timeout during a subsequent check leaves the accepted record pending its next scheduled inspection. Initial completion still requires current proof.

### Verification boundaries

Run `scripts/Test-OrchestrationBaseline.ps1 -IncludePostgres` with `CSWEET_P2_DATABASE` pointing to a disposable local PostgreSQL server with database creation rights. The delivery fixtures explicitly start an active business. A draft business cannot receive PostgreSQL scheduler work. Use Release builds of the QA and SDK test projects and the same source roots throughout.

`scripts/Test-OrchestrationLive.ps1` requires the approved model endpoint, the saved planning input directory, Git, Python, Docker and the locally available `python:3.13-slim` image. For current reports use `-VerifyReports <directory>`. The 20-case P7 format requires `-P7Archive`. Report verification does not call the model.

`FinalAcceptanceJourneyTests.cs` starts from retained work. It exercises a real delivery assignment and worker lease, the production reviewer callback, the returned verdict, a new host and the completion service. The harness supplies the prior delivery and invokes the manager's authorized final command. The scoring reference deliberately omits the life-loss rule from the proposed plan. Its correct and incorrect variants distinguish the review callback from approval. The deterministic checks script the model reply. The live checks route the original prompt through the model broker and require a recorded model call.

`scripts/test-delivery-target.py` uses a small fixture-authored private export service with synthetic records. It builds committed revisions into Docker images, switches a single loopback route, drops a provider acknowledgment in a separate process and checks provider identity before replay. The observer checks the running image, inclusive boundaries, access denial, an existing feature and restart behavior. It exercises a healthy old version, a misconfigured release, denied and authorized rollback, corrected promotion and cleanup. The live QA agent receives observed rows and release identity. This checks the isolated deployment adapter and the review of its observations. It does not establish autonomous software authorship, a customer pipeline deployment or a full company release trial. Keep external deployment supervised pending the P9 portfolio.

### Live acceptance evidence

The fixed build used production agents, the approved saved planning inputs, Software Developer 2.16.0 and `muse-glimmer-1.5`. Each run covered four QA, four SDK and nineteen cross-agent cases. Report verification checked 81 distinct executions and identical manifests with 62 assembly hashes per run. Each target had its own deployment history and confirmed cleanup. Evidence is local under `artifacts/orchestration-p8/check/csweet/artifacts/orchestration`. The sibling source revisions are in `artifacts/orchestration-p8/check/provenance.txt`.

| Run | Passed | Historical Sprint 3 pickup | Pickup with a retained fault |
|---|---:|---:|---:|
| `live-241c83f718df4548abe633339aacbcc7` | 27/27 | 23.40 s | 26.82 s |
| `live-0c02d49711504c21b6058fe5af2b68e7` | 27/27 | 28.74 s | 24.57 s |
| `live-eb9aaf91381a432d981de226411b184b` | 27/27 | 41.10 s | 21.90 s |

All six historical pickups retained 24 records and 19 findings, activated Sprint 3 and leased new work on attempt one. The live judgments included QA accepting the correct scoring reference, returning the rule that erases points after a life loss and reviewing the observed export result. The Technical Director separately evaluated the correct reference. The Producer evaluated the prototype with current evidence, a missing playtest and an older delegation. The independent release command did not grant public launch authority. The offline verifier also rejected six altered deployment reports covering restart, lost reply, route, cleanup, old version and rollback.

### Earlier failures and remaining limits

- During the preliminary 24-case runs, `live-4ae8819577d5462fa8ee4b64763ea9d4` failed `Live_P7_plans_independent_document_increments`. The Producer did not accept a publishable proposal within the allowed attempts. The original run recorded the block and sequence of calls without the actual rejection reasoning. Four isolated live reproductions with local response tracing passed. No retry budget, model prompt, approval rule or assertion changed for those runs. The three subsequent 27-case runs passed that scenario. The intermittent rejection remains unexplained.
- The P7 pull request checks passed. The separate branch-push [Agent harness run](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/52670938290) failed. Local comparison found the same 20 failing test identities on P6 and P7. This is outside the passing acceptance suite.
- The delivery test project needs `ShatterpointExecutionTests.PublishRetainedFixtureAsync` from the existing Software Developer 2.16.1 sources described in the baseline. A checkout of 2.16.0 alone lacks this test helper. Adding the test file alone for diagnosis produced 47 of 48 passing cases. The older agent rejected the retained failure fixture in the software variant of `ReviewCorrectionRealIntegrationFailedQaReviewedReworkAndPassedQaReachDone`. Both variants passed using the existing 2.16.1 source. The 103-file developer parity check passed. No P8 change to either developer implementation was made.

### Final comparison and deterministic results

With the existing local Software Developer 2.16.1 source, the additional live run `live-33b29b544e0c4a38ac3ca8ec5a6e4290` passed 27/27. Both historical planning cases retained the earlier records and findings and leased on the first attempt. Offline report verification found 108 distinct executions across the four expanded runs. The 2.16.1 comparison is a separate assembly set. No release or installation of that local change was performed.

The complete isolated `-IncludePostgres` run `b9905406967544ba8056770d22547f4d` used that same 2.16.1 source. All 1,386 cases passed with zero skips.

| Suite | Passed |
|---|---:|
| Generated agent | 9 |
| First contact | 3 |
| Platform, including PostgreSQL | 1,237 |
| Game role workflows | 89 |
| Delivery workflows | 48 |

The five new deterministic agent harness cases are `P8_final_review_binds_the_full_request_after_restart` (four cases across two reviewers and both verdicts) and `P8_managed_acceptance_uses_the_same_proof_as_direct_completion` (one case). They verify the worker lease, actual returned review, blocked versus accepted outcomes, restart, replay and retained work. The platform suites include five hierarchical PostgreSQL tests, three fresh planning PostgreSQL tests, one correction rollback test, four planning lifecycle cases, seven deferred evidence cases and fifteen work outcome cases. The lifecycle regression distinguishes late findings, expired and replaced decisions, unavailable inspections and revoked proof. The concurrent completion regression requires one receipt and notification.

Supplementary runs passed all 40 deterministic `ProjectLifecycleJourneyTests`, 275 QA tests and 1,130 SDK tests. The SDK's four opt-in checks ran in the live suite. These runs overlap the phase gate and are reported separately. This evidence covers isolated fixtures and one model. The running company was not changed.

## P9 regression and adoption boundary

See [P9 adoption and recovery](orchestration-adoption.md) for the verified releases, read-only upgrade preview, PostgreSQL restore rehearsal, sequential model comparison and T11–T15 evidence ledger.

The game workflow runner compares test discovery and execution by full name and checks the loaded assemblies across shards. The frozen P9 game sample had 309 rows. All 255 standard rows passed. The other 54 were declared opt-in. The additional package-consumer test covers twelve methods with 37 cases, including the 20 previously failing rows. The two reported sets overlap.

The expanded Glimmer sample passed 31 live checks three times on one candidate. Each run covered five QA, four SDK and 22 workflow cases. Both saved planning scenarios reached Sprint 3 with the prior 24 work records and 19 findings preserved. This measures planning, handoff, review and recovery on an isolated harness. It does not constitute a completed business delivery or permission to update an installed agent.

Preserve the preceding failures in the run review. They included a deferred approval treated as resolved, early commissioning of unrelated work, a QA adapter that rejected a valid multi-tool reply, a synthetic setup that omitted discussion and planning, and PostgreSQL checkpoint timeouts under load. Do not count the earlier 30-case runs as repetitions of the expanded candidate. Keep failures, skipped cases and untested combinations visible when reviewing the pilot.
