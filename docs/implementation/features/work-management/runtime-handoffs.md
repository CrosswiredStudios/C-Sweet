# Runtime and sprint handoffs

## Waking a runtime

With PostgreSQL migration `20261218170000_WakePlatformEventDispatcher`, a committed
insert or requeue of a due platform event signals `AgentPlatformEventListener` on
`csweet_platform_event_ready`. `AgentPlatformEventDispatcher` re-reads the outbox,
routes to authorized subscribers and requests another pass after a full page with
successful publication. One pending signal covers a burst. The two-second scan
still picks up delayed retries, missed notifications and pre-upgrade rows.
Coordination turns already go directly to the inbox.

Apply the Headquarters migration `20261214221000_WakeAgentScheduler` for PostgreSQL.
`AgentScheduleListener` listens on `csweet_agent_ready`. A committed insert or requeue of
due, unexpired work or a runtime releasing capacity signals `AgentScheduleWorker`. One pending
signal is enough because the worker reads the durable queue again. The five-second recovery
scan handles delayed work, missing notifications and upgrades. Long runtime operations can
still delay the next pass. A signal neither reserves a slot nor grants a lease.

`AgentWorkPriority.Rank` orders both runtime demand and inbox pickup. Execution,
coordination, decision and sprint handoffs precede attention, project health and management
review events. After two minutes ordinary events move ahead of new normal work.
They join handoffs after five minutes to limit starvation. Personal task availability
and non-event work still join handoffs after two minutes. Age comes from the work's
availability time so a new event cannot inherit an old review's wait. Reviews keep their lower priority
even when the runtime has waited longer or previously triggered a capacity release.
A mixed inbox takes its highest eligible priority. Configuration updates retain precedence
in the inbox. Existing leases continue.

`AgentRuntimeManager.RuntimeDemand` includes recoverable leases. Only the inbox may
settle them. If a lost ticket is being requeued, the next claim ranks the recovered
ticket before a pending review. A restart needs no queue rewrite.

`AgentRuntimeManager.ReleaseIdleRuntimeAsync` checks handoff protection under the
claim lock. Work other than a review protects its runtime for 45 seconds after completion.
Both parties to an active or summarizing coordination session have the same protection
after an update. A valid non-review follow-up due within 15 seconds also keeps its runtime.
The waiting agent's age and urgency cannot shorten those windows. The scheduler may still
release an unrelated idle runtime. See the [Prism Cascade run](../../run-reviews/qwen-games-prism-cascade-1b2fd3ae-2026-12-17.md).

After that grace, `AwaitingCoordinationReply` checks the session's current work ID.
While the other participant has a due or leased, unexpired turn, the scheduler
prefers to release unrelated idle VMs first. A review-only queue cannot evict
the waiting participant before its normal idle deadline. Other work, including
the peer's own turn, can still take the last slot. See the
[Brickwave observation](../../run-reviews/qwen-games-brickwave-83057197-2026-12-18.md).

`CurrentActivityService` distinguishes pending work, a starting runtime and a runtime
waiting for capacity. These labels describe a queue, not an execution lease.

## Preparing the next sprint

`WorkOrchestrationService` saves a manager-targeted sprint-start event with first admission.
Producer 6.28.0 checks current board authority and sprint state in `PrepareSuccessorAsync`.
Attention can rediscover active work. Eligible owners can give estimates for potential
successors while a predecessor runs. The estimate request identity is shared with normal
planning. Changes to the underlying inputs can require new estimates. Actual admission
still requires current dependencies, authority decisions, staffing and preflight.

## Delivery outside a sprint

A delivery ticket spanning several sprints can remain in review after a sprint closes.
`WorkDeliveryService.ComputeChangedSinceReviewAsync` rechecks a wait with no operation IDs
after the reviewer's current workspace becomes ready or a current matching restore grant
appears. A delayed recheck remains available. The agent still submits the retained request
and the broker revalidates every permission.

`ComputeDashboardEndpoints.ReadAsync` includes current restore candidates and active grants
in the owner's summary. `OverviewAttentionItems.ComputeRequests` drives both the Overview
card and badge. `ComputeChanged` invalidates those views when the workspace or its grant
changes. The card links to Compute where the owner can inspect and approve a specific
restore. A missing approval cannot be resolved by restarting an agent.

## Failed package transfers

`WorkDeliveryService.ReconcileDeliveryAsync` retries a managed dependency fetch once
when `IsInterruptedManagedRestoreAsync` verifies the exact candidate, reviewer, operation,
workspace generation and restore recipe. The operation must have failed before a command
result existed. The new review has a fresh identity and still requires compute authorization.
A second verified fetch failure stays blocked for explicit processing recovery. Actual test
failures and mixed findings keep the ordinary correction path.

For an existing paused release, `SpecialistAgent.HandleRestoreDecisionAsync` interprets
the selected management option and the engineer's verification. Decision delivery and
`ResumeAssignedRepairAsync` both read the current decision and blocked attempt. A qualified
release manager can use `work.delivery.recover.v1` with the original plan, execution, expected
revision, reason and stable idempotency key. The single finding resolution names the sole
linked repair and supplies `decision:<decision GUID>:<revision>` as its evidence.

`WorkDeliveryService.RetireUnchangedRestoreAsync` checks the current grants, decision,
attempt, source and both plans. Publications, approvals, outside dependents and independent
review progress prevent withdrawal. The operation cancels the redundant repair and its
unstarted review tickets, supersedes the transport finding and queues fresh validation on
the original release. The activity history, confirmation comment, receipt and notifications
commit with that change. Sprint completion remains subject to the normal orchestration and
acceptance checks. No passing verdict or development credit is granted by recovery.
