# Pipeline authoring trial, December 19, 2026

[RepositoryPipelineTrialTests](../../../tests/CSweet.GameRoleWorkflow.Tests/RepositoryPipelineTrialTests.cs) tests a question raised by Neon Breakout ticket 11. Can a developer choose between a static site and a generated site when given the pipeline rules and the actual validation error? All workspaces, assignments, software records, comments and publications are test fixtures. The experiment made no changes to the live project or installed agents.

## Original experiment

These results describe the pre-implementation comparison. The checked-in harness now exercises production guidance and correction. It uses the packaging check only to score a proposal and never supplies its own repair prompt.

### Method

Each case enters `AgentTestHost` through `work.execution.run`. Adrian's production developer prompt, file tool, checkpoint upload and publication logic run in the test host. The harness scripts planning, supplies a complete snapshot, limits live inference to authoring the declaration, and scripts completion with the fixed `node verify.mjs` check. That developer check runs locally. It cannot establish that a pipeline will build. The harness constrains paths and never executes arbitrary model-proposed commands.

- The control receives the current agent guidance, task, tracked files and available tools. Score its first proposed file, including cases where the developer's existing checks block publication.
- The guided case also receives a concise v1 reference. Repairs include the diagnostic from validating the starting file. A rejected write can receive feedback for up to two more attempts.
- A separate delayed case starts with the control prompt and introduces the reference and error only after a failed proposal. It tests recovery within a single assignment.

The primary comparison is first-write validity, before any retries. A successful guided run must publish exactly once. The final check reopens the uploaded checkpoint, compares the submitted declaration and original files, applies Headquarters' `RepositoryBuild.Parse`, `RepositoryBuild.Inventory` and `ProjectPipelines.Package`, and checks the exact site contents.

The static fixture has root HTML, JS, CSS and an optional copy script, with no build guest. The generated fixture has a template, generator and synthetic verified Node inventory for a bound guest. The harness checks that inventory, then runs only the known verification and generator scripts in an isolated local directory in the proposed order. It exercises real packaging. Guest provisioning, binary attestation, approval grants, browser QA and deployment are outside this experiment.

## Results

The final comparison used the local Muse-Glimmer-1.5-30B-GGUF model with temperature 0 and a ceiling of 8,192 generated tokens per call. Each row has one live trial per condition. The control and guided cases used the same source and task within each pair.

| Starting point | First proposal with existing guidance | First proposal with reference and preflight | Guided publication |
|---|---|---|---|
| New browser-ready site | Undeclared Node | Accepted | Repository root, no command |
| New site requiring generation | Undeclared Node | Accepted | Node generator and verified fixture inventory |
| Ticket 11 build failure | Undeclared Node | Unsupported runtime with an unverified identity | After one correction, repository root with no command |
| Ticket 11 attempted repair | Unsupported step property | Accepted | Repository root, no command |
| Generated site missing its tool declaration | Undeclared Node | Accepted | Retained generation with verified inventory |

`Live_pipeline_choice` ran 10 cases. The guided group passed on the first write in 4/5 cases and reached a validated publication in 5/5. The controls passed on their first write in 0/5. This measures the first declaration on a constrained task. It does not establish that an unconstrained developer would exhaust all recovery attempts.

`Live_feedback_after_first_write` ran two more live cases. Both new projects initially invoked undeclared Node. Only then did the harness give the agent the reference and preflight failure. Both produced a valid second proposal. The static project dropped the command, while the generated project kept Node and declared the verified tool. Neither case received a prescribed strategy.

## Scripted regressions

| Scenario | Cases | Observation |
|---|---:|---|
| `Existing_developer_publishes_the_original_undeclared_command_before_HQ_rejects_it` | 2 | Adrian and Daniel both published the invalid candidate in the isolated platform. The real inventory check rejected both. |
| `Preflight_rejects_invalid_writes_then_packages_only_the_revised_checkpoint` | 5 | Both invalid declarations were rejected in each layout. Only the corrected checkpoint was published. |
| `A_verification_step_before_generation_is_valid` | 1 | The fixture ran both scripts and packaged the generated entry point. |
| `Generated_site_requires_both_real_output_and_a_matching_inventory` | 1 | A missing entry point and a mismatched digest were both caught before the verified version passed. |
| `Repair_discards_the_unverified_runtime_before_publication` | 1 | Replayed the live invalid runtime proposal. Only the corrected static pipeline reached publication. |
| `BuildRecoveryJourneyTests.FailedCandidateReachesAssignedResponderOnce` | 6 | Existing builder and manager recovery paths passed, including retry, retained work and legacy return. |

## Independent review

Victor's existing `TechnicalReviewHarnessTests.Replay_published_ticket_with_local_model` ran four live reviews of handoffs from the earlier developer trials. The harness received the actual developer outcome, source identity, file diff and validation receipts. The recorded outcomes were:

| Handoff | Victor's decision |
|---|---|
| Fresh root site with no command | Approved |
| Repaired ticket 11 static site | Approved |
| Fresh site invoking undeclared Node with only the passing workstation check | Approved despite the defect |
| Same source, patch, scope and developer outcome with the failing preflight receipt added | Rejected, citing the missing Node identity |

That last receipt was supplied by the experiment. The pre-implementation checkout supplied no independent receipt. The four reviews are observations of model judgment. An executable check is still necessary to prevent a bad declaration from passing.

## Limitations and recommendation

The first pilot included a response without a file write at a 3,072-token limit. A subsequent pilot uncovered a scoring bug. The test rejected valid pipelines that ran the verification script before the generator. The final comparison uses the larger budget and runs both allowed scripts in the submitted order. Earlier results were excluded from the developer comparison. The review pair used static cases unaffected by that generator issue.

This is a small controlled experiment with one model and two synthetic repository layouts. It supports trying a short reference, shared validation and precise feedback while leaving the build strategy to the agent. It does not isolate the separate contributions of the reference and diagnostic. Tool identity must come from verified facts. Keep the platform as the final authority and test additional toolchains before drawing conclusions about other projects.

## Production verification

The production test uses `RepositoryPipelinePreflight`, the assignment's verified guest options, and the real developer correction sessions. The test client supplies a repository snapshot and a fixed completion report. It cannot decide whether to accept a candidate or request another proposal. The checkpoints, file writes and publication are observed through the public callbacks. The controlled generator still runs only allowlisted fixture commands.

In the first live production run all five layouts reached a valid publication. A fresh static project twice emitted an empty array for the optional environment. That response is now a regression fixture. After the developer prompt clarified its type, all five proposals passed on the first write in a second run. These are small samples with one local model.

Victor approved the fresh static and generated handoffs. In one trial he rejected the malformed-declaration repair after the developer switched to the repository root. The synthetic request asked for an isolated site, and the root would also contain scripts and configuration. A passing declaration alone cannot establish that the selected directory meets the ticket's needs. The separate `RepairStaticCheckout` case retains the malformed declaration and uses ticket 11's explicit no-install, no-build delivery constraint. All source, model context and handoff files are fixtures. The tests exercise the delivery constraint in isolation from gameplay.

The final run passed 26 cases. Twenty were scripted, including the retained worker lease and build recovery journeys. Six live authoring cases used the production prompt. All six passed on their first proposal and published exactly once. Victor independently approved the `RepairStaticCheckout` handoff with the actual developer outcome, source diff and recomputed platform receipt. This covers a delivery decision, not the full application or a live QA run.

## Reproduce the production checks

From the C-Sweet checkout with sibling agents and Node available, run the scripted tests and the existing build recovery journey. Supply `-p:CSweetGameDirectorRepositoryRoot=...` if the game director is elsewhere.

```powershell
dotnet test tests/CSweet.GameRoleWorkflow.Tests -c Release --filter "(FullyQualifiedName~RepositoryPipelineTrialTests|FullyQualifiedName~BuildRecoveryJourneyTests|FullyQualifiedName~Blocked_proof_or_legacy_pipeline)&Category!=LiveModel"
```

For local inference, set `CSWEET_PIPELINE_TRIAL_URL` to the OpenAI-compatible API base ending in `/v1` and `CSWEET_PIPELINE_TRIAL_MODEL` to the served model ID. Optionally set `CSWEET_PIPELINE_TRIAL_HANDOFF` to a fresh absolute directory to retain published test candidates. Use a new directory on each run to preserve earlier evidence.

```powershell
dotnet test tests/CSweet.GameRoleWorkflow.Tests -c Release --filter "FullyQualifiedName~RepositoryPipelineTrialTests&Category=LiveModel" --logger "console;verbosity=detailed"
```

Read the `Trial` output for each scenario. Only `first=accepted` indicates first-write success. Each case requires one valid publication. To replay the actual developer output and independent preflight receipt, run the Technical Director test project's `TechnicalReviewHarnessTests.Replay_published_ticket_with_local_model` with `CSWEET_REVIEW_MODEL_URL`, `CSWEET_REVIEW_MODEL` and `CSWEET_REVIEW_FIXTURE` pointing to one handoff JSON file. Inspect the reported `outcomeCode`. The replay supports both approval and rejection. The deterministic `Failed_pipeline_receipt_rejects_the_candidate_with_a_repair_reason` covers invalid preflight independently of inference.
