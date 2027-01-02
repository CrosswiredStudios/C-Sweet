# Universal work management

For the active recovery trial, start with the [Phase 4 OmniBook handoff and continuation prompt](orchestration-phase-4-handoff.md).
The [tracker](orchestration-tracker.md) records the scenario results and remaining verification.

The [orchestration and work management refactoring plan](orchestration-refactoring-plan.md)
covers outcome tracking, failure isolation, safe recovery, scheduling, human decisions, migration
and end-to-end acceptance. See [orchestration verification](orchestration-baseline.md) for implementation
status, the isolated production-agent trials and deployment order.

See [incremental decisions and evidence](incremental-decisions.md) for the P9 recovery changes, independent review and model comparison boundaries.

The proposed [outcome-driven orchestration plan](orchestration-extensibility-plan.md) separates
approved commitments from plans, assignments, resource claims and evidence. Its
[Agent Test Harness scenarios](orchestration-extensibility-tests.md) exercise six delivery families,
personal requests and justified stops in each of seven phases.

See [increment evidence and missing work](increment-evidence.md) for research acceptance, deferred findings, and corrective planning against the approved brief.

See [workflow coordination](workflow-coordination.md) for prerequisite checks, parallel dispatch, owner alerts and shared project history.

See [document evidence and owned rework recovery](document-evidence-recovery.md) for shared exact sources, inferred dependency decisions, retained artifact revisions, authorized stagnation recovery and bounded coordination.

See [accepted corrective inputs](accepted-corrective-inputs.md) for publication-time dependency resolution, safe recovery of unstarted consumers, exact correction provenance and restart/replay regression coverage.

See the proposed [issue lifecycle and Overview improvements](issue-lifecycle-and-overview-proposal.md)
for durable issue identity, consolidated agent consultation, current actionability, concise status,
idempotency fixes and legacy business recovery. This is a proposal, not implemented behavior.

See [corrective delivery lifecycle and agent collaboration](corrective-delivery-lifecycle.md)
for the tracked architecture plan, reporting/execution separation, failure tests
and Prism Break recovery rollout.

See [review consolidation](review-consolidation.md) for criterion-preserving removal of
duplicate native reviews, nested workflow pins, durable receipts and owner authorization.
See [resumable build input](../../compute-build-input.md) for the SDK, core and trusted provider transfer path.

See [executor update recovery](executor-update-recovery.md) for version-verified recovery of
known infrastructure failures, retained QA state, and the Prism Break release/resume procedure.

See [unchanged integrated-candidate resubmission](integrated-candidate-resubmission.md)
for exact-commit recovery, the governed board action and paired developer releases.

See [QA result persistence](qa-result-persistence.md) for unlimited failure-summary
storage, completed-result activity states and ticket 23's audited legacy-history exception.

See [forecast-driven planning](../forecast-driven-planning.md) for optional external dates, completion ranges derived from elapsed delivery history, and manager-owned decision pauses.

See [ticket-defined workflows](ticket-defined-workflows.md) for the current delivery model: agents declare visible workflow tickets, dependencies, criteria and assigned steps. Source-scope labels do not impose aggregate review gates. Clean-start plans replace the former implicit delivery sequence.

See [grant-controlled compute dependency restore](compute-dependency-restore.md) for lockfile-pinned npm ingress, independent grants, provider isolation, exact-source build proof and recovery of the missing-Phaser compute setup failure.

### Active sprint prerequisites

A board manager can use `work.orchestration.replan.v1` or `POST /api/organizations/{organizationId}/work/boards/{boardId}/orchestration/sprints/{sprintId}/replan`. Create and prepare missing tasks or bugs through the normal board workflow first. Reuse existing work where possible. Supply the observed sprint, execution and ticket revisions, stopped attempt, directed consumer/source pairs and a stable idempotency key in `ReplanWorkSprintRequest`.

`WorkOrchestrationService.ReplanAsync` checks ownership, remaining attempts, active dependencies, admission under the original policy, and capacity. It saves membership, assignments, dependencies, the wait, receipt and board notifications together. Only ready work can join. Live scope edits through `SetItemSprint` are guarded by `SprintAcceptance.RequireScopeChangeAsync`. An agent needs scope authority and separate capacity authority to increase its own unchanged recorded planning total. An explicit capacity direction stays with the manager.

`WorkOrchestrationBoardState.WaitForPrerequisitesAsync` records ordinary dependency waits in `WorkTask.WaitingReason` for initial scheduling, accepted replans and automatic QA retests. The ticket stays Ready while its stage waits in Backoff. A blocked predecessor is the blocker. Its dependents still count as waiting. A failed or cancelled prerequisite requires a scope decision, so the affected ticket carries a `BlockReason`. Manually linked QA defects still require an authorized retry.

`WorkOrchestrator.RefreshPrerequisitesAsync` checks the graph after completion processing. On the next active scheduler pass it also moves legacy waits out of `BlockReason` when the pending stage owns the recorded reason. A paused sprint is checked when resumed. The original stage and attempt history survive. The last prerequisite releases the wait once and the scheduler can dispatch the next attempt in the same pulse.

See `WorkDispatchRecoveryTests.Sprint_dependency_wait_agrees_on_board_and_project_and_releases_once` and `WorkDispatchRecoveryTests.Active_replan_leases_the_new_input_then_resumes_the_original_attempt_chain_once` for reporting, restart and retry coverage.

See [runtime and sprint handoffs](runtime-handoffs.md) for scheduling, provisional estimates and recovery from a compute wait.

See [progressive sprint continuation](progressive-sprint-continuation.md) for increment-scoped staffing, provenance-bound planning, aggregate dispatch persistence, bounded continuation recovery and successor-sprint regression coverage.

See [artifact QA rework recovery](artifact-qa-rework.md) for current-cycle document
selection, claim-time read grants, regression coverage and SDK/QA rollout.

The current normative [hierarchical delivery specification](hierarchical-delivery.md) covers `WorkDeliveryPlan`, `WorkDeliveryService`, `TaskIntegrationWorkActionExecutor`, V2 assignments, exact candidates, findings and receipt recovery. It includes clean-install/package-consumer checks. Historical sections below describe preserved earlier revisions where they differ.

See [branch recovery and clean installation](branch-recovery-and-clean-install.md) for managed-ref ownership, native receipts, scope amendments, provider blocks and verified new-database journeys.

See [verified results and package handoff](hierarchical-delivery-validation.md) for final test counts, package versions, reproducible checks and operational boundaries.

See [technical review and QA recovery](review-qa-recovery.md) for strict review schemas, retained page evidence, canonical QA results, owner-approved blocked-task scope amendment and the verified InternalGit rework journey.

See [automatic integration conflict recovery](integration-conflict-recovery.md) for author merge workspaces, pinned-policy recovery, fresh approval and live ticket 17 evidence.

See [repository inputs for artifact reports](artifact-repository-inputs.md) for pinned Story snapshots, current-attempt authorization and the QA report handoff.

See [unattended QA tool and evidence recovery](qa-tool-approval-recovery.md) for fixed-destination writers, durable observed results and the verified-audit recovery input.

See [artifact QA criterion correction](artifact-criterion-correction.md) for exact criterion identity, bounded JSON correction, current authorization checks and ticket 20's retained review evidence.

See [review validation recovery, October 17](review-validation-recovery-2026-10-17.md) for expanded review budgets, field-specific correction feedback, package verification and ticket 15's authorized recovery.

See [Projects workspace](projects-workspace.md) for the consolidated portfolio,
board directories, project sections, and sprint planning UI.

See [commitment collaboration recovery](collaboration-recovery.md) for generic
blocked-ticket requeue, specialist-update recovery and visible agent discussion.

## Code map

Work-item descriptions have no fixed character ceiling. `McpToolCatalog` accepts complete
descriptions for item creation, planning revision, and personal-task creation/editing;
these tools and board/personal-task reads advertise the configured gateway transport limits
(16 MiB by default). `CreateBoardWorkItemRequest` and `PersonalTodoService`
retain the same description behavior for human callers. `ConfigureWorkTask` stores
`WorkTask.Description` as PostgreSQL `text`; migration `UnlimitWorkItemDescriptions` widens
the former 8,192-character column without rewriting descriptions. Deploy the migration
with API and AgentHost before retrying planning blocked by the old limit. Model token
budgets remain separate: characters, UTF-8 bytes, and tokenizer tokens are different units.
`WorkItemDescriptionTests`, `WorkBoardServiceTests`, and `PersonalTodoServiceTests`
cover large descriptions through schemas, HTTP contracts, board/personal operations,
and migration SQL. The bounded personal MVP-plan envelope and comment limits are separate.

- `src/CSweet.Domain/Core/WorkTask.cs` - canonical work-item entity. Named `WorkTask`
  to avoid conflict with `System.Threading.Tasks.Task`; docs use "work item" for the
  product concept. Carries `BoardId`, `BoardColumnId`, `SprintId`, `ParentWorkTaskId`,
  `BoardRank`, `TypeKey`, `PlanningRevision`, `AssignmentRevision`, `Revision`,
  `StructuredMentionsJson`, planning/delivery/estimate JSON, approvals, and
  `Dependencies`/`Dependents` (`WorkItemDependency`).
- `src/CSweet.Domain/WorkManagement/WorkBoard.cs` - `WorkBoard`, `WorkBoardColumn`,
  `WorkBoardUserPreference`, `WorkSprint`, `WorkItemDependency`, `WorkQualityRun`,
  `WorkSprintSnapshot`, `WorkSprintMetricPoint`, `WorkSprintMutationReceipt`,
  `WorkItemMutationReceipt`, `WorkItemComment`, `WorkItemActivity`, `WorkItemApproval`.
- `src/CSweet.Domain/WorkManagement/WorkOrchestration.cs` - policy-pinned sprint
  execution: `WorkOrchestrationPolicy`, revisions, stages, transitions, sprint/item/stage
  executions, attempts, and orchestration events. Normative lifecycle is
  `Documentation/Architecture/CSWEET_BOARD_ORCHESTRATION_SPEC.md`.
- `src/CSweet.Application/WorkManagement/` - `IWorkBoardService`,
  `IWorkBoardGrantService`, `IWorkBoardBehavior`, `IWorkItemCollaborationService`
  (comments, activity, transfer), `IWorkSprintService`, `IWorkOrchestrationService`,
  `IPersonalTodoService`/`IWorkItemMutationEngine` (personal boards).
- `src/CSweet.Infrastructure/WorkManagement/` - `WorkBoardService`,
  `WorkBoardProvisioning` (default board, legacy-grant backfill, task placement),
  `WorkBoardGrantService`, `WorkBoardBehaviors` (`StandardBoardBehavior`,
  `HumanPersonalBoardBehavior`, `AgentPersonalBoardBehavior`),
  `WorkItemCollaborationService`, `WorkItemMentionCodec`, `WorkSprintService`,
  `WorkSprintReportBuilder`, `WorkSprintSnapshotFactory`, `WorkSprintMetricsRecorder`,
  `WorkOrchestrationService`, `WorkOrchestrator`, `WorkItemMutationEngine`
  (in `PersonalTodoService.cs`), `PersonalWorkPlanning`, `PersonalTodoActivityReader`.
- `src/CSweet.Infrastructure/Persistence/WorkManagementConfigurations.cs` - EF mappings
  and invariants: unique board key per organization, one default board per
  organization, one active sprint per board, unique sprint sequence, revision
  concurrency tokens, idempotency-key uniqueness, no-self-dependency check.
- `src/CSweet.Api/WorkManagement/WorkBoardEndpoints.cs` - `MapWorkBoardEndpoints`:
  board directory/detail CRUD, favorites, columns, items, moves, collaboration,
  transfer, sprints, capacity, carryover, sprint reports, grants, orchestration,
  delivery-pipeline assignment, and the `personal-todos` group.
- `src/CSweet.AgentHost/Broker/WorkManagementCapabilityHandler.cs` - agent `work.*`
  broker entrypoint. `PersonalTodoCapabilityHandler` covers personal-todo actions.
- `src/CSweet.Contracts/WorkManagement/WorkBoardContracts.cs` - human-facing DTOs and
  action constants: `WorkBoardActions`, `WorkItemActions`, `WorkSprintActions`,
  `WorkAutomationActions` (contract/UI surface only), `PersonalTodoActions`.
- `src/CSweet.UI/Pages/WorkBoards.razor` - board directory, detail workspace,
  sprints, orchestration, delivery pipeline, grants, comments/activity, transfer,
  and automation dialogs. Detail components live in
  `src/CSweet.UI/Components/WorkBoards/`; personal boards use
  `src/CSweet.UI/Components/Employees/EmployeePersonalBoard.razor`.
- Wire contracts shared with agents live in the sibling
  `CSweet.WorkManagement.Contracts` package (`work.*` capability names and DTOs).

## Product decision

`RoleTaxonomy.SatisfiesRole` checks the core role family when the catalog, linked
hiring recommendation, team assignment, or execution gate evaluates an agent.
`game-engineer` and `software-developer` share a core role, as do
`game-quality-assurance` and `software-qa`. A game-specific job label and its
preferred specialization keys rank candidates without excluding a user's
same-core hire. `RoleTaxonomy.IsEligible` still requires the installation's
execution capabilities and any explicitly required specializations on the work
item. Producer proposals use `RoleTaxonomy.CoreRoleKey` for the hiring category
while retaining the game-specific accountable role on tickets.

C-Sweet has one canonical application-wide work item. Every work item belongs to
exactly one operational board and has one workflow state. Cross-board searches,
portfolio dashboards, reports, and saved views may display items from several
boards, but they do not create additional board membership or state.

Every organization receives a default `To Do -> Done` board so that existing and
new application tasks always have a home. Moving an item to another board is an
explicit, grant-secured transfer rather than a generic field update.

## Board directory and management

The organization Work area provides a board directory that:

- lists only boards covered by the current subject's explicit read grants;
- supports search, workstream filtering, favorites, recent boards, and archived
  board management;
- identifies the default board and shows active item counts, active sprint
  context when available, and the number of subjects with access;
- allows personal favorites under read access and separately granted create,
  configure, archive, and restore actions;
- exposes the people, agents, and automation identities with board access from
  board configuration;
- provides links to board, list, backlog, sprint, activity, automation, and
  access-management views.

Archive is the normal destructive operation. It preserves work items, activity,
grants, reports, and security evidence.

## Delivery phases

### Phase 1 - secure board foundation

- Persist boards, columns, board preferences, and generic scoped action grants.
- Provision one default board and backfill existing tasks into it.
- Backfill explicit board grants from legacy organization permission levels once;
  subsequent authorization uses grants rather than the legacy level.
- Deliver the board directory API and shared web/MAUI UI.

### Phase 2 - canonical work items and workflows

- Generalize `WorkTask` to the canonical `WorkItem` concept while preserving IDs, task runs, artifacts,
  strategic objectives, and compatibility routes. The code entity remains `WorkTask`
  (`src/CSweet.Domain/Core/WorkTask.cs`, named to avoid conflict with `System.Threading.Tasks.Task`).
- Add configurable work types, workflows, transitions, WIP limits, ranking,
  hierarchy, relations, comments, transfers, realtime events, and MCP tools.

Implemented foundation: the canonical record now supports typed work items,
single-board column placement, parent hierarchy, stable ranking, revision-checked
movement, configurable column categories, warning/hard WIP policies, and distinct
move/complete/cancel/reopen grants. Structured mentions are implemented through
`WorkItemMentionCodec` (title/description spans persisted in
`WorkTask.StructuredMentionsJson`); item dependencies are persisted as
`WorkItemDependency` rows with a no-self-dependency invariant. Agent MCP tools now support scoped board
discovery, board reads, board and typed-item creation, movement, completion,
cancellation, reopening, comments, and cross-board transfer. Comments and
workflow changes produce durable item activity. Human and agent mutations publish
grant-filtered realtime board events through the application outbox, and open
board/detail views refresh from those events. A transfer requires authority on
both boards, preserves the item's single canonical state, clears sprint
membership, reissues the `{BoardKey}-{Sequence}` identifier on the target board,
checks the target WIP policy, and rejects hierarchical items unless they are
detached or moved with their hierarchy. Agent writes
require durable idempotency keys and the platform enforces both the installation
capability grant and the scoped board/action grant. Hierarchy-aware batch transfer
remains unimplemented. Comment editing and deletion
now ship as their own feature: see [work item comments](../work-item-comments.md),
which also extends comments to personal boards.

The companion `CSweet.Agent.SDK` 1.1 surface now registers the supported
`work.*` capabilities for manifest validation and exposes a typed
`context.Platform.Work` client for board discovery, canonical item lifecycle,
comments, estimates, transfers, sprints, reports, and automations. The SDK and
broker both reference the dependency-light `CSweet.WorkManagement.Contracts`
package for capability names and transport DTOs, avoiding duplicate .NET wire
models. Agents no longer need to construct raw MCP payloads for these workflows.

### Phase 3 - sprints and automation

- Add board-scoped sprints, goals, estimates, capacity, scope snapshots,
  carryover, Agile reports, and grant-secured event-condition-action automation.

Implemented sprint foundation: boards can hold planned, active, completed, and
cancelled sprints with goals and optional schedules. A database invariant permits
only one active sprint per board. A canonical work item has at most one current
sprint and uses no sprint as the backlog state; cross-board transfer clears that
membership. Humans and agents can list, create, start, complete, cancel, and
manage sprint scope through separate board-scoped grants. Sprint and scope
mutations are revision checked, idempotent, audited, and realtime published.
Story-point estimates, sprint capacity targets, immutable completion snapshots,
bulk carryover of incomplete work, and snapshot-based velocity/capacity reports
are now implemented for both human APIs and agent MCP tools under separate
grants. Durable scope/status metric points now drive per-sprint burndown history
and a conservative active-sprint forecast based on completed-sprint velocity;
both are available through the human and agent report surfaces.

For the scheduler's per-item save boundaries, fault diagnostics and manager-approved repair of a retained queue, see [P2 isolation](orchestration-baseline.md#p2--isolating-sprint-transitions).

`WorkOrchestrationService.StartAsync`/`ControlAsync` and sprint completion in
`WorkOrchestrator.PulseAsync` enqueue a grant-filtered `WorkBoardChanged` refresh
hint through `WorkOrchestrationBoardState.QueueSprintChangedAsync` in the same
save as the lifecycle change. Sprint-only changes notify readers even when no
ticket changes. `WorkBoards.OnRealtimeEvent` accepts board changes and
`SprintChangedV1` hints scoped to its organization and board, and reloads current
board, sprint and execution data; connection recovery also reloads current state.
`WorkBoardWorkspace.OnParametersSetAsync` follows the active (or paused) sprint
unless a dropdown/history choice or `sprint` deep link explicitly selects one.
The Active sprint tab clears that explicit choice and resumes following. Coverage
lives in `WorkSprintRealtimeTests`, `SprintCompletionWakeTests`,
`WorkBoardPageTests` and `WorkBoardWorkspaceTests`.

Implemented automation status: the `AddBoardWorkOrchestration` migration dropped
the `WorkAutomationRules` and `WorkAutomationExecutions` tables in favor of
policy-pinned board orchestration (see `Documentation/Architecture/CSWEET_BOARD_ORCHESTRATION_SPEC.md`).
The automation contract/UI surface still exists (`WorkAutomationActions`,
`WorkAutomationRuleResponse`, `WorkAutomationDirectoryResponse`,
`CreateWorkAutomationRuleRequest`, `UpdateWorkAutomationRuleRequest` in
`src/CSweet.Contracts/WorkManagement/WorkBoardContracts.cs`, plus the automations
dialog in `src/CSweet.UI/Pages/WorkBoards.razor`), but there is currently no
API or infrastructure backend behind it. Do not document event rules as available
until a backend is reintroduced. Rich field conditions, notifications,
assignments, scheduled triggers, approvals, and bounded multi-step rule chains
remain later automation extensions.

## Personal boards

`PersonalBoardPresentation` labels the personal workflow Backlog, Ready, Doing,
Awaiting approval, Blocked, and Done. `EmployeePersonalBoard` keeps these columns
in one horizontally scrolling row at every screen size. Cancelled work is hidden
by default and available by selecting the Cancelled status filter or an archived
view. Deferred commitments show their waiting reason and next review on the card;
waiting remains separate from the `WaitingForApproval` handoff state.

Personal boards (`WorkBoardKind.Personal`) are per-owner boards managed by
`IPersonalTodoService`/`IWorkItemMutationEngine` (`WorkItemMutationEngine` in
`src/CSweet.Infrastructure/WorkManagement/PersonalTodoService.cs`) and exposed
through the `personal-todos` route group in `WorkBoardEndpoints`. Board behavior
is selected by `IWorkBoardBehavior`: `StandardBoardBehavior` for team boards,
`HumanPersonalBoardBehavior` (owner can create and transition directly, no claim
lease), and `AgentPersonalBoardBehavior` (owner can create, transitions require
the claim lease). Personal boards authorize with the `personal-todo` action
family, not `work.item.*`, except for human-owner comment actions and transfer.
Managers keep read/reorder/requeue visibility over their reporting chain but
receive no comment authority; agent-owned personal boards receive no comment
grants. Reconciliation (`ReconcileAsync`, plus `PersonalTodoReconciliationWorker`)
ensures boards for active owners, revokes grants for inactive owners, expires
claims, retries eligible work, and enforces soft/hard open-item limits.

`WorkItemMutationEngine.ClaimAsync` atomically clears `NextReviewAt`,
`WaitingReason` and `WaitingOnOrganizationUserId` when Ready work is claimed.
`ReconcileAsync` processes due reviews only when both claim fields are empty;
an active execution lease cannot be taken by timed wait recovery.
`CSweetDbContext.CaptureCoordinationWakesAsync` rechecks tracked work state after
querying persisted waits. EF identity resolution can return work already moved
to Ready or claimed in the current transaction, so the save hook must not
restore its review deadline. Regression coverage lives in
`PersonalTodoClaimRecoveryTests.cs` and `PersonalTodoPostgresTests`.

The Video Game Producer's `ReconcileSprintReadinessAsync` calls
`FinalizeSprintDeliveriesAsync` before preflight for the formal creative-handoff
flow. Selected executable leaves receive delivery specifications using their
current planning and assignments plus an unambiguous approved team repository.
The `WorkManagementCapabilityHandler` finalization checks and sprint preflight
remain authoritative. A Ready planning ticket alone cannot start execution.

The Software Developer's `SoftwareDeveloperHarness.RunImplementationAsync`
reports `ModelToolProtocolException` (`model.tool_protocol`) when the final
assistant response contains tool-call syntax only in reasoning. It checkpoints
source before stopping, leaves execution of structured tool calls to the harness,
and classifies the failure as operational through `DevelopmentFailurePolicy`.
Correct the selected model provider's tool-call/reasoning format before retrying
the blocked ticket; repeating planning or hiring cannot resolve that failure.

`WorkItemMutationEngine.WakeCoordinationWaitsAsync` in
`WorkItemMutationEngine.CoordinationWake.cs` wakes an unclaimed waiting commitment
on terminal coordination, saving availability in the same notification outbox
transaction. `BindCoordinationWaitAsync` repairs a pre-board planning context or
completed intake-session reference only when the initiating employee, installation,
project, team, and initiator turn's artifact key match its `SourceFingerprint`.
Ambiguous boards and explicit board-session references are preserved. Completion
before `DeferAsync` is recoverable for that exact cycle; old unrelated completion
cannot release a newer wait. `RecoverCoordinationWaitsAsync` provides bounded
reconnect discovery, and `DeferAsync` checks the newly deferred owner's cycle
before saving. A wake releases no execution authority: the agent still claims
the commitment and re-reads current proposals and permissions. Duplicate delivery
does not create another availability notification. A durable `WorkItemMutationReceipt`
for the session completion prevents it from waking a later wait for another role
in the same planning cycle; that other role's completion can still wake the owner.

## Producer staffing and recovery

[Small tasks and comment revisions](small-tasks-and-comment-revisions.md) documents
Technical Director implementation briefs, developer assumption checks, comment corrections,
guarded resumption and the boundary between correction and replacement planning.

Producer `SprintPlanning.cs` and `SpecialistAgent.HandleAttentionReviewAsync` select
the existing planned sprint or the next sequence after historical sprints. In
Producer 2.20.3, `SprintEstimationCorrelation` gives successor preparation a recovery
generation, and `SprintCreationKey` binds creation to the sequence. The former
creation key was shared across all sprints for one planning digest. A prematurely
queued successor could complete using the first sprint's result, leaving no new
preparation after completion. Prism Break exhibited this with a completed Sprint 1,
an already-completed Sprint 2 estimation commitment and unscheduled backlog;
the completion event itself was published and processed successfully.

`ReconcileEstimatesAndQaReadinessAsync` waits for active work, binds role estimate
and QA coordination fingerprints to the sequence, and rechecks current sprint state
before committing scope. Capacity-ready planned sprints go to preflight without
queuing successor estimation. Terminal work stays outside candidate discovery.
`SprintProgressionTests` covers the active-work guard, creation-key replay,
legacy completed-commitment recovery and terminal candidate exclusion. Upgrade
the existing Producer installation to 2.20.3; normal event/attention discovery
then queues recovery through estimates, QA readiness and authoritative preflight.
Source tests and packing do not establish live activation.

`WorkOrchestrationService.PreflightCoreAsync` requires an assignment for every
reachable agent, human or member stage, including stages reached after a Queue.
ManagerApproval and trusted platform stages retain their policy-owned principals.
`WorkAssignmentIndependence` rejects assigning code authors to technical review,
QA or merge decision in both preflight and broker assignment validation, matching
installation or employee identity.

Producer `WorkflowStaffing.cs` derives delivery-stage requirements from the
configured workflow, selects eligible team installations and preserves started
assignments. `ReconcileSprintReadinessAsync` staffs the workflow before preflight.
Attention reviews discover changed board/roster state and create durable personal
recovery commitments for both project kickoff paths. Those commitments re-read
current state, repair missing assignments, request uncovered staffing through
existing approval paths, and use bounded retry or decision escalation for other
blockers. Unknown stage-role mappings fail closed for manager review.

`WorkManagementCapabilityHandler.FinalizeItemDeliveryAsync` also accepts an
authorized board manager's assignment-only repair of Active or Paused execution.
`ValidateActiveAssignmentRepair` preserves delivery scope, repository, accountable
owner and all started assignments. `ReconcileAssignmentRepair` updates the future
snapshot and an existing unstarted stage, clears only `staffing.assignment_missing`,
and retains attempts and publication evidence. The execution revision arbitrates
concurrent dispatch and assignment edits; the ticket's source assignment revision
stays stable so staffing repair does not invalidate an already published commit.
The audit event contains previous/current snapshots and the manager installation.

`WorkOrchestrationBoardState.SaveBoardChangesAsync` atomically persists a
`WorkItemChangedV1` recovery hint when a project stage becomes Blocked or Failed.
The hint grants no execution authority. Inbox leases still choose exactly one
assigned installation; duplicate hints and finalization receipts are idempotent.

Regression coverage: `WorkManagementCapabilityHandlerAssignmentRecoveryTests`,
`WorkDispatchRecoveryTests`, and Producer `WorkflowStaffingTests`.

## Security invariants

- Humans, contractors, agents, and automation identities use the same explicit
  scoped action-grant model.
- Every read and mutation resolves an action and resource scope before data is
  returned or changed.
- Grant management is itself grant secured. Delegation may only issue a
  delegable subset of the issuer's authority.
- Agent board-access profiles never imply package capabilities, and package
  capabilities never imply board access; both gates must pass.
- Mutations require idempotency and optimistic concurrency as their resources
  acquire revisions.
- Allowed and denied operations retain the authorizing grant revision in the
  security audit trail.

## Active work and card assignees

For agent stages, entering a workflow stage is eligibility, not worker pickup.
`WorkOrchestrationBoardState.SynchronizeAgentCard` keeps a queue successor in
its queue column (for example, Ready) while dependencies, capacity, an inbox
claim, or retry backoff are pending. Later review stages retain their review
columns. `WorkOrchestrator.DispatchAsync` reserves capacity using Dispatching;
hard column limits include these reservations even while cards remain in Ready.

`AgentWorkInbox.ClaimCoreAsync` calls
`WorkOrchestrationBoardState.RecordClaimAsync` inside the lease transaction.
The claim marks the attempt/stage/item running, moves the card to its execution
column, and persists a grant-filtered board realtime outbox record before
returning work. Scheduler reconciliation repairs older premature placements
and recovers lease-state changes idempotently.

`WorkBoardService.ResolveCardOwnersAsync` resolves card owners from the current
stage of an active or paused sprint, including human work and manager approval.
It uses organization-scoped employee records for display names and falls back
to the ticket's direct assignment when no current execution exists. The
accountable owner is separate from the person or agent assigned to execute the
current stage.

## Leadership in Employees

`LeadershipTeamPresentation.Build` derives the automatic Leadership grouping from active employees with the CEO role and their active direct reports. `Employees.PresentedTeams` supplies it to Teams, Graph, Directory, and employee membership chips. Reporting changes are reflected when employee data reloads; existing businesses need no migration. Leadership supports search and filtering but has no manual membership, archive, board, or grant operations. Delivery team memberships remain independent, including the agent lifetime assignment restriction enforced by `TeamService`.

## Imported projects before staffing

`ProjectRepositoryAssociation` binds imported source identity independently of `ProjectDeliveryBinding`. Proposed imports render as Setup pending with nullable manager/team responses. `ImportedProjectAdoption.RequireAsync` and `WorkstreamManagedActionExecutor.CreateAsync` adopt the reviewed ExistingProjectId/ExpectedProjectRevision through ordinary approval, staffing, membership, repository and execution gates. `ProjectSetupService.ReserveManagerAsync` retains one imported project per PM/Producer. See [business-first creation and imports](../personal-assistant-repository-onboarding.md).

## Linked commitments on team boards

A personal commitment whose `PersonalTodoWorkContext.BoardId` names a team board is shown on that board as
"Leadership work". Nothing is copied: the card stays on its owner's personal board and keeps its own
workflow, claim and recovery.

- `WorkBoardService.LinkedCommitmentsAsync` builds `WorkBoardDetailResponse.LinkedCommitments`
  (`WorkBoardLinkedCommitmentResponse`) inside `ToDetailAsync`. It reads non-archived, non-cancelled cards on
  personal boards whose stored context parses to this board id, newest first, at most 50, and resolves the owner
  name and the coordination session's conversation.
- `WorkTask.PersonalWorkContextJson` is a `jsonb` column. It cannot be searched as text in a query: a
  `Contains` filter passes on the in-memory test provider and fails on PostgreSQL, which made every board read
  return 500 on 2026-11-10. The service reads a bounded newest-first set (`LinkedCommitmentScanLimit`, 500) of
  personal cards that carry a context and matches the board id after parsing.
- Only an active human with `OrganizationPermissionLevel.Manager` or higher receives them. Personal boards are
  private to the reporting chain, so team members and agents get an empty list.
- `WorkBoardWorkspace` shows the Leadership work tab when the board response includes linked commitments.
  `LeadershipWorkBoard` uses the same `WorkBoardKanbanColumn` and `WorkBoardKanbanCard` components as the sprint
  and All work views. Commitments appear under To do, In progress, Waiting, Blocked, or Done. The card opens the
  full title and any wait or block reason, and the conversation link keeps the owner's perspective.
- A card that owns a collaboration carries `CoordinationRevision`, `CanRetry` (session Blocked or Failed) and
  `CanStop` (session Active or Summarizing). The card shows **Retry** and **Stop** and posts to the existing
  `…/communications/hub/chats/{conversation}/coordination-sessions/{session}/retry` and `/stop` endpoints, which
  enforce the human-manager rule themselves. No new endpoint or authority. After a retry the session is active
  again and `RecoverBlockedCoordinationCommitmentsAsync` returns the blocked card to Ready; after a stop the
  card's owner reports the cancellation on its next review. `LeadershipWorkBoard` then asks the workspace to refresh.
  `LinkedCommitmentOffersRetryAndStopFromItsCollaborationState` covers the flags.
- `WorkBoardServiceTests.BoardReadShowsPersonalCommitmentsBoundToItForHumanManagers` covers binding, the
  other-board, archived, cancelled and non-personal exclusions, and that a commitment never appears as a ticket.

This is how leadership work reaches a game board before its project exists. The pre-project board uses
`general-work.v1`, the game board profile only exists with the Workstream, and
`WorkManagementCapabilityHandler.AdoptPreProjectBoardAsync` refuses a board that already holds items, so typed
items are not created on it. The Video Game Director binds its proposal collaboration card
(`QueueProposalCollaborationCardAsync`) and its pre-project agenda cards (`TodoContext`) to the board.
