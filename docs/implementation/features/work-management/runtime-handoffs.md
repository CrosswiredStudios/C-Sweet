# Runtime and sprint handoffs

## Waking a runtime

Apply the Headquarters migration `20261214221000_WakeAgentScheduler` for PostgreSQL.
`AgentScheduleListener` listens on `csweet_agent_ready`. A committed insert or requeue of
due, unexpired work or a runtime releasing capacity signals `AgentScheduleWorker`. One pending
signal is enough because the worker reads the durable queue again. The five-second recovery
scan handles delayed work, missing notifications and upgrades. Long runtime operations can
still delay the next pass. A signal neither reserves a slot nor grants a lease.

`AgentWorkPriority.Rank` orders both runtime demand and inbox pickup. Configuration comes
first, followed by execution, coordination, decision and sprint work. Waiting two minutes
promotes older demand. Under capacity pressure, `AgentRuntimeManager` prefers an unrelated
idle runtime for teardown. Recent work, ongoing coordination and work due in the next 15
seconds can protect a runtime against ordinary demand for up to 45 seconds. Urgent work can
use that capacity sooner. The existing idle, lease and shutdown checks still apply.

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
