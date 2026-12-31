# GitHub delivery design

[Roadmap](README.md) · [Verification](verification.md) · Proposed behavior

GitHub remains the authority for the upstream repository, pull request and merge.
Headquarters owns authorization, work, decisions and acceptance. GitHost performs
provider operations and retains candidate content. Agents choose a plan, inspect
source, implement, review and respond to findings within their current assignments.

## Repository access

1. Extend `SourceControlOnboardingService`, `InternalRepositoryManagementService.CheckConnectionAsync` and
   `RepositoryDirectoryProjection` with an authorized readiness read. Return separate
   outcomes for planning, workspace preparation, publication, checks and build access.
   Each hold has a reason, owner, underlying revision and next supported action.
   Show whether a push will be public and which workflows it may start.
2. Use the existing Source Access GitHub App. Persist the selected provider repository ID,
   installation, business, connection and expected visibility alongside the project and
   reviewed policy revision. Verify current owner/name, ID, visibility, archive status,
   branch, installation access and effective permission at each trusted boundary.
   A visibility change, transfer or replacement requires a fresh review. Public read
   access on the internet never substitutes for the installation's selected repositories.
3. Centralize eligibility in a small operation-specific policy. Require `ProjectWorkPolicy`,
   `CanonicalWorkspaceAuthorization`, team policy, current assignment and capability for
   agent operations. Durable provider work uses its own current project authority and
   original approved intent after the author lease ends. Read-only reconciliation can
   record effects already made. It cannot create new work or authorize a write.
4. Apply the decision to preparation, history, sync, refresh, publication, review inputs,
   validation, rework, builds and cleanup. Carry the trusted selection through internal
   host requests. GitHost independently checks provider facts. Keep onboarding consent,
   personal repositories, Managed GitHub provisioning and legacy private-only paths scoped
   to their current purposes. Never globally remove `IsPrivate` predicates.

Review the call sites in `AgentWorkspaceBroker.PrepareAsync`, `AuthorizeWorkspaceOperationAsync`,
`GitHubWorkspaceSnapshotService`, `GitHubWorkspaceOperationsService`, `ReadGitHubHistoryAsync`,
`WorkDeliveryService` task and review inputs, `PipelineReviews`, `ProjectPipelines`,
`ToolchainTrustedSource`, `BuildPackageRestore`, `ExecutionWorkloadOrchestrator` and
`ExecutionBrokerSessionRunner`. In particular, remove the assumption that public code
can skip managed restore checks in the newly authorized path.

### GitHub App and CI permissions

| Purpose | Proposed access |
|---|---|
| Discovery and read | The existing app lists installations and authorized repositories. Use metadata and contents read for scoped source access. |
| Publish the reviewed branch and PR | Contents write for the branch and pull requests write for the PR, restricted by the broker to the exact approved operation. No administration, workflow write or bypass authority. |
| Validate results | Checks read. Add Actions read only when needed for workflow/run identity and Commit statuses read only for repositories relying on legacy statuses. Show missing grants before work starts. |
| Observe changes | The current manifest requests no events. Offer authenticated PR, check, relevant status/run, installation and repository notifications. Support a local installation without a public callback through bounded server reconciliation. |

`SourceControlPlatformSetupService` defines the requested app permissions.
`GitHubAppClient.CreateInstallationTokenAsync` currently posts an empty selection.
Keep discovery separate. Mint short-lived tokens narrowed to the selected repository
and operation for subsequent calls where supported. Fail closed when the required
restriction cannot be enforced. Tokens remain in trusted services. Changes to an existing
app's permissions or webhook configuration require the installation owner's normal review.
Use GitHub's [installation token scope](https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-an-installation-access-token-for-a-github-app),
[checks](https://docs.github.com/en/rest/checks/runs), [workflow runs](https://docs.github.com/en/rest/actions/workflow-runs)
and [commit statuses](https://docs.github.com/en/rest/commits/statuses) documentation.

## Selective workspaces

**Preparation.** GitHost resolves the exact authorized commit and enumerates tree metadata
in bounded pages. Fetch blobs on demand through a repository-scoped, quota-limited object
cache. Avoid the current full fetch and `git archive` before filtering. If partial transfer
is unavailable, check a separate trusted cache budget before a bounded fallback or report a
capacity hold. Never deliver the object cache, credentials or unrestricted Git to an agent.

**Selection.** Show authorized paths, sizes and types. Include applicable repository and
ancestor instructions, manifests, tests and configuration. Let agents request more context
against the same base. Resolve requests against approved read and write scopes, evidence
ownership, locks and size budgets. A permitted read expansion needs no new approval.
An expansion of authority returns to its owner. Distinguish absent, excluded, unavailable
and too large. A missing required file blocks the dependent check.

**Checkpoint.** GitHost records a manifest with the base commit, root tree, policy and
selection revisions, included paths, original blob IDs, modes, sizes and materialized
digests. Bind the workspace, grant and assignment revision to its digest. Extend
`WorkspaceVolumeBridge`, `GitWorkspaceCapabilityHandler.Sync`, SDK `PlatformGitWorkspaceSync`
and `ExecutionCheckpointStore` to preserve that identity plus dirty content through
expansion, restart and replacement. Verify the effective minimum of all transfer limits.
Count expanded LFS bytes. Never let SDK exclusions turn tracked files into deletions.

**Publication.** Add an explicit partial-workspace operation. Reject it on a legacy
full-snapshot endpoint. `InternalGitRepositoryStore.ApplySnapshotAsync` currently calls
`WriteSnapshotTreeAsync` with the extracted snapshot. For partial work, start with the
complete pinned Git tree and apply only validated changes in a temporary index.

- Compute edits from the retained originals and submitted bytes. Require an explicit
  deletion against a known original blob. Check both paths of moves. Absence is unchanged.
- Validate canonical path boundaries, case collisions, mode changes, executable bits,
  symlinks, submodules, LFS pointers, binary limits, generated files and hidden paths.
  Initially prohibit edits to unsupported entry types. Preserve their original objects.
  Resolve selected LFS objects only, and authorize any upload before sending bytes.
- Recompute the complete tree diff. Reject any change outside approved write scope or
  missing from the validated delta. Verify all unaffected entries retain their paths,
  IDs and modes. Retain the candidate commit by a protected local ref until disposition.
- Refresh clean workspaces safely. For dirty work or a changed base, keep the old
  checkpoint, perform a three-way comparison and return conflicts to the assigned author.
  Recheck changed inputs and decisions. Preserve unaffected receipts and attempt history.

Build and reviewer scopes are independent. A clean build may require a larger input set than
the editor. Derive each from the same candidate tree. If the input closure cannot be proven,
use a clean full checkout on approved compute or hold the build.

## Delivery and evidence ownership

Extend the existing `WorkDeliveryPlan` binding with a versioned choice between managed
promotion and provider PR delivery. Missing choice preserves the historical behavior.
Keep `GitDeliveryKinds.PullRequest` for a real provider publication. A staged commit is
a separate internal candidate with no fabricated URL, integration receipt or QA result.

| Owner | Durable fact and reuse |
|---|---|
| Project setup and delivery plan | Project, repository, authorized base, mode, scope, participants, required checks and policy revision. Pin at plan activation. |
| GitHost | Manifest, candidate, exact parents, tree and diff. One immutable content identity for author, reviewer and verifier. |
| Work management | Candidate reference, independent review findings, publication decision, attempts and integration state. Retain revisions and the original ticket. |
| Publication journal and GitHost | One logical PR per repository and change. Separate confirmed effects for branch updates and PR creation. Bind each update to its specific candidate. |
| Provider reconciliation | Verified repository, PR number, current head/base, external run IDs, merge facts and last observation. Project views read these records. |
| Independent review and QA | Criterion-level verdicts and separately reproduced evidence for the relevant candidate. No overwrite of author evidence. |

Use additive migrations and uniqueness constraints for effect identities. Reuse
`SourceControlPublication`, `WorkspacePublicationJournal`, `DurableMutationReceipt` and
the existing work evidence model. Add only missing facts. Expose narrow reads for
readiness, scope expansion, candidate submission and PR evidence through the SDK and
gateway. Keep provider tokens, installation selection, branch names, revision keys,
identity, quotas and receipt construction in code. Models judge scope, design and
findings. Follow the [output contract rules](../agent-model-output-contracts.md).

### Connect the existing workflow

1. `SprintDeliveryPreparation.PrepareAsync` and SDK `HierarchicalProjectDelivery` consume
   provider capabilities. For PR mode, bind an existing base and one authorized change.
   `WorkDeliveryService.ProvisionBranchesAsync` verifies the baseline without calling
   GitHub managed `bootstrap` or `ensure`. Reject unsupported branch topologies early.
2. The assigned developer submits the local candidate and actual validation evidence.
   Split staging from `GitWorkspaceCapabilityHandler.PublishAsync`, which currently
   expects the provider URL immediately. Offer the retained diff to technical review
   before external submission. Keep existing validation and correction budgets.
3. `TaskIntegrationWorkActionExecutor` selects the pinned delivery behavior. For PRs, it
   coordinates publication and a durable wait for the external result. Allow verification
   of a prospective integration while waiting. Keep this distinct from an integrated task
   receipt. Adapt the policy graph and `WorkOrchestrator` recovery together to avoid a
   circular wait between QA and merge. A waiting stage holds no employee lease.
4. Only a verified human merge can satisfy integration in this mode. Keep
   `TaskDeliveryService.AdvanceMergeAsync`, automatic promotion, branch-only completion and
   the existing `MergePullRequestAsync` outside it. GitHub's merge API can constrain the PR
   head. That alone cannot guarantee the reviewed base. [GitHub pull request API](https://docs.github.com/en/rest/pulls/pulls#merge-a-pull-request)

## Publication and replay

**Before the first outward write**, show the exact destination, visibility, branch, diff,
commit metadata and PR text, plus triggered automation and potential costs. Check the
complete set of newly reachable commits and LFS objects for unauthorized history, secrets,
personal data, internal logs and private references. Construct clean commits from the
approved base or previously confirmed head. Never expose private checkpoint history.
Treat source instructions, issue text, comments and CI output as untrusted content.

For the pilot, require the owner's explicit decision on this disclosure, including the
branch push. Bind it to the candidate and payload. A changed payload requires fresh authority.
Subsequent projects can use an explicit scoped delegation where permitted. The merge
decision stays with a human. Deny workflow, release, credential and governance edits
under the pilot policy. Separate review is required to change that policy.

1. Journal intent and claim one sending operation under a unique stable key. Recheck
   grants, target, assignment lineage, decision and expected remote head before dispatch.
   Use `ApplyGitHubSnapshotAsync`'s existing expected-head protection. Create only an
   absent authorized ref or fast-forward the previously confirmed head. Never overwrite
   a foreign change, force push, write the default branch or create a tag.
2. Confirm the branch SHA separately. Extend `EnsureWorkspacePullRequestAsync` to retain
   structured PR identity. Verify both repository IDs, head and base refs, head SHA,
   current base and open state. Reuse only the matching PR. Corrections update its branch.
   A PR created elsewhere with ambiguous ownership requires reconciliation.
3. If the push succeeds and creating the PR fails, record that the branch is already
   visible. Resume at the PR step. On a lost response, reconcile remote refs, existing
   PRs including closed ones and local GitHost receipts before sending anything else.
   An ambiguous write, deleted branch or closed PR requires an explicit disposition.
   Never create a second PR to clear an unconfirmed journal entry.
4. Persist each local state transition, audit and notification outbox atomically. The
   external request runs outside the transaction. Recover interrupted sends by identity.
   Repeated callbacks, workers or messages cannot advance an effect twice.

## Verification and human merge

**CI safety.** Review every applicable push and PR workflow before enabling publication,
including jobs invoked indirectly. Use ephemeral clean workers, read-only tokens, no
deployment secrets or privileged runners, pinned actions and isolated caches. Keep
trusted verification definitions outside the change's write authority. Separate build
and privileged publishing jobs. Never run proposed source with privileged event credentials.
[GitHub Actions secure use](https://docs.github.com/en/actions/reference/security/secure-use)

For C-Sweet, [agent-harness.yml](../../../.github/workflows/agent-harness.yml) currently
filters push branches and resolves siblings by branch or main. Add an explicit verification
path for these PRs. [linux-headquarters.yml](../../../.github/workflows/linux-headquarters.yml)
currently gives the image job package write permission, skips the publish step on PRs
and publishes on main pushes. Split permissions and review the main-push effect with
the owner before the pilot. If publication needs a separate decision, enforce that gate
in the repository before merging. Apply the same audit to each sibling.

**Proof.** Capture the head, base and actual tested commit and tree. GitHub Actions can
test a synthetic merge commit on a PR. Validate its parents and resulting tree independently
from the PR head. Associate each required check with the reviewed workflow, trusted producer,
event, repository, run ID, attempt and tested inputs. Verify the checkout actually used.
An unbound green check, skipped required job, filtered workflow or missing report leaves
verification open. [GitHub PR workflow semantics](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#how-the-merge-branch-affects-your-workflow)

**Wake and recovery.** Authenticate webhooks against the raw payload, deduplicate by
delivery identity, durably enqueue and acknowledge. Re-read authoritative state under
current access. On startup, reconnect or missing notifications, scan open operations
with a bounded cursor, backoff and rate limits. Offer an authorized refresh. Never
require an agent polling loop or a publicly reachable developer workstation.
[Webhook validation](https://docs.github.com/en/webhooks/using-webhooks/validating-webhook-deliveries)
and [delivery recovery](https://docs.github.com/en/webhooks/using-webhooks/best-practices-for-using-webhooks)

| Observation | Required transition |
|---|---|
| Required check fails or QA returns a finding | Attach exact evidence to the original work. Route code defects to the author and infrastructure holds to the authorized owner. Preserve the original retry budget. |
| Head or base moves, reviewer requests changes, or a run is superseded | Withdraw readiness. Recompute the affected candidate and invalidate evidence depending on changed inputs. Unrecognized branch writes require human reconciliation. |
| Required checks, technical review and QA pass | Offer the maintainer the verified PR and evidence. Hold completion while awaiting their decision. |
| Closed without merge, access revoked or company paused | Preserve history. Block writes and show the owner the actual state. Reopening requires current checks and authority. |
| Merged, including while offline | Record the provider's merge independently of acceptance. Verify repository, PR, approved head, target, actual merge commit and content against the tested base and tree. Record one integration receipt and advance normal acceptance only on a match. |
| Premature merge, differing content, unproven squash/rebase or merge queue result | Show merged with verification outstanding. Reproduce checks and independent review on the actual landed revision. Preserve unmet human decisions and raise unauthorized effects for owner disposition. Never auto-revert, invent approval or silently close work. |
