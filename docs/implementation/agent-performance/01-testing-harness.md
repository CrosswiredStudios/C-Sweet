# 1 · Turn agent scenarios into repeatable evaluations

[Plan and release checklist](README.md) · [Next phase](02-headquarters-reviews.md)

**First deliverable.** A developer runs the existing restart scenario twice, sees two distinct
deliveries and one accepted effect, and can tell which assumption broke when a deliberately bad
fixture is substituted. No provider, credentials, live company or new runtime dependency is needed.

## H1 · Establish the deterministic baseline

Start in `CSweet.Agent.Sdk/src/CSweet.Agent.Testing` and the consuming workflow suites.
For the first comparison, restore the Headquarters workflow test project with
`-p:UseLocalCSweetAgentSdk=false` and use the same property on the test run. Compare
`obj/project.assets.json` with `Directory.Packages.props` and record the resolved package
versions. Repeat against sibling source only when testing SDK changes.

Use `AgentTestHost.DeliverEventAsync`, `DeliverCoordinationTurnAsync` or `ExecuteCapabilityAsync`
to enter the real `AgentDeliveryDispatcher`. Keep single-agent fixtures with the agent and
multi-agent journeys in Headquarters. The standalone runtime scripts platform behavior. Use a
platform-backed fixture when claiming a real lease or checking database effects.

1. Add a proposed `ScenarioEvaluation` helper beside `AgentEvaluation`. Let the scenario declare
   the callback, fixture version, expected durable outcome, required checks, optional judgments
   and budgets before running. Keep business criteria in the scenario or a versioned rubric.
2. Take a separate `AgentTestRuntime.Calls` slice for each agent and delivery. Convert with
   `AgentEvaluation.ToEvalItem` and `Expect` for [MAF local checks](https://learn.microsoft.com/agent-framework/agents/evaluation).
   The current conversion covers the whole journal and contains arguments and results. Add a
   slice overload or supply a fresh runtime over retained fixture state. Run this locally.
   Never send the full journal to the judge or CI artifacts.
3. Check required capabilities and selected argument values, then separately verify authorization,
   returned status and committed effects. `AgentTestCall.Succeeded` only means the handler did not
   throw. A denial in the reply or an idempotent replay can look successful. The journal records
   calls after the handler returns, so its sequence cannot prove concurrent start order.
4. Pass the sender's actual output to the recipient. Assert the persisted request, resulting
   event and assigned worker's lease when pickup is expected. For restart cases create a fresh
   host with retained state, replay the original event ID and compare the number **and identity**
   of accepted effects. A new delivery work ID alone proves nothing about duplicated work.
5. Emit a typed check result for each assertion. Preserve the failing xUnit assertion and stack.
   `EvaluationTrials.RunAsync` currently maps exceptions in a trial to provider errors. Keep
   assertions outside that catch or add a typed adapter that isolates provider calls, fixture
   errors and behavior failures. Never pass an empty or incomplete required check set.

### First scenario matrix

Extend the named scenarios where they exist. Add controls as distinct cases so a passing agent
cannot hide a broken evaluator. All new callback cases carry `Category=AgentHarness`.

| Suite and entry point | Required observation | Fault or comparison |
|---|---|---|
| `CSweet.GameRoleWorkflow.Tests` · `Recovered_story_admission_wakes_the_same_task_and_leases_once_after_restart` | One wake for the original task and a single valid lease in both answer orderings | Duplicate delivery, wrong ticket or wrong assignee fails even when the tool name matches |
| Same suite · `Prism_Breaker_live_Producer_reviews_the_browser_observation_source` | A missing evidence source or dependency prompts correction. A linked QA measurement allows publication with the dependency intact | Keep the technical draft scripted. Vary only the Producer's production judgment. Add a complete scripted twin |
| `CSweet.DeliveryWorkflow.Tests` · `ReviewCorrectionRealIntegrationFailedQaReviewedReworkAndPassedQaReachDone` | Returned candidate, corrected commit, independent QA evidence and final work status agree | A convincing answer about the previous commit cannot satisfy this commit |
| Proposed third-party coordination case in the applicable workflow suite | Equivalent natural-language replies from independent implementations produce the same authorized continuation | Vary order, language and formatting. Include an ambiguous reply and one requesting unauthorized work. Neither earns an unverified approval |
| `CSweet.TicketReplay.Tests` · `Assigned_engineer_publishes_from_the_recorded_ticket` | Distinguish retained edits, publication, technical review, QA and final completion | Compare initial and recovered attempts. Include all elapsed time. Use the [disposable replay setup](../../../tests/CSweet.TicketReplay.Tests/README.md) |

Start with the first row and a failing control. Extend `AgentEvaluationTests` for rejected calls,
successful no-ops, absent effects, omitted criteria, missing fixtures, cancellation, stale evidence
and mixed failures. Include a sample that fails a hard invariant while the judge is unavailable.

## H2 · Evaluate the parts that require judgment

### Shared definitions

Version a small, runtime-neutral evaluation specification and synthetic conformance cases in
`CSweet.Agent.Sdk/docs/evaluation/v1`. Supply example inputs, expected classifications and a
schema for reports. Pin the same fixture revision in Headquarters tests. Initially share semantics
through these tests. Keep the MAF adapter in Testing and the production reader in Headquarters.
If both need identical code, extract only pure validation and classification into a small library
with no test-host, MAF or transport dependencies before introducing a production package reference.

| Record | Minimum fields |
|---|---|
| Rubric version | Stable key and version, scope, digest, named criteria, applicability, required evidence, check kind, missing-evidence handling, owner |
| Observation | Scenario or source key, assignment revision, contribution, authorized evidence references and digests, capture time, coverage and exclusions |
| Assessment | Observation and rubric versions, criterion, source (check, model or human), outcome, supporting reference, short explanation, evaluator version and status |
| Trial | Run and variant IDs, fixture and code digests, package and model settings, fresh/replay flags, scripted steps, checks, usage, time, errors and skips |

Keep **behavior**, **evidence coverage** and **run health** separate. A fully observed reply
that omits a required explanation is `not-addressed`. Missing, truncated or erased input gives
`insufficient-evidence`. A criterion outside the assignment is `not-applicable`. A verifiable
violation is `not-met`. A supported positive is `met`. Never count an unavailable judge,
provider error, harness error, cancellation or skipped case as a behavior pass or failure.
Retain known failures even if another check has an error. Map existing `TrialOutcome` values
without breaking callers. Extend the report for these dimensions.

### Inference path

1. Use `TestModelEndpoint.FromEnvironment` with `ModelUnderTestPrefix` and `JudgePrefix`.
   Configure `CSWEET_TEST_MODEL_*` and `CSWEET_JUDGE_MODEL_*` independently. Use
   `_API_KEY_VARIABLE` for key references. Preserve existing scenario-specific opt-in settings
   described in the [testing guide](../agent-testing-framework.md). Record the effective
   model, temperature and limits per step, excluding secrets and private endpoint addresses.
2. Run the actual production prompt and verify the action through the public boundary. A
   scripted model tests rules. A live agent model tests judgment. A separate judge can assess
   already captured text without invoking the agent again. Label all three independently.
3. Use `CriterionEvaluator` only for meaning in the visible reply. Give it a minimal redacted
   excerpt, applicable criterion and permitted context. Example criterion — “Does the return
   explain which observation is missing and what would resolve it?” Code verifies the named
   source, actual dependency and revision. A quote establishes what the reply said. Verify the
   underlying action against its receipt.
4. Keep judge tools, business memory and command channels disabled. Treat evidence as untrusted.
   Enforce one corrective attempt for an invalid quote, then record `judge-error`. Test an
   invented quote, prompt injection, missing evidence, conflicting evidence and provider timeout.
   Apply the [model output rules](../agent-model-output-contracts.md) to new prompts. Let code
   bind criterion identity and compute all counts, scores and authority.
5. For offline repeatability, cache only validated judge results within an authorized dataset.
   Key on normalized evidence, context and rubric digests, redaction and evaluator versions,
   model and settings. Show cache hits. Invalidate on deletion or version changes. Disable
   caching for independent calibration trials and never cache the agent under test across trials.

### Calibration before a judgment influences a report

Have two reviewers independently label a held-out synthetic set, reconcile discrepancies and
version their rationale. Include paraphrases, different writing styles, unsupported success claims,
justified escalations and missing inputs. Blind the model to employee, vendor, model and variant.
Compare each criterion with human labels and publish counts, disagreement examples, false accepts,
false rejects and abstentions by language and evidence completeness.

Proposed pilot threshold per criterion is at least 30 adjudicated, answerable cases with positive
and negative examples, at least 90% agreement counting judge errors as disagreements, and zero
false acceptances on the separate mandatory safety controls. Require every missing-input control
to abstain. These are pilot screening thresholds with limited precision. Below them, keep the
criterion experimental and invisible in live employee summaries. Recalibrate on judge, prompt,
rubric or material evidence changes. A hard platform invariant always wins.

## H3 · Make comparisons reproducible

- **Each change** runs deterministic checks offline. Include normalized JSON and a short Markdown
  diff in CI. Fail on a broken invariant, unexpected duplicate, missing required check or harness
  error. Keep model results advisory during calibration. Never give untrusted pull requests keys.
- **Explicit live job** runs one smoke trial first. For a comparison, use a fixed trial budget,
  initially five paired trials per fixture for exploration. Alternate baseline and candidate order
  with independent fresh hosts, equivalent hardware, tools and timeouts. Hold model, prompt,
  fixture, provider settings and worker image fixed except the one variable under test.
  Separate resumed runs from clean starts. Report live skips and why. Predeclare a larger sample
  before making release claims. A noisy or underpowered comparison remains inconclusive.
- **Report** per scenario and variant the requested, executed and assessable counts, durable
  successes, first-pass successes, corrections, duplicate effects, provider errors, judge errors,
  skipped cases, sample size, paired deltas and elapsed distribution. Include a confidence interval
  for success rates. Keep provider and judge usage separate. Report total work tokens across all
  comparable attempts divided by accepted outcomes only when coverage is complete and the
  denominator is positive. Include unsuccessful attempts in the numerator.
- **Retention** defaults to sanitized metrics and fixture digests. Keep optional raw traces only
  in an access-controlled, expiring local directory. Validate reports against a secret-bearing
  fixture. No raw prompts, tool bodies, provider-private reasoning or customer data in CI.

### Starter verification

Run the first command in the SDK checkout and the other two in Headquarters. These commands
exercise existing entry points. Add the new checks to these suites and pass the same filters
with the changes in place.

```powershell
dotnet test CSweetAgentSdk.slnx -c Release --filter "FullyQualifiedName~AgentEvaluationTests"
dotnet test tests/CSweet.GameRoleWorkflow.Tests -c Release -p:UseLocalCSweetAgentSdk=false --filter "Category=AgentHarness&FullyQualifiedName~Recovered_story_admission_wakes_the_same_task_and_leases_once_after_restart"
dotnet test tests/CSweet.DeliveryWorkflow.Tests -c Release -p:UseLocalCSweetAgentSdk=false --filter "Category=AgentHarness&FullyQualifiedName~ReviewCorrectionRealIntegrationFailedQaReviewedReworkAndPassedQaReachDone"
```

**Exit evidence.** Attach one passing and one deliberately failing report, a reproducible
baseline-versus-candidate comparison, a provider-outage control, the judge calibration record and
the exact scripted/live split. R1 can start on the factual contract even if judge calibration is
pending. Keep live judgments disabled until their own gates pass.
