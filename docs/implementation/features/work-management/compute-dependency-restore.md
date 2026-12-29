# Compute internet access and dependency restore

## Managed npm restore and project approvals

`DeliveryComputeTest` chooses the offline path on an Office advertising
`office-npm-restore-v1`. Other providers and saved networked requests retain their existing
terms. Apply the `ProjectPackageRestores` migration before serving the new API.

A human organization owner can review each pinned registry URL and SHA-512 digest in
Compute. The one-time option authorizes one workspace recipe until success or revocation.
Project approval adds exact pairs to `ComputeProjectPackages` for that project. Approval
does not extend to other versions, different sources or replacement bytes. The list can
include optional packages for other platforms. Revoking the project list also revokes
outstanding grants derived from it. Independent one-time decisions remain in force.

When a human owner chooses **Allow for this project** in Overview or Delivery,
`SoftwareReviews.DecideAsync` also records the exact public npm downloads with
`ProjectPackageAccess.ApproveAsync`. The canonical registry URL must match the
library name and version and carry a valid SHA-512 integrity value. The decision,
project list, matching held restore grants and notifications commit together.
The broker still validates the offline workload and scopes access to its command
and dependency manifest. The project list survives workspace replacement and
applies to authorized agents on this project. Delegated decisions and **Allow once**
do not extend the project download list. Compute still supports independent
download permissions and revocation.

`OverviewIssueReader.SoftwareAttentionAsync` groups unanswered
choices by operation and shows up to 256 at once, enough for a managed npm
manifest. **Select all shown** selects only those displayed versions and revisions.
**Allow for this project** covers future matching uses. **Allow once** applies to
one operation. Neither choice authorizes a changed package.

`SoftwareReviews.DecideAsync` records the choices and the wake together.
`ComputeSoftware.WakeAsync` leaves a restore held while required libraries remain
undecided. Dispatch still validates current permissions, inventory and download
authority. If a replacement operation requests the same unanswered items, the
old request revision becomes stale. Prior one-time permissions stay with their
original operation.

`PipelineBuildDispatch.Due` also discovers blocked repository builds with queued
QA on the same commit. `RepositoryBuild.RecoverRestoreAsync` verifies the saved
Office receipt, zero dispatch attempts and confirmed teardown. For a project
without a download policy it can recover a complete set of exact, project-wide
approvals made by a current human owner for that attempt. An explicitly cleared
list stays cleared. The old attempt and operation remain available for audit.
The original run advances one retry within budget and keeps its QA reservation.
The replacement checks the source, pipeline, software and compute authority again.

For older corrections, `WorkOrchestrator.RestoreSoftwareDiscussionAsync` can attach
the matching project permission record to an open QA discussion once both approvals
cover the exact pins. The evidence links QA's integrated commit and observed lock
digest to a verified restore from the original plan. The current reviewer can
report what this establishes. Package permissions alone cannot authorize a retest,
approve a commit or change a QA verdict.

After the assigned reviewer replies, `WorkOrchestrator.VerifyReportedSoftwareAsync`
reads the exact integrated commit through the authorized repository input service.
It compares the lockfile bytes to the validated restore and rechecks the current
project grants. A match adds one `software.approval.v1` comment to the same
discussion. It references the stopped attempt, commit and reviewer reply revision.
The build service never runs the old command to produce this record.
`CurrentSoftwareEvidenceAsync` rechecks the grants when issuing the independent
QA assignment. If coverage has lapsed, the assignment reports that permission is
unverified. The historical comment remains an observation at a point in time.

`ComputeBroker.SubmitWorkloadAsync` checks actor, installation, project, environment and
execution authority before issuing a scoped grant for a covered manifest. A new pin without
other covering authority creates an undispatched request. After approval the reviewer
resubmits that same request. Duplicate callbacks read its receipt. Authorization still
applies to cache hits and each block sent to the guest.

`OfficeTestSoftware.CoversAsync` and Compute 0.9.0 share the exact
`ComputeReviewTools.Preflight` script. Source assembly pins the guest tools.
`ComputePackageProxy.IdentifyReview` recognizes the subsequent canonical recheck
before the SDK review directory change. It verifies the tools again before warming
the cache and preserves the original signed command for installation. The old
unwrapped SDK command remains supported. An arbitrary script containing a directory
change does not qualify.

`ComputeDependencyAccess.CheckOfficeAsync` reconstructs the signed dispatch through
`ComputeSoftware.CheckAsync` for each permission check. The package route uses the
same verifier, including before and after a cache lookup or download. Both check
the active dispatch ID and lease. Restore grants still bind the original recipe.
`ComputeBroker.RequireActorActionsAsync` checks all required capabilities together
on each request. No previous permission decision authorizes the next block.

`ComputePackageProxy` runs npm with only the two manifests in a disposable container
without an external network adapter. It disables install scripts, auditing and the update
check for that step. npm selects the target platform's dependencies. The provider maps each
exact path to a validated npm tarball, verifies its SHA-512 and transfers binary data over
the VM channel in blocks up to 512 KiB. Each 4 MiB segment opens a connection below the
8 MiB relay limit. Continuations must match the path and next offset. The in-memory
cache holds up to 256 MiB and 1,024
entries. The 32 MiB single-package and 192 MiB total transfer limits still apply. The
original signed command checks the archive and lockfile and runs the actual offline install.
Custom commands without the managed review archive use the older fixed-offset transport.

`OfficeComputePartition` passes the gateway download and `ComputeRestoreProgress`
to the installer together. Local progress advances with every verified block.
The first advance is reported immediately, later reports are coalesced for three
seconds and the last offset must be acknowledged before the final authority
check and installation. A rejected progress report stops the restore.
`ComputeDependencyAccess` stores verified bytes, interval throughput and the last advance
with the dispatch lease. A repeated offset cannot refresh them. `DeliveryRestoreActivity`
matches the saved compute wait to the current candidate, reviewer, project and generation.
The ticket and Current Activity can therefore show progress after the agent has yielded.

For an already rejected legacy fetch with no command receipt, use the project's Delivery
recovery action after upgrading the provider. `IsInterruptedManagedRestoreAsync` checks the
failure, candidate, command, workspace and prior wait. Recovery preserves the old attempt
and starts fresh validation. It grants no package access or acceptance. A changed candidate,
mismatched receipt, or actual npm failure requires separate review.

Upgrade Headquarters and its Execution Gateway together before installing Office
0.20.8 with Compute 0.9.0. Drain the Office before upgrading. A running transfer
keeps its current provider. After the automatic retry is exhausted, the owner
can use **Delivery → Resolve blockers and recover → Recover unfinished operations**
for the unchanged candidate. Check for one new restore, an exit-zero install
receipt and subsequent validation before treating the issue as resolved.

`OfficeTestSoftwareTests.OnlyExactSdkTestStepsReachTheVerifiedOffice` exercises
the SDK callback through signed dispatch. To measure the gateway with a disposable
loopback PostgreSQL server, set `CSWEET_COMPUTE_TEST_DATABASE` and run
`ComputePostgresTests.Signed_Office_restore_streams_verified_blocks_and_persists_final_progress`.
It times approved synthetic bytes through the proxy, signed in-process gateway
checks and durable progress into a memory buffer. Registry, VM and npm time are excluded.

`HierarchicalProjectDelivery.IsValidatingRelease` allows explicit independent scope during
build or quality validation once other scopes finish. The Producer checks the proposed
dependency chain and the SDK checks published board dependencies before staffing. A blocked
release, open finding, unresolved correction, shared epic, pending sprint acceptance or
final project acceptance remains a boundary.

## Historical networked development path

At the owner's request, new Node readiness runs use ordinary compute internet access. SDK 4.9.0 `DeliveryComputeTest` identifies the exact Node source before provisioning and durably records an `outboundOnly` request. `StartNetworkRestoreScript` starts ordinary `npm ci` as a durable guest service with no overall installation deadline. `ObserveNetworkRestoreScript` reads progress and the atomic exit result using short commands; runtime restarts and lost launch replies resume the same job. Missing compute or outbound grants produce an explicit wait. Source ZIP and lockfile hashes, actual tests/build, HTTP proof, adjacent publication receipts and independent acceptance remain required. Existing saved operations keep their original terms. See the managed Office path above for current offline behavior.

`HyperVComputeDriver` supports `None` and `OutboundOnly`. The latter uses the installed development NAT switch, one fixed adapter, stateful public IPv4 egress and fixed private/metadata destination blocks with narrowly scoped resolver/DHCP exceptions. The agent supplies no host switch, interface or command. Other network modes remain unsupported. `ComputeDispatchVerifier`, `ComputeBroker.SubmitWorkloadAsync` and `ComputeDispatchAuthorizer` require independent current outbound authority for ordinary commands and previews on a networked VM. Preview port limits apply to their separate inbound/publish grants; an outbound grant does not grant publication. New instance-bound preview constraints accept the VM's network specification without becoming an outbound-action grant. The fixed switch is a development-host option; arbitrary host routing, public endpoints and provider-agnostic network management are outside this change. Hyper-V's [extended ACL documentation](https://learn.microsoft.com/en-us/powershell/module/hyper-v/add-vmnetworkadapterextendedacl?view=windowsserver2025-ps) documents the stateful rules and priority ordering.

`ValidationScript` retains verbose npm test/build output in the guest's `validation.log`, returns at most 6,000 diagnostic bytes on failure and leaves stdout available for the final exact-source HTTP marker. Generation 48's prior installation actually succeeded, and generation 49's validation exited zero, but its 8,192-byte capture was truncated before that marker. `IsTruncatedComputeValidationAsync` permits only owner-triggered processing recovery after checking the authenticated rejected stage, exact historical SDK script/epoch/request identity, truncated successful receipt and adjacent successful pinned restore. It reads retained metadata, never retired-reviewer source authority, and records no acceptance. Every fresh Release gate still runs. Substantive failures, unrelated findings, script/key/source/generation drift or missing installation evidence prohibit that compatibility recovery.

## Earlier managed transfer path

## Failure and supported path

`DeliveryComputeTest` previously ran `npm --offline test` in a fresh source mount without restoring dependencies. The Node base image has no project dependency cache, and the Hyper-V compute provider intentionally provisions no network adapter. An agent's execution-workspace dependencies do not cross into that separate VM. Breakout Resonance's exact release candidate stopped while reading `node_modules/phaser/package.json`.

`ComputeWorkload.NodeDependencies` now provides a managed public npm ingress path. `DeliveryNodeDependencies.Read` reads npm lockfiles 2/3 from the authorized exact source archive, retains the lockfile SHA-256 and deduplicates exact HTTPS tarball URLs with SHA-512 integrity. Local/git dependencies, other registries, unpinned or conflicting integrity and excessive dependency sets fail explicitly. This implementation supports `registry.npmjs.org`; it is not general VM internet connectivity.

## Authority and execution

`ComputeBroker.SubmitWorkloadAsync`, `ComputeDispatchAuthorizer` and `ComputeDispatchVerifier` require independent `compute.execute.v1` and `network.outbound.v1` authority for managed restore. Installation declarations do not grant access. `ComputeGrantConstraints.AllowedDependencyRegistries` permits a registry-limited grant; such a grant cannot authorize an outbound-network VM. A broader existing outbound grant may cover the fixed registry operation. Environment, organization, installation, project, current revision, expiration and resource constraints remain enforced independently for each contributing grant.

`ComputeDependencyAccess.AuthorizeAsync` requires a current enrolled-node proof and the exact in-flight operation. It rechecks the current generation, lease, desired state, installation and recorded grant identities/revisions. `ComputeNodeDependencyInstaller` checks this permission before each download, after verification, during large transfers, before populating the guest cache and before the requested command. Revocation, ownership/generation drift and unavailable authorization stop further work. Grant edits save their notification outbox with the grant/audit changes; compute events remain wake hints rather than authority.

The provider fetches public-registry HTTPS tarballs and rejects redirects, proxies, credentials, private or metadata addresses, oversized responses and hash mismatches. Each package is limited to 32 MiB and the restore to 256 packages totaling 192 MiB. The host verifies registry bytes against the lockfile SHA-512 and transfers them to the offline guest at fixed 18,000-byte offsets. A fresh restore verifies each retained tarball or aligned prefix against those bytes before continuing. Each new chunk must pass a guest readback hash. npm populates its cache inside the guest, then `RestoreScript` checks the source ZIP and lockfile and runs `npm ci --offline`.

`ComputeReplayJournal.RunPhysicalAsync` resets the seven-minute inactivity timer when the verified byte count increases. The enrolled node reports progress to `ComputeDependencyAccess.ReportProgressAsync` for the current dispatch. A larger count renews the gateway lease for up to eight minutes, capped by the original grants and the workspace lease. Duplicate reports leave the deadline unchanged.

Owners can authorize an interrupted restore from the workspace in **Compute → Instances**. `ComputeNetworkGrantEndpoints.SetRestoreAsync` derives the scope from the recorded operation, including the assigned installation, project, workspace, registry, lockfile and the complete set of package URLs and integrity hashes. Its lifetime follows the workspace lease. The owner can revoke access while work is pending. `ComputeResultReconciler` consumes the grant in the transaction that accepts the successful restore receipt. Interrupted transfers can resume with the same approval.

`ComputeReplayJournal` retains its physical execution fence. Lost/unknown command outcomes cannot blindly replay. The dispatch reservation covers the bounded managed operation while its short-lived signed admission and fresh grant checks remain separate. Existing command/publication serialization stays byte-compatible when the optional dependency field is absent, preserving prior request and signature digests.

## Readiness and recovery

The managed Node web recipe runs real tests and the production build in the prepared source workspace, requires `dist/index.html`, serves the generated application in the isolated guest and obtains HTTP/candidate proof. `WorkDeliveryService.ValidateReadinessAsync` additionally requires the adjacent successful exact-source dependency restore, then adjacent validation and publication receipts. Cache population or installation alone never passes readiness, independent QA, technical review or manager acceptance.

`IsLegacyMissingDependencyFailureAsync` recognizes only the retained missing-Phaser result from the exact historical SDK script that skipped installation: current blocked scope/candidate/reviewer, solely that finding, the prior pending-operation identity, known failed command/exit/stderr, exact legacy script and current owned generation. Normal owner `RecoverAsync` may supersede that processing finding while retaining its rejected verdict and operation history. Fresh release validation is mandatory; real game assertions, altered scripts/findings and unrelated generations cannot use this path.

## Packages, verification and rollout

SDK 4.7.0 adds the typed optional dependency request and lockfile/restore coordination. Technical Director 4.3.0 requests separately granted outbound dependency authority. Producer 3.2.11 consumes the SDK and retains existing continuation authority. All immutable bundles match their exact packaged SDK and release-note versions.

`ComputeNodeDependencyTests` covers admission, registry limits, private destinations, signed dispatch binding, revocation/generation changes, byte verification, bounded transfers and original wire-digest compatibility. `DeliveryComputeGenerationTests` covers exact restore/build/publication proof and narrowly authorized legacy recovery. SDK `DeliveryComputeTestTests` covers restore sequencing, denied grants, lost submission responses and failed/unknown installation. `tests/ComputeNodeDependencyCache.Tests.ps1` proves an empty offline cache fails and two authored tarballs subsequently install from lockfile and pass real Node assertions without network.

Verification: 503 SDK tests, two sample tests, seven generated-template tests, 155 Technical Director tests and 377 Producer tests pass, with both agent self-tests. The broad platform run passed 793 and skipped ten conditional database cases; the explicit disposable-PostgreSQL run passed all 17 selected compute/health cases. The subsequent wire-compatibility regression is recorded separately in `node-restore-compatibility-tests.log`. Ignored rollout metadata and logs are under `.artifacts/stall-diagnosis/node-restore-*`.

The local API, AgentHost and execution gateway received isolated builds with rollback/hash checks. An initial gateway startup exposed its older WorkManagement Contracts 4.0.0 assembly; the tested 4.0.1 dependency and matching dependency manifests were applied, and all three services are Healthy. `scripts/Update-ComputeLocalProviderRuntime.ps1` updates only the three verified provider assemblies through Windows administrator consent, validates the protected installation before and after replacement and retains rollback copies. Enrollment, configuration, VM disks and journals stay in place. The final targeted HTTP/wire-compatibility/delivery run passed 59 tests, including original workload serialization/digest compatibility.

The first administrator-consent launch was canceled by Windows, without changing the installed service. On the owner's explicit retry, the updater's protected preflight rejected three new assemblies because the retained catalog still certified the old runtime hashes. Rollback restored the running old service. The corrected updater requires passing compute component acceptance, invokes the existing `repair-local` installer to attest the changed flat runtime against the unchanged enrolled image, checks that the provider configuration hash is unchanged, and renews only the catalog/provisioning certification. It backs up all three assemblies and protected metadata for rollback; no secrets or raw protected exception messages leave the installation.

At 2026-10-18 16:38:42 UTC the certified upgrade completed, all three hashes matched the staged tested payload, and `CSweet.Compute.HyperV` returned to Running. The installer acceptance run passed all 550 compute component cases with no skips. Its first attempt exposed a route-test fixture that omitted `DbContextOptions` under Development validation; `ComputeRegistryTests.Every_administration_route_requires_host_administration` now registers a real isolated in-memory context. A subsequent transient temporary-journal file lock was retained in diagnostics; the complete repeat passed. The normal owner recovery helper still requires the current installed agent runtimes' authenticated MCP sessions before creating the npm-only grant and resuming the plan. Actual release validation, independent acceptance and Sprint 2 activation remain separate live milestones. Main/public release and mandatory final-release QA remain gated.
At 16:42:12 UTC, after both current agent runtimes reconnected, the normal owner helper created the existing-environment/project-bound npm registry grant through `ComputeGrantAdministration`, resumed scope revision 3 through `ControlAsync`, and recovered the exact legacy missing-dependency processing finding through `RecoverAsync`. Story and Epic acceptance were retained. The resumed native Technical Director callback began transferring the exact candidate into the isolated environment, with successful fresh command receipts; Sprint 2 remained Planned pending actual release evidence and independent acceptance.

The first live managed restore completed with `outcome-unknown`; all fresh npm permission requests returned HTTP 200, and the release gate blocked rather than replaying uncertain work. One grant-enforced read-only guest diagnostic at generation 21 found partial tarball files (including an exact multiple of the 18,000-byte transfer size), no populated npm cache, healthy guest execution and free disk space. No installation, game test or readiness acceptance was claimed. The corrected provider writes verified chunks at fixed offsets, retries only those identical writes up to twice after a lost transport reply, and checks fresh authority before retrying. Cache population and the final caller command retain the no-replay rule. `ComputeDispatchIntake` keeps its discovery/claim deadline separate from an admitted operation's independently bounded execution and still passes shutdown cancellation.

`IsInterruptedManagedRestoreAsync` permits explicit owner processing recovery only for the exact uncertain managed-restore operation, current candidate, retained source/lockfile/package pins and current owned ready environment. At most one exact successful read-only diagnostic may advance the generation; arbitrary commands, unrelated findings, actual npm failures, application commands, altered lockfiles and foreign installations cannot use this path. The old unknown result and rejected verdict remain historical; recovery supersedes only that processing finding and requires every fresh Release gate. Four transport-loss/revocation cases, a discovery/execution budget case and nine exact-restore recovery cases were added; the targeted set passed all 68 cases.

The corrected source passed all 564 compute component/readiness/recovery cases with no skips in a serial acceptance run under Development service-provider validation. Parallel attempts exposed the retained Windows temporary-journal file-lock behavior and an asynchronous maintenance event-count race; those failures remain in ignored diagnostic logs rather than being reported as passing runs. The administration-route fixture now supplies its clock, audit context and isolated database options, so strict DI validation no longer depends on process environment. API, AgentHost and execution gateway received the tested recovery correction and are Healthy. The second certified provider update has been launched through Windows administrator consent; while consent is pending, the existing provider remains Running, scope revision 3 remains Paused, and the prior completed upgrade receipt does not match the new staged payload. The helper therefore cannot dispatch recovery prematurely. Main and integration both remain `259a361f7d567cbf8ba78709466a2b454ba4db1c`; Sprint 2 remains Planned.

At 17:07:20 UTC the certified transfer correction completed and the provider returned to Running with the new payload hashes. The initial processing-recovery implementation then correctly encountered a closed reviewer artifact grant. It did not export source or weaken artifact authorization. The corrected recovery path no longer requests source under a retired reviewer: it verifies the trusted pending operation, SDK candidate/rejection epoch, deterministic request ID, validated package pins and exact generated restore-only script. Fresh source reads and actual archive/lockfile checks remain mandatory under the new assigned reviewer. A regression explicitly denies the old evidence read while permitting only owner processing recovery, with negative epoch/request identity cases. The failed request preserved its finding and acceptance state.

The final source passed all 567 compute component/readiness/recovery cases, zero failures and zero skips, in the serial Development acceptance run (`closed-evidence-final-component.log`, `compute-final-recovery.trx`). At 17:15 UTC, current authenticated Producer 3.2.11 and Technical Director 4.3.0 sessions were verified. The normal owner helper reused the existing npm-only grant, resumed the plan through a fresh control receipt and successfully recovered the exact interrupted restore using retained operation metadata. The old unknown operation and read-only diagnosis remain in history. A new SDK rejection-bound recovery epoch now runs fresh source transfer and every independent Release gate; Sprint 2 activation remains a separate live acceptance milestone.

A second live attempt again stopped at about one minute. The initial transport diagnosis was incomplete: `ComputeReplayJournal.RunPhysicalAsync` still linked the entire physical effect to the short signature-admission expiry, overriding both the installer's seven-minute budget and the corrected intake deadline. The journal now continues to require fresh admission before and after persisting the execution fence. Only an actually executing, signed managed-dependency workload receives its fixed seven-minute setup window, derived from signed issue time and capped by every signed grant expiry and the signed environment lease. Plain commands and observation-only work retain the prior deadline. No signature/schema, grant, command timeout, lease or replay-fence relaxation is introduced. `ComputeManagedRestoreDeadlineTests` drives the real verifier/journal with controlled time: admission expiry does not kill admitted restore, budget/grant/lease/shutdown do stop it, late admission is denied, and recovery cannot execute it again. All 49 selected journal/transport cases passed before final component certification.

The journal correction was installed through the certified administrator updater and its service/hash checks passed. The next owner recovery attempt exposed a repeated-failure compatibility state: `RecordFindingsAsync` had reused the older already-Superseded finding, leaving the fresh authenticated rejected stage with no Open finding. `IsInterruptedManagedRestoreAsync` now accepts that empty-open-finding case only after the same exact current operation/candidate/epoch/recipe/environment checks; unrelated Open findings still prohibit it. It does not reopen or rewrite historical findings or verdicts. The repeated-processing regression passed with the historical record retained. Final verification passed all 574 compute component/readiness/recovery cases with zero skips (`complete-component-tests.log`, `compute-final-complete.trx`), and all three platform services are Healthy. The existing provider, grant and accepted Story/Epic remain in place while current runtimes reconnect for the fresh recovery attempt.

The next live restore reached the full setup bound rather than the admission deadline, but generation 39 still ended `outcome-unknown` after seven minutes. `ComputeNodeDependencyInstaller` had been using `dd bs=1` for every transfer and truncating/retransferring previously completed tarballs. It now writes at fixed 18,000-byte block offsets and verifies retained tarballs before reusing them. Registry downloads and integrity checks still occur under fresh authority; cache population and the requested installation command are never replayed after unknown outcomes. Three cache recovery regressions cover complete, partial and different same-length files, and the lost-reply tests reconstruct exact block-offset bytes. All 577 compute component/readiness/recovery cases passed with zero skips (`cache-final-component-tests.log`, `compute-transfer-final.trx`). The same certified provider updater applies the tested payload before normal owner recovery. Live Sprint 2 activation remains unverified until actual install/build and fresh independent acceptance finish.

Live checkpoint (2026-10-18, approximately 18:36 UTC): all 595 compute component/readiness/recovery cases passed in the current complete source closure (`network-current-certified-tests.log`, `network-current-certified.trx`), alongside SDK 505, sample 2, generated-template 7, Producer 377 and Technical Director 155 tests and both agent self-tests. SDK 4.8.1 NuGet metadata and implementation DLLs, Producer 3.2.12 and Technical Director 4.3.1 NuGet/bundle/source/version identities were verified. The tested API, AgentHost and execution gateway are Healthy. The certified provider update completed with matching payload hashes and its service Running. Normal installation services selected both new agent packages and authenticated current sessions were verified before recovery. The normal administration helper created only project-bound outbound and necessary provision/execute grants; existing instance-bound preview permissions remain separate. Automatic approval review rejected an earlier draft that also added unnecessary inbound/publication grants, and that draft did not execute.

Owner recovery of the exact truncated validation succeeded without acceptance, and the updated agent requested outbound-network environment `1f08870c-52b2-4717-8ab3-596fd47f257c`. Its initial provisioning failed with `provider-operation-failed`, before any game command. Automatic teardown was requested; do not claim cleanup until a confirmed result. The no-network environment `7c78ead2-c7f4-4212-bbe3-bd5283e697d1` and its actual successful installation/test receipts remain preserved. The first Windows administrator consent for `tests/ComputeHyperVNetwork.Tests.ps1` was canceled, so no diskless network component acceptance result exists. Run that fixed, disposable, never-started VM component test under Windows PowerShell 5.1 (matching `HyperVCommandRunner`) after renewed OS consent to obtain the specific setup failure; it reads no provider configuration or secrets and verifies ownership before removing only its own test VM. Do not repeat blind game retries or reuse already-consumed control/recovery keys. Provisioning/teardown and the retained SDK environment receipt must be reconciled before normal validation can resume. The owner control service paused scope revision 3 with a fresh `node-network-diagnostic-pause-v8` receipt. Story/Epic acceptance remains completed, Release gates remain pending, Sprint 2 remains Planned, and final QA/main/public-release restrictions remain intact. Live compute internet access and Sprint 2 are not yet verified.

Live Hyper-V repair (2026-10-18, 18:55 UTC): the administrator-authorized `ComputeHyperVNetwork.Tests.ps1` reproduced `Add-VMNetworkAdapterExtendedAcl` failing with duplicate settings (`0x800700B7`). `HyperVComputeDriver` now assigns distinct priorities to all 17 rules. The real diskless, never-started VM test passed all rules. `ProtectRemovedWorkloadAsync` restores the protected permissions of an owned partial allocation only for a fresh signed Destroy after confirmed VM absence; observation cannot change permissions or delete files. The host test also passed cleanup protection and hard-link rejection. The certified provider update completed with matching payload hashes and its service Running. A fresh broker Destroy physically confirmed teardown of the failed network allocation at 18:55:06 UTC; its original failed provision and superseded cleanup remain in history.

SDK 4.8.2 persists at most three replacement environment attempts before any upload or guest command and advances only after confirmed teardown. Producer 3.2.13 and Technical Director 4.3.2 were tested, packaged, installed through normal services, and authenticated current sessions verified. SDK 508, sample 2, generated template 7, Producer 377 and Technical Director 155 tests and both agent self-tests passed. The complete platform compute suite passed 604 cases with zero failures or skips before rollout. The next owner recovery exposed a stored-enum format mismatch: `IsFailedProvisionCleanupAsync` and `ValidateReadinessAsync` must deserialize `ComputeSpecification` with `ComputeProtocol.Json`, matching the broker's string enums. Their regression fixtures now use that actual persisted format. Sprint 2 activation remains a separate live milestone requiring a replacement network VM, ordinary npm restoration, exact-candidate readiness and fresh independent acceptance.
The persisted-format correction passed the full 604-case compute suite with zero skips (`network-wire-format-certified-tests.log`, `network-wire-format-certified.trx`). The current complete API/AgentHost/execution-gateway closure was deployed with rollback copies and matching hashes; all services are Healthy. After current runtimes reauthenticated, normal owner recovery succeeded at 19:04 UTC using fresh v10 control/recovery receipts. The accepted Story/Epic remain unchanged. The SDK requested replacement `e36538ef-2221-4a02-833e-0ec21e524327` under durable desired key `project-test-internet:cd352de8bc984db59e16d2f5dee3b30a:1`, after confirmed teardown of the original failed allocation. At this checkpoint provisioning is pending; readiness and Sprint 2 activation are not yet accepted.
The replacement VM reached Ready at 19:06:03 UTC. The existing `WorkDeliveryComputePending` provisioning wait contains no operation IDs, so `ReconcileDeliveryAsync` uses its bounded five-minute `RetryAt` fallback (19:09:32 UTC for this request); readiness does not immediately wake that empty-operation wait. This is observable scheduler latency, separate from provider failure. Do not manually manufacture a callback or acceptance to hide it. Command waits with retained operation IDs can advance when their operation completes.
The ordinary outbound path is now proven on replacement VM `e36538ef-2221-4a02-833e-0ec21e524327`: generation 10 installed 18 packages with normal networked `npm ci` in 3 seconds, and generation 11 completed tests/build and returned the exact candidate/archive `http-ok` marker with exit 0 and no truncation. Generation 12 local-link publication was blocked before dispatch (`dispatch-authority-denied`, zero attempts). Its instance-bound preview grants correctly allowed only this VM and port 8080, but `ComputeDispatchAuthorizer` counted the retained old VM against their one-instance limit. Instance-bound workload grants now count only their own instance; project-wide outbound quotas still count sibling reservations. Exact-key workload resubmission may reconsider only an authority denial with zero dispatch attempts, no lease/fence and the current Busy generation, after fresh authorization. It atomically re-arms the existing durable provider wake and retains the same operation/generation. Executed, unknown, completed or changed-generation operations cannot be replayed. `IsInstancePreviewQuotaFailureAsync` permits owner processing recovery only for the exact authenticated candidate-bound, never-dispatched local-link failure with current instance-bound port grants and multiple retained instances; all fresh independent gates remain mandatory.
The preview correction passed all 617 compute cases, zero failures/skips (
etwork-preview-certified-tests.log, 
etwork-preview-certified.trx). Coverage includes two simultaneous retained instances, continued project-wide outbound quota enforcement, exact-key reconsideration without replay of attempted/completed/changed-generation work, fresh revocation checks, and six owner recovery identity/failure cases. No new inbound, publication or public-endpoint grant is needed; the original hiring-derived instance-bound local-preview permissions remain authoritative.

The reconsidered generation-12 publication passed dispatch but its provider result was outcome-unknown: ComputePublicationAccess still hard-coded exactly two grants and denied the correct third outbound grant. It now derives the complete required set from the persisted network specification and checks the current environment generation. Connection authorization revalidates inbound, publication and (for networked VMs) outbound grants. The new SDK epoch already created by normal recovery is retained; its current readiness wait was paused through fresh owner control v12 before continuation. The attempted generation-12 operation remains fenced and is not replayed. After the platform-only correction the existing epoch must obtain fresh validation and a new publication operation normally.

The network-aware publication authorization correction passed all 619 compute cases, zero failures/skips (
etwork-publication-certified-tests.log, 
etwork-publication-certified.trx). Both no-network and ordinary-network preview connections pass with the complete current grant set; revoking inbound or outbound authority denies subsequent access. The platform closure is deployed under owner pause, with normal resume of the existing readiness epoch and all independent acceptance gates still required.

The owner rejected a replacement fixed installation deadline and requested a working project happy path. SDK 4.9.0 therefore keeps installation independent of short transport commands, with no fixed total elapsed-time cutoff. A running job produces a durable scheduler wait and a successful job result is required before tests/build and publication. No additional provider upgrade or grants are required for this change. `WorkDeliveryService.ControlAsync` now supports `retry-validation` for the manager or owner: retain prior failed verdicts, supersede their findings, and run fresh readiness/QA/technical/manager gates. It does not require an error-specific exception or a fabricated remediation task. The newly added preview-only compatibility exception was removed in favor of this general control.

Verification passed SDK 511 plus sample 2, generated template 7, Technical Director 155 plus self-test, and 657 compute/release-UI cases. SDK 4.9.0 and Technical Director 4.3.3 NuGet versions, immutable source/bundle, and the exact SDK DLL in the verified Linux bundle were checked. The normal definition service installed Technical Director 4.3.3; Producer remains 3.2.13. The tested local services are Healthy, with delivery paused pending current runtime authentication and the general retry action. Live Sprint 2 activation remains unverified at this checkpoint.

At 19:52 UTC the direct durable path completed on VM e36538ef-2221-4a02-833e-0ec21e524327: generation 31 launched the stable guest service, generation 32 recorded npm success (18 packages in 2 seconds), generation 33 returned the exact-source/archive HTTP marker after tests/build, and generation 34 published http://127.0.0.1:64996/. A direct HEAD request returned HTTP 200. The installation itself has no overall platform deadline.

A subsequent worker crash exposed a real persistence mismatch: validation commands do not carry the template snapshot. ValidateReadinessAsync now reads the successful provisioning operation's immutable template/features and matches its template ID to the environment specification. The regression uses actual command records with an empty template rather than an invented per-command snapshot. All 659 compute/release-UI cases passed with zero skips (network-provision-template-certified-tests.log and corresponding TRX). Only the API worker was redeployed; agents and provider remained running. Normal owner resume processed the retained successful callback. At 19:59 UTC build-readiness is Completed/approved and independent Release quality is queued. Sprint 2 remains Planned pending the remaining acceptance and natural planning continuation.

At 20:13 UTC independent Release QA passed. The next technical gate failed before inference because its assembled request contained 473,034 message characters plus instructions with a 128k output allowance. `DeliveryScopeReview` attached every source file, candidate documents (also materialized in source), and accumulated retry history to each criterion group. This is input assembly overhead, not evidence that the game needs a 473k-word review.

SDK 4.9.1 adds `AggregateSourceReview` for bounded, resumable source inspections. `DeliveryScopeReview` includes document bodies once, carries the latest relevant terminal gate outcomes, and preserves source findings through criterion and consistency synthesis. The configured 128k output allowance is retained. `WorkDeliveryService.ControlAsync` now retries the failed current gate for an unchanged candidate instead of repeating completed readiness and QA. Regression covers interrupted source inspection, Unicode and binary coverage, revoked assignments, and retained QA during a technical-only retry.

Verification passed SDK 517 plus sample 2, authoring template 7, Producer 377 plus self-test, Technical Director 155 plus self-test, and 660 compute/release-UI cases. SDK 4.9.1 and agent NuGet versions, release-note versions, immutable source archives, verified Linux bundles and the exact SDK DLL were checked. Normal definition updates selected Producer 3.2.14 and Technical Director 4.3.4. The tested API closure was deployed under owner pause; runtime authentication and the technical-only retry remain pending at this checkpoint. Successful npm/build/HTTP/publication and QA receipts remain retained. Sprint 2 is still Planned until independent acceptance and Gabriel's normal continuation complete.

A further full-path SDK regression, `AggregateReviewCorrectionTests.LargeCandidateUsesBoundedInspectionWithoutRepeatingDocumentsOrRetryHistoryAndCannotEraseSourceFindings`, passed with a materialized source archive, candidate document, 96 historical outcomes, source inspections, criterion assessments and final synthesis. It verifies that the document body is supplied once, transient retry history is omitted, required QA evidence remains, and a passing synthesis cannot erase a real source finding. All 12 tests in that aggregate callback fixture passed. Live bounded source inspection completed all five groups before criterion assessment; the six-criterion review remains independent and pending at this checkpoint.
