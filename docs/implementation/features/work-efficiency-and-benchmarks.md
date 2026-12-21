# Work efficiency and business benchmarks

The proposed [employee performance reviews](../agent-performance/02-headquarters-reviews.md)
use existing work and review evidence. The accompanying [execution telemetry plan](../agent-performance/03-execution-telemetry.md)
extends the accounting rules below with optional tool and compaction measurements.

## Entry points

`WorkEfficiencyPanel` appears under Analytics → Work efficiency, a project's Efficiency
tab, and a work item's detail. Owners and managers can inspect direct and descendant
usage, lifecycle durations, paginated inference activity, and CSV exports. The report
uses the existing Workstream → board → epic/story/task hierarchy.

`Benchmarks.razor` is linked from Enterprise. `BenchmarkEndpoints` requires the host
administrator policy. Its wizard defines a shared goal, initial reporting structure,
document inputs, two model variants, role overrides, assistance policy, rubric, optional
judge, repetitions, and scheduling. The API accepts up to ten variants. Starting a campaign
creates real businesses and consumes configured provider capacity. The comparison shows
every trial, completion counts, delivery median/range, reported usage coverage, checks,
and separate human/judge scores. Partial rubric scores are not presented as final scores.

## Metric semantics

Chief work-card accounting is enforced by `ChiefWorkCards`, `AgentWorkInbox`, and the MCP/model
dispatch boundaries. Cards exist before callback delivery and background memory enrichment;
automatic hiring retains an explicit card link across builds and operation retries. See
[Chief work cards](employee-audit-timeline.md#chief-of-staff-work-cards) for lifecycle, dispatch,
coverage and deployment details. This captures future ownership without manufacturing historical
usage or treating provider-unreported tokens as zero.

- `PersonalTodoCapabilityHandler` supplies `PersonalTodoActor.WorkAttemptId` from the
  single live delivery on the authenticated runtime. `PersonalWorkAttribution.BindClaimAsync`
  appends an `agent.ticket.execution.bound` activity and updates execution focus in the
  claim's transaction. Reconnecting attempts keep earlier bindings intact and cannot
  replace a still-live binding. Inline claims may use a different event ID from the outer chat or
  collaboration delivery. Dispatch and lease renewal validate that exact binding;
  release, completion, reassignment and expiry stop task ownership. The link is accounting
  evidence and does not replace any execution authorization check. No schema or SDK change
  is required; ambiguous runtime deliveries remain unbound.
- `AgentCoordinationService.StartAsync` captures the initiating runtime's confirmed task
  focus in a separate `agent.ticket.coordination.bound` activity, committed with the
  session. Subsequent collaborator calls retain that source task even after the initiator
  completes its own claim. This does not change the session's execution source or grants.
- New chat calls may use the single nonterminal task explicitly linked to the addressed
  source conversation, message and employee. Chat-origin collaboration uses the same
  exact source task when it has no explicit ticket source. Calls before task creation,
  unrelated conversation tasks and ambiguous matches are never assigned a share.
  Historical repair does not reconstruct these new links from current task state.
  Creative Director creates its GDD task before pitch generation, including failing
  attempts, so the first pitch has an exact source task at provider dispatch.

October 18 verification: 215 platform regression tests, three PostgreSQL execution
tests and 182 Creative Director tests passed. The PostgreSQL suite used isolated,
disposable databases and covered inline claim binding, idempotent retries, lease
renewal, plan focus, rollback and competing execution writes. Creative Director
2.1.5 passed its self-test and package version verification. Deploy the rebuilt
platform and updated agent before relying on these new-call links. No historical
token values or existing business receipts were changed by this fix.

- `InferenceSourceAttribution.CaptureAsync` fills accounting ownership from the authenticated
  inbox source: exact collaboration deliveries (including retained turn links and server-owned
  correlation IDs), their source tickets/projects, and project-scoped chat turns. These are
  accounting links, never execution grants. `CSweetDbContext.ExecutionProjectAsync` also captures
  the validated project in a personal commitment's `PersonalTodoWorkContext` into new intervals.
- `InferenceSourceAttribution.BackfillAsync` runs during database initialization and is available
  through `tools/CSweet.Analytics.Repair`. It processes completed, non-erased provider receipts
  in batches of 256, preserving captured ownership and every token count. Historical dispatch
  intervals take precedence; exact collaboration/stage/TaskRun sources and claim-event receipts
  for simple commitments are fallback evidence. Claims never guess a plan's missing child focus.
  Changed task ancestry or conversation project membership is not reconstructed from today's
  state. Unlinked chat-created tasks are never assigned an arbitrary share of conversation usage.
- Inference and work-efficiency views distinguish pending calls, unknown usage, partial reported
  subtotals, and measured zero. Work rows with no linked calls show unknown ownership coverage.
  Inference refreshes every 30 seconds. CSV leaves unreported amounts empty and includes pending,
  unknown, and per-dimension coverage counts. Numeric API sums remain reported subtotals for
  compatibility; callers must inspect coverage before interpreting them as complete totals.

October 16 verification: 135 targeted unit tests and three analytics endpoint tests passed;
one existing conditional test was skipped. The PostgreSQL maintenance command repaired 11
completed receipts for the inspected business, assigning 257,678 already recorded tokens to
`Prism Break — Executive Pitch` (174,899 Victor, 37,152 Gabriel, 45,627 Naomi). No token values
were changed. A second transactional preview, including the claim-event fallback, found zero
further repairs. Existing unlinked chat-created tasks remain unknown. Running services were
left active; new-call capture and UI changes require the rebuilt services on the next restart.

- `AgentRunLog` is the inference receipt. New provider attempts record a start and update
  the same ID at completion, failure, or cancellation. Streaming usage updates are not
  additional calls. `InferenceMeasurements.ProviderCalls` excludes queue bookkeeping and
  failures before provider dispatch. Attempts with no final usage remain visible.
- `ReportedInputTokens` and `ReportedOutputTokens` retain 64-bit provider counts. Total
  tokens are their sum; cached input and reasoning are subsets and are not added again.
  Missing usage is represented by coverage counts, not a zero-token claim.
- `InferenceAttribution.CaptureAsync` captures authenticated leased work, work-item
  ancestors, project, package version, and configuration digest. TaskRun links are an
  authoritative fallback. Reparenting later does not move recorded descendant usage.
  Unlinked, organization-scoped calls are business overhead; legacy unknown ownership
  remains visibly unknown. Direct synchronous calls without leased-work context cannot
  be attributed to an individual work item.
- `UsageCapturingChatClient` accounts for every memory-enrichment call separately and
  records cumulative streaming usage once. The platform runner also records planning
  and workflow calls. Background enrichment is included in business consumption.
- `WorkLifecycleEvent` is append-only and committed with work status changes. Lead time
  is creation to final completion; cycle time is first start to final completion;
  waiting time sums recorded waiting intervals. Reopening is counted. These are lifetime
  measures; the usage date filter does not change them. Parent duration is not the sum
  of parallel children. Historical gaps are explicit.
- Business reports cap detailed rows at 50,000 and mark truncation; campaign totals
  aggregate in the database. Ordinary inference retains existing availability behavior
  if its telemetry store fails. Benchmark broker requests require the initial durable
  receipt before provider dispatch. A crash can leave a started call with unknown usage.

## Task focus and execution timing

- `CSweetDbContext.CaptureWorkExecutionAsync` maintains `WorkExecutionContext` for
  each `AgentWorkAttempt`. The epic keeps its execution lease. Personal-plan focus
  selects the single running task whose plan root, ancestry, board, installation,
  and live claim agree. With no running child, coordination remains direct epic work.
  Ambiguous focus is unallocated. Team-stage work retains its own ticket resolution.
- `PersonalTodoService.ClaimAsync` reloads the SQL-updated task and explicitly appends
  its Running lifecycle event. `ReportPlanTaskAsync` uses the existing authenticated
  contract; no agent SDK or package update is required. Focus, intervals, source
  mutations, lifecycle evidence, and audit/realtime outbox entries share the save
  transaction. Context revision and interval confirmation concurrency tokens reject
  competing stale writes. `WorkExecutionConflictRetry` replays standalone inbox claim,
  heartbeat, progress, completion/failure and model queue-status operations up to three
  times after an execution-context/interval conflict. It clears failed-save tracking and
  reruns database reads and lease validation; source changes and their outboxes remain
  atomic. It never retries unrelated concurrency failures, caller-owned transactions,
  or operations entered with pending changes. Those callers retain responsibility for
  retrying their complete transaction.
- `WorkExecutionInterval` snapshots the task, project and ancestor IDs. Task focus or
  ancestry changes split intervals. Completion, blocking, deferral, release,
  cancellation and lease loss close them. Queue receipts pause effort while an LLM
  request waits for a provider slot. Model generation and tool execution are already
  inside the interval and are never added a second time.
- `AgentWorkInbox` records `LastConfirmedAt` on claim, renewal, progress and authenticated
  completion/failure. Active effort counts only through confirmed server evidence.
  Lease expiry closes at the last evidence, never at the later recovery timestamp.
  `WorkExecutionRecoveryWorker` discovers and closes up to 256 abandoned intervals per
  pass, even when no replacement agent connects. Reports also flag expired open intervals
  while recovery is pending. This deliberately
  omits the unconfirmed tail after a crash rather than estimating offline activity.
- `InferenceAttribution.CaptureAsync` runs immediately before provider dispatch, after
  queue admission. It checks the exact authenticated attempt and current personal claim,
  then copies its execution interval's ownership snapshot onto `AgentRunLog` including
  `AgentWorkAttemptId`. Subsequent receipt updates preserve ownership. Changing focus
  or reparenting a ticket does not relocate existing tokens or effort.
- `WorkEfficiencyService.Effort` clips intervals to the reporting window, unions overlaps
  within one attempt, and sums independent attempts. Two parallel ten-minute attempts
  produce twenty agent-minutes. The business header reports aggregate effort; elapsed
  time belongs to a project or work item.
- `EfficiencyLifecycle.ElapsedTimeMs` spans first recorded start through final completion
  (or the report timestamp while open). Cancelled/failed work freezes at its recorded stop
  without declaring completion. Reopening retains the original start. Parent elapsed
  spans its own and descendant lifecycle, never the sum of child durations. Existing
  `CycleTimeMs` and `LeadTimeMs` remain compatible final-completion fields; lead time
  starts at creation. Lifecycle ordering uses time and source revision.
- Historical claim receipts may recover a start with `HistoricalClaim` provenance;
  execution intervals can supply missing start evidence. These are read-time projections,
  not invented mutations. Missing completion/effort remains incomplete. `UpdatedAt` is
  never used as historical completion evidence, and historical epic tokens are never
  divided among children.
- `WorkEfficiencyRow` exposes direct and total `ActiveAgentTimeMs` on its usage records,
  plus independent `TimingCoverage` and `AttributionCoverage`. An empty amount with
  incomplete coverage does not prove zero work. `WorkEfficiencyPanel` renders the same
  expandable Project/Epic/Story/Task hierarchy in Analytics, projects and item details.
  Elapsed timers advance locally; confirmed effort refreshes every 30 seconds. Selection
  and expansion survive refresh. Details reconcile direct/descendant tokens, calls and
  effort, and the activity selector uses captured ancestry. CSV includes lifetime
  durations, windowed effort, coverage, and window bounds.

`TaskExecutionTiming` is an additive migration. Existing lifecycle receipts keep
`StatusTransition` provenance; new transitions carry `ExecutionTiming` provenance.
Existing attempts have unknown confirmation coverage.
New interval capture starts from deployment/observation, without fabricating old effort.

Verification entry points: `WorkExecutionTests`, `WorkEfficiencyTests`,
`WorkExecutionPostgresTests` (including conflict replay, cancellation and rollback cases),
`AnalyticsEndpointTests`, `PersonalTodoServiceTests`, and `AgentWorkInboxTests`.
The PostgreSQL test requires `CSWEET_EFFICIENCY_TEST_POSTGRES` with an isolated
`efficiency_validation` database prefix; it creates and deletes its own unique database.

## Campaign execution

`BenchmarkDefinition` is immutable and versioned. Its manifest records the blueprint,
pinned agent package IDs/digests, configuration/resource/grant digests, and platform build
version. Provisioning rejects a changed initial agent configuration or unavailable pinned
version. Credentials are not exported. Creating a new version is required to revise a
definition. Launch keys are scoped to the administrator; reusing a key with different
parameters fails. Execution order is randomized within each repetition and persisted.

`BenchmarkService.AdvanceAsync` consumes transactionally committed `BenchmarkWake` hints
and bounded recovery discovery. PostgreSQL advisory locks coordinate admission across
replicas. Ineligible sequential trials are excluded before the dispatcher batch limit.
The platform worker performs recovery; agents do not poll benchmark state. Provisioning
shares one transaction and savepoint; failures roll back the business before the trial
is marked failed. Existing platform limits still apply; there is no benchmark delivery
deadline or benchmark token budget.

Each trial gets an isolated organization, agent installations, empty initial memory,
normal business source-control defaults, a project, and copied document inputs. One goal
turn is released to the initial lead. `BenchmarkModelPolicy` applies the variant default
and role overrides when effective configuration is resolved, including later hires.
Workforce changes and unexpected reported model identifiers appear as deviations.

Assisted delivery allows human actions; approvals-only restricts mutation routes to
decisions. Unattended delivery rejects human mutation routes and human messages at the
communications service boundary. `BenchmarkHumanPolicyMiddleware` also resolves legacy
task/artifact routes by persisted ownership. Platform administrators can still change
global infrastructure; runs are not a sandbox against a malicious administrator.

The first recorded project completion after goal release ends delivery timing, even if
the project is reopened before recovery. New claims are refused after that declaration.
The worker disables schedules/installations and cancels queued/leased work; already
executing external operations may finish. Setup, delivery, evaluation, and trailing
inference have separate totals. Cancellation retains partial results and is never a
successful completion. Human messages, agent request-response messages, and non-LLM MCP
tool attempts are separate counters; they overlap semantically and are not summed into
model calls. Tool counters follow audit delivery and can lag. They do not currently
measure every approval, correction, or internal handoff.

## Evaluation and evidence

`SnapshotAsync` freezes artifact revision content/digests as of declaration and matching
source-control validation receipts with commit SHAs. It marks incomplete capture rather
than silently evaluating a truncated product. The snapshot has bounded document and
validation counts; unresolved work is included. Artifact titles and membership are read
at capture, so delivery metadata can still change between declaration and recovery.

`EvaluateAsync` runs document existence/contains checks and optionally checks recorded
source-control validation outcomes. These checks are **not an independent executable
acceptance-test run**. The optional judge sees the frozen documents and rubric without
variant names, has no tools, and records its own token usage. Invalid output or interrupted
evaluation becomes Incomplete; an uncertain provider call is not automatically repeated.
Human review is append-only, requires a rationale, and remains separate from judge scores.
The UI/export computes weighted rubric means only after every rubric criterion is scored.

CSV contains delivery, coverage, interactions, phase usage, checks, and quality scores.
JSON also exports the immutable manifest, digest, frozen evidence, and assessments.
Business efficiency responses do not expose prompts, raw request evidence, or secrets.

## Deployment and verification

`WorkEfficiencyAndBenchmarks` adds inference attribution fields, lifecycle history,
definitions, campaigns, trials, assessments, and wake records. Existing logs default to
Legacy/Unknown. The migration backfills only a verified existing TaskRun → WorkTask link;
it does not infer historical parents/projects or invent lifecycle transitions.

Targeted verification lives in `WorkEfficiencyTests`, `BenchmarkTests`,
`AnalyticsEndpointTests`, and `AgentRunnerIntegrationTests`, plus existing inference,
memory, configuration, inbox, and communications regression tests. `BenchmarkPostgresTests`
uses `CSWEET_EFFICIENCY_TEST_POSTGRES` and requires a database name starting with
`efficiency_validation`; it runs migrations, concurrent idempotent launches, 64-bit SQL
aggregation, and sequential recovery with more waiting trials than one dispatcher batch.

The broader benchmark plan still needs independent Office/toolchain acceptance-test
execution, arbitrary repository/memory seed snapshots, atomic capture of all deliverable
types at declaration, full intervention/handoff attribution, and live agent/Office
end-to-end certification. This implementation does not claim those capabilities.
