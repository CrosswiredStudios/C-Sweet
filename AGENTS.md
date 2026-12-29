# C-Sweet contributor instructions

## Fix the workflow at its source

- Prioritize reliable, efficient delivery across the whole workflow. When work stalls or repeats,
  trace the cause to the earliest decision, handoff or check that could have prevented it.
  Question the existing design before adding another prompt, retry, exception or approval.
  Replace or remove inefficient steps, even established ones. Preserve active work and provide
  a recovery path for existing assignments when changing the process.
- Prefer agent inference for planning, interpreting evidence, choosing collaborators and deciding
  how to communicate or adapt. Let agents discover qualified peers by capability and exchange
  goals, constraints and evidence in their own words. Avoid hard-coded agent identities, role
  sequences, scripted conversations, exact phrases and task-specific message formats.
- Use the smallest shared contract needed for interoperability and enforceable guarantees.
  Keep authorization, human decisions, validation, retry limits and durable effects explicit.
  Have code capture facts once, check prerequisites early and reuse evidence while its inputs
  remain valid. Preserve independent verification. Never make a model reconstruct known facts.
- Review changes against the original failure and a different qualified agent. Show that the
  workflow reaches the next durable outcome, survives replay and avoids duplicate work.
  Compare attempts, handoffs and time to verified completion where practical. A recurring
  failure calls for reassessing the process. Respect the existing retry budget.

## SOLID design and evidence ownership

- Apply SOLID when designing agent behavior, planning deliverables and reviewing changes.
  Give each responsibility one owner and keep generation, verification and recovery separate.
  Check existing SDK and platform capabilities before assigning new infrastructure.
- Extend behavior through small, role-independent contracts. Depend on the contract and
  test that another qualified implementation can substitute without changing its consumers.
  Prefer focused interfaces over requiring capabilities a consumer does not use.
- Give each generated record one writer per target. Derive other views from the same capture.
  Verification reads the retained candidate or writes to temporary storage. Independent
  reviewers reproduce observations separately and never overwrite the author's evidence.

## Agent autonomy and recovery

- Prefer inference for judgment, deterministic code for guarantees, and durable state for continuity.
  Let agents inspect outcomes, revise plans, decompose work and seek help. When attempts repeat
  without progress, reassess the evidence or involve an authorized owner. Preserve retry limits.
- Keep domain decisions with agents and their profiles. Use small public contracts and discoverable
  capabilities. Avoid encoding a particular company, role sequence, model phrasing or project in
  Headquarters. Preserve authorization, validation, idempotency and explicit human decisions.
- For every agent incident, trace how the bad state arose, address prevention and recovery of
  existing work, and check other affected roles and workflows. Explain any recovery that requires
  human action. Verify the next durable outcome and check for duplicate effects.
- Check for autonomy regressions. Could a different qualified agent fulfill the same responsibility
  through the public contract? Would the fix still work after a restart or upgrade?
- During an autonomous company run, improve the system and leave delivery to the company. Preserve
  the original work. Never manufacture progress by editing stored state or doing the agents' work.
  Record interventions separately from autonomous recovery in the [run review](docs/implementation/run-reviews/README.md).

## Local Debug startup

The user starts the C-Sweet Debug instance from Visual Studio. Leave it stopped after builds and ask the user to launch it when a live instance is needed.

## Cross-repository package versioning

- If a change edits `CSweet.WorkManagement.Contracts`, increment the package version in
  `../CSweet.WorkManagement.Contracts/src/CSweet.WorkManagement.Contracts/CSweet.WorkManagement.Contracts.csproj`
  in the same change. Do not rely on local project references, because they can hide a stale
  published package version.
- If a change edits `CSweet.Agent.SDK`, increment the package version in
  `../CSweetAgentSdk/src/CSweet.Agent.SDK/CSweet.Agent.SDK.csproj` in the same change.
- If a change edits `CSweet.Office.Contracts`, increment the package version in
  `../CSweet.Office.Contracts/src/CSweet.Office.Contracts/CSweet.Office.Contracts.csproj`
  and update the `CSweet.Office.Contracts` pins in both C-Sweet and
  `../CSweet.Office`. Verify both consumers with sibling project references disabled.
- Use semantic versioning: patch/build for compatible maintenance, minor for additive public APIs,
  and major for breaking public APIs, unless the user requests a specific version.
- Keep downstream package pins and each package repository's documented/template/test versions in
  sync. Before handoff, build/test and pack every changed package and verify the `.nupkg` version.

## Developer agent core parity

- Adrian (`CSweet.Agent.Engineer.VideoGame`) and Daniel Kim (`CSweet.Agent.SoftwareDeveloper`)
  share execution behavior. Apply core fixes to both repositories in the same change, including
  recovery, workspace checkpoints, progress reporting, validation and execution regression tests.
  Keep role profiles, identities and independent package versions distinct.
- Run `./scripts/Test-DeveloperAgentCoreParity.ps1` before handoff of changes to either core.
  It requires both sibling repositories and compares source (except role profiles) plus harness
  and progress regression tests after explicit identity substitutions. Do not suppress a mismatch
  without reviewing whether the change belongs in both agents. Test and package each changed agent.

## Agent release notes

- Deploy agent changes through published releases and the Installed Agents update flow. Local builds and tests are verification only unless the user explicitly requests a development deployment. Do not patch approved package records, stored manifests, artifact digests, or installed runtime payloads to apply source changes.

- When changing an agent repository, bump and synchronize its version BEFORE writing release notes.
- Then read the final version from that repository's `csweet-plugin.json` and write `releases/<version>.md` with the same version in its heading. Never put new changes under the previous version.
- If the version changes again, retarget unpublished notes and re-check the final manifest, implementation/package version, filename, and heading before handoff. Preserve published historical notes.

## Asynchronous agent work

- Prefer durable events over agent polling loops for asynchronous platform operations.
- Persist state changes and their notification outbox records atomically. Treat events as wake hints, not authoritative snapshots or execution grants.
- Agents may be offline, miss notifications, or receive duplicates/out-of-order delivery. Provide authorized current-state reads and bounded discovery for wake/reconnect recovery; make resulting effects idempotent.

## Agent-flow regression tests

- Every change that fixes an agent flow must add or extend a deterministic `AgentTestHost` regression in the same change. This includes prompt, contract, routing, scheduling and Headquarters fixes that affect an agent handoff. Start at the public callback that previously stalled and assert the next durable outcome.
- When correctness depends on model judgment, also exercise that judgment with live inference through the production prompt and verify the resulting agent action. Keep deterministic coverage for platform rules. Report which judgments ran live, which were scripted, and any live cases skipped because inference was unavailable.
- For a handoff, pass the sending agent's actual output to the receiving agent. For execution pickup, verify the assigned worker's lease. For restart or redelivery bugs, create a fresh host over retained platform state, replay the original delivery, and assert the number and identity of accepted effects.
- Tag the scenario `Category=AgentHarness`, run the affected test, and report its name, executed case count and observed outcome. Put single-agent regressions in the agent repository and cross-agent journeys in the corresponding workflow suite. See the [agent testing guide](docs/implementation/agent-testing-framework.md).

## Model output contracts

- Never ask a model for a value code can compute or copy. Authority, identity, keys, dates, budgets and role lists are owned by code; the model returns only the fields that need judgment, and code merges them into the template.
- A local validator must reject what the platform rejects. Cache a command as accepted only after the platform accepts it, return a platform rejection to the model once, then block with an owner who can act.
- Review every prompt that requests JSON against [model output contracts](docs/implementation/agent-model-output-contracts.md), and add the failing model reply as a test fixture after each incident.

## Documentation map

Start with these before re-discovering behavior from source:

- [implementation plan index](docs/implementation/README.md) - the feature-plan map and reading order.
- [autonomous company runs](docs/implementation/autonomous-company-runs.md) - incident analysis, recovery verification, session handoff and delivery evidence.
- [hiring suggestion lifecycle](docs/implementation/features/hiring-suggestion-lifecycle.md) - suggested-action states, dedupe/supersede rules, withdraw cascade, realtime events, and code map.
- [chat turn diagnostics](docs/implementation/chat-turn-diagnostics.md) - failure branches, persisted error codes, trace/agent records, and console locations for a failed Communications answer.
- [Chief of Staff refinement](docs/16-chief-of-staff-agent-refinement.md) - executive behavior spec for the Chief agent.
- [native communications hub](docs/implementation/native-communications-hub.md) - conversations, turns, unread state, realtime events.
- [universal work management](docs/implementation/features/work-management/README.md) - canonical work items, boards, sprints, personal boards, orchestration, and code map.
- [live run analysis playbook](docs/implementation/live-run-analysis-playbook.md) - API access, read endpoints, the symptom-to-source procedure and the metrics to record when analyzing a company run in progress.
- [model output contracts](docs/implementation/agent-model-output-contracts.md) - rules and review checklist for agent steps that submit model-produced JSON to the platform.
- [game studio project-proposal recovery](docs/implementation/game-studio-project-proposal-recovery.md) - proposal contract, Producer submission identity, Director continuation rules and incident history.
- [debug guide](docs/implementation/debug-guide.md) - local setup and troubleshooting entry points.
- Keep new and updated docs symbol-first (files and type/member names) over line numbers, which rot quickly.
