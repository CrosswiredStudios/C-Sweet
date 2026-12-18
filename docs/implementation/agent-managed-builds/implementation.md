# Implementation sequence

[Decision and example](README.md) · [Verification and migration](verification.md)

Each numbered section is a reviewable milestone. The numbered work items within it can
be filed separately. Existing symbols identify where to start. New names describe
intended contracts and do not imply an implementation exists.

## 0. Baseline and compatibility inventory

1. Trace a game project and a software project from setup to the first executable
   ticket, merge, QA and release candidate. Record every provider-specific check,
   including profile requirements, onboarding, tool grants, templates, model prompts,
   readiness validators, deployment selectors and owner guidance. Start with
   `VideoGameDirectorAgent`, `ToolchainFeasibility`, `ProductionCommitments`,
   `HierarchicalProjectDelivery`, `DeliveryBuildReadiness` and `PipelineAssessment`.
2. Inventory current bindings, provider packages, definitions, active certifications,
   outstanding resource requests, approved pins, queued runs, claimed attempts,
   QA reservations, demo references and explicit owner decisions. Build a read-only
   migration report grouped by organization, project and repository. Never infer
   configuration by matching a recipe name in prose.
3. Capture passing and failing paths for [Brickwave](../run-reviews/qwen-games-brickwave-83057197-2026-12-18.md),
   a dependency-free static site, a service, a native export and ongoing review.
   Record baseline time to first runnable build, owner prompts, build waits, retries,
   compute usage and artifact identity. Use isolated fixtures for replay.

**Exit** — The team can account for every live dependency on the old path and can
diagnose a pipeline blocked by setup separately from a failing project build.

## 1. Contracts and storage, before changing routing

Make [tool and library approvals](approvals.md) part of the first public contracts.
Deliver item discovery, owner review, revisioned delegation, durable waits and
authorization receipts before any pilot allows project software to run. The default
is **Ask me** for new and upgraded organizations, including existing autonomous teams.

1. In `CSweet.WorkManagement.Contracts`, extend `ProjectPipelineContracts`,
   `WorkDeliveryContracts` and `DeliveryExecutionContracts`. Introduce an explicit
   project-execution variant for bindings and readiness. Preserve the old
   `WorkDeliveryBuildSpecification` as a legacy variant. Require exactly one
   applicable variant. Never use fake provider IDs, empty certification IDs or
   a missing value as the discriminator. Keep source review and compute testing
   distinct from a packaged build.
2. Add versioned reads for environment capabilities, effective project requirements,
   pipeline revisions, current runs, attempts and output references. Add validate,
   propose, activate, pause, request, cancel, retry and authorized log-page operations
   where current contracts cannot express them. Support bounded discovery by project
   and cursor. Return typed gaps with reason, responsible party and permitted next
   actions. Keep proposal, execution and publication authority separate.
3. Extend `ProjectPipeline` and `PipelineRun` in `CSweet.Domain.WorkManagement`.
   Make a binding revision immutable. Store an immutable run input and append-only
   attempts. Reuse `ProjectEnvironments`, `PipelineSite` and `QualityReservation`
   where semantics match. Introduce a shared build-result reference for both engines
   so `DeliveryBuildRecord` fields that require provider certification stay valid
   for legacy rows. Normalize existing build IDs through an adapter on read.
4. Add additive EF migrations, indexes and concurrency tokens in Headquarters.
   Persist run, operation linkage, actor, effective grant references, quotas, input
   hashes, timestamps, exit information, blocked reason, output metadata and outbox
   notifications. Use nullable additions or separate tables for mixed-version reads.
   Retain the original payload and digest for audit.
5. Extend `CSweet.Agent.SDK` in the active SDK checkout. Update
   `ProjectPipelineClient`, `PlatformComputeClient`, broker catalog, permission
   descriptions, response validation, SDK test doubles and conformance examples.
   Compute infrastructure additions belong in `CSweet.Compute.Contracts` in
   `CSweet.Compute`. Isolate transport changes to Office contracts only when needed.

**Exit** — Old clients can read historical records. New clients can distinguish
a missing plan, missing access, unavailable capacity and an unsupported platform
without installing any toolchain. Unknown versions cannot start an execution.

## 2. Environments agents can actually manage

1. Extend `ComputeDefaultsService.ReadProjectAsync`, `ComputeCapabilityHandler`
   and `PlatformComputeClient` with a project-scoped inventory. Include supported
   OS, architecture, features, runtime account privileges, storage, resource tiers,
   retention, package sources, reachable services, costs and current capacity.
   Separate administrator-approved template identity from observed guest tools.
   Avoid returning host paths, credentials or other tenants' inventory.
2. Gate software availability on the approved inventory, including preinstalled
   tools, retained disks and caches. Reuse `ProvisionComputeRequest`, stable environment keys, lifecycle operations
   and generation checks. Allow an assigned agent to prepare a private workspace,
   inspect it, change dependencies, stop, start, rebuild or release it. Prefer user
   tools and project-local installs. Where an OS package or additional guest privilege
   is essential, let the team request a compatible image or a scoped provisioning
   action. Never install project software onto the Office host.
3. Define replacement behavior explicitly. `ComputeBroker.SubmitWorkloadAsync`
   currently checks installation ownership. Retain that isolation. A replacement
   gets its own authorized environment reconstructed from the saved project inputs.
   No automatic access to a predecessor's running VM, disk or secrets. Checkpoint
   source and durable work before a voluntary replacement.
4. Surface missing capacity, hardware, OS images and budget through the existing
   durable resource request flow. Generalize `ResourceFulfillmentService` and remove
   new-project dependence on `NodeToolchainFulfillmentHandler`. Advertise capabilities
   the host can actually fulfill. Wake waiters on capacity, grant, image or budget
   change and recompute eligibility after reconnect.
5. Reuse retention policies, cost reservation, expiry, orphan cleanup and business
   deletion. A stopped guest can still consume disk. Show who owns it and the current
   cost. Reconcile teardown evidence before considering storage released.

**Exit** — An agent can bootstrap a new language in a guest, resume the guest, then
recreate the workspace on another allowed instance without relying on a plugin.

## 3. Durable jobs and dependency access

**Dependencies** — 1 and the lifecycle portion of 2. Deliver the job path and package
access as independently testable changes.

1. The current `ComputeWorkload.Validate` limits ordinary commands to 30 seconds
   and 8,192 output bytes. Keep those bounds for the existing API. Add an advertised
   long-running job operation with bounded step and total duration, disk, CPU,
   memory, output, cancellation, progress and a durable terminal receipt. A guest
   process must not keep running indefinitely after its lease or cancellation.
2. Extend the signed compute protocol, guest supervisor, `ComputeReplayJournal`,
   `ComputeBroker`, `ComputeResultReconciler` and provider wake dispatcher.
   Bind dispatch to organization, project, operation, attempt, generation, input
   digest and lease. Start once under the provider journal. After an interrupted
   reply, observe the existing job. If the outcome cannot be established, record
   it as unknown and require reconciliation before retrying an effect.
3. Stream bounded, redacted log pages through the broker with offsets and sequence
   checks. Preserve a concise failure excerpt and the last real progress timestamp.
   A heartbeat extends liveness within policy. It never resets the total deadline,
   grant expiry or retry counter. Allow a waiting agent to yield its runtime.
4. Generalize [dependency restore](../features/work-management/compute-dependency-restore.md).
   Keep current exact npm URL and integrity approvals, one-use scopes, revocation,
   offline cache and receipt semantics. Add a package-manager-neutral way to request
   immutable files or approved registry access. Support tool installers, archives,
   package managers, mirrors and image pulls within policy. The guest chooses how
   to consume them. Adding a language must not require a host parser for its lockfile.
5. Check each tool and direct or transitive library against current item approvals.
   Surface uncovered items to the human owner before use. Only an explicit software
   delegation can send a decision to an agent. Require a recorded decision per item,
   including items reviewed in a batch. Registry access, project membership, pipeline
   activation and cached bytes cannot substitute for approval. Reconcile changes
   to the resolved inventory before running scripts or exposing new software.
6. Keep network disabled unless separately granted. Separate fetch, build, local
   preview and public exposure. Protect credentials with broker-mediated, scoped,
   short-lived access where available. Restrict untrusted changes to the permissions
   allowed for their source. No production secrets or release credentials in candidate
   jobs. Check authorization again on dispatch, transfer, cache hit and publication.
   Record observed input digests and flag mutable or unverified inputs honestly.

**Exit** — A long build survives an agent restart. A failed or revoked download has
a distinct outcome. An uncached dependency approval resumes one original request.
A second ecosystem works without a new toolchain provider.

## 4. Repository-owned pipelines and automation

1. Implement the [declaration](README.md#proposed-public-model) reader at an exact
   commit through the trusted repository boundary. Validate bounded size and depth,
   unique step and output IDs, relative paths, argv arrays, time and resource limits,
   known output kinds and supported schema versions. Return field-specific errors.
   Treat all text as untrusted data. Never execute source during discovery or parsing.
2. Resolve a concrete execution plan before dispatch. Freeze ordered source inputs,
   repository IDs, commit and archive digests, declaration path and digest, binding
   revision, image digest, resource ceilings, access scope and expected outputs.
   An agent can validate or try a draft on isolated compute within current grants.
   Only authorized bindings may respond automatically to managed events.
3. Update `PipelineAuthority`, `PipelineAssessment`, `ProjectPipelines`,
   `DeliveryEvidenceCapabilityHandler.Pipelines` and `ProjectPipelineEndpoints`.
   Support initial proposal and activation under the existing delegated scope.
   Route reserved choices and permission increases to the authorized decision maker.
   Missing setup should prompt project work. It must not prevent creating that work.
4. Keep merge and integration transactions in `GovernedMergeWorkActionExecutor`,
   `TaskIntegrationWorkActionExecutor` and `WorkDeliveryService.QueuePromotionBuildAsync`.
   Queue the run and outbox with its trigger receipt. Rework `PipelineBuildDispatch`
   and `ProjectPipelineWorker` to submit compute jobs directly. A published pipeline
   should run while its author is offline under a revocable, scoped execution binding.
   If the author leaves, re-evaluate current authority. Never impersonate an installation
   or inherit a former employee's grants.
5. Start with ordered steps in one workspace. Execute argv in the guest only. Shell
   behavior belongs in an explicit project script. Capture each exit result. Support
   validation-only runs and zero-step static packaging. No implicit test, build,
   deployment or publisher step. Defer parallel step graphs until a real workflow
   needs them.
6. Separate project failure from infrastructure failure. Route a failed step, source
   mismatch or missing output to the responsible team with logs and exact inputs.
   Capacity or approval waits consume no author repair. Preserve bounded retries
   and existing human decisions. Use `WorkOrchestrator.RecoverBuildAsync` and
   the public diagnosis and coordination callbacks for eligible repair. A source
   change produces a new candidate. Retain the failed evidence.

**Exit** — From a managed merge, a clean job runs once and produces real output
without a plugin, certified recipe, online author or framework-specific worker.

## 5. Artifacts, QA, previews and release readiness

1. Add neutral source import and output export operations. Current
   `ComputeBuildArchiveTransfer` and `ComputeEvidenceArchiveTransfer` offer useful
   transfer patterns, but browser features and Linux-specific limits must not
   become universal build dependencies. Use authenticated chunks, quotas,
   checksums and resumable offsets. Validate paths, file counts, symlinks,
   traversal and expansion limits before serving an archive.
2. Store immutable outputs with type, digest, length, candidate, attempt, input
   set, image, commands, times, exit results and incomplete-evidence flags. Platform
   identity and measured values come from trusted observations. Separate project
   claims from measured results. A job cannot certify itself or mark independent QA
   passed. Retain referenced artifacts until retention and audit policies allow removal.
3. Update `WorkDeliveryService.ValidateBuildIdentitiesAsync`, `DeliveryBuildReadiness`,
   `HierarchicalProjectDelivery`, `WorkDeliveryService.Compute` and
   `DeliveryComputeTest`. Validate exact candidate coverage, binding, accepted
   result and required output digests. Remove provider and recipe comparisons for
   new builds. Keep legacy readers for historical evidence. Do not replace
   certification with a compulsory Dockerfile, Node layout or SDK-selected framework.
4. Keep `ProjectPipelines.ReserveAsync`, `ValidReceiptAsync`, QA transfer attempts,
   generation and independent verdict checks. A reservation follows a precise build
   result. Reviewers download the captured bytes or start the exact recorded service
   image. A failed or late run never overwrites the last healthy deployment. A fresh
   deployment cannot change an existing build-specific demo link.
5. Extend beyond the first static and download path. Add private service start,
   readiness observation, brokered access, expiration and shutdown. Support native
   files, device requirements and multiple repositories using an ordered input set
   and explicit output-to-source coverage. Each source must be accounted for before
   release readiness. External publication, signing and production credentials stay
   separately authorized. A successful build never publishes a release by itself.

**Exit** — QA, Overview, demos and release readiness use the same immutable result.
Rebuilds after a lost developer environment require no manual source reconstruction.

## 6. Agent planning, recovery and owner experience

**Dependencies** — Start against milestone 1 contracts and fixtures. Enable by project
after the matching end-to-end execution and review path is ready.

1. **SDK and profiles.** Update `CSweetAgentBase`, `ProjectPipelineClient`,
   `CapabilityCatalog`, `PlatformCapabilities`, MCP schemas and agent templates.
   Add discovery, draft validation, apply, inspect, recover and log access to the
   existing execution loop. Keep legacy bindings readable. A profile must be able
   to declare project delivery capability without a toolchain grant. Only request
   the privileges each role actually needs.
2. **Project initiation.** Update the Video Game Director's catalog and resource
   branches, `ProductionCommitments`, `ProductionIssues`, decisions and the
   production profile. In `CSweet.Agent.SDK.VideoGame.Contracts` replace compulsory
   toolchain selection evidence with a scoped environment and delivery assessment.
   A team can accept a brief and plan setup before capacity arrives. A genuine
   incompatibility must name the affected outcome and available options.
3. **Planning.** Adapt Technical Director `ToolchainFeasibility`, `TeamCompute`,
   `ReadProjectRequirementsAsync`, `GenerateProgressivePlanningAsync` and
   `BindStoryTasks`. Adapt Producer `AdaptiveSprintReview`, delivery planning,
   staffing and correction logic. Keep the source of a requirement visible to
   both agents. Persist reviewed choices, criteria ownership and project constraints.
   Reuse work with the same purpose. Add missing setup or investigation to the
   normal board. Obsolete setup assumptions can be revised under existing authority.
4. **Execution.** Update Adrian and Daniel together, including recovery, progress,
   workspace checkpoints and tests. Review `PlannedVerification`,
   `PreparedBrowserRuntime` and `WorkspaceResourceSizing`. Treat preinstalled paths
   and detected conventions as options. Let agents inspect outputs, choose tools,
   change scripts, ask qualified peers and repair the original ticket. Update the
   Build Release Engineer's `DeliveryScopeExecution` and Technical Director's
   `BuildDelivery` to use the same generic build API.
5. **Review.** Exercise game and software QA, including `GameQaBrowserTesting`,
   `BrowserComputeReadiness` and `SoftwareQaEnvironment`. Verify required behavior
   independently on the correct artifact. Check software planning, architecture,
   product management and non-game direct delivery for provider assumptions.
   Recheck role switches and agent upgrades without depending on personal names.
6. **Readiness.** Change `WorkOrchestrationService.PreflightCoreAsync`,
   `WorkOrchestrator` and `PipelineAssessment`. Only work that consumes an
   unavailable output waits. A missing build plan, dependency grant, guest feature,
   capacity or pending repair identifies its distinct resolver and wake condition.
   A setup ticket cannot depend on its own output. Preserve source-only decisions
   without silently converting a required runnable review into source inspection.
7. **Product surfaces.** In Project Delivery, `ProjectPipelinesPanel` shows the
   selected declaration, revision, environment, cost/access changes, step results,
   output links and recovery actions. Compute shows inventory, ownership and lifetime.
   `OverviewIssueReader.PipelineAttentionAsync` distinguishes team repairs from
   decisions the viewer can make. Show pending tool and library decisions in Overview,
   Project Delivery and Compute even before the first build. Add scoped delegation
   settings, item-level review, revocation and an audit trail. Preserve diagnostics.
   Current Activity shows the current step and last verified progress. Replace
   toolchain setup navigation and onboarding with compute readiness for new projects.
   Explain deprecation where legacy installations are still in use. Include localization,
   keyboard access, mobile layout and stale-action checks.

**Exit** — A new game studio and software team each reach an independently reviewed
candidate without installing a toolchain plugin. A qualified replacement completes
a retained obligation. A technical failure reaches an agent while an actual authority
gap reaches the proper decision maker exactly once.

## 7. Rollout and retirement

1. Publish compatible contracts and tests first, then the trusted compute implementation,
   compatible Headquarters readers and new writes behind a per-project rollout switch.
   Ship the SDK, updated agents, profiles and UI before enabling new routing. Advertise
   support by capability and protocol version. Reject incompatible execution explicitly.
2. In observation mode compare readiness and migration decisions without dispatching
   a second job. Pilot one isolated project in each workflow. Verify restart, cancellation,
   teardown and recovery. Enable zero-plugin creation by default once the pilot passes.
   A missing generic feature produces a scoped capacity or work request. Never silently
   fall back to a provider or install one.
3. Migrate projects using the [cutover matrix](verification.md#cutover-matrix).
   Migrate active work by authorized project revision. Keep read adapters, rollback
   controls and old binaries until their last live consumer and rollback window are gone.
   Before supporting a workload class in production, demonstrate the matching output,
   QA and release path or preserve its current binding until available.
4. Disable new toolchain fulfillment, installation recommendations and certification
   creation. Remove toolchain-specific catalog selection, grants, profile requirements,
   runtime dispatch, certification scheduler, broker paths, settings and UI once drained.
   Remove the Node and Godot providers from default distribution and stop generating
   new dependencies on them. Keep general plugin support, generic compute, trusted
   image verification and shared package infrastructure. Do not uninstall user assets,
   delete repositories or purge approval history automatically.
5. Remove legacy write dependencies only after recorded zero-use checks. Preserve
   historical result reads. Remove public fields only in a versioned breaking release
   after consumers have migrated. Update setup, recovery, user and operator guides.

**Exit** — No supported project needs a toolchain plugin at any stage. An empty
toolchain catalog and disabled certification worker have no impact on new delivery.
Legacy history and pinned demos remain intelligible.

## Delivery order and package rules

| Change set | Depends on | Minimum demonstration |
|---|---|---|
| A. Inventory, public contracts and additive migrations | 0 | Mixed-version reads and a zero-plugin plan |
| B. Guest inventory, lifecycle and job journal | A | Isolated infrastructure fixture, long command, restart, one receipt and teardown |
| B1. Software decisions and enforcement | A, B inventory | Human review by default, exact item grants, explicit delegation and revocation before project use |
| C. Source, package access and output transfer | A, B, B1 | Empty cache, exact approvals, second ecosystem, revoked access |
| D. Pipeline bindings, triggers and run worker | A, B, C | Merge to generic build while author is offline |
| E. Review, preview and release | D | Independent QA consumes the captured output and readiness checks its identity |
| F. Agent and UI adoption | A for development, E for pilot | Actual agent handoffs for a game and a software project |
| G. Additional targets and migration | E, F | Service, native and multi-repository parity before relevant cutovers |
| H. Retire legacy execution | G and verified drain | Disabled legacy workers, no pending dependent work, readable history |

Build each change against real packaged dependencies as well as sibling checkouts.
Use minor versions for additive APIs and major versions for breaking removals. Follow
the repository instructions for Work Management, SDK, Office and Compute contracts,
including downstream pins, CI source revisions, templates and packaged-consumer checks.
If Office contracts change, verify Headquarters and Office with sibling references
disabled. Verify which SDK checkout actually supplies each consumer before editing it.
Run `scripts/Test-DeveloperAgentCoreParity.ps1` for changes to either developer core.

For each agent change synchronize its version before writing release notes, test and
pack the agent, verify embedded versions and bundle integrity, and deploy only through
published releases and Installed Agents. Local packages are verification artifacts.
No in-place changes to installed payloads or approved records. Leave local Debug startup
to the owner. Record rollout interventions separately from autonomous recovery.
