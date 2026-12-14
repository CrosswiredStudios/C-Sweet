# Project pipelines and QA deployments

## Set up a project

Use the project's Delivery view and expand **Pipelines and environments**. Check the repository, certified provider,
recipe, configuration, target, and site directory. Only an organization owner can activate, pause, or retry a pipeline.
Activation applies to future managed integrations. It does not replay old merges, provision machines, or publish releases.

- An installation authorized for build requests and pipeline proposals can call
  `PlatformCapabilityClient.Pipelines.ProposeAsync`. Use `ReadAsync` first and pass the latest revision.
  A conflicting proposal requires a fresh read. The proposed revision has no execution authority.
- `WorkDeliveryService.SuggestPipelineAsync` also drafts the first definition on activation of a single-repository release
  plan with a certified recipe and a qualified build-readiness assignee. An existing definition takes precedence.
  Compute-test plans without a recipe need a separate proposal.
- The provider's existing execution pool supplies isolated build workers. Assign dedicated capacity there when needed.
  The project has one active pipeline for one repository. The pipeline runs the selected provider recipe.
  It does not execute arbitrary workflow YAML or listen for changes made directly on external Git hosts.
- For static output use `dist` for the Node web adapter or `.` for a site at the output root. Only declare a root
  containing files intended for reviewers. A null root runs package-only CI with no static deployment.
  The site must include an HTML `index.html` and fit 4,096 files, 64 MiB expanded and 16 MiB compressed.
  `WebPreviewBundle.ReadAsync` verifies the source manifest before `ProjectPipelines.Package` creates the ZIP.

## Build and review

`GovernedMergeWorkActionExecutor`, `TaskIntegrationWorkActionExecutor` and `WorkDeliveryService.QueuePromotionBuildAsync`
record a run alongside the accepted merge receipt. `ProjectPipelineWorker` reconciles durable runs on startup and during
operation. Dispatch rechecks project scope, repository policy, installation grants and provider eligibility.
Build completion wakes pending runs. The provider idempotency key binds the pipeline revision, commit and retry number.

Only governed merges and integrations into the configured release source or target can advance development.
Other integrated branches and unmerged QA candidates can build without moving development. A failed, blocked,
or older completion leaves the last healthy deployment intact. CI does not approve QA or add a release gate.

`ProjectPipelines.ReserveAsync` queues eligible agent reviews before dispatch. One review per project pins the exact
candidate, build, SHA-256 and generation. The last QA package remains available while idle. A later candidate waits
until the active review is finished, cancelled, blocked or reassigned. The worker releases stale reservations.
`DeliveryCandidateWorkspace.OpenDeploymentAsync` verifies the complete paged archive and materializes a temporary
site for testing without a source clone or rebuild. Game browser compute consumes those exact ZIP bytes.
A successful download alone cannot satisfy the existing review criteria.

Existing source review remains available for projects without a web pipeline, tasks before integration,
multi-repository or document-inclusive aggregate reviews, and planning constraints containing the exact entry
`QA requires source inspection.`. Permanent dev and QA references point to stored packages. They do not run
persistent backend processes, databases or a separate dedicated VM per project.

## Agent responsibilities

| Responsibility | Expected behavior |
| --- | --- |
| Build engineer and technical director | Propose certified recipes, inspect runs, repair provider or packaging failures. |
| Game and software QA | Verify the pinned candidate, identify the exact tested bytes, and retain independent evidence. |
| Producer and director | Share the current dev build on request and label QA as unconfirmed. Require matching independent playtest evidence before proactive demo outreach. |
| Developers, creative specialists, product, architecture and staffing | Use the shared SDK guidance for planning and handoffs. Keep local author validation separate from independent acceptance. |

Authorized project members can open `/organizations/{organizationId}/projects/{projectId}/development`.
A build-specific demo link stays pinned when development advances. The sandboxed browser preview supports simple
static sites and bundled scripts. Use the download for sites relying on module graphs, relative CSS assets, workers,
storage, or a local server. The preview is not acceptance evidence.

## Operations and rollout

Apply `ProjectPipelines`, `PipelineRetry` and `PipelineTransfer` through the normal database upgrade. Publish
`CSweet.WorkManagement.Contracts` 5.16.1, then `CSweet.Agent.SDK` and `CSweet.Agent.Testing` 5.57.1,
then publish the agents and update them through Installed Agents. Review capability changes before activation.
Do not edit installed payloads. Keep the API, AgentHost and UI on the same revision.

- For a missing deployment, inspect run status, provider eligibility, job assignment and site directory.
  Resolve the cause before retry. Interrupted submissions reuse their key. A terminal build gets a fresh attempt.
- For waiting QA, inspect the reservation, candidate run, QA artifact grant and browser compute readiness.
  Finish or cancel the current review before pausing a pipeline. Pausing releases queued reservations.
- `ProjectPipelineTests` covers packaging, replay, review serialization, failure and out-of-order completion.
  `ProjectPipelineClientTests` covers ordered transfer. Agent harness cases exercise the release builder and both QA roles.
