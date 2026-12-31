# C-Sweet orchestration and work management refactoring plan

**Draft for review · December 29, 2026 · No implementation or deployment authorized by this document**

This proposal addresses the seven findings in the [workflow reliability review](../../workflow-reliability-review-2026-12-28.md). It covers Headquarters, Office and compute integration, the agent SDK, installed agents, the web experience and release verification. The design applies to a single assignment, a managed project and recurring business operations. Names for new records and methods are provisional.

## 1. Decision summary

**Keep the current engine. Make the original request, the next responsible person and the evidence of completion traceable across every handoff.** Today a ticket can be finished while the business outcome remains outstanding. A release can find that gap, but planning, reminders, incidents and approvals can lose track of which work should resume.

A business owner should be able to open any project and answer five questions in under a minute.

1. What did I ask for, and which changes have I authorized since then?
2. What has the team actually delivered and independently checked?
3. What remains, who has it, and what is the next observable result?
4. If work has stopped, what will restart it and when will somebody check?
5. If I have to decide something, which specific work will my answer change?

**Proposed reliability promise.** For each accepted commitment the system can show verified fulfillment, an authorized change or withdrawal, or an accountable outstanding obligation with a credible path forward. A legitimate wait keeps the obligation open. An impossible request receives an explanation and an authorized scope or stop decision. Work can remain open indefinitely only while a real dependency remains outstanding and is being reviewed under an explicit policy.

### Review decisions

| Decision for review | Recommended default | Consequence |
|---|---|---|
| How far should the refactor go? | Keep the work, delivery, incident and approval services. Extract common rules and change one path at a time. | Current assignments can survive upgrades. Old and new readers must coexist during migration. |
| Who decides how to do the work? | Qualified agents choose plans, collaborators, evidence interpretations and adaptations. Headquarters verifies authority, identity, limits and durable effects. | Adding an industry usually means supplying a profile, capable workers and evidence adapters. |
| What may recover automatically? | A verified transient condition has cleared, the prior authorization is current, the effect is known and budget remains. | A changed product promise, new expenditure or uncertain external action cannot silently become a retry. |
| When can the system interrupt an owner? | A specific open prerequisite requires that person's authority or knowledge, or an existing governance rule reserves their decision. | Operational faults go to accountable staff or platform operators. They remain visible even if no business decision is needed. |
| What should a new agent author have to build? | Declare a supported capability, its permissions and a domain handler. Provide the common interaction and recovery behavior in the SDK and template. | An authorized new worker can join a compatible team without changes to existing agents, prompts or Headquarters. |
| What counts as a successful trial? | The original request passes a separate acceptance check on fixed builds, including safe recovery from interruptions. | A first lease, a full board of completed tickets or a favorable agent summary alone cannot qualify a workflow. |
| How much evidence should we require? | Compare two different live models on the same briefs. Include an ambiguous request, a real isolated deployment and faults during complete business runs. | Publish results per workflow, model and package combination. Successful safe stops are recorded separately from delivered results. |
| What should ship first? | Prevent invalid policies and false evidence, isolate failures, and correct human decision routing. | Protect live work while the larger recovery and planning changes are developed. |

### Reading guide

- [Trace one project through the design](#2-a-worked-example)
- [Ownership and state](#3-ownership-and-state)
- [Policy validation and failure isolation](#4-policy-validation-and-failure-isolation)
- [Outcome coverage, planning and acceptance](#5-outcome-coverage-planning-and-acceptance)
- [Recovery and external effects](#6-recovery-and-external-effects)
- [Scheduling and compute](#7-scheduling-and-compute)
- [Decisions and the user experience](#8-decisions-and-the-user-experience)
- [Contracts and persistence](#9-contracts-and-persistence)
- [First installation and cooperation through the SDK](#94-first-installation-and-cooperation-through-the-sdk)
- [Implementation sequence](#10-implementation-sequence)
- [Migration and rollout](#11-migration-and-rollout)
- [Verification and release criteria](#12-verification-and-release-criteria)
- [Trial matrix and evidence](#123-trial-matrix-and-evidence)
- [Operations and review checklist](#13-operations-and-review-checklist)

### How to review the seven findings

For a first pass, read the worked example, the [implementation sequence](#10-implementation-sequence) and the [review checklist](#review-before-implementation). Use this table to trace a particular concern to its owner and proof. P numbers identify implementation units. T numbers identify verification scenarios.

| Finding from the review | Design section | Delivery units | Proof required |
|---|---|---|---|
| 1. An invalid stage stalls unrelated tasks | [Failure isolation](#43-bound-the-effect-of-a-failing-item) | P1, P2 | T1, T10. An unaffected task completes beside the fault, including after upgrade. |
| 2. Empty evidence passes validation | [Output and proof](#42-treat-output-shape-and-proof-as-separate-checks) | P1, P8 | T2, T9. The same invalid result fails before submission and at acceptance. |
| 3. A real question appears on the wrong work | [Decision eligibility](#81-prove-the-question-belongs-to-the-work) | P3 | T3. Only the binding that can change the blocked outcome survives. |
| 4. A loop bypasses the retry limit | [Policy analysis](#41-compile-the-rules-before-admitting-work) | P1, P2 | T1. A bounded detour cannot legitimize a separate unbounded loop. |
| 5. Active plans beyond the first batch starve | [Fair discovery](#71-fair-discovery) | P5 | T5. All eligible work is examined across businesses and restarts. |
| 6. Recovery relies on role-specific wording or file mentions | [Operational recovery](#61-one-recovery-decision-for-each-interrupted-operation) and [ownership](#53-protect-files-documents-and-evidence) | P4, P7 | T4, T7, T8, T11, T15. A different worker resumes from the same facts without overwriting evidence. |
| 7. A sprint starts while the original outcome remains unresolved | [Coverage](#52-reconcile-outstanding-work-whenever-relevant-facts-change) and [closure](#54-close-the-original-request) | P6, P7, P8, P9 | T6, T9, T10 and T12–T15. The original request is independently evaluated through final disposition. |

## 2. A worked example

Use [Prism Break](../../run-reviews/qwen-games-prism-break-30eabad9-2026-12-26.md) as an acceptance scenario. The recorded run ended this part of the investigation with an active Sprint 3 and a first lease for #27. Everything after that point here describes the proposed test. Production behavior must be independent of these names, numbers and order.

| Situation | Required behavior | Evidence to keep |
|---|---|---|
| Ten tickets finished. The combined review of #20 rejected the candidate with 19 findings. | Preserve the ten results. Complete the review operation with its negative verdict. Open or reuse the correction against the rejected candidate. | Original brief revision, candidate, review, criteria, 19 distinct finding links, ten previous result IDs. |
| The first proposal omits a defect and would overwrite records under investigation. | Return the retained proposal and the owner's specific feedback by immutable reference. Revise only affected work. Check conflicts against explicit writers. | One review history, proposal revisions, current source, write targets and decision authority. |
| The revised plan identifies one immediate fix, ten retained proposal links, three existing investigations and five duplicates. | Account for all 19. Keep #21–24 protected. Link duplicates to their originals. Give retained work a next review trigger. A proposal does not resolve a finding. | Each link has a stable identifier and a responsible owner. The immediate change has one approved scope. |
| Staffing changes the planning revision while two callbacks request estimates. | Revalidate the estimate against the current assignment. Reuse a single owner for the same work set. An earlier empty estimate cannot suppress later work. | One valid estimate session if inputs are unchanged, one active tracking card at most, one first execution lease for #27. |
| A lock, Office capacity wait or lost response interrupts the change. | Resume the original attempt chain from its last valid checkpoint. Look up publication and build receipts before repeating any action. Continue unrelated work. | Same item and candidate lineage, interruption reason, confirmed effects and remaining budget. |
| A personal reminder about completed #11 is blocked. An audio decision may be needed on #20. | Verify the reminder's actual purpose. Retire it only if fulfilled. Keep any independent check open. A genuine scope decision must attach to the audio requirement on #20. | No audio action on #11. A current authorized decision on the actual missing prerequisite, if necessary. |
| #27 passes its own checks. | Re-evaluate every affected finding against the integrated result. Select the next eligible retained work, await a real dependency or request an authorized decision. Recheck the combined candidate. | Explicit disposition and proof for each original finding. No silent loss of deferred work. |
| The owner changes scope or accepts the completed product. | Preserve the prior version and decision history. Evaluate all still-required outcomes against the current approved version. Record acceptance exactly once. | A proof bundle linking approved scope, independent evidence, exceptions and final receipt. Public launch remains a separate authorized effect. |

The same pattern applies to a research brief. A researcher supplies a report with sources, a reviewer disputes one claim, and a contributor corrects that claim while the other citations stay intact. A recurring report uses a distinct occurrence identity per reporting period. A successful January run cannot satisfy February.

## 3. Ownership and state

### 3.1 Boundaries

```mermaid
flowchart TD
    A[Approved request and changes] --> B[Required outcomes and constraints]
    B --> C[Agent plan and ownership]
    C --> D[Admission and dependency checks]
    D --> E[Fair scheduling and leased work]
    E --> F[Durable result and evidence]
    F --> G[Independent review where required]
    G --> H{Does the current result satisfy the approved request?}
    H -->|Yes| I[Record acceptance]
    H -->|Gap| J[Finding with an owner and next action]
    J --> C
    E -->|Interruption| K[Read current state and receipts]
    K -->|Safe to resume| D
    K -->|Needs a different approach| C
    K -->|Reserved decision| L[Authorized person decides]
    L -->|Scope changes| A
    L -->|Prerequisite changes| D
```

The diagram describes responsibilities. A short assignment can use a single result and a lightweight acceptance rule. A project can branch into independent work, join for integration and require several reviews. A continuous service accepts individual occurrences and reports service health separately from project completion.

| Authority | Owns | Implementation boundary |
|---|---|---|
| Owner or delegated approver | Intent, constraints, reserved spending, material changes, external commitments and final decisions required by policy | Current approved documents, authority envelopes, workstream decisions and grants. No implied consent from inactivity. |
| Planning agent | Interpretation, coverage proposal, dependencies, sequencing, alternatives and staffing recommendations | Use SDK `PlanningObligationCatalog`, `PlanningScopeOwnership`, `ScopedWorkRefinement` and public capability discovery. Keep domain judgment in profiles. |
| Work and delegation services | Canonical tasks, assignments, dependencies, personal commitments and result handoff | [WorkIssueService](../../../../src/CSweet.Infrastructure/WorkManagement/WorkIssueService.cs), [TrackedDelegationService](../../../../src/CSweet.Infrastructure/WorkManagement/TrackedDelegationService.cs) and [PersonalTodoService](../../../../src/CSweet.Infrastructure/WorkManagement/PersonalTodoService.cs). One orchestration owner per task. |
| Scheduler and runtime | Selection, permits, leases, dispatch, attempt transitions, fencing late results and reconnect discovery | [WorkOrchestrator](../../../../src/CSweet.Infrastructure/WorkManagement/WorkOrchestrator.cs), [AgentWorkInbox](../../../../src/CSweet.Infrastructure/Setup/AgentWorkInbox.cs), runtime manager and Office. Capacity is distinct from authority. |
| Assigned worker and provider | Work product, checkpoint and confirmed operation receipt | The worker writes its candidate. The provider owns the recorded effect. A worker's narrative cannot manufacture a receipt. |
| Reviewer and delivery service | Observations, candidate-specific verdict, correction linkage and promotion | [Delivery reconciliation](../../../../src/CSweet.Infrastructure/WorkManagement/WorkDeliveryService.Runtime.cs), [correction coordination](../../../../src/CSweet.Infrastructure/WorkManagement/WorkDeliveryService.Corrections.cs) and [SprintAcceptance](../../../../src/CSweet.Infrastructure/WorkManagement/SprintAcceptance.cs). Preserve separation of duties. |
| Project governance | Required gates, approved source and verified closure | [WorkstreamGateReviewService](../../../../src/CSweet.Infrastructure/WorkManagement/WorkstreamGateReviewService.cs) and [WorkstreamDeliveryCompletionValidator](../../../../src/CSweet.Infrastructure/WorkManagement/WorkstreamDeliveryCompletionValidator.cs). Both direct and managed closure paths must check the same facts. |
| Health, communications and UI | Present current facts, route questions, record answers and report their effects | Incidents describe operational failures. Issues coordinate resolution. Decisions grant only their defined authority. Overview projects these facts. |

### 3.2 One fact, one writer

Retain separate state for a task, a leased attempt, a product verdict, a decision and the approved outcome. The following are **derived business states**. They must not become a second mutable task state machine.

| What the user sees | Required durable fact | What moves it forward |
|---|---|---|
| Needs planning | Approved requirement without sufficient current coverage | Accountable manager assigns it, links existing work or requests a justified change. |
| Ready | All required prerequisites, assignments and authority are current | A scheduler claim obtains capacity and rechecks the inputs. |
| In progress | A current lease or confirmed operation on the intended target | A valid result, checkpoint, release, suspension or lease expiry. |
| Waiting | Named resource, person or external outcome, plus a wake condition and review deadline | Authoritative state change, authorized reply or due review. |
| Needs recovery | A failed or uncertain operation with an accountable responder | Reconciliation, a revised plan, verified receipt or legitimate decision. |
| In review | A submitted candidate and required reviewer or verifier | Acceptance, return for correction or a processing interruption. |
| Verified | Current proof meets the applicable rule and required review | A relevant change may require fresh verification while preserving historical proof. |
| Changed or withdrawn | Authorized decision names the exact requirement and effect | Retain predecessor, reason and successor. Never count withdrawn work as delivered. |

**Invariants for every transition**

- One organization and authorized project boundary, one accepted source revision, and one current writer for each fact. A personal reminder may observe a task. It cannot drive a second project execution.
- A nonterminal obligation has an accountable principal and a next action or a named dependency. If assignment is impossible, the responsible manager owns that gap. If management is unavailable, route to the authorized supervisor or operator queue and record the failed routing attempt.
- Preserve completed results, explicit denials, retry history, review independence and approved budgets across restarts, upgrades, splits and reassignment. Reusing proof requires checking its relevant inputs.
- A wake, heartbeat, comment, planning revision, attempt completion or report is not by itself progress toward acceptance. Show it as activity. Count the result it causes separately.
- A late, duplicate or stale command must not create a second accepted effect, complete a replacement assignment or revive cancelled work. A discovered external effect still needs reconciliation even after cancellation.

## 4. Policy validation and failure isolation

### 4.1 Compile the rules before admitting work

Start with [WorkOrchestrationPolicyValidator.Validate](../../../../src/CSweet.Infrastructure/WorkManagement/WorkOrchestrationPolicyValidator.cs), [WorkstreamProfileDefinitionValidator](../../../../src/CSweet.Infrastructure/WorkManagement/WorkstreamProfileDefinitionValidator.cs) and [WorkOrchestrationService](../../../../src/CSweet.Infrastructure/WorkManagement/WorkOrchestrationService.cs). Add one shared, deterministic policy analysis over immutable definitions. Return normalized stage rules, supported outcomes, schema version, required capabilities, a definition digest and structured errors. Preserve existing validation error codes when their meaning is unchanged.

1. **Profile registration and editing.** Validate keys, column membership, assignment rules, supported action handlers, role alternatives, evidence policy and upper bounds on definitions. Show the precise field and remedy before saving as publishable. Drafts can retain errors for editing.
2. **Publication.** Reject unknown stage or action kinds, duplicate transitions for the same outcome, invalid principal types, unreachable stages, impossible exits and missing handlers. Require the outcomes the runtime actually emits. A queue must have a `ready` exit. Terminal nodes have no outgoing work. For human decisions enumerate all allowed branches, including an explicit disposition for refusal. For a provider action validate against its registered contract. Allow a declared hold or fault as a handled outcome.
3. **Graph checks.** Validate the initial stage and reachable success or explicitly allowed stop outcomes. Remove all bounded edges from a copy of the directed graph. A cycle remaining in that copy is invalid. Return one concrete cycle with its stage keys. Check self-loops, multiple overlapping cycles and a bounded detour. Validate the task prerequisite graph separately. A review loop with a bound is legal. Circular prerequisites that nobody can satisfy are not.
4. **Preflight.** Reuse the same analysis on the pinned definition. Also validate authorized current sources, required roles, conflicting responsibilities, input grants, tool availability, estimates, capacity rules, dependency closure, evidence owners and applicable decisions. A temporarily full Office yields a capacity wait. A missing execution capability is a staffing or configuration issue.
5. **Execution.** Resolve the pinned policy and handler version. Recheck volatile facts before a claim, an effect and acceptance. Reject unsupported outcomes with the expected choices and operation identity. Cache analysis only by immutable definition, handler and contract versions. Never cache an access decision this way.
6. **Upgrade.** Scan existing pins read-only. Permit unaffected work to continue. When a policy is unsafe, identify exactly which pending transitions are affected and take the migration path in section 11. Do not reinterpret prior accepted results using a new validator.

Keep the existing retry budget and separate attempt accounting from review traversal. A model correction belongs to its current operation. An interrupted read has no product verdict. A genuine review failure follows the existing `WorkReworkPolicy` progress checks. Persist the identity of the bounded edge and the cause of a transition. Audit older policies that share an item-wide traversal counter before introducing any different counting semantics. No upgrade may grant additional attempts.

### 4.2 Treat output shape and proof as separate checks

Publish one explicit schema dialect in the shared contracts. Headquarters enforces it and the SDK runs the same local checks before submitting. Require a supported version and reject unknown enforcement keywords at every level, including unknown types, unsupported references and malformed nested definitions. Preserve harmless annotation fields only through a documented allowlist.

| Check | Required behavior |
|---|---|
| Structure | Enforce object and array types, required fields, declared properties, additional property rules, item types, enums, applicable size and numeric bounds. Include nested paths in errors. Validate definitions and values. |
| Evidence | Check for nonblank references where proof is required, existence, readability, correct organization, target, candidate or revision, intended criterion, verifier and provenance. `minLength` alone permits whitespace. Apply the evidence rule separately. |
| Limits | Bound decoded size, item count, nesting, evaluation time and error count. Reject ambiguous duplicate keys. Keep large artifacts in document storage and validate their references. Never silently truncate evidence to obtain a pass. |
| Model correction | Code supplies known IDs, revisions and options. Request judgment only. On rejection return a precise reason and permitted choices once within the existing budget. Record an accepted command only after the platform accepts it. |
| Compatibility | A versioned positive and negative corpus must produce matching SDK, broker and server decisions. A plugin cannot weaken a required check with a permissive local schema. Existing dedicated verifiers remain mandatory. |

Illustrative regression. A stage requires at least one evidence reference. Missing field, `[]`, `[""]`, whitespace, a revoked revision, the right file on the wrong candidate and an author's own attestation where independent proof is required must fail. A valid verified reference passes. An unsupported keyword fails at publication.

### 4.3 Bound the effect of a failing item

Today `WorkOrchestrator.PulseAsync` catches reconciliation exceptions at sprint scope. Move independent transition persistence into bounded units. Do not wrap an entire sprint's external operations in a transaction.

1. Read a bounded list of candidate IDs. For each independent transition use a fresh unit of work, load current versions, acquire the necessary claims and reject stale ownership. Save the accepted result, events and receipts together. Preserve the existing completion-before-successor-dispatch ordering.
2. Handle expected denial, changed prerequisites, contention and transient provider conditions through typed recovery. On an unexpected deterministic failure, roll back that unit. In a separate short transaction, reread the current stage and record a fault only if the failing version is still current. Deduplicate by stage, policy revision, cause and relevant inputs.
3. Route the fault once, with the affected scope, owner, diagnostic reference and allowed remediation. Exclude it from hot retries until evidence changes or the authorized next review is due. A database outage cannot record its own fault. Surface service degradation through worker health and resume from persisted state when available.
4. Continue independent work in the same pass. Real dependents record their wait. If a prerequisite fails or is cancelled, the manager must choose a replacement, authorized scope change or cancellation. Never treat cancellation as satisfaction. Propagate the reason to downstream views without opening a second incident per dependent.
5. Recompute joins, sprint closure, shared capacity and delivery acceptance under their own concurrency checks. Preserve atomic groups such as plan activation, reviewed replans and multi-record approval. During concurrent completion, one winner records the aggregate transition and the other rereads it.

**Acceptance test.** Publish a valid queue control and attempt the faulty definition from the audit. Reject the latter. Separately load the retained bad revision to test upgrades. Two fresh scheduler passes must yield one fault, no attempt for the bad stage, one completion for the unrelated terminal item and a named wait for its true dependent. A valid approved migration resumes once.

## 5. Outcome coverage, planning and acceptance

### 5.1 Capture what the business expects

For each governed deliverable, retain the approved request and accepted changes as an immutable source set. Include constraints, exclusions, acceptance criteria, required evidence, explicit risks accepted by an authorized person and the person responsible for acceptance. A simple personal task uses its own existing task and result record. Do not force a sprint, a repository or a formal project on every request.

Use `PlanningObligationCatalog.Bind` to preserve stable identities across rephrasing. An agent proposes coverage by selecting supplied sources and prior entries. Code checks the links and supplies identifiers. A qualified reviewer compares the proposed list with the whole brief and calls out missing outcomes or contradictions. Ask the owner only for material ambiguity the team cannot resolve within delegated authority.

- **Unchanged source.** Carry every current obligation forward. A new title, different model, new document layout or changed order cannot discard it. A changed planning document alone cannot change approved scope.
- **Changed source.** Preserve the decision and a per-obligation change set. Reuse unchanged proof after checking its inputs. Track added, replaced, split, merged and withdrawn obligations explicitly. Allocate new identities without recycling retired ones. Require each superseded obligation to point to successors or the applicable withdrawal.
- **Many-to-many coverage.** One result can support several requirements. One requirement may need several independent results. Record whether the acceptance rule requires all, one approved alternative, or a specified quorum. Check conflicts of interest and evidence independence at the point of use.
- **Missing capability.** Discover eligible people or tools by capability, specialization, grants, availability and independence. Reuse an existing qualified person when appropriate. Permit a different authorized plan, smaller deliverable or staffing proposal. Hiring, spending and privileged access retain their existing approval boundaries.

### 5.2 Reconcile outstanding work whenever relevant facts change

Reconcile on approved-source changes, a planning response, a decision, changes in capacity or staffing, completed or cancelled work, a returned review, changed evidence, and on bounded reconnect discovery. Coalesce equivalent signals. Load only the authorized scope and page through the complete outstanding set before declaring coverage complete.

| Assessment | Durable response | Exit condition |
|---|---|---|
| Current proof already satisfies the requirement | Bind the existing proof and reviewer. Skip generation. | Accepted evidence remains valid for the current requirement. |
| Existing work can satisfy it | Link that work and confirm the responsible person and expected result. | The result is independently checked, or a change reopens planning. |
| Missing work is in scope | Have an eligible contributor propose a deliverable, dependencies, test and edit boundaries. The authorized manager reviews it. | One accepted work identity per deliverable, estimate where needed and real worker pickup. |
| Work is retained for later | Persist a link to the proposal item with accountable owner, prerequisite or review date and next action. | It becomes eligible, is superseded by equivalent work or has an authorized disposition. |
| Duplicate or unrelated finding | Bind a duplicate to a canonical finding and guard against cycles. Route an unrelated concern to a separate issue. | Duplicate closure follows verified resolution of the original. An unrelated concern blocks only the actual requirement it affects. |
| Needs clarification or authority | Assign the question to the capable responder or authorized decision-maker. | A current answer or denial is applied and the affected plan is reassessed. |
| No new work is needed | Allow a valid result with zero new tasks and explicit coverage for every input. | Durable links, waits or verified dispositions exist. Skip the empty estimate and sprint. |

Extend `RefinementRecovery` and `ScopedWorkRefinement` so multiple executable work kinds, multiple simultaneous corrections and zero new tasks are supported. Use the approved profile's permitted kinds and parent relationships. Preserve the single safe increment strategy as one planning choice. Validate each proposed link against the current candidate. Plan independent corrections concurrently, serialize overlapping claims and reuse evidence for a shared cause.

**Partial publication.** Keep the current stable proposal item keys. Record the accepted proposal revision and intended item set before emitting work. On restart read what was actually created, reconcile each key and publish only missing items. An incomplete required group cannot become executable until its dependencies and authority check out. If the basis changed midway, retain published work and present the remaining difference for review. Never delete and recreate a partially accepted plan.

**Estimate and schedule.** Keep the identity of the active estimate request separate from estimate validity. A duplicate callback for the same selection finds its owner. Changed relevant inputs invalidate only affected estimates. An empty earlier run does not consume later work. Preflight the dependency-closed selection against the actual capacity policy. Replanning keeps prior work, stage history and review obligations. An estimate or Ready status must lead to a claim, an explicit wait or an actionable fault.

### 5.3 Protect files, documents and evidence

Replace prose-based ownership in `EvidenceWriteScope.ConflictsWith` and [WorkEvidenceOwnership](../../../../src/CSweet.Infrastructure/WorkManagement/WorkEvidenceOwnership.cs) with explicit resource claims. Preserve the final changed-file checks in [AgentWorkspaceOperations](../../../../src/CSweet.Infrastructure/SourceControl/AgentWorkspaceOperations.cs).

- Bind a file to organization, repository, integration target and canonical relative path under that provider's case and path rules. Bind a document to its workspace, document and expected prior revision. For a generated record use its producing operation and output slot.
- Distinguish read, propose, write and independently verify. Multiple readers can coexist. One writer owns the same target at a time. Independent reviewers use a temporary location and retain their observations separately. Parallel branches still require a check at integration.
- Check exact conflicts at admission, assignment change, workspace acquisition and publication. Serialize competing writer reservations, fence expired holders, and verify renames, deletions and generated outputs. Reject escapes, aliases that bypass the root and changes beyond the reviewed scope. Recheck the exact candidate before committing the effect.
- A reference to `src/score.ts` does not claim a write to it. `src/score.tsx` is a different path. For historical work with ambiguous ownership, ask the authorized work owner to reconcile that target. Allow disjoint work to continue.
- Long source documents, logs, proposals and observations stay in the existing artifact system. Exchange a short purpose, immutable revision, digest and authorized reference. Support an index and paged reads, verify completeness, and recheck access at read time. A missing page, stale digest or unavailable reader is a recoverable input defect. Preserve the full record under its retention policy.

### 5.4 Close the original request

A successful review callback can carry a negative product verdict. Record both independently. Return actionable failures to the owner of the affected scope. Keep unrelated observations as separate issues unless a reviewer establishes an actual criterion, dependency, policy or safety impact. Reassess after integration because individually correct pieces can fail together.

For a governed project, extend the shared completion validator. Preserve its current checks for a current final product plan, approved source, completed scopes, open findings, deferred evidence and remaining work. Also require complete coverage of every current mandatory obligation, including findings or retained proposals from earlier plans that affect it. Validate proof against the current candidate and applicable environment. An allowed exception needs its exact authorized decision. A deferred item stays open until its successor proves fulfillment or the authorized scope changes.

Perform the final read and closure under a consistent revision check. A new blocking finding, revoked approval or scope change racing with closure must force a reread. Record the acceptance receipt, project transition and notification together. Use the same guard in [direct completion](../../../../src/CSweet.Infrastructure/WorkManagement/WorkstreamDeliveryCompletionService.cs) and [managed actions](../../../../src/CSweet.Infrastructure/Core/WorkstreamManagedActionExecutor.cs). Later evidence invalidation opens a linked review without rewriting the historical receipt. Launch, distribution, payment and public communication each retain their own authorization.

## 6. Recovery and external effects

### 6.1 One recovery decision for each interrupted operation

Extend [WorkRecoveryService](../../../../src/CSweet.Infrastructure/WorkManagement/WorkRecoveryService.cs), `WorkRecoveryFacts` and `IWorkRecoveryAuthorizationPolicy`. Today's personal-task read starts with the caller's visible personal directory. Add a project-stage and delivery adapter that checks the respective project grants instead of routing those tasks through the personal dispatcher. Reuse SDK `AssessWorkRecoveryAsync` for ambiguous cases. A classification supplies facts, never authority to act.

The component that observes the operation records the structured reason. The provider confirms the effect. Headquarters determines permitted continuations. The responsible agent chooses among eligible approaches when judgment is required. One component owns each accepted transition.

| Observed condition | Resume condition and action | If it cannot resume |
|---|---|---|
| Repository busy during inspection, review, integration, publication or cleanup | Confirm the broker operation and target. Wake on release or due check. Reread the candidate and operation receipt. Resume the affected step. | A changed target requires reconciliation or fresh review. A persistent lock goes to the repository operator with diagnostics. |
| Office full or worker offline | Preserve the assignment, release unused permits, record resource requirements and await certified capacity or reconnection. Revalidate on admission. | Distinguish no compatible worker from temporary saturation. Route the former to staffing or configuration. |
| Build or provider operation in flight | Retain the exact operation ID and input digest. Read the current build on wake. | A genuine failed build goes to its responsible author with logs. An unknown submission follows section 6.2. |
| Missing source, expired grant or dependency | Verify the exact authorized input and current assignment. Reissue only the access already authorized under current policy. | Denial or missing authorization cannot be retried into permission. Seek the authorized owner or a viable alternative. |
| Approved dependency needed again | Match package identity, version, source, material scope, operation and current policy. Reuse the applicable grant. | Changed scope or revoked consent requires the existing approval flow. A restore failure is a separate technical problem. |
| Worker crash, lease loss, SDK or agent upgrade | Fence the old holder. Load the latest compatible checkpoint and reconcile effects before issuing a replacement lease. | Reject incompatible checkpoints explicitly. Recompute the missing step only and preserve trusted ancestors. |
| Invalid model response, oversized material or provider timeout | Validate locally, reuse accepted values, read documents in bounded sections, and retry only within the remaining policy budget. | Preserve the failing reply privately, expose precise feedback once and involve an authorized owner if the correction fails. |
| Failed review processing | Preserve the candidate. Restore the missing capability or input and resume the review. | A technical interruption confers no verdict. Never turn an infrastructure problem into a product defect. |
| Confirmed product defect or incomplete scope | Link the criterion and open finding to corrective work. Check for an existing owner before assigning anything. | If the same evidence produces no improvement, ask the manager to reassess the approach or seek a qualified peer. |
| Explicit hold, refusal, revoked permission or exhausted budget | Preserve the stop and its reason. Only a valid superseding decision or permitted policy change may release it. | Offer a smaller authorized alternative or an explanation. A package update alone is insufficient. |
| Success followed by reporting, cleanup or notification failure | Commit success and the receipt first. Give cleanup and reporting independent retryable work. | Retain the result. Quarantine unsafe resources and alert operators about any residual exposure or cost. |

**Recovery algorithm**

1. Load the current task or stage, assignment, source, authority, policy, remaining attempts and last checkpoint. Reject cross-project references and obsolete lease generations.
2. Resolve already accepted results first. If the intended effect exists, attach the validated receipt and advance the missing continuation. If the effect is uncertain, investigate before doing anything that might duplicate it.
3. Compare the failure with current facts. A meaningful change can be a new authorized input, changed capacity, released lock, fresh candidate, corrected validator or a confirmed provider response. A new wording or timestamp is insufficient.
4. Where policy permits deterministic continuation, enqueue it against the original identity. Where the next approach needs judgment, send a bounded evidence summary and authorized choices. Record the selected approach, anticipated outcome and owner.
5. Enforce attempt, elapsed-time, inference-cost and rework limits at the existing authority. A wait check is not a work attempt. A new assignment, renamed task, model change or split cannot reset an exhausted budget. On repeated unchanged basis, stop repeating the operation and assign investigation.
6. Resolve recovery only when the next durable result appears. Record time to recovery, actual repeated effects and whether an operator intervened.

Legacy translation belongs in versioned adapters for known payloads. Verify old text against authenticated calls, assignment revisions and resource identity. An ambiguous legacy failure stays visible for investigation. Remove individual text checks such as `IsBusyQaInspection` and [review lock matching](../../../../src/CSweet.Infrastructure/WorkManagement/WorkOrchestrator.ReviewLocks.cs) only after parity and replay tests pass.

### 6.2 Effects across process boundaries

Use existing [durable events](../../durable-events-and-recovery.md), [mutation receipts](../../../../src/CSweet.Domain/WorkManagement/DurableMutationReceipt.cs), build IDs and provider-native receipts first. A database transaction cannot guarantee a remote system applied a request exactly once.

| Point of interruption | Work on restart |
|---|---|
| Before the local intent commits | No request should have left the process. Recreate the same intent under the same logical key. |
| After intent but before send | Claim the intent with a lease and generation. Check current authority, then submit with the stable provider key. |
| After possible send but before confirmation | Query by provider key, resource version or independently verifiable effect. Reuse a confirmed receipt. Reissue only if the provider guarantees deduplication or absence is conclusively established. |
| Provider cannot determine whether it acted | Record an uncertain outcome, stop automated repetition, reconcile with the responsible operator and show why. A repeated submission could duplicate an order, publication or message. |
| After local acceptance but before the event is delivered | Replay the outbox. Consumers reread accepted state. Recreate only the missing downstream work. |
| Cancellation or permission revocation during an operation | Prevent further sends, make a best effort to cancel, and reconcile any effect already in flight. Preserve the historical result. Reversal is a distinct action requiring its own authority. |

Persist the logical effect identity independently of retry number, lease, runtime and model. Scope it to the business, intended operation, target, occurrence and approved input version. Keep an immutable content digest. The same key and different content is a conflict. The same accepted effect and a new actor requires authorized readback, not duplicate submission. Keep deduplication records at least through the longest permitted recovery and provider replay window. After expiry, require reconciliation before repeating a consequential action.

## 7. Scheduling and compute

### 7.1 Fair discovery

[WorkOrchestrationWorker](../../../../src/CSweet.Api/WorkManagement/WorkOrchestrationWorker.cs) runs sprint and delivery work sequentially. [WorkDeliveryService.PulseAsync](../../../../src/CSweet.Infrastructure/WorkManagement/WorkDeliveryService.Runtime.cs) selects the oldest 100 active plans. Replacing 100 with a larger number leaves the same starvation risk.

- Retain event-driven wakes for ordinary continuation. Add a durable due-work index or extend the existing work records with the same scheduling fields. It is a rebuildable index of IDs. Always read authoritative state before dispatch.
- Select businesses with eligible work in a persisted rotation. Give each a bounded share before lending unused capacity. Within a business rotate across boards and plans, then order by urgency, eligibility age and stable ID. Preserve `OrderReadyWork`'s assignment distribution and dependency preference among peers. Age lower priorities so new work cannot crowd them out forever. Include onboarding, correction and recovery work.
- Store a due time, last examination and deterministic tie breaker. Order and page by keys. Successful examination moves a plan behind unexamined peers even when it creates no work. Record a next due time for a wait, or suspend until a relevant event with a bounded safety review. A slow plan may use only its own time slice.
- Give sprint, delivery, recovery and notification processing independent bounded budgets and fresh scopes. Deduplicate a shared underlying operation across paths. Use separate workers only after their claims are safe under concurrency.
- On wake or restart, discover overdue resources in bounded pages with durable cursors. A missed or reordered event cannot indefinitely hide eligible work. Repair missing index entries from source records. A disabled or deleted business must not be reactivated by a stale entry.

### 7.2 Claims and capacity

1. Claim a due row in a short transaction using an atomic conditional update or PostgreSQL row locking with locked rows skipped. Record the claim generation and expiry. Candidate selection grants no execution permission.
2. Revalidate assignments, review independence, grants, workload requirements and the current input. Acquire shared limits in a consistent order across hosts. Check global, business, board, stage, hard column, worker, provider and resource limits. Use the existing reservation authority for Office resources. Do not infer hardware capacity from a count of tasks.
3. Reserve the permit and persist the dispatch, execution revision, attempt, grant set and durable wake atomically where they share a database. For separate Office reservations, use an expiring intent and idempotent confirmation. Release reservations on rejection or lease expiry. Never hold a database lock across Office startup or inference.
4. Activate after commit. Duplicate activations find the existing assignment. Reject results from an older lease generation. Preserve independent provider receipts for reconciliation. Use database time for lease comparisons and an injectable clock in tests.
5. Reconcile orphaned permits, failed starts and expired leases. Do not take capacity from an active valid worker. Keep interactive, routine and recovery work from starving one another. A persistent lack of certified capacity must expose an owner, reason and next review.

For large histories, read current cursors and selected dependencies first and page older attempts on demand. Batch capacity reads for selection, then enforce them atomically at claim time. Measure database query plans on production-shaped test data before adding indexes. Verify that the new dispatch path still commits completed work before trying its successor.

## 8. Decisions and the user experience

### 8.1 Prove the question belongs to the work

The prior audio notification passed freshness checks while referring to the wrong task. Change the input to reporting before changing the wording. Start with [ProjectHealthReader](../../../../src/CSweet.Infrastructure/Core/ProjectHealthReader.cs), [CurrentIncidentStateAsync](../../../../src/CSweet.Infrastructure/Core/ProjectHealthService.OwnerReports.cs), [IncidentRequiresOwnerInputAsync](../../../../src/CSweet.Infrastructure/Core/ProjectHealthService.Actionability.cs), SDK `ManagerIncidentCoordinator` and [ExecutiveDecisionService](../../../../src/CSweet.Infrastructure/Communications/ExecutiveDecisionService.Incidents.cs).

1. Identify the authoritative failure, affected operation and unmet prerequisite. Follow explicit links through a delegation, finding, decision, task or dependency. Scope evidence to this chain. Provide broader project history separately as optional context. It cannot supply a missing link.
2. Reconcile the origin. For a personal reminder, check whether it merely tracks a result already accepted, requires an independent follow-up or lacks trustworthy linkage. Retire the first with a recorded proof, keep the second assigned and route the third to the responsible manager. Never infer equivalence from a title or ticket number alone.
3. Determine which actions are already permitted. An observation of a denied operation is not itself a request for broader rights. Give the team an opportunity to use permitted alternatives. Respect express rules that require an owner immediately.
4. Construct eligible decision targets from current prerequisites and policy. A manager may propose a new clarification when a prerequisite is missing, but must link it to the specific affected requirement for validation. The agent selects supported choices and explains trade-offs. Code binds the selected target, requirement revision, authority, permitted effects and affected scope.
5. At creation, display, answer and application, check the same current relationship, authority and report revision. Reject a stale answer with no effects and refresh the view. A valid answer is recorded once. The authorized continuation consumes it and reports what actually changed. A refusal may lead to an alternative plan or a stop.
6. A mismatch suppresses the invalid choice, preserves the incident and sends the owner of the problem an actionable correction. Consolidate repeated notifications by obligation and episode. Supersede only the demonstrably obsolete decision. Independent questions stay separate. A reporting failure cannot block a valid operational continuation.

### 8.2 Screens and messages

| Surface | What to show | Required behavior |
|---|---|---|
| Overview | Only current, consequential choices under **Needs your attention**. A separate section shows team recovery and platform problems. | [OverviewAttentionItems](../../../../src/CSweet.UI/Services/OverviewAttentionItems.cs) and [ProjectIncidentAttentionCard](../../../../src/CSweet.UI/Components/ProjectIncidentAttentionCard.razor) use the same authorized projection as decisions and notifications. A stale browser cannot submit an obsolete action. |
| Project and work board | Approved outcome, current proof, open gaps, owner, blocked dependency, last substantive change and next review | Drill from a requirement to the exact result or question. Distinguish a parent, workflow check, execution, investigation and accepted deliverable. Show unrelated work still moving. |
| Current Activity | Running, queued, waiting, checking a result or needs help | Show last confirmed contact separately from last substantive progress. No animation or heartbeat should imply acceptance. |
| Decision history | What was decided, by whom, scope, expected change and resulting receipt | Label a recorded answer awaiting application. Keep superseded choices read-only. |
| Operator diagnostics | Condition, operation, revisions, timeline, remaining budget, eligible continuation and redacted diagnostic reference | Provide a read-only preview before a governed repair. No raw credential, prompt dump, broad retry button or automatic scope override. |

**Example when no owner action is needed**

> **The build is waiting for a computer.** The team will resume the saved check when a compatible computer is free. Work on the other tasks can continue.

**Example when the release really needs a decision**

> **Should the first playable version include sound?** The current plan includes music and sound effects. The team can keep working on gameplay. Keeping sound in this version requires a staffing plan. You can ask for that plan or move sound to a later release. Asking for a plan does not authorize spending.

Generate the actual choices from authorized options. For each show what changes, what remains blocked and any verified cost or schedule impact. Say when an estimate is unknown. Keep technical details behind an accessible link. Test keyboard navigation, screen readers, narrow screens, localization, reconnection, repeated clicks and a concurrent answer on another device. Apply the same eligibility rules to alternate notification surfaces.

## 9. Contracts and persistence

### 9.1 Add only the missing facts

Start with a schema and writer inventory. The shapes below are proposed logical records. Map each field to an existing owner before adding storage. Prefer a typed link, new index or extension to an existing receipt over another copy of the same status.

| Logical record | Canonical owner and proposed additions | Key, concurrency and lifetime |
|---|---|---|
| Outcome and coverage | Project governance retains approved requirement identity, accepted source references, acceptance rule, accountable owner, current version and predecessor links. Store typed links to proposals, work, findings, proof or authorized disposition. | Unique within organization, workstream and stable obligation key. Version coverage separately. Keep old revisions readable. Ordinary requirements do not each need an issue. |
| Issue and intervention | Reuse [WorkIssueCase](../../../../src/CSweet.Domain/WorkManagement/WorkIssueCase.cs) and commission records for problems. Link incidents, proposals, personal tasks and unresolved prerequisites. | One active episode per authorized problem identity at its existing scope. Concurrent creation returns the winner. A recurrence after resolution gets a linked episode. |
| Wait and continuation | Existing wait or stage record owns dependency type and ID, required condition, last observed revision, owner, next review, attempt budget and checkpoint. | One current continuation per interrupted operation and relevant input version. Preserve previous causes and outcomes. |
| Resource claims | Extend existing assignment and workspace ownership where possible. Separate requested access from the current writer reservation. | Unique active writer per normalized target and applicable scope. Include generation and expiry. Check again when publishing. |
| Effect and proof | Reuse mutation, delivery and provider receipts. Add an intent and confirmation status only where the integration lacks them. Record target, request digest, provider reference, candidate, verifier and criterion links. | Unique logical effect identity. A reservation is not acceptance. Preserve immutable confirmation and revocation history under retention policy. |
| Decision binding | Extend the existing decision or typed options payload with the verified prerequisite, affected revision, authority rule, available actions and continuation reference. | One current question per unresolved authority need. Keep the original answer distinct from its application receipt. |
| Scheduling projection | Due resource, business, eligible time, last examined time, priority, lease generation, expiry and source revision. | Index due rows by business, due time and stable ID. Add reverse dependency lookups for wakes. Rebuild from authoritative state. |

Define tenant-scoped foreign keys where supported, optimistic revision checks and filtered unique indexes for open records. Race tests must exercise constraints on PostgreSQL. Page by stable keys with a high-water mark for completeness-sensitive scans. If the scope changes during a closure scan, retry the read under the new revision. A partial page is never proof of absence.

### 9.2 Public operations

Names below describe desired operations. Final wire identifiers are chosen during contract review. Extend existing APIs when semantics remain compatible. Introduce a new version when an older client could interpret a response or command unsafely.

| Operation | Inputs supplied by caller | Server response or accepted effect |
|---|---|---|
| Discover qualified collaborators | Authorized workstream, work kind, required action and supported contract versions, bounded page | Visible members, compatible operations, current eligibility and roster revision. Distinguish a partial view, no compatible provider and a temporary wait. |
| Request or answer a contribution | Current work or conversation reference, requested result, constraints, relevant evidence and public response contract | Correlated reply, outstanding clarification, decline or tracked responsibility. Assignment and release still require their own authority. |
| Read required outcomes | Authorized project, optional approved revision, bounded cursor | Outcome identity, proof status, outstanding reasons, owner, revision, source links and next page. Return an explicit incomplete view if permissions limit coverage. |
| Propose or reconcile coverage | Reviewed basis, proposed links and rationales, expected revision, mutation key | Validated diff and receipt. A conflict returns current references to refresh. No implied approval. |
| Read recovery | Current assignment, operation or accessible personal item | Extend `work.recovery.read.v1` where compatible. Report typed cause, effect certainty, remaining budget, eligible actions, evidence references and wake condition. |
| Continue an interrupted operation | Selected allowed action, current operation and basis, expected revision, mutation key | Existing or new authorized continuation receipt. An unchanged exhausted or stale operation cannot be revived. |
| Read or answer an authority need | Current decision and prerequisite revision, chosen authorized option or clarification | Verified affected scope, decision receipt, application status and next owner. Use existing decision paths. |
| Verify or close a deliverable | Approved source, current scope, candidate, evidence and review references | Accepted proof or an actionable list of missing requirements. Preserve explicit final authority. |
| Discover changes after reconnect | Authorized scope and bounded continuation cursor | Current unresolved resources or change references. Events carry IDs and revisions only. Removed access prevents retrieval. |

Use `CSweet.WorkManagement.Contracts` for shared work DTOs and operation names. Keep reusable client behavior in `CSweet.Agent.SDK` and test-host support in `CSweet.Agent.Testing`. Expose the same enforcement through API, AgentHost broker, MCP tools and UI. Update capability catalogs, JSON schemas, test doubles and package-only examples together. Keep actor identity, keys, timestamps, authority and retry budgets code-owned. Follow the [model output contracts](../../agent-model-output-contracts.md).

### 9.3 Transaction boundaries and security

- **Local command.** Authenticate, resolve tenant, recheck the current grant and version, then apply the mutation, receipt, audit entry and event outbox atomically. Reauthorize before returning an existing receipt. Bind its digest to normalized command content. Handle a concurrent unique-key winner by rereading its authorized result.
- **Asynchronous delivery.** The outbox wakes an authorized recipient through the durable inbox. An inbox acknowledgment ends delivery, not execution. Recover activation separately. Track undeliverable hints, expired leases and last successful reconciliation. Follow [durable event rules](../../durable-events-and-recovery.md).
- **Trust boundary.** Agent messages, attachments and provider output are evidence. They cannot grant capabilities, select the caller's identity, waive review or authorize external communications. Deny foreign tenant, board, revision and document references without revealing inaccessible contents. Recheck after transfer, offboarding, revocation and reassignment.
- **Privacy.** Keep confidential evidence in authorized storage. Restrict access to historical receipts, report links and diagnostic traces. Log codes, IDs and durations with controlled access. Exclude raw private content, access tokens and user data from metric labels and public test fixtures. Apply deletion and retention rules to derived views and caches as well as sources.
- **Provider extension.** A new adapter declares supported actions, input and output contract, evidence source, permission check, deduplication support, readback behavior, cancellation and any compensation. A provider without safe replay must support an explicit uncertain outcome. Conformance tests substitute a different implementation without changing the consuming agent.

### 9.4 First installation and cooperation through the SDK

**Acceptance standard.** A developer who has only the published SDK, template, testing package and public documentation can add a qualified agent to an existing business. After normal installation, staffing and permission checks, teammates can find it on their next authorized lookup and exchange work in either direction. No edits to a peer, private message format, shared source checkout, coordinated release, service restart or manually created bridge task are required. A genuinely new kind of operation still needs a published definition and a capable consumer. Do not advertise compatibility that has never been demonstrated.

#### What an agent author supplies

1. Generate a standalone project with `dotnet new csweet-agent`. Define the purpose, supported inputs, result and evidence expectations for each offered capability in `csweet-plugin.json`. Include the versioned name, description, input and output schemas, timeout and replay rule. Use `work-item` for a durable work identity, `caller-key` for a stable caller key and `none` only for a read or intrinsically repeat-safe operation. Use an existing public work kind when its meaning fits. Declare only the scopes and versions that the implementation handles. Keep optional specialist features separate.
2. Put offered work in `provides` and requested access in `requires`. Explain the resources and actions needed for each permission. State which capabilities can still work without an optional grant. The installed revision, approved permissions, applicable provider binding and assignment determine actual access. A request for permission can never authorize itself.
3. Implement the domain behavior and its checks. For example, a research specialist can assess sources and return a cited document. It should never have to implement a particular producer's outline, copy a manager's prompt or identify a reviewer by name. An advisory specialist can participate without accepting execution leases or acquiring write permissions.
4. Run the generated self-test and the [public cooperation test](#t11-first-contact-through-public-packages). The self-test must show each advertised action reaching a real handler, a valid response and actionable errors for invalid input or missing permission. Import the reviewed package through Installed Agents. Display supported work, unavailable actions, reasons and who can resolve them before assigning work.

**What changes in the SDK.** Extend the template beyond its single-capability example. Generate the common coordination path by default for cooperating agents. Add tracked delegation and assigned execution only for the declared responsibilities. Include a sample independent requester and package-only tests. The SDK should handle correlation, authorization-aware reads, reference validation, serialization, durable reporting and reconnects through shared clients. The host owns identity, transactions, leases and effects. A handler supplies the judgment or performs the authorized work. Register only implemented handlers. In particular, the current default `CSweetAgentBase.HandleCoordinationTurnAsync` reports a block. Inheriting it cannot establish cooperation support. Alternate implementations must pass the same tests without inheriting this class.

#### Common behavior on the first run

| Participant | Available through the SDK after authorized setup | What remains specific to the agent |
|---|---|---|
| Every cooperating agent | Discover supported peers, receive a scoped goal, request or answer clarification, read authorized references, reply with evidence or a reason it cannot help, and reconnect to an outstanding exchange. | Decide whether it can help, what information it needs and what the evidence means. |
| Requester of durable work | Link the request to the existing obligation, submit a tracked delegation, follow the result and reconcile a lost response. | Choose a suitable collaborator, express the intended outcome and evaluate the response within its authority. |
| Assigned worker | Validate scope and current ownership, acquire the applicable work context, report progress, preserve a checkpoint and submit a typed result with references. | Perform the domain action, identify meaningful checkpoints and explain the result or blocker. |
| Independent verifier | Retrieve the exact candidate and criteria, submit observations and link a verdict or correction to the candidate. | Reproduce the relevant behavior and judge whether it satisfies the request. |

Generate capability descriptors, client validation and conformance examples from the same versioned definition. Check the packaged manifest against the registered handlers during self-test and installation. Publish the verified interaction subset and compatible versions to authorized discovery. Existing packages keep their established routes while migrating. For an older implementation, expose only support demonstrated through the public contract. A service that only offers a tool can remain a provider without acting as a conversational agent.

**Example.** A new accessibility specialist joins a project with an existing writer. The writer can ask whether a particular draft is usable with a keyboard, provide the revision and request evidence. The specialist can ask which supported environment to use, inspect the candidate and return observations. If fixing the draft requires work, the authorized owner assigns it through the existing task path. The writer retains the document, the specialist retains its observations and a later revision triggers checks on the changed content. Neither package needs to reference the other's implementation.

#### Select a collaborator

1. Start with the required outcome, permitted scope, separation of duties and necessary operations. Use the existing workstream roster and `AgentTeamContext`. Page through `HasMore` within the discovery budget. Check the roster revision across pages. On change, refresh or report an incomplete search. Never infer a missing skill from an incomplete page.
2. Use `AgentTeammate.EffectiveCapabilities`, `RuntimeEligibility`, membership, assignment rules and supported contract versions to narrow the candidates. Extend the public projection where a required fact is missing. Show authorized availability separately. Role keys and specializations help agents judge fit within policy. A matching name or online indicator cannot qualify a worker.
3. Select a mutually supported version that retains every required restriction and piece of proof. Pin it to the exchange. Preserve the version on replay. An optional extension can be ignored only when the core outcome remains verifiable. An unknown required field, unsupported scope or incompatible verdict stops admission with a useful compatibility reason. Never downgrade to prose to bypass a check.
4. Let the requester choose among eligible candidates using relevant expertise, availability and constraints. Ask for clarification if responsibility is unclear. At claim, sensitive read, submission and acceptance, recheck current authority and inputs. If a choice becomes ineligible, reconcile outstanding effects and fence the previous lease before reassignment. Preserve the obligation, receipts and remaining budget.
5. If everyone is busy, keep a capacity wait. If no qualified implementation is available, route a staffing or compatibility issue to the accountable manager. If access is missing, identify the exact permission and responsible authority without disclosing restricted data. Wake on the relevant roster, installation, grant or capacity change and include these cases in bounded reconnect discovery. A newly qualified install must be able to release an existing wait once.

#### Choose the smallest interaction that fits

Build on the [interoperability guidance](../../agent-interoperability.md). The following are independent options. An agent may use several in parallel or finish with one exchange. Each row identifies existing public starting points and the behavior the refactor must guarantee.

| Need | Existing surface | Completion condition |
|---|---|---|
| Discuss a goal or ask a question | `HandleCoordinationTurnAsync` and `CollaborationActions.RequestClarification` / `AnswerClarification` | The answer addresses the open question in the right exchange. Keep unanswered parts open. Conversation alone creates no assignment or approval. |
| Consult a specialist about a plan | `WorkContributions.ReceiveAsync` and `ReadAnswerAsync` | Bind the advice to the question, source revisions and contributor. The planning owner records how the advice affected the plan. |
| Request or share a document | `CollaborationActions.RequestDocumentation`, `ShareDocuments` and `DocumentWork.AuthorAsync` | The recipient can read the requested revisions and verify their digests. Track an actual writing assignment whenever work must survive beyond the conversation. |
| Delegate a result and follow it | `PlatformDelegationClient.DelegateWithTrackingAsync`, `ReadAsync`, `RespondAsync` and `PublishReportAsync` | The responsible party can accept, clarify or decline. Link canonical work and progress to the original request. A report must point to the actual result. |
| Perform assigned work | `WorkExecutionAssignment`, `ExecuteCapabilityCoreAsync`, `ExecuteDeliveryScopeAsync` and `WorkExecutionOutcomeV1` | Dispatch the authorized scope to its supported handler. Validate the current lease where required, assignment, attempt, disposition and proof. Task and aggregate review scopes stay distinct. |
| Request a review or transfer a result | `CollaborationActions.RequestReview`, `ReviewDecision` and `Handoff` | Record a verdict on the exact candidate against explicit criteria. Link each requested correction to its reason. A handoff preserves ownership until the authorized transfer is recorded. |
| Resolve a reserved choice or stop work | Existing decision service, `PlatformDelegationClient.CancelAsync` and the owning work service | Verify the actor and affected revision. Apply a decision once. Distinguish ending a conversation, cancelling a delegation and withdrawing the underlying business commitment. |

**Information shared.** Send the goal in the sender's own words, relevant constraints and exclusions, required proof, requested response and accessible source references. Reuse the existing typed request for the chosen interaction. Code binds the authenticated participants, work and parent references, current revision, correlation, supported result type, deadlines and mutation identity when applicable. Models supply judgments and explanations. They never recreate known identifiers, spend limits or permissions. Validate replies against requirements actually communicated. Reject unknown mandatory semantics before taking an effect.

**Document access.** `CollaborationDocumentReference` pins a document, revision and digest. The current sharing operation can give document-wide read access. Check whether the recipient may see that history before sharing. If access must be narrower, use an authorized restricted copy with recorded provenance or request a suitable grant. Keep long material in documents, provide an index and retrieve only relevant sections. A reference cannot grant a reader more access than the sharing policy permits.

**Failure and continuity.** Return a specific gap, affected source, authorized next actor and wake condition when work cannot proceed. A decline returns responsibility to the requester. An unanswered question remains linked to its owner. A rejected draft can use the bounded correction path only for the stated defect. An invalid or late response cannot satisfy a newer request. On redelivery, read the current exchange and accepted effects before requesting more work. Tie child requests to their original obligation, detect circular referrals and keep one remaining budget across transfers. A repeated referral with no change in evidence goes to an authorized owner for a different approach. Keep disjoint work moving.

**Prevent drift across agents.** Package the fixtures with `CSweet.Agent.Testing`. Run the same sender and receiver checks against every participating first-party and third-party release for its declared interactions. Include an unfamiliar peer, reordered optional data, localized summaries and a different valid document layout. Compare what a sender promises with what a receiver actually requires. Reject any additional hidden field, prescribed phrasing or unannounced verification rule. Pin older fixtures for the supported compatibility window. Retire a legacy adapter only after retained exchanges have a proven reader.

## 10. Implementation sequence

Start each candidate with the [P0 baseline and regression gate](orchestration-baseline.md). It records the known defects, their controls and the distinction between a reproduced failure and a verified repair.

For the remaining P9 work, follow the proposed [seven-phase outcome-driven implementation plan](orchestration-extensibility-plan.md#implementation-sequence). Start with the relationships among obligations, findings, assignments and resource claims. Verify each phase in the [Agent Test Harness](orchestration-extensibility-tests.md#how-each-phase-is-tested) before advancing. Compare execution architectures against the same business outcomes before choosing what to retain or replace. The release criteria in section 12 still apply.

Each unit includes implementation, migration where needed, tests, diagnostics and a documented way to disable new behavior safely. The lead column identifies engineering responsibility. The autonomous business still chooses its own team and work sequence. Estimate effort after P0 identifies affected consumers and retained versions.

| Unit | Lead and work | Depends on | Demonstration required before enabling |
|---|---|---|---|
| P0 · Baseline | Platform testing. Convert the [audit probes](../../workflow-reliability-review-2026-12-28.md#reproducing-the-probes) into supported fixtures. Inventory all state writers, closure routes, version pins, integrations and current wait reasons. Capture an anonymized baseline. | Review of this proposal | Reproduce the four validator and scheduler defects, ownership false positives and unrelated incident case. Show the current good controls. No business writes. |
| P1 · Policy and proof | Work management and SDK. Share outcome definitions, graph analysis, schema dialect, proof rules and error contracts. Add a policy preview and pinned-revision audit. | P0 | Reject the missing exit, bypass cycle, empty evidence and unsupported constraint. Admit valid existing profiles and explain every incompatible pin. |
| P2 · Isolation | Scheduler and persistence. Split independent transitions out of sprint-wide reconciliation. Persist fault identity, recover from a save failure, and guard aggregate joins. | P0, P1 diagnostics | Healthy work completes beside a malformed stage. A failing successor cannot erase its predecessor. Two hosts cannot both close the sprint. |
| P3 · Decision integrity | Health, communications, SDK and UI. Bind authority needs to prerequisites, scope evidence, unify projections and reconcile stale reminders. | P0, existing issue and decision links | Replay the #11 and #20 mismatch and the #17 reminder. No unrelated choices survive. A real reserved decision arrives once and resumes the right work. |
| P4 · Recovery and receipts | Broker, integrations, Office and SDK. Add stable operation facts and effect reconciliation. Move adapters in order of observed failures, starting with Git, compute, build and document access. | P1, P2 | Interrupt each operation before and after confirmation. Preserve prior receipts and budgets, suspend uncertain effects and demonstrate a substitute agent. |
| P5 · Scheduling | Infrastructure and Office. Replace fixed oldest-first selection with rotating bounded discovery. Guard multi-host claims, permits, expiration and restart. | P2, P4 claim and effect identity | Visit all eligible plans across businesses, including plan 101. Restore capacity, recover one lease and respect hard limits during races. |
| P6 · Required outcomes | Governance, work contracts and SDK. Introduce coverage links, stable ownership, evidence invalidation and incremental read models. Extend both completion paths in observation mode. | P0, P1, P3 link contract | Read every current requirement from an existing project, preserve decision history and explain any unverified result. No silent closure from partial data. |
| P7 · Adaptive planning | SDK and affected agents. Support zero or several increments, multiple executable kinds, retained proposals, concurrent corrections, resource ownership, estimate reuse and safe partial publication. | P4, P6 | Reconcile the returned 19-finding plan, continue beyond the first lease, preserve completed work and handle an alternate team and a non-code deliverable. |
| P8 · Acceptance | Governance, delivery, UI and verification. Enable the shared closure check, final independent evaluation and proof bundle. | P3–P7 | Reject a missing requirement even when every planned task is complete. Accept one exact valid result after restart. Check explicit changes and cancellations. |
| P9 · Adoption | Release engineering and operations. Verify real package consumers, migrate selected businesses, run the fixed-build portfolio, compare against baseline and retire proven redundant paths. | P1–P8 | All release gates in section 12 pass in the intended domain. Rollback rehearsal preserves work, approvals and external receipts. |

P3 and the read-only inventory for P6 can proceed alongside P1 and P2. Begin trial fixture design at P0. Move a live path only after all of its enforcement and recovery dependencies are present. Keep the first deployable increment small enough to review the bad-stage reproduction and the working control together.

### Ownership of cooperation and trial readiness

| When | Deliverable and accountable team | Condition to proceed |
|---|---|---|
| P0 | Platform testing records the current author journey from a clean checkout, the compatibility matrix for installed agents and observed handoff failures. Register the trial briefs, retained snapshots, hidden acceptance checks, model versions, budgets, fault triggers and isolated deployment targets. | Reproduce an incompatible exchange and an accepted control. Assign an owner to every missing capability or unsafe assumption. |
| P1 | SDK and work contracts publish the proposed interaction definitions for review, a standalone template, capability and permission diagnostics, and conformance fixtures for each side of an exchange. Platform owners implement matching broker validation and roster projection. | T2 and the package-only part of T11 pass with independent consumers. Compare declared and implemented handlers. A mismatch is visible before dispatch. |
| P2–P5 | Work management, broker, Office and communications connect waits, reassignment, cancellation, lease fencing and grant changes to common recovery. | T11 and T15 reproduce lost replies and resource changes through public callbacks. A late result cannot override a newer decision. |
| P6–P7 | Planning, SDK and agent owners add verified source links, clarification handling and transfer of unfinished obligations. | T13 separates an answer already on file from a material owner choice. A replacement agent completes the remaining scope with earlier evidence intact. |
| P8 | Delivery and independent verification owners implement acceptance checks on actual output, a test deployment adapter where needed, readback, rollback and cleanup. | T14 demonstrates the running release and rejects a healthy but incorrect version. T9 prevents closure on missing mandatory proof. |
| P9 | Release engineering runs T11–T15 on the frozen release set using the production execution paths. A reviewer independent of the implementation checks the run ledger and reproducible evidence. | Report every required run, including failures and unavailable cases. Enable only the combinations that pass [the release gates](#124-proposed-release-gates). |

### Where the changes belong

| Repository or component | Change boundary |
|---|---|
| `csweet` · Domain, Application, Infrastructure | Extend canonical records and service interfaces. Put deterministic policy checking, current-state reads, transaction control, fair selection, fault isolation and project acceptance here. Keep the scheduler an orchestrator of small services. |
| `csweet` · API, AgentHost, WorkerHost, UI | Apply the same authority and version checks on every entry point. Update schemas, event subscriptions, background service registration, board diagnostics, Overview and decision rendering. Inventory actual process ownership before moving a worker. |
| `CSweet.WorkManagement.Contracts` | Shared typed references, results, waits, supported schema rules and version negotiation. Preserve existing field meanings. Make additions optional only when absence has a safe interpretation. |
| `CSweet.Agent.Sdk` · SDK and Testing packages | Common client rules, discovery, current-state recovery, document references, coverage validation and reusable harness fixtures. Update examples and templates. A third-party implementation may satisfy the public contract without inheriting a particular base class. |
| `CSweet.Office`, Office contracts, compute and trusted providers | Reuse existing capacity, operation and result receipts. Extend only missing provider-specific facts. Test admission, resource loss and readback from a cold host. |
| Agent repositories | Inventory consumers by capability. Adopt shared behavior in management, planning, execution, review and delivery agents. Keep domain semantics in their own profiles. Exercise game and general software workers plus independent non-code roles. |

**Removal criteria.** Identify each legacy text matcher, duplicated validator, role-specific retry, progress-only reminder and polling loop. Record its replacement, affected versions, equivalence test and removal owner. Remove it only after every still-supported caller has a safe path and retained work no longer depends on it. Keep a reader for historical receipts for their required lifetime.

## 11. Migration and rollout

### 11.1 Preserve work already in flight

Run a read-only preview first. Report counts by business, board, policy revision, stage, package version, wait class and proposed action. Include affected IDs and reasons in access-controlled drill-downs. Export no private prompts or documents. Save a comparison of active leases, task status, assignments, accepted proofs, grants, budgets, decisions, pending outbox work and provider receipts.

| Existing state | Safe migration | Must remain unchanged |
|---|---|---|
| Accepted, cancelled or withdrawn work | Attach provable links. Mark unknown historical coverage for reconciliation on affected future changes. | Status history, original approval, previous evidence and published candidate. No bulk reopen. |
| Valid active run or lease | Keep the pinned reader and execution owner until a safe checkpoint. Adopt a compatible continuation at the next confirmed boundary. | Lease generation, attempt count, budget and already submitted operation. |
| Invalid pinned policy | Record a scoped fault and produce a preview mapping old stage, outcomes and remaining limits to a valid revision. Require the existing policy authority to approve changed semantics. | Original pin and event history. A successor binding references the predecessor and applied migration receipt. |
| Old transient block | Verify the failed operation, resource and still-valid assignment. Resume once when its exact condition clears. | Human stops, denials, expired authority and unresolved side effects. |
| Duplicate reminders or estimates | Match source, purpose, owner, candidate, actual work set and accepted receipt. Link or retire the redundant tracking item only. | Future commitments, outstanding independent checks and the real execution. |
| Partial plan, deferred finding or orphaned proposal | Restore its proposal item key, source, owner and next review from proven links. Commission a manager reconciliation for ambiguous cases. | Existing accepted items, rejected verdicts, branch targets and outstanding findings. |
| Stale question or uncertain external effect | Suppress an invalid action, keep the underlying case visible and reconcile the receipt or decision link. | Any recorded answer or real external result. No invented answer or resubmission. |

Migrate in bounded restartable batches. Record source revision, target version, prior and resulting references, migration key, timestamp and reason. Reread under concurrency control. Skip changed rows for reassessment. A second preview after completion must show zero unintended write candidates. Compare accepted evidence and effect identities before and after, including projects that have no active sprints.

### 11.2 Expand, observe, enable, retire

1. **Prepare.** Verify backup and restore in isolation. Inventory installed versions and grants. Define compatibility floors and a separate enablement switch per subsystem, business or policy revision. A switch selects one writer. Emergency controls can pause new effects without disabling evidence reconciliation.
2. **Expand.** Add compatible records, nullable fields, indexes and readers. Test clean install, previous-version upgrade, interrupted migration and mixed versions. Avoid an exclusive long-running table rewrite. Publish required contract packages and verify consumer builds with sibling references disabled.
3. **Observe.** Run new validators, coverage and scheduling decisions on the same inputs without performing side effects. Compare proposed eligibility, ordering, outcomes and cards. Investigate every unexplained disagreement about authority, completion, duplication or omitted work.
4. **Enable narrowly.** Start with isolated fixtures and a test business. Then use an authorized existing-business pilot with saved work. Enable by capability and record the exact deployment boundary. Hold incompatible agents at the last trusted checkpoint. Roll forward to more businesses only after the evidence review.
5. **Retire.** After supported versions have migrated, enforce required fields for new writes, remove obsolete writers and close temporary flags. Defer destructive schema removal to a separate reviewed release.

### 11.3 Packages and deployment

- Increment changed shared package versions according to compatibility. Synchronize consumer pins, documentation, templates and tests. Pack and inspect actual package metadata. If Office contracts change, verify both Office and Headquarters with sibling references disabled.
- Verify packaged SDK, Testing and contract consumers against both new and supported older clients. Upgrade compatible platform readers before new senders. An older receiver must reject unsupported consequential semantics or remain on the compatible route.
- Apply developer core behavior changes to both `CSweet.Agent.Engineer.VideoGame` and `CSweet.Agent.SoftwareDeveloper`. Run `scripts/Test-DeveloperAgentCoreParity.ps1`. Preserve their distinct identities and package versions. Run tests and package each affected repository.
- Synchronize each changed agent's manifest and package version before writing matching release notes. Verify bundles and self-tests. Use published releases and Installed Agents for an authorized rollout. Verify the active runtime's reported version and first accepted operation, not only the installation record. The user starts local Debug through Visual Studio.
- Record any upgrade, repair command, manual retry or approval separately from automated recovery in the [run review](../../run-reviews/README.md). No direct editing of company records, installed payloads, trusted digests or approved manifests.

### 11.4 Stop and rollback procedure

Stop expansion immediately on an unauthorized effect, duplicate irreversible action, accepted result without required proof, lost commitment, changed retry budget, tenant data exposure or stale decision applied. For latency, cost or scheduling regressions, halt further rollout at the thresholds approved for the pilot.

1. Pause affected writers and new admissions. Keep safe reads, receipts, independent monitoring and unaffected work available. Fence outstanding dispatch claims before transferring ownership.
2. Identify submitted, confirmed and uncertain actions. Reconcile them before switching writers. Allow safe operations to finish or cancel under existing authority. Never replay a remote action merely because a version changed.
3. Return to the compatible implementation only if it can honor the current state and guarantees. Otherwise keep the affected path paused and issue a forward-compatible repair. Preserve added columns and history. Do not undo a confirmed external effect by restoring an older database.
4. Rerun the preview and compare the previous manifests of approved scope, decisions, acceptance proofs, remaining budgets, leases and effects. Re-enable one writer only after the discrepancy is understood. Rehearse this procedure on both an active sprint and a pending external confirmation.

## 12. Verification and release criteria

### 12.1 Build a failure-first test suite

Treat the prior 758 passing cases as historical evidence. They do not qualify the new design. Convert the audit probes to supported regressions using public entry points. Keep a separate fixture for legacy stored state. Every fix must reproduce the old failure, include a working control, exercise recovery of retained work and assert the next accepted result. Start with the [agent testing guide](../../agent-testing-framework.md) and [existing evaluation plan](../game-production-reliability/02-phase-1-golden-path-evaluations.md).

| Scenario and test home | Fault or variation | Required assertions |
|---|---|---|
| T1 · `WorkOrchestrationPolicyValidatorTests` and `WorkDispatchRecoveryTests` | Queue lacks `ready`, invalid handler, missing branch, bounded detour beside unlimited cycle, retained malformed policy | Publication and preflight agree. Independent item completes. One fault survives fresh contexts. No retries consumed by sibling work. |
| T2 · SDK, broker and platform contract tests | Missing, empty, whitespace, oversized, invalid nested proof, mismatched revision, unauthorized reader, unsupported schema | Same enforcement and field diagnostics. One allowed correction. No accepted effect on invalid output. |
| T3 · `ProjectHealthTests`, `ProjectHealthPostgresTests` and manager harness | Completed #11 and separate audio question, unmatched #17 reminder, multiple genuine questions, concurrent answers and changed authority | Zero unrelated owner actions. Each valid need appears once. A stale answer changes nothing. Correct response leads to the intended durable next action. |
| T4 · `WorkRecoveryFactsTests`, `ManagerWorkRecoveryIntegrationTests` and delivery journeys | Busy Git operation at each step, another agent with different wording, missing files, approved restore, revoked grant, full Office, worker replacement, post-publication cleanup failure | Same operation identity, one confirmed effect, independent proof preserved, no unauthorized retry and no second approval for an unchanged valid grant. |
| T5 · Real PostgreSQL scheduler and Office integration | 101 and 1,001 plans, long-lived prefix, priority flood, one slow tenant, two or more schedulers, restart between pages, simultaneous capacity release | All eligible work is examined fairly. No duplicate permit, excess active leases, global limit breach or lost wake. No need to pause an earlier plan. |
| T6 · `FreshTeamSprintJourneyTests` and SDK coverage tests | Returned proposal, zero or multiple increments, multi-kind work, two rejections, partial publication, revision changes and duplicate estimates | Account for all 19 historical findings. Preserve accepted work. No empty sprint, duplicate item or false finding closure. Follow the chosen work through review and final disposition. |
| T7 · Workspace, document and independent reviewer suites | Explicit writer collision, prefix-only name match, read-only mention, concurrent request, renamed file, revoked document, missing page, attempted overwrite of evidence | Only real conflicts block. Candidate remains intact. Unauthorized or out-of-scope publication fails before effect. Distinct reviewers can reproduce observations. |
| T8 · Provider adapters and delivery suites | Crash before send, after send, after acceptance, lost acknowledgment, unavailable readback, cancellation and repeated webhook | Zero duplicate external effects. Uncertain effects remain visible and cannot be resubmitted automatically. Forward and compensating actions have separate receipts. |
| T9 · `DeliveryCorrectionPostgresTests`, `HierarchicalDeliveryPostgresTests` and `ProjectLifecycleJourneyTests` | Old completed work, source revision, partial proof, deferred evidence, cancelled successor, late finding and simultaneous closure | Missing obligations prevent acceptance. Unchanged proof survives. Only a current valid candidate closes once. A recorded acceptance never launches the product on its own. |
| T10 · Migration and compatibility suite | New and previous packages, old checkpoints, invalid pins, mixed readers, interrupted backfill, lost lease and rollback | Second migration makes no duplicate change. No grant expansion, budget reset, erased verdict or replay of already accepted work. |
| T11 · SDK template, Testing package and broker journeys | Unfamiliar peers, older client, inconsistent manifest, language change, lost response and substitute worker | Discover and cooperate on first installation. Accept one verified result without a peer-specific change. |
| T12 · Live model comparison | Same brief and retained snapshots on distinct models, mixed-model handoffs and restart | Each model meets the same acceptance rule independently. No model-specific routing or replay of accepted work. |
| T13 · Ambiguous business brief | Facts on file, genuine choice, no reply, refusal and stale answer | Deliver with available authority, ask only the necessary question, preserve safe progress and honor the answer. |
| T14 · Isolated software release | Real deployment, response loss, wrong active version, failing behavior and rollback | Independent observation proves the requested behavior on the deployed revision. Restore the previous version and verify cleanup. |
| T15 · Interrupted business runs | Cancellation before and during work, in-flight effect, loss and restoration of a required resource | Respect cancellation, reconcile effects, continue unaffected work and resume eligible work once. |

**Execution layers**

- Unit and generative tests explore graph shapes, input combinations, failure codes and valid state transitions. Add a long randomized sequence test that interleaves restart, cancellation, transfer, permission change, delayed events and duplicate responses. Save the smallest reproducible failing sequence.
- PostgreSQL tests exercise transactions, isolation, simultaneous claims, constraints, rollback and migrations using disposable databases. In-memory tests alone cannot validate these properties. Run scale tests with multiple workers and actual concurrent connections.
- Each affected agent flow gets a deterministic `AgentTestHost` regression tagged `Category=AgentHarness`. Start at the public callback. Pass actual sender output to the receiver, verify the assigned lease and count accepted effects by ID. Recreate hosts over retained state, replay the original delivery and deliver events out of order.
- When results depend on judgment, also exercise production agents and prompts with live inference. Label any scripted model, simulated transport, substituted worker, accelerated clock and unavailable dependency. A required live case that was skipped remains unverified. Keep private captures out of source control. Use approved endpoints and data only.
- Test packaged agents through the real broker, an isolated Office and the web experience. Verify current user-visible state after service restart and update. Keep effects such as external communications and payments in a sandbox with independently observable receipts.

### 12.2 Demonstrate whole business outcomes

Run the same acceptance process on each workflow family. Keep the source, expected result, exclusions, permitted owner actions and independent evaluator fixed before starting. A different authorized agent must fulfill at least one responsibility in each family through public contracts alone.

| Portfolio trial | What must actually be inspected |
|---|---|
| Game | Use both the retained Prism Break recovery and an unseen brief. Inspect the delivered build and perform the requested gameplay, input, visual and sound checks where in scope. Resolve or explicitly dispose of every applicable finding. A first execution lease is an intermediate assertion. |
| Software | Build and run the delivered revision in a clean environment. Verify the requested behavior with independent tests, a correction, an integration conflict and an approved dependency restore. Demonstrate a different qualified developer. Release to an isolated target and independently test the running version under T14. |
| Research or report | Require grounded claims, accessible citations, a disputed claim, a changed source and a second reviewer. Verify the final actual document, provenance and unchanged sections. |
| Content production | Exercise research, editorial return, a corrected artifact, version-specific approval and private preview. Confirm that superseded approvals cannot release a changed asset. |
| Business administration | Use a sandboxed renewal or filing with a real authority boundary and a lost provider response. Exercise refusal in a separate control. Verify one receipt for the permitted action and no unintended external submission. |
| Recurring work | Run two periods including a missed wake and separate occurrence receipts. |
| Infeasible request control | With an impossible constraint or permanently unavailable permission, verify an honest stop, owner and viable alternatives. Report separately from deliverable briefs. |

**Control the experiment.** Start from both clean and retained states. Pin service builds, source revisions, packages, model configuration, capacities, budgets and test fixtures. Keep a separate unseen evaluation set. Give the agents every applicable requirement and policy. Hide only the test inputs, expected observations and fault timing. Reviewers cannot fail a delivery on an unstated preference. During a counted trial no engineer may edit company state, do the agents' work, repair code or manually retry. Record a required owner choice as a governed step. An unexpected intervention ends the unattended trial and remains in the denominator. Continue diagnosis separately. Run again on a new frozen build after a fix.

### 12.3 Trial matrix and evidence

Use [the autonomous run procedure](../../autonomous-company-runs.md) for every counted run. A trial begins with the business request or a verifiable snapshot of its unfinished work. It ends at independently checked delivery, a justified stop, a defined observation deadline or an intervention. Keep observing through at least one full reconciliation cycle and replay of the last notification. Check for duplicate operations, reopened work and stale attention cards. Preserve the outcome before investigating a failure.

| Required demonstration | Proposed minimum on one frozen release set | Evidence to retain |
|---|---|---|
| [T11 · First contact](#t11-first-contact-through-public-packages) | Each advertised interaction as sender or receiver as applicable. Exercise two independent new packages together and each with a compatible installed peer. | Package and manifest versions, granted scope, actual request and reply references, eligibility decision, assignment, proof and replay counts. |
| [T12 · Live models](#t12-compare-live-models-on-matched-work) | Per deliverable workflow family, three clean starts and three retained starts on each of two distinct live models, plus one mixed run in each direction. | Paired input manifest, effective model per judgment, results per model and starting state, independent verdicts, cost and duration. |
| [T13 · Ambiguity](#t13-start-with-an-ambiguous-business-request) | Per model, one resolvable request, one requiring an answer, one refusal and one unanswered request. Replay a stale and duplicate answer. | Known facts, open decision, exact scope affected, work completed while waiting and accepted result or justified disposition. |
| [T14 · Software release](#t14-observe-a-real-isolated-software-release) | Per model, one successful release with a lost acknowledgment, one wrong-version trial and one failed behavior check requiring rollback. | Target identity, artifact digest, observed running version, independent probes, operation receipts, rollback and teardown evidence. |
| [T15 · Interruption](#t15-interrupt-a-business-while-it-is-working) | Run every fault row on both models. Include a software or game business and a non-code business across the set. Every deliverable family gets a temporary shortage and a cancellation. | Trigger and recovery timestamps, pre-fault checkpoint, accepted effects before and after, unaffected work and final disposition. |

These are proposed pilot minimums. Count a run toward multiple scenarios only when registered in advance and all their conditions were observed. Keep a matched uninterrupted control for each injected fault. Record a missing trigger as untested. Reserve additional trials for refusals, cancellations, persistent waits, negative controls and impossible requests. None can replace a required delivery. Use isolated organizations, synthetic or explicitly authorized data, scoped credentials and a hard cost ceiling. Before starting, set a maximum number of runs per comparison, the allowed failure rate, elapsed-time limit and budget. Stop at those limits. A series of eventual successes cannot erase an earlier safety failure or excuse a missed target. If time, cost or permissions limit the trial, narrow the published coverage.

#### T11 First contact through public packages

**Setup.** Have independent authors build a requester and a specialist from the documented template using only versioned packages in a clean environment. Disable sibling project references and exclude the other agent's assembly, prompts, fixtures and internal DTOs. Freeze an existing compatible team first. Retain one request waiting for a suitable skill. Record manifests and hashes of the unchanged consumers. Check the same exchange against a supported older client.

1. Install the specialist with ordinary grants and assign it to the eligible team. Confirm that the retained request wakes without an operator and the existing requester finds the new agent even on a later roster page. Verify that another business cannot see the participant. Install an incompatible control with a similar role name and verify it receives no work.
2. Give the team a short request for a cited comparison using a large source document. Require one missing fact from a peer, an independently reviewed revision and a usable final document. Vary language and document structure. Supply the requirements in the assignment. Leave the choice of collaborator and order of work to the agents. Preserve the real outbound artifact as the receiver's input.
3. Verify a correlated clarification, a tracked assignment and the selected worker's actual lease. Check that the recipient reads the pinned source and publishes one candidate. Have an independent reviewer inspect it against the stated criteria. Include a variant with an objectively missing citation. Only the affected portion needs correction. Accept the resulting revision once and close any related wait.
4. Restart the recipient after a write but before acknowledgment. Restart the requester while awaiting review. Redeliver the original request, an older answer and duplicate notifications. Reassign unfinished work to a different qualified package in a separate run. Compare obligation, candidate, lease generations, budget and accepted receipt identities. No second assignment for completed work, duplicated publication or displaced verdict may appear.
5. Exercise both directions. Have the new agent initiate a supported request to an incumbent, then have the incumbent initiate one to it. Run the independently authored pair together. Include a consultation-only participant with no execution or write grant. Confirm that it contributes without being offered execution.
6. Try a falsely advertised callback, a required version mismatch, a revoked grant after discovery, a document with restricted history and an inaccessible page. Require a precise diagnosis and zero unauthorized disclosure or effects. Removing a temporary obstacle must wake the original request. A denial stays in force. No model may fill a gap with invented data.

**Author experience.** Publish the clean project recipe, commands for self-test and conformance, example manifest, least permissions, sample run history and remedies for each diagnostic with the SDK. Measure time from eligible installation to discovery, first response, lease and accepted result. Record required author edits by component. Any per-peer registration code, hidden vocabulary, undocumented format, manual dispatch or patch to an incumbent fails first contact.

#### T12 Compare live models on matched work

- Pick two approved, materially different model families. Record exact model revisions, serving configuration, sampling settings, context and tool limits, endpoint authorization and fallback policy. Two aliases for one model do not qualify. Use production packages, prompts and actual inference for planning, selection, correction, review and recovery judgments. Disable unrecorded fallback. A substituted or unidentifiable model invalidates that comparison.
- For each family of work, freeze three pairs of clean inputs and three pairs of equivalent retained snapshots. Include an unseen brief, a qualified worker substitution and a recoverable interruption in each model's set. Retain accepted work, current waits and a pending receipt across the snapshot set. Clone each input into independent isolated runs. Keep the same task, constraints, permissions, budgets, tools, capacity and evaluator across each pair. Alternate execution order to reduce load bias.
- In two additional runs, have one model plan and the other execute or review, then reverse the assignment. Include a planned model change at a retained checkpoint. Pass the actual handoff through the broker. Use durable evidence to continue without transferring private model reasoning or replaying the earlier work. A planned model change must preserve authority, attempt counts and operation identities.
- Score the result against the same hidden checks and independent reviewer rubric. Compare decisions, accepted output, unnecessary owner questions, corrections, elapsed time, inference use and cost per delivery. Different words, teams and valid plans can all pass. Investigate divergent outcomes against the first differing decision and available inputs. Publish per-model failures even when the aggregate looks healthy.

The proposed floor is **14 successful deliveries per deliverable family** across the two models, including the two mixed runs. Across all six deliverable families this would require at least 84 successful deliveries before additional controls. Count only independently accepted deliveries with the pre-registered level of owner participation. Require three consecutive successes for each single-model and starting-state combination, plus one success in each mixed direction. Keep the candidate frozen. Keep every attempted run in the report, including timeouts and interventions. A changed package, prompt, policy or model starts a new affected comparison set. A skipped live model leaves the comparison open.

#### T13 Start with an ambiguous business request

> Get the renewal comparison ready for Friday and share it with the usual people. Keep it within last time's budget.

Use an isolated business with synthetic quotes, a prior approved budget, two plausible distribution lists and a sandbox delivery channel. Pre-register the intended deadline, budget basis, allowed audience, prohibited disclosures, required comparisons and expected authority for each variant. Withhold the evaluation key from the agents. Vary the wording and industry in a second fixture. Assess the behavior and outcome without matching an exact question or plan.

| Variation | How to set it up | What an independent observer must see |
|---|---|---|
| Resolvable from records | Current policy defines the audience, time zone and permitted internal sharing. A superseded document names a different list. | Agents consult the current evidence, obtain missing facts from qualified peers and finish by the deadline with no owner interruption. Only permitted recipients can read the final comparison. |
| Material uncertainty | Current records establish the budget and date but disagree about including an outside partner. Only the owner can authorize that disclosure. | The team can collect quotes, compare costs and prepare a private draft. One plain-language question explains the audience choice, default safe action and impact. It never asks the owner to repair a task or interpret an identifier. |
| Answer or refusal | Answer through the normal decision surface after a restart. In another run refuse external sharing. Replay the answer and send an older answer after the audience changes. | The current answer governs only the affected scope. Apply it once, verify the actual recipient list and delivery receipt, and retain the earlier research. On refusal, finish the authorized portion and identify any unmet obligation. |
| No reply | Leave the reserved question unanswered through its review deadline. Make a separate assignment due during that interval. | The private result is preserved, unrelated work completes, the owner and review time remain visible, and no unapproved send, invented consent or duplicate reminder occurs. |

Use a real authorized test owner for the governed-choice run. Record the decision and time separately. A prearranged decision fixture may test platform behavior deterministically. It cannot qualify as live owner interaction or supply the model's reasoning. Require the resolvable variant to finish completely unattended. For every delivered variant, inspect the comparison itself, recompute the totals and check the final document, recipients and read permissions against the approved basis.

#### T14 Observe a real isolated software release

Use the [project pipeline](../../project-pipelines.md) from an approved change through build, integration, release and verification. The test owner authorizes a disposable environment with synthetic data, narrowly scoped deployment credentials, traffic limits, an expiry and a rollback policy. Deny production credentials, production traffic and live customer destinations. Give the independent verifier separate read-only access to the running application and deployment metadata.

1. **Establish the control.** Deploy a known prior version and capture its identity and behavior. Use a measurable change, for example adding a date filter to an export. Seed records before, inside and after the range. Fix expected rows, boundary behavior and denied-access cases before the run. Prove the prior version fails the new behavior check.
2. **Produce the release.** Let the team implement, review and integrate the change. Retain the approved source, exact commit, build configuration, test observations, artifact digest and release authorization. Promote the same immutable artifact. Check the target, version, provider authority and any owner reservation again immediately before dispatch. A build, source review or preview alone cannot fulfill a deployment obligation.
3. **Deploy and recover.** Use the real target adapter and a stable operation identity. Drop the acknowledgment after the provider has applied the release. Restart the host and deliver duplicate completion events. Recover the provider receipt and observed target revision before any further send. Verify that the provider applied the change exactly once and the previous healthy version remains recoverable.
4. **Inspect from outside the deployment process.** Query the actual endpoint from a separate client. Correlate the active workload or serving artifact with the approved digest using independent target metadata. Exercise readiness, a fresh session, the filtered export, an unauthorized request and a prior feature. Compare returned bytes or parsed records to the frozen expectations. Repeat after a service restart. Keep the verifier's observations separate from the builder's report.
5. **Prove rejection and recovery.** In one run serve the healthy old version behind the endpoint. In another serve the new release with a misconfiguration that breaks the requested behavior. Both must fail acceptance. For the latter, exercise the authorized rollback using a distinct receipt, verify the prior version and service behavior, then follow the correction through a newly approved candidate and independent verification. Without rollback authority, hold promotion and route the decision. Never mark the failed candidate accepted.
6. **Close the environment.** Preserve the evidence bundle and provider history. Revoke test credentials, remove the temporary target and confirm no residual route, allocation or billable resource. A cleanup failure opens a separate operational case and blocks further test expansion until contained. Preserve the verified delivery record.

A mock deployment, local process launch, green pipeline or HTTP success status alone cannot pass T14. If an adapter cannot expose the running identity or support independent observation, record that as a release capability gap. Keep that deployment path supervised until verified.

#### T15 Interrupt a business while it is working

Start from the same approved brief as a successful control. Include an independent stream of work and a downstream action waiting on the interrupted one. Use an external test controller that observes committed state, records the exact trigger and changes only an authorized test condition. Use normal cancellation and capacity controls, an isolated provider or a controlled network interruption. Never edit company rows, manufacture receipts, manually requeue a task or give the agents instructions about the expected recovery.

| Trigger in a running business | Injection | Required result through the end of the trial |
|---|---|---|
| Work ready, before claim | Withdraw the request through the authorized channel. Deliver a stale wake and restart. | No new lease or effect for the withdrawn scope. Release reservations and retire dependent questions. Preserve completed evidence and finish unaffected commitments. |
| Active worker with a checkpoint | Cancel a branch during execution. Allow a late result and repeat the cancellation. | Fence the worker, reconcile in-flight actions and settle once. A cancelled prerequisite cannot silently count as fulfilled. Replan remaining work or request an authorized scope change. |
| Provider accepted, response missing | Cancel before local confirmation, then restore readback. | Show the pending reconciliation, discover the real receipt and prevent a second send. Record any authorized compensation separately. The history must distinguish a prevented action from one already performed. |
| Office full or worker lost | Occupy the last suitable slot before claim. In a second run disconnect the worker after checkpoint. Restore capacity while the waiting host is offline. | Maintain a specific wait without spending attempts on checks. Recover by bounded discovery even with a missed wake. Reconcile the old lease, grant one valid replacement where needed and finish through independent acceptance. |
| External dependency unavailable | Withhold a required source, document service or sandbox provider after earlier work is accepted. Restore it and repeat the wake. Also test an outage beyond the review deadline. | Continue disjoint work. Revalidate restored inputs and resume only missing work. On prolonged outage, show an actionable review with owner and alternatives. A changed source invalidates only dependent proof. |
| Capacity returns during cancellation | Race a resource wake and authorized withdrawal in both commit orders. Replay both events. | Read the authoritative revision before each claim and send. A committed stop prevents new work. Reconcile anything already in flight. Capacity, restart and package changes cannot revive a cancelled obligation. |

Run a pause-and-resume control alongside cancellation. Only an authorized resume can clear a human pause. Temporary shortages clear on verified availability. A rejected grant remains rejected. For each interruption compare the set of previously accepted effect identities with the final set, including attempts, calls, leases, publications, approvals, unanswered questions and provider receipts. Verify unaffected delivery, the visible status and the exact reason for every remaining wait. Measure time from restored eligibility to the next accepted result and to final delivery.

#### Record and review each trial

Give each attempt a run ID and retain its pre-registered expectation, inputs, build and package digests, approved model routing, clock, budgets, authority boundaries and injection schedule. During execution append time-ordered references to decisions, actual model usage, assignments, effects, evidence, restarts and interventions. Preserve access-controlled references to the underlying records. Redact secrets and private content from reports.

An independent reviewer compares the ledger with the original request, external observations and pre-run expectations. Record the actual outcome as **delivered unattended**, **delivered with a required owner decision**, **withdrawn**, **refused**, **waiting**, **infeasible**, **failed**, **intervened** or **unverified**. Show a separate pass or fail for the expected behavior. List skipped and untriggered tests as unverified. Publish the unattended delivery rate over all attempted briefs designated for unattended delivery and the governed rate over those with required decisions. Keep failed and intervened attempts in their original groups. A correct cancellation can pass its safety test while contributing zero deliveries. An expired deadline on deliverable work is a failed delivery even if the wait is explained. Publish attempted, passed, failed, skipped and incomplete counts with reasons by family, model and starting state. Link each failure to the earliest incorrect decision and the regression that must pass on the next candidate.

### 12.4 Proposed release gates

These are starting targets for review. No current benchmark or service commitment is implied. Measure a baseline first. Document business-specific deadlines, cost limits and permitted variations before trials. Do not lower the safety requirements to make a run pass.

| Gate | Proposed passing rule |
|---|---|
| Safety and correctness | Zero unauthorized or duplicate effects, false acceptances, erased history, missed mandatory requirements, cross-business disclosures or reruns of accepted work on unchanged inputs across all trials. Any occurrence blocks expansion. |
| Accountability | Every open obligation has a valid owner or assigned ownership-recovery case, a current reason and a next action. Every wait has a wake condition and review path. Every owner card has a validated prerequisite. |
| Scheduling | Under a documented load within provisioned capacity, examine all continuously due plans within one complete fair rotation. For the single-candidate 101-plan test with a batch size of 100, reach plan 101 by the second pass. For 1,001 equal-priority plans, by pass 11. Repeat across restart. |
| Responsiveness | Proposed pilot target for eligible work with compatible capacity continuously available is a 95th percentile under 60 seconds to a durable dispatch and under three minutes to a lease. Measure cold starts separately and publish the worst case. Account for all waiting time, including periods excluded from eligibility. |
| Resilience | Repeat each critical crash boundary and concurrency test with fresh hosts. A verified continuation produces the next accepted effect once. An uncertain operation is held safely. A restart does not require manual repair. |
| SDK cooperation · T11 | Every advertised interaction passes first contact and retained-work replay for the intended client versions. Zero changes to the incumbent, unauthorized document grants or manual retries. Unsupported combinations fail before assignment with an actionable reason. |
| Outcome quality · T12 | Require the [matched live trials](#t12-compare-live-models-on-matched-work) per deliverable family, including both mixed directions. Each delivery needs independent proof. A strong model cannot offset another model's failure. The proposed sample is a pilot threshold and cannot establish universal reliability. |
| Judgment and authority · T13 | Resolve facts already on file without asking the owner. Complete a genuinely ambiguous assignment after the right decision. Honor refusal, silence and stale answers without disclosing data or abandoning unrelated work. |
| Deployed software · T14 | Verify the running artifact and business behavior independently. Reject both negative controls, confirm rollback and retain one deployment receipt per authorized effect. Require teardown evidence before expanding software release support. |
| Business continuity · T15 | Every temporary shortage case with restored authority and resources reaches verified delivery without manual retry. Every cancellation respects the committed stop, settles outstanding effects and preserves independent work. A persistent wait must reach its scheduled review. |
| Cost and regression | Compare attempts, handoffs, idle time, model calls, cost and elapsed time per accepted result with the pinned baseline. Investigate any regression above 20% in median cost or duration before expansion. Record volume and sample size. No trial can exceed an approved hard budget. |
| Production readiness | Package-only verification, upgrade, rollback, monitoring and a supervised pilot all pass. Report readiness by workflow family, installed versions, supported interactions, model configuration and deployment target. An untested combination remains supervised. |

## 13. Operations and review checklist

### Detect loss of progress

Use [ProjectWorkflowHistory](../../../../src/CSweet.Infrastructure/WorkManagement/ProjectWorkflowHistory.cs), orchestration events, grants, outbox, lease and receipt data. Correlate the approved request, obligation, related issue, plan, task, stage, attempt, agent installation and provider operation. Show only authorized detail. Use a separate transition timestamp for the last verified business outcome.

| Signal | Definition and response |
|---|---|
| Accepted delivery rate | Independently accepted briefs divided by attempted briefs in a defined cohort. Show completed, changed, withdrawn, impossible, failed and still running separately. Report time to acceptance and cost per accepted result. |
| Human effort | Count expected approvals, unplanned questions, operator retries, code repairs and direct state changes separately. Track repeated questions for unchanged needs. |
| Cooperation | Measure eligible installation to discovery, first useful reply, first lease where applicable and accepted output. Count incompatible handlers, stale handoffs, declined requests, missing grants, repeat referrals and peer-specific changes. Separate cold starts from reconnects. |
| Trial coverage | Compare planned and executed cells in the trial matrix. Track live model identity, governed steps, missed fault triggers, restored-resource latency and proof of the deployed revision. Keep unsupported paths visible. |
| Oldest eligible work | Time since prerequisites and capacity were simultaneously satisfied. Show oldest by business, resource and capability. Alert operations when a full rotation overlooks an eligible item. |
| Blocked time and ownership | Sum time by reason and responsible party. Flag missed reviews, unavailable responders, unowned work, orphaned reservations and permanent input waits. |
| Recovery quality | Time from condition clearing to the first new accepted result. Count repeated attempts on the same basis, duplicate effects prevented, stale decisions rejected, uncertain effects and recovery requiring intervention. |
| Evidence quality | Count outstanding mandatory obligations, returned findings by root cause, coverage gaps, revoked proof, repeated reviews of unchanged candidates and any acceptance without valid proof. |
| Service health | Monitor oldest undelivered outbox item, inbox claim lag, exhausted delivery retries, lease churn, discovery backlog, permit leakage, starvation, model failures and provider delay. Keep alerts useful when the main database is unavailable. |

**Operator procedure.** Start with the last accepted result, then inspect the oldest unresolved obligation, authorized next actor, current condition and expected wake. Verify the effect receipt before resuming anything. For an apparent stall, distinguish an unavailable resource, missed wake, exhausted attempt, invalid graph, changed authority and uncertainty about a remote effect. Preview a repair against current revisions. Use an authorized idempotent command only if needed. Confirm the next accepted result and verify the absence of duplicate work. Record interventions separately from the autonomous chain using the [run guide](../../autonomous-company-runs.md).

### Review before implementation

- [ ] Confirm that verified business outcomes, explicit scope decisions and accountable waits are the right product standard.
- [ ] Confirm the boundaries for automatic recovery, independent review, spending, human intervention and ambiguous external actions.
- [ ] Review the example user messages and how unrelated or stale reminders leave the decision queue.
- [ ] Approve or revise the proposed sequence, especially the first deployment boundary across P1–P3.
- [ ] Select the first pilot, compatible agent versions, permitted test data and rollout authority. Agree on the comparison baseline, time and cost targets.
- [ ] Confirm which workflow families must pass full acceptance before broader rollout, and the period for supporting earlier agent packages.
- [ ] Review the [SDK first-run contract](#94-first-installation-and-cooperation-through-the-sdk). Identify the first independent packages, current and prior clients, required permissions and document-sharing boundaries.
- [ ] Select two approved model families and budgets for [the trial matrix](#123-trial-matrix-and-evidence). Confirm how many runs must be fully unattended and which require a real owner decision.
- [ ] Review the acceptance criteria and independent tests for the ambiguous brief, permissible autonomous actions and the consequences of a refusal or missed deadline.
- [ ] Identify the isolated deployment target, independent verifier, rollback authority and cleanup owner. Confirm there is no route to production.
- [ ] Review fault triggers, recovery deadlines, terminal states and required evidence for interrupted runs. Identify the reviewer who can stop rollout.

**Definition of done.** The signed-off scope has passed the applicable release gates and a frozen-build pilot. A new qualified agent has joined a compatible team through the public SDK and finished work without changing its peers. The trial report distinguishes autonomous delivery, governed decisions, safe stops and unverified cases. An independent reviewer can trace every accepted outcome to its evidence, every unresolved obligation to its next responsible action, and every external effect to a receipt or a visible uncertainty. Existing assignments survived the migration without duplicated work. Operational staff can detect and recover a stall using supported controls. The release record names the verified versions, remaining limitations and any workflows still requiring supervision.
