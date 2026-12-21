# 5 · Execute independent reads concurrently

[Plan](README.md) · [Measurement baseline](03-execution-telemetry.md) · [Context policy](04-context-compaction.md)

**Pilot question.** Can two independent inspections of an immutable revision finish sooner with
the same information, permissions, call budget and downstream outcome? Keep serial execution
as the default. A model may propose several calls together. Only code can establish whether they
may overlap.

## P1 · Identify a real opportunity

Use T3 measurements to find assignments where independent reads account for meaningful elapsed
time. Count how often the production model supplies several eligible calls together. Reject a
pilot that speeds up a synthetic delay while most real calls wait for inference or human decisions.

| Candidate | Conditions |
|---|---|
| Game QA file inspection | First choice. Two non-overlapping line ranges or distinct files in one verified immutable candidate. No concurrent validation command, browser interaction or journal mutation |
| Software Architect context | Later candidate. `ArchitectureDesignHarness.CreateReadOnlyTools` exposes profile, roster and board reads. Require consistent revision semantics, independent clients and the same current grant for the batch |
| Adrian and Daniel | Later candidate. `SourceInspection.SearchAsync` already combines several symbols in one file. Compare against that baseline. Limit concurrency to distinct immutable inputs |
| Everything else | Serial unless explicitly qualified. Shell commands, builds, tests, network requests with unknown effects, calendar tools, writes, decisions, publication, lease changes and mixed batches stay serial |

Do not infer purity from a tool name, agent declaration, natural-language description or HTTP verb.
Some reads update caches, progress, journals or workflow state. Inspect these paths before assigning
a capability. Unknown third-party tools retain current behavior.

## P2 · Implement the smallest safe execution boundary

1. **Locate the invoker.** `ChatOptions.AllowMultipleToolCalls` concerns the requested model
   response. `ChatClientAgentOptions.AllowConcurrentInvocation` and the actual
   [function-invoking client](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.ai.functioninvokingchatclient.allowconcurrentinvocation?view=net-11.0-pp)
   govern execution in their respective pipelines. Verify the restored Harness path with an
   instrumented two-call test. Do not install a second invocation loop or enable concurrency
   globally on a client that can mutate state.
2. **Choose the boundary.** Use MAF's invocation option only where the complete exposed tool
   set is qualified and a limiter can wrap actual work. For the mixed QA harness, start with
   a bounded, read-only batch function over the same authorized file reader if a whole response
   cannot be classified before invocation. Scope it to a single candidate, preserving per-read
   authorization, limits, reporting and errors. Test the same function at concurrency one and two
   to isolate the speed effect from a changed tool description. Never let the model set the limit.
3. **Validate the entire batch.** Resolve server- or agent-owned tool metadata, original call
   order, immutable source identity, normalized workspace path, maximum returned bytes, grant
   scope, remaining tool count and deadline. A dependent read, unsupported operation, dynamic
   argument from another result, source change or possible side effect makes the batch ineligible.
   Use the original sequential path for valid mixed requests. Deny invalid input normally.
4. **Bound fan-out.** Start with two active reads per attempt, a bounded queue, a process-wide
   ceiling and existing platform resource limits. Reserve per-operation budget before scheduling.
   Enforce individual authorization again at dispatch. Do not share mutable database contexts,
   command runners, stream enumerators or non-thread-safe clients. No added worker leases,
   capability grants, hidden retries or quota exemptions.
5. **Separate read and commit.** Capture immutable inputs under the existing guard, execute only
   pure reads in parallel, and merge by original ordinal and call ID. Check cancellation, source
   version and current authority again before returning results. Serialize progress numbering,
   evidence journal writes, budget updates and tool history. Preserve one result or explicit
   error per requested read. Avoid holding a workflow lock across a child callback requiring it.
6. **Preserve recovery.** On deadline, revocation or lease loss cancel pending work, drain active
   reads within the remaining deadline and discard stale outputs. On a partial failure preserve
   valid, independently authorized results and expose the failed read. Never rerun a partially
   dispatched batch as a fallback. A fresh host must revalidate the original revision and grant
   before any further reads. Keep existing retry limits and effect identities.

Both developers' `DevelopmentWorkflow.InvokeAsync` hold `_gate` while updating the plan,
budget, stale-line recovery and progress. Removing that gate breaks the assumptions of the
controller. Keep those mutations serialized. If the branch needs broader lock changes, retain
serial behavior and use the QA pilot results to decide whether the extra complexity is justified.

## P3 · Verify safety and speed independently

| Proposed test | Proof |
|---|---|
| `Independent_reads_overlap_and_return_in_request_order` | Enter the public callback, use a barrier to force two active reads and finish the second first. Correct IDs, order, evidence and next review receipt. A third request never exceeds two active reads |
| `Mixed_calls_preserve_the_original_serial_order` | An inspection, state-changing operation and second inspection retain their original semantics. No speculative read after a write, no unauthorized execution or duplicate publication |
| `Revocation_fences_a_late_read` | Revoke a grant or change the revision while blocked. Release the barrier, check no stale output reaches the model, and verify the owner receives an actionable result |
| `Partial_failure_does_not_repeat_the_batch` | Inject one read failure and cancel a queued read. Verify counts, unique progress, bounded work, complete tool pairs and no hidden retry |
| `Redelivery_keeps_one_accepted_review` | Restart with retained state and the original event. The same candidate and review identity remain. Check one accepted effect and the next assigned worker's lease when relevant |

Tag these `Category=AgentHarness`. Include deterministic interleavings, repeated stress runs,
old providers returning one call, one unqualified third-party implementation and two concurrent
employees with identical filenames. Use barriers and fake clocks for correctness. Use actual
wall time only for performance trials. Extend both developer suites and the parity script's
test inventory if adding new shared test files.

**Rollout decision.** Compare matched serial and bounded variants through H3 using the production
prompt and T3 timings. Keep the candidate, tool set, model, output budget, compaction policy and
worker resources fixed. Report eligibility rate, achieved overlap, p50/p95 elapsed time, quality,
tokens, cost, errors and cancellations. As a starting target require at least 10% lower median
end-to-end duration on eligible workloads, no observed increase in cost or error rate, and no
correctness or authorization violation. Also report impact across the whole workload. Retain
serial execution where there is no demonstrated benefit. On a regression disable new parallel
batches, drain existing ones and verify continued forward progress on the same assignment.
