# Technical review and independent QA recovery

## Interrupted inference and retained fixture reports

`WorkOrchestrator.RecoveredInferenceAsync` handles a technical review that
stopped without a verdict. The final three calls on the completed worker
lease must be queue failures on one provider. The worker's earlier successful
generation identifies the model. A later successful generation on the same
organization, provider and model makes the review eligible once per stage.
`CurrentReviewProofAsync` verifies the publication and review grant.
`PendingDirectionAsync` rechecks the original management decision at
dispatch. A second outage cannot reset the stage attempt budget.

For an already-resolved finding, `ImplementationOutcomeReader.ExpandFixture`
can accept literal fixture arguments for the retained regression. The
runtime composes the negative control and includes the passing command once.
`ReviewRegression` verifies both outcomes without asking for a new edit.
An older report that only carries a legacy control string retains its prior
semantics. Disputed findings and decision requests cannot add fixture arguments.

`RecoverUpdatedExecutorsAsync` recognizes a stopped legacy fixture report
only after the assigned developer is updated. It verifies the protected
assignment, remaining attempts, active work, repository access and original
direction. Normal dispatch and independent review still apply.

Run `Review_resumes_on_provider_recovery_with_original_direction` and
`Updated_developer_resumes_retained_fixture_once` to exercise restart and
redelivery. `Prism_Breaker_resubmission_requires_the_reported_failure`
exercises the two developer callbacks. The cross-agent
`ReviewCorrectionRealIntegrationFailedQaReviewedReworkAndPassedQaReachDone`
uses their submitted files, real Git, scripted model responses and independent
QA on the integrated candidate.

## Repository lock recovery

`InternalGitRepositoryStore.AcquireRepositoryLockAsync` keeps the existing
exclusive lock and 30 acquisition attempts across reads, writes, snapshot
checks and integration. It waits up to 10.5 seconds in total for a sharing
violation before returning the typed busy error. Cancellation interrupts
the wait. Only acquiring the lock repeats. A caller performs Git effects
once after acquiring it. `WorkspaceOperationErrors.IsRepositoryBusy` checks
both the conflict status and the service code.

`WorkOrchestrator.BusyReviewCallAsync` checks a verdict-free processing stop
against the last authenticated broker call during the reviewer's completed
lease. The operation must be a merge review or history read of the same task
and assignment revision with a matching `workspace.repository_busy` HTTP 409.
The existing stage budget and backoff govern the retry. The scheduler records
`stage.repository-busy.retry-scheduled` before manager escalation. Other
conflicts, denied access, product findings and exhausted attempts do not
qualify.

`BusyReviewProofAsync` checks the retained publication against the earlier
integration check before recovering a stopped review once per stage with
`stage.review.lock-recovered`. The regular dispatch checks the current refs.
`PendingDirectionAsync` uses the decision event's original attempt to
revalidate ownership after an interrupted read. The independent reviewer
still owns the verdict. See `Review_lock_retry_preserves_direction_and_budget`
and `Review_inspection_waits_for_a_checkout_and_honors_cancellation`.

## Published work and cleanup

`GitWorkspaceCapabilityHandler.CleanupAsync` authorizes the assignment before
trying removal. If the worker permits retention and the published checkout
still matches its publication, an operational cleanup failure records a
diagnostic and a seven-day retention deadline. The worker receives
`Removed=false` and can return its original submission. Denied access,
stale assignments, caller cancellation and mandatory removal still surface.
The platform never infers that an unconfirmed removal succeeded.

For earlier blocked deliveries, `WorkOrchestrator.PublishedBeforeCleanupAsync`
requires the final verified cleanup audit from the same lease and the exact
empty stop it caused. The active plan, authorized author, assignment,
current publication and saved `software-development.published-candidate.v1`
record must agree on the task, attempt, branch, commit and passing checks.
The scheduler retains the original stop and submission in
`stage.publication.recovered`, projects the saved output on the same attempt
and uses the policy's `code-published` transition to technical review.
The protected worker reply remains intact. No new author lease, publication,
review decision or integration receipt is created by recovery. Normal review,
sequencing and dependency checks continue to apply.

See `Checkpoint_retry_publishes_once_and_preserves_review_evidence` and
`Cleanup_after_publication_restores_only_the_verified_submission_once`.

## Findings outside the reviewed work

From SDK 5.72.3, `BranchDiffTechnicalReview.ReviewAdvisoriesAsync` retains
out-of-scope defects and contradictory observations in `separateFindings`.
They do not count as failed criteria, suppress a verification request or
override the independent verdict. A finding with confirmed separate
ownership remains an advisory. Changes to verdict routing invalidate the
cached verdict while compatible file receipts stay reusable.

`WorkItemDiscussion.RecordSeparateFindingsAsync` records each distinct finding
as a `review.follow-up` discussion entry with its own activity, board update
and discussion notification. The ticket and finding text identify a repeat.
The review attempt and commit identify the evidence. The board manager can
triage the record without changing the active sprint. Review text cannot
request a reply by mentioning a person. No dependency, automatic execution
or approval follows from logging. Older reviewer packages can still return
`ownerFindings` and require their original decision process.

## Owner findings and busy Git checkpoints

`WorkOrchestrator.RecoverStoppedAssignmentsAsync` checks retained stops during
an active sprint. It verifies the protected work assignment, current reviewer
or developer, repository access, delivery plan, stage and remaining attempts.
The existing scheduler issues the lease. Recovery does not approve a review,
change an assignment or create another publication.

For a technical review with owner findings, `ReviewDirectionAsync` matches a
current requirement decision to the exact stopped outcome. The board manager
and deciding supervisor must still hold their roles. The legacy follow-through
path correlates manager actions on the review and related work using the decision
ID. A comment by itself confers no authority. Sequenced work must complete and
have a matching integration receipt before the review resumes. The dispatcher
rechecks the recorded decision and passes it as `manager-direction` for independent
assessment against the current target. The event is `stage.review.direction-received`.
If the reviewer also recorded an unmet criterion, the new review receives that
criterion, its negative assessment and its evidence. The ownership decision
does not satisfy the criterion. An unexplained negative assessment without
a sequencing prerequisite stays blocked.

When the manager files a separate backlog item instead of posting a second
comment, recovery checks the manager's item creation activity, accountable
owner and both links. The follow-up must reference the decision and source
ticket, and the original manager action must identify the follow-up. Its
existence supplies ownership evidence only.

For a legacy mixed review, `ReviewDirectionAsync` recognizes a single
authenticated `decision-relay` or `management-direction` comment on the
affected ticket. Both must reference the current decision for the exact
blocked review. `RouteReviewCorrectionAsync` requires a correction outside
the owner-only subset and no pending verification request. The scheduler
checks the existing rework edge, budget, assignment and publication. It
preserves the entire blocked report and records
`stage.review.correction-directed` on the next author stage.
`CorrectionDirectionAsync` rechecks the decision, exact previous revision,
relay and assigned worker before supplying the manager's original instructions.
This permits a correction while review and QA still require new evidence.
An owner-only report cannot trigger this path. A sequencing comment cannot
authorize edits. See `Directed_mixed_review_reaches_done_once_after_restart`
and `Management_direction_requires_a_current_mixed_review`.

After rework or conflict resolution, `EarlierRoutingAsync` checks the earlier
assignment, plan, scope, planning revision, decision and follow-through again.
Only a separately scheduled review receives that history. The earlier source
and target identify the historical observations. They authorize no retry,
approval or merge of the new candidate.

`GitWorkspaceCapabilityHandler.WorkspaceFailure` propagates a retry hint for
`workspace.repository_busy` on workspace sync and inspection. The existing developer checkpoint
budget bounds retries. For a retained stop, `BusyCheckpointAsync` checks the
last verified broker call in the completed lease. The failed checkpoint must
name the same commit as the available, unpublished workspace saved during
that lease. A different tip, missing evidence or a permanent failure stays
blocked. The event is `stage.checkpoint.recovered`.

For a developer inspection, `BusyAuthorInspectionAsync` uses the same
`BusyCheckpointAsync` proof as restart recovery. The failed inspection's
broker result must match the worker stop and the worker must still have
inspection access. An archive inspection has no pushed commit. It uses the
SHA-256 recorded by the successful upload from the same lease. A Git
inspection must name the retained commit. Both require the same ready,
unpublished workspace and exclude later writes.

New stops use `stage.repository-busy.retry-scheduled` and the current stage's
backoff and attempt limit. Previously blocked assignments resume once through
`stage.checkpoint.recovered`. The worker prepares the same revision and
receives the retained files and validation summary. Matching receipts can
be reused. Independent review and QA still apply.

`Stopped_assignment_recovers_only_the_bound_worker_once_after_replay` and
`Busy_inspection_resumes_the_saved_workspace_once` check
these paths with fresh hosts and duplicate delivery.

## Integrated source for task checks

`ProjectPipelines.LegacyInteractionTask` selects a checkout for task-level
interaction requirements with unspecified input surfaces. A single criterion
may require both browser interaction and repository tests. Interaction indexes
never establish that site files alone suffice. Explicit input surfaces,
smoke-only plans and aggregate build gates keep their own rules.

`WorkOrchestrator.RecoverQaSourceAsync` checks blocked quality stages on active
sprints. It matches the previous assignment and released deployment download to
the integrated commit. The report must have no findings, with at least one
unverifiable criterion and no failed product checks. An interaction criterion
can trigger recovery when QA has recorded the missing observation in
`MissingEvidence`. No wording is required. The task must still have the original planning, delivery
authorization, reviewer, checkout permissions and retry budget.

The scheduler records `stage.qa-source.recovered` once per stage and commit.
Normal dispatch issues the next lease on the existing stage. The Git broker
pins checkout to the integration receipt. The previous deployment and QA
observations remain on record and all criteria still require verification.
`Mixed_QA_leases_the_integrated_source_once_after_restart` exercises this path.

## Software permission follow-up

When the only missing QA criterion is a software permission check and the review
found no product defect, Producer 6.43.1 can continue the original management
decision. `SpecialistAgent.RecoverQaDirectionAsync` discovers the stopped attempt
on startup or redelivery. `ReviewSoftwareReportAsync` requires the linked reviewer
reply and [Headquarters verification](compute-dependency-restore.md) for that
attempt, integrated commit and observed lockfile. A personal tracker supplies no
authority to retry.

The Producer assesses whether the selected direction permits a retest. Before
requesting one it checks the current decision, assignment, plan, accepted brief,
criteria, integration and remaining attempts. The request uses a stable key and
the expected assignment revision. The assigned QA worker owns the next verdict.
The regression `Software_report_reopens_only_the_authorized_QA_lease_once` checks
the original ticket and worker lease across restarts.

## Misplaced document checks

An agent that manages both the board and its active delivery plan can use `ControlWorkDeliveryPlanRequest.ReturnCriteria` with the `return-review-criteria` action. `WorkDeliveryService.ReturnReviewCriteriaAsync` requires planning, retry and delivery authority. The caller identifies the blocked ticket and current planning revision, stalled review attempt and each failed criterion's position and existing accountable issue. Each issue must remain open, linked to the ticket and grounded in the same accepted source. Existing approvals, verification requirements, exhausted attempts and aggregate work already underway preclude this correction.

The transaction preserves the original author submission, the failed verdict and the active review assignment. It updates planning and delivery together, refreshes the plan's input digests and reviewer grant, and records `stage.criteria.returned`. Only the review is queued. `RequireReturnedCriteriaAsync` follows reopened issues through their latest episode and requires resolution evidence before project completion.

The game Producer's `ReturnMisplacedChecksAsync` evaluates current evidence and management direction on a stop or reconnect. The model can select eligible checks or decline. Code binds the identifiers and revisions. A rejected request gets one correction opportunity. See [the December 23 incident](../../run-reviews/glimmer-games-neon-breaker-8fa82d18-2026-12-23.md) and `DocumentOwnershipJourneyTests.cs` for the original conflict and restart coverage.

## Production code

- SDK `TechnicalReviewJson.ReadAsync` requests a strict response schema, rejects malformed/duplicate/unknown fields and inconsistent evidence, and allows one corrective response for the failing page or final synthesis. `PlatformChatClient` and `PlatformLlmCapabilityHandler` carry the schema and provider finish reason across the broker. Installation output budgets remain platform policy.
- SDK `BranchDiffTechnicalReview.ExecuteAsync` accounts for every contiguous authorized diff page. Model content separates concrete blockers, observations and cross-page questions. Synthesis must resolve every blocker explicitly and cover every exact criterion with reviewed offsets. Overflow returns rework after complete coverage; no finding is silently dropped.
- SDK `DeliveryTaskTechnicalReview.ExecuteAsync` stores validated page evidence in operating state, keyed by policy, publication, source/target, patch digest and planning/assignment/scope identity. Resume reauthorizes and checks each page hash. A replayed write returning different accepted evidence stops synthesis. Final current-item and candidate reads precede the verdict. Commit identities are attached by code.
- QA `GameQaExecution.ExecuteCapabilityCoreAsync` reads the authorized typed current item before validation and rechecks planning/delivery before accepting evidence. Raw dispatch contains `deliverySpecificationJson`; it is not a typed `WorkItem.Delivery`. Hierarchical results always use `WorkDeliveryReviewResult`, with the exact integrated commit, complete criterion coverage and repository-bound command evidence.
- QA `GameQaReport` accepts only flat, correctly typed report arguments and returns corrective feedback for invalid arguments/evidence. No nested-report or encoded-boolean/array compatibility remains. Existing standalone artifact QA is a separate authorized workflow.
- Engineer `GameEngineerProfile.SystemPrompt` honors Ready InternalGit, the agreed platform build/preview path, preserved-candidate rework and canonical feasibility review. It calls for application/assets/malformed-path/consent checks alongside build and health checks; it cannot invent executed evidence.

JSON is the workflow transport for decisions and evidence. The reviewer still writes prose in summary, evidence and finding fields. The platform needs explicit approval, exact identity and criterion fields to decide whether integration or rework is authorized. Model-generated JSON is validated input, never a grant or an automatic merge instruction.

## Explicit task scope amendment

`WorkDeliveryService.AmendTaskAsync` is exposed only through authenticated
`POST /api/organizations/{organizationId}/work/delivery/tasks/amend` with the
platform-owned `AmendWorkDeliveryTaskRequest`. It adds no agent mutation capability
and does not change the WorkManagement.Contracts package.

The actor must have the normal project configuration/board read grants and be the
project/release manager or organization owner. The plan must be paused, the task
blocked, revisions current, and all affected attempts drained. Promoted scope is
immutable. Only requirements, acceptance criteria and constraints may change;
dependencies, staffing, delivery kind and all accepted artifact/architecture
identities are preserved. `UsePlatformPreview` requires Ready InternalGit and an
assigned release build-readiness stage, and selects its existing `compute-test`
readiness path.

One serializable transaction updates task planning/delivery and revision pins,
invalidates prior aggregate candidates, revokes their stage grants, records the
mutation receipt and notification outbox, and creates a blocked author stage.
The publication and prior evidence survive. Resume does not retry that writer.
`ResolveReworkBaseAsync` carries the immediate unintegrated candidate forward;
after integration, rework starts from current story state.

## Verification and its limits

Final local packages: SDK **4.3.2**, Technical Director **4.0.2**, Engineer **4.0.2**,
QA **4.0.0**. Agent identities, manifests, package metadata, pins and unpublished
release notes match. Agent tests/self-tests/pack consume the packaged SDK with
sibling SDK/work-contract references disabled. SDK tests use published work
contracts. Platform checks also disable sibling Office/Isolation references;
existing Memory source references remain necessary for this checkout.

- SDK: 427 tests, two HelloAgent tests, seven generated-template tests and template self-test pass.
- Technical Director: 126 tests and self-test pass.
- Engineer: 245 tests and self-test pass.
- QA: 84 tests and self-test pass.
- Platform: 129 focused tests pass, including amendment authorization/revision fencing, preview requirements, review schemas, integration/QA rework, runtime internet grants and preserved candidate selection.
- `AgentDeliveryJourneyTests` passes: production TD callback through the actual review tool schema; complete real Git diff paging with malformed fourth-page correction; trusted InternalGit task integration; production QA callback, snapshot hash checks, actual fixture command failure and canonical platform result validation; author rework, second review/integration, actual passing QA command and orchestration Done.

The connected journey scripts model responses and broker transport and uses human
completion as its dispatch boundary. Its authored fixture runs locally; it never
executes fetched game code on the host. It proves component handoffs, not installed
provider/grant/VM behavior, browser/device compatibility of NEON BREAK, or a live
hosted preview. Existing SDK tests cover interruption/resume, stale identities,
overflow and unresolved findings. Existing real Git tests cover lost promotion
responses and both pre/post-integration rework.

Run the optional cross-repository journey from the C-Sweet root with the TD and QA
checkouts at their documented sibling paths:

```powershell
dotnet test tests/CSweet.DeliveryWorkflow.Tests/CSweet.DeliveryWorkflow.Tests.csproj `
  -c FullPlanPackage2 -p:UseLocalCSweetAgentSdk=false `
  -p:UseLocalCSweetWorkManagementContracts=false -p:UseLocalOfficeContracts=false `
  -p:UseLocalIsolation=false `
  -p:RestoreAdditionalProjectSources=C:/Users/PC/Documents/GitHub/CSweet.Agent.Sdk/artifacts/full-plan-final
```

The test project is separate from the normal application solution because it
requires sibling production agent repositories. Its framework override matches
the QA harness dependency without upgrading the application framework.

## NEON BREAK rollout before retry

No live retry, scope mutation, merge, installation or grant change was performed
by this implementation. Read-only diagnostics still found the original blocked
task with planning revision 2 and the active scope-revision-1 delivery plan.

1. Publish the final SDK package and deploy/restart the platform broker/API changes before updating agents. Update Technical Director, Engineer and QA through the normal immutable package installation path; verify the active versions and SDK. Keep existing manager schedules OnDemand and the older YouTube Account Manager/Discord AlwaysOn. Check runtime timeout settings after synchronization, which may restore definition defaults.
2. Review/approve QA's new `runtime.internet.public.v1` request and npm registry access through normal installation grants. Confirm effective dependency restoration in its development guest; no source test grants that access.
3. Pause the plan, reread current plan/item/planning revisions, then submit the owner-approved task amendment. The local ignored evidence folder `artifacts/review-contract/completion-analysis/mvp-task-amendment.draft.json` contains the exact proposed MVP text and preserved source identities. Its observed revision is stale after pause and must be refreshed; do not submit it unchanged. It replaces Pending/null repository statements and GitHub-only CI requirements while retaining the engine/browser/creative requirements.
4. Resume the plan and explicitly retry the new blocked author stage only after installed-runtime smoke checks. Repair the preserved candidate: malformed URL handling, missing-asset status, application loading, consent behavior, provider-appropriate build/preview recipes and accurate readiness/feasibility documents need observed checks. Local platform tests do not certify those application fixes.
5. Require current technical approval, a trusted task integration receipt, and independent QA of that exact integrated story commit with all accepted criteria evidenced before Done. Unavailable browser/device evidence must remain an explicit manager decision or require the missing environment; it cannot become a pass. Then verify dependent task 12 becomes eligible. Story/release review and exact-source hosted preview readiness remain separate gates.
