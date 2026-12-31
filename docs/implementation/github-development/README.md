# Developing C-Sweet on existing GitHub repositories

Proposed implementation plan · December 30, 2026 · No rollout or repository access granted

**First milestone** — Give C-Sweet a real ticket on [CrosswiredStudios/C-Sweet](https://github.com/CrosswiredStudios/C-Sweet).
An assigned contributor prepares a change from the current base, an independent reviewer
examines it, C-Sweet opens one authorized pull request in that repository, and QA verifies
the tested candidate. A maintainer merges on GitHub. C-Sweet reads back the result and
closes the original work with evidence. No private fork, manual patch transfer or change
to repository visibility is needed.

**Broader goal** — Repeat this for a .NET change and then a coordinated change spanning
the platform, packages and their consumers. Keep the running company independent of
the version it is developing. A merged PR does not authorize updating Headquarters,
publishing a package, deploying a service or replacing an installed agent.

Read the [delivery design](delivery.md) for state, ownership and failure handling and the
[verification plan](verification.md) for fixtures, release gates and the first live run.
The phases below describe proposed changes. All are open.

## What prevents this today

| Observation | Consequence for implementation |
|---|---|
| The [November import](../features/personal-assistant-repository-onboarding.md#local-rollout-evidence-2026-11-03) saved the actual C-Sweet project and a manual profile. It ended at Setup pending. | Discover the current project, grants and staffing on the target installation. Reuse the import if present. An imported profile establishes context only. |
| GitHub lists the upstream as public. `GitHubWorkspaceSnapshotService.PrepareForOnboardingAsync` allows public reads. `AgentWorkspaceBroker`, GitHost and build readers require private source. | Allow explicit, operation-specific access to selected existing repositories. Retain private-only paths for other purposes. |
| The private workspace path can already push and open a PR. `WorkDeliveryService.ProvisionBranchesAsync` also requires managed branch operations that `GitHubAppClient.DeliveryBranchAsync` refuses. | Introduce a PR delivery option with a human merge boundary. Preserve the Internal Git promotion guarantees and the existing GitHub refusal. |
| At [main snapshot 3f63e231](https://github.com/CrosswiredStudios/C-Sweet/commit/3f63e231a54fc0d3e39a10c849d021cda33e95da) Git tracks 6,174 files and 668.8 MiB. The largest file is 69.9 MiB. `WorkspaceArtifactLimits` defaults to 512 MiB total and 64 MiB per file. | Select files before fetching and expanding blobs. Preserve every unselected tree entry. The current snapshot replacement algorithm is unsafe for a partial checkout. |
| `RepositoryBuild.Files` uses `WebPreviewBundle` limits of 4,096 entries, 256 MiB total and 64 MiB per file. Removing all of `output/` would still leave 6,144 files and 363.2 MiB. | Treat a developer checkout, clean build inputs and published outputs separately. Keep the original history and assets. |
| The [dedicated guest](../agent-managed-builds/runtime.md) has bounded transfers and short command windows. The solution selects .NET 10, several dependency sources and platform-specific projects. | Use trusted repository CI for the first PR. Add isolated .NET iteration and full build coverage as a separate milestone. |
| Import records have one primary repository per project. The software manager's `SprintDeliveryPreparation` selects one repository. | Keep primary identities and add explicit sibling bindings, then coordinate per-repository work with pinned dependencies. |

## Delivery sequence

| Phase | Depends on | Demonstration required to finish |
|---|---|---|
| G0 · Baseline | None | Reproduce each blocker offline and show the next actionable reason at each boundary. |
| G1 · Repository access | G0 | An existing public or private repo reaches authorized read-only planning. Unapproved repos stay inaccessible. |
| G2 · Selective workspaces | G1 | Prepare and recover a small change against the full-size tree. Prove that every unrelated entry survives. |
| G3 · PR delivery | G1, G2 | A reviewed candidate yields one branch and one PR in a test repository, including after a lost response. |
| G4 · Verification and merge | G3 | First real upstream PR, exact checks, independent QA, human merge and verified closure after restart. |
| G5 · .NET development | G2, G4 for live acceptance | A production C# change passes local isolated tests and clean package-based CI. Qualify the full solution separately. |
| G6 · Multiple repositories | G4, G5 | A producer and consumer change completes in dependency order, including a partial failure and recovery. |

Start G4's CI preparation alongside G2. Start measuring G5 on a clean, disposable worker
as soon as the G0 inventory exists. G3 stays disabled on real repositories until the
verification path and publication safeguards in G4 have passed in a test repository.

### G0 · Establish the baseline and the first ticket

**First implementation PR** — Add a read-only readiness report for an existing repository.
Start with `InternalRepositoryManagementService.CheckConnectionAsync` and the existing
repository directory. Keep installation health separate from the selected project's
ability to deliver. Use a trusted GitHost metadata read for an authorized tree, or
report the missing permission. Do not call workspace preparation to estimate its cost.
Show the unsupported public workspace, managed branch, file size and build constraints
together so the owner can resolve them without repeated failed sprints.

1. Capture one read-only inventory per approved repository and revision. Include provider
   ID, visibility, default branch and SHA, Git tree sizes, applicable workflows and
   repository instructions, required checks, package sources and available compute.
   Report unknowns, including permissions that cannot be inspected. Never infer
   readiness from a successful GitHub connection.
2. Extend the current onboarding, provider, workspace and delivery tests with a synthetic
   equivalent of the oversized C-Sweet tree. Keep small controls and the current private
   and Internal Git results. Record each stop before enabling the next capability.
3. Choose an independently useful ticket with a small diff and an existing test command.
   The [first pilot](verification.md#first-upstream-ticket) exercises the Documents panel.
   Recheck the gap on current main before committing the scope.

Accept the PR when a manager can inspect the real blockers in an authorized fixture
without a clone, lease, approval request or GitHub write. Test the same read after a
restart and after access is revoked. G1 consumes this result for planning and repeats
the relevant authorization checks at use time.

### G1 · Connect the existing repository to authorized work

Extend **Source control → Repositories** and **Project Delivery**. Let an owner select
an existing installation and repository, review its visibility, choose the allowed base,
team, readable paths, writable paths and publication authority, and see missing checks.
Keep import, read, prepare, publish and merge decisions distinct. Default existing
installations to their current permissions. Public visibility grants nothing.

Use `RepositoryOnboardingService.AddProjectsAsync`, `ImportedProjectAdoption` and
[project setup](../features/project-required-development.md) to resume the same project.
Support an existing staffed project or a new governed setup. Check project, board,
membership, reviewer independence and actual installation capabilities. Let the manager
discover qualified people and propose any missing resources. Surface a failed prerequisite
before dispatch with the responsible owner and a way to resume the same ticket.

### G2 · Work safely in a large tree

Provide bounded tree discovery and scoped reads at a pinned revision. Have the contributor
choose relevant paths, tests and context. The platform computes the authorized manifest
and byte costs. Support incremental expansion, durable checkpoints and explicit edits
against the complete base tree using the [workspace design](delivery.md#selective-workspaces).
Give reviewers independent read access to the actual candidate. Never drop a test,
repository rule or build input just to fit a transfer limit.

### G3 · Deliver through a GitHub pull request

Add an opt-in delivery mode for a reviewed change in an existing repository. The first
version supports one implementation ticket and one repository per change, plus its review,
correction and verification work. Validate this shape before accepting a plan. Keep other
delivery plans on their pinned mode. Multiple independent tickets can use separate PRs.

Carry the mode through Work Management contracts, SDK planning, the software manager,
assignment, technical review and integration. Stage privately in GitHost until disclosure
is authorized. Use the [publication protocol](delivery.md#publication-and-replay) for the
verified branch and PR. Show the exact diff, destination, CI implications, scope, remaining
approvals and current PR URL on the ticket. Expose the same facts through authorized reads.

For the pilot, verify the approved Node environment can run the selected test command
on the staged files before publication. Retain the command, candidate digest, exit code
and test results. If the environment is missing, route setup to the compute owner.
GitHub CI independently validates the published change later.

### G4 · Test the actual change and reconcile the human merge

Set up a narrowly scoped, read-only GitHub Actions check for the pilot and review all other
workflows its branch and PR can trigger. Bind trusted results to the tested revision.
Route a failed check to its owner with the diagnostic and original work. Preserve review,
QA, retry and project acceptance rules. Surface the PR to the maintainer only as ready
when the current evidence passes. Record external merges and closures even during downtime.
Follow the [verification and merge rules](delivery.md#verification-and-human-merge).

Graduate to the real repository after the disposable run proves recovery. A human still
chooses whether to merge in GitHub under its existing rules. Automated merges, fork PRs,
branch protection changes and public releases are outside the first rollout.

### G5 · Build and test C-Sweet itself

1. **Measure clean runs.** Inventory `global.json`, `CSweet.slnx`, project imports,
   `Directory.Build.props`, `Directory.Packages.props`, package feeds, workload requirements,
   resources and test services. Start with a focused platform project and tests. Produce
   a job matrix for the portable solution, OS-specific workloads including MAUI,
   PostgreSQL tests and cross-agent suites. Record actual required versus optional jobs.
2. **Provide isolated iteration.** Extend [repository builds](../agent-managed-builds/runtime.md)
   and [resumable inputs](../compute-build-input.md). Keep the environment and commands in
   reviewed project configuration. Use a digest-pinned SDK image and an approved dependency
   cache. Derive the resolved package graph in isolation, check transitive source, version
   and integrity, mediate downloads and verify an offline restore. Treat MSBuild evaluation,
   analyzers, scripts and tests as untrusted execution. Keep feed credentials outside the guest.
3. **Fit real builds.** Separate source limits from preview output limits in
   `ToolchainTrustedSource`, `RepositoryBuild` and Compute. Add quota-checked streaming
   inputs and outputs, cancellable long-running jobs, lease renewal, bounded logs and
   retained test reports. Size the budgets from measurements. Preserve existing small-job
   limits and approval rules. A warm worker can help the author. Independent validation
   starts clean with the pinned candidate and dependencies.
4. **Prove coverage.** Run a failing regression, fix it, repeat the targeted suite and run the
   applicable GitHub matrix. Record SDK, configuration, OS, dependency digests, test identities,
   skips and outputs. Keep the focused C# pilot and full solution qualification separate.
   A missing workload or skipped required job leaves full qualification open.

### G6 · Coordinate existing sibling repositories

Keep `ProjectRepositoryAssociation` and `ProjectDeliveryBinding.RepositoryId` as the
primary import and default. Add explicit authorized sibling associations for reading a
dependency or delivering work. Reuse repository IDs and existing project ownership.
Link already-managed work across project boundaries with the respective owners' approval.
Avoid new businesses, duplicate imports, duplicate staffing and implied access to siblings.

Extend `SprintDeliveryPreparation` and SDK delivery planning to consume a reviewed dependency
graph. Record a revisioned set of repository IDs, target SHAs, candidate SHAs, dependency
edges and package versions and digests. Derive this from platform facts and actual build
metadata. Reject cycles and missing permissions before work starts. Keep one writer per
target and independent review per candidate. Each authorized repository gets its own PR
and merge record. A dependency revision invalidates just the affected downstream evidence.

Prove compatibility twice. First exercise the exact proposed producers and consumers with a
temporary feed of validated packages. Then merge and release producers under their own
authority and verify consumers against the released versions before their merges. Keep
dependent PRs pending until the required versions are available. Preserve successful merges
if a later one fails. Resume only unfinished work or open a reviewed forward fix.

## Rollout and ownership

* **Platform maintainers** ship additive storage and provider reads first, followed by
  compatible GitHost, Headquarters, AgentHost, UI and worker support. Gate activation by
  supported protocol and project policy. Deploy readers before writers. Old clients must
  refuse unsupported partial workspaces and delivery modes without mutating them.
* **Package maintainers** version any changed contracts, SDK and testing packages first.
  Synchronize pins, documentation, templates and tests. Build, test, pack and inspect
  packages with sibling discovery disabled. Observe the [repository rules](../../../AGENTS.md)
  for Office consumers, developer core parity, agent manifests, notes and releases.
  Update through **Installed Agents**. Local test outputs never replace live agents.
* **Owner and manager** review the repository selection and real permissions, then opt one
  project into the pilot. A release or upgrade leaves imports, open PRs, prior approvals,
  work IDs, assignments, attempt counts and original evidence intact. Offer a read-only
  preview before any paused plan is explicitly amended to use the new mode.
  For work already stopped at a provider or size check, identify the failed operation,
  reconcile any prior external effect, and resume through the supported amendment or
  recovery action. Reuse accepted requirements and valid evidence. An exhausted budget
  remains exhausted. A new owner decision cannot retroactively authorize a past write.
* **Operators** can disable new assignments and external writes independently. Drain or pause
  active work, retain private commits and receipts, and keep read-only reconciliation available
  while authorized. Resume at the first unfinished effect after a compatible upgrade. Never
  reset a user branch, close a PR automatically or edit stored state to force progress.
* **Release owners** validate candidate Headquarters in separate infrastructure with a
  disposable database and no production credentials. Rehearse migration, backup, restore
  and rollback before a separately approved deployment. The owner starts local Debug from
  Visual Studio. Agent work never restarts its own control plane.
