# Project pipelines and QA deployments

This guide describes the current provider-based implementation. See the
[agent-managed build plan](agent-managed-builds/README.md) for the proposed replacement,
including how existing pipelines and QA reservations migrate.

## Inspect delivery

The **Delivery** tab opens in **Release overview**. `ProjectReleases` features the most recently
updated active plan, then falls back to paused, draft and historical plans in that order.
**View release** (or **Releases** for multiple plans) opens all plans, their checks, review forms,
recovery controls and history. **Delivery evidence** opens the project’s searchable evidence and previews.

`ProjectBuildRuns` shows the six most recent pipeline runs. **Show more** reveals the rest of the
current snapshot. Expand a row or switch to **Build inspector** to examine a run alongside the list.
The time shown is the run’s creation time. A newer successful run can use a different commit.
Check the exact commit and the Development and QA links before relying on a deployment.
Switching layouts does not submit a decision, retry a run or reload the pipeline.

### When an Office workspace is temporarily unavailable

`RepositoryGuest.ExecuteAsync` requests a workspace with a key derived from the
current build attempt. If the approved Office template has no available placement,
`ComputeBroker` saves the capacity request and the scheduled build wait together.
The run stays **Building** with a capacity diagnostic. QA keeps its reservation.
No retry or failure is charged for this wait.

`OfficeComputePlacement.WakeWaitingAsync` brings matching builds forward when it
records an availability event. A scheduled check after 30 seconds also covers missed
events and restarts. `RepositoryBuild.AdvanceAsync` checks the requested template
and resource limits before fetching the source again. Normal project, source,
software and compute checks still apply. The availability event grants no access.

`PipelineBuildDispatch.Due` also recognizes older capacity blocks on an active
repository pipeline with an unfinished attempt and no guest receipts. The worker
resumes that attempt with its existing key. Do not manually retry a capacity wait.

## Set up a project

In either layout, open **Build setup** and expand the pipeline definition. Check the repository, certified provider,
recipe, configuration, target, and site directory. The assigned builder can activate a first certified pipeline under
existing project authority. Owners retain activation, pause, retry and independent source review controls.
Activation applies to future managed integrations. It does not replay old merges, provision machines, or publish releases.

- An installation authorized for build requests and pipeline proposals can call
  `PlatformCapabilityClient.Pipelines.ProposeAsync`. Use `ReadAsync` first and pass the latest revision.
  A conflicting proposal requires a fresh read. The proposed revision has no execution authority.
- `WorkDeliveryService.SuggestPipelineAsync` also drafts the first definition on activation of a single-repository release
  plan with a certified recipe and a qualified build-readiness assignee. An existing definition takes precedence.
  A compute test remains a release check. A separate project assessment can propose continuous builds during planning.
- The provider's existing execution pool supplies isolated build workers. Assign dedicated capacity there when needed.
  The project has one active pipeline for one repository. The pipeline runs the selected provider recipe.
  It does not execute arbitrary workflow YAML or listen for changes made directly on external Git hosts.
- For static output use `dist` for the Node web adapter or `.` for a site at the output root. Only declare a root
  containing files intended for reviewers. A null root runs package-only CI with no static deployment.
  The site must include an HTML `index.html` and fit 4,096 files, 64 MiB expanded and 16 MiB compressed.
  `WebPreviewBundle.ReadAsync` verifies the source manifest before `ProjectPipelines.Package` creates the ZIP.

## Project requirements and provider certification

Node TypeScript 1.3.0 restores approved packages from the lockfile, runs `npm run build`
and packages `dist/index.html` and its assets. Teams choose the build command implementation,
test tools and checks. A failed build command still fails the build. Certification exercises
the provider's own test projects separately. A packaging success does not certify gameplay.

For each recipe, a provider can declare an optional `projectRequirements` array of short,
unique deliverables, for example `["Include a web app manifest in the published site."]`.
Omission or `[]` means no additional project work. All three Node recipes declare `[]`.
Use at most 16 entries of 256 characters each. These are planning data. They cannot grant
permissions, run commands, or select a provider. Keep `certificationFixtures` independent.

With Work Management Contracts 5.21.0, `ProjectPipelines.ReadAsync` exposes `PlannedBuild`
before activation when exactly one current decision selects a valid build. An active definition
takes precedence. The Technical Director's `ReadProjectRequirementsAsync` matches provider,
definition, recipe and target in the eligible catalog. On a new runnable Story draft,
`GenerateProgressivePlanningAsync` offers outstanding checks to the planner. `BindStoryTasks`
attaches each to one accountable task. The Producer publishes the reviewed work through the
usual board flow. Existing tickets and retained drafts keep their scope. A later change to
an existing plan needs a normal planning revision.

## Adoption and owner review

`PipelineAssessment.PlanAsync` records a pending environment for a single-repository plan without a
release build specification. `ProjectPipelineWorker.DiscoverAsync` scans up to 16 draft or active plans per
pass and starts another scan after 30 seconds. It includes older projects even when no new merge occurs.
An existing pipeline or an explicit source-only decision stops discovery. Restarting a company, reopening
completed work and replaying integrations are unnecessary.

`PipelineAssessment.ReconcileAsync` checks membership, grants, repository access and certified providers.
The team records a `PipelineSelectionOptions` object as decision type data. Key each option by the
provider installation ID in N format. Include the exact definition, provider, recipe, target, configuration
and optional site root. A null site root keeps the build package-only. A pinned plan exposes a site only
when a matching decision specifies its directory.

One durable `work.pipeline.assess.v1` assignment carries the selected option. The SDK rechecks eligibility.
Planning text, legacy keywords and provider names cannot select a recipe. Missing or conflicting choices
surface for review. The team can submit an explicit proposal using `ProposeAsync`. Review the exact
tool, prerequisites, output and package permissions before granting access.

`PipelineAuthority` requires an approved or active project, current build, validation and preview delegation,
a connected authorized repository, a qualified assigned builder, signed certified provider and existing Office capacity.
An assessed proposal also requires delegated selection and an exact match to the current decision.
Reserve `routine-certified-toolchain-selection` or `pipeline-activation` for human review when the owner
wants to control the stack. A plan with a pinned build
must match its specification. Explicit human reservations, expired policy, discretionary proposals and replacements
stay with the owner. Delegated authority is checked again before dispatch.

`OverviewIssueReader.PipelineAttentionAsync` groups exceptions by project for active human owners.
`PipelineReviewDecisionCard` offers **Approve**, **Request changes** and **Reject** on both Overview and
Delivery. The card clears when the underlying decision is resolved. See
[repository pipeline review and delegation](agent-managed-builds/runtime.md#pipeline-review-and-delegation)
for the scope of each decision. A failed build holding a QA reservation also offers a link to diagnostics.

`OverviewIssueReader.SoftwareAttentionAsync` groups outstanding requests by operation.
`SoftwareReviews.OwnerPendingAsync` leaves active delegated requests with their reviewer.
Referrals, expired or lost authority and a 24-hour timeout return decisions to the owner.
`SoftwareDecisionCard` submits only the displayed, selected IDs and revisions through the same
software decision endpoint as Delivery. **Allow once** applies to the listed operation only.
**Allow for this project** permits matching future uses and includes
[exact public npm downloads](features/work-management/compute-dependency-restore.md)
when a human owner approves the packages. **Ask for another option** and **Decline**
return the decision and note to the requester. Owners can still intervene in Delivery.

The [built-in Office test computer](agent-managed-builds/runtime.md#automatic-office-verification)
is verified automatically. Its operating system needs no project decision. Other compute images
still require their exact `ComputeImageInventory` and project approval. Approving an image
alone cannot authorize an arbitrary command.

For a package failure, `IssueAttentionCard` and `ProjectPipelinesPanel` use the same
`PipelinePackageDecision`. The Overview build ID identifies when a new review is needed.
Only `PipelinePackageReview.ReviewAsync` determines the current permission changes. It reads the
exact commits again on submission and compares the reviewed digest. A stale decision requires
a fresh review. Both Failed and Blocked runs qualify when their linked build has a terminal
package failure and QA is still queued. When every package is already authorized and the
provider is unchanged, **Retry build** requeues the original run without extending access.

`WorkOrchestrationService.PreflightCoreAsync` checks managed browser QA before starting a sprint. Source review
and work without a pipeline dependency can proceed independently. Producer 6.28.6 records a project wait when
preflight reports `item.pipeline_readiness`. A pipeline change and the subscriber wake commit together. Delivery
or reconnect triggers a fresh preflight. No extra SDK grants are required.

### Waiting before a delivery plan exists

`DeliveryEvidenceCapabilityHandler.PipelineAsync` and `WorkItemMutationEngine.ReadDependencyVersionAsync`
share `ProjectPipelines.CanReadAsync`. An active employee with the pipeline read capability may follow
a project as its accountable manager, current supervisor, explicit participant or member of an assigned
team. The personal task must belong to the caller and identify the same project. A reader can wait on
`missing` before the first pipeline or delivery plan exists. Each wake checks current read access.
Build configuration, activation and software approvals keep their separate authorization checks.

`PersonalTodoReconciliationWorker` runs at startup and every 30 seconds. For a personal task stopped
by the former manager-only check, `RecoverRejectedPipelineWaitsAsync` matches the verified rejection to
the claim, installation, task, revision and failure. It rechecks grants and project scope. A matching
wait keeps its original deadline. If that deadline passed or the observed version changed, the same
task becomes ready with one availability event. The restoration activity prevents another recovery
of the same failure. A later claim can restore a fresh future wait without granting another immediate
retry. Missing evidence, changed revisions and unrelated stops remain untouched.

During an upgrade, an operator can use the new AgentHost binary against its configured Headquarters
database without starting another server. Run
`dotnet CSweet.AgentHost.dll --reconcile-pipeline-waits <organization-id> <project-id> --preview`
to count eligible restorations and missed wakes. Omitting `--preview` runs that reconciliation in one
transaction for the project. For a server still running the old guard, `--follow-host <pid>` rechecks
the selected project every 30 seconds until that AgentHost exits. It starts no HTTP listener or
agent consumers. The normal background worker needs no operator action.

See [Mistral Games](run-reviews/mistral-games-neon-breakout-4d1369ab-2026-12-18.md) and
`PipelineWaitJourneyTests` for the incident and restart coverage.

See the [Prism Breaker run review](run-reviews/prism-breaker-pipeline-2026-12-15.md) for recovery of rejected QA builds.

- Review missing access or provider capacity in **Pipelines and environments**. A change of builder,
  certification, capacity or plan scope triggers reassessment. Owners can also request reassessment.
- **Use independent source QA** records an owner choice for an unconfigured project. It retains independent
  verification and all acceptance criteria. **Reassess pipeline** reopens that choice.
- After activation, pending eligible QA can request a build of its existing integrated revision.
  Only future qualifying integrations update development. An in-flight assignment retains its original inputs.

## Build and review

`GovernedMergeWorkActionExecutor`, `TaskIntegrationWorkActionExecutor` and `WorkDeliveryService.QueuePromotionBuildAsync`
record a run alongside the accepted merge receipt. `ProjectPipelineWorker` reconciles durable runs on startup and during
operation. Dispatch rechecks project scope, repository policy, installation grants and provider eligibility.
Build completion wakes pending runs. The provider idempotency key binds the pipeline revision, commit and retry number.

`PipelineAuthority.ProviderGapAsync` checks certification, installation and recipe eligibility
separately from the live Office heartbeat. During a capacity wait, `AdvancePipelineAsync`
retains the queued or building run, its build identity and its retry budget. The next
scheduled check can proceed after reconnect. Build submission commits the assignment,
pipeline binding and request outbox in one transaction. `PipelineBuildDispatch.CanStartAsync`
checks that binding again at assignment and claim.

`PipelineBuildDispatch.Due` also discovers old runs blocked with the combined capacity
diagnostic. After authority and capacity return, `RecoverLegacyAsync` retains nonterminal
builds and reconciles saved receipts. A failed npm restore can get a fresh submission key
only within the retry budget, with an exact queued QA reservation and every lockfile pin
already authorized. Recovery reads the original private source through GitHost. It preserves
the previous build receipt and changes no package grants. The broker rechecks authorization
even on a cache hit.

The package broker marks a missing pin with HTTP 403 and `X-CSweet-Package-Approval: required`.
Interrupted build authorization returns HTTP 409. The installed 1.2.0 provider handles 409
as a general toolchain failure. Node TypeScript 1.2.1 reports `build-authorization-interrupted`
for conflicts and unmarked denials. Upgrade Headquarters before selecting the newer provider.

Only governed merges and integrations into the configured release source or target can advance development.
Other integrated branches and unmerged QA candidates can build without moving development. A failed, blocked,
or older completion leaves the last healthy deployment intact. CI does not approve QA or add a release gate.

`ProjectPipelines.ReserveAsync` queues eligible agent reviews before dispatch. One review per project pins the exact
candidate, build, SHA-256 and generation. The last QA package remains available while idle. A later candidate waits
until the active review is finished, cancelled, blocked or reassigned. The worker releases stale reservations.
`DeliveryCandidateWorkspace.OpenDeploymentAsync` verifies the complete paged archive and materializes a temporary
site for testing without a source clone or rebuild. Game browser compute consumes those exact ZIP bytes.
A successful download alone cannot satisfy the existing review criteria.

Managed browser reviews wait for an approved web pipeline or explicit source verification. Missing
QA access, an unavailable build or a busy reservation holds the review without consuming an author retry.
Source review remains available for tasks before integration, non-browser projects without a web pipeline,
multi-repository or document-inclusive aggregate reviews, and planning constraints containing the exact entry
`QA requires source inspection.`. Permanent dev and QA references point to stored packages. They do not run
persistent backend processes, databases or a separate dedicated VM per project.

Planning can declare `WorkItemVerificationRequirement.RequiredSurfaces` as `source`, `packaged-site`,
or the required service origin. `WorkItemVerifications.VerificationGap` flags unsupported service observations
and mixed source plus packaged-site requirements. Browser criteria that explicitly name `npm run dev`
or `npm run preview` without a declaration need clarification. Keep required observations open until
an isolated runner can provide them. A successful static build cannot establish service behavior.

For task plans without declared surfaces, `ProjectPipelines.MixedTaskChecks` compares
the browser interaction indexes with the full acceptance list. If some criteria
fall outside that list of indexes, QA gets the integrated source and runs the browser
checks against its local build. Explicit surfaces, browser-only tasks and aggregate
gates keep their existing rules. See [QA recovery](features/work-management/review-qa-recovery.md)
for retained site-only attempts.

For a blocked game QA probe, provide the missing capability through the authorized infrastructure owner.
The manager can retry the same stage on the retained candidate. Actual failed browser assertions, findings
and unmet product criteria continue through the defect path.

## Agent responsibilities

| Responsibility | Expected behavior |
| --- | --- |
| Build engineer and technical director | Propose certified recipes, inspect runs, repair provider or packaging failures. |
| Game and software QA | Verify the pinned candidate, identify the exact tested bytes, and retain independent evidence. |
| Producer and director | Share the current dev build on request and label QA as unconfirmed. Require matching independent playtest evidence before proactive demo outreach. |
| Developers, creative specialists, product, architecture and staffing | Use the shared SDK guidance for planning and handoffs. Keep local author validation separate from independent acceptance. |

## Playing a build

The portfolio's **Latest deliverable** link and the Overview delivery widget prefer the displayed build's ready,
unexpired hosted URL. For a packaged site it opens `/play/{buildId}` under the
project and starts the site in `ProjectBuildPlayer` without the build picker.
`BuildPreview.LoadAsync` retrieves the authorized package and verifies it before
either player renders it. The Delivery tab offers the latest package download.

The **Builds** link in the Overview delivery widget opens `/organizations/{organizationId}/projects/{projectId}/play`
in a new tab. If inspection indicates a playable build but omits the latest build details,
**Play Latest Build** opens that picker directly. A successful task can be played while the story is open and QA is pending.
`ProjectBuildCatalog.ReadAsync` checks for an accessible pinned site, a ready unexpired HTTP(S) preview
or a recognized binary in the build outputs. A project with only documents or failed builds has no play action.

`GameDemoPackage.ListAsync` checks current membership again when the player opens. The picker shows up
to 12 successful builds, newest first. QA status comes from the matching run, reservation and review stage.
Opening the player leaves the Development deployment and QA queue unchanged. Web packages open in an
opaque-origin iframe after `BuildPreview.Create` verifies the archive against the API's SHA-256 ETag.
Cross-origin clients need access to that header. Hosted previews open via a link. Downloadable builds
retain their declared file paths in the ZIP and must be run locally.

Authorized project members can open `/organizations/{organizationId}/projects/{projectId}/development`.
A build-specific demo link stays pinned when development advances. The sandboxed browser preview supports simple
static sites and bundled scripts. Use the download for sites relying on module graphs, relative CSS assets, workers,
storage, or a local server. The preview is not acceptance evidence.

## Operations and rollout

Apply `ProjectPipelines`, `PipelineRetry`, `PipelineTransfer` and `PipelineReadiness` through the normal database upgrade. Publish
`CSweet.WorkManagement.Contracts` 5.17.0, then `CSweet.Agent.SDK` and `CSweet.Agent.Testing` 5.58.0,
then publish the agents and update them through Installed Agents. Review capability changes before activation.
For Vite projects, install and certify Node TypeScript 1.1.0 on compatible capacity.
Update a qualified builder (Build Release Engineer 3.3.0 or Technical Director 6.18.0),
Game QA 5.11.1 and the relevant developer (Game Engineer 4.9.0 or Software Developer 2.8.0).
Do not edit installed payloads. Keep the API, AgentHost and UI on the same revision.

- For a missing deployment, inspect run status, provider eligibility, job assignment and site directory.
  Resolve the cause before retry. Interrupted submissions reuse their key. A terminal build gets a fresh attempt.
- For waiting QA, inspect the reservation, candidate run, QA artifact grant and browser compute readiness.
  Finish or cancel the current review before pausing a pipeline. Pausing releases queued reservations.
- `ProjectPipelineTests` covers packaging, replay, review serialization, failure and out-of-order completion.
  `ProjectPipelineClientTests` covers ordered transfer. Agent harness cases exercise the release builder and both QA roles.
