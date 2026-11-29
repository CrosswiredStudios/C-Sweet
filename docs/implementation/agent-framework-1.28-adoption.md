# Microsoft Agent Framework 1.28: upgrade and features to adopt (2026-11-28)

## Summary

Microsoft Agent Framework (MAF) has shipped a stable release every 7 to 14 days since the Harness went GA with 1.15.0 on July 22, 2026. The coding agents stayed on 1.15.0 for 13 releases because nothing watched for updates.

This pass upgrades the Engineer, Software Developer, QA, Chief of Staff and the headquarters host to 1.28.0, and adds weekly Dependabot checks to every repository. All four agents build against 1.28 and pass their full test suites. Headquarters restores and its AI project builds.

The bigger finding is that most of what would help our agents was already in 1.15 and we don't use it. The framework's evaluation APIs fit the open "Evaluation tooling" row of the [agent testing framework](agent-testing-framework.md). Its context-window compaction strategy is a better base than the Engineer's fixed 32k-token trigger.

## Progress

| # | Recommendation | Status |
|---|---|---|
| — | Upgrade to 1.28 and add Dependabot | Done (2026-11-28) |
| 2 | Budget-relative compaction in the Engineer and Software Developer | Done in Engineer 4.7.0 and Software Developer 2.6.0 (2026-11-28). Unreleased. |
| 1 | Testing-framework evaluation on MAF evaluation | Done in SDK and `CSweet.Agent.Testing` 5.47.0 (2026-11-28). Unreleased. |
| 3 | Detect structured-output support per provider | Planned: [structured output detection](structured-output-capability-detection.md) |
| 3 | Move the Director's two free-text JSON calls to `AgentModelJson` | Done in Director 0.15.6 (2026-11-28). Unreleased. |
| 4 | Telemetry for what happens between model calls | Steps 1 and 2 done in Engineer 4.7.0 and Software Developer 2.6.0 (2026-11-28). Unreleased. Steps 3 and 4 not started |
| 5 | `LoopAgent` for the continuation loop | Not started; waits for the shared engine package |
| 6 | Exploration sub-agent experiment | Not started; needs a policy decision |

## Versions

| Repository | Before | After | Status |
|---|---|---|---|
| CSweet.Agent.Engineer.VideoGame | Harness 1.15.0, Tools.Shell 1.15.0-preview | 1.28.0, 1.28.0-preview.261106.1 | Done in 4.7.0; 413 tests pass |
| CSweet.Agent.SoftwareDeveloper | Harness 1.15.0, Tools.Shell 1.15.0-preview | 1.28.0, 1.28.0-preview.261106.1 | Done in 2.6.0; 413 tests pass |
| CSweet.Agent.QA.VideoGame | Harness 1.15.0, Tools.Shell 1.15.0-preview | 1.28.0, 1.28.0-preview.261106.1 | Done in 5.10.0; 213 tests pass |
| CSweet.Agent.ChiefOfStaff | Microsoft.Agents.AI 1.13.0 | 1.28.0 | Done in 2.19.0; 246 pass, 3 live-model tests skipped |
| csweet (central packages) | Agents.AI 1.0.0; Extensions.AI and .OpenAI 10.10.0 | 1.28.0; 10.11.1 | Done. Two test projects drop their `VersionOverride="1.15.0"`. Restore passes and `CSweet.AI` builds; the full host was not compiled (see Verification) |
| CSweet.Agent.SDK | Extensions.AI 10.10.0 | 10.11.1 | Done in 5.47.0, with the evaluation work (recommendation 1) |
| CSweet.Agent.Testing | — | Agents.AI 1.28.0, Extensions.AI.OpenAI 10.11.1 | New dependencies in 5.47.0 |
| CSweet.Memory | Agents.AI.Abstractions 1.13.0, Extensions.AI.Abstractions 10.7.0 | unchanged | See below |

**Why Memory is unchanged.** It's a published library, so its pins are minimum versions. An agent that references MAF 1.28 already resolves Agents.AI.Abstractions 1.28, because NuGet picks the highest version requested. The `AIContextProvider` API that Memory implements is identical in 1.13 and 1.28. Raising the floor would mean a Memory release on its split version track with no runtime change, so raise it with the next release that has its own reason to ship. The SDK floor was raised that way, in 5.47.0.

**Extensions.AI 11.** 11.0.1 shipped on November 21. MAF 1.28 depends on 10.11.0, so stay on 10.11.x until MAF moves.

**Headquarters pins transitive versions.** `csweet/Directory.Packages.props` sets `CentralPackageTransitivePinningEnabled`. A central Extensions.AI version lower than what MAF needs causes a restore downgrade error. Always bump `Microsoft.Agents.AI` and `Microsoft.Extensions.AI*` together there. Dependabot groups them for this reason.

## Supply-chain notice (November 2026)

On November 17, unauthorized versions 1.26.1 and 1.26.2 of the Python `agent-framework` meta-package were published to PyPI with credential-stealing code. Microsoft removed them and has taken the `microsoft/agent-framework` GitHub repository offline until it's confirmed safe ([announcement](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-repository-update/), November 25).

- **We are not affected.** Microsoft states the .NET packages and Semantic Kernel are not affected, and we use only .NET. NuGet 1.28.0 was published on November 6, before the incident.
- **No new .NET release has shipped since.** Expect a gap, and then a release once the repository returns.
- **Effects on us:** the GitHub release notes and the official builder skills (below) can't be reached until the repository is back.
- **Review Dependabot pull requests; don't auto-merge them.** This incident hit a package registry, not the source. Consider NuGet lock files (`RestorePackagesWithLockFile`, with locked-mode restore in CI) so a new package version can only enter through a reviewed change.

## What changed between 1.15 and 1.28

The 1.21–1.28 release notes are on GitHub and unavailable while the repository is offline. This section comes from comparing the published 1.15.0 and 1.28.0 packages' public APIs, plus the 1.16–1.20 notes and the [Agent Framework blog](https://devblogs.microsoft.com/agent-framework/). Behavior changes inside unchanged methods would not show here.

- `HarnessAgent` and `HarnessAgentOptions`: two internal overrides added; nothing removed. Every option our agents set still exists.
- New read-only `file_access_read_lines` tool: reads a numbered line range whose numbers match `file_access_grep`. The harness adds it automatically wherever file access is enabled, QA included.
- `ShellPolicy` now times out each pattern match. Our deny list is regular expressions run against model-written commands, so a backtracking pattern can no longer hang authorization.
- `DockerShellExecutorOptions.ExtraRunArgs` is renamed `UnsafeExtraRunArgs`. We use `LocalShellExecutor`, so this doesn't affect us.
- 1.18: bounded auto-approval loop, usage aggregated across looping agents (`UsageAggregator`), opt-in concurrent tool invocation.
- New since 1.15: `MultiStepOperationTimeout` (one deadline across several steps), `AgentSessionStore` decorators, routing chat clients.
- Compaction APIs are unchanged and still marked experimental (`MAAI001`).

## Engineer and Software Developer changes

Both are in the unreleased 4.7.0 / 2.6.0, together with the timeout-diagnostics fix that was prepared as 4.6.4 / 2.5.4 and the compaction change (recommendation 2):

- Harness 1.28.0 and Tools.Shell 1.28.0-preview.261106.1.
- `DevelopmentWorkflow` counts `file_access_read_lines` as inspection. Without this, a line-range read before the plan is recorded is refused with "No edit/command ran. First call record_execution_plan". The new test `Line_range_reads_are_inspection_before_a_plan` fails with exactly that refusal when the fix is removed.
- `WorkspaceProgress` labels it "Read file lines".
- The README version, which still said 4.6.3 / 2.5.3, now matches.

## How we use the framework today

| Agent | Agent type | Harness features | Compaction |
|---|---|---|---|
| Engineer / Software Developer | `HarnessAgent` | File tools and one shell tool. Agent modes, skills, file memory, web search and tool auto-approval are off. Own plan tool (`record_execution_plan`) and middleware via `AsBuilder().Use`. | Before 4.7.0 / 2.6.0: own `ToolOutputCompactionStrategy`, triggered at 32k tokens whatever the window, compacting to 20k and cutting older tool output over 1 KB to about 940 characters, with assistant turns and tool-call IDs kept for thinking-mode providers. Since then: two stages tied to the input budget (recommendation 2). |
| QA | `HarnessAgent` | Read-only file tools and shell. Same features off. | Framework `ToolResultCompactionStrategy` at the full input budget, with a custom formatter. |
| Chief of Staff | `ChatClientAgent` | Memory via `AIContextProviders` | None |
| Producer, Director, Technical Director, Creative Director | Direct chat calls through the SDK | — | — |

## Recommendations

### 1. Build the testing framework's evaluation on MAF evaluation (high)

The open "Evaluation tooling" row needs a separately configured judge, plain-language criteria, repeated trials and cached verdicts. `Microsoft.Agents.AI` already ships most of that. The harness agents already pull it in; `CSweet.Agent.Testing` would add one package reference.

- **Expected tool calls:** `LocalEvaluator` with `EvalChecks.ToolCalledCheck` and `EvalChecks.ToolCallArgsMatch` (built from `ExpectedToolCall`) checks "did the Producer make the anticipated call" without a model.
- **Plain-language criteria:** a custom Microsoft.Extensions.AI.Evaluation `IEvaluator` for "this reply covers criterion X, quoting its evidence", given its own judge chat configuration; the quoting rule from the plan fits there. The framework runs such evaluators through its `AIAgent.EvaluateAsync` overloads that take an `IEvaluator` and a `ChatConfiguration`. (`MeaiEvaluatorAdapter`, mentioned in an earlier version of this doc, is internal in 1.28.)
- **Live-run capture:** `AgentEvaluationExtensions.EvaluateAsync` also scores existing responses without re-running the agent, so captured live runs can be judged directly.
- **Repeated trials and caching:** Microsoft.Extensions.AI.Evaluation.Reporting provides iterations, response caching and reports.
- **Custom checks:** `FunctionEvaluator.Create` turns any function over the response or `EvalItem` into an evaluator. Microsoft's harness sample uses it with `LocalEvaluator`.

Keep the deterministic state assertions first, as the plan says. Use these for the model-judgment layer instead of building a judge from scratch. Microsoft's guidance for harness agents is to run evals on every change to instructions, tools or skills. That's a good rule for the CI job the plan describes.

**Implemented 2026-11-28** in `CSweet.Agent.SDK` and `CSweet.Agent.Testing` 5.47.0 (not released). Usage is documented in the SDK's `docs/testing-and-release.md`, "Evaluating agent behavior".

- **The call journal comes first.** The plan's "journal of attempted calls, accepted effects, progress and rejections" didn't exist; the runtime only recorded progress and collaboration starts. `AgentTestRuntime.Calls` now records every capability call in order, with its arguments and either the result or the error, including unregistered capabilities and failing fixtures.
- **`AgentEvaluation.ToEvalItem`** turns the journal into a framework `EvalItem`, one tool call per capability call, so `LocalEvaluator` with `EvalChecks.ToolCalledCheck` and `ToolCallArgsMatch` checks expected platform calls without a model.
  - The framework compares argument values with `object.Equals`, after converting JSON numbers to `double`. So an expected `3` would never match.
  - `AgentEvaluation.Expect` therefore puts expected and recorded arguments through the same conversion: numbers become `int`, `long` or `double`, and nested values compare as JSON text.
- **`CriterionEvaluator`** judges plain-language criteria with a separately configured judge, built on the SDK's `AgentModelJson` loop.
  - Every quote is verified against the reply. A fabricated quote goes back to the judge once with the exact problem, then counts as a judge error.
  - Each criterion's outcome is `met`, `not-met`, `not-addressed` (the plan's "missing-evidence result for an omission") or `judge-error`.
  - Judge requests use prompt-only JSON, so a DeepSeek judge works.
  - The prompt carries an evaluator version, so caching from Microsoft.Extensions.AI.Evaluation.Reporting reuses a verdict only while the reply, criteria, version and judge settings are unchanged. That covers the plan's verdict cache without new code.
- **`TestModelEndpoint`** configures the model under test (`CSWEET_TEST_MODEL_*`) and the judge (`CSWEET_JUDGE_MODEL_*`) independently by URL, model, key reference, temperature and output budget. The existing `CSWEET_REVIEW_MODEL_*` variables work too.
- **`EvaluationTrials`** repeats live trials from fresh state and reports passes, behavioral failures, provider errors and judge errors separately.
- **The SDK moves to Microsoft.Extensions.AI 10.11.1,** the floor deferred earlier in this doc. One documentation cref became ambiguous with the new overload and was made explicit.
- **Verification:**
  - Seven new tests: journal order and errors; framework checks for matching, differing and nested arguments; judge outcomes; fabricated-quote correction and judge error; running the judge through `AIAgent.EvaluateAsync`; trial classification; and environment configuration with a key reference.
  - The full SDK suite passes (989 tests). Both packages pack as 5.47.0 with the expected dependencies.
  - The template verification script (`scripts/verify-authoring-template.ps1`) was not run; it needs PowerShell.
- **Not done:**
  - The agents still pin SDK 5.46.1, since they don't use these APIs, and pinning an unpublished version would block their release builds.
  - csweet's `CSweet.Agent.Testing` pin should move to 5.47.0 once it's published, before workflow tests use evaluation.
  - No scenario uses the judge yet. The existing live-model checks (Victor's stack decision and the reviewer's local-model check in the testing framework plan) are natural first users.

### 2. Make the Engineer's compaction trigger relative to the context budget (high)

The fixed 32k trigger fires at a quarter of the default 128k input budget. Older file reads are then cut to about 940 characters, so the model re-reads files and spends turns. When the window does overflow, the harness throws away the whole session and starts over.

The framework's `ContextWindowCompactionStrategy` evicts tool output at 50% of the input budget (`maxContextWindowTokens - maxOutputTokens`) and truncates the oldest groups at 80%.

- Keep our reasoning-preserving shortening as the first stage, because the framework's collapsing strategy drops the assistant turns that thinking-mode providers check. Trigger it at a fraction of the budget instead of `Math.Clamp(budget, 1, 32_000)`.
- Wrap it in a `PipelineCompactionStrategy` with `TruncationCompactionStrategy` last, so overflow trims old history instead of forcing a fresh session.
- If the 32k cap exists to keep small local models' prompts short, make it a per-model setting rather than a hard ceiling.
- Teach the prompt to grep, then read only the matching lines with `file_access_read_lines`. That makes it cheap to re-read compacted code.

QA uses the framework's collapsing strategy. It doesn't appear to have the Engineer's thinking-mode problem, because collapsed groups contain no tool calls. A test with a DeepSeek thinking model would confirm.

**Implemented 2026-11-28** in Engineer 4.7.0 and Software Developer 2.6.0 (not released).

- **Where the 32k came from:** Engineer 4.5.3 (November 18, "coding history compacts earlier") replaced a full-budget trigger with `Math.Clamp(budget, 1, 32_000)`, alongside better handling of context overflow. Headquarters' own message limits have been off since November 6, so the cap wasn't guarding a headquarters limit. It most likely protected models whose real window is smaller than the configured one: the default is 256k context and 128k output, whatever the model supports.
- **How the framework runs it:** decompiling 1.28 shows the harness runs compaction before every model call inside the tool loop, not once per run, and applies it to stored history too. It estimates tokens as UTF-8 bytes ÷ 4 over the messages. The framework's own `TruncationCompactionStrategy` drops the oldest non-system groups, which includes the user message carrying the assignment, so it couldn't be used as-is.
- **What changed:**
  - New `ContextBudget`: the configured context window minus the output budget.
  - `DevelopmentEfficiency.ToolHistory` is now a two-stage `PipelineCompactionStrategy`, using the framework's thresholds. Older tool output is shortened above 50% of the budget, with reasoning and tool-call IDs kept. Whole older tool-call groups are dropped above 80%. Each stage stops as soon as history is back under its threshold. The assignment, system text and the two newest groups are never removed.
  - On a provider context overflow, the budget halves and the clean-session recovery may run twice instead of once. With default settings the second recovery compacts at the old 32k level, so the worst case matches the old behavior.
  - The instructions tell the model to grep, then read only the needed lines with `file_access_read_lines`.
- **Tests:** five new tests cover history staying whole below half the budget, eviction keeping the assignment and call/result pairs, budget halving down to its floor, a halved budget compacting history that fit before, and two-step overflow recovery with and without a budget. Two mutation checks confirmed the tests fail when the 32k cap is restored or the eviction stage is removed.
- **Not changed:** QA still compacts at the full input budget with no final stage. Consider the same two stages there.

### 3. Detect structured-output support and use the strongest mode each provider accepts (high)

*Corrected 2026-11-28.*

DeepSeek's API rejects `response_format: json_schema` with HTTP 400 "This response_format type is unavailable now", which broke Marcus's GDD review on `deepseek-flash`. Commit `2b45021b` (November 25) fixed that in headquarters for every agent. `PlatformLlmCapabilityHandler` now writes an agent's schema into the instructions and never sends `response_format`, and `AgentModelJson` validates and corrects the reply. Agent calls that send a schema (Director 3, Technical Director 5, Creative Director 2, QA 1, Chief of Staff 1) are therefore safe on any provider.

The cost is that no provider enforces the schema any more, including those that can: OpenAI, and local servers such as vLLM, Ollama and LM Studio that constrain decoding to the schema. Constrained decoding helps small models most, which matters for the small-model goal.

The next step is to detect each provider's support when it's connected, instead of asking the owner, and use the strongest mode it accepts. Decided 2026-11-28: detection is per provider (its default model), with no re-testing, and vision detection comes later. See [structured output detection](structured-output-capability-detection.md).

Separately, the Director had two free-text JSON calls, the semantic artifact review in `VideoGameDirectorAgent.cs` and `ProjectIdentityInference.cs`. Both moved to `AgentModelJson` in Director 0.15.6:

- Each keeps one correction. The correction now repeats the previous answer and names each problem (for example "title must be the game's name, without a document label"), instead of restating the instructions. When the correction also fails, the owner's message and the `invalid-review-evidence` finding end with the last problem.
- Project identity keeps its attempt cache, so duplicate wakes still don't restart the correction budget.
- The artifact review keeps its calendar tools (`Calendar.WithToolsAsync` plus `FunctionInvokingChatClient`, the same as `Calendar.GetResponseAsync`). Its check sends back only missing content: disposition, summary, a findings array, each finding's code and summary, and `requiredFollowUp` on blocking findings. Unknown dispositions and severities are still settled conservatively afterwards. The unused `ExtractJsonObject` was removed.
- Both send a schema. Headquarters turns it into prompt text since `2b45021b`, so this is safe on DeepSeek.

The Producer's old fence-stripping `ModelJson.cs` has no callers left and can be deleted.

### 4. Telemetry for what happens between model calls (medium)

*Revised 2026-11-28 after checking what headquarters already records.*

**Model calls are already measured.** Every model call goes through `PlatformLlmCapabilityHandler`, which writes an `AgentRunLog` row. Each row has input, output, cached and reasoning tokens, prompt size split into messages, instructions, tools and memory, provider and generation timing, status, and the work item and attempt it belongs to. `analytics/efficiency` adds these up per work item. MAF's model-call spans would duplicate that, so the earlier version of this section overstated what OpenTelemetry adds.

**The gap is inside the agent, between model calls.** For the Engineer and Software Developer, headquarters can't see:

- **Tool time.** Workspace progress events record each tool's start, outcome, exit code, category (build, test and so on) and repetition count, but not its duration or output size. Nobody can say whether an attempt's 20 minutes went to the model, to `npm install`, or to repeated test runs.
- **Long attempts.** Progress reporting stops after 500 operations (`WorkspaceProgress`). One developer attempt wrote 826 timeline events in eight minutes, so long attempts go dark exactly when they matter.
- **Compaction.** Nothing records when compaction ran, how many tokens it removed, or whether the model then re-read what was cut. The recommendation 2 change can't be tuned without this.
- **Loop phase.** The SDK already sends a sequence number per chat client, but every Engineer and Software Developer call carried the default `agent-inference` kind. Planning, intake, discussion and the implementation loop's first turn, continuations, recoveries and finalization all looked the same.
- **Cause and effect.** No record links a model call to the tool calls it requested.

MAF 1.28 already emits spans for these, with no message content: `invoke_agent`, a span per tool call, and `compaction.compact` with before and after tokens, groups and messages, the strategy, its duration, and whether it triggered.

**Agents should not export OpenTelemetry themselves.** An OTLP exporter in the agent would need network egress from the Office VM and, for any hosted collector, a credential. Both conflict with the rule that agents never hold credentials. Instead, the agent listens in-process and reports through the platform, like progress.

**Plan:**

1. **Tag model calls by phase** (Engineer and Software Developer). Pass `AgentLlmInvocationContext` with `InvocationKind` set to the phase (implementation, continuation, context-recovery, finalization) and a turn sequence number. This is agent-only; the `AgentRunLog` columns already exist.
2. **Add duration and output size to the existing workspace progress events.** These events already land in the timeline, so per-tool timing becomes visible without a headquarters change.
3. **Send a per-attempt work profile** (SDK, then headquarters). An SDK `ActivityListener` subscribes to the framework's sources and the harness counters. It condenses them into one summary per attempt, with no content and with paths and commands as digests:
   - tool calls by tool and category, with count, total and longest duration, failures and output bytes;
   - shell time by category (restore, build, test, git) and repeated commands;
   - compaction runs, with tokens before and after;
   - files read again after compaction;
   - context recoveries and continuation prompts.

   The summary goes to a new platform capability, which stores it against `AgentWorkAttemptId`. The summary isn't affected by the 500-operation cap.
4. **Show where the time went** in `analytics/efficiency`: model time, tool time by category, and the remainder, per work item. Also fix headquarters' exporter gate. `ServicesExtensions.AddOpenTelemetryExporters` exports only when `OTEL_EXPORTER_OTLP_ENDPOINT` is literally `http://plus`, so headquarters' own spans never leave the process today.

**How this improves work and efficiency:**

- **Fix what is actually slow.** Tool time by category shows whether restores, builds or test reruns dominate, so caching or workspace work targets the real cost. The node_modules copy in the ticket 65 root cause is the kind of cost this would have shown directly.
- **Tune compaction with evidence.** Compare tokens removed against files re-read afterwards, per model. Compaction also rewrites earlier history, which can break providers' prefix caching. `TokenCachedInputCount` is already recorded, so a drop in cached tokens right after a compaction would show this. This is a hypothesis to measure, not a known effect.
- **Catch waste early.** The same failing build three times, or the same file read four times, show up in one summary instead of hundreds of timeline events. A later step could let the harness react to its own counters. That changes behavior, so test it first.
- **Make A/B testing possible.** `EvaluationTrials` can record each trial's model calls, tokens, tool time and compactions. That gives the deduplication and prompt experiments, compaction thresholds and model comparisons a cost measure next to the pass rate. For example: tokens per passing trial, or a release check that fails when cost rises without a quality gain.
- **Choose models for small hardware.** Turns, recoveries and tool failures per model show which models need more help, which matters for the small-model goal.

Message content is never captured. `OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT` stays off, and the summary carries only counts, durations and digests.

**Steps 1 and 2 implemented 2026-11-28** in Engineer 4.7.0 and Software Developer 2.6.0 (not released):

- `DevelopmentChatClientProvider.CreateAsync` takes an invocation kind and returns a `PhasedChatClient`. A platform client's kind is fixed when it's created, and the harness keeps one client for the whole run, so the router keeps one platform client per kind and sends each call through the one for the current phase.
- `RunImplementationAsync` sets the phase before each turn through an `AsyncLocal` (`ModelCallPhase`), so the harness API didn't change. Turns are tagged `development-implementation`, `-continuation`, `-finalization`, `-repair`, `-context-recovery`, `-progress-recovery` or `-transport-recovery`. Other callers are tagged `development-planning`, `development-intake`, `project-intake`, `production-estimate`, `ticket-discussion` or `artifact-delivery`. Each kind keeps its own sequence counter; `StartedAt` orders calls across kinds.
- Workspace progress events for completed commands and file tools carry `durationMs` and `outputCharacters`, and the message names the duration ("Tests succeeded (exit 0) in 12.3 s").
- Tests: 11 new in each repo, covering routing and client reuse, the phase not leaking to the caller, retry after a failed client creation, implementation turns tagged in order, a caller-named repair run, and duration and output size in progress events. A mutation check confirmed the turn-tagging test fails when the harness stops setting the phase.

### 5. `LoopAgent` for the continuation loop, during the de-duplication (low to medium)

`GameEngineerHarness.RunImplementationAsync` hand-builds "if `.csweet/outcome.json` is missing, prompt again" with a finalization prompt. `LoopAgent` with a `DelegateLoopEvaluator` that checks the outcome file, `MaxIterations`, `FreshContextPerIteration` and `SessionCreatedCallback` covers that branch. Usage is aggregated across iterations. The transport, context and progress recovery stays ours. Do this when the Engineer and Software Developer engine moves into one shared package, so it's changed once.

### 6. An exploration sub-agent, as a test-only experiment (low)

`BackgroundAgentsProvider` lets an agent hand a read-only exploration task to a child agent with its own context and get a summary back. That would keep long code exploration out of the main context. The Engineer's and Software Developer's `AGENTS.md` keep background agents disabled, so treat this as a policy decision. Measure it in the testing framework before enabling it.

### Not recommended now

- **`TodoProvider` and `AgentModeProvider`:** our plan is persisted to operating state and drives the controller's checks. `TodoProvider`'s default instructions also tell the agent to ask the user clarifying questions, which is wrong for unattended work.
- **`ToolApprovalAgent` rules:** our agents run unattended with approvals off; the shell policy and the Office are the boundary.
- **`AgentSessionStore`:** we deliberately resume from the retained workspace, not a transcript.
- **`Microsoft.Agents.AI.Workflows`:** the work orchestrator already owns transitions.
- **Hyperlight / CodeAct:** still preview, installed with `--pre`. Microsoft notes that `LocalCodeAct` is not itself a sandbox. Revisit when it's stable, since it could cut tool round trips.
- **AG-UI (.NET public preview):** streams agent progress, tool activity and approvals to a frontend. Headquarters already has its own live UI.
- **Resilient background execution and workflow checkpoints:** these resume interrupted Responses-hosted work. Our agents already resume from retained workspaces and operating state.

### For the team: Microsoft's builder skills

Microsoft publishes Agent Framework "builder skills" for coding agents that support the Agent Skills format: guidance on `AIAgent`, Microsoft.Extensions.AI, packages, dependency injection and hosting. Once the repository is back, install the .NET one for whoever builds agents with Claude Code or Codex, pinned to a commit:

`npx skills add microsoft/agent-framework --skill agent-framework-builder-dotnet`

### Security note on shell and file access

Microsoft's production guidance calls broad shell or file access in shared or hosted environments "a serious security risk," even with a deny list. That matches our model: the certified per-assignment VM and the Office relay are the boundary, and the shell deny list is defense in depth. Keep it that way in the managed hosting design: isolate tenants at the VM level, never with the deny list alone.

## Keeping current

Each of the 13 repositories now has `.github/dependabot.yml`. It checks NuGet every Monday and groups `Microsoft.Agents.AI*` and `Microsoft.Extensions.AI*` into one pull request. Other packages get minor and patch updates in a second group. `CSweet.*` packages are ignored because the cross-repository release process owns those pins. Repositories with central package management are scanned from the root; the others from `src/*` and `tests/*`.

Two other sources to watch, since GitHub release notes may be unavailable: the [Agent Framework blog](https://devblogs.microsoft.com/agent-framework/) for features and incidents, and the NuGet package pages.

When a framework pull request arrives, check this list before merging:

- Compare the public API of the old and new packages; a removed member we use fails the build.
- Read the release notes for compaction, file-access, shell and harness changes.
- Keep `Microsoft.Agents.AI*` and `Microsoft.Extensions.AI*` moving together in headquarters.
- Bump the agent version and write release notes as usual.

## Verification (2026-11-28)

Each agent was built from its local commit plus these working-copy changes, with the .NET 10.0.404 SDK.

| Repository | Result |
|---|---|
| Engineer 4.7.0 | Builds with one existing warning (CS0649 in `ComputeChatTests`); 424/424 tests pass after the telemetry steps (413 before); `--self-test` passed before them |
| Software Developer 2.6.0 | Builds with the same existing warning; 424/424 tests pass after the telemetry steps (413 before); `--self-test` passed before them |
| QA 5.10.0 | Build clean; 213/213 tests pass; `--self-test` passes |
| Chief of Staff 2.19.0 | Build clean; 246 pass, 3 skipped (live-model tests that need an endpoint) |
| SDK and Testing 5.47.0 | Build clean; 989/989 tests pass; both packages pack as 5.47.0 |
| Director 0.15.6 | Builds against SDK 5.46.1; 467 pass, 1 existing skip. 11 new tests cover correction messages, exhaustion and the review check |
| csweet | `CSweet.Api` restores with transitive pinning and resolves Extensions.AI and .OpenAI 10.11.1 (OpenAI 2.14.0). `CSweet.AI` builds. `CSweet.Infrastructure` was not compiled: the compiler ran out of memory in the build sandbox. Build headquarters and run `CSweet.GameRoleWorkflow.Tests` and `CSweet.DeliveryWorkflow.Tests` locally, since both compile the agent sources |
