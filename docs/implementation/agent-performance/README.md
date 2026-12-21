# Agent evaluation and execution improvements

**Proposed implementation plan · December 20, 2026**

Start with the testing harness. Use its verified examples to build advisory employee reviews in
Headquarters. Measure execution before changing how agents manage context or run tools.
This series describes future work. Names for new types, routes and thresholds are proposals.

## What should improve

A developer should be able to answer “Did this change make the agent better on the same assignment?”
A business owner should be able to answer “What happened on this employee's work, what evidence
supports that conclusion, and where did the time and money go?” A review can recommend an
investigation. It cannot change a task, approval, employee, prompt, model or budget.

| Order | Deliverable | Primary owner | Decision before proceeding |
|---|---|---|---|
| 1 | [Testing harness and release comparisons](01-testing-harness.md) | SDK and workflow test maintainers | Can the harness detect a real regression, reject a fabricated verdict and distinguish an outage from poor work? |
| 2 | [Live employee reviews in Headquarters](02-headquarters-reviews.md) | Headquarters analytics, work management and UI | Can an authorized human verify one real assessment, correct it and see the same outcome after restart? |
| 3 | [Execution telemetry and costs](03-execution-telemetry.md) | SDK runtime, broker and analytics | Can we explain an attempt's costs and elapsed time without collecting contents or counting overlapping work twice? |
| 4 | [Context compaction](04-context-compaction.md) | Agent maintainers | Can the agent finish the same long assignment with less history while preserving evidence and decisions? |
| 5 | [Concurrent reads](05-concurrent-reads.md) | Agent and tool maintainers | Does a bounded read-only batch improve elapsed time without changing accepted effects? |

The first two phases can ship on the current dependency set. Phase 2 starts with existing platform
receipts. New agent instrumentation stays optional. Establish a serial baseline before either
execution experiment, measure compaction alone, then hold its policy fixed while testing concurrency.
A failed optimization must leave both evaluation systems usable.

**First pull request.** In `CSweet.GameRoleWorkflow.Tests`, extend the two existing
`Recovered_story_admission_wakes_the_same_task_and_leases_once_after_restart` cases with
an evaluation of the actual platform calls and the resulting lease. Use the already pinned
Testing package. Add a negative control that makes the expected call but produces no lease.
The control passes only when the evaluator detects the missing effect. This establishes the
baseline before any production or dependency change.

## Boundaries

- Preserve [agent interoperability](../agent-interoperability.md). A third-party employee can reply
  in natural language, use a different runtime and omit all optional instrumentation. Only require
  formats the original public assignment explicitly specified. Never grade SDK adoption, prose style,
  prompt wording or the order of interchangeable tools.
- C-Sweet owns authorization, work state, recorded decisions, budgets and accepted effects. An
  agent owns its reasoning and implementation. A test fixture can impose a scenario-specific invariant.
  Headquarters cannot turn that fixture into a company-wide rule.
- Run tests in disposable state. Live reviews read completed work asynchronously. Neither path
  replays a production command, rewrites a stored record to simulate progress or makes a judge an
  approver. Keep agent-to-agent communication unchanged. Native structured generation is outside
  this plan.
- Keep three contexts distinct. The harness exercises code in isolation. [Business benchmarks](../features/work-efficiency-and-benchmarks.md)
  create actual trial businesses. Employee reviews observe existing businesses. Label and separate
  their evidence, costs, permissions and reports.
- Use the same versioned definitions for evidence, missing data and verdicts. Keep the public
  SDK free of evaluation requirements and keep test hosts, fixtures and test credentials out of
  Headquarters production assemblies.

## Follow one incident through the plan

In the [December 20 Glimmer Games review](../run-reviews/README.md), an author could not read an
assigned source. After recovery, a reviewer returned two drafts for layout inconsistencies and
accepted the third. A single failure percentage would hide the distinction.

1. Build a synthetic fixture with an access denial, one recovery, two distinct returns and an
   accepted revision. Verify the exact assignment and the receiver's response after redelivery.
2. The live view attributes the denial to access, shows the author's three submissions and links
   each review to its revision. An appropriate return can be good reviewing. Investigate the
   inconsistent content separately from time spent waiting for permission.
3. Measure the reads in each assignment. Reopening the authoritative sources after reassignment
   can be necessary. Only count a repeat against the same revision, range and purpose within a
   comparable attempt. Test changes on a fresh fixture, then inspect new authorized observations.

## Delivery sequence and controls

| Change set | Scope | Safe stop or rollback |
|---|---|---|
| H1–H3 | Deterministic scenarios, independently configured live judgment, comparison artifacts | Keep deterministic tests required. Disable the live job independently. |
| R1–R2 | Versioned rubric and evidence rules, transactional capture and facts-only review | Stop new capture per company. Retain authorized history under retention policy. |
| R3–R5 | Employee view, optional calibrated judge, correction and incident feedback | Stop judge dispatch before further sends. Facts and human annotations remain separate. |
| U | Isolated Microsoft Agent Framework (MAF) dependency migration | Compare to H3 before rollout. Keep the current published versions available. |
| T1–T3 | Host accepts optional measurements, then SDK and agents emit them, then analytics displays them | Disable reporting. Missing coverage is explicit. |
| C1–C3 | QA pilot, developer comparison, wider adoption by workload | Revert policy at the next safe run boundary. Retain the workspace and retry counts. |
| P1–P3 | Serial control, bounded read experiment, opt-in rollout | Force serial dispatch on the next batch. Drain or cancel in-flight work safely. |

### How to decide whether an execution change ships

Declare the workload, success definition, primary measure, maximum spend, quality tolerance and
stop conditions before collecting live trials. Use the same starting state for each pair. Publish
failed and incomplete trials alongside timings so that faster failures cannot improve the result.
First compare the current and upgraded packages with behavior fixed. Then compare each change
with the last accepted baseline. Keep the result inconclusive when trials are too few, provider
conditions differ materially, coverage is missing or the confidence interval allows unacceptable
quality loss. Any authorization breach, duplicated effect or lost mandatory evidence stops rollout.

For each change record the owner, commit and package digests, fixture and policy versions, enabled
flags, exact tests and case counts, scripted and live judgments, skips, before/after measurements,
known limitations and rollback result. Keep the first live rollout to one opted-in business.
Record interventions separately in the [run review](../autonomous-company-runs.md) and verify
the original work reaches its next durable state once.

## U · Dependency migration on .NET 10

Capture H3 on today's packages, then test the package change by itself. Keep `net10.0`.
The proposed baseline is [MAF 1.29.0](https://www.nuget.org/packages/Microsoft.Agents.AI/1.29.0),
[Harness 1.29.0](https://www.nuget.org/packages/Microsoft.Agents.AI.Harness/1.29.0)
and [Tools.Shell](https://www.nuget.org/packages/Microsoft.Agents.AI.Tools.Shell)
`1.29.0-preview.261207.1` where already used. Recheck the exact release and dependency graph
at implementation time. Keep the preview shell decision explicit.

1. Inventory the resolved assets of every consumer. Headquarters workflow tests, Agent Testing,
   Chief of Staff, Game Engineer, Software Developer and Game QA start at 1.28. Software Architect
   and Software QA target Harness 1.15. Software Product Manager targets core 1.13. The OpenHands
   development library uses Shell 1.15 preview. Memory's abstractions floor is a separate
   compatibility decision. Do not add Harness to direct SDK clients for uniformity.
2. In `Directory.Packages.props` account for transitive pinning. Align Extensions.AI and its
   OpenAI adapter with the selected graph. MAF 1.29 requires Extensions.AI 11.0.1 or later on
   .NET 10. Check logging abstractions, evaluation, dependency injection and provider adapters.
   Restore with package-only references and review changes in `project.assets.json`.
3. Apply the [shell migration](https://github.com/microsoft/agent-framework/releases/tag/dotnet-1.29.0)
   to both developer harnesses, both QA harnesses and OpenHands `DevelopmentShell`. Remove
   `ConfineWorkingDirectory = true` to retain default reset. Verify absolute paths for configured
   executables, PATH hygiene, working-directory reset, denied commands, output caps, timeout,
   cancellation and the existing Office isolation boundary on supported workers.
4. Test mixed versions, then published-package consumers. Include Memory context providers,
   streaming, tool invocation, provider adapters and experimental compaction APIs. Compare the
   same harness fixtures before enabling behavior changes. Do not combine this migration with
   a new model or a new compaction policy.

## Release checklist for all phases

- Use [the testing guide](../agent-testing-framework.md) for `Category=AgentHarness` scenarios.
  Every flow change starts at the public callback, checks the next durable effect and exercises
  model judgment through production prompts where applicable. Report skipped live coverage.
- Keep Adrian and Daniel's execution cores and regression tests aligned. Run
  `./scripts/Test-DeveloperAgentCoreParity.ps1` from Headquarters and test both repositories.
  Keep role profiles and versions independent.
- The active SDK checkout is `../CSweet.Agent.Sdk`. Resolve the configured SDK root on other
  machines. Follow each repository's version rules, update templates, samples, tests and consumer
  pins, build, test, pack and inspect each changed package's metadata. Verify package-only
  restores with sibling references disabled. Publish dependencies before their consumers.
- For every changed agent, synchronize its version before writing `releases/<version>.md` from
  the final `csweet-plugin.json`. Test and package each. Use published releases and Installed
  Agents for upgrade and rollback. Preserve retained state, leases, approved artifacts and
  explicit decisions. Leave local Debug startup to the owner in Visual Studio.
