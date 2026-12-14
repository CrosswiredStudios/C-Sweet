# Qwen Games / Prism Break, December 13, 2026

Organization `4a8deba9-9744-4be5-b8fc-d12f670dedca`. The owner requested a desktop browser brick breaker with procedural visuals, responsive audio and Chromium verification. The pitch excludes profiling and stress testing. The team accepted the pitch, hired the initial leads and submitted one project proposal. No project ID, sprint or execution lease existed at observation.

## What happened

Headquarters rejected Marcus's approval rationale at 4,219 characters. The next action belongs to Marcus on Gabriel's original proposal `86b9892a-38b7-47a8-8a9b-d80bf08dac31`. Session `d0e9abed-5647-49a0-8a03-2b2349548fa3` failed on the manager turn. Through 19:55:31 Pacific, all 19 submissions had the same audit payload hash and failed the same length check. From the end of the project review at 19:18:33.943 until 19:53:32.524 the organization recorded no model calls. The next call handled a delegation. The project review was never regenerated.

The coordination tracker `b890f63e-cdf3-474c-bba2-0ede55aa6d8e` blocked. The business review `5d8afa1d-978f-42d1-8b0b-a5f46fedcc7d` still described a missing proposal and had a four-hour review interval. The documentation task `83ab53aa-4159-4ffb-8093-c182c19e5c6d` ran reconciliation before doing its own work. It initially displayed automatic retry 5 of 5 with a review at 20:14:27 Pacific. Marcus requeued personal work earlier. At 19:53:37 the task was blocked with five retries exhausted and no scheduled review. Proposal discovery remains available independently of that task.

## Event evidence

Times are UTC on December 14, 2026. Subtract eight hours for local December 13 time. The table groups routine acknowledgments. Timestamps mark recorded facts. A decision's creation time does not establish when its prompt appeared to the owner.

| ID | UTC | Handoff and durable outcome | Source |
|---|---|---|---|
| 01 | 03:10:14.842 | Owner created Qwen Games. Evelyn joined at 03:10:40.098, connected at 03:11:08.760 and opened hiring preferences at 03:11:16.783. | CoreOrganizations, CoreOrganizationUsers, AgentRuntimeInstances, ExecutiveDecisions |
| 02 | 03:11:31–03:14:05 | Owner answered four setup choices. The publisher prompt was recorded at 03:11:50.754 and answered at 03:13:48.505. The corresponding chat turn started 1.04 seconds later. The 117.75 seconds before that answer cannot be assigned to agent scheduling or owner reaction from server data. | ExecutiveDecisions, ChatTurns |
| 03 | 03:14:10–03:14:39 | Leadership change published in 1.95 s. Evelyn hired Marcus. Evelyn claimed the fulfillment at 03:14:38.467 and confirmed it at 03:14:39.394. | AgentPlatformEventOutbox, AgentWorkAttempts, CoreConversationMessages |
| 04 | 03:15:16–03:15:54 | Marcus connected and asked for creative involvement and game direction. Owner answers at 03:15:29 and 03:15:41. Pitch sent 03:15:54.801. | AgentRuntimeInstances, ExecutiveDecisions, CoreConversationMessages |
| 05 | 03:16:22–03:16:24 | Evelyn's periodic review reconciled leadership and asked what to do next, 105 s after fulfillment confirmation. Owner paused further leadership work at 03:16:37. This branch ran alongside the pitch. | AgentWorkItems, AgentWorkAttempts, ExecutiveDecisions |
| 06 | 03:16:27.007 | Pitch decision to Marcus, claim at 03:16:28.430. Staffing request visible at 03:16:31.316. | AgentPlatformEventOutbox, AgentWorkAttempts, CoreConversationMessages |
| 07 | 03:16:43.478 | Staffing decision to Evelyn, claim at 03:16:44.581. Candidate selection and delegated hire ran twice in sequence, approximately 10–12 seconds per operation. Naomi joined at 03:17:07.605 and Gabriel at 03:17:29.770. | AuditEvents, CoreOrganizationUsers |
| 08 | 03:17:35.343 | Marcus opened proposal coordination while Gabriel was starting. Gabriel's work queued at 03:17:35.529. Owner reporting preferences at 03:17:53 and 03:18:13 did not gate it. | AgentCoordinationSessions, AgentWorkItems, ExecutiveDecisions |
| 09 | 03:18:10–03:18:26 | Gabriel connected at 03:18:10.372, handled onboarding and fulfillment, claimed the turn at 03:18:12.501, ran inference for 12.28 s and submitted the proposal at 03:18:26.742. Elapsed 8m 12s since creation, 1m 59.7s since pitch acceptance. | AgentRuntimeInstances, AgentWorkAttempts, AgentRunLogs, ActionProposals |
| 10 | 03:18:27–03:18:36 | Marcus claimed the reply in 260 ms. Review ran from 03:18:28.755 to 03:18:33.943. The dedicated approval wake published in 1.54 s and waited behind the active review. Both callbacks failed at the same schema check. | AgentWorkAttempts, AgentPlatformEventOutbox, AuditEvents |
| 11 | 03:18:55–03:44:27 | Personal work and attention callbacks reused the same rejected decision. A later personal review due 03:27:57.269 was published at 03:28:24.325 and claimed at 03:29:06.636. The scheduler and reconnection added about 69 s to a retry that could not succeed. | CoreWorkTasks, AgentWorkItems, AgentRuntimeInstances, AuditEvents |
| 12 | 03:53:32–03:55:31 | Marcus ran a 1.36 s shared-delegation call. A personal work requeue at 03:53:35 preceded the 19th rejection at 03:53:37. One pending proposal, zero workstreams and zero sprints remained. | AgentRunLogs, AuditEvents, CoreWorkTasks, ActionProposals, Workstreams, WorkSprints |

## Where events would help

- Have Evelyn reconcile affected leadership work when a hire is fulfilled. The next question currently came from a periodic review. This would improve the owner's experience without shortening the measured proposal path.
- Queue eligible on-demand activation when ready work first becomes durable. Gabriel's onboarding queued at 03:17:32.334, his runtime queued at 03:17:44.271 and the session took a further 26.10 s. Capacity and isolation setup need separate measurements before attributing all 11.94 s to polling. Initial runtime queue-to-session times for Evelyn, Marcus and Naomi were 24.70 s, 37.60 s and 31.24 s.
- Keep scheduled recovery for missed notifications. `AgentAttentionScheduler` uses a 15-second scan and treats on-demand attention as demand. A period wake followed by a reconnect review produced closely spaced callbacks for Naomi, Gabriel and Evelyn. Six additional runtime startups occurred by 03:33:40 without new inference. Coalesce equivalent reviews when the same current state was just read. Preserve any newer invalidation.
- On a permanent rejection, show the failed operation and assigned approver. `TrackProposalCollaborationAsync` currently suggests asking the Producer for another proposal. `ReviewProjectAsync` caches the model verdict before submitting it. Unchanged retries keep reusing it. A new notification alone cannot resolve a contract mismatch.

## Measurement and intervention

Read-only local PostgreSQL inspection, with agency and timestamps joined by organization, installation, work item and attempt. Through 03:33:40 there were 45 model-bearing run logs on qwen4-35b-a3b, including 25 decision explanations and 11 memory enrichments. Only 20 reported token counts. Capability totals are completed audit records including failures. No agent runtime failed during that window. Cancellations were idle timeouts. Headquarters build identity and client display times were unverified.

| Employee and installed version | Model calls | Reported input / output | Capabilities | Attention claims | Runtime starts / cancellations |
|---|---:|---:|---:|---:|---:|
| Evelyn 2.21.0 | 25 | 5,939 / 6,774 | 342 | 7 | 2 / 1 |
| Marcus 0.17.0 | 19 | 23,825 / 17,614 | 496 | 7 | 2 / 1 |
| Naomi 4.3.0 | 0 | — | 15 | 6 | 3 / 2 |
| Gabriel 6.25.0 | 1 | 4,748 / 5,662 | 105 | 7 | 3 / 2 |

Source work only. [Authored text inventory](../authored-text-limits.md) covers the field limits. The direct fix removes the project approval comment ceiling in the broker and governance service. A scripted AgentTestHost replay of the actual rejected rationale through the real broker handler and project executor created one project and preserved the full receipt across a fresh host. No live state edits, retries, deployments, owner decisions or agent changes were made by the investigation.

After the owner starts the rebuilt Debug host from Visual Studio, `ReviewAssignedProjectsAsync` can rediscover the pending proposal on the next authorized review. Check for one workstream with the original source proposal, one decision receipt, notifications to the requester and manager, and the next accepted planning action. Check the old blocked tracking card separately. No live recovery or execution is claimed here.

## Regression evidence

- `ProjectApprovalGovernanceTests.LongProjectReviewCreatesOneProjectAndPreservesTheFullDecisionAfterRedelivery` passed one scripted AgentHarness case. It replayed the recorded model verdict on two hosts against retained state. The project referenced the original test proposal, the receipt kept all 4,219 characters and each party received one decision notification in the outbox.
- `AgentConversationTests.LostConfirmationQueuesOneDirectTurnAndRecoversTheAgentsReply` passed three scripted AgentHarness cases, including a message over 70,000 characters. The tests recovered one direct turn after a lost confirmation.
- No model judgment changed. The tests reused the observed live verdict without requesting new inference.
