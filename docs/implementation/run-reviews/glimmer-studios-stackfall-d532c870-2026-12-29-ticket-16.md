# Glimmer Studios and Stackfall, ticket #16

The [event ledger](glimmer-studios-stackfall-d532c870-2026-12-29-ticket-16.events.json) tracks the original assignment and distinguishes agent actions from operator interventions. All times in this review are Pacific.

## Sprint 2, December 29 · Ticket #16

**Adrian resubmitted the board and piece at 9:20 PM.** The first publication passed rendering but included seven extra files. The revision removed all seven. Its exact checkout still conflicts with the acceptance wording. #17 waits for #16. The observed model was `muse-glimmer-1.5` with Engineer 4.17.1, Technical Director 6.29.0 and Producer 6.49.0.

**Repeated starts.** Between 8:47:40 and 9:19:01 PM, Adrian had 41 Starting events. Of these, 38 returned to the queue for certified Office capacity. Only three Office workload assignments existed. The first runtime handled the initial submission. The second handled two attention checks. Both were released while idle. The third ran the rework and its retry. [AgentRuntimeManager.TryStartAsync](../../../src/CSweet.Infrastructure/Setup/AgentRuntimeManager.cs) records Starting before [FleetAgentWorkloadRunner.CreateAndStartAsync](../../../src/CSweet.Infrastructure/Setup/FleetAgentWorkloadRunner.cs) checks capacity. Victor also had 44 capacity requeues in that window.

| Adrian's claim | Completed implementation / repair model calls | Outcome |
|---|---:|---|
| 8:48:42 PM | 22 / 59 | Published `8adafaab7ce8` at 8:57:25. Victor confirmed the 10×20 board and four-block piece. At 9:04:56 he returned it because the three root files came with three build copies and four browser results. |
| 9:07:10 PM | 45 / 48 | The required scenario check rejected `.` before opening Chromium. At 9:15:08 the agent retained checkpoint `1a0af0fb8b9f` with diagnostic `development.validation_failed`. |
| 9:15:13 PM | 27 / 36 | Gabriel requested one retry from the checkpoint. The inventory check passed and both browser checks passed against ignored `.verify-staging`. Adrian published the retained commit once. Headquarters dispatched technical review at 9:20:30. |

Counts use completed model rows in `AgentRunLogs` joined by the three work IDs in the ledger. Of 237 calls, 143 were in the repair phase. These phases can start fresh sessions in `AssignedDevelopmentService` while keeping workspace files. The retry consumed the same assignment revision and runtime.

**Why verification repeated.** The approved RepositoryV1 pipeline names web root `.` and requires `.csweet/pipeline.json`. `RepositoryPipelineRules` permits this static-site path. The SDK's `browser-scenarios-cdp.js` and both developer agents' `BrowserSmokeCheck` require a strict subdirectory. `DevelopmentDiagnostics.FailureKind` classifies that path rejection as application validation, which permits the Producer's `VerificationRecovery.RepairValidation` retry. This mismatch also affects other agents using the same checks.

**Remaining risk.** The second publication's patch adds the three game files, `.gitignore` and the pipeline declaration, despite the report saying the checkout contains three files. [RepositoryPipelineReview.Validate](../../../src/CSweet.Infrastructure/WorkManagement/RepositoryPipelineReview.cs) checks the declaration. The ticket's approved clean-checkout criterion counts every file. Planning needs to reconcile the three deployed files with required repository metadata. A root-site check should measure the exact publishable files in isolation and keep generated output outside the submission.

**Interventions and next check.** The observer read persisted records only. No manual retry, ticket edit or change to agent installations. Debug restarted after publication. The same review work ID remained pending at 9:22:24 PM. Check Victor's review of `1a0af0fb8b9f`, then independent QA and the first claim of #17.

### December 29 · Three-file requirement after review

Adrian's first plan specified exactly three files. His pipeline read at 8:48:53 PM showed Proposed. At 9:07:19 the binding was Active. His next plan explicitly allowed the declaration and `.gitignore` in the file count. The SDK's `RepositorySourcePolicy.Instructions` asks developers to maintain a root ignore file. The agent's `RepositoryPipeline.Gap` checks for the approved declaration. Neither instruction grants a waiver of the clean-checkout criterion.

At 9:28 PM Victor explicitly excluded both tracked helpers when approving the exact file count. At 9:35 PM Rohan (QA 5.19.2) reported 3/5 criteria met on `6ed0baa4e3ed`. Rendering passed. The patch showed five tracked files and the supplied snapshot lacked Git metadata. Rohan verified the browser behavior on copies matching the three game files.

At 9:38 PM Adrian submitted `74e1617b0edf`. Only `.gitignore` changed. His report explicitly required the three files plus both helpers. The test enforces the disputed exception. `AssignedDevelopmentService.BuildAssignmentPrompt` offers a ticket revision request and a finding can be marked `needs-decision`. No revision request was observed before resubmission. Technical review was dispatched again. No observer intervention. Check whether the team reconciles the original count with the pipeline before approving another submission.

### December 29 · Discussion and independent verification

The nine comments on #16 produced 21 completed notifications through 9:46 PM. All had `requiresResponse=false`. Both QA rejection notices reached Adrian, Victor and Gabriel. None of those six notification jobs invoked a model. Adrian's separate implementation reads at 9:35:37 and 9:36:48 returned both the technical approval and QA rejection. The team had the evidence. No one directed a question to a teammate about which files count.

All four participants had board comment grants. [WorkItemDiscussion.QueueAsync](../../../src/CSweet.Infrastructure/WorkManagement/WorkItemDiscussion.cs) distinguishes a directed question from a review result. The developer's `TicketDiscussionTools` can ask an assigned teammate or request a revision from the reviewer or manager, pausing that attempt. QA's `GameQaDiscussion.Tool` reads comments and `GameQaComment.PublishAsync` posts a verdict. QA can answer a directed ticket question. Among these four installations, QA alone lacked chat creation and message sending. A reply cannot amend an approved criterion.

At 9:42:57 PM Victor still marked criterion 4 satisfied while acknowledging the two exceptions. His request to Rohan concerned independent checkout and launch evidence for criterion 5. Rohan claimed that request. The original runtime later reported an expired assignment lease. As of 9:47:10 no result had been recorded. Check the original verification work ID for recovery and the ticket for an authorized resolution of the count. Observation only.

### December 29 · Recovery check and isolated replay of #16

**Live observation.** At 10:54:31 PM Pacific the original verification was still running. The last confirmation was at 9:43:42 PM. The deadline had elapsed at 10:43:25 PM. Runtime demand excludes work past its deadline, while claim processing previously depended on another activation to settle the lost lease. No stored assignment, permission, installed package, ticket, message or verdict was changed. Debug was subsequently offline.

**Source changes and isolated verification.** Headquarters and SDK 5.80.0 were tested with the original criterion and the opposing technical and QA findings from traversal 1. The test supplied the approved root pipeline path from #16. The sprint and participants came from the isolated workflow fixture. The QA role used the fixture name Quinn in place of Rohan. The live model `muse-glimmer-1.5` selected participants, asked the question, generated the replies and assessed the result using the production dispatcher. No operator supplied the resolution.

An early replay still proposed counting three files plus the pipeline as three. The SDK now supplies the approved prerequisite and the source policy, and checks any proposed in-scope correction separately from the conversation. The failed proposal is retained in `Fixtures/stackfall-16-disagreement.json`. The subsequent replay produced one public question, two correlated replies, one resumed lease and one decision notice to Gabriel. Both reviewers recognized the conflict. Adrian proposed either revising the approved scope or moving the metadata outside the checkout under an authorized pipeline change. Neither option was applied. No additional implementation attempt or replacement QA verdict was generated.

**Regression checks.** `TicketConsultationTests.cs` exercises fresh hosts over retained data, revoked access, an informational mention, and Daniel's recovery after an interruption with the same question and reply IDs. Lease expiry settles through the existing retry policy. The SDK tests also exercise a survey worker with a feasible plan and authorized or denied private messaging. These outcomes are isolated test evidence. Live recovery still requires updated Headquarters and participating agent releases. Check the original verification, subsequent lease, decision and independent QA after rollout.

### December 29–30 · Published releases and first restart

**Operator actions.** Published [SDK 5.80.0 and the 49 agent releases](glimmer-studios-stackfall-d532c870-2026-12-29-ticket-16.releases.md). The owner launched Headquarters from Visual Studio. The API was healthy and the local build used the in-progress SDK 5.81.0 and Work Management Contracts 5.35.0. That development checkout included separate work on `WorkObligation`. The isolated collaboration branch uses published SDK 5.80.0. The installed agents use the published 5.80.0 package.

Installed Agents updated all nine Glimmer agents and the bundled Personal Assistant. All ten revisions showed Built and Active. The four access review prompts covered existing high or unclassified access. The old and new manifests differed only in version. There was no permission expansion, manual ticket retry, assignment change or instruction to the team.

**Live result before agent updates.** At 11:53:02 PM, Headquarters tried to settle Rohan’s original work after its deadline. The API logged `Sequence contains no matching element` in `AgentWorkInbox.RecordTicketFailureAsync`. The temporary `review-verification` stage borrows the `quality` limits. Failure feedback looked for an independent policy definition, threw before the lease settlement committed and left the item blocked with diagnostic `b4bc8988-b49e-4570-9f2d-e51dd8273d2f`. Gabriel received the workflow alert. The attempt and lease stayed Running and Leased. Ticket revision 37, assignment revision 3 and the linked request were intact. The policy allows three attempts, with a 30-second initial delay. Only the first attempt had been used.

### December 30 · Recovery verification before restart

`AgentWorkInbox.RecordTicketFailureAsync` now uses the same `WorkOrchestrator.PolicyKey` and `RetryAttemptCount` as scheduling. `RestoreExpiredVerificationAsync` checks the original fault, ticket and assignment revisions, current stage and attempt, work identity and expiry before letting acceptance settle that attempt. The ordinary quality policy decides whether any follow-up work is allowed.

`Interrupted_verification_uses_the_quality_budget_and_retains_the_original_request` ran four deterministic AgentHarness cases. The interrupted and previously faulted cases resumed verification once and completed the original request. Reassignment and exhaustion did not grant another attempt. The fixture for a package upgrade now preserves the existing execution capability while changing the declared skill.

All 28 focused cases passed using both the source build and an isolated copy of the test host with the ten participating agent assemblies from the published bundles. Four cases used live inference, including `Ticket_consultation_live_16`. The other 24 used deterministic fixtures. The isolated host shares its SDK at runtime. The independent release checks verified each distributed SDK DLL separately. No work or test output was written into the company’s installed packages or ticket.

### December 30 · Restoring the outstanding measurement

**Operator action.** The user rebuilt and restarted Debug from Visual Studio. The API process started at 12:24:35 AM Pacific. No ticket action accompanied the restart.

**Autonomous result.** At 12:24:40 AM, `review.verification.expiry-reconciled` linked the original work and fault once. The inbox closed the expired lease. At 12:25:12 AM the scheduler checked whether it could dispatch a second attempt. It blocked before allocating work and alerted Gabriel. Assignment and planning revisions were both 3, scope revision was 1 and publication `423c03ba-f724-4a23-b328-69a37e06aa62` still pointed at `74e1617b0edfe8cd3ef3108ffdffd7fd311ed694`. The quality installation was still applying revision 2. The update from 12:01:35 AM had expired at 12:06:35 AM without a claim. The new session had no replacement update. By 12:32:24 AM the configuration service had switched to PendingNextStart.

**Prevention and recovery.** `McpAgentSessionService.EstablishAsync` now ignores expired configuration work when deciding whether a replacement runtime needs its own update. `WorkOrchestrator.DispatchOrCheckAsync` records a pending prerequisite while the verifier is configuring. `RecoverVerificationsAsync` rechecks the retained system stop against the same waiting review, approved plan, current publication, agent authority and remaining quality attempts. A separate hold, reassignment or superseded publication prevents recovery.

**Regression evidence.** All 374 selected Headquarters unit tests passed, including five `Establish_ReplacesOnlyUnclaimableConfigurationWork` cases. The 20 scripted review cases passed. Nine were `Interrupted_verification_uses_the_quality_budget_and_retains_the_original_request`, including the live failure pattern, configuration wait, replay and negative cases. Eleven were `Retained_verification_resumes_once_under_current_authority`.

The rerun using the ten verified release assemblies passed 33 of 33 workflow cases. The three `Work_input_document_author` cases and `Ticket_consultation_live_16` used the configured live model. The remaining 29, including QA recovery and the alternate software developer, were deterministic. The real ticket remained untouched during these tests.

**Live configuration acknowledgement.** At 12:34:36.856 AM Pacific Rohan’s replacement runtime acknowledged revision 2. The installation returned to Current. The 12:24 AM API still showed one failed attempt on the original stage at 12:40 AM. The next check after the Visual Studio rebuild is one `review.verification.authority-revalidated` event, then a new work ID under the original request and a claim from the assigned verifier. A lease alone does not establish agreement on criterion 4.
