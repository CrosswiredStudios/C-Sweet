# Using a repository build

[Plan](README.md) · [Approval requirements](approvals.md) · [Verification matrix](verification.md)

## What is available in source

A project without a retained provider selection can use a repository pipeline with an
empty toolchain catalog. The project team owns the declaration, commands, checks,
software list and outputs. The assigned builder can activate the first standard
repository pipeline under explicit project authority. Otherwise an owner reviews
the proposal in **Overview** or **Project Delivery**.
Activation enables the configured triggers. Software decisions and infrastructure
permissions are independent.

1. An installation with assessment, read, proposal and build capabilities can handle
   `AssessProjectPipeline`. The SDK proposes `.csweet/pipeline.json` for a new
   assessment. For a custom path, use `ProjectPipelineClient.ProposeAsync` with
   `ProposeProjectPipeline.Execution` set to a `RepositoryExecution`, a null
   `Build` and the current revision. Set the web root to the site directory,
   use `.` to let the declaration specify it, or use null for a file-only pipeline.
2. Commit the declaration and implementation through the normal work and review
   process. Include setup, validation and build commands in execution order.
   A project that already contains its deliverable can omit commands.
3. If owner review is needed, check the repository, proposed settings and current
   branch preview, then select **Approve**, **Request changes** or **Reject**.
   An integration or release trigger captures an exact
   commit. The worker validates the private source archive and declaration, checks
   software decisions, then prepares compute if needed. It never runs project
   commands on Headquarters.
4. Review new items from **Overview**, **Compute** or **Project Delivery → Tools
   and libraries**. A pending decision leaves the run waiting. An accepted decision
   wakes the run for another permission check. Declined items stay on hold with the
   reason. An owner can reopen them, or the team can propose an alternative.
5. Use the run diagnostic, build ID and exact commit when investigating failures.
   A successful static site may advance Development. QA reserves an exact candidate.
   File outputs have authenticated download routes. Release readiness for a
   `repository-build` branch checks the release execution and verifies the stored
   output digests. A passing build alone cannot accept QA or publish a release.

### Pipeline review and delegation

`PipelineAuthority.DelegationGapAsync` requires the project's current
`pipeline-activation`, `build`, `validation` and `preview` grants for an automatic
repository activation. Human reservations take precedence. Permission to select a
certified toolchain alone covers only that provider workflow. The assigned builder
must propose the standard declaration for the assessed private release repository,
without a pinned provider, conflicting selection or dedicated guest. Custom proposals
and replacements need owner review. The platform rechecks delegation at dispatch.
Software and infrastructure still have their own authorization checks.

`ProjectPipelineWorker.DiscoverAsync` revisits pending first assessments in bounded
batches. `PipelineAuthority.RevisitAsync` verifies the original assignment and
protected result for older proposals that lack an assessment ID. Ambiguous cases
stay pending. Activation never replays prior integrations.

`PipelineReviewDecisionCard` uses the owner-only `PipelineReviews.ReviewAsync`
read and decision path on both surfaces. A default-branch preview is informational.
The scope of approval includes future commits using the reviewed declaration path.
If the file is missing or unreadable the card says so. A changed review requires
a fresh read. A change request needs a note. Rejection rules out resubmitting
the identical configuration. Both leave the revision inactive, preserve the
owner decision and wake the builder and the assigned plan manager. Use
`ProjectPipelines.ReadAsync` for the latest revision and `Readiness.Action` for
feedback before submitting a revised proposal with that expected revision.

When a repository build fails before a queued QA review, `RecoverBuildAsync`
can send the exact failure to an authorized builder. The assigned manager checks
the recommendation against the active binding and failed commit. If authority
and repair limits allow, the assigned author receives the original ticket with
the diagnostic. A software approval hold never authorizes a repair or QA verdict.

### First runnable task and recovery

The developer chooses the site layout from the project and the ticket. A ready-to-serve checkout can use an empty steps array. A generated site needs reproducible steps and verified tool identities. A root site includes all files under that root, so select a narrower directory when the ticket requires isolated contents.

`WorkOrchestrator` supplies the active declaration path, web root and registered guest options. `RepositoryPipelineReview.GuestsAsync` bounds discovery to the bound image or up to eight enabled templates and 32 guest records per image. When a needed tool is absent, ask the build owner to check the image and inventory. A listed tool still requires software authorization.

`RepositoryPipelinePreflight.Check` applies the shared `RepositoryPipelineRules` on pickup and before submission. A failed check goes back to the developer within the existing correction budget. `RepositoryPipelineReview.CheckAsync` independently reopens the publication for initial and final technical review. A failed receipt blocks approval. A passing receipt covers source checks only. Build execution, artifact verification and QA remain separate. See the [authoring trial](pipeline-authoring-trial.md) for the scenarios and limitations.

An approved binding grants permission to use a path. `ProjectPipelines.RepositoryReadinessAsync`
reports whether a run has actually produced the site. **Awaiting implementation**
covers a new binding and a missing declaration. A successful baseline still
requires QA to verify each new candidate.

For new plans, `BindRepositorySetupAsync` assigns setup to the first runnable
implementation. The Producer uses `repositorySetupTaskKey` to add dependencies
for new site consumers in that Story. For retained plans, dispatch reads the
current authorized binding and supplies the declaration path and web root to
the assigned developer. The developer checks the declaration before submission.
The SDK includes the root `.csweet/pipeline.json` in source synchronization and
checkpoints while excluding private runtime files.

Tasks with explicitly empty verification requirements or an explicit source
review go to independent QA on the integrated commit. The sprint reconciler
releases only a matching queued reservation. It leaves running reviews alone.
Legacy unspecified verification, Story and release rules retain their gates.

For runnable work, `RecoverBuildAsync` requires the assigned builder and manager
to agree on the current failure. A recognized transient failure can retry once.
An actionable setup or code problem can return once to the assigned author.
Authority, software and infrastructure issues stay with their respective owners.
The build service explains pre-QA returns in Discussion with the original commit,
build identity and next action. `RestoreBuildDiscussionAsync` uses retained failed
runs and released reservations to fill missing explanations in active sprints.
Existing QA verdicts and historical runs are preserved.

### A site that needs no command

```json
{
  "version": 1,
  "steps": [],
  "outputs": [{"id": "demo", "kind": "static-site", "path": "public"}]
}
```

The site directory must contain the entry point. Declare any third-party software
even when no installation command is necessary.

### A command on an isolated guest

This example illustrates the shape of the declaration. Replace the example image,
resource values and digest with those for an available image and actual executable.
It assumes a self-contained executable in the repository.

```json
{
  "version": 1,
  "environment": {
    "os": "linux",
    "architecture": "x64",
    "templateId": "build-linux",
    "lifetimeSeconds": 600,
    "resources": {"cpuCount": 2, "memoryMiB": 4096, "diskMiB": 20480}
  },
  "software": [{
    "kind": "tool",
    "name": "pack",
    "version": "1.0.0",
    "source": "repo:tools/pack",
    "integrity": "<lowercase SHA-256 of tools/pack>",
    "purpose": "Package the reviewed source"
  }],
  "steps": [{"id": "build", "argv": ["pack", "src", "output.zip"], "timeoutSeconds": 20}],
  "outputs": [{"id": "package", "kind": "file", "path": "output.zip"}]
}
```

With no bound environment, `RepositoryGuest.ExecuteAsync` asks `ComputeBroker`
for an ephemeral, offline guest keyed to that attempt. Image placement, quotas,
expiry and grants still apply. The building installation needs provision and
execute capabilities and separate scoped compute grants. Existing, clean, dedicated
guests can be bound with both `RepositoryExecution.EnvironmentId` and `Generation`.
The generation advances with each compute operation. An expired guest needs a
new attempt or a replacement binding. Compute reclaims guests at lease expiry.

The guest must provide Python 3.11 or later at `/usr/bin/python3`, bubblewrap at
`/usr/bin/bwrap` and working isolation namespaces. The supervisor mounts exact
files from `repo:` or `guest:/` after digest verification. Include the loader
and shared libraries for dynamically linked programs. No host shell or network
download is available. The declaration allows 32 ordered steps and 16 outputs,
including at most one site. Compute currently limits each command to 30 seconds,
with up to 27 seconds for a project process, and 8 KiB combined captured output.
Compressed input and output transfers are limited to 16 MiB each and consume
multiple operations. Check lease duration for larger projects.

## Software decisions

* `ProjectPipelineClient.SoftwareAsync` lets an authorized installation propose
  items before a build, read current requests in pages, or submit a delegated
  decision. An event is a wake hint. The reviewer reads the item again.
* **Ask me** applies to a missing policy. Only an active human owner can change
  policy. The project control grants a named eligible installation 30 days for
  tools, libraries or both. Its own requests require a separate checkbox.
  This covers all sources in the selected categories. Owner-held requests stay
  with the owner. Loss of eligibility, expiry or 24 hours without a response
  returns a pending decision to the owner. Owners can intervene at any time.
* Decisions bind the project, kind, name, version, source, integrity and purpose.
  **Approve once** covers one attempt and its outputs. **Approve for project**
  permits repeated matching uses. Ending delegation leaves existing approvals in
  effect. Revoke individual decisions to withdraw further access. History and the
  decision audit remain available in storage.
* `RepositoryBuild.Inventory` includes transitive entries from npm lockfiles
  with a packages map and exact versions, sources and integrity. It verifies
  repository inputs before dispatch. Other software must be explicitly declared.
  A review of a registry item does not download it or grant network access.

## Compute authorization

`ComputeSoftware.CheckAsync` checks the original provision receipt for a project
environment on any provider. A renamed template cannot change the approved
image. Provision, start, restart, direct commands, browser checks, package
restores, build input, evidence and preview operations require current authority.
The Office platform checks below cover its built-in test computer. Other providers
require project decisions for the image and every exposed item. Headquarters checks again
at signed dispatch, on package cache hits, during mediated transfers and before
returning results. A general command must name an inventoried executable. Changed
contents require a new image digest. Prior restore attempts count on retained
guests because even a failed installation can leave files behind. Stop and
destroy still require infrastructure authority and remain available during review.

### Automatic Office verification

`OfficeComputePartition.CanProvisionAsync` checks the protected image, signature and
provider before advertising capacity. `OfficeComputePlacement.ApplyOfferAsync` records
the full digest from the authenticated offer after matching the approved business
template and placement. `VerifiedImageAsync` requires the current Office, heartbeat,
enabled placement, template, architecture, features and full original digest.
The template name alone is insufficient. A missing or changed offer keeps work on hold.

`OfficeTestSoftware.CoversAsync` restricts use without a registered inventory to lifecycle
operations, typed browser and archive operations, port publication and the SDK's fixed
offline test workflow. The latter binds the assigned employee and candidate to the
project, verifies the upload format, reconstructs the bounded archive from adjacent
completed transfers and checks the exact static or Node recipe. Node restore must match
the lockfile. Previously attempted restores, packages, spending, network and link
permissions keep their independent checks. Arbitrary commands, project Dockerfiles
and networked installation scripts still require the general inventory path.

`OfficeTestArchive.ReadAsync` checks the SDK's resumable source input. Each segment
needs an adjacent completed transfer for the assigned commit, a matching Office receipt
and the submitting installation's verified input parts. The platform compares the full
assembly program and checks its successful receipt before accepting restore or validation.
Earlier inline transfers still use `OfficeTestSoftware.ReadUploadAsync`.

`ComputeDispatchAuthorizer` signs the command together with a built-in check. On the
first shell command, it records the installed test utility hashes and cached container IDs
inside the verified guest outside project mounts. Later steps check those values again
before running. Missing or changed tools stop the command. This checks the tools used by
the managed workflow. It does not certify every file on a general-purpose machine.

`OfficeGatewayService` calls `ComputeSoftware.RecoverOfficeAsync` after recording an
offer in the same transaction. An eligible unattempted hold resumes with its original
operation, generation and wake. `SoftwareReviews.CheckPlatformImageAsync` retires the
matching untouched image request as `Superseded` with an audit entry and no user grant.
Explicit decisions, referrals and unrelated requests remain in force. Dispatch rechecks
permissions. The waiting delivery agent reads the same environment on its next wake.

When a paused release has an assigned correction, the active delivery pulse calls
`WorkDeliveryService.TryReleaseReplacedOfficeCommandAsync` on a workspace wait. It checks
the replacement plan, original review and verified source transfers. An assembly
requires the original operation ID. A managed restore also requires the assembled
archive and exact lockfile pins. If an initial download denial left no operation ID
in the wait, the software request must identify that command and requester.
Only a current software hold with zero dispatches and no lease or result can be
superseded. The transaction retains the generation and failure code,
retires the obsolete provider notification, queues the audit and workspace change,
and resumes the corrected review through ordinary dispatch. The old plan stays paused.
Package approvals, build evidence and independent review still apply.

For active work, `ComputeCapabilityHandler` presents an undispatched software hold to
the SDK as Pending with its reason. Headquarters retains the Blocked record for the
operator. `WorkDeliveryService` keeps the original wait through its retry deadline.
See [managed restore approvals](../features/work-management/compute-dependency-restore.md#managed-npm-restore-and-project-approvals).

### General environments

A host administrator registers the complete inventory with
`PUT /api/compute/administration/{organizationId}/inventories/{digest}`, using a
lowercase `sha256:` image digest and the following body shape. Replace the example
with actual metadata and include all project-accessible files, including indirect
dependencies. One inventory can contain up to 1,024 items.

```json
{
  "enforcesImmutableInventory": true,
  "items": [
    {
      "kind": "tool",
      "name": "example",
      "version": "1.0.0",
      "source": "guest:/usr/bin/example",
      "integrity": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
      "purpose": "Build and test project files"
    }
  ]
}
```

Only attest when the trusted image and every provider serving it enforce the
immutable set and prevent unapproved loads through writable paths, network
downloads, installers or mounts. The registration is scoped to the organization
and image digest. It is an operator assertion. Headquarters cannot independently
inspect arbitrary guest files. Do not register a general-purpose image with
unrestricted installation access. Unregistered images are held. Registration
queues a fresh authorization check and grants no project permission.

Dedicated repository guests have a narrower boundary. Only the signed supervisor
can use their platform image. It exposes the exact declared files to project
steps in offline namespaces and verifies their hashes. Explicitly bound existing
guests also retain their image checks. General-purpose network, package ingress
and execution grants remain independent of software decisions. A one-use
decision binds to one compute operation or build attempt. Choose project approval
to reuse the same software across multiple commands.

Retained provider builds need decisions for the provider artifact, guest image
and contents. `ExecutionWorkloadOrchestrator` reads private source lockfiles
before assignment. It holds unapproved work without consuming a build attempt.
Approval wakes the original assignment and the scheduler refreshes its build
revision. Office lease delivery, renewal, artifact transfer, build claim and
managed package fetch recheck current authority. A prior project registry grant
alone cannot authorize execution. Certification fixtures run without project
source. Software revocation fences subsequent operations and renewals. It cannot
undo a command that already ran or instantly terminate a disconnected guest.

## Rollout and boundaries

Apply migrations `20261218191404_ProjectSoftwareAndBuilds` and
`20261218201410_ComputeImageInventories`, followed by
`20261219053500_ProjectPipelineReview`, through the normal
release process. Release WorkManagement.Contracts 5.22.0 before Agent.SDK and
Agent.Testing 5.63.1. Publish Technical Director 6.23.0, Build Release Engineer
3.5.0, Producer 6.32.0, Video Game Engineer 4.10.0, Software Developer 2.9.0
and Video Game QA 5.11.2. Use **Installed Agents** to
review their capabilities and install them. Local packages are verification only.

Existing provider selections, pending package decisions and historical runs stay
on their original path. For a project such as Brickwave, finish or cancel any
current QA review, review outstanding work and retain the original evidence.
Have a qualified builder propose the repository binding and commit the project
declaration. Pause the prior pipeline before activating the new revision. Pausing
releases queued QA reservations. Recheck the release plan for explicit legacy
recipes. A new integration needs its own verified build. No stored grant, decision,
failed run or installed agent is rewritten during this change.

Review deployment images before enabling interactive workloads or retained
providers. For `software-inventory-required`, check the registered image digest
and the command path. For `software-approval-required`, review exact items in
Project Delivery. For `software-source-unavailable`, check source access and
the pinned lockfiles before retrying. Arbitrary third-party code vendored as
ordinary source cannot be reliably identified. Managed acquisition for other
registries and automatic conversion of retained pipelines remain outside this
implementation.

## Reproducing the isolated build

The opt-in `TechnicalDirectorBuildsAndRunsAnExecutableWithoutToolchainPlugins`
AgentHarness case uses a disposable Linux VM in an unprivileged, offline
container. Build the test image with Docker using the local
`csweet-alpine-boot-diagnostics:local` base with QEMU, Linux kernel, Python,
cpio and apt available. The image build needs package access. The test itself
uses no network. Run from the Headquarters checkout with the normal test
project references configured.

```powershell
Get-Content scripts/project-guest-test/Dockerfile -Raw | docker build -t csweet/project-guest-verification:local -
$env:CSWEET_TEST_PROJECT_VM = '1'
dotnet test tests/CSweet.GameRoleWorkflow.Tests --filter FullyQualifiedName~RepositoryGuestJourneyTests
```

The production Technical Director assessment callback proposes a repository
pipeline with an empty toolchain catalog. A test owner activates it and approves
the exact inventory once. The fixture uses an in-memory database, test GitHost
and test provider transport. Headquarters signs and verifies real requests and
receipts. The production guest supervisor runs the assembler and linker under
bubblewrap. The test checks the returned ELF digest and executes the returned
bytes in a new sandbox. It verifies duplicate result delivery has no effect.
This test exercises deterministic agent behavior without model inference.

## Office verification on December 19, 2026

These deterministic scenarios exercise the production SDK and platform rules. No
model judgment is needed. The archive test simulates computer and browser responses.

| AgentHarness scenario | Cases | Observed result |
|---|---:|---|
| `VerifiedOfficeResumesTheSameTestComputerWithoutAnOwnerGrant` | 4 | Fresh, pending and previously approved requests dispatched once after replay. A decline stayed blocked. A stale connection or changed disk left the pending request intact. |
| `VerifiedOfficeRecoversAcrossDatabaseReconnect` | 2 | Fresh and pending requests kept their original operation across a PostgreSQL reconnect and duplicate wake. |
| `OnlyExactSdkTestStepsReachTheVerifiedOffice` | 2 | Static and lockfile-based projects reached one preview request each. Modified commands were refused. |

## Verification on December 18, 2026

Local checks used the edited sibling sources. The following scenarios exercised
production callbacks with deterministic platform state.

| AgentHarness scenario | Cases | Observed result |
|---|---:|---|
| `Hired_employee_replays_office_availability_and_only_the_assigned_office_claims_the_vm` | 1 | The x64 Office received one dispatch after the owner approved its image and tool. |
| `Mac_office_claims_an_arm64_workspace_after_replayed_availability` | 1 | The Arm64 placement followed the same approval and replay rules. |
| `Hired_employee_replays_office_placement_with_relational_capacity_and_scope_filters` | 2 | Both architectures held the dispatch through review and replayed once on PostgreSQL. |
| `Two_businesses_lease_separate_workspaces_on_one_Office_and_share_the_disk_limit` | 2 | Separate approvals were required for each business on a shared Office in both installation modes. |
| `Hired_developer_receives_replayed_Office_capacity_without_allocating_a_VM` | 2 | Both developer roles ignored unsolicited capacity after replay. |
| `Victor_retries_a_pinned_restore_with_the_owners_grant_on_an_indefinite_workspace` | 5 | The Technical Director recovered the held restore under current grants. A software hold stayed pending across restart. A changed package digest required a fresh decision. |
| `Software_hold_survives_the_retry_deadline_and_resumes_one_review_on_receipt` | 2 | Approval and inventory waits retained the operation until its receipt woke one review. |
| `Corrective_readiness_releases_only_the_replaced_undispatched_command_after_restart` | 15 | Three verified replacements resumed once. Twelve mismatched or unsafe cases retained the hold. |
| `QaComputeWaitShowsOneNamedOwnerCardUntilBrowserWorkspaceIsReady` | 3 | The QA workflow preserved a single actionable owner card and respected business deletion. |
| `TechnicalDirectorBuildsAndRunsAnExecutableWithoutToolchainPlugins` | 1 | The Technical Director proposed the pipeline with an empty catalog. Owner approval released six signed commands and the returned executable ran successfully. |
| `EmptyCatalogAssessmentWaitsForApprovalAndReplaysOneDeployment` | 1 | Builder leased the assessment, waited for owner review and deployed one site after restart and redelivery. A release on the same commit needed separate permission. Revocation removed access to that release. |
| `RepositoryAssessmentProposesWithoutCatalogOrImplicitApproval` | 1 | The SDK proposed a declaration in the absence of providers. |
| `NewProjectTracksRepositoryPipelineWithoutProviderSelection` | 1 | The Director retained pipeline readiness as project work. |
| `ReplayedSoftwareWakeRechecksAuthorityAndRefersOnceWithoutModel` | 2 | Technical Director and Build Release Engineer each referred once after replay without model configuration. |
| `DelegatedSoftwareDecisionBindsTheReadRevisionAndFailsClosed` | 4 | Scripted replies through the production prompt produced one approval, one decline and two referrals. |
| `CoordinateRepositoryRepairOnlyForCurrentDeclaration` | 2 | Producer accepted the current path and referred a changed one. |
| `FailedCandidateReachesAssignedResponderOnce` | 4 | The real Technical Director recommendation reached the Producer. The new repository case returned the failed ticket to the assigned author's lease. Existing retry and repair scenarios passed. |

The initial focused Headquarters run passed 154 tests, the workflow suite passed the
four listed recovery cases, and the contracts, SDK and sample suites passed 92,
1,049 and 2 tests respectively. Four agent suites passed 1,477 tests with 14
skipped. Three offline Linux supervisor checks passed. The model check found
no pending EF changes. All seven NuGet packages were checked for version and
dependency metadata and four Linux agent bundles passed verification.

The final compute selection passed 1,132 Headquarters tests with PostgreSQL
enabled and no skips, plus seven game workflow and seven delivery workflow
cases. The Headquarters rerun disabled .NET tiered compilation after a native
test host crash. The delivery test build temporarily selected WorkManagement.Contracts
5.18.0 for the QA project because its SDK requires that minimum and the source
pins 5.17.0. The QA repository was unchanged.

The VM run verified 10 exact one-use decisions and six signed commands. The
returned executable printed `Hello C-Sweet`. `InventoryAndApprovalWakeSurviveDatabaseReconnect`
passed with both a fresh schema and a migrated disposable PostgreSQL database.
Each case held provisioning through partial approval, reconnected and produced
one signed dispatch. No live model, deployed Office, installed package update
or change to a user database was involved.
