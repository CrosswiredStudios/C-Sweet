# P9 adoption and recovery

**Supervised only.** The [rollout plan](orchestration-refactoring-plan.md#11-migration-and-rollout) requires a real pilot and independent acceptance. The regression suite can qualify a build for further testing. It cannot enable a business, publish an agent, grant access or certify a delivery. Keep the old readers and the existing single writer until the pilot establishes which paths are safe to retire.

## What changed

| Symptom | Source of the fix | What must remain true |
| --- | --- | --- |
| A reply to a human question could be ignored until the source task finished | `WorkOrchestrator.Isolation` loads the source for the access check. `CurrentInputSource` still distinguishes a completion dependency. | The answer must match the original question, sender and source. A long answer survives restart and delivery replay. |
| The manager was notified before a repeated command timeout was classified | `WorkOrchestrator.DiagnoseTimeoutAsync` classifies the failure on first stop and when reading retained failures. | The authorized manager can grant one diagnosis on the same assignment. No automatic budget reset or invented command. |
| A corrected validator appeared to keep failing after restore | SDK `PlatformGitWorkspaceSync` excludes Python bytecode caches on capture and restore. | Preserve authored files and the existing size and path checks. A same-size edit with an unchanged timestamp must be read from source. |
| A later approval was treated as answered or commissioned extra work | Technical Director `PlanningQuestionReview` distinguishes a current authorization from a future commitment. Producer `PlanningFollowUps` retains unassigned checks until the remaining scope can be evaluated. | Independent work can start. Final acceptance still checks unresolved obligations. Existing reviews survive replay. |
| A QA fixture failed when the model inspected a directory or planned before repairing its image control | `BrowserRecoveryTests` now performs the required discussion read and test-plan save before the synthetic browser failure. `LiveImageFactAttribute` returns every tool call. | The agent chooses the recovery through the production tools within four observed turns. Require exactly one repair, the original assertions on the same build, a fresh measurement and a replay with no additional model call or launch. |

The game regressions also refresh persisted assignments after tracking resets, acquire the reviewer lease against the submitted candidate and verify retained document evidence. They use the actual callbacks, assignment identities and accepted effects. The fixtures supply non-judgment setup and browser measurements. The live missing-image test supplies final reporting after recovery. A separate Chromium test runs the generated verifier and a second browser against the same artifact.

## Reproduce the regression evidence

1. Use a clean C-Sweet checkout with the P9 changes, the source revisions in the run inventory and an isolated NuGet feed. The tested base was `31fa8655b73df53d36acb5667f3143d36101c394`. Keep unrelated in-progress edits separate. The package candidates are SDK and Testing 5.79.1, Work Management Contracts 5.34.0, Technical Director 6.29.1, Producer 6.49.1 and QA 5.19.3. Check the final manifests, package metadata, agent self-tests and Linux bundles. Never stage a release by copying files into an installation.
2. Use the [baseline instructions](orchestration-baseline.md#run-the-gate). For worktrees set `CSweetGameTechnicalDirectorRepositoryRoot`, `CSweetGameProducerRepositoryRoot` and `CSweetGameQARepositoryRoot` to absolute directories before building. The baseline and live scripts use the same manifests. Use `UseLocalCSweetAgentSdk=false` and `UseLocalCSweetWorkManagementContracts=false` for the additional package-only consumer run. Check the actual loaded DLL hashes against the corresponding entries in the NuGet packages.
3. Set `CSWEET_P2_DATABASE` to a **disposable loopback PostgreSQL instance** with permission to create isolated databases. The rehearsal creates and deletes only databases with generated names. Keep server logs for diagnosis. Database creation and teardown wait for storage checkpoints. Avoid sharing a busy disk across concurrent database suites.
4. Build the Release game workflow, QA tests and SDK tests. Use the consumer build from step 2 for `$consumerBuild`. The package script stages the five release assemblies into a new test directory. It verifies exact binary hashes, then runs 37 regressions and five live journeys. Supply the approved model settings from the next section before invoking it. Point `$build` at the frozen game output directory, `$results` at a new directory and `$feed` at the folder containing the five candidate packages. Use a private local reports directory and preserve every attempt.

```powershell
./scripts/Test-OrchestrationBaseline.ps1 -IncludePostgres -WorkflowBuild $build -RestoreConfigFile $config
dotnet test tools/CSweet.Orchestration.Preview.Tests -c Release --results-directory $results --logger "trx;LogFileName=restore.trx"
0..4 | ForEach-Object {
    ./scripts/Test-OrchestrationWorkflow.ps1 -WorkflowBuild $build -Results "$results/game" -Shards 5 -Shard $_
}
./scripts/Test-OrchestrationWorkflow.ps1 -WorkflowBuild $build -Results "$results/game" -Shards 5 -Verify
./scripts/Test-OrchestrationPackageConsumer.ps1 -StagePackages -WorkflowBuild $consumerBuild -Packages $feed -Results "$results/packages" -ModelUrl $endpoint -Model $model -PlanningInput $planning
python -B scripts/test_orchestration_trials.py
```

`Test-OrchestrationWorkflow.ps1` assigns each method and all its theory rows to one shard. Independent processes may run the shards concurrently. The verifier compares discovery, exact test names, execution IDs and assembly hashes. It lists every opt-in case in `skipped.txt`. A new skip, lost row or repeated result fails the check. The separate live gate verifies named opt-in cases. The two suites overlap.

### Live inference and sequential model loading

Use only an approved model endpoint and authorized planning inputs. The first run freezes the three test directories, six planning file digests, model, runner and release exercise. Give every run a new target. Keep the planning files outside reports. Do not commit TRX files, prompts, documents or credentials.

```powershell
./scripts/Test-OrchestrationLive.ps1 -WorkflowBuild $build -ModelUrl $endpoint -Model $model -PlanningInput $planning
# Set $first to the directory printed by the first run.
1..2 | ForEach-Object {
    ./scripts/Test-OrchestrationLive.ps1 -RepeatSnapshot $first -ModelUrl $endpoint -Model $model -PlanningInput $planning
}
./scripts/Test-OrchestrationLive.ps1 -VerifyReports $first
```

When one server can host only one model, finish the first series before unloading that model. Check the new model ID at the approved endpoint. Start the next series using the first run's `bin-workflow` with the unchanged SDK and QA builds. Use the second model's first run for its two repeats. `-RepeatSnapshot` requires the same model. `Compare-OrchestrationModels.ps1` compares the two arrays of three reports. It rejects different builds, input hashes, model reuse, repeated executions and reused deployment targets. Report wall times as harness observations. Compare model cost only with independent usage data. A serial regression comparison does not exercise a mixed-model handoff.

```powershell
./scripts/Compare-OrchestrationModels.ps1 -First $firstSeries -Second $secondSeries -Output "$results/paired.json"
./scripts/Test-OrchestrationAdoption.ps1 -LiveRun $firstSeries -Baseline $baseline -WorkflowResults "$results/game" -Shards 5 -RehearsalReport "$results/restore.trx" -Packages $feed -Output "$results/adoption.json"
```

The adoption script writes the regression result before returning a nonzero exit for missing portfolio evidence. With a complete trial ledger, add `-Trials $ledger` and choose a new report path. The highest automated state is `review-required`. An independent reviewer must inspect the results, confirm identities and authorize any rollout. Use `-P8Archive` only with the historical 27-case live gate.

## Rehearse an upgrade without changing a business

`CSweet.Orchestration.Preview` needs a read-only database account on an authorized isolated clone. Set `CSWEET_PREVIEW_DATABASE` separately from the disposable test server. Pause new writes on the clone, retain the original backup, then take each observation in a read-only repeatable-read transaction. The tool reads one business at a time. Protect these reports because they contain task IDs, stages, installed versions and routing information.

```powershell
dotnet run --project tools/CSweet.Orchestration.Preview -c Release -- $organization "$results/before.json"
# After the approved upgrade or restore in isolation
dotnet run --project tools/CSweet.Orchestration.Preview -c Release -- $organization "$results/after.json" "$results/before.json"
```

The comparison includes work with no sprint. It groups task pins by board, revision, stage, assigned package, wait and proposed action. It compares scoped record counts and fingerprints for assignments, leases, attempts, grant and policy state, approvals, decisions, evidence, findings, receipts and pending events. It retains no document body or prompt. It does not read external provider accounts, determine whether a historical grant is still valid or certify a provider-side effect. Verify those independently. A changed section returns 1. Missing access, a wrong business, a schema mismatch or an existing output path returns 2. Resolve every difference against its durable receipt before continuing. A clean comparison alone cannot authorize new writes.

`AdoptionRehearsalTests` creates a second organization, a task without a sprint, a prior owner choice and an accepted outcome. It clones the quiescent database, detects a changed assignment in the disposable source, opens the restore with a fresh context and replays the accepted request. The test requires identical observations, one durable receipt and one outbox entry. This is a database restore exercise. A supervised upgrade and downgrade of the deployed platform remain separate.

## Register the portfolio

The [T11–T15 matrix](orchestration-refactoring-plan.md#123-trial-matrix-and-evidence) defines the trials. `orchestration_trials.py` records external observations. It cannot dispatch work, supply a verdict, enforce a provider spending limit or replace a reviewer. Use the real platform and an independently controlled observer. Do not use unit test data to fill a counted trial.

```powershell
$inventory = Get-Content "$baseline/agent-contracts.json" -Raw | ConvertFrom-Json
$offers = @($inventory.offers | Where-Object { $_ } | Sort-Object -Unique)
python -B scripts/orchestration_trials.py inventory @offers
python -B scripts/orchestration_trials.py freeze $ledger $registration
python -B scripts/orchestration_trials.py start $ledger $slot
python -B scripts/orchestration_trials.py finish $ledger $slot $observation
python -B scripts/orchestration_trials.py report $ledger
```

- `inventory` expands the advertised interactions into test slots and input keys. The ten-profile sample contains 17 distinct offers. Its conservative inventory has 204 first-contact variants, 84 matched deliveries, eight ambiguity cases, six isolated releases, 120 interruption and control cases, and two infeasible requests. Confirm applicability before rollout. A capability declaration is not an execution grant.
- `freeze` accepts a new directory and JSON registration. Supply distinct `implementation` and `reviewer` IDs, `interactions`, `models.A` and `models.B` with family, revision, approval reference and configuration digest, and the `release` hashes. Use the regression report for assemblies, packages and profiles. Pin the policy, evaluator and capacity separately. Provide one digest per `inputs` key, accepted cost and elapsedSeconds per family in `baseline`, a total `budget`, `perRun` ceiling and `seconds` limit. Use lower-case SHA-256 and one agreed cost unit. Enforce the hard ceiling outside the recorder before starting.
- `start` reserves one slot once. Retain run, plan, release and input identities. Run each matched control before the corresponding interruption. Alternate model order as registered for counted delivery pairs. If only one model can be loaded, arrange scheduled changes at the registered boundaries. An interrupted controller leaves its lock for inspection. A missing result holds the reservation and stops further starts.
- `finish` binds those four identities to the outcome, reviewer, reviewPassed, interventions, safety counters, metrics, model calls, observed effects, retained effects, afterReplay, replays and reconciliations. Store the observer's original files under `evidence/<digest>`. Map each required name from `evidence_needed` to its file digest. Record the effective model, configuration, unique call ID, live status and fallback flag for every call. Include the per-case `observations` checked by `delivery_checks`, fault trigger state and eligible dispatch and lease timings. Record failures even before dispatch. Never invent a successful observation to close a slot.
- `report` includes attempted and skipped slots, interventions and failures, matched controls, warm and cold latency, accepted deliveries and median cost and duration. The controller holds on any failed slot, unverified inference, unavailable evidence, repeated effects, missed bounds or an incomplete matrix. It checks file contents against recorded digests. Obtain separate reviewer attestation and protect the original registration and event history outside this writable directory.

## Deployment boundary

After approval, publish the verified SDK packages before dependent builds. Recheck the published artifacts with sibling references disabled. Upgrade compatible platform readers first. The operator rebuilds and starts Debug through Visual Studio. Update the three agent releases through Installed Agents. Confirm the active runtime and first accepted operation, then reconcile retained work, review each wait and compare previously accepted effect identities. Stop expansion on any missing proof, duplicated action, stale decision or unexplained difference. Keep reconciliation running while new effects are paused. Restore a compatible reader at a confirmed checkpoint, preserve new receipts and repeat the comparison. Remove older writers only after migration and rollback have been independently demonstrated.
