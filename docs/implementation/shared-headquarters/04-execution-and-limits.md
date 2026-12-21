# 4. Execution pools, admission and free allowances

[Plan index](README.md) · [Existing runtime behavior](../features/agent-runtime-manager/README.md) · [Pilot limits](../features/shared-headquarters-and-business-portability.md#bound-the-cost-of-a-free-business)

## What gets shared

A single `AgentDefinition` can supply approved code for many businesses. Each hire retains a distinct
`OrganizationUser`, `AgentInstallation`, grant, schedule and configuration. Idle employees have no
guaranteed slot. Keep `OnDemand`, `Scheduled` and `AlwaysOn` as independent activation choices outside
the free tier. Make pool placement the common runtime path. No permanent shared Evelyn process,
secondary work queue or public agent protocol is needed for the first increment.

| Example | Configuration | Result |
|---|---|---|
| Public tier | Approved Free pool, four-run Chief limit, otherwise limited by Office capacity | Five eligible Chiefs compete for four slots. Another approved definition may use spare capacity. |
| Exclusive business | Pool restricted to A, two certified slots | A can run two eligible workers. B cannot claim unused capacity. |
| One-slot shared pool | A and B allowed, maximum one | Alternate runnable work fairly. A manager must be able to wait without keeping the slot. |
| Single-user installation | Existing default pool, no explicit business assignment | Existing enrollment and activation behavior continues. |

These numbers are test fixtures. Measure host capacity before choosing commercial limits.

## Proposed records and indexes

| Record | Fields and constraints | Purpose |
|---|---|---|
| `ExecutionPool` extension | Reuse `MaximumActiveWorkloads`, office membership, required labels and allowed businesses. Add `Revision`, `AdmitNewWork`, nullable `MaxActivePerBusiness` and `MaxQueuedPerBusiness`. | Admission and draining. Existing empty business list means unrestricted at this layer, so free mode also requires the pinned business route. |
| `RuntimePoolChange`, new | `Id, OrganizationId, RequestedBy, FromPoolId?, ToPoolId?, ExpectedRoutingRevision, State, RequestedAt, CompletedAt?, FailureCode?`. One unfinished change per business. | Operator-only. `Requested → Draining → Applied`. A blocked drain retains its operation and old reservations. An explicit cancellation before applying must still reconcile prior stops. |
| `RuntimeDefinitionLimit`, new | Stable `AgentDefinitionId`, applicable pool or Enterprise scope, maximum active, enabled, revision. Unique per definition and scope, including one Enterprise-wide rule. | Keep the limit stable through package changes. Apply both relevant caps. No domain title switches. |
| `PoolServicePosition`, new | PK `(PoolId, OrganizationId, PriorityClass)`, `LastAdmissionSequence` and timestamp. | Persist the last successful turn. Use a pool-local sequence allocated under the placement lock. Delete on retirement after reconciliation. |
| `ExecutionWorkloadAssignment` extension | Add `BusinessScopeId, AgentDefinitionId, RoutingRevision, PoolRevision, ExecutionGeneration` for managed business runtimes. Keep optional for unrelated workload kinds. Index by pool, business and definition. | Immutable routing at admission. Retain existing status, epoch, attempt and resource quantities. Prevent deletion while any attempt is unreleased. |
| [`ExecutionAssignmentAttempt`](../../../src/CSweet.Domain/Setup/ExecutionAssignmentAttempt.cs) extension | Use existing `(AssignmentId, FencingEpoch)`, `ExecutionNodeId`, `StoppedAt` and `NeverCreated`. Add `CapacityReleasedAt?, ReleaseReason?, CleanupEvidenceRef?`. Index unreleased attempts by Office and assignment. | Each admitted epoch holds capacity exactly once. Preserve evidence even after the parent advances its fencing epoch. No additional reservation table. |
| `AgentRuntimeInstance` and `AgentWorkAttempt` extensions | Capture current business execution generation on new business starts and claims. Retain runtime ID, tick, lease and attempt. Index open attempts by runtime. | A previous generation cannot publish after a move. Reuse `UX_AgentRuntimeInstances_ActiveInstallation` and the unique work/attempt key. |
| `FreeTierPolicy`, new | Immutable revision, enabled definitions and capabilities, leadership and storage limits, maximum calls, delegation depth, fan-out and duration, account allowance, Enterprise spending ceiling and period, default pool, effective dates. | Host-managed policy, immutable revision referenced by `BusinessBoundary`. A current emergency disable overrides earlier snapshots. |
| `AgentWorkItem` extension | `PlanningRootId?, ParentWorkItemId?, PlanningDepth?, PlanningExpiresAt?` for owner-driven free work. Index root and business together. | Derive from the accepted owner action or existing parent. Enforce same-business links and immutable lineage. Cleanup and accounting use separate restricted service operations. |
| `PlanningUsageAccount`, new | `Id, ScopeKind, ScopeId, PeriodKey, Unit, Limit, Held, Consumed, Revision`. Unique scope, period and unit. Planning chain keyed by root, account lifetime by enrollment, Enterprise period by installation. | Store service-owned balances separately from customer-editable finance settings. Limit dollars and local model usage separately. |
| `PlanningUsageEntry`, new | Unique `(UsageAccountId, OperationKind, OriginId, Attempt)`, `HeldMaximum, Actual?, State, CreatedAt, SettledAt?`. Reference existing spend or a durable work operation. | Reconcile each hold with one physical attempt. Use immutable evidence for adjustments. Never create another supplier charge record. |

Use the existing `AgentHireOperation` and staffing workflow to represent a pending hire. Count
distinct approved pending hires plus active employees under the same business lock. Make slot
consumption and the operation decision one transition. Convert pending to active atomically, release
on terminal failure or confirmed withdrawal, and avoid counting a hire twice. Validate the reporting
graph on hire and reassignment, including cycles and pending reporting changes.

**Proposed pilot policy.** Allow one approved Chief and up to two other eligible leaders reporting
directly to the human owner. Keep the count and eligible capabilities in policy. The agent profiles
decide which leader to suggest. A manager may propose a team. Hiring that team's first worker requires
activation. Record the proposal, revision and actual owner response separately. Preserve a pending
activation decision without creating a worker, provider hold or waiting Office assignment. Test an
alternate approved agent for the same responsibility, a reporting change and two last-seat approvals.

## Placement sequence

1. **Queue.** `AgentWorkInbox` retains each work item with the existing installation/idempotency
   uniqueness. `AgentRuntimeManager.EnsurePendingOnDemandRuntimesAsync` rediscovers eligible demand.
   The current active-installation index prevents competing starts for the same hire.
2. **Resolve.** Introduce one `ExecutionPoolResolver` used by the administration preview, [fleet
   runner](../../../src/CSweet.Infrastructure/Setup/FleetAgentWorkloadRunner.cs), actual admission,
   [idle release](../../../src/CSweet.Infrastructure/Setup/AgentRuntimeManager.Idle.cs) and recovery.
   Resolve current business from the validated installation. A free installation must use its
   approved business assignment. Elsewhere use an authorized installation override, business pool,
   then host default. A missing explicit resource blocks work. Keep builder routing separate.
3. **Select.** Within comparable priority and age choose a business least recently served, then its
   highest-priority eligible installation using `AgentWorkPriority` and deadline rules. Bound candidate
   discovery without repeatedly truncating to the first business. A temporarily ineligible candidate
   cannot block eligible neighbors. Carry a cursor forward and retain bounded aging for waiting work.
4. **Reserve.** `HasCapacityAsync` is advisory. At `SubmitAsync` revalidate any existing assignment
   before reuse. In `AssignPendingAsync` lock the candidate and the relevant counter scopes in a
   documented order. Recheck route, policy, current liveness, labels, provider certification, available
   CPU, memory, disk and all hard limits. Transition pending to assigned, persist placement and advance
   the service position atomically. Count a reservation from admission through confirmed release.
5. **Execute.** Issue the exact signed assignment. Verify generation on start, lease renewal, inbox
   claim, tool access and acceptance of every result. Preserve the Office assignment epoch and broker
   token checks. A stale result may settle the original resource accounting but cannot affect newer work.
   Do not release credentials or customer content to an unverified worker.
6. **Yield.** When a callback waits for a peer, save its continuation and release its work lease through
   supported APIs. A peer response wakes the same workflow. Reclaim idle capacity only through the
   existing claim-versus-stop synchronization. Never evict unfinished leased work for fairness.
7. **Release.** A pending cancellation with proof of no dispatch holds no slot. For an admitted
   assignment require proof of non-creation or exact-attempt stop and writable-state cleanup evidence.
   Keep capacity occupied during draining, cancellation, fencing, unexplained disconnect and uncertain
   teardown. Release by a conditional update of the original attempt. A late stop cannot release a
   newer epoch. Retain the existing runtime retirement and fresh boot grant behavior on lease loss.
   Refuse replacement when evidence is missing. Keep builder retry rules separate.

`ExecutionWorkloadAssignment.IsActive` includes pending work and excludes some fenced work. Counting
it directly would misstate available capacity. Count pending demand once for queue bounds. Count
unreleased attempt rows for active limits, including attempts whose parent has advanced epochs.
Quarantine legacy attempts lacking trustworthy stop evidence before reusing a slot. Keep the original
Office, pool and resource quantities available until all its reservations settle.

### One release rule for all consumers

Start at [`ExecutionWorkloadOrchestrator.ReportStoppedAsync`](../../../src/CSweet.Infrastructure/Setup/ExecutionWorkloadOrchestrator.Stops.cs).
It already matches an authenticated Office, provider, assignment and epoch. Prove what each approved
provider's stop receipt covers, including writable disks, temporary files, broker and model sessions,
network credentials and remaining processes. Accept a verified non-creation receipt directly. When
stop evidence also proves cleanup, record both in the same transaction. Otherwise retain the hold
until a separately authenticated cleanup result arrives. Reconcile stopped but unreleased cases
on startup even if the original stop report was already acknowledged.

Use the same managed-runtime release condition in the runner, [installation cleanup](../../../src/CSweet.Infrastructure/Setup/InstallationRuntimeCleanup.cs),
[history cleanup](../../../src/CSweet.Infrastructure/Setup/AgentRuntimeCleanupService.cs), [Office updates](../../../src/CSweet.Infrastructure/Setup/ExecutionFleetService.Updates.cs),
business deletion, migration and capacity admission. The current assignment-to-attempt relationship
cascades deletes. Prevent removal of unreleased evidence at the database boundary. Test retention
running between stop and cleanup. Neither a status change nor elapsed retention frees that slot.

### Concurrency review before changing locks

[ExecutionWorkloadOrchestrator](../../../src/CSweet.Infrastructure/Setup/ExecutionWorkloadOrchestrator.cs)
already locks a pool during placement. It cannot by itself serialize a global limit across pools.
For the pilot, use a short, common database admission lock for all competing runtime placements
inside one Headquarters. Acquire it before candidate, business, pool and Office locks. Lock affected
IDs in stable order. Apply this ordering to competing route changes and releases. Keep provider I/O,
lease waits, VM stop and inbox claim locks out of that transaction. Benchmark contention before
introducing narrower locks. Global usage totals must come from a limited reservation view under
service authority so a single business's row filters cannot conceal another's reservation.

Reject policy changes that would strand active exclusive capacity without a drain. Record the
expected routing revision and requested target durably. Under the placement lock set the business
to `Draining` and block new starts. Let valid current work finish within the drain deadline. Require
confirmed teardown before switching. Recheck target eligibility, write the new route and revision,
advance the execution generation, return to `Live` and queue a wake for the original work atomically.
On restart resume the drain. An unavailable target leaves a visible blocked operation.
A concurrent migration, deletion or second routing request must win a conditional transition or
return the current operation. Never let an automatic fallback choose a paid or unrelated pool.

## Inference and background costs

- Define a unique planning operation rooted in an authenticated owner request. Carry its server-owned
  reference through retries, delegated work and continuations. Count fan-out, depth, elapsed lifetime,
  inference calls and stored bytes against explicit limits. A new agent, session or email address
  cannot restart the allowance. Use the accepted operation ID as the root. Reserve delegated units
  and insert the child in one transaction. Reject untraceable work before enqueue and again before dispatch.
- At free admission enforce the current policy on subscriptions, event publication, retries, scheduled
  review, agent-to-agent work, model use and storage. A validated chain starts with an owner request
  and has a bounded budget. Preserve necessary acknowledgments, cleanup and reconciliation even when
  the owner has no credits. Disable unapproved provider fallback and arbitrary external integrations.
- [InferenceBudgetService.ChangeAsync](../../../src/CSweet.Infrastructure/Llm/InferenceBudgetService.cs)
  currently coordinates by organization. Extend reservation to lock the Enterprise period, enrollment
  allowance, planning root and organization in one stable order. Reserve worst-case spend and resources before each
  physical attempt. If any ceiling would be exceeded, commit no partial hold. Do not stack service
  allowance and supplier spend as two charges.
- Reuse [InferenceSpend](../../../src/CSweet.Domain/Core/InferenceFinance.cs) and its unique
  `(RunLogId, Attempt)` for paid calls. Use measured local units for calls without supplier charges.
  Distinguish enrichment, retry and background attempts. Settlement converts held exposure to actual
  usage once. Leave uncertain outcomes held for reconciliation. Retain original period attribution
  across month boundaries. An owner-approved budget change cannot increase a host allowance.
- Expose only the caller's usage, wait reason, recovery action and pending decision. Host administration
  sees aggregate wait, stopped-but-unreleased capacity, denial counts, resource use, cost per activation
  and service errors. No tenant prompts or other customers' queue positions.

For every unit require `Held + Consumed + RequestedMaximum ≤ Limit` before accepting the request.
Use integer units or fixed-precision amounts consistent with the existing ledger. Account for provider
output limits and paid retries in the maximum. Settle by replacing the hold with measured use.
A request definitely never sent releases its hold. An unknown outcome keeps it. If a provider cannot
bound exposure, exclude it from the pilot. Keep authorization decisions independent of model output.

For example, with 10 units remaining, two operations each requesting 7 cannot both start. If the
first uses 4, the available balance becomes 6. A duplicated settlement leaves it at 6. If the first
times out without evidence, only 3 units remain available while the 7-unit hold is reconciled.

## Failure and compatibility checks

Race placement across two dispatcher processes, two pools and two definitions under concurrent
policy edits. Observe no counter overshoot. Exercise last-slot handoff, Office restart, delayed stop,
stale activation, duplicate settlement, missed notifications, mixed-version agents and an exhausted
Enterprise budget. Compare observed running guests to reservations. Verify that changing a route or
policy never grants another business access. If existing Office evidence cannot attest to cleanup,
disable reuse and define the smallest compatible Office contract upgrade before public enrollment.
