# Increment evidence and missing work

## Planning

The Technical Director's `ExpandApproachingEpicsAsync` asks the planner to identify
criteria that need execution and which stories deliver a runnable result. `BindSlices`
uses indexes into the approved Epic. It keeps a complete combined criterion on its
runnable owner and leaves the separate decision check on the research story. Every
approved check must still have an owner. `ValidateEvidenceOwners` checks the resulting
implementation or verification task before the planner saves an index. Saved plans
from before this classification remain readable.

## Rejected research

The Producer's `ReconcileCorrectivePlanningAsync` reads the retained correction from
the current project before choosing its next action. A linked repair stays with its
existing plan. For a source-less rejection, `RefineUnboundCorrectionAsync` checks the
actual failed criterion in the current review and the existing dependent stories.

The assigned manager can request `defer-evidence` through
`ControlWorkDeliveryPlanRequest` with the expected plan revision and an idempotency key.
`WorkDeliveryService.DeferEvidenceAsync` checks the current manager and board authority,
a single completed document-only increment, a single unmet criterion in a current
independent agent review, and a unique direct successor from the same proposal and
approved package that already owns the identical requirement. Human decisions, final
product acceptance, active attempts and repository promotions cannot be moved this way.

The transaction records `delivery.evidence.deferred` on the successor. It preserves the
rejected candidate, the source tasks and their planning. Only the release workflow
ticket is revised. Its new scope needs fresh independent reviews. A completed planning
correction records ownership of the next step. The finding stays deferred for audit.
`WorkstreamDeliveryCompletionValidator.ValidateAsync` requires evidence from a completed
plan for the current successor revision and an approved review of the same check on
that plan's exact candidate. Canceling the successor cannot discharge the obligation.

An operator upgrading a previously blocked instance can use the AgentHost command
`--reconcile-deferred-evidence <organization> <project> <plan> <revision> <correction> <successor> --preview`
with a read-only connection. It starts no server. Without `--preview` the same
preconditions run in a serializable transaction. A replay of an applied transfer
has no effect. Record any such intervention separately from subsequent agent decisions.

## Missing implementation

When the rejected scope has no matching successor, the manager can request a
`ScopedWorkRefinement` using the accepted brief and planning package. The proposal
must preserve earlier work and pass scope and duplicate review. The Producer checks
the candidate, correction, open findings and planning authority again before issuing
ordinary work creation requests. Publication keys are stable across restarts and
the published executable work proceeds to estimation and staffing. The review
finding stays open. The proposal gives no permission to install software, spend
money, skip a review or release the product.
