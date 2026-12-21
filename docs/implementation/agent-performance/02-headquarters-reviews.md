# 2 · Live employee performance reviews in Headquarters

[Plan](README.md) · [Harness contract](01-testing-harness.md) · [Next phase](03-execution-telemetry.md)

**First deliverable.** An authorized human opens an agent employee's Performance tab, selects a
completed assignment and sees the requested outcome, exact deliverable, review history, recorded
costs and missing evidence. This works for third-party agents with no MAF integration. No new
model call is required. Automatic review of live work is off by default.

## R1 · Define the unit of review and its evidence

Start with agent contributions to completed or terminally failed work item executions. Keep
blocked, cancelled, still running, superseded and waiting work visible as context or exclusions.
Do not treat a temporary block as a terminal failure. Capture the reasons for excluded cases
to make selection bias visible. Explicitly exclude humans, test fixtures, benchmark businesses,
the review worker's own activity and unrelated private conversations.

Use one **contribution** per organization, work item execution, original assignment revision,
employee, installation and assigned responsibility. Use the stable stage definition within the
pinned policy to identify that responsibility. Group retry attempts and correction traversals
under it. Separate author, reviewer and manager contributions. Preserve the relationship to
the original contribution if ownership or scope changes. A newer result may supersede a
prior assessment of the same work. It cannot erase the earlier record or double the denominator.

| Fact | Authoritative source and join | Guard |
|---|---|---|
| Requested outcome | `WorkItemExecution`, pinned `WorkOrchestrationPolicyRevision`, original dispatched assignment and acceptance criteria | During dispatch capture a minimal revision-bound reference if one is missing. Never use today's edited brief as an old requirement |
| Who acted | `WorkStageExecution` → `WorkExecutionAttempt.AgentWorkItemId` → `AgentWorkItem` → exact `AgentWorkAttempt` and recorded employee/installation | Runtime delivery attempts and stage attempts have separate identities. Missing or ambiguous historical attribution remains unknown |
| Progress and outcome | `WorkOrchestrationEvent`, traversals, accepted output, `WorkLifecycleEvent`, human decisions and reopen events | Inbox completion proves callback completion only. A publication, QA pass and final acceptance are distinct |
| Deliverable | `ArtifactRevision` and `ArtifactReview.RevisionId` plus digest, or `TaskDeliveryReview.PublicationId` and `CommitSha` with matched evidence | Never substitute latest content, a sibling commit or a different reviewer's approval |
| Time, cost and coverage | `AgentRunLog` via `InferenceMeasurements.ProviderCalls`, `WorkExecutionInterval`, `InferenceAttribution` and `WorkEfficiencyService` | Use recorded ownership. Keep overhead and ambiguous calls unassigned. Split cohorts when package or effective model changes |
| Diagnostic context | Authorized [employee timeline](../features/employee-audit-timeline.md) links, approved source evidence and relevant public handoffs | A message delivery is evidence of availability only. Recheck target read permission each time |

For a responsibility with no stable mapping across traversals, show separate evidence and withhold
the aggregate. Add personal-board commitments, delegated work and authorized communication reviews
only after a source-specific adapter passes the same identity, access and replay tests. Show the
supported work types and uncovered counts in the UI.

### Metrics with explicit denominators

| Measure | Calculation | Interpretation |
|---|---|---|
| First-pass acceptance | First distinct submitted revisions accepted without a return / contributions with a known first review | One submission per revision. No reviewer decision is pending coverage, never a failure |
| Rework | Distinct returns requiring a new revision per reviewed contribution, grouped by recorded reason | Separate changed scope and infrastructure from evidenced defects. An unexplained return remains unclassified |
| Delivery | Final accepted outcomes / eligible contributions with a known delivery decision | Show failures, reopens, waiting cases and excluded causes separately. No team result automatically belongs to every participant |
| Recovery | Incidents resolved on the same obligation with a verified next effect and no intervention / eligible incidents with known intervention history | Split autonomous, assisted and unknown. An owner-reserved approval is expected behavior |
| Review and handoff quality | Applicable criteria met / assessable criteria, grouped by criterion and responsibility | For QA, verify evidence on the exact candidate. For delegation, verify recipient and follow-through. Judge clarity only on an authorized excerpt |
| Efficiency | Confirmed active time, elapsed time, wait categories, measured tokens and cost range per accepted outcome | Include failed attempts in cost. Report unknowns and coverage. Follow [the telemetry rules](03-execution-telemetry.md) |

Example — three drafts returned twice and then accepted yield one reviewed contribution,
zero first-pass acceptances, two returns and one completed delivery. A preceding read denial
has its own platform cause. Show verified facts even if nobody can attribute the returns.
Do not penalize justified escalation, required verification, improvements found by QA, human
delays, provider outages, permissions or an absent optional measurement.

Group by comparable task type, scope, complexity if already recorded, policy, package and effective
model. Use the same time window and give numerator, denominator, unknowns and exclusions for each
metric. A proposed initial display rule withholds trends below ten comparable contributions per
window and always shows small sample counts. Avoid an overall employee grade or leaderboard.

### Versioned pilot rubrics

Configure these as reviewed examples selected by the responsibility in the assignment. Allow
different qualified employees to meet the same criterion through different authorized actions.

| Responsibility | Check in code | Optional judgment | Insufficient evidence |
|---|---|---|---|
| Planning or delegation | A matching authorized recipient and accepted request exist, with required dependencies attached | Could the recipient tell what outcome was needed and how to verify it? | Original request or recipient scope is missing |
| Implementation | The delivered revision and validation receipts match the assigned work | Does the explanation address the unresolved requirement? | No retained mapping between work and candidate |
| Quality review | The decision references the reviewed candidate and each required observation or documented gap | Does the finding explain a reproducible issue and a useful next step? | Evidence is inaccessible or from another revision |
| Recovery or escalation | The original obligation, any owner-reserved decision and the next accepted effect are linked | Did the escalation identify the actual blocker and a decision the recipient could make? | The record cannot distinguish a required approval from an optional escalation |

The examples belong to rubric data, outside the orchestration engine. A stage that never
required a written explanation cannot fail for omitting one.

## R2 · Persist and process reviews safely

Add contracts under `CSweet.Contracts/Analytics`, an application service in
`CSweet.Application/Analytics` and implementations in `CSweet.Infrastructure/Analytics`.
Register in `DependencyInjection` alongside `WorkEfficiencyService`. Add an additive
`CSweetDbContext.EmployeePerformance` mapping, PostgreSQL migration and model snapshot.
Keep test workers manually driven with a fake clock.

| Proposed record | Key, invariant and contents |
|---|---|
| `PerformancePolicyRevision` | Organization + immutable version. Scope, effective time, authorized evidence classes, rubric digest, sample rule, judge policy, spending limits and retention |
| `PerformanceReviewRequest` | Unique organization + source type/ID + source revision/event + policy version. Due time, state, lease generation, expiry, attempt count and bounded error code. Index due work by state and time |
| `PerformanceObservation` | Unique organization + contribution key + canonical evidence digest. Frozen reference set, original assignment, cutoff, coverage, cause codes and supersession lineage. Index employee and cutoff with ID as tie-breaker |
| `PerformanceAssessment` | Unique observation + rubric + criterion + evaluator/version + settings digest. Outcome, evidence references, short protected rationale and separate run health. Immutable after completion except governed erasure |
| `PerformanceJudgeAttempt` | Unique assessment batch + send ordinal. Durable reservation/receipt reference, dispatch state, redacted error and reconciliation status |
| `PerformanceAnnotation` | Unique organization + review + author + idempotency key. Decision, reason, evidence references, superseded annotation and timestamp. Preserve machine and human judgments separately |

All foreign keys and lookups must preserve tenant ownership. Use optimistic revisions for the
current observation pointer and policy writes. Enforce one current observation per contribution,
including concurrent rebuilds. Count current observations once. Store running totals only as
rebuildable projections. Index source references for erasure and invalidation.

### From completed work to a visible review

1. **Capture.** At the transaction that persists a qualifying outcome, append a unique request
   as a durable internal outbox entry. Inspect `WorkOrchestrator.ReconcileAttemptAsync`,
   `AddEvent` and the save path for terminal transitions, downstream reviews and reopen events.
   Cover set-based updates explicitly. If the source rolls back, the request rolls back too.
   Avoid inference and evidence reads inside this transaction.
2. **Discover.** Signal the worker after commit. Treat wakeups as hints. A bounded scan of due
   requests and expired leases recovers lost signals. On enablement set a forward-only watermark.
   Provide an owner-triggered, bounded preview for older observations using recorded facts only.
   Page by stable cursor, checkpoint progress, and deduplicate with normal capture. Never trigger
   paid retrospective judging by default.
3. **Claim and verify.** Atomically lease a due row with a fencing generation. Re-read current
   policy, source status, revision and authorization. Build a canonical, deterministically ordered
   evidence inventory. Missing access, ambiguous ownership or truncated evidence produces a
   reasoned gap. Reject stale workers and superseded revisions before every write.
4. **Compute.** Persist facts first, with each decision's provenance. Late QA or cost receipts
   can issue a new request. Update the affected dimension only. Keep cost refreshes outside the
   semantic judge input digest to avoid paying again. A reopen withdraws the old observation
   from current rollups until the obligation settles again. Ignore older events after re-reading
   the source.
5. **Notify.** Commit observation, assessments, request progress, audit entry/outbox and any
   authorized `ApplicationRealtimeOutboxItem` together. Send a content-free refresh hint to a
   scoped audience. Clients refetch current authorized data. Do not send an agent work event.
6. **Recover.** Retry transient local processing with persisted backoff, initially three attempts.
   An exhausted or ambiguous case goes to a human-visible operations queue with the reason and
   permitted action. A duplicate wake, restart or deploy cannot reset the budget. Disable new
   processing independently of read access and erasure. Reviews never hold execution leases.

## R3 · Provide a human review surface

Reuse `EmployeeDetails.razor` and `EmployeeTimeline` navigation. Put a **Performance** tab beside
Timeline. Show date and work-type filters, sample sizes, status and coverage first. Open a row
to compare assignment, evidence, employee output, accepted outcome, blockers, costs and any
human annotation. Label model opinions distinctly. Link to the original revision and to
`WorkEfficiencyPanel`. Provide localized text, keyboard navigation, accessible table headers,
empty/partial/stale states and a text explanation for every badge.

Proposed endpoints under `/api/core/organizations/{organizationId}/employees/{employeeId}/performance`
belong with `EmployeeEndpoints`. Use a separate organization-level policy route.

| Operation | Behavior |
|---|---|
| `GET` and `GET /reviews` | Summary and cursor-paged rows. UTC half-open window, bounded filters, coverage, data cutoff, current policy and rubric versions |
| `GET /reviews/{reviewId}` | Facts, criterion-level provenance, authorized links, previous versions and human annotations |
| `POST /reviews/{reviewId}/annotations` | Authorized human records agreement, dispute or correction with reason and an idempotency key. Require current review revision |
| `POST /reviews/{reviewId}/reassess` | Owner requests a bounded reassessment against specified current evidence. Return request ID and status. Reuse an identical valid result |
| `GET/PUT /api/core/organizations/{organizationId}/performance-policy` | Owner previews eligibility and estimated cost, enables scope and versions policy with concurrency checks |
| `GET /api/core/organizations/{organizationId}/performance-requests/{requestId}` | Owner sees progress, failure reason and allowed recovery for a request in this organization |

Use `EmployeeAuditAccess.CanReadAsync` for active agent targets, then enforce current source
permissions and organization scope on every list, detail, annotation and link. Owners and authorized
human managers may read and annotate their scope. Owners manage policy and replay. No implicit
access via an analytics role, old manager relationship or guessed identifier. Omit restricted
content and derived judgments that would reveal it, including through counts, caches and search.
Audit changes and access. Use the existing timeline audience policy when an employee is inactive.

## R4 · Add optional, calibrated model assessment

- Require explicit business opt-in, a pinned permitted judge profile, calibrated H2 rubric,
  deterministic sampling rule, permitted data route and finite call, token, time and spending
  ceilings. Sample by a stable key independent of outcome. Show which cases were sampled.
  Separate incident-selected cases from the sample. Pin the evaluator version and settings.
- Adapt the frozen-evidence pattern in `BenchmarkService.Evaluation.cs`. Do not start a benchmark,
  import `CSweet.Agent.Testing` or reuse its environment credentials. Give the judge a minimal
  redacted excerpt and criterion. Apply `AuditPayloadSanitizer` and stricter field allowlists
  before sending. Exclude secret values, private reasoning, protected memory and unrelated
  customer content. No tools, work actions, identity hints or access to the original runtime.
- Use the production provider and [budget path](../living-budgets/inference-enforcement.md).
  Start an `AgentRunLog` with a dedicated `employee-performance-evaluation` invocation kind
  and evaluation attribution. Keep the reviewed employee out of billing ownership. Count spend
  against the correct organization/project and judge allowance. Exclude from employee work totals,
  including the explicit filter in `WorkEfficiencyService`. Keep it in business consumption.
- Before each physical send commit the attempt identity and receipt, reserve budget, then
  recheck policy and evidence. Respect existing dispatch and settlement rules. If a crash leaves
  dispatch uncertain, reconcile by provider receipt or idempotency support. Otherwise show
  `unknown-send` for owner review. Never blindly repeat a possibly paid call. One bounded
  correction for invalid judgment requires its own reservation. A rejected budget or timeout
  leaves deterministic results usable.
- Validate judgment against the exact excerpt with H2 conformance cases. A model may interpret
  clarity or completeness. Code owns bindings, metrics and decisions. Keep model output advisory.
  For disagreement or drift, suspend the affected rubric, show its history and recalibrate.
- Use the shorter of business retention and evidence lifetime for derived content. Encrypt
  permitted excerpts and rationales. On source revocation, erasure or business removal, fence
  outstanding reads and writes, remove affected derived content, invalidate caches and rebuild
  affected summaries. Integrate with `AgentMemoryReviewService.EraseSourceAsync` and artifact
  retention. Retain only policy-permitted content-free audit evidence. Test restore from backup
  against erasure markers.

## R5 · Close the loop and prove the rollout

Offer the owner a preview of a minimized incident fixture. Replace identities, strip secrets and
future outcomes, preserve the original input and expected observable result, and validate offline.
Prefer a synthetic reproduction. Export only after human review to a permitted location. No
automatic repository writes, external sharing, prompt updates, hiring or disciplinary actions.
Reproduce in H1, improve the responsible code or profile, compare in H3, release through the
normal channel and compare like-for-like future outcomes. Record interventions separately.

| Required test layer | Acceptance cases |
|---|---|
| Unit and shared fixtures | Denominator examples above, partial coverage, denied access, justified escalation, contradictory or malicious text, missing quotes and version mismatches |
| PostgreSQL integration | Rollback, two workers, expired claim, duplicate event, late decision, reopen, old version after new, spend interrupted before/after send, erasure during evaluation. One current assessment and no duplicate charge request |
| Workflow harness | Extend H1 journeys through review capture. Recreate the host, replay delivery, inspect review and verify the original task, lease history, approvals, notifications and accepted effects are unchanged |
| API and UI | Cross-tenant identifiers, removed manager, revoked source, annotation conflict, cursor boundary, keyboard navigation, hidden links, policy off and no-capture employee |
| Limited rollout | Facts first. Reconcile a sample manually against original revisions and spend. Enable the calibrated judge only for approved categories. Stop on wrong attribution, disclosure, unbounded spend or any mutation of work |

**Exit evidence.** Demonstrate the same review after worker restart, a superseding correction,
an authorized dispute, a revoked reader losing access, a budget denial and a disabled worker.
Record the original and resulting work counts and receipt identities. Roll back by stopping new
dispatch and draining or fencing workers. Retain the additive schema while old binaries can run.
