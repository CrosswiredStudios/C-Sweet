# Prism Breaker pipeline and QA, 15 December 2026

## Observed run

The assigned builder proposed a web pipeline around 07:55 Pacific. Sprint execution allowed managed browser reviews while the definition was still proposed. The owner could see the activation control in Project Delivery, but Overview omitted this decision. Ticket 11 used source verification. Tickets 15, 17 and 12 waited for a QA site.

## Human intervention

The owner enabled the proposed definition around 09:56. The subsequent builds failed at the Office gateway before running the project. The submitted workload encoded `workloadId` where the signed workload reader expected `WorkloadId`. At 10:17 tickets 15, 17, 12, 14 and 16 had queued reservations on failed builds. No ticket, merge, approval or reservation was changed during diagnosis.

## Recovery to verify after deployment

The build broker uses the Office serializer. On the next reservation check, an exact legacy rejection can requeue once on the same QA reservation for the same project, repository and commit. The original exhausted build remains in the audit trail. The new submission receives normal authorization checks and retry limits. Other failures stay visible to the owner.

Verify the new build reaches Office, a site is pinned to the original integrated commit and the assigned QA reviewer claims its stage. Confirm no extra merge, reservation or sprint start. Automated regression results are separate from live delivery evidence.

## First restart and second failure

The owner restarted Debug from Visual Studio at 10:57. Six retained reservations, including ticket 18, each advanced to retry 1 and reached Office. The gateway accepted their workload identities. Windows Office Node reported an invalid repository URL. All six assignments referred to one private Internal Git repository with an empty clone URL. None of the builds started a guest or acquired a build claim.

The corrected Office descriptor uses a non-routable HTTPS identity for the private repository. The released guest only accepts the source URL and commit keys and generates a GitHub-shaped fetch request. Headquarters translates a build-specific alias inside the broker. The alias cannot reach the network. Only the exact build and commit with a trusted private source handler can read the GitHost snapshot. GitHub repository builds retain their existing URL.

Recovery is restricted to an exhausted, unstarted Office rejection containing the old empty descriptor, matching runtime, build and commit on private Internal Git. A valid descriptor or started assignment cannot take that path. Confirm a fresh assignment, site receipt and independent QA pickup after the next restart.

Ticket 13 is separate. The author resolved the previous integration conflicts and Technical Review approved revision `812f8e8`. GitHost returned HTTP 409 at 09:38 before a promotion receipt was recorded. No manual promotion or ticket rework was performed.

## Second restart and observed recovery

The owner restarted Debug from Visual Studio at 11:15. Headquarters read the current branch and checked for the original promotion receipt. At 11:18:18 ticket 13 advanced to Technical Review on the same published source `812f8e8` against the newer story `7d341ab`. Victor claimed that review at 11:21:55. The original HTTP 409 did not authorize a merge. GitHost now returns a structured diagnostic for branch requests. Only explicit lock contention permits one ordinary retry. The legacy unstructured failure allows read-only reconciliation and fresh review on target drift.

All six QA reservations advanced to retry 2 on their original commits. Office accepted the corrected descriptors and started guests. The guests then reported HTTP 502 before the build provider claimed work. Debug AppHost omitted the GitHost connection for Execution Gateway, which handles the private snapshot request in `ExecutionBrokerSessionRunner`. AppHost now supplies that connection inside Headquarters. No repository credential goes to the guest. A full AppHost restart is required to change the process environment. Check actual build claims, the pinned QA site and reviewer pickup separately.

At 11:24:19 Victor approved ticket 13 against the current story. The integration step detected conflicts. Adrian published a new revision at 11:28:34 after resolving `src/main.ts` and `src/scenarios/registry.ts`. Independent review was dispatched again.

By 11:31 all six original reservations were attached to exhausted workloads. The exact 502 diagnostic, started guest, zero provider claims, absent output digest and matching private descriptor were verified on all six. The corrected launcher can recover that combination once per pipeline and commit. A different error, claimed build, returned artifact, mismatched repository or repeat failure must remain visible for review.

At 11:34:15 Victor claimed the new review. He approved revision `8f8fc23` and the integration step recorded one completed receipt for `123bda00` at 11:35:09. Rohan's QA stage then waited for a site from this new commit. This seventh reservation encountered the same gateway failure on its first submission. Coverage includes fresh submissions and cohorts with earlier descriptor failures.

## Gateway recovery and remaining dependency issue

The owner restarted the full Visual Studio Debug AppHost at 11:56. Execution Gateway started at 11:57:14. All seven reservations recovered automatically, with one build per retained merge commit. Each provider claimed its build once. Eight sprint tasks had eight completed integration receipts. No one edited a task, changed the approved pipeline or replayed a merge to produce this result.

At 12:00 all seven builds for tickets 12 through 18 had reported `node-toolchain-failed`. The Node provider's offline restore returned `ENOTCACHED` on `vite-8.4.4.tgz`. No site or QA lease followed. The only certified adapter was `node-typescript.v1` 1.1.0. Office image preparation uses Vite 7.3.6 in the fixture locks. The project had no approved Compute package list and this build path does not consume Compute restore grants.

Readiness ticket 26 recorded the product build as non-executable on an empty repository. It passed review for documenting the evidence. Provider certification and that report did not establish a successful build with the project's eventual lockfile. A future check should verify offline restore against the first real lockfile and after dependency or image changes. Preserve the source revisions and require an approved dependency supply path before retrying. No dependency versions, grants or network settings were changed.

## Package recovery intervention

Node TypeScript 1.2.0 was published with a bounded offline retry. `PipelinePackageReview.ReviewAsync` groups the waiting commits and computes the missing project grants from trusted snapshots. The owner can review those exact tarballs, hashes and any provider change from Project Delivery. `BuildPackageRestore` checks the current build lease and project permissions even on shared cache hits. The approval transaction schedules recovery on the retained revisions.

Verification after installation requires an eligible provider, an owner decision on any new pins, a successful site build on each affected commit and a QA claim. Count build attempts separately from integration receipts. Publishing a provider or passing a fixture alone does not demonstrate live recovery.

## Shared service and provider update

The installation came from a GitHub release. Its review link went to account management for a service without accounts. The published bundle preview matched the service and business, but staging correctly rejected the change of source. No new provider was activated by that attempt. The release review now uses the original repository, checked version and commit. A resumed review can reuse the staged revision after verification.

Read-only inspection of commit `123bda00` found 63 distinct lockfile tarballs with public registry paths and SHA-512 pins. Nineteen matched Linux x64. The owner review covers the project lockfile set. The provider filters by guest platform before requesting content.

`VerifiedPackageService.FetchAsync` shares verified public bytes across QA builds and Office Compute requests on the same Execution Gateway. The 256 MiB memory cache expires idle entries after 30 minutes and starts cold on restart. No grants are cached. Concurrent misses for a pin share a download. Compute uses the signed dispatch, current dispatch lease, Office pool and two live grants through `ComputeDependencyAccess.FetchPackageAsync`. QA uses the current claim, installation, project pins and certification through `BuildPackageRestore.AuthorizedAsync`. Deploy Headquarters before Office. Existing Offices retain their previous restore path until updated.

The installation, owner decision and subsequent QA claims are separate from the automated tests. Preserve the original work and check each reservation against its original commit after recovery.

## Owner approval and observed recovery

The GitHub-backed update installed Node TypeScript 1.2.0. Six Office certification fixtures passed on the existing image. The owner explicitly authorized the 63 npm URL and SHA-512 pairs for this project and retry of the seven original commits. The operator used Approve and resume builds once in Project Delivery. The resulting pipeline revision was 2. Seven reservations retained their original commits with one retry each.

Between 13:00 and 13:05 Pacific all seven retries restored dependencies and stopped at the missing lint script. QA had no playable build to claim. The Phaser recipe calls the sample's TypeScript check lint. These commits call it typecheck. Their test command also differs from the recipe's test and smoke setup. No check was waived, no alternative recipe was approved and no project source was changed.

## Team build selection

The feasibility decision selected Phaser. The SDK independently ranked frameworks from words in the plan. The commits use Vite and TypeScript. A keyword match cannot resolve that divergence. The team must reconcile the build with its technical decision. An owner can reserve the decision or choose whether to authorize a proposed change.

For new assessments, PipelineAssessment.SelectedPipeline reads only the selected decision option. ProjectPipelineClient validates availability and passes the exact selection to the builder proposal. PipelineAuthority.DelegationGapAsync checks that decision again before delegated activation. Existing owner approvals stay in force. A legacy provider-only decision cannot authorize a new automatic selection. The restart tests exercise an unrelated recipe and output directory with conflicting planning text. They do not demonstrate live QA recovery.
