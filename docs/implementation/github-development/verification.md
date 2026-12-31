# Verification and first upstream contribution

[Roadmap](README.md) · [Delivery design](delivery.md) · Proposed acceptance plan

Record three results separately for each milestone. The deterministic harness verifies
platform guarantees. Live inference verifies judgment through production prompts.
A real company run verifies the deployed path and external effects. A pass in one
column cannot substitute for a missing result in another.

## Baseline

The starting reference is `3f63e231a54fc0d3e39a10c849d021cda33e95da`. Refresh the
inventory at the selected upstream SHA for every pilot. Count tracked blobs at that
revision, independent of local build outputs, ignored files or pending changes.

```powershell
$revision = '3f63e231a54fc0d3e39a10c849d021cda33e95da'
$files = git ls-tree -r -l $revision | ForEach-Object {
    if ($_ -match '^\d+ blob [0-9a-f]+\s+(\d+)\t(.+)$') {
        [pscustomobject]@{ Bytes = [long]$Matches[1]; Path = $Matches[2] }
    }
}
$files | Measure-Object -Property Bytes -Sum -Maximum
$files | Sort-Object Bytes -Descending | Select-Object -First 5
$files | Where-Object { $_.Path -notlike 'output/*' } | Measure-Object -Property Bytes -Sum
```

At this revision the sum is 701,261,580 bytes. The largest blob is
`output/film/C-Sweet-Mira-v2.mp4` at 73,256,922 bytes. Use synthetic data in CI.
Exercise thresholds with injected small limits and include one full-scale rehearsal
without adding large fixtures to Git.

The readiness assessment ran 19 targeted platform cases and both variants of
`AgentDeliveryJourneyTests.ReviewCorrectionRealIntegrationFailedQaReviewedReworkAndPassedQaReachDone`
from existing local builds. They passed, including the expected refusal of unsafe GitHub
operations. The latter used scripted judgments and Internal Git. The settings, checks,
installation and deployment of a live C-Sweet company remain unverified.

Rebuild the relevant suites from the implementation candidate before using these results
as a release gate. Start with the existing controls and then add the matrix below.

```powershell
dotnet test tests/CSweet.UnitTests/CSweet.UnitTests.csproj --filter "FullyQualifiedName~GitHubAppClientTests.Hierarchical|FullyQualifiedName~GitHubAppClientTests.WorkspacePreparationRejects|FullyQualifiedName~WorkspaceArtifactValidatorTests|FullyQualifiedName~BusinessFirstOnboardingTests.GovernedSetupAdoptsImportedIdentityAndRejectsStaleRevision|FullyQualifiedName~BusinessFirstOnboardingTests.MultipleRepositoriesCreateUnstaffedProjectsWithoutDownloadingCodeAndReplaysReuseThem"
dotnet test tests/CSweet.DeliveryWorkflow.Tests/CSweet.DeliveryWorkflow.Tests.csproj -c Release --filter "FullyQualifiedName~ReviewCorrectionRealIntegrationFailedQaReviewedReworkAndPassedQaReachDone"
```

## Regression matrix

Follow the [agent testing guide](../agent-testing-framework.md). Add the test for each
changed handoff in the same PR as the implementation. Start at the public callback using
`AgentTestHost` and tag `Category=AgentHarness`. Put single-agent cases in the agent's
repository and cross-agent cases in `CSweet.DeliveryWorkflow.Tests`. Send actual output
to the next participant. Assert the assigned worker's lease and the next persisted effect.
Exercise gateway schemas, SDK calls, provider adapters, database constraints and UI
projections separately where appropriate.

Use a fresh host over retained state and replay the original delivery at every interruption.
Count **identities as well as totals** for leases, publications, commits, PRs, decisions,
findings, approvals, integrations and notifications. Include concurrent duplicate requests.
Use isolated PostgreSQL for transaction races and upgrades, a real local Git object store
for content comparisons, and a controllable GitHub adapter for provider faults.

| Phase and starting event | Required observation | Adverse case or replay |
|---|---|---|
| G0 · Import selected sources | Reuse the original project and accepted profile. Return the first unmet prerequisite. | Reconnect and import again. No new project, board, installation, work lease or provider write. |
| G1 · Manager prepares delivery | With explicit access, admit the selected public repository and a private control. Confirm the exact contributor's first lease. | Wrong business, replacement ID, revoked installation, archive, visibility change, missing team grant or unsupported client stops before transfer. |
| G1 · Owner resolves a hold | Re-read eligibility and wake the waiting assignment once. | A stale decision or outdated wake cannot increase authority. No work attempt consumed by a preflight hold. |
| G2 · Contributor requests a workspace | Prepare the small selection from an oversized tree. Expand context, checkpoint an edit and recover it after replacement. | Oversize requested blob, broken LFS, stale selection, missing required test, disallowed path or dirty refresh fails without losing the checkpoint. |
| G2 · Contributor submits a delta | Compare entire trees from an independent Git read. Only requested paths and modes change. | Omitted files, alternate casing, links, moves across scope, executable changes, ignored files, stale deletes and malicious archive entries cannot alter unrelated content. |
| G3 · Developer submits work for review | Review the actual staged diff. One authorized publication creates one branch and PR. | No public byte before approval. Reject a changed payload, unrelated commit history, secrets, workflow edits, a stale base or a revoked grant. |
| G3 · GitHub loses a response | Restart after intent, push, PR creation and local confirmation. Find the original commit and PR. | A competing head, deleted ref, ambiguous ownership, closed PR or changed destination stops writes. No duplicate push or PR. |
| G4 · Checks and independent QA return | Bind the exact tested tree to trusted checks and QA. A real defect reopens the same work and a fix updates the same PR. | Wrong app, workflow, repository, run attempt, head or merge tree, skipped required tests and forged or reordered events cannot pass. Recheck after a base movement. |
| G4 · Maintainer merges while offline | Recover the PR and actual landed commit. Persist one integration and the authorized ticket transition. | Closed unmerged, premature merge, changed squash content, expired authority or unproven queue result never count as verified delivery. |
| G5 · Clean build requested | Restore approved dependencies, build and run a targeted failing then passing test. Reproduce on a fresh worker with matching inputs. | Missing workload, tampered package, denied feed, expired lease, cancellation, timeout or interrupted transfer produces a bounded hold or failure. No secrets or host execution. |
| G6 · One change spans repositories | Produce separate authorized PRs, check pinned candidates together and verify released packages in clean consumers. | A denied sibling, cycle, changed upstream, failed release or partial merge preserves prior successes. Replay resumes only the outstanding operation. |
| All · Upgrade and rollback | Rehearse a populated database containing imports, open PRs, paused plans, dirty work and pending decisions. | Legacy private and Internal Git paths keep their behavior. Disabling PR writes prevents dispatch while authorized reads recover known effects. |

For agent judgment, run the real planning, file selection, independent review, failure
diagnosis, correction and QA prompts on equivalent cases with a configured model. Include
an alternate qualified contributor and a deliberately unsuitable candidate. Keep hidden
assertions outside prompts. Confirm actions and retained results. Report unavailable live
cases, skipped tests and manual interventions explicitly. Never increase the retry budget
to obtain a pass.

## First upstream ticket

**Proposed outcome** — Protect keyboard focus when closing the Documents panel. Verify
that focus returns to the opening control once when it is still attached and that a
removed opener causes no focus attempt or exception. A second close must not reuse an
old target. The code already attempts this. The useful first deliverable is regression
coverage. Change production code only if a failing case demonstrates a defect and the
approved scope allows that change.

| File on the baseline | Initial use |
|---|---|
| [ArtifactWorkspace.razor](../../../src/CSweet.UI/Components/ArtifactWorkspace.razor) | Read the open, close and disposal sequence. |
| [artifact-workspace.js](../../../src/CSweet.UI/wwwroot/js/artifact-workspace.js) | Inspect `openPanel`, `closePanel` and `restoreFocus`. |
| [artifactWorkspace.test.mjs](../../../tests/browser/artifactWorkspace.test.mjs) | Add the focused regression cases. This is the only initial write target. |

The three files total 37,787 bytes. In a temporary directory containing just these files
at the baseline revision, Node 24.15.0 ran the following command with two passes and zero
skips. The current tests cover width and animation. The check establishes the test's
file dependencies. Repository policy discovery and browser accessibility checks remain separate.

```powershell
node --test tests/browser/artifactWorkspace.test.mjs
```

Require the two baseline behaviors and new focus cases to pass. Have the independent
reviewer confirm that suppressing focus restoration or restoring a detached opener would
fail the new tests in a temporary copy. Keep the author's candidate immutable.
If current main already has equivalent coverage, choose a different verified gap.

### Live run order

1. Use an authorized test repository with equivalent visibility, branch rules and CI
   to rehearse publication, correction, missing events and an interrupted merge read.
   No experiment on the actual upstream until the adverse cases pass.
2. On the owner-launched instance, inspect the installed versions and grants. Resume
   the original project if it exists. Review any missing setup and repository access.
   Capture the approved brief, starting SHA, costs, time limit, retry limits and roles.
3. Let the company plan and deliver the ticket. Follow the actual first lease through
   the candidate, review, disclosure decision, PR, required checks and independent QA.
   Allow agent judgment on the implementation. Never patch the candidate or platform state.
4. A maintainer decides on GitHub. If merged, reconcile from a fresh host and replay the
   last wake. Verify the landed diff, independent evidence, one PR and one integration
   receipt. Check the next eligible work or terminal state. A declined change is a valid
   decision and does not qualify as a completed upstream contribution.
5. Record the [run review](../run-reviews/README.md). Separate agent actions, human
   decisions, operator repairs and autonomous recovery. Redact private identifiers and
   sensitive content before any public write.

## Expansion gates

**C# pilot.** Use a real issue with a targeted failing test. Run the affected project
and tests on a clean worker with the SDK selected by `global.json`. Use the portable
`CSweet.slnx` [build instructions](../../../README.md) and an explicit OS/workload matrix
for full qualification. Record the resolved dependency graph and prove that the tests
ran against the candidate. Do not report full qualification until every required job ran.

**Multi-repository pilot.** Choose a genuine upstream dependency change and its consumer.
For example, a Work Management contract addition can require SDK and Headquarters changes.
Pin every checkout by SHA. Exercise the temporary package feed, producer release failure,
successful resume, and the exact published package in the consumer. Verify nuspec versions
and dependency pins. Disable automatic sibling resolution using `CSweetDiscoverLocalProjects`
set to false and set the relevant `UseLocalCSweetAgentSdk`, `UseLocalCSweetWorkManagementContracts`,
`UseLocalOfficeContracts`, `UseLocalCSweetMemory` and `UseLocalIsolation` switches to false.
Inspect resolved assets for accidental project references. Follow the existing
[CI dependency rules](../agent-ci-dependency-fallback.md) and record package provenance.
A fallback build cannot certify that a required release is available.

**Evidence per run.** Record the selected project and ticket, policy and package revisions,
agent capabilities, model, base and candidate identities, PR, checks, QA and landed
commit. Measure time to first lease, first PR and verified completion, transferred bytes,
build time, inference cost, attempted and accepted effects, handoffs, waits and manual
interventions. Compare the initial run with a similar task and an alternate qualified
contributor. Require zero unauthorized writes, duplicate effects, lost changes and
false completions before expanding to another repository.
