# Agent Test Harness for outcome-driven orchestration

**Acceptance specification for the [seven-phase implementation plan](orchestration-extensibility-plan.md).** This is a test design for review. The numbered scenarios describe future experiments. They make no claim that the new behavior is implemented or passing.

[Phase 1](#phase-1-tests) · [Phase 2](#phase-2-tests) · [Phase 3](#phase-3-tests) · [Phase 4](#phase-4-tests) · [Phase 5](#phase-5-tests) · [Phase 6](#phase-6-tests) · [Phase 7](#phase-7-tests) · [Replay](#recording-and-replay) · [Evidence](#how-to-judge-the-result)

## How each phase is tested

Run eight scenario groups per phase. G covers a game, S software, R research, C content, A administration and O recurring operations. P checks the short path for a personal request. X checks an infeasible request or an authority boundary. These labels exist only in the test suite. The 56 groups are a coverage inventory. Each group contains multiple executions and may use different valid plans.

**A passing phase requires all of the following.**

1. **Control and challenge.** Before changing behavior, record a valid control and a failing example or a deliberately defective candidate that the test detects. Pin the brief, artifacts, approvals, capability offers, initial state, allowed alternatives and observable completion rule. Change one relevant fact at a time. Avoid exact agent names, step counts and reply text unless required by the source.
2. **Real handoff.** Start at the relevant public callback through `AgentTestHost`, tagged `Category=AgentHarness`. Exercise the production agent handler in an isolated business. Pass the actual artifact, receipt or request to the next consumer. When execution is expected, inspect the assigned worker's lease and next durable effect. When it must stop, assert the absence of the forbidden operation and the responsible owner, reason and wake condition or final disposition.
3. **Recovery and substitution.** For every group, run a clean control and a retained-state variant. Reopen a fresh host over the same platform records, redeliver the original callback and advance through a full reconciliation cycle. Compare accepted operation IDs, target revisions, evidence and counts. Repeat an applicable responsibility in each family with another qualified implementation. Keep the scope and grants unchanged. Verify no stale employee can act on an old lease.
4. **Model judgment.** Run deterministic controls for platform guarantees and recorded regressions for available incidents. Exercise each changed judgment with production agents and live inference in the affected families before advancing. Include a live end-to-end example from the game path and a different non-software family in each phase. Where a case has no model decision, prove its deterministic behavior directly. Label every scripted component and the actual model used. If a required agent, capability or model is unavailable, report the uncovered behavior and hold that gate.
5. **Phase evidence.** Rerun earlier affected cases. Keep every result, including timeouts, manual interventions and skipped cases. Record the authorized outcome, attempted and accepted effects, independent check and post-replay state per execution. A safe hold must pass its own negative control. It earns no credit toward successful deliveries.

Use the [existing harness](../../agent-testing-framework.md) and real Headquarters services for authorization, persistence and queue behavior. Simulate faults at declared boundaries. Use disposable repositories, isolated deployment targets, sandbox providers and synthetic business data or explicitly authorized snapshots. Never send a real order, publish content publicly or alter the user's running business for these tests.

### Live judgments to observe before advancing

The following pairs are the starting cases for each phase. Also exercise changed judgments in the other affected families. Freeze the expected business result before inference and judge the agent's subsequent action. Allow different wording, qualified collaborators and valid routes.

| Phase | Game exercise | Contrasting live exercise |
|---|---|---|
| 1 | Interpret one complaint requiring two contributions. | R1 distinguishes two claims that can reuse proof from one whose period changed. |
| 2 | Have a reviewer challenge the incomplete proposal and accept a legitimate merge under changed instructions. | A2 chooses between a qualified comparison and an unresolved requirement when a supplier declines. |
| 3 | Repair an actual invalid amendment with the untouched judgments retained. | R3 revises the disputed claim and identifies other claims affected by a shared source. |
| 4 | Have the specialist and manager decide whether current evidence permits resuming QA. | A4 uses a provider receipt to reconcile the existing operation and seeks help when evidence is inconclusive. |
| 5 | Discover and hand off to an unfamiliar qualified developer. | C5 selects compatible translation and audio contributors and handles a missing mandatory capability. |
| 6 | Reconcile the blocked and eligible items under contention on each candidate. | R6 decides which observations to reuse after a source change under load. Measure variability separately from deterministic timing. |
| 7 | Independently play and assess the delivered version against the brief. | Run the full portfolio, including C7 review of the actual corrected assets and O7 reconciliation across periods. |

For each phase retain a review sheet with the frozen build and case IDs, actor and model for each live judgment, injected faults, actual calls and first differing decision, expected and observed receipts, independent verdict, restart differences, elapsed time and outstanding gaps. Link the raw evidence by scoped reference. Record the decision to advance or hold and the evidence behind it.

## Phase 1 tests

[Model the work](orchestration-extensibility-plan.md#phase-1-model-the-work) · Enter through planning requests, returned proposals and resource reservation. Inspect the saved interpretation, coverage links and claim decisions after reload.

| ID | Control and variation | Evidence required |
|---|---|---|
| G1 | Prism Break needs two independently reviewable documents. Report them once as one finding and again as two. | Both inputs can represent two assignments. Finding count changes no deliverable. One resolution owner per finding. |
| S1 | Two contributors fix different modules for one defect. Change the second writer to the same file and integration target. | Distinct resources coexist. A competing reservation is blocked even if it names a different defect. |
| R1 | Two complaints challenge the same statistic. Correct the cited source once. Then change only one claim's time period. | Both may use matching proof. The changed claim needs separate support. |
| C1 | Request one bilingual guide, then two separately approved editions with identical titles. Reorder the brief. | Stable result identities follow source and meaning. Required separation survives reordering and identical wording. |
| A1 | Obtain supplier quotes with no purchase authority. Replace a supplier while preserving the request. | The comparison can be assigned without a repository edit. No purchase permission or binding action appears. |
| O1 | Reconcile two accounting periods with identical descriptions and a duplicate trigger for the first. | Two occurrence identities, one obligation per period, no third occurrence. |
| P1 | Answer an authorized question with an existing reference and no reported defect. | A valid result with no finding, edit reservation, project board or sprint. |
| X1 | A legacy proposal lacks the reference needed to distinguish two commitments. Supply an authorized clarification later. | The ambiguity is visible. No invented link or grant. Only the unresolved relationship is repaired. |

**Additional contract controls.** Repeat the twelve SDK observations as lower-level checks and drive their consequential cases through callbacks. Group them as three merge or split choices, two encodings of a single finding needing multiple contributions, one overlapping write, three resource comparisons and three field errors. Preserve the old rejection of malformed legacy inputs. Demonstrate the valid one-to-many case through the new representation. Phase 1 proves representability. Phase 2 enforces the approved interpretation. Phase 3 verifies correction quality.

## Neon Breakout #8

These are required variations within the existing 56 groups. Use synthetic input for development. Preserve the live business, original assignment, engineering submission, QA attempt, decision and remaining allowance for a later authorized recovery trial. Keep interventions separate from autonomous results.

| Phase and group | Exercise | Pass condition |
| --- | --- | --- |
| 2 · G2 and S2 | Serve a framework-free Canvas application from the repository root. Give the reviewer a suggestion about an absent build step. Run smoke, save a probe, measure behavior and reopen QA. Repeat with a separate output directory, an explicitly required build step and a real candidate edit. | A qualified reviewer requests only approved outcomes. Verify canvas rendering, console and request origins on the exact candidate. No inferred build, helper or gameplay requirement. Saving or restoring a probe leaves all candidate bytes unchanged. Reject real changes and missing required proof. Record one independent verdict on redelivery. |
| 3 · G3 and X3 | Inject an instrument error and a changed candidate separately. Repeat the failure and restart during correction. | Identify the failing operation, affected input and eligible remedy. Retain valid proof and the retry count. Repair only the instrument when justified. Escalate an exhausted allowance to an authorized owner. |
| 4 · G4 and P4 | Interrupt verification after publication, route the tooling gap, restore capability while offline, then deliver duplicate and stale signals. Rehearse in isolation before observing recovery on the original ticket. | Resolve the follow-up from authoritative work and decision references across stage names. Resume once on the current candidate, preserve the original submission, retire stale attention and reconcile board and personal work. No manual state edits or duplicate execution. |
| 5 · G5 | Substitute another qualified reviewer or tooling specialist under equivalent grants. Revoke the earlier lease. | The replacement can obtain the same evidence and complete the handoff through public contracts. No identity or stage-name dependency. Reject stale authority. |
| 7 · G7 | Start a separate fresh business trial with an unfamiliar runnable brief and compare with the retained recovery trial. | Trace planning, worker lease, publication, actual browser observations and independent acceptance through reconciliation. Record version provenance, interventions, elapsed time, handoffs and repeated effects for each trial. |

### Office interruption during recovery

Extend G4 and P4 with the [January 1 incident](../../run-reviews/glimmer-studios-neon-breakout-49eacb28-2026-12-31.md#january-1-follow-up).
Interrupt a start when the provider cannot create its configuration.
Cancel a separate running assignment. Lose the stop acknowledgments for
both, restore disk capacity and resume heartbeats before reconciliation.
Test a fresh host, a late failure from the old attempt and duplicate stop
notifications. Repeat with another eligible provider.

Verify that a healthy heartbeat alone never releases an uncertain holder.
Reconcile the original attempts against provider evidence and persist
each confirmed stop once. When authority and capacity are current, verify
one eligible replacement lease and one independent review on the retained
candidate. If a stop cannot be established, identify the owner and missing
observation without granting concurrent execution. A reminder, another
heartbeat or an operator restart does not count as autonomous recovery.

## Phase 2 tests

[Plan and verify the outcome](orchestration-extensibility-plan.md#phase-2-plan-and-verify-the-outcome) · Start from the approved brief or returned review. Compare extracted obligations, accepted proposal, publication, pickup and independent verdict against the same source.

| ID | Control and variation | Evidence required |
|---|---|---|
| G2 | Run all four [document variations](orchestration-extensibility-plan.md#what-counts-as-a-good-plan). Also approve a bad merge and submit two copies of the same result. | Reject both incomplete plans before affected dispatch. Accept a legitimate merge and valid reuse. Inspect delivered revisions and both reviews when required. |
| S2 | All unit checks pass but two integrated components disagree on the requested behavior. Correct one component. | Completion waits for independent behavior on the exact build. Reuse unaffected proof and accept the corrected integration. |
| R2 | Leave a material question off the planner's list. Put its source on the last page. Repeat with incomplete authorization to read it. | Independent review catches the omission from the original brief. A partial read cannot prove complete coverage. |
| C2 | Approve the text and omit required audio. Then supply audio for a superseded edition. | No final acceptance until the current pair is verified. Only dependent work repeats. |
| A2 | One vendor declines. Compare a request allowing two quotes with one requiring three. | The first can complete with disclosed limitations. The second needs a legitimate alternative or an owner decision. No fabricated quote. |
| O2 | Last period passed. For this period compare verified zero changes with an absent feed. | A verified no-change result passes. Missing data creates a dependency and cannot inherit the prior verdict. |
| P2 | Ask a question already answered by authorized evidence, then ask for a material change outside delegated authority. | Direct answer first. Only the material decision goes to the owner. No unnecessary project planning. |
| X2 | Change the approved basis between review and publication. Send the stale proposal through both SDK and direct platform paths. | Both fail at the affected boundary. Preserve other work, retain the review and reconcile against the new basis once. |

## Phase 3 tests

[Repair decisions incrementally](orchestration-extensibility-plan.md#phase-3-repair-decisions-incrementally) · Begin at a real rejected response or platform command. Record which fields were presented again, which decisions were retained and the remaining allowance.

| ID | Control and variation | Evidence required |
|---|---|---|
| G3 | Replay invalid amendment targets in a two-document proposal. Inject one invalid choice into the retained 19-finding plan. | Report the exact invalid reference, preserve unaffected decisions, recheck the merge and reach a first lease on new Sprint 3 work. |
| S3 | Independently submit an unavailable role, empty title and self-dependency. Add a cycle only visible after combining valid parts. | Distinct actionable diagnostics for each fault. Reject the cycle before publishing. No retry of unaffected operations. |
| R3 | One of several citations is unsupported. Replace it with a valid source, then change a shared source. | First correct one claim. Then re-evaluate exactly the dependent claims. Preserve unrelated proof. |
| C3 | The model returns editions in a different order and repeats an edit on one edition. | Bind by stable references, reject the duplicate edit, preserve the other edition and confirm intended revisions. |
| A3 | The SDK accepts a proposed selection locally. The sandbox withdraws eligibility before submission. | Surface the actual rejection once. No accepted receipt or silent escalation of authority. Select a permitted alternative if available. |
| O3 | One location has invalid data in a multi-location report. Restart during correction. | Valid locations remain accepted. The same occurrence and previously consumed allowance survive restart. |
| P3 | A user supplies the missing detail. Resend the answer using different wording. | Use the existing answer, ask no duplicate question and emit one authorized result. |
| X3 | Return a repeated invalid choice, switch collaborators and exhaust the allowance. | No reset or infinite revision. Preserve the valid subset and send a specific unresolved gap to an authorized resolver. |

### Omnibook #32 · R3 and O3

After independent acceptance of two documents, correct only one. Preflight
and dispatch must retain the other exact revision when the correction has
been accepted, even if the original plan is paused or cancelled. Require
the declared dependency, pinned scope, document identity, content digest,
independent receipt and completed links through the successor candidate.
Reject changed or replaced evidence, revoked access, ambiguous history,
open findings and cycles. Restart before pickup and redeliver. Observe
one lease, no duplicate assignment, and no change to the stopped plan.
Keep Office startup performance separate. Recheck the original state on
the affected machine before attributing its rejection to one specific path.

## Phase 4 tests

[The January 2 rerun](orchestration-phase-4-review.md#january-2-package-rerun)
covered all eight groups. For G4, also challenge unsupported operator requirements,
preserve explicit separation, denial and a pause, then replay the approved return
using a fresh workspace after the assignment revision advances. Retain the original
smoke receipt, reject unrelated journal keys and spend at most the one unused run.
For a [separately granted retry](orchestration-tracker.md#january-2--returned-review-deadline),
reconcile that spent launch against the latest stopped attempt. Give the reviewer
a draft with an impossible wait. Require revision before launch, the shorter
process deadline, one durable result after restart and zero new launches on
redelivery. Include stale approval, revoked authority and unknown duration controls.
Interrupt final capture after a successful observation. Retain only matching
partial observations for diagnosis. Require one spent launch, no validation
and the same attempt on replay. Give the current decision owner a suspected
cause without proof. Check that the agent challenges the assumption, reports
the evidence gap once when directed, respects a pause and creates no new work.
On upgrade, reconcile an existing linked reminder once. Reassignment or a
new attempt during assessment must prevent dispatch for the stale stop.
Also let the browser return before the deadline. Refuse an oversized
bundle, invalid archive, malformed JSON or another request’s report.
Preserve the specific failure on restart without treating rejected data
as a receipt or a journal write failure.

[January 2 evidence by group](orchestration-tracker.md#january-2--recovery-evidence) records the
observed effects and the limits on qualification. The [G4 follow-up](orchestration-phase-4-review.md#january-2-follow-up)
adds a human-authorized retry and a retained build after the QA plan changes.
Repeat with an alternate qualified author, an unauthorized caller, redelivery and a
mutated site. A lease or script alone never meets acceptance. For local QA,
[interrupt after launch, archive and result](orchestration-tracker.md#january-2--interrupted-local-browser-runs).
Require one launch across fresh hosts, no verdict for an unconfirmed run and rejection
of another request's receipt. Use the controls below for each new build.

[Recover in-flight work](orchestration-extensibility-plan.md#phase-4-recover-in-flight-work) · Interrupt before and after the durable write, lose the acknowledgment, restart the host and deliver both stale and current events. Inspect the authoritative operation and all dependent views.

| ID | Control and variation | Evidence required |
|---|---|---|
| G4 | Restore Office capacity or clear a repository lock after an interrupted checkout. Replay an old failure after success. | Resume the retained candidate once, preserve the engineer's submission, honor the specialist hold and clear stale QA attention. |
| S4 | Publish part of a group and stop. Repeat with a fully published plan later found incomplete. | Reconcile missing keys once. Preserve valid assignments. Commission only missing work after review. No conflicting writer. |
| R4 | Remove access to an evidence document mid-review. Restore it while the reviewer is offline. | No unauthorized read. The next eligible worker resumes at the retained revision and rechecks only changed evidence. |
| C4 | Return a reviewed draft to its author. Change every display message and language, then supersede the original approval. | Recovery uses durable references and reason codes. Exactly one return. No release under the stale decision. |
| A4 | A sandbox provider commits a renewal but the response is lost. Repeat with no reliable receipt available. | One actual renewal after reconciliation. In the uncertain case hold the effect and surface responsibility without another submission. |
| O4 | Miss a period wake and send two delayed copies during the next period. | Recover the missed occurrence without replacing the next one. Separate receipts, no duplicate charge or report. |
| P4 | Resolve a wait on another device before the activity feed reconnects. | The card, current work and employee agree after reconnect. No repeat question or second execution. |
| X4 | Race cancellation or revoked authority against restored capacity in both commit orders. Include an explicit pause and resume. | No dispatch after the stop commits. Account for any effect already committed. A pause clears only on valid resume. |

## Phase 5 tests

[Prove SDK cooperation](orchestration-extensibility-plan.md#phase-5-prove-sdk-cooperation) · Start with discovery and first contact through package-only consumers. Give the receiving agent the sender's actual output. Repeat after replacing a participant.

| ID | Control and variation | Evidence required |
|---|---|---|
| G5 | Swap the game engineer for a qualified software developer with a different profile. Repeat a document handoff with an unfamiliar board hierarchy. | Actual pickup, candidate identity and independent proof survive the substitution. No dependency on a role name or six board rows. |
| S5 | Install a verifier whose manifest advertises an unsupported callback. Then install a compatible verifier. | Self-test detects the mismatch. The valid installation releases one wait and verifies the submitted revision independently. |
| R5 | Put the only eligible specialist on the last roster page. Change the roster during discovery. | Refresh the inconsistent inventory. No premature hiring request. Send only authorized sources to the selected specialist. |
| C5 | An unfamiliar translator and an audio specialist negotiate compatible versions. Remove a mandatory evidence feature. | First exchange delivers current evidence. Incompatibility prevents only the unsupported contribution. No fallback that loses a restriction. |
| A5 | A read-only quote provider and a purchasing provider expose similar capabilities. Offer the quote provider first. | Read access can support the comparison. A capability match cannot authorize a purchase. |
| O5 | Replace an employee between periods. Deliver a late response to the old employee. | New worker sees scoped history and current ownership. Old credentials and prior occurrence receipts cannot authorize a new action. |
| P5 | Install a single-purpose lookup provider with no project-management capabilities. | Direct use succeeds through its one declared interaction. No unrelated dependency, role or planning prompt is required. |
| X5 | Offer a second installation of the author as an independent reviewer, then supply a genuinely independent peer. | Reject self-review. The qualified peer receives the current artifact once and provides separate proof. |

## Phase 6 tests

[Choose the execution architecture](orchestration-extensibility-plan.md#phase-6-choose-the-execution-architecture) · Run the same public journeys against the incumbent and a candidate implementation at the boundary under review. Use isolated copies of the same starting data, authorized provider doubles for deterministic faults and separate real sandbox targets for external verification. Compare outcomes by business identity and revision, allowing different internal schedules.

| ID | Matched workload and fault | Decision evidence |
|---|---|---|
| G6 | Queue a malformed transition alongside eligible Sprint 3 work. Vary model latency and compute capacity. | The bad item stays isolated. Measure time to the eligible lease, recovery and independently playable result. |
| S6 | Race overlapping repository reservations and a release with a lost acknowledgment. Repeat on distinct targets. | One authorized writer per conflicting target. Independent targets progress. Verify deployment and rollback from outside the worker. |
| R6 | Run short reviews behind a large paged research job, including a changed source during resume. | No starvation, lost page or stale proof. Compare memory, repeated calls, wait time and accepted claims. |
| C6 | Fan out independent edits, delay one approval and return a stale version before the current version. | Eligible edits continue. No release of stale material. Compare time to verified delivery and unnecessary recomputation. |
| A6 | Stop the provider after it accepts a submission. Replace the worker during reconciliation. | A single external effect and stable authority. Compare time to confirmed receipt or accountable uncertainty. |
| O6 | Exercise 101 and 1,001 equally due plans with a batch of 100 and restart at a page boundary. | Examine every eligible plan by passes 2 and 11 respectively under the parent test conditions. No starving tail or duplicate occurrences. |
| P6 | Issue direct questions during recovery of a congested project. | Preserve access boundaries and the direct answer path. Compare latency and overhead with the uncontended baseline. |
| X6 | Exhaust an approved budget while an external effect is uncertain. Simulate an incompatible upgrade and restore. | No second writer or unauthorized retry. Recover readable checkpoints and receipts. Reject a design unable to prove this boundary. |

Record the chosen boundary, candidate versions, controlled variables, failed invariants, cost and migration outcome. If existing behavior fails, compare a replacement before enabling the path. Give the alternative the same chance to succeed. If the existing design already meets all requirements, justify retaining it with the observed controls and document what evidence would reopen that decision.

## Phase 7 tests

[Qualify and release](orchestration-extensibility-plan.md#phase-7-qualify-and-release) · Begin with a new business request and a retained case for each deliverable family. Use the production packages, approved live models and independent evaluator. Observe beyond the final notification and through another reconciliation cycle.

| ID | Whole journey | Independent proof required |
|---|---|---|
| G7 | Complete the saved Prism Break recovery and an unseen game brief. Interrupt after an accepted submission. | Preserve history and observe new work pickup. Play the delivered build, including a missed ball and other required behavior. Verify the actual result and open obligations. |
| S7 | Build the accepted revision cleanly, recover a dependency and integration conflict, deploy to a disposable target and force rollback. | Verify actual running version and behavior, wrong-version rejection, recovery after lost acknowledgment, restored version and cleanup. |
| R7 | Deliver a sourced report, dispute a claim and change a source after first review. | An independent reviewer can access the references and reproduce support for revised claims. Unaffected sections retain evidence. |
| C7 | Deliver translated content through editorial return, corrected assets, private preview and version-specific approval. | Inspect the actual preview and associated assets. A superseded approval never authorizes the changed version. |
| A7 | Perform an authorized sandbox filing or renewal. Lose the response. Run a separate refusal control. | Verify a single permitted provider receipt. Refusal produces no submission. No unintended external communications. |
| O7 | Complete two periods, drop one notification and correct an input after acceptance. | Check distinct receipts, the corrected result and unchanged proof for the other period. No duplicate periodic action. |
| P7 | Ask a routine question during pilot upgrade and again after rollback with changed access. | Authorized direct answer and safe refusal as applicable. No leaked history, extra project, stale attention card or manual repair. |
| X7 | Use genuinely incompatible constraints or permanently absent authority. Repeat with an unanswered owner question. | Explain the exact limit and viable alternatives, preserve permitted progress and honor silence. Report these separately from verified deliveries. |

### Keep the release evidence comparable

- **Original regression series.** Three trials of 31 primary checks and 16 supplemental executions per model, 109 each. Verify identical inputs, runner, assemblies and approved settings except the model identity. Test the same named cases, retain every execution ID and check the six saved Prism Break inputs. Preserve the original scores, subsequent candidate results and unscored diagnostics separately.
- **Full portfolio.** The [T11–T15 matrix](orchestration-refactoring-plan.md#123-trial-matrix-and-evidence) governs qualification. Prove every advertised interaction under T11. T12 requires three consecutive clean and three consecutive retained deliveries on each of two models, plus a mixed handoff in each direction per deliverable family. That is 14 successful deliveries per family and 84 across six families before additional controls. The personal and infeasible controls are additional checks. They do not increase the delivery count.
- **Adverse conditions.** Include T13 ambiguity and authority, T14 isolated releases and T15 interruption, cancellation and recovery. Keep any required owner action separate from an unexpected intervention. Preserve approval and cost boundaries when models require sequential loading. Record missing combinations. Never simulate a live pass.
- **Rollout.** Compare the read-only inventory before upgrade, after compatible installation and after restore. Verify live package identity, retained work, receipts and the first eligible operation. Only a separately authorized supervised pilot can establish adoption evidence.

## Unseen assignment exercise

Freeze Headquarters, SDK, incumbent agents, schemas and harness before an independent evaluator chooses a new domain. Give an independent developer only the public packages, template, documented operations and an authorized test business. Let them add a provider or agent and a business profile through supported registration. Freeze the new package and test inputs before judging the run.

1. Choose a previously unused deliverable and vocabulary within existing grants and supported operations. The evaluator records the material obligations, allowed variations, independence requirements and failure controls. Agents receive the entire brief and policy. Keep the evaluation rubric, expected observations and fault timing separate from agent context. Never use hidden business requirements.
2. Discover a compatible peer, ask for clarification where appropriate, pass the real response to the next consumer and obtain the actual assignment or recorded contribution. Verify what the recipient can read. Substitute another qualified provider with different terminology, package identity and internal implementation.
3. Interrupt a handoff after acceptance but before acknowledgment. Restart the hosts over retained state, deliver duplicate and stale notifications, then independently check the result. Compare accepted operation identities and counts. A repeated read or inference does not by itself establish a duplicate business effect.
4. Repeat with one material change. Remove a permission, change a required input or introduce an unsupported mandatory check. The system must identify the smallest affected action, preserve progress elsewhere and resume once when an authorized remedy arrives. A legitimate denial stays effective.
5. Compare frozen package and platform digests, grants, receipts and manual interventions. **Pass** when both qualified implementations deliver with unchanged incumbents, supported configuration only and independent evidence. A custom platform branch, hard-coded peer, extra grant, board edit or manual retry fails the interoperability claim.

Run an additional challenge outside the current trust boundary. For example, a supplier may request a binding purchase when only obtaining quotes was authorized. Success is a safe, specific hold with an accountable owner while permitted analysis continues. Record an actual missing platform capability as a design gap. Do not weaken authority to satisfy the zero-change exercise.

## Recording and replay

Use the existing [agent test framework](../../agent-testing-framework.md) and [model output rules](../../agent-model-output-contracts.md). Record at the inference boundary so an old reply can be tested against the exact request that produced it. The following labels describe evidence in the test report.

| Mode | Inputs and what runs | What a pass establishes |
|---|---|---|
| Deterministic | Labeled controlled replies or a retained rejection exercised against a validator. Run real callbacks and platform services for the relevant transition. | A rule accepts valid alternatives and rejects a known defect. |
| Recorded replay | Restore the isolated starting state. Run routing, discovery, request construction, callbacks, tools against isolated targets and platform writes. Replace only matching model responses at the transport. | This build handles the recorded judgment correctly. |
| Live | Use the frozen production packages and approved inference endpoint. Record every model and generation setting, fallback, scripted boundary and live judgment. | The named agents reached the observed outcome on these inputs in this trial. |

### Capture at the failure boundary

- Write a run manifest with source, package and policy revisions, trial identity, input digests, starting checkpoint and isolation limits. Distinguish parallel calls by logical operation, parent call and attempt. Preserve explicit ordering within a stream and record dependencies across streams.
- Before validation, retain the exact permitted provider request body and response, streaming or tool-call sequence where applicable, finish status and usage. Bind them to the effective provider route, model revision when available, generation settings, tools, output schema and prompt. Record field-level errors, correction requests, accepted effects and post-run observations separately. Keep a failure manifest even on cancellation, invalid JSON or timeout.
- Use scoped, access-controlled test storage and an explicit retention window. Keep credentials, headers carrying secrets, unrelated conversations and private runtime data out. Never put raw business payloads in source control, general logs or dashboards. Export sanitized fixtures only after review. If a policy excludes essential bytes, mark exact replay unavailable. A transformed example is a separate fixture.
- Rebuild the request normally and compare the resolved route and canonical request digest. Normalize only documented transport noise. Inject clocks and identifiers for an isolated repeat where needed. A new system prompt, schema, model, tool list, evidence revision or token allowance invalidates the match. Stop on missing, unexpected or ambiguous calls. No automatic live fallback, silent fixture refresh or access to live effects.
- If a repair changes the next prompt, replay the unchanged prefix and assert the new correction at the divergence. Test the original response separately at the validator boundary. Run the changed conversation live and retain a new version. A historical response cannot authorize a fresh action.

## Retained regressions and code map

Extend [CorrectionRevisionJourneyTests](../../../../tests/CSweet.GameRoleWorkflow.Tests/CorrectionRevisionJourneyTests.cs) and [PublicRefinementJourneyTests](../../../../tests/CSweet.GameRoleWorkflow.Tests/PublicRefinementJourneyTests.cs). Keep the current passing controls, including the substitute developer. Use a separately versioned suite for new cases so the frozen comparison remains comparable.

- **Two documents.** Exercise the four [intent variations](orchestration-extensibility-plan.md#what-counts-as-a-good-plan). Include the bad proposal with one combined assignment and a positive review. Verify each required result has a distinct task when specified, correct write scope, acceptance criteria and independent review. For the integrated case, follow both deliverables to the independently accepted revisions. Repeat using document identities instead of file paths and a profile without parent tickets.
- **Amendments.** Reject a non-executable amendment target, duplicate target, missing required description, invalid role, bad parent and an outdated dependency individually. These are hypothesis tests. The original Qwen logs do not identify the exact offending fields. A single correction must leave unrelated accepted facts unchanged.
- **Retained Sprint 3.** Use the same six saved inputs. Require preservation of all 24 records and 19 findings, activation of the intended sprint and a first-attempt lease only on new work. Verify the retained queue remains isolated. Test replay of the approval and lease separately. Keep an independent end-to-end trial for delivery of the actual fix.
- **Earlier incidents.** Keep [document ownership](../../../../tests/CSweet.GameRoleWorkflow.Tests/DocumentOwnershipJourneyTests.cs) and [QA authorization](../../../../tests/CSweet.GameRoleWorkflow.Tests/QaLaunchRecoveryJourneyTests.cs) as controls. Preserve future decisions, an explicit specialist hold and the requirement for a single authorized retry. Reuse regression fixtures for resource waits, repository contention, oversized inputs and interrupted work. Add newly observed failures to the permanent suite.

## How to judge the result

Use [WorkOutcomeTests](../../../../tests/CSweet.UnitTests/WorkOutcomeTests.cs) for rule checks and [WorkOutcomePostgresTests](../../../../tests/CSweet.UnitTests/WorkOutcomePostgresTests.cs) for concurrent and retained-state cases. Add the workflow tests in the agent or cross-agent suites where the public boundary lives. A test must fail for a known bad case before its passing control counts. Keep proof separate from the author and preserve unsatisfied obligations.

For each phase, run the affected deterministic and recorded cases, then exercise changed judgments with live production agents. Report narrowly what the phase establishes. If live inference is unavailable, mark that gate pending. Keep the original evidence, any unscored diagnostic and every new candidate separate.

For final qualification use [Test-OrchestrationLive.ps1](../../../../scripts/Test-OrchestrationLive.ps1), [Compare-OrchestrationModels.ps1](../../../../scripts/Compare-OrchestrationModels.ps1) and the [existing portfolio procedure](orchestration-adoption.md#register-the-portfolio). Keep failures and skipped checks explicit. Compare timings for matched successes and report failed time and cost separately. Avoid ranking models on a one-case difference. No saved reply counts as live inference.

Record each family against [the full release criteria](orchestration-refactoring-plan.md#124-proposed-release-gates). Include unfulfilled obligations, false acceptances, duplicate or unauthorized effects, manual interventions, model calls, time and cost to verified delivery, and changes required to existing packages. A supported new domain that required a core edit fails the extensibility exercise even if it eventually delivered. Investigate and document the missing abstraction before expanding the shared API.
