# 3 · Measure execution time, tokens and cost

[Plan](README.md) · [Employee reviews](02-headquarters-reviews.md) · [Next phase](04-context-compaction.md)

**Question.** When an assignment takes 20 minutes, how much was spent on inference, reading
files, running checks, waiting for authorization and repeating earlier work? Report what the
evidence supports. Measure the current behavior before tuning it.

## T1 · Establish the baseline with existing receipts

1. Extend `IWorkEfficiencyService`, `WorkEfficiencyContracts`, `WorkEfficiencyEndpoints` and
   `WorkEfficiencyPanel` using additive fields. Keep old clients and existing CSV columns working.
   Start with [current accounting](../features/work-efficiency-and-benchmarks.md), confirmed
   `WorkExecutionInterval` segments and `AgentRunLog` receipts. Distinguish direct work from
   descendant totals. Never add the two together.
2. Count each provider attempt once, including failed attempts that reached dispatch. Keep queue,
   model and generation timings distinct. Treat cached input and reasoning as subsets. Keep
   missing values, partial coverage and reported zero distinct. Use the recorded low/high USD
   estimate and price version. Never price an unpriced call as free.
3. Centralize the work-only filter for both detail and aggregate queries. Exclude benchmark
   and employee-review judging from work efficiency. Preserve those receipts in business spend
   under separate categories. Show operational failures and judge costs alongside experiment
   totals without assigning them to the employee.
4. Inspect existing developer `ModelCallPhase` tags and `WorkspaceProgress` durations and
   output characters. A timeline can stop reporting after 500 operations. Never extrapolate
   totals from that prefix. Work without SDK measurements still receives platform coverage.

Use a matched slow-tool fixture, a provider-bound fixture and a mixed fixture with a retry.
The [ticket 16 benchmark](../run-reviews/prism-break-sprint-2-ticket-16-benchmark.md) includes a
trial that spent almost the entire window awaiting inference. More parallel file reads would
have limited value there. Select optimization pilots from measured bottlenecks.

## T2 · Capture optional per-attempt measurements

Add a small SDK collector scoped to one `AgentRuntimeWorker` delivery and the equivalent
`AgentTestHost` run. Start at dispatch, finalize once on success, resource handoff, failure or
cancellation, and dispose on scope exit. Scope concurrent deliveries independently. Preserve
the same metric definitions in H3. Leave unsupported agents untouched.

| Group | Fields and source |
|---|---|
| Tool | Stable category, call count, failures, denials, cumulative and longest elapsed milliseconds, union of active intervals, output units and truncation. Separate inspect, edit, restore, build, test and other |
| Compaction | Strategy and policy version, evaluations, triggered runs, estimated tokens before/after, groups shortened/removed, elapsed time and missing observations |
| Repetition | Same read of an unchanged revision and range, repeat after compaction, repeated command against unchanged inputs, distinct evidence gained when provable |
| Recovery | Context overflow, progress, transport, repair and finalization counts, checkpoint resume, termination reason and current bounded attempt count |
| Parallelism | Batches eligible/started, serial fallback reasons, call count, peak concurrency, cumulative duration and active wall time |
| Coverage | Format version, complete/partial status, dropped groups, observed scope, clock basis, missing fields and collection overhead |

- Use monotonic time for local intervals. Combine local tool hooks with an in-process
  `ActivityListener` for MAF compaction where available. Verify actual source names and tags
  against the restored version using a forced-compaction test. If absent, wrap the strategy.
  Pick one source per measurement. Avoid double-counting the same tool at the shell, function
  and wrapper layers. Follow [MAF observability guidance](https://learn.microsoft.com/en-us/agent-framework/agents/observability).
- Keep message capture off. Use an allowlist of numeric fields and fixed categories. Never export
  prompts, paths, command strings, file contents, arguments, tool results, hidden reasoning, user
  labels or credentials. Compare inputs locally with ephemeral per-attempt keyed digests and send
  counters only. Never give agents exporter credentials or additional egress. Treat all submitted
  measurements as self-reported diagnostics.
- Bound memory and cardinality. Initial targets are a 16 KiB serialized summary, 32 categories
  and a bounded recent-read index. Coalesce overflow into totals and mark lost detail. Include
  elapsed work after progress capping. Keep character counts distinct from encoded byte counts.
  An unavailable estimate stays unknown.

### Transport and storage

Implement the receiving side first. Negotiate support in the private SDK protocol. Add an optional
versioned measurements field beside the existing completion or failure payload in
`McpAgentRuntimeClient.CompleteAsync` and `FailAsync`. Omit it for older hosts or a request near
the transport limit. Verify the Office relay and protocol schema accept it. No public tool, new
grant or agent-supplied employee ID is required.

In `McpGatewayEndpoints.CompleteWorkAsync` and `FailWorkAsync`, isolate bounded parsing from
work acceptance. Keep the summary outside `AgentWorkResult`, `AgentWorkCompletion` and
`AgentWorkInbox.CompleteCoreAsync`'s completion hash. Use an internal receipt identifying the
first authorized, committed attempt from the inbox. An early idempotent return is insufficient
to authorize a new summary. Ignore unknown or invalid optional data with a content-free diagnostic.

Persist a proposed `AttemptMeasurements` row in a separate, bounded post-commit operation.
Use the confirmed organization, installation, attempt ID and format version as a unique key.
The first accepted summary is immutable. Ignore identical duplicates and flag conflicts without
overwriting. Store measurement and any analytics refresh outbox entry atomically. A crash after
work completion can leave a gap. Show missing coverage and never redispatch the work to fill it.
A summary write failure must not turn committed success into failure. Keep task attribution
unknown if one summary crosses multiple execution focuses without verified segment bindings.

## T3 · Explain elapsed time without inventing precision

Display model time, tool activity, waiting, compaction, recovery, repeat counts, usage and
coverage under Analytics → Work efficiency, with scoped links from the employee review. Add
an attempt breakdown and compare matched package/model versions. Keep tool profiling data
behind the appropriate employee and work permissions even in an aggregate view.

- Two two-second reads overlapping by one second represent four seconds of accumulated work
  and three seconds of elapsed tool activity. Calculate interval unions before dropping individual
  timings. Compute the union across categories directly. Do not add per-category unions.
- Only calculate a remainder when model and tool intervals share a trusted, aligned time basis
  and the same covered scope. Otherwise display the series separately. Never infer a source
  of delay from the unexplained remainder.
- For each experiment report p50 and p95 where supported by the sample, sample size, active and
  end-to-end duration, tool/model ratio, re-reads, overflows, total tokens, cached share, cost
  range and accepted outcomes. Label estimates. Tokens removed from context do not directly
  equal money saved. Check later provider receipts for cache loss and repeated reads.

**Verification.** Extend `WorkEfficiencyTests`, SDK runtime and broker transport tests and both
developers' `WorkspaceProgressTests`. Exercise two overlapping attempts, 501+ operations, stale
lease, lost completion acknowledgement, same-result replay with changed metrics, malformed or
oversize input, old clients/hosts, fail path, interrupted storage and a secret canary in every
potential content field. Check PostgreSQL uniqueness and no extra business charge. Use a fake clock
for overlap arithmetic. Run a repeatable profiling load test with collection off/on, initially
targeting under 2% median overhead and no missing completions. Publish the sample and variance.
Disable reporting independently if the overhead or privacy checks fail.
