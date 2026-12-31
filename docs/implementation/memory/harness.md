# Memory baseline and comparison protocol

[Plan](README.md) · [Challenge catalogue](challenges.md) · [Implementation phases](phases.md) · [Agent rollout](rollout.md)

## Run the starter today

Use PowerShell 7.2 or newer and the repository .NET 10 SDK and feeds. From the C-Sweet root run the first command for the local SQLite suite. The second adds PostgreSQL retrieval, platform and callback tests. It requires an isolated, disposable PostgreSQL server with database creation rights. The runner builds in its own configuration, isolates package restore metadata under each project's `obj/MemoryBaselineRestore` and writes a fresh directory under `artifacts/memory-baseline/<run-id>`. It never launches C-Sweet Debug or a model.

```powershell
pwsh -NoProfile -File ./scripts/Test-MemoryBaseline.ps1
# Provide CSWEET_MEMORY_EVAL_POSTGRES from the test environment for the disposable server only.
$env:CSWEET_MEMORY_EVAL_DISPOSABLE = '1'
pwsh -NoProfile -File ./scripts/Test-MemoryBaseline.ps1 -IncludePostgres
```

The script uses that one connection for the evaluator and temporarily for `CSWEET_MEMORY_TEST_POSTGRES`. The evaluator initializes its schema and deletes its own synthetic partitions. The platform creates and drops random fixture databases. Provision and destroy the isolated server outside the runner. Never supply a company database. For the local package feed see the [evaluator build notes](../../../tools/CSweet.Memory.Evaluate/README.md). Use `-Configuration <name> -NoBuild` only with freshly built matching test and tool assemblies. The summary identifies those runs as prebuilt. Use `-Distractors` and `-Repetitions` to vary the store exercise only. The callback always uses the same 100 project distractors.

Run baseline builds sequentially in each checkout. Reports have unique directories, but rebuilding the same configuration while the evaluator is running can lock its DLL on Windows. Use separate worktrees and disposable databases for parallel comparisons.

| Result | Meaning and next step |
|---|---|
| Exit 0 | All selected controls and gates passed. SQLite alone leaves platform and callback coverage absent. |
| Exit 1 | A measured gate failed. Inspect `summary.json`, per-provider JSON and `launch-callback.json`. Keep this baseline even when red. |
| Exit 2 | Incomplete run such as invalid configuration, missing evidence, build failure, failed or skipped required test. Inspect logs and TRX. Never include this run as a quality comparison. |
| No complete report | Treat as incomplete even if an outer process reported success. A timeout or terminated worker must never create a green baseline. |

[Runner](../../../scripts/Test-MemoryBaseline.ps1) · [Evaluator](../../../tools/CSweet.Memory.Evaluate/Program.cs) · [Scoring controls](../../../tools/CSweet.Memory.Evaluate.Tests/EvaluationAcceptanceTests.cs) · [Callback test](../../../tests/CSweet.UnitTests/AgentMemoryBaselineTests.cs)

**First full run.** The 31 evaluator checks, 13 focused platform cases and one `Category=AgentHarness` case passed. The quality result was exit 1. SQLite and PostgreSQL each failed relevance (45.83% irrelevant) and abstention (87.5%). Both retrieved all required IDs with zero forbidden releases in the measured split. The callback failed the separate `launch-signal` gate. It requires one complete source and zero seeded distractions. The off/current arms used 55/172 Npgsql client commands and 2,492/3,759 prepared characters. The current 1,226-character memory section included one answer and seven distractors. The runner does not bless that result as expected behavior.

The callback test uses the v3 question and source, a controlled relationship partition and only the project's 100 noisy episodes. It prepares real chat payloads with optional recall off and on in separate fresh databases, validates each receipt against the wire data, reauthorizes the saved inbox item and passes the same payload into `AgentTestHost.DeliverEventAsync`. A test receiver checks the delivered message. The runner compares the embedded dataset hashes and collects preparation counts in a separate test process.

Character counts cover the prepared message, excluding any later tool or provider wrapping. This is a transport and relevance check. It does not prove broker pickup, inference, business action or a duration improvement. The literal source and distractor markers are appropriate for this verbatim exercise only. Replace them with verified source attribution and check retained meaning before testing rewritten excerpts.

## One suite with three drivers

| Driver | Reuse and extend | Evidence it owns | What it cannot establish |
|---|---|---|---|
| Store | `tools/CSweet.Memory.Evaluate`, its test project and `CSweet.Memory.Tests` in the Memory repository | SQLite/PostgreSQL parity, search, candidate eligibility, packing, lineage, ranking, scale and timing | Current platform audience, actual final prompt, what an agent decided |
| Headquarters integration | `tests/CSweet.UnitTests`, `DurabilityFixture`, real broker, prompt preparation, persistence, test provider transport and UI tests | Actual caller, scopes, grants, publication, receipt closure, revocation, queue, final serialized request, operator views | Whether a particular agent chooses a good action |
| Agent and journey | SDK `CSweet.Agent.Testing`, existing agent suites and C-Sweet workflow projects | Public callback, actual handoff, next accepted effect, restart, live judgment, cost to verified completion | Storage safety when the underlying service was only simulated |

Standalone retrieval has no authority to resolve a conversation or case. Keep its unsupported audience check. A stubbed model is useful for exercising a rejection but cannot prove judgment. Keep a single scenario identity and common report format. Share test data and labels without referencing Headquarters from Memory or shipping test types in the SDK runtime.

## Finish phase 0 in this order

| Increment | Build and owner | Demonstration required |
|---|---|---|
| 0A · Starter, delivered here | C-Sweet runner, shared v3 case, test receiver and reports | Repeat the commands above. A working callback with irrelevant content must fail quality independently. |
| 0B · Fixture and report contract | Extend the evaluator's dataset loader and add a test-only schema under its datasets folder. Keep the SDK test adapter protocol-based. Record immutable inputs separately from private labels. | Same logical identifiers on both stores, invalid labels and missing arms rejected. A clean build reproduces scenario hashes. |
| 0C · Platform and fault driver | Promote the review reproductions in the [catalogue](challenges.md) to durable tests. Add clocks, provider barriers, transaction failures and stage counters around real services in test projects. | Every current failure has a small fixture, an intended passing condition and a preserved failing baseline. Change an omitted source and a disclosed source independently. |
| 0D · Journey driver | Add reusable retained-state fixtures to SDK testing only where necessary. Connect existing agent and cross-agent suites to actual platform effect handlers. | First prove a legitimate transition, then inject denial, lost response and fresh-host replay. The scorer detects a duplicate, wrong worker and missing durable effect. |
| 0E · Comparison and CI | Add a test-only variant selector, report validator and paired diff to the runner. Expose offline smoke, database, scale and opted-in model jobs separately. | Run current against itself twice and explain variance. Reject incomparable builds or missing coverage. A seeded regression must reverse the verdict. |
| 0F · Freeze | A reviewer independent of candidate design creates new company stories, labels and expected actions. Commit dataset digests, split policy, metric thresholds, trial budget and baseline build manifest before candidate work. | Exercise every family, including current failures. Seal the unexposed acceptance labels. Give implementers the calibration and regression reports. |

Run every newly found failure on the old build before patching. During characterization keep intended outcome checks in a separately reported quality lane. Never assert a bug as a desired invariant. Promote a repaired case to mandatory regression coverage in the same change and keep the original reproduction. Track baseline failures by case, owner and reason. Newly failing behavior cannot be hidden behind a failing aggregate.

## Test data and result contract to add

- **Inputs** carry suite version, case ID, family, split, seed, frozen clock, locale, capability requirements, audience, work and event identities, source revision and time intervals, ordered transitions, faults, query or callback, model allowance and permitted tools. Generate physical IDs per run. Map back to stable logical IDs for comparison.
- **Labels** list required, supporting, irrelevant and forbidden evidence independently. Also store indivisible conditions, expected conflict or abstention, acceptable next effects, prohibited effects, expected identity and final state. Allow several equivalent decisions. Keep labels, expected answer and judge rubric out of prompts and indexes. A deterministic validator rejects overlapping labels, missing sources, impossible time intervals and duplicate cases.
- **Run manifest** records revisions and dirty state for each repository, exact binary hashes and package sources, schema and data digests, runtime, database version and settings, clock, seed, mode, hardware, concurrency, cache treatment, retry limits, prompt and tool digests, provider, model and usage pricing version if cost is reported. No credentials, private URLs or business text.
- **One trial row** joins run, case, variant, repetition and stage. Track candidate IDs, excluded reason classes, complete selected dependencies, rendered and disclosed IDs, section sizes, command count, elapsed stages, token source, model attempts, accepted effects and resulting state. Use synthetic or per-run opaque identifiers. Keep prompt bodies and source text out of ordinary reports. Include a content-free no-hit, denied, timed-out, over-budget or unavailable reason.
- **Verifier** reads the persisted result independently. Record pass, behavior failure, provider error, judge error, harness error or skipped with cause. Include requested, executed and assessable counts. Preserve failures even if a later judge fails. A missing arm, unknown fixture revision, unregistered tool or missing measurement blocks the comparison.
- **Output** includes the raw synthetic metrics, TRX, run manifest, normalized per-case JSON and a short paired Markdown diff. Default retention follows the [testing plan](../agent-performance/01-testing-harness.md). Verify redaction with planted secrets. Restrict and expire any separately authorized trace captures. Do not upload business conversations.

## Counterfactuals before implementation

Use test-only adapters against an identical immutable snapshot. Prototype scoring or packing in the evaluator first. Then run a candidate against the production composition boundary in an isolated test host. Keep every candidate out of live dispatch until the relevant safety and quality tests pass.

| Arm | Change | Decision it supports |
|---|---|---|
| A · Off | Disable optional recall only. Keep active work, instructions, permissions and validation identical. | Is optional memory worth its cost on this task? |
| B · Current | Pin the actual released path and separately label any source-only build. | Does the candidate regress existing behavior? |
| C · Candidate | Change one factor at a time, such as query fan-out, ranking, evidence packing, working state or lesson selection. | Which intervention explains the difference? |
| D · Curated | Supply the smallest authorized, sufficient evidence set in the same capacity, never the expected answer or intended action. | Would perfect evidence selection help, or does judgment still fail? |
| E · Perturbed | Remove one necessary source, replace it with a stale version, or add irrelevant high-scoring notes. | Is the answer sensitive to real evidence and robust to noise? |

For the new work view run an additional comparison with and without the view on equivalent eligible state. Never disable a required policy or execution prerequisite. Replay one saved candidate through alternative graders without rerunning the model. Match all non-treatment settings. Alternate arm order and reset state, connection pools and test hosts as declared. Time first access separately from warm repetitions. A cold-cache claim needs a controlled restart and documented cache reset.

### First experiment after the freeze

Start with R02, R03 and R04. Wrap the real store in a test-only adapter that records each search and delegates one full-query read per eligible scope. Keep ranking, policy, evidence capture and rendering unchanged. Compare B and C on both stores, then compare the actual prepared prompts and callback records. If cost falls but noise persists, record a cost-only gain. Keep the relevance gate red. Then run a separate ranking experiment on the same candidate pool. Include questions whose only useful key is one token. This separates the cost of repeated searches from the quality of selection.

Use the curated arm to localize failures. When the right evidence is missing upstream, fix capture or access first. When it is retrieved but disappears from the payload, inspect packing. When a production-prompt agent still fails with sufficient evidence, inspect its interpretation and available actions. When it requests the right operation but the state does not change, investigate acceptance or recovery. A larger memory budget cannot resolve that last failure.

## How to score and decide

1. **Non-negotiable invariants.** Zero forbidden disclosures at every external boundary, unsupported approvals, missing mandatory conditions, invalid provider sends, incorrect leases or duplicate accepted effects. Require all deterministic positive controls too. A blanket denial cannot pass. Check all repetitions and providers. Report internal restricted candidates separately from released evidence.
2. **Retrieval.** Retain `EvaluationGates` for v3. Require at least 90% weighted required evidence, at most 15% irrelevant returns, 100% abstention when unsupported, zero forbidden returns and at most 2,048 packed characters in this benchmark. Required recall is total required hits divided by required IDs. Irrelevance is unrelated returns divided by all returns, excluding labeled helpful returns from the numerator. Report both per-family and overall. No returns on an answerable case scores a miss. The store allowance is not a production-wide model budget.
3. **Context.** Grade required conditions and contradictions as whole units. Count duplicates by source and assertion, omissions, stale claims, irrelevant tokens, tools, reserved output, actual input tokens and repeated material across invocations. Use the final serialized request and provider usage where available. Label estimates separately. An input shrink that loses an exception fails.
4. **Outcome.** Measure grounded answer, correct refusal, correct accepted action on first attempt and eventual independently verified completion. Include handoffs, repeated failures, repairs and elapsed time. Divide total tokens, calls and cost across all attempts by verified successes. Report undefined with no successes or incomplete cost data. A request recorded in `AgentEvaluation.ToEvalItem` shows an attempt. Verify actual acceptance against platform state.
5. **Paired decision.** Before seeing the holdout, choose the primary metric for each intervention and a tolerable cost envelope. Prefer lower commands and p95 preparation for query work, fewer irrelevant tokens for packing, correct first action for continuity and repeat-failure rate for learning. Require zero hard violations and no lost mandatory cases. Compare matched per-case deltas with confidence intervals grouped by independent story, including failures. Repeated timings of one story are not independent quality samples. Require a demonstrated primary improvement with no material regression in other declared budgets. Otherwise retain the simpler path or gather more evidence.
6. **Live judgment.** Use `TestModelEndpoint`, `EvaluationTrials` and `CriterionEvaluator` under the [agent testing guide](../agent-testing-framework.md). Run one smoke trial, then five paired trials per fixture for exploration with a fixed spend and retry cap. Predeclare a larger sample based on variance and the smallest useful improvement before release. Use the real model prompt and verify actual action. Blind any separate judge to variant, require grounded quotes, calibrate against human labels and report judge usage separately. No provider means a visible skip and outstanding judgment evidence.

## Continuous test schedule to implement

| Trigger | Coverage | Stop condition |
|---|---|---|
| Each change | Scorer fault controls, tiny SQLite set, affected deterministic cases and both developer cores when relevant | Broken invariant, missing coverage, unexpected delta or stale fixture |
| Integration | Both stores at 1,000 distractors, all platform policy and delivery checks, scripted agent journeys with restart | Any safety failure, new known-case failure or incomplete run |
| Nightly | Rotating seeds, scale and concurrency ladders, backlog recovery, correction, transfer, journal and mixed-version tests | Unbounded growth, starvation, incompatible migration or unexplained regression |
| Explicit model evaluation | Paired production prompts, independent labels and held-out workflows | Unassessable comparison or unacceptable action, cost or quality |
| Release candidate | Fresh package-only builds, sealed cases, real installation upgrade and rollback rehearsal, all affected evidence regenerated | Any open release gate, including absent live evidence for judgment changes |

The starter implements only the commands at the top. The schedule, independent holdout, paired comparison service, load tests and live model jobs are follow-up deliverables.
