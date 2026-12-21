# 6. Delivery sequence, verification and recovery

[Plan index](README.md) · [Launch blockers](../features/shared-headquarters-and-business-portability.md#security-review-and-launch-blockers) · [Agent testing guide](../agent-testing-framework.md)

**Review status.** The cases below specify work for future changes. No release gate has passed
by virtue of this review. Use synthetic data until the isolation, recovery and privacy reviews pass.

## First engineering decision

Before building the website entry, prove three small cases on one disposable deployment. Reuse the
real data stores, broker and scheduler. Keep public ingress closed. A failing case changes the
architecture before the team commits to the rest of the rollout.

1. **Two businesses.** Under production-equivalent authorization, read a document and recall a
   permitted memory for A. Reuse the physical database connection for B after a cancelled operation.
   Observe B's allowed content and zero A candidates, prompt fragments, file bytes or write effects.
   If a storage path cannot enforce this, isolate that store or leave the feature unavailable.
2. **One Office slot.** Run A, confirm teardown, run B, then resume A. Verify the resumed owner,
   installation and work attempt. Repeat with a lost stop message. If the Office cannot establish
   cleanup, keep the slot unavailable and change the evidence contract before pooling.
3. **One decision.** Stage an approved proposal and pending decision into a different installation.
   Cancel before commitment and verify the original resumes once. Repeat on fresh data, commit,
   lose the receipt and restore the old source backup. Verify the source remains fenced and the
   destination retains exactly one decision. If this fails, hold the upgrade flow.

## Proposed implementation increments

Ship each increment with its own negative cases, permitted controls and compatibility checks.
These map to the [product milestones](../features/shared-headquarters-and-business-portability.md#delivery-order-and-verification).
The prototype above may use test fixtures. Production features require every dependency below.

| Order and owner | Smallest reviewable change | Exit condition and fallback |
|---|---|---|
| 0 · Architecture and security | Agree on threat model, identity roots, consent, package eligibility and retention. Inventory enabled paths and owners. Define deployment record and activation guards. | No unclassified public capability. Keep the deployment private if an authority or store is unresolved. |
| 1a · Infrastructure | Expand schema for boundaries and typed business relationships. Classify and backfill known data. Add scoped access and bootstrap separation. | Existing personal setup and paid sign-in still pass. Quarantine ambiguous data before shared access. |
| 1b · Market and Headquarters | Add free client and enrollment, local binding, authenticated resume and a single creation transaction. Exercise existing UI internally. | Retry and revoke at every boundary. Stop new reservations independently of existing account access. |
| 2 · Infrastructure, AgentHost and Memory | Bind ordinary and independent transactions. Enforce row and audience controls. Convert file, realtime, model, memory and asynchronous delivery paths. | Pass the [full isolation matrix](../features/shared-headquarters-and-business-portability.md#required-isolation-matrix) on every enabled backend. Disable any unverified channel. |
| 3a · Scheduler and Office | Centralize routing and placement. Persist reservations and release proof. Add audited pool changes and operator views. | Race dispatchers, drain, lose a node and replay completions. Stop admissions to an uncertain pool while reconciling it. |
| 3b · Billing and hiring | Add immutable free policy, atomic staffing and usage reservations, settlement and bounded owner-driven execution. | Concurrent last-credit requests and retries respect all ceilings. Stop new paid effects while unresolved holds are reconciled. |
| 4a · Headquarters and agents | Add the checkpoint contract, source inventory, scoped exporter, mapping, isolated staging, comparison report and abort. | Complete the reversible half of a personal move. Staging produces zero live effects. Block unsupported cohorts. |
| 4b · Headquarters and operations | Add conditional commitment, independent journal, activation, receipt recovery, retention and restore controls. | Pass the [migration tests](../features/business-migration-service.md#required-migration-tests). Pausing new moves must leave committed recovery available. |
| 5 · Market and Hosting | Connect Get Started to the same HQ UI, verified hosted checkout and destination readiness. Add owner-visible status and recovery. | Exercise personal and paid paths from registration through the first accepted post-move action. Reuse previous orders after failures. |
| 6 · Release engineering | Rehearse upgrades, restore and incident response. Run a measured capacity trial, then an invitation-limited pilot after approval. | Admit additional owners only within measured limits. Close new admissions first if the system saturates. |

## Schema and release strategy

1. Add nullable relationships and indexes first. Keep the default on existing personal installations.
   Run controlled migrations with a separate role. Inventory the exact release versions for Market,
   Headquarters, Memory, providers, Office and the approved agent packages.
2. Backfill in bounded, resumable batches. Resolve an organization from authoritative parents and
   verify all other references agree. Reconcile counts, orphaned objects, duplicates, ambiguous legacy
   strings, active runtimes, outstanding leases, pending outboxes and privacy tombstones. Never assign
   an unknown row to the first customer or a default business.
3. Validate composite keys, constraints, row policies and service permissions against real PostgreSQL.
   Run preflight after restore as well as at deployment. Start the Free Enterprise clean. Never attach
   public owners to an existing personal database as a shortcut. Prevent legacy workers and older
   binaries without shared-mode enforcement from opening a shared store.
4. If the implementation changes public contracts, publish compatible dependencies before consumers.
   Follow [repository instructions](../../../AGENTS.md) for versioning, package pins, testing, packing
   and verification without sibling references. Test the supported old and new checkpoint versions.
   Roll out eligible agents through released packages and Installed Agents. An unknown version blocks
   its dependent operation. It cannot silently select permissive behavior.
5. Verify one immutable Headquarters release in staging and promote that image. Market only owns
   entry, account and checkout surfaces. Any new HQ capability requires scope classification, policy
   and tests before availability on Free. Keep an approved compatible rollback image. If none can
   read the schema and enforce the same protections, pause affected work and roll forward.
6. After the recovery window, remove obsolete readers and unused columns through a reviewed migration.
   Keep minimal decision and deletion evidence independent of customer-content purges. Rehearse a
   restore before discarding old state. An older database backup is never a rollback of external effects.

## Concrete regression cases to add

These are proposed case names. Run the platform cases in the owning Market, hosted account,
integration or Office suites. Use the [game workflow suite](../../../tests/CSweet.GameRoleWorkflow.Tests/CSweet.GameRoleWorkflow.Tests.csproj)
for the multi-agent example and the individual agent repositories for single-agent callbacks.

| Proposed case | Exercise | Evidence required |
|---|---|---|
| `Enrollment_replays_across_devices` | Two tabs, different operation keys, repeated sign-in, failed creation response, lockout and stale eligibility update | One Market enrollment, one owner, one HQ business, no extra allowance and no work after suspension. |
| `Scoped_storage_survives_connection_reuse` | A and B use the same names, installation packages and local keys. Alternate requests after exceptions, cancellation and background activity. | Positive in-scope results, zero foreign candidates or effects across EF, raw SQL, Memory, provider dispatch, caches and files. |
| `Revocation_stops_delayed_delivery` | Change membership while a file, model response, notification, realtime subscription and prepared recall are pending. | No further unauthorized disclosure or durable effects. Verify cleanup and authorized reread separately. |
| `Pool_releases_only_confirmed_attempt` | Race the last slot from two schedulers. Reassign one business, interrupt teardown, run retention and deliver the prior result twice. | Limits respected, original evidence retained, no premature reuse, one current assignment and no accepted stale effect. |
| `Planning_budget_bounds_retries` | Race final hires and last allowance across two businesses, delayed settlement, duplicate provider result and period rollover. | No over-admission. One recorded outcome per physical attempt. Uncertain attempts remain held. |
| `Manager_yields_last_slot_to_peer` | Real manager and peer exchange from the public callback. Restart before the reply and redeliver it. | Correct lease per installation, one durable response and continuation. No unrelated review or production start. |
| `Move_preserves_pending_hire_once` | A and B share a pool. Move A, crash at each phase and replay activation. Approve the mapped decision on the destination. | One writable copy after recovery, one hire, one new worker lease. No repeated welcome, charge or model request. B and destination C unchanged. |
| `Restore_requires_external_decision` | Restore before commitment or deletion with a missing, matching or conflicting journal and delayed destination receipt. | Missing evidence keeps work paused. Matching evidence prevents source resurrection. Conflict has a named operator action. |

For agent flows use `AgentTestHost` with `Category=AgentHarness`. Feed the sender's actual output to
the receiver. Replace the host over retained state and replay the original event ID. Assert the
number and identity of accepted effects and the next worker lease. Script model replies for
deterministic policy coverage. Separately exercise genuine judgments through the production prompt
and verify the action. Record case names, executed counts, observed outcomes, live judgments,
scripted replies and any skips. Testing-mode permissions cannot certify production authorization.

## Pilot measurements and stop rules

- Measure registration to first useful reply, queue wait and cold start at the median and 95th
  percentile, successful planning journeys, oldest waiting business, busy slots, cleanup time,
  database connections, hold age and provider throttling. Measure with one user, competing owners,
  a busy neighbor, the loss of an Office and recovery of the backlog.
- Track fixed fleet and Headquarters cost, metered inference, storage and operations separately.
  Divide total attributable cost by verified businesses and by completed upgrades for the same
  cohort. Report zero conversions explicitly. Include abandoned registrations in acquisition costs.
  Set budget, wait and capacity thresholds before offering access. Four allowed Chief runs alone
  do not predict how many owners the system can serve.
- Stop promotion on any cross-business result, ambiguous scope, budget overshoot, duplicate durable
  effect, unverified guest cleanup or inconsistent migration decision. Close affected access, stop
  new admissions and provider dispatch, preserve restricted evidence and follow the
  [incident procedure](../features/shared-headquarters-and-business-portability.md#release-and-incident-handling).
  Keep necessary settlement, revocation and authorized recovery available.
- Require an evidence record per release with build IDs, schema and policy revisions, enabled
  capabilities, providers, Office versions, test counts, latency and spend, unresolved findings and
  named sign-off. Repeat affected tests after updates. A skipped isolation check keeps that capability
  unavailable.
