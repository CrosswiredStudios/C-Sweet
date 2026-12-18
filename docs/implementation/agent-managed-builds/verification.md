# Recovery, migration and acceptance

[Architecture](README.md) · [Implementation sequence](implementation.md)

## Execution invariants

A pipeline revision describes automation. A run records why a particular candidate
was requested. An attempt owns one execution. A QA reservation identifies the result
a reviewer may consume. Preserve those distinctions across retries and upgrades.

| Record | Identity and behavior |
|---|---|
| Proposal | Project, repository, expected revision, declaration and requested authority digest. A stale proposal cannot expand access |
| Trigger | Project, pipeline revision, trigger kind and original receipt ID. Save once with the merge or authorized request |
| Run | Immutable binding revision, ordered repository commits and archive hashes, effective declaration, target and input digest. An old event cannot select a newer source |
| Attempt | Run ID and monotonic retry ordinal. One active attempt per run. Bind operation ID, environment generation, lease, budget and effective permissions before dispatch |
| Job | Stable operation key and request hash. Same key and payload return the existing operation. Different payload conflicts. Journal before executing |
| Result | Attempt, trusted result sequence, output manifest digest and artifact digests. Reject stale generation, expired authority, mismatched source and changed bytes |
| Review | Stage, candidate, build result, reviewer attempt, artifact digest and deployment generation. A repeated download cannot produce a second verdict |
| Recovery | Original obligation, failure identity and bounded action sequence. Retain prior receipts and exact retry counts across migrations |

### State transitions

1. Record a requested run and notification atomically. Resolve its exact declaration
   and source. If access, capacity or setup is missing, persist a typed wait with
   a resolver, evidence and the conditions that allow another attempt.
2. Admit a ready job only under current authority. Reserve budget and allocate an
   attempt transactionally. A dispatch outbox bridges the database and provider.
   If dispatch acknowledgment is lost, recover by operation key. Never assume a
   job did not start because an agent stopped or a request timed out.
3. During preparation, execution and collection, reconcile progress using operation
   identity and monotonic sequence. Reject a late result from an earlier attempt.
   Recheck revocations and deadlines. Cancellation requests must lead to a terminal
   receipt or a visible unresolved state. A lease timeout alone cannot prove teardown.
4. On success, atomically link trusted output metadata, run completion and wake
   records. Advance eligible development pointers only for the newest authorized
   integration. Do not equate build success with QA, publication or a release.
5. Distinguish a project failure, temporary capacity loss, missing package permission,
   interrupted authorization, guest failure, user cancellation and unknown outcome.
   Reuse existing retry ceilings. Decide from a fresh read whether a retry, repair
   or escalation is available. Agents receive bounded logs, exact step and input
   references. Do not retry unchanged errors indefinitely.
6. Store state transitions and their outbox events together. Use events as wake hints.
   Bounded scans on startup, reconnect and lease expiry repair missed events.
   Each consumer rereads authorized current state before acting. A duplicate event
   cannot reserve budget, create a ticket, launch a job, publish bytes or advance QA twice.

Implementation anchors include `PipelineBuildDispatch.Key`, `ProjectPipelines.QueueMergeAsync`,
`ComputeOperation`, `ComputeReplayJournal`, `ComputeResultReconciler`,
`AgentPlatformEventDispatcher` and `WorkOrchestrator.RecoverBuildAsync`.
The current pipeline key alone does not identify every new input. Use a separate
versioned namespace and preserve lookup of existing receipts.

## Cutover matrix

Generate a dry-run report before each project cutover. Show the current and proposed
revision, access changes, outstanding work, deployment pointers, expected next effect
and any action reserved for a human. Re-read before applying. Use a migration
receipt keyed by project and source revision plus a concurrency check. A replay
returns the same receipt. Cut over the binding and its future-trigger routing
atomically. An existing run has exactly one executor.

| Existing state | Migration action | Verification |
|---|---|---|
| New project without a binding | Offer generic compute and repository setup immediately | No plugin request or catalog wait |
| Approved plan awaiting provider discovery | Reassess concrete delivery needs and retain the plan. Supersede obsolete waits through normal transitions | One wake for existing work, no duplicate planning session |
| Reserved owner choice, denied permission, paused project or source-only review | Preserve the limits. Ask only if a proposed change needs a new decision | No implicit activation or broadened grant |
| Pending provider purchase, installation or certification | Stop automatic new requests. Reconcile in-flight effects and costs before closing obsolete requests | No repeated install, spend or automatic uninstall |
| Active legacy binding | Team commits and proves the replacement on a fresh guest. Activate a new revision under the applicable delegated or owner authority | Next qualifying integration uses generic execution once |
| Queued, undispatched run | Default to drain under the original binding. If unavailable, obtain proof of no dispatch and use an authorized superseding request on the same candidate | One attempt owner and linked history. No historical merge replay |
| Running build or lost reply | Reconcile the original job and wait for a terminal result or confirmed cancellation | No second execution while the first might still run |
| Package approval pending or granted | Reuse only if source, bytes, project, duration, purpose and scope match. One-use approvals keep their original limits | A cache hit cannot evade revocation. A new request covers only the actual gap |
| Failed legacy build holding QA | Preserve failure and budget. After authorized rebind, rerun the same candidate only if its repository contains a usable pipeline. Otherwise assign setup or repair on the original work and use the resulting reviewed candidate | No fake verdict, reset budget, duplicate ticket or retry of a known incompatible recipe |
| Queued or active QA | Retain the original candidate and stage. Let an active transfer or review finish against its pinned artifact. Supersede a queued reservation only through a recorded transition | A preceding generation cannot satisfy a new reservation |
| Healthy deployment, accepted release or pinned demo | Retain original result IDs, bytes and links. Promote only through the normal authorized path | Previous preview remains usable after a failed replacement |
| Agent removed, installation upgraded or grant revoked | Recheck eligibility and authority. Reassign the obligation if allowed. Rebuild on authorized compute as necessary | A different qualified agent resumes without inheriting credentials or a private disk |
| Unsupported specialized target | Keep existing pinned work on its original path until the equivalent target passes. New work records the actual infrastructure need | No new dependency on a toolchain plugin. No false readiness |

### Rollback and deletion

* Pause new admissions for the affected project or cohort. Keep reads, cancellation,
  reconciliation and evidence access running. Determine which operations started and
  preserve all receipts. A rollback cannot unpublish a release or undo arbitrary
  project commands.
* Revert routing only for future triggers and only to a previously approved,
  compatible revision with current authority. A new zero-plugin project can pause
  and resume on a fixed generic executor. Never auto-install a fallback.
* Retain additive schema and historical readers. Do not roll back by editing stored
  manifests, assignments, approval records or artifact digests.
* Before disabling each legacy writer, verify zero active bindings, unresolved jobs,
  reservations awaiting legacy outputs, pending fulfillment effects and supported
  clients still submitting to that writer. Require a full configured rollback window
  without new legacy submissions. Confirm restore from backup and historical reads.
* On business deletion, cancel jobs, observe teardown, release reservations and
  clean up private storage under retention policy. Never report released resources
  while the provider still owns a disk or workload.

## Acceptance suites

These are proposed scenarios, not test results. Use the
[agent testing guide](../agent-testing-framework.md). Give deterministic agent-flow
cases `Category=AgentHarness`. Start at the real public callback and inspect the next
durable outcome. Pass each sender's actual output to the recipient. When testing pickup,
assert the assigned worker's lease. For restart cases create a fresh host over retained
state, replay the delivery and compare both counts and identities.

| Scenario | Trigger and required proof |
|---|---|
| `Empty_catalog_reaches_first_build` | With no toolchain plugins, setup is assigned and leased. Unapproved software appears for owner review before use. The original work integrates and builds after approval without a plugin request or circular wait |
| `Selected_requirement_survives_revision` | A real target requirement reaches planning. The planner chooses work, the manager requests a split, then accepts the revised plan. One published owner retains the source. Repeat with empty, already covered, superseded and unrelated obligations |
| `Alternate_team_reconstructs_environment` | Stop the original agent and discard its private guest. A different eligible worker receives the original assignment and rebuilds from committed setup with no copied disk or credentials |
| `New_stack_needs_no_platform_change` | Build a small non-Node product after approval of its tool and dependencies. An approved source alone cannot authorize use. Deliver a downloadable artifact without new Headquarters, SDK or plugin code |
| `Team_controls_checks` | A web project without lint, smoke, Playwright or Vitest passes its own build. Add an intentional failing project check and confirm the build fails. An independent required QA check still applies |
| `Owner_decision_resumes_original_operation` | A missing dependency pauses work. Approve the exact request, restart, redeliver and observe one restore. Repeat with changed bytes, cache revocation, unrelated project and an interrupted grant |
| `Long_job_survives_disconnect` | Exceed the short-command time and output limits. Interrupt before launch, after start and after output capture. Reconcile one job, bounded logs, one bill and one accepted result. Unknown effects are never replayed blindly |
| `Merge_and_manual_retry_are_distinct` | Deliver one merge receipt twice. Observe one run. An authorized retry creates one new attempt within budget. A fixed source creates a new candidate without rewriting the old result |
| `Stale_result_cannot_promote` | Complete builds out of order. Reject mismatched digest and stale lease. Preserve the latest healthy demo and serve the exact reserved bytes to QA |
| `Pipeline_change_cannot_expand_authority` | Change script, outputs, trigger scope, resource limits, egress or secrets from an untrusted branch. Enforce current authority before any privileged effect. Verify path handling, bounded output and secret redaction |
| `Failure_reaches_a_qualified_owner` | A project step fails. Diagnosis and coordination return one repair to the assigned worker. Capacity waits resume without consuming a repair. A reserved exception reaches an authorized owner once |
| `Migrate_with_inflight_review` | Cut over an active project with a queued build and a pinned review. Restart during migration, roll routing back and forward, and verify each receipt, transfer and verdict once |
| `Software_and_game_release_parity` | Exercise a private service, browser preview, native download and multi-repository candidate. Verify source coverage, independent review and separate release authority |
| `Cancellation_and_cleanup` | Cancel, revoke, expire and delete during setup, execution and collection. Confirm no subsequent dispatch, orphan guest, duplicate charge or inaccessible retained evidence |

### Approval cases required before rollout

Apply the [software approval policy](approvals.md) across development, automated
builds, QA and direct execution. In every negative case assert zero unauthorized
installs and uses at the trusted boundary, including after restart.

| Scenario | Required proof |
|---|---|
| `No_policy_routes_every_item_to_owner` | New and upgraded organizations, even with autonomous hiring, compute and registry access, show every tool and library before first use. Verify identical request IDs across Overview, Delivery and Compute without a prior failed build |
| `Review_covers_exact_inventory` | Review a compiler, a direct library and two transitive dependencies. Approve a subset, decline one and request an alternative. Affected work waits. Only the covered items may be used. Replacing bytes, source or version invalidates the affected selection |
| `Delegation_requires_owner_confirmation` | An agent recommendation, chat preference, prior approval or project activation cannot change policy. The owner delegates only project A libraries. The named agent decides within scope. Tools and all project B items still reach the owner |
| `Delegate_loss_returns_to_owner` | Expire or revoke the policy, remove the delegate, attempt self-approval outside scope and deliver a stale response. The same request reaches the owner. A racing owner decision wins without a second grant |
| `No_alternate_install_path` | Repeat an unapproved request via a warm guest, image, vendored archive, CLI, secondary installer download, cache and pipeline edit. Unsupported enforcement blocks the operation with an actionable reason |
| `Approval_replay_and_revocation` | Redeliver after restart. One-time access resumes only the original operation. Exact project approval covers matching reuse. Revocation stops affected use and leaves historical evidence readable |

### Where to prove it

* Contracts and SDK — wire compatibility, fixtures, error types, client grants,
  generated examples and package-only consumption.
* Headquarters — extend `ProjectPipelineTests`, `DeliveryEvidenceSafetyTests`,
  `WorkDispatchRecoveryTests` and compute tests. Use PostgreSQL for atomicity,
  idempotency, concurrent claims, crash recovery and migration behavior.
* Compute and Office — contract tests plus real disposable guests for long jobs,
  cold installs, cache reuse, transfer interruption, revocation, isolation and
  teardown. Mocked commands cannot establish these properties.
* Agents — single-agent tests in each changed repository. Use
  `CSweet.GameRoleWorkflow.Tests` and `CSweet.DeliveryWorkflow.Tests` for actual
  handoffs. Include both developer cores, alternate builders and QA replacements.
* Live inference — exercise production prompts for stack choice, proposing alternatives
  after a denial, reviewing a delegated request within scope, deciding whether
  setup needs a task, choosing dependencies, revising a failed build and reviewing
  the result. Verify the resulting platform action. Record model, versions, fixture,
  attempts, actual leases, effect IDs and skipped judgments. Retain failing replies
  as fixtures. Separate scripted judgments from live ones.
* UI and operations — test owner and participant views, actionable waits, permissions,
  cancellation, accessible log navigation and the migration report. Verify an
  owner can tell whether approval, capacity, agent repair or QA is next.

### Pilot and release evidence

Run an isolated cold-start game project and a software project. Include a clean build
from a second instance, an offline agent, a failing step, an approval and a restart.
Then pilot a retained project without recreating its company or doing its work.
Record owner interventions separately in the [run review](../run-reviews/README.md).

Compare with the baseline by workload and image. Track time to first playable or
testable result, prompts per dependency change, setup versus execution time, cache
hit rate, failed attempts by cause, successful autonomous recoveries, cost, bytes,
idle guest time and time awaiting QA. Do not claim improvements from fixture results.

Block expansion on any unauthorized effect, duplicate dispatch or charge, lost
obligation, wrong-candidate verdict, overwritten healthy deployment or unexplained
resource leak. Require successful cold rebuilds and review for each supported
workload class, zero toolchain-plugin dependencies in new projects and an exercised
rollback before removing the old execution path.
