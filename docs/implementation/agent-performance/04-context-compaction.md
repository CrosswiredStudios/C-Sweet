# 4 · Preserve assignment context during long work

[Plan](README.md) · [Measurement baseline](03-execution-telemetry.md) · [Next phase](05-concurrent-reads.md)

**Pilot.** Start with Game QA because it has an evidence journal and a measurable full-budget
trigger. Keep the current developer pipeline as a comparison. Treat a policy as successful only
when the agent can still justify the outcome on the exact assigned revision.

## C1 · Characterize each workload

| Workload | Current implementation | First change to test |
|---|---|---|
| Game QA | `GameQaHarness.CreateOptions` uses `ToolResultCompactionStrategy` at the full context minus output budget, preserving four recent groups. `GameQaJournal` pages retained observations | Start earlier. Preserve criterion-to-observation references for outstanding findings |
| Adrian and Daniel | `DevelopmentEfficiency.ToolHistory` composes `CompletedExchangeStrategy`, tool output shortening and whole-group eviction. `ContextBudget` can reduce the budget after overflow | Measure unchanged first. Tune only where re-reads or recoveries show a problem. Apply identical core changes in both repos |
| Software QA | `SoftwareQaHarness.CreateOptions` sets window and output limits. No explicit role-specific compaction strategy | Add revision-bound retrieval for necessary evidence before evicting it. Keep validation read-only and verify write tools are disabled |
| Software Architect | `ArchitectureDesignHarness`, `ArchitectureSupportHarness` and `IncrementalArchitectureHarness` use separate read and planning contexts | Protect commitments, decisions, dependencies and unresolved design questions. Reduce superseded board and roster snapshots |
| Other employees | Short-lived chat, direct SDK inference or third-party runtime | Measure overflows first. Expose optional budget and evidence guidance. Do not force Harness adoption or alter another agent's transcript |

Build synthetic small, medium and long histories from authorized test data. Cover a short control,
large file reads, repeated builds, a changed source revision, conflicting observations, late human
direction and a long review with a blocker near the start. Record the effective provider, model,
input/output limits, tool definitions, profile, prompt version and policy. Preserve a serial control.

## C2 · Implement staged compaction in the agent

Use the [MAF compaction strategies](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/compaction)
behind one adapter per execution core. Isolate experimental API usage in the existing options or
strategy files. The agent profile decides what remains important. Headquarters supplies authorized
facts, model limits and existing recovery contracts.

1. **Compute the real input budget.** Resolve the selected model on each route change. Use the
   smaller verified provider and configured window when both are known. Reserve the effective
   maximum output and any fixed prompt/tool overhead excluded by the token estimator exactly
   once. Leave a measured safety margin for estimation error. Reject invalid configurations
   before a call. Record unknown capacity and retain a conservative configured fallback.
2. **Protect the assignment.** Preserve system and user requirements, current revision and
   exclusions, human decisions, unresolved criteria, latest verified checkpoint, remaining
   attempts, active plan and unpaired tool calls. Keep the newest exchanges intact. Any
   protocol-required reasoning associated with an active call stays on the provider path only.
   Never export private reasoning as an observation.
3. **Reduce redundant results.** Begin the QA experiment at 50% of usable input. Clip large
   completed outputs or collapse identical inspections. Keep the operation, outcome, revision,
   important diagnostic, evidence locator and whether content was truncated. Preserve call IDs
   and valid assistant/result boundaries. Do not convert error evidence into an apparent pass.
4. **Evict older exchanges.** At 80%, remove the oldest complete eligible groups to a proposed
   65% target. Never split a parallel tool group or evict the only copy of a required fact.
   Keep a bounded index of unresolved evidence. Expensive model-generated summaries are outside
   the first pilot. Recalculate the included size and stop if no safe progress is possible.
5. **Retrieve narrowly.** Prefer symbol search and line ranges over whole-file reads. Reuse only
   within the same authorized assignment, revision, normalized range and unchanged workspace.
   Invalidate on edits, generated outputs, external changes, reassignment, lost access or uncertain
   freshness. Keep mandatory revalidation. Count a necessary recheck separately from an identical
   repeated observation.
6. **Recover safely.** If protected material alone exceeds capacity, use the role's bounded
   context recovery or surface the specific capacity issue to the responsible owner. Preserve
   checkpoints, retry counts and the submitted candidate. Do not silently truncate the brief,
   raise a model limit, reset the loop or publish from an incomplete session.

Example — with 64,000 context tokens, 16,000 reserved for output and 4,000 for otherwise
uncounted overhead and margin, input history has 44,000 tokens. The proposed QA thresholds
are 22,000 and 35,200, with an eviction target of 28,600. Recalculate the thresholds for
each model and verify them against real usage.

### Recovery by role

- For Game QA connect each retained reference to `GameQaJournal.Identity`, observation index
  and page via `CreateReadTool`. Its index is bounded. Test discarded entries, missing pages,
  changed commit and changed evidence scope. If retrieval cannot be proved, repeat a permitted
  observation within budget or report missing evidence. Never reuse an earlier approval.
- For developers preserve `DevelopmentWorkflow.ResumeContext`, existing plan and validation
  receipts and `GameEngineerHarness` / `SoftwareDeveloperHarness` overflow limits. The current
  budget can halve down to its floor. Never expand a smaller configured budget to that floor.
  Recompute the current source fingerprint before trusting historical checks.
- For a restart or upgrade, create a fresh host over retained authorized state. Reattach to the
  original work, check the current lease and workspace, restore compact decision references,
  and replay the original delivery. An obsolete reference cannot reinstate an old permission.

## C3 · Prove equivalent work with lower overhead

| Check | Evidence required |
|---|---|
| Strategy tests | Extend `ModelCapacityTests` and both `DevelopmentEfficiencyTests`. Exercise just below/at/above each threshold, no-op repeats, mixed tool results, oversized protected input, estimator error and cancellation |
| Agent harness | Trigger the production callback with an early failed criterion, force compaction, retrieve its evidence and issue the correct review. Verify the receiver's next effect. Replay after restart and assert one accepted report for the right revision |
| Developer parity | Extend both `HarnessExecutionTests` and progress tests. Verify the initial assignment, plan, checkpoint, prior decision, bounded retries and single publication. Run the parity script |
| Live comparison | Run the real QA and implementation prompts with at least one small-window and one larger-window configuration, including a thinking-mode provider when available. Verify provider protocol, emitted action, evidence and downstream state |
| Efficiency | Compare matched total input tokens, cache share, time, cost, rereads after eviction, overflows, checkpoint recoveries and requests for human help. Include failed attempts and any retrieval overhead |

Proposed rollout gate — zero broken hard invariants, no lost or fabricated evidence, no new
approval or duplicate effect, and no observed increase in overflow or human intervention on the
matched pilot. Target at least 10% lower median input tokens per accepted long assignment or fewer
verified context failures without higher total cost. Report uncertainty and short-task regressions.
Do not broaden rollout on an inconclusive result. Version the policy per agent and model, canary
one workload at a time, and restore the previous policy at a safe boundary on regression.
