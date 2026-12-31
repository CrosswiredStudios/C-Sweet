# Outcome-driven orchestration for C-Sweet

**Revised implementation plan for review · December 30, 2026**

**Keep the business commitment stable while allowing the team to change its plan.** C-Sweet should be able to explain what was promised, what was verified, who owns each remaining gap and what will move it forward, even after every participating employee has changed.

[Architecture](#what-the-platform-must-remember) · [Ten recommendations](#the-original-ten-recommendations) · [Engineering phases](#implementation-sequence) · [Agent Test Harness](orchestration-extensibility-tests.md) · [Release decision](#release-decision)

This seven-phase sequence replaces the earlier nine-milestone proposal for the remaining [P9 work](orchestration-refactoring-plan.md#10-implementation-sequence). Phase numbers below refer to this revision. The [P0–P8 evidence](orchestration-baseline.md) and [original release criteria](orchestration-refactoring-plan.md#12-verification-and-release-criteria) remain in force. The phases organize engineering work. Businesses can take different routes to completion.

## Why change the order?

In the December 30 isolated comparison Glimmer passed 108 of 109 checks and Qwen passed 107 of 109. On a request for two independently reviewed documents, Glimmer reached publication with one executable assignment. Qwen exhausted its amendment allowance. A saved Sprint 3 revision also failed on Qwen. Later diagnostic passes could not reveal the original rejected fields.

Twelve additional synthetic checks against the frozen SDK 5.83.0 isolated a deeper constraint. Both permitted and explicitly prohibited merges passed structural validation. Both attempts to assign two contributions to one finding failed. Distinct file writes sharing a finding conflicted. Three different field errors yielded one broad correction message. These were local checks, separate from the live trials. They establish limits of the representation and diagnostics. They cannot identify Qwen's original bad values.

Start by separating **what must be achieved**, **how the team proposes to achieve it** and **what may be changed safely**. Capture reproducible evidence in every phase. Defer the engine decision until alternative implementations can be compared on the same business results and failures.

## The original ten recommendations

| # | Recommendation | Where it is proved |
|---|---|---|
| 1 | Check completeness against original intent even when every proposed item was published. | [Phase 2](#phase-2-plan-and-verify-the-outcome) rejects a positively reviewed but incomplete proposal. |
| 2 | Give approved obligations a durable identity and preserve their history. | [Phase 1](#phase-1-model-the-work) carries them across rewording, change and restart. |
| 3 | Separate understanding the request from deciding how to deliver it. | [Phase 2](#phase-2-plan-and-verify-the-outcome) challenges omissions using the full source before approving a route. |
| 4 | Support flexible relationships between requirements, findings and work. | [Phase 1](#phase-1-model-the-work) and [2](#phase-2-plan-and-verify-the-outcome) prove splits, merges, reuse and zero new tasks. |
| 5 | Give models the judgment and code the construction of valid records. | [Phase 3](#phase-3-repair-decisions-incrementally) removes redundant model-supplied fields. |
| 6 | Retain valid decisions and correct only the affected portion. | [Phase 3](#phase-3-repair-decisions-incrementally) preserves the retry budget and rechecks the combined result. |
| 7 | Combine independent semantic review with enforceable platform checks. | [Phase 2](#phase-2-plan-and-verify-the-outcome) checks admission and actual delivery separately. |
| 8 | Continuously reconcile outstanding work and recover when conditions change. | [Phases 4](#phase-4-recover-in-flight-work) and [6](#phase-6-choose-the-execution-architecture) prove safe resumption and progress under load. |
| 9 | Let unfamiliar qualified agents cooperate through public SDK operations. | [Phase 5](#phase-5-prove-sdk-cooperation) substitutes independent implementations with unchanged consumers. |
| 10 | Test the real workflow and measure verified results, failures and effort. | [Every phase](orchestration-extensibility-tests.md) has a harness gate. [Phase 7](#phase-7-qualify-and-release) qualifies complete deliveries. |

## What the platform must remember

Model the work as a graph of versioned relationships. Start with the existing records and explicit links. The graph describes how the facts relate. It does not require a new database, an additional status ledger or a fixed workflow language.

| Fact | Meaning and authoritative writer | What can change independently |
|---|---|---|
| Intent | Governance retains the approved brief, sources, exclusions and authorized changes. | An agent can propose a clearer interpretation without changing scope. |
| Obligation | Governance records an identifiable required result, accountable owner, constraints and acceptance policy. | One sentence can imply several results. Retain lineage across splits, replacement or authorized withdrawal. |
| Finding | The review or observation service records what somebody discovered and who owns resolution. | Several findings may concern one cause. An unrelated observation can follow its own path. |
| Plan | The planner proposes a revision linking open obligations to contributions, existing work, proof or justified waits. The authorized manager accepts a particular revision. | A rejected or superseded route leaves the original commitments intact. |
| Assignment | The work service binds a contribution to an eligible principal and tracks its attempts. | Reassignment fences the prior lease and preserves completed effects. |
| Dependency | The owning service records a prerequisite, the fact that can satisfy it and the next check. | Independent work remains eligible when one dependency is delayed. |
| Resource claim | The authorized resource service binds access to an actual target, operation and relevant revision. | Concurrent work can share context. Conflicting writes need coordination. |
| Evidence | The observing party records a result against the exact candidate and inputs. | Relevant changes can invalidate proof while preserving its history. |
| Acceptance | The designated authority applies the applicable policy and independent observations. | A task can finish while the business result remains open. |

**Example.** One complaint concerns inaccessible onboarding. A writer corrects a transcript, an engineer repairs keyboard navigation and a reviewer tests the experience. One person owns the resolution. The two writers have distinct targets. The verifier may need both results together. If one change also resolves an earlier complaint, reuse the observation where its scope permits. If the writers later edit the same revision, coordinate their writes regardless of which complaint led to the work.

### Two processes that work together

1. **Business reconciliation.** On an approved change, review, new observation or completed contribution, determine which results lack valid proof. Reuse valid work. Ask an eligible employee to interpret ambiguity, choose a route or revise the affected part. Resolve routine facts from authorized sources. Escalate only a decision outside delegated authority.
2. **Execution and recovery.** Headquarters checks prerequisites, authority, budgets, claims and capacity. The authorized service commits an effect and its wake notification together where it owns both. For external effects it records intent first and reconciles provider receipts. Recheck current state on notification and reconnect. A recorded result feeds business reconciliation.

An agent owns judgment about the work. Headquarters owns permission and durable state transitions. Use a single writer per fact. The UI, scheduling and recovery read those facts with consistent revision rules. Never let an agent's summary, a notification, an elapsed timer or a remembered answer confer authority.

## Where a change belongs

Use the narrowest extension that can handle the change. A new domain is a reason to exercise an existing boundary before expanding it.

| What changed | First place to implement it | Example |
|---|---|---|
| Subject, language, quality judgment, preferred collaborator or method | Agent expertise and authorized source documents | A translator decides whether a warning preserves the original meaning. |
| Local vocabulary, work hierarchy, review policy or evidence expectation | Existing board type catalog or versioned business profile, within supported rules | A studio uses shots and sequences. A research team uses briefs and reviews. |
| New ability, external format or integration | Separately packaged capability with bounded inputs, outputs and declared effects | A specialist checks captions. A connector reads a supplier's delivery receipt. |
| Repeated interaction that independent packages cannot express reliably | Small optional SDK contract with a second independent consumer and compatibility tests | A common way to identify the precise part of a proposal needing correction. |
| New privilege, irreversible effect, isolation requirement or guarantee no existing trusted writer can enforce | Explicit platform design and migration review | A transfer of funds needs an authorized commitment and independent reconciliation. A plugin cannot grant itself that power. |

**Keep the shared rules small.** Headquarters owns authority, current revisions, isolation, accepted effects, leases, budgets and the conditions for final acceptance. Agents interpret intent, choose collaborators, decompose work and judge evidence within their grants. The SDK supplies reusable tools and describes choices. An agent can use another SDK implementation that honors the same public contract.

- A core change must identify the guarantee at risk, show why existing extension points cannot express it, and include a counterexample from another kind of work. A genuine safety gap can require immediate containment.
- Avoid a global list of professions, products, artifact types, lifecycle stages or known model phrases. Keep examples, display names, preferred order and domain rubrics outside platform routing. A business can explicitly require a particular approver or separation of duties.
- Use the smallest supported policy constructs. A novel judgment can be delegated to a qualified reviewer with a scoped evidence request. An unsupported mandatory restriction stays visible and prevents the affected action. Never silently discard it or execute arbitrary policy code supplied by an agent.
- A single personal request retains its existing record. A recurring service binds proof to the relevant occurrence. A project can have many deliverables and changing dependencies. Add coordination only where the work requires it.

### How much process does this job need?

Use current authority, uncertainty, dependencies and consequences to select the checks. Keep those decisions observable. Keep the examples below in the test suite and let the engine apply the same checks to unfamiliar situations.

| Situation | Smallest sufficient path |
|---|---|
| An employee can answer a question from a source the requester may read. | Check access and the current revision, answer with a reference and stop. No planning session or independent model call is needed. |
| A team must produce several independently accepted results. | Review coverage against the brief once. Reuse that review while the relevant basis remains valid. Recheck each result when its evidence arrives. |
| A routine conversation turns into a request to commit money. | Preserve the conversation and prior research. Check authority at the proposed commitment. A missing approval holds the commitment alone. |

If the next request can be satisfied by an existing path, reuse it. A new capability does not automatically require a database column, workflow stage, prompt, status or user setting. Measure extra calls, handoffs and waiting time on the simple case as well as on complex recoveries.

## What counts as a good plan

Consider four versions of essentially the same request. An effective system must produce different valid outcomes when the intent changes.

| Approved intent and current facts | Correct behavior |
|---|---|
| A controls guide and scoring correction each need a separate review ticket now. | Require two distinct, independently reviewable assignments covering the right content. Reject one merged assignment, two copies of the same assignment and a silent deferral. |
| Both corrections may go in one handbook under one review. | Allow one task with evidence for both requirements. Also accept a justified split. |
| The controls guide already has valid, independently accepted evidence. Only the scoring reference needs correction. | Reuse that proof if permitted by the current request. Create only the missing work. |
| The scoring change awaits a decision. The guide is independent. | Keep the decision open with its owner and wake condition. Progress the guide. Separate tickets alone imply neither simultaneous starts nor different authors. |

The test fixture happens to create a parent and story for each task. Six database rows are incidental. Check the two independent assignments, their scope, the required reviews and the actual results. Retain a separate test that the selected board profile creates its promised hierarchy.

### How to carry intent through execution

1. **Capture the source once.** Keep approved sources, changes and decision references with the current basis. Use [WorkOutcomeService](../../../../src/CSweet.Infrastructure/WorkManagement/WorkOutcomeService.cs), `WorkOutcomeBasis` and `PlanningObligationCatalog.Bind`. A sentence may contain several deliverables. The number of sentences, files, findings or tickets cannot determine the number of commitments.
2. **Make material constraints explicit.** A qualified agent proposes source-linked interpretations. For the first example, record the two outputs, the requirement for separate review tickets and when each is needed. An independent reviewer checks for omissions against the original source, including anything the first agent never listed. Use existing authority for routine interpretation. Resolve conflicts with the authorized owner only when necessary. A planning interpretation cannot change approved scope.
3. **Reconcile before generating work.** Read the complete current inventory through `ReadAllWorkOutcomesAsync` and scoped references. Account for accepted proof, existing commitments, open work, conflicts, waiting decisions and remaining gaps. Keep findings distinct from approved obligations. A duplicate finding can point to an existing obligation. An unrelated one can remain a separate issue.
4. **Propose only the difference.** Allow zero, one or many assignments. One result may support several requirements and one requirement may need several results. A promise to do something later needs an owner, next action and review trigger. It cannot satisfy work required now without authorization.
5. **Review the mapping before writing.** A reviewer tests whether the proposed work actually addresses the source. Code checks the explicit relationships, authority and current basis. Show any gap against its source and proposed assignment. Approve an independent subset only where policy allows and the outstanding part remains owned. Preserve the business rule when a set must be accepted together.
6. **Check reality after writing.** Reconcile intended item keys with the actual board, assignments and receipts. Recheck prerequisites at claim. Independently verify actual results against the current obligations before closing the request. A plan, a lease and a passing component test each prove different facts.

Use three distinct questions throughout the UI and APIs. **Is the requirement accounted for? Can this work start? Has the result been independently accepted?** A supplier wait can answer yes, no and no. An unrelated task can still run.

## Changes to the public contract

Start with the existing operations in [the original contract design](orchestration-refactoring-plan.md#92-public-operations). The following are information requirements for a prototype. Reuse current records and document references wherever they carry the same meaning. Confirm each missing field with a failing test before expanding a package.

| Information | Authoritative source and proposed change | Consumer behavior |
|---|---|---|
| Approved meaning and restrictions | Governance owns the outcome key, source revision, policy and authorized changes. Bind any reviewed breakdown to that basis, with source references and separate identities for independently required results. | The planner may propose interpretations. A new proposal cannot weaken a restriction or retire an obligation. |
| Intended coverage | The proposal references existing evidence, work or stable proposed item keys. Carry the reviewed mapping from each required result to its intended coverage, including any relationships that must remain separate. | Use references while items are provisional. Bind to actual IDs through publication receipts. Keep the rationale in the referenced review document. |
| Permission to publish | The current authorized owner accepts a specific proposal digest, coverage basis and applicable restrictions. Headquarters validates that decision at the write boundary. | Reject a changed proposal or stale authority. A compatible retry reuses the receipt. No generic Boolean can override a missing mandatory relationship. |
| Correction | Extend existing contract errors with a stable reason, affected reference and field, allowed choices or corrective action, and the observed revision where needed. | Correct only affected judgments. Human-facing explanations can vary by language. Never parse prose to decide whether a retry is allowed. |
| Proof and progress | Actual effects remain with their existing writers. `WorkOutcomeCoverage`, `WorkOutcomeProof` and the current evidence policy govern acceptance. | Use operation receipts to reconcile work. A successful operation cannot supply its own independent verdict. |

Keep identifiers, dates, revisions, keys, grant checks, role catalogs and dependency indexes in code. The model chooses among eligible references or explains why none apply. Retain stable references across a reordered response. Pin the negotiated contract version, preserve unknown optional information when forwarding, and reject unsupported required semantics before any effect. Large material stays behind scoped document references. A reference conveys no permission.

## Implementation sequence

Proceed in order. Start every phase with the failing example and a valid control. Use the [common Agent Test Harness protocol](orchestration-extensibility-tests.md#how-each-phase-is-tested) and that phase's eight scenario groups. Review actual effects before moving on. A missing live judgment keeps the relevant gate open. Capture evidence and enforce each new boundary in CI from its first change. If an existing path already passes, preserve the test and skip redundant infrastructure.

The first end-to-end implementation follows a returned planning proposal through independent acceptance. In parallel with that example, challenge the same design with research, content, administrative, recurring and personal work. These contrasts determine which responsibilities belong in shared code.

### Phase 1. Model the work

**Goal.** Represent the correct result even when the number of findings, assignments and writers differs. Governance, work contracts and the SDK own this phase.

1. Inventory the existing paths through `WorkOutcomeService`, `PlanningObligationCatalog.Bind`, `FindingDisposition`, `RefinementRecovery.ScopeFor`, `EvidenceWriteScope.ConflictsWith` and [WorkEvidenceOwnership](../../../../src/CSweet.Infrastructure/WorkManagement/WorkEvidenceOwnership.cs). Convert the twelve observed outcomes into automated controls. Preserve detection of real writer collisions.
2. Prototype one accountable resolution per finding with links to zero or more contributions. A contribution may cover several obligations or findings. Give provisional contributions stable identities scoped to the accepted basis. Bind them to durable work IDs on publication. Keep one authority for each resolution. Distinguish concurrent proposals from competing attempts to resolve the same finding twice.
3. Separate coverage links from exclusive resource reservations. Read-only analysis may require no editable file. Enforce actual document, repository or provider boundaries through the owning service. Test collisions at publication and effect time, including concurrent transactions. Never relax an existing exclusive claim merely because the finding link changed.
4. Keep compatible readers for existing single-target dispositions. Translate an unambiguous record once. Preserve original IDs and guard against partial upgrades. If an old client cannot enforce a required relationship, retain it for supported work and expose the affected compatibility gap. Run proposed writes in isolation and compare current records read-only.

**Harness gate.** [Phase 1 tests](orchestration-extensibility-tests.md#phase-1-tests) must distinguish valid alternate plans from invalid ones through real callbacks. Reopening a case preserves identity and proof. Reordering the same request cannot duplicate a resolution. Keep the existing writer until these properties are shown.

### Phase 2. Plan and verify the outcome

Include the [Neon Breakout #8 regression](orchestration-extensibility-tests.md#neon-breakout-8) in the phase gate. Verify a directly served application with the production review and QA callbacks. Separate the candidate from the reviewer's instruments and distinguish approved requirements from optional methods. Keep the original project intact for Phase 4. Carry the same incident into Phases 3, 4, 5 and 7 under the linked acceptance criteria.

**Goal.** Detect omissions before dispatch and verify the delivered business result. Planning agents, authorized managers, independent reviewers and Headquarters share distinct responsibilities.

1. Assemble the current authorized basis with `ReadAllWorkOutcomesAsync` and scoped source references. A changed revision, missing page, inaccessible source or incomplete brief needs an explicit next action. Have a qualified reviewer compare the interpretation with the original material, including obligations entirely absent from the draft. Do not use the draft's own list as the answer key.
2. Let the planner offer alternatives, including reuse of accepted evidence, links to existing work, a justified wait or no new work. Preserve explicit requirements for timing, independence, sequencing and proof. Record which restrictions come from the approved source and which are discretionary choices. Permit a different valid team or decomposition.
3. Replace blanket approval as the only semantic decision in the Producer's `RemainingWorkRefinement.cs` path. Give the reviewer the source, current work and coverage mapping. Return precise gaps with references. At admission, check the current decision, mapping, authority and constraints through the SDK and again at the trusted platform boundary. Use `ReconcileWorkOutcomesAsync` on authorized coverage changes. An omitted mandatory link must fail even through a direct platform client.
4. Extend `RefinementPublication.AcceptAsync` and `ScopedWorkRefinement.PublishReviewedAsync` where needed. Reconcile actual item keys with the accepted group. Reserve and publish idempotently. A group required together cannot execute partially. Permit unrelated independent groups. Check claim eligibility again and require independent acceptance of the actual result, including integrated behavior when necessary.

**Harness gate.** [Phase 2 tests](orchestration-extensibility-tests.md#phase-2-tests) follow the actual output beyond the first lease to acceptance. Prove both a false approval being stopped and a valid unconventional plan being accepted. Compare the result against the original request after a changed brief.

### Phase 3. Repair decisions incrementally

**Goal.** Preserve useful work and give the model only the remaining judgment. SDK and agent maintainers own the construction and correction paths.

1. Offer bounded eligible references for targets, capabilities and dependencies. Code derives the identifiers, parent structure, revisions, budgets and board indexes. Keep domain judgment with the selected contributor. A choice outside the offered set must explain the missing capability or return for correction.
2. Use the same validation semantics in `RefinementRecovery.ReviseAsync`, `PlanInPartsAsync`, `ApplyAmendments` and `ScopedWorkRefinement.Validate`. Replace generic messages with a reason, affected reference, exact field and eligible remedy. Transport validation, semantic disagreement, stale input and denied authority require different responses.
3. Extend `DecisionBatches.ResolveAsync` and retained decisions to bind each accepted part to its inputs. Invalidate affected dependents only. Validate the combined proposal for missing coverage, cyclic dependencies, ownership and current authority before publication. A locally valid judgment remains provisional until its platform operation is accepted.
4. Persist correction expenditure before issuing another call. A new host, different employee or smaller batch cannot reset it. Return a platform rejection once to the responsible decision-maker within the existing allowance. On exhaustion, preserve valid work and identify an authorized resolver with the evidence already collected.

**Harness gate.** [Phase 3 tests](orchestration-extensibility-tests.md#phase-3-tests) record which fields and calls repeated. A localized error must leave unrelated accepted decisions untouched. Changed prompts require new live verification. Retain the original rejection as a separate regression.

### Phase 4. Recover in-flight work

**Goal.** An interrupted business can progress without a manual retry or the previous employee's private context. Headquarters, resource providers, agents and the UI must agree on responsibility.

1. Trace authoritative writers for the work item, lease, effect, decision, outcome and notification. Store the durable reason for a wait, owner, source revision, next action, wake condition, review deadline and remaining budget. In `QueueReturnedRefinementAsync`, remove dependence on an English block reason for new records. Retain identity, source, board and authority checks. Resolve legacy records from corroborating facts before acting.
2. Reconcile after an authorized state change or bounded reconnect scan. Events request a current read. Check leases, grants, dependencies and effects in the consuming transaction. Reuse an accepted operation's receipt. For lost acknowledgment, query the provider by operation identity. If the outcome is uncertain, isolate it and route evidence to the responsible operator. Never infer success or blindly repeat an external effect.
3. Repair partial and already published plans. Inspect what is covered. Preserve valid assignments, evidence, decisions and history. Add only missing contributions. If existing work needs two reviews, preserve the artifact, fence competing writers and separate the reviews or revise the affected assignment under authority. Respect cancellation, refusal and human pause.
4. Derive the board, activity, notification and eligibility views from the same facts. Reconcile stale cards. Show the business impact and next step. Ask a user only when a real decision needs their authority. A card or personal reminder cannot create a second execution path.

**Harness gate.** [Phase 4 tests](orchestration-extensibility-tests.md#phase-4-tests) cover old and new records, dropped and reordered signals, outage, restored capacity, revocation, cancellation and ambiguous external success. Compare effect identities with a clean run and check for reopened work after another reconciliation cycle.

### Phase 5. Prove SDK cooperation

**Goal.** A new provider or worker can contribute through public contracts without modifying incumbents. The SDK team and independent package authors qualify interactions.

1. Inventory published offers and actual callbacks. Exercise `CooperationProbe.CheckOfferAsync` on each claimed interaction. Check the installed manifest, package behavior and version negotiation. A tool provider can implement a narrow interaction. Keep optional behavior optional.
2. Discover through `AgentTeamContext`, `AgentTeammate.EffectiveCapabilities`, `RuntimeEligibility`, grants and current availability. Resolve all applicable pages and roster revisions before declaring a capability absent. Let the requester select a peer on expertise within policy. Recheck identity, access and independence at the sensitive operation.
3. Freeze incumbents. Give the public template and SDK to independent developers. Run the [unseen assignment exercise](orchestration-extensibility-tests.md#unseen-assignment-exercise). Transfer an active contribution to a qualified replacement without its predecessor's internal state. Check current proof and authority before resuming. An incompatible client must receive a specific reason and no unauthorized work.
4. Build and pack changed contracts and SDK versions, synchronize pins, test consumers with sibling references disabled and exercise representative older package versions. Keep role-specific knowledge out of common code. Generalize a new interaction only after different implementations demonstrate the same unmet need.

**Harness gate.** [Phase 5 tests](orchestration-extensibility-tests.md#phase-5-tests) must prove discovery, handoff, replacement and evidence through actual package callbacks. Record any core, client, prompt or configuration change. Keep capabilities requiring new authority outside the supported zero-change claim.

### Phase 6. Choose the execution architecture

**Goal.** Decide what to retain, replace or rebuild on measured behavior. Platform engineers and independent observers own the comparison.

1. Freeze the requirements established in phases 1–5. Identify the actual paths for publication, scheduling, leases, wake discovery and reconciliation. Compare the current implementation with an isolated alternative at the weakest demonstrated boundary. A new backend must be able to run the same business protocol. A replacement of the full execution subsystem is in scope if local boundaries cannot protect the guarantees.
2. Replay identical starting states, authorized actions, external observations, load, interruption points and cancellation orders against each design. Keep external effects isolated and single-writer. Use a non-writing observer for comparisons on retained snapshots. Run matched live trials where the choice affects timing or agent judgment.
3. Apply safety and liveness requirements first. Disqualify any candidate that silently drops an obligation, wrongly rejects a valid control, violates authority, repeats accepted work or loses safe recovery. Compare fairness, intervention rate, duration, provider use, cost per accepted result, operational dependencies and upgrade safety among survivors.
4. Record a decision per boundary with evidence for retention, replacement or further investigation. If no design qualifies, keep adoption blocked and revise the failing boundary. If a replacement wins, prove it through the earlier phase gates, exclusive writer transfer and rollback before treating it as the release candidate.

**Harness gate.** [Phase 6 tests](orchestration-extensibility-tests.md#phase-6-tests) compare the same business outcomes, fault schedule and budgets across implementations. Publish the failed controls and resource measurements. A faster incorrect outcome is a failure.

### Phase 7. Qualify and release

**Goal.** Establish which combinations are safe for supervised adoption. Release owners, independent reviewers and the pilot owner make separate decisions.

1. Freeze candidate packages, policies, model settings, tools, capacities, approval boundaries and evaluation rubrics. Repeat the original P9 series on both models. Keep new cases separately scored and preserve earlier failures.
2. Run [T11–T15](orchestration-refactoring-plan.md#123-trial-matrix-and-evidence) with the original independent assessment, full deliveries, unseen work, mixed handoffs, negative controls and fault injection. Record unavoidable owner choices separately from operational intervention and unattended success.
3. Rehearse package-only upgrade and restore on an authorized clone. Compare current obligations, leases, approvals, work and effects before and after. Qualify a supervised pilot separately. Hold all untested combinations. Record the supported families, interaction versions, provider configuration and rollback criteria.

**Harness gate.** [Phase 7 tests](orchestration-extensibility-tests.md#phase-7-tests) require proof of delivery for every claimed family, a separate report of justified stops and the [original release gates](orchestration-refactoring-plan.md#124-proposed-release-gates). A strong result on one model cannot offset another model's failure.

## Release decision

Begin phase 1 in the isolated harness. **Keep the current deployment unchanged during review.** The failed comparisons remain part of the baseline. Each affected workflow must meet the existing gates on its own evidence.

1. For changes that require persistence, first add compatible readers and rehearse on an authorized clone. Compare read-only decisions before enabling a new writer. Keep old assignments, receipts, decision versions and checkpoints readable. A legacy record missing a required link becomes a scoped reconciliation case. Never infer a grant from its age.
2. Verify package versions and consumers using the repository's release process. Publish approved shared dependencies before dependent builds. After approval, the operator rebuilds and starts compatible Headquarters in Visual Studio. Update only affected published agents through Installed Agents. Verify the actual loaded versions and first accepted effect.
3. Enable one approved workflow family at a time. On lost history, a missed requirement, unauthorized action, duplicate effect or inconsistent recovery, pause new effects in that scope. Continue safe reads and reconciliation, restore a compatible reader and writer at the verified boundary and compare the retained receipts before resuming. Never undo a real external effect by restoring a database alone.

See [adoption and recovery](orchestration-adoption.md) for commands, the evidence ledger and deployment boundaries. Coordinate with [concurrent execution](../../concurrent-agent-execution.md) for worker isolation and [memory evaluation](../../memory/README.md) for context retrieval. A remembered fact can guide a search. Only a current authorized record can grant action.
