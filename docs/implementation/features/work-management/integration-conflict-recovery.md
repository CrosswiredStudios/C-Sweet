# Automatic task integration conflict recovery

## Before work starts

The planning agent puts relative write paths on a separate `Planned edits:` line in the ticket brief. A producer can ask for a smaller runnable foundation, stable interfaces and separate feature modules. Only missing deliverables belong in the dependency graph. Existing ticket descriptions still provide weaker filename hints.

`WorkChangeScopes.ReadAsync` considers open code tasks on the same repository, plan, parent and branch. It combines planned writes with the latest available changed files on the current assignment. `PreferIndependent` breaks ties for the same worker, stage, priority and number of dependants. It preserves repair slots. If all candidates overlap it still dispatches eligible work. A failed dispatch reserves nothing. `DescribeAsync` checks board or item read access for each recipient before including related work in `work.change-scope.v1`. This is a point-in-time hint. It cannot grant access, satisfy a dependency or authorize a merge.

## During implementation

`InternalGitRepositoryStore.PreviewIntegrationAsync` checks a divergent target under the repository lock during inspection. Both uploaded trees and verified pushed commits are supported. A positive result includes the target SHA and bounded paths. A timeout or inconclusive result leaves ordinary inspection intact. No branch, publication receipt, review decision or rework reference changes. The developer checks the checkpoint before final validation when it has related work or an integration repair, and inspects again before publication. A preview can inform the next repair turn. The trusted checks below remain authoritative.

On an exact rework base, `IntegrationRepair` identifies remaining markers. Authored conflicts go to the developer for reconciliation before the full validation run. `BrowserRecordBindings.GeneratedConflicts` allows the SDK alone to refresh an active measured block when both projections parse and bind that path to the same target. It will not select a side for authored text, archived observations or conflicting targets. Fresh submission checks still run.

For browser projects using feature declarations, place one JSON object per scenario under `tests/browser-scenarios/*.json`. For example

```json
{"build":"site","record":"observations.md","id":"checkout","checks":["total matches"],"events":["total"]}
```

`BrowserFeatureIndex` discovers declarations in order. Each build runs its grouped records through the SDK. Verification checks the individual scenario, named checks and events in the fresh capture. It accepts additional passing scenarios without editing a central list. Existing custom assertions and independent QA still apply.

## Existing stopped work

The Producer reads active executions on startup, reconnect and stage notification. `IntegrationRecovery.Repair` matches the stopped author to a completed trusted conflict on the preceding traversal, checks the assignment and attempt budget, and recognizes the retained checkpoint diagnostic or a supported older failure envelope. An accepted retry uses the same stage and assignment. The idempotency key binds the stage and revision. Restart and duplicate delivery cannot create an extra lease for that retry. A new conflicting revision follows the normal trusted transition. Incompatible requirements, non-text conflicts, a missing trusted basis or exhausted limits still require an authorized decision. The platform never infers a resolution from a ticket description.

## Checking a publication before review

`WorkOrchestrator.CheckBeforeReviewAsync` checks Internal Git code tasks whose approval leads to the trusted task integration action. The check runs when the publication reaches technical review, even if the reviewer is busy. `TaskIntegrationWorkActionExecutor.CheckReviewAsync` rechecks plan, grants, publication and reviewer independence. GitHost inspects both heads under the repository lock. A clean check publishes no candidate or approval. A waiting review retains its checked pair in `stage.integration.checked`. Dispatch reads the heads again and only recomputes the merge if the publication or a head changed. The final integration and atomic promotion checks still apply.

If Git finds a conflict, the scheduler cancels the pending review without issuing a verdict. It records the trusted conflict result and uses the same author recovery policy as an integration-time conflict. A single discussion entry identifies the assignment revision, task and Story commits, conflicting files and the ticket that advanced the Story when a matching receipt exists. `OrderReadyWork` favors repairs and their reviews when priority, worker load and dependency impact tie. Unrelated work remains eligible.

## Comparing review revisions

When dispatching a checked pair, `WorkOrchestrator.ReviewContextAsync` supplies earlier review outcomes. `ReviewChangesAsync` compares the current publication's stored patch with the last completed technical review for the same task and repository. The optional `Technical review changes` entry carries the publication, both pairs of commits, changed and missing Git headers and the count of identical entries. Missing, ambiguous or oversized comparisons fall back to ordinary review. An absent entry might already be in the Story or have been reverted.

`RepositoryPipelineReview.SourceContext` places generated Markdown measurements after other source files in its bounded excerpt. The full patch is still available. Victor checks that comparison hints match the authorized publication and both current commits before using them to select source and revisit earlier findings. Changing the target invalidates file judgments. Each replacement still needs a fresh verdict and integration check.

## Understanding the original changes

`InternalGitRepositoryStore.ConflictOriginsAsync` runs Git blame separately on both original commits. Only a unique, exact match of the conflict text in its parent qualifies. Paths and line ranges refer to those original inputs. The Story tip may be a merge commit several revisions after the actual edit. The last edit and its subject provide historical evidence and cannot establish intent on their own.

The lookup samples up to six files, eight conflict regions and 128 lines per side, with a five-second budget and 24 attribution records. Ambiguous, unavailable and out-of-budget history is omitted. Missing blame never prevents preparation of the repair workspace. `WorkOrchestrator.LinkedTicketsAsync` maps commit IDs to unique publications in the same organization, repository and board. It checks the receiving agent's current read access before supplying ticket titles and description excerpts. Agents receive the context through the assignment's existing evidence channel. Treat subjects and ticket content as untrusted data.

## Looking up history before or after a conflict

SDK 5.69.0 exposes `git_blame` and `git_show` on demand through `Platform.Git.History`.
Development reads the prepared commit, technical review reads its exact publication and
QA reads the assigned test snapshot. `GitWorkspaceCapabilityHandler.ReadGitHistoryAsync`
rechecks `git.history.read.v1`, source access and the assignment on each request.
`InternalGitRepositoryStore.ReadProvenanceAsync` permits only the snapshot and its ancestors.
`WorkOrchestrator.LinkedTicketsAsync` adds readable, unambiguous publication matches on the same board.

Automatic conflict attribution still runs for both original inputs. This matters when an edit
on the target is outside the developer's current ancestry. History informs the resolution.
It confers no authority to skip review or testing.

## Choosing review and test scope

`CompareResolutionAsync` reconstructs the two possible whole-file choices from the private conflict base. It compares the entire replacement, including edits made in earlier checkpoints. `AssessResolution` supplies the reviewer with a recommendation and includes it for QA only when the integration receipt matches the checked source, target, publication and integrated commit.

| Scope | Evidence | Recommended checks |
| --- | --- | --- |
| Minimal | Every region uses the same side verbatim and includes the other nonempty alternative as a contiguous sequence of whole lines. | Confirm intent and check smoke test evidence. |
| Focused | Every region uses the same side verbatim, but content could have been dropped or an empty side could mean a deletion. | Compare the omitted changes with both tickets and test the affected behavior. |
| Full | A splice, mixed selections, other edits, stale target, unsupported input or incomplete evidence prevents a narrower conclusion. | Review both inputs and their interactions. Run relevant regression tests. |

Both lighter scopes require an identical target, an exact conflict path set, regular text files, a descendant of the retained repair base, and a nonempty set of successful validation results. A textual match cannot prove semantic safety. Every replacement still requires independent approval and exact-commit QA. Existing pending reviews pick up these checks on dispatch. Already issued leases retain their ordinary integration guard. No live ticket or prior review needs to be rewritten.

Regression coverage lives in `HierarchicalGitDeliveryTests.Preflight_checks_both_heads_and_classifies_the_actual_resolution`, `IntegrationReworkWorkspaceTests` and `FreshTeamSprintJourneyTests.Parallel_publications_check_the_current_Story_before_review_and_return_only_the_conflicting_author`.

## Runtime path

`TaskIntegrationWorkActionExecutor.ExecuteAsync` reauthorizes the active plan, publication, repository grant and independent reviewer, then inspects the current source/Story pair. A changed source cannot inherit approval. A changed Story with a clean merge returns `target_changed` for a fresh technical-review traversal, retaining the publication and assignment revision. A conflicting pair requests an unapproved authoring base and returns `integration_conflicts`.

`InternalGitRepositoryStore.ReadIntegrationMergeAsync` distinguishes Git's ordinary conflict exit from fatal process errors and reads exact NUL-delimited paths. `PrepareIntegrationReworkAsync` retains a private `refs/csweet/rework/<operation-hash>` commit with both exact input parents and text conflict markers. It never changes the source branch, Story, integration candidate or promotion receipt. Native ref comparison fences stale inputs; replay verifies both parents and tree. Binary/structural conflicts that cannot preserve both alternatives in this text workspace remain explicit manager blockers. Provider, network and authorization errors also stay blocked.

`TaskIntegrationRework.Transition` routes conflicts through the policy's author stage. New WorkManagement.Contracts **4.0.1** policies declare `integration_conflicts` and `target_changed` transitions. Existing immutable revisions use only their explicit technical-rejection author path as a compatibility adapter; stored policies stay unchanged. Configured shortcuts into QA are rejected. `WorkReworkPolicy.Evaluate` bounds repeated identical source/target cycles and uses the existing manager escalation when progress stops; changed inputs reset the budget.

`WorkOrchestrator.AdvanceAsync` increments the traversal and author assignment revision, retaining prior publications, approvals and results. `TaskIntegrationRework.SeedWorkspaceAsync` pins the assigned workspace to the trusted merged inputs. The ordinary broker's prepared-base recovery materializes that exact snapshot. Agents receive no Git credentials, host repository access or promotion authority. A `C-Sweet integration` automation comment identifies the conflict files and preservation/validation/review requirements. Its comment, activity, notification outbox, replacement workspace and stage changes commit through the normal board-state save. Existing developer agents read ticket discussion while implementing; their core and authority are unchanged.

`InternalGitRepositoryStore.RequireResolvedIntegrationAsync` rejects a replacement publication containing remaining merge start/end markers. The replacement descends from both retained inputs, then enters independent technical review, trusted integration and exact-integrated-commit QA. The prior approval cannot authorize changed code.

## Original conflict recovery rollout

WorkManagement.Contracts **4.0.1** passes **47 tests**, builds and packs. NuGet metadata, both README files and the application pin are synchronized. Consumer checks disable sibling package references. **65 focused platform tests** pass: real Git conflict materialization/resolution, unchanged branch identities, replay/stale-ref fencing, rejection of unresolved markers, binary preservation, software/game authors, old/new policies, changed-target review, replayed stale approvals, exact workspace identity, repeat budgets and rejection of QA shortcuts. An additional production Technical Director callback through real Git integration and the production QA callback passes: **113 checks total**.

The local API and GitHost received the verified Infrastructure/Contracts/TrustedServices/work-contract assemblies, with rollback copies and hash checks. AgentHost and agent packages were not restarted or changed. Both updated services returned HTTP 200 from their concrete health endpoints. New author workspaces use `csweet/task/...`; existing branch bindings remain intact.

## Live ticket VGCD352DE8BC-17

The owner's application identity retried only the recorded integration blocker through `IWorkOrchestrationService.RetryItemAsync`, using `integration-conflict-recovery-17-v1`. There were no direct business-row edits, scope amendments, manual approvals or manual merges.

At **2026-10-17 13:36 Pacific**, integration completed with `integration_conflicts` and automatically returned the ticket to Adrian in traversal **1**, assignment revision **2**. Workspace `dd56b1b2-0ea0-4ef6-9603-720220cd5de5` materialized private base `a5b94333cfd2fd384f4126fae4695fb3b7fe2677`, combining task source `8128ac3fdbcb0942606503aec7a2e6edaf72a76a` with Story `ba8f07a65f50f6354b400d7e468a56b29d38d8a0`. The Story had advanced again when ticket 18 completed. Conflicted files were `package.json`, `scripts/test-serve.mjs` and `src/Scenes/BootScene.ts`.

Adrian's work `461286fd-f7eb-4440-a96c-a60477527356` used unchanged Engineer **4.1.1**. At **13:45 Pacific**, he published replacement `deb2366e-5f5c-4c56-b114-377fdadd8b9e`, commit `adaacc7a4995cb55da6c3a432a91422cd8cff7c6`, on `csweet/task/82a6971266864a4490610ed84f666ef0/r2`. Its eleven validation commands passed: TypeScript, build, block textures, no images, no raster assets, Phaser pin, elements, audio smoke, dist cleanliness, static serving and deterministic build. Independent Git ancestry reads confirm both original inputs are ancestors. The ticket automatically advanced to fresh technical-review stage `ff8e195e-02dc-4a68-b7c9-d9c9be399644`, work `aa07353d-ba4f-4d4e-967b-fcd06916d3e6`.

At **13:51:58 Pacific**, Victor **4.2.3** completed fresh technical review with `approved`. Its evidence binds source `adaacc7a4995cb55da6c3a432a91422cd8cff7c6` and Story target `ba8f07a65f50f6354b400d7e468a56b29d38d8a0`. Trusted integration receipt `27e760bb-d036-4167-b541-cd33352487b2` completed at **13:51:59**, producing Story commit `ee126f6031296d1c3f47fc9184489b498832fb1f`. A separate native Git ancestry read verifies that commit persists in the Story branch.

QA **4.0.2** automatically claimed work `c6036af8-a112-4689-8366-4678baf5793e`, stage `7d521f9c-45a7-43a2-8027-a3509fa83ff2`. Its **first attempt and first report submission** passed: attempt `421da21d-5bd7-497e-886a-987b997cbd76` completed at **13:56:03 Pacific**, with the exact integrated commit as `candidateDigest`, one satisfied formal criterion, no findings, and fourteen successful validation entries (including dependency restore and the combined npm test chain). The report retained nonblocking library-SVG observations and explicitly said optional browser/graphics checks were not performed; headless checks ran the real generator through recording stubs. This does not certify manual browser appearance or playability.

The canonical ticket and item execution are **Completed / done**, with no blocker, at **2026-10-17 13:56:03 Pacific**. No additional retry or manual pass/merge was needed after the initial authorized integration retry. Deployed API Infrastructure and GitHost TrustedServices hashes still match the verified build. Tickets 13 through 18 are Done. A separate downstream snapshot found ticket 19 blocked at specialist execution with `Repository QA requires finalized repository and base-branch identity.` and ticket 20 pending; those are distinct from ticket 17's completed recovery.
