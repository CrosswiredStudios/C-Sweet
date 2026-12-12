# Workflow coordination

## What to look at

Open the board's **Waiting for input** list to find a ticket and its current reason. Reply to the specific question on the ticket. General comments are useful for discussion but cannot release a wait. **Project decisions and recoveries** shows current decisions and completed recoveries visible to the viewer. Overview links eligible package restore requests to their scoped approval in Compute. Reviewing a request grants no access.

## Routing and escalation

`WorkOrchestrator.RegisterInputAsync` resolves a plain-language request against the source's accountable owner, assignee and completed contributors, then the ticket owner, board manager and reporting line. It checks current access and skips the requester. The existing work-input contract lets the requester identify the needed information or source ticket without naming a person or an agent.

`ReconcileInputsAsync` checks the current question, authorized responder and reply correlation. Once a stage's configured timeout passes, `NotifyOwnerAsync` can alert the manager, supervisor, accountable owner or an authorized human owner. It prefers someone other than the outstanding respondent. Disabled schedules fall through. The schedule wake or in-app notification and `work.owner.alerted` are saved together. The key includes stage, attempt and cause. The original response authority and retry budget stay in force. Inspect the board if no eligible recipient exists.

## Prerequisites and dispatch

`WorkOrchestrationService.PreflightCoreAsync` checks declared dependencies, approved packages and evidence for completed external prerequisites. The manager sees `item.prerequisite_evidence` when validation fails. Unspecified business requirements can still surface as questions during execution.

`WorkOrchestrator.OrderReadyWork` preserves priority, spreads equally important work across available assignees and favors tasks with more immediate dependents. Existing capacity, repository, assignment and approval checks still apply. It schedules independent work already in the plan. It does not split a task or change the approved assignee.

`ReadPrerequisitesAsync` checks current evidence again before dispatch. A lost prerequisite on an ordinary pending stage records `stage.prerequisite.missing` without spending a worker attempt. Other ready tickets remain eligible. The scheduler checks again during reconciliation and records `stage.prerequisite.restored` when it can dispatch. A conflicting input or compute continuation requires owner review. Durable events wake participants. Reconciliation recovers missed delivery and rechecks current state.

## Knowledge and learning

`ProjectWorkflowHistory.ReadAsync` reads current, decided, unsuperseded project decisions. Recoveries require a failure or blocked result, an authorized retry reason, a later successful attempt on the same stage and a completed ticket. They describe what preceded success without assuming causality. Input waits and compute waits alone are insufficient.

Human board history stays on the board. Agent dispatch can include same-team project recoveries matching the work type and stage. The reader must have project visibility and active work-item and orchestration read grants on the relevant boards. Personal boards and toolchain fixtures are excluded. Access is evaluated on each new read. Previously delivered assignments are historical snapshots.

`ProjectWorkflowHistory.Evidence` uses the existing work-input evidence channel with a separate `project-history` payload. It carries advisory context, grants no permissions and does not retrain a model. Agents decide relevance. Raw result transcripts stay out of the payload.

## Deployment and verification

Apply `20261212070000_UnboundWorkItemComments` through the normal database migration process before accepting long replies. PostgreSQL uses text for comment bodies. Downgrade refuses to truncate existing comments. Transport and provider limits still apply.

See `WorkflowCoordinationTests.cs`, `WorkInputJourneyTests.cs` and `WorkInputInferenceTests.cs` in the game workflow suite. The live cases require `CSWEET_INPUT_MODEL` and `CSWEET_INPUT_URL`. The deterministic tests exercise fresh hosts, duplicate delivery, independent leases and revoked access. `MigratorModelParityTests` checks the database model and generated SQL offline.
