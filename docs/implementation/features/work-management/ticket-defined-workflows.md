# Ticket-defined project workflows

`WorkItemPlanningSpecification.Workflow` owns the execution declaration for a `WorkItemTypeKeys.WorkflowTicketV1` ticket. Requirements, acceptance criteria and `DependencyItemIds` use ordinary canonical work-item planning. A review exists on the board before execution starts.

`WorkDeliveryService.ConfigureAsync` requires `TicketWorkflows` matching those canonical declarations. It snapshots planning revisions, evidence inputs, assignments and source bindings. It does not infer review stages from Story, Epic or Release labels, require those containers, or insert QA, technical or manager acceptance. A flat ticket graph is valid. Source-scope labels are explicit input and branch bindings.

`WorkDeliveryTicketStep.Key` identifies an agent-chosen step. `Handler` selects execution mechanics: `review`, `source-review`, `quality`, `build-readiness`, `compute-test`, `acceptance`, or mechanical `completion`. The declared order is authoritative. Agents can split assessments into smaller tickets with separate criteria and dependencies. Choosing a quality operation retains that operation's evidence and independence checks; it does not require other tickets to use it.

`OrderedTicketExecutions` follows declared predecessors. `TicketPredecessorsCompleteAsync` reads tracked canonical state, allowing successors to advance in the same atomic reconciliation as predecessor completion. Rejected work holds its dependents while other ready tickets continue. Completion, promotion and container updates follow the explicit declaration. Default-branch promotion honors declared final-release dependencies without inferring gates from item titles.

`SynchronizeTicketAsync` updates the canonical ticket's status, assignee, waiting reason and blocker, with its board notification outbox record in the same transaction. `CurrentActivityService.ReadDeliveriesAsync` links active execution to the ticket. Events are wake hints; authorized current-state reads, revision checks and idempotency receipts determine progress after duplicate notifications or restarts.

SDK `TicketWorkflowPlanning.ConfigureAsync` creates real board tickets before configuring execution. `HierarchicalProjectDelivery` is one agent planning recipe: it declares mechanical source/evidence preparation and the selected increment acceptance steps. `WorkDeliveryBranchBinding.TargetBaseBranch` explicitly requests initial integration-target creation. The platform does not infer a special branch name.

Activated graphs are immutable; follow-up work uses a new graph. No adoption path retrofits legacy running reviews. Broader existing task-amendment and recovery APIs are retained rather than removed in this refactor. The discarded game's processes are not a compatibility target or a prerequisite for fresh-business validation.

## Sprint acceptance

`SprintAcceptance.ReadAsync` follows each activated ticket's declared predecessors within its board and current plan revision. A ticket follows a sprint when all paths lead to executable tasks in that one sprint. Reviews with mixed or unscheduled inputs remain separate. `WorkBoardService.ResolveCardOwnersAsync` projects the link on board reads. The delivery service retains execution ownership. Task estimates, velocity, assignments and leases stay unchanged.

`ProjectPortfolioReader.PopulateAsync` uses `SprintAcceptance.ReadBoardsAsync` for the same links across readable boards. The Projects card and `WorkBoardWorkspace` count both executable tasks and linked workflow tickets toward ticket completion, excluding cancelled cards. Search and filters leave that denominator unchanged. `WorkDependencyStatus.Hold` distinguishes a ready or backlog ticket waiting on an unfinished prerequisite from a ticket with its own blocker. Only executable tasks contribute to estimates, remaining points and velocity. A sprint can have zero points left while reviews remain open.

`WorkOrchestrator.ReconcileExecutionAsync` saves terminal tasks and records `sprint.awaiting-acceptance` once while linked reviews remain open. The execution normally stays active. `WorkSprintService.ListAsync` displays **Awaiting Acceptance**. The orchestrator writes the completion snapshot and completion wake after the linked reviews finish. For an older sprint already closed while reviews were pending, the read path preserves the snapshot and withholds it from completion reports until the reviews finish. Successor preflight checks the same dependency.

When a blocked review on a paused plan has an assigned correction with an active follow-up, the orchestrator moves the sprint and execution to `AwaitingAcceptance`. It records `sprint.correction.assigned` and queues a sprint wake in the same save. Subsequent sprints must wait. `WorkDeliveryService.BindRepairTicketAsync` retains the rejected execution and binds the successor review to the original ticket. Its `WaitingForRepairs` state keeps the ticket blocked through estimation and staffing.

`SprintAcceptance.RequireScopeChangeAsync` allows assigned Ready repairs to join the original sprint. `SprintAcceptance.Match` requires the complete repair set at preflight. `WorkOrchestrationService.StartAsync` appends just those items to the same execution under its pinned policy. `AttachRepairsAsync` adds dependencies, returns the review to Ready, and writes one handoff comment per review together with the admission event. The comment is informational. In `WaitingForDependencies`, `TicketPredecessorsCompleteAsync` checks current task and workflow outcomes before preparing a fresh candidate. Restart and duplicate wakes use the same durable checks. Sprint completion still requires acceptance and resolution of the original correction.

`ComputeBroker.SubmitWorkloadAsync` retains an offline Linux package restore when the agent has declared outbound access and has execute authority but lacks its first scoped outbound grant. The blocked operation has no dispatch attempts. The owner can review the lockfile on **Compute** and select **Allow this package restore**. The grant binds the environment, package manifest and command. The agent resubmits its original saved request and the broker checks authorization again. A conflicting grant, an attempted operation or an uncertain result cannot use this automatic retry.

## Verification

- `TicketWorkflowTests`: flat readiness, custom ordering, rejection isolation, changed criteria, duplicate/restart behavior, and the real SDK → board service → delivery service path.
- `FreshTeamSprintJourneyTests.Orchestrated_completion_exposes_the_final_ticket_in_the_producers_sprint_report_after_restart` checks the wait, snapshot and completion wake across restart. `AgentDeliveryJourneyTests.Victor_retries_a_pinned_restore_with_the_owners_grant_on_an_indefinite_workspace` covers denial, the dashboard request, owner approval, redelivery and dispatch.
- `HierarchicalDeliveryServiceTests`: an explicitly authored example plan, exact candidates, quality operations, cross-board/repository authorization, retained source receipts, and cancellation.
- Producer `ProgressiveSprintHandoffTests.Accepted_increment_recovers_planning_and_starts_successor_once_across_restart_and_duplicate_wakes`: acceptance discovery, planning continuation, successor refinement and Sprint 2 activation through agent callbacks.
- SDK `IncrementDeliveryPlanningTests` and `SingleQaStaffingTests`: explicit source initialization, ticket creation, staffing and draft retries.

Fresh businesses use Producer 4.0.0, Technical Director 5.0.1 and QA 5.0.1, with SDK 5.0.2 and Work Management Contracts 5.0.1. Developer task execution is unchanged.
