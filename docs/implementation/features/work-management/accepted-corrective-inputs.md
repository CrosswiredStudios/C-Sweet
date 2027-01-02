# Accepted corrective inputs

`AcceptedDocumentDependencies` resolves a declared document through explicit
`WorkDeliveryCorrection.SourceItemId` / `SourceItemIds` and
`RemediationTaskIds`. It never infers replacement from a title, identifier,
timestamp, model reply or successful task status alone.

## Publication and recovery

`WorkDeliveryService.ControlAsync` binds accepted inputs before activating a
draft and before `ValidateCurrentScopeAsync` / `PinTaskDeliveryAsync` freeze
its executable inputs. Both Artifact and Code consumers use the resolver;
repository and branch bindings remain unchanged. Workflow tickets, completed
evidence and tasks belonging to another plan are not rewritten.

`WorkOrchestrator.DispatchOrCheckAsync` applies the same operation before an
author's assignment is constructed. The existing bounded scheduler discovers
pre-upgrade pending consumers, including Glimmer Blocks #34. No new polling
worker, retry loop, retry allowance or task-specific recovery rule is added.
An active consumer must still pass its original task pins before binding.

Automatic binding requires an unstarted Ready/Backlog consumer, no discipline
approval records, and no captured aggregate candidate, acceptance, promotion
or aggregate attempt in its delivery plan. The current manager must remain
active, participate in the active/approved project and retain delivery-control
authority. Started consumers and captured deliveries stay intact for
owner-directed replanning. A manually paused plan is not resumed by recovery.

Each correction hop requires the same project, board, owning Story and
correction owner; pinned original and corrective delivery/staffing; the exact
rejected original document; resolved linked findings; and the exact replacement
in an accepted corrective candidate with a matching independent task-quality
receipt. Original obligations and constraints must be retained. A correction
can explicitly map multiple sources/repairs; all mapped repairs are consumed.
Ambiguous, cyclic, pending, stale, unreviewed or foreign mappings fail closed.
Chains and successive bindings are bounded by the existing nine-node lineage
limit. Corrective authors continue reading their own rejected input.

## Durable effects and evidence

Binding changes only the consumer's dependency IDs in canonical planning,
delivery and graph, plus its child delivery pins in every affected scope. The
task, stage, planning and assignment identities, requirements, criteria,
staffing, estimates, accepted source documents and attempt limits survive.
Item/plan concurrency revisions advance. The dispatch or activation transaction
saves these changes with one `dependency.correction-bound` activity and its
notification outbox record. Replay sees canonical inputs and makes no second
binding or notification.

The activity retains original planning/delivery and changed input pins along
with the exact source, replacement, correction, accepted execution and artifact
revision/digest. `DeclaredPlanningAsync` reverses only this captured dependency
substitution when `WorkOutcomeService.RequireReviewedItemAsync` checks the
original reviewed logical assignment. Other text changes still fail review
validation. `HistoryAsync` scopes both views to automated binding records for the same
organization, board and item. It orders up to nine changes by unique `boundRevision`.
Planning walks backward and evidence walks forward even if timestamps tie or regress.
SQLite dispatch therefore requires no server-side ordering of DateTimeOffset values.
`dependency-correction.v1` assignment evidence supplies the known
crosswalk to the worker without asking inference to reconstruct it.

`WorkArtifactRepositoryInput.RequireDocumentAuthorityAsync` recognizes a
document-only corrective release without requiring an invented Story workflow.
`IsCurrentCorrectionDocumentAsync` reuses the full explicit correction proof and
requires a terminal exact replacement. It also covers consumers that already
declare the corrected task directly. A release label alone grants no document
or repository access.

## Regression coverage

`ArtifactRepositoryInputTests.Accepted_corrections_bind_new_plans_and_recover_the_original_consumer_once`
is an `AgentHarness` theory covering publication, pending recovery, chained
corrections, sequential same-time bindings, two replaced inputs, release-only
corrections and direct references to a corrective release. A fresh scheduler
replays retained state, the assigned worker claims its first lease, the public
callback returns a real contract-shaped artifact outcome, and replay accepts
one completion. Original accepted inputs and correction plans remain unchanged.

Negative cases cover missing review, wrong revision, open findings, pending
handoffs, foreign owner/project, changed pins/obligations, ambiguity, cycles,
started consumers, approvals and captured aggregates. Separate cases verify
unchanged Code repository bindings and reject release-only documents without
accepted corrective lineage. Existing retained-document, delivery correction,
planning reconciliation, hierarchical delivery and proposal-admission tests
remain part of the affected suite. No prompt or model judgment changed;
regressions use scripted provider/agent actions.

Verification on January 2: 143 affected tests passed, zero failed or skipped,
including all seven `AgentHarness` cases in the theory above. Published sibling
packages were used with local project references disabled. The Release build
and whitespace checks passed. Final results:
`artifacts/test-results/accepted-dependencies/accepted-dependencies-final.trx`.
