# C-Sweet workflow reliability review

December 28, 2026 · Local working tree and run evidence · Architecture and implementation assessment

## Decision

**Keep the engine. Use it for supervised delivery in workflows that have passed an end-to-end trial. I would not yet trust it to run an arbitrary business unattended.**

C-Sweet has demonstrated a meaningful capability. Agents can negotiate a plan, produce a change, respond to independent review, integrate it, obtain QA evidence and move on. There is evidence of an accepted release increment. There is also evidence that a technically valid workflow can stop making progress, ask a human the wrong question, or enforce less than its author requested.

The most important distinction for a business owner is between a worker finishing a task and the company satisfying the original request. A release may still be missing a required feature even when every planned ticket is green. A planning agent may correctly record that gap, then never obtain the decision, work product or independent verification needed to close it.

**The standard I would use** is that every accepted obligation either reaches a verified result, is explicitly changed or withdrawn by someone with authority, or has a specific visible impediment with an accountable owner and a credible way to resume. A missing permission, unavailable supplier or infeasible request can legitimately stop work. Silent waiting, repeated attempts on unchanged inputs, false completion and misdirected decisions are system failures.

## Observed delivery

| Evidence | What happened | What that establishes |
|---|---|---|
| [Glimmer Games, Dec 23](run-reviews/glimmer-games-neon-breaker-8fa82d18-2026-12-23.md) | The run recorded a promotion to `09d237be`, all eight findings resolved, Sprint 2 closed and Sprint 3 started. There had been an earlier owner recovery and software updates. | The system can finish a real review and promotion cycle. It needed intervention during the wider journey. |
| [Prism Break, Dec 26–28](run-reviews/qwen-games-prism-break-30eabad9-2026-12-26.md) | Ten tickets stayed complete. The review of #20 returned 19 findings. After updates, one revision and one estimate led to Sprint 3 and a first lease on #27. The extra tracking card subsequently closed. | The recovery preserved completed work and restored execution. The evidence ends before acceptance of #27, resolution of the full set of findings or final product delivery. |
| [Pocket Lab](run-reviews/pocket-lab-explainer-2026-12-12.md) | A separate creator harness exercised research, independent editorial review, correction and production planning with live reasoning and simulated services. | Some behavior transfers outside software. This was a private harness with intervention and scoped approvals. It cannot establish unattended public distribution. |
| New local business, prefix `34cba23c` | Read-only observations from 10:05 to 10:14 PM Pacific showed Sprint 1 move from planned to complete and Sprint 2 appear as planned. Six project board entries showed complete, with one completed item execution. | The system still makes progress in a fresh run. Board totals include records with different functions. Counting six independent deliverables would be misleading. |

The local database no longer contained the earlier Prism Break board. I used its saved run review for historical facts. The records above are selected examples, often after repairs. They cannot yield a success rate. A reboot, code change, installation, owner decision and manual retry have different meanings and should be counted separately.

## What is worth keeping

| Layer | Implementation I checked | Assessment |
|---|---|---|
| Intake and assignment | [WorkstreamProfileDefinitionValidator](../../src/CSweet.Infrastructure/WorkManagement/WorkstreamProfileDefinitionValidator.cs), [WorkOrchestrationService.PreflightCoreAsync](../../src/CSweet.Infrastructure/WorkManagement/WorkOrchestrationService.cs) | Profiles, human and agent stages, assignments and capability checks support different teams. Preflight checks dependency cycles, prerequisites, authority, capacity and applicable review independence. A simple assignment can run without a code repository. An eligible worker still needs the tools and a way to demonstrate the intended result. |
| Dispatch and restarts | [WorkOrchestrator.DispatchOrCheckAsync](../../src/CSweet.Infrastructure/WorkManagement/WorkOrchestrator.cs), [AgentWorkInbox.ClaimAsync](../../src/CSweet.Infrastructure/Setup/AgentWorkInbox.cs), [AgentPlatformEventDispatcher](../../src/CSweet.AgentHost/Broker/AgentPlatformEventDispatcher.cs) | Dispatch uses an execution revision, a stable attempt identity and transactional persistence before asking a runtime to start. Leases, expired-attempt recovery, and durable inbox and event records support restart. A delivery acknowledgment establishes receipt. It says little about whether the work achieved its goal. |
| Handoffs and approvals | [TrackedDelegationService](../../src/CSweet.Infrastructure/WorkManagement/TrackedDelegationService.cs), [PersonalTodoService](../../src/CSweet.Infrastructure/WorkManagement/PersonalTodoService.cs), [persistence constraints](../../src/CSweet.Infrastructure/Persistence/WorkManagementConfigurations.cs) | Delegation records preserve who asked, who accepted, which task ran and which result was reported. Personal waits, decision revisions and unique keys reduce duplication. These protections are strongest when the original work identity survives the handoff. |
| Evidence and rework | [SprintAcceptance](../../src/CSweet.Infrastructure/WorkManagement/SprintAcceptance.cs), [WorkDeliveryService.CoordinateCorrectionAsync](../../src/CSweet.Infrastructure/WorkManagement/WorkDeliveryService.Corrections.cs), [WorkReworkPolicy.Evaluate](../../src/CSweet.Infrastructure/WorkManagement/WorkReworkPolicy.cs) | Candidate identity and original criteria survive the reviewed correction path. Changing an assignment or generating a new plan cannot by itself prove a defect fixed. Review rework distinguishes observed improvement from stagnation. Keep these protections even when they delay a release. |

## Findings ranked by risk

### 1. A bad stage can stop other work in the same sprint

**Reproduced with the real validator and scheduler.** A queue had one transition, triggered by `other`, to a successful terminal stage. The [policy validator](../../src/CSweet.Infrastructure/WorkManagement/WorkOrchestrationPolicyValidator.cs) returned zero errors. The [scheduler](../../src/CSweet.Infrastructure/WorkManagement/WorkOrchestrator.cs) always emits `ready` for a queue. `AdvanceAsync` threw. `PulseAsync` caught the error at the sprint boundary and cleared pending changes. Across two fresh database contexts the queue and an independent item already at its terminal stage both stayed pending with no blocked reason. Changing only the transition to `ready` let the independent item complete on the first pass.

The scheduler continued to other sprint executions. The demonstrated failure affected one sprint. It is a custom-policy counterexample, not a diagnosis of the prior Prism Break stop.

**Fix first.** Use the same definition of emitted outcomes for policy publication, preflight and execution. Isolate independent item transitions within a sprint. For malformed historical policies, record one actionable fault against the affected stage and allow a reviewed policy migration that preserves prior effects. Do not silently change the meaning of a running policy.

### 2. The generic stage contract can accept evidence the workflow says is insufficient

**Reproduced.** A custom output schema required an `evidence` array with at least one nonempty string. Publication validation accepted the schema. The runtime's `ValidateBasicSchema` rejected an absent property but accepted both `{"evidence":[]}` and `{"evidence":[""]}`. `ValidateJson` checks parsing. `ValidateSchemaValue` implements a subset of constraints and does not enforce these minimums. Dedicated Git, QA and delivery checks can still catch defects. This probe tests a generic stage only.

**Fix first.** Define the supported schema vocabulary once. Reject unimplemented constraints before publishing a policy or enforce them consistently in the SDK and Headquarters. For consequential actions require an independently verifiable receipt tied to the target and version. A well-formed assertion from the author is insufficient verification.

### 3. A human can be asked to decide something unrelated to the incident

**Observed in the saved run and traced through code.** The audio decision `596f1a23` referred to incident `bcf4deeb` on a personal QA reminder for the already completed #11. The release had a real audio finding on #20. Deciding audio scope would not repair that reminder.

The [health reader](../../src/CSweet.Infrastructure/Core/ProjectHealthReader.cs) can record a blocked personal task as a ticket failure. The Producer's `SpecialistAgent` fallback and `LegacyTracker` checks can leave a reminder blocked when its original link cannot be verified. [CurrentIncidentStateAsync](../../src/CSweet.Infrastructure/Core/ProjectHealthService.OwnerReports.cs) adds project-wide context, including up to ten plans with corrections, twenty decisions and three recent accepted artifacts. The SDK's `ManagerIncidentCoordinator.ValidateReport` enforces form and length. [IncidentRequiresOwnerInputAsync](../../src/CSweet.Infrastructure/Core/ProjectHealthService.Actionability.cs) checks report freshness, a current failure, the agent's request for human input and exceptions for some recoverable cases.

Those checks can all hold even when the proposed decision addresses different work. The broad context is a plausible source of drift. The exact reason the model chose audio cannot be inferred from the saved card.

**Fix first.** Make the report identify an unresolved prerequisite on the affected work and the authority needed to satisfy it. Generate a human decision only when that link can be checked. Recheck it when displaying and answering the card. Reconcile obsolete reminders against the original outcome, preserving any independent verification obligation. A genuine audio decision belongs with the release finding. Never infer an approval from closing an unrelated reminder.

### 4. The validator can miss a loop that bypasses the retry limit

**Reproduced in validation.** A workflow with `A → B → A` and an exit from A produced two unbounded-cycle errors. Adding `A → C → A`, limiting only the return from C to two traversals, made all errors disappear. The original loop still avoids C. The validator looks for a reachable bounded transition on a return route. It does not require every cycle to cross one.

Runtime increments the traversal number on a bounded transition. Storage also makes the item, stage key and traversal combination unique. Repeating a stage without a traversal change can therefore encounter a persistence conflict. I verified the validation hole, not an infinite production loop.

**Fix.** Remove bounded edges from a copy of the graph and require the remaining graph to be acyclic. Test overlapping cycles, shared exits, self-loops, and different limits in sequence. Treat the platform's retry limit and review-specific progress rules as distinct policies.

### 5. Newer delivery plans can wait indefinitely behind older ones

**Reproduced at the scheduling boundary.** [WorkDeliveryService.PulseAsync](../../src/CSweet.Infrastructure/WorkManagement/WorkDeliveryService.Runtime.cs) selects the oldest 100 active plans globally on every invocation. With 101 synthetic active plans and no external work, two fresh passes loaded plans 1–100. Plan 101 first appeared after pausing plan 1. This shows a selection problem whenever 100 older plans stay active. It did not cause the observed single-business failures.

[WorkOrchestrationWorker](../../src/CSweet.Api/WorkManagement/WorkOrchestrationWorker.cs) also runs the sprint and delivery passes sequentially. Sprint reconciliation reads the active executions with their attempt histories. `HasCapacityAsync` performs several counts per candidate. I did not benchmark throughput or concurrent Headquarters instances.

**Fix.** Keep bounded batches. Rotate fairly by persisted next-review time and stable identity, with a per-business share. Separate selection from execution, isolate bad plans and track the oldest eligible work by business. Test a slow first plan, several businesses and restart between pages.

### 6. Recovery still depends on the workflow's particular implementation

**Code review and one focused probe.** The single `WorkOrchestrator` class is spread across 33 files. The concern is how much a role change can affect. For example, `IsBusyQaInspection` recognizes a specific English prefix and output field. [BusyReviewCallAsync](../../src/CSweet.Infrastructure/WorkManagement/WorkOrchestrator.ReviewLocks.cs) requires a particular stage and output layout as well as an authenticated broker call. The broker evidence is valuable. A different qualified reviewer can describe the same verified interruption and miss this path.

The SDK's `EvidenceWriteScope.ConflictsWith` also treats a text mention as ownership. Testing the target `src/score.ts` flagged both “Read src/score.ts but do not edit it” and “Own only src/score.tsx”. [WorkEvidenceOwnership](../../src/CSweet.Infrastructure/WorkManagement/WorkEvidenceOwnership.cs) uses this check alongside explicit scopes. [Publication checks](../../src/CSweet.Infrastructure/SourceControl/AgentWorkspaceOperations.cs) protect actual changed paths for scoped work. A historical reference alone should not be treated as a writer.

**Fix.** Put operation identity, failure category, affected resource and authoritative retry condition on the broker receipt. Keep prose for humans. Distinguish explicit read and write targets by repository and normalized path or document revision. Treat ambiguous historical mentions as a reason to check ownership. Retain exact publication and independent review checks. Run the same failure through another role using different wording.

### 7. Repairing one item does not establish that the original goal will converge

**Design limitation and test gap.** The SDK's `RefinementRecovery.ReviseAsync` chooses one independent executable increment and expects a single executable work kind in that path. `Validate` requires at least one finding mapped to new work. That fits the observed game workflow. A review where all findings already have owners, all are duplicates or only an authorized decision is outstanding may need zero new tasks. The Producer's `RefineUnboundCorrectionAsync` also explicitly guards the single unresolved correction case. These protections prevent unsafe work, but they limit generality.

`ScopedWorkRefinement.PublishAsync` publishes the selected items. Other proposals remain in a document. A retained proposal is useful evidence and can be selected later. It is not itself a scheduled commitment. The [Sprint 3 harness](../../tests/CSweet.GameRoleWorkflow.Tests/CorrectionRevisionJourneyTests.cs) deliberately verifies open findings and a first lease. It cannot show whether the remaining proposals are selected, the release is rechecked or the original brief is fulfilled.

**Fix.** Give each unresolved outcome a durable owner, disposition, next trigger and required proof. Reconcile the outstanding set when work completes, assumptions change or a decision arrives. Allow a valid no-new-work outcome. Preserve prior acceptance unless the changed input invalidates it. Provide one route to compare the delivered result against the original brief before declaring the project complete.

## Implementation priorities

1. **Prevent invalid work from entering execution.** Align graph, outcome and evidence validation. Add a dry-run check for already published policy revisions and a recovery path for the affected stages. Keep unaffected stages moving. Fix the incident-to-decision link before people rely on the cards.
2. **Make progress and recovery consistent across roles.** Keep the existing task, decision, finding, delivery and delegation records. Use their stable IDs to present one answer to “what remains, who owns it and what can wake it?” A queue entry, a lease, a result and an independently accepted outcome must remain distinguishable. Replace message parsing with checked operation results. Rotate delivery batches fairly.
3. **Demonstrate unattended completion on fixed versions.** Run a constrained portfolio from request through independently verified delivery. Include software with review and release, a research or document deliverable with cited evidence, and a multi-person business process with a real authorization boundary and a sandboxed external action. Vary the model and substitute qualified workers. Include a cancellation, an unavailable resource, an ambiguous requirement and an impossible request.

### What would change the verdict

- Run the portfolio repeatedly on frozen builds, including restarts after a write but before acknowledgment, lost and duplicated events, and concurrent assignments. Record changes to code, operator retries, manual state repairs and expected owner decisions separately. A repair during a run ends that unattended trial.
- Require zero duplicate external effects, zero unauthorized approvals, zero false declarations of completion, and no rerun of accepted work with unchanged inputs. On lost acknowledgment, read the downstream receipt first. Where that is impossible, surface the uncertainty before risking a repeated action.
- Every unfinished obligation must have an accountable next step, a checkable dependency or a human decision that actually unblocks it. Set a service target for eligible work to be claimed once capacity returns. Report overdue and unowned work even if unrelated agents remain busy.
- Report project acceptance per attempted brief, elapsed time to acceptance, human interventions per project, number of handoffs, time blocked by reason, inference cost per accepted deliverable, and repeated findings on unchanged evidence. Include failures in the denominator and separate projects still in progress. Set thresholds by business risk before running the trials.

## Verification performed for this assessment

I reviewed the local working tree and sibling agent sources, the saved run records and read-only live state. I ran a focused selection of existing tests. The engine, health and game selections used existing Release builds. I rebuilt the delivery suite and its dependencies from local sources. Database tests used a disposable, loopback-only PostgreSQL 17 container that was stopped and removed afterward. The newer company's data was never used as a test fixture.

| Test selection | Passed | Boundary |
|---|---:|---|
| Dispatch recovery, inbox, events, incident choices and tracked delegation | 283 | Includes general assignments without a repository, retained attempts and active replanning |
| Health, personal tasks, issues, boards, sprints and policy | 350 | Includes 158 project health cases |
| Returned-plan replay, between-sprint correction and review verification | 34 | Includes both deterministic variants of `Returned_plan_starts_third_sprint_and_leases_only_new_work_once` |
| Management, Office and delivery | 31 | Includes two `ReviewCorrectionRealIntegrationFailedQaReviewedReworkAndPassedQaReachDone` cases with real Git and scripted model and broker behavior |
| Database recovery | 12 | PostgreSQL, including rollback, duplicate delivery, concurrent answers, claims and migration |
| Leadership and coverage | 8 | Six PostgreSQL and two in-memory cases, including finance, research and legal staffing paths |
| Project lifecycle and acceptance | 40 | Deterministic evidence, authority, retained plans and restart checks |
| **Total distinct passed** | **758** | **Zero failed. Four legacy tests remained explicitly skipped. One initial database skip was rerun successfully and counted only once.** |

These are selected cases, not an estimate of real-world reliability. No new live model evaluation was run for this assessment. The earlier Prism Break harness used live Qwen for the revision, approval and estimate. This review used scripted judgments for deterministic tests. It did not certify every installed role, real third-party side effect, multi-host race or sustained production load.

### Reproducing the probes

Local diagnostic source and logs are in `artifacts/workflow-audit/`, outside the production projects. From the repository root, run `dotnet run --project artifacts/workflow-audit/probe/Probe.csproj -c Release`. The probe references the production libraries. It uses generated IDs and in-memory stores, seeds the relevant state directly and supplies no external services. The queue test starts at the public scheduler pass after checking the policy separately. The contract test invokes the runtime's schema checker directly. The delivery test observes which plans are loaded, with no delivery authorization or external actions. Those probes exercise the named boundaries, not complete company simulations.

The test result files are `engine.trx`, `health.trx`, `journeys.trx`, `delivery.trx`, `pg.trx`, `pghire.trx` and `closure.trx`. The failing queue is intentional in `probe-results.log`. No production behavior, assignments, packages or approvals were changed for this assessment.
