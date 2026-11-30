# Chat turn diagnostics

## Operating-state key validation

The October 21 Naomi documentation handoff failed at `ProjectIdentityInference.InferProjectIdentityAsync`:
concatenating the accepted-evidence key and a provider/model digest produced a 162-character
attempt key, exceeding the 160-character contract. This happened for every model; changing models
changed the digest, not its length. `PitchProtocol.CachedAsync` also reused keys as decision
fingerprints, whose bound is 128 characters.

SDK 5.3.0 adds `AgentOperatingStateKey.Create` and `AgentOperatingStateValidation`. The client,
`AgentTestRuntime`, `McpToolCatalog` schemas and `PluginOperationsCapabilityHandler` use that shared
contract. Creative Director 2.1.8 preserves accepted identity keys, hashes a structured attempt
identity into a separate bounded key, and hashes decision fingerprints separately. Update through
the published agent release; existing platform key bounds already accept the corrected requests.
`AgentOperatingStateKeyContractTests` exercises the real schema/handler and SDK fake path together.
Generic “execution stopped unexpectedly” ticket feedback can obscure this nonretryable capability
validation failure; inspect `agent.capability.executed` audit error details for the actual field.

How to find out why a Communications answer failed. The user-visible text is deliberately generic
("The agent couldn't complete that request. Please try again."); the cause is persisted on the turn,
its trace, and agent-side records.

## Published state-write fix versus an older installed Director

A November 14 pitch submission and its retry failed before generation with
`idempotency.content_mismatch` on `video-game-direction:portfolio`. The audit's
`actorPackageVersion` and the current business installation both identified Director
0.8.3; the global definition used by the fresh hire was also 0.8.3. That version reused
`portfolio-index:<conversation>:intake:<phase>` while changing `updatedAt` and the payload
fingerprint. The conflict is a changed-content replay, rather than ordinary concurrent
revision contention. Retrying the same package cannot repair that mutation identity.

Director 0.9.0 already moves `SaveStateAsync` and `UpsertPortfolioIndexAsync` to the shared
`DurableAgentState` helpers. The normal Installed Agents check offered 0.9.0 for this
installation. Apply that reviewed definition update and let normal installation
synchronization finish before retrying the failed chat turn from its diagnostic dialog.
The saved answer remains in the conversation; no business reset or direct record repair
is needed. A terminal nonretryable chat fallback is not automatically replayed merely
because periodic manager reviews are running. Confirm the deployed employee package
version as well as the published release when diagnosing a fresh business.

## Turn lifecycle

### Agent handoffs are not personal-memory sources

The October 22 Prism Break alert reconciliation exposed a deterministic delivery race. A Naomi
to Gabriel relay used a legacy `DirectHumanAgent` conversation whose initiator was actually an
agent. `ChatTurnService` created its ordinary capture outbox, while `ChatTurnWorker` prepared a
valid prompt without personal recall. `CaptureEpisodeCoreAsync` correctly refused to store the
agent conversation in a human relationship partition. The enrichment worker then incorrectly
treated that inapplicability as invalidated evidence and wrote a `MemoryCaptureExclusion`.
The already queued request was consequently rejected as `memory.recall_stale` before delivery.
The live exclusion preceded rejection; an acknowledgement was not completed reconciliation.

`AgentMemoryService.IsNonPersonalCaptureAsync` distinguishes current nonpersonal business
messages from invalidated memory sources. Interactive capture is a no-op; the background worker
settles an applicable legacy outbox job without an episode, enrichment, error or exclusion.
Previously captured, accepted, invalidated or excluded sources retain strict validation.
Prompt/recall receipt authorization, audience checks, erasure and authority-generation fencing
are unchanged. Old exclusions and failed turns are retained; recovery requires a newly
authorized source message, not modification or recertification of the rejected receipt.
`QueuedAgentHandoffSurvivesNonPersonalMemoryCaptureWithoutExcludingItsSource` exercises both
AgentChannel and legacy DirectHumanAgent routes through real PostgreSQL capture and queue
delivery. The queued-sender authority suite continues to test revoked and restored access.
Verification passes 33 distinct focused cases without skips (32 initial cases, then both
conversation-route cases after expanding the regression). The isolated API build passes;
the local API was restarted with that build while agent and compute processes remained intact.
The old rejected source/exclusion was not edited. A fresh owner-authorized relay is the live
recovery check; acknowledgement alone remains insufficient evidence of execution.

`ChatTurnWorker.PrepareRuntimeAsync` keeps new replies queued while the agent is queued,
starting, reconnecting or stopping for recovery. `ChatTurnService.DeferForRuntimeAsync`
persists the next discovery time in `LeaseUntil` and releases the worker so other chats
can proceed. Later replies to that employee in the same conversation remain ordered.
Reclaims preserve the same attempt; memory recall is prepared only after
readiness, and existing durable dispatches can recover results even while the runtime
is offline. The former 30-second startup window no longer produces a failure response.
Terminal startup failures and the original `ChatTurnOptions.HardTimeout` safety limit
remain failures. Cancellation is preserved; `runtime.waiting` explains the queued state.

`ChatTurnTraceSequence.NextAsync` allocates diagnostic sequences with an atomic database
increment. Both `ChatTurnService.TraceAsync` and `AgentMemoryService.AppendTurnMemoryTraceAsync`
use it; long-lived tracked turns must not allocate sequences themselves. Otherwise background
enrichment can collide with streamed output and break response handling after business effects
have already completed.

`ChatTurnService.ClaimNextAsync` retains the attempt when its exact durable chat dispatch exists.
`ChatTurnWorker.ProcessAsync` reuses that work and reads its persisted progress, including the
final response, instead of enqueueing another generation. Explicit user retries create a new
turn. A lease recovery is not authorization to replay completed document/approval effects.

`ChatTurnWorker` (`src/CSweet.Api/Chat/ChatTurnWorker.cs`) claims a `ChatTurn`, dispatches it to the
target agent as durable `AgentWorkItems` work, relays streamed chunks, then commits the answer. Status,
error code, error message, partial response, and attempt count live on `ChatTurns`; every step writes
a `ChatTurnTraceEvents` row (categories: `system`, `memory`, `model`, `reasoning`, `activity`, `draft`,
`output`).

After a reviewed memory erasure, `ChatTurn.MemoryErasedAt` marks cleared diagnostic copies:
`PartialResponse` and error detail are removed, trace rows are deleted, and `ErrorCode` becomes
`memory.source_erased`. Original conversation messages remain available. `ReviewedMemoryErasure`
fences late diagnostic writes and identity recreation; the immutable erasure receipt records the
operation and pending runtime acknowledgements. Recover its status from **Check a saved erasure
operation** on the Memory page. New turn/trace audit records omit copied chat content; unverifiable
older audit copies block erasure. See [memory hardening](features/agent-memory-hardening.md).

## Failure branch map

`AgentRuntimeInstance.CurrentMemoryReadEvidenceVersion` is **4**. Memory read evidence now
belongs to a **runtime + work item + attempt**, rather than every later task in a process.
Completed receipts remain immutable audit/erasure evidence. Receiving
`com.csweet.work.personal-todo.available.v1` after a completed private chat must not trigger
`claim.relationship.consumer-kind` or rotate the agent. A stale completed model retry is
denied without resetting the next task. Current source/authority invalidation, expired
retained work, per-attempt receipt exhaustion and incompatible legacy runtime evidence still
use safety fencing. A version-3 runtime requires one replacement during rollout; the new
`TaskScopedMemoryReadEvidence` migration preserves receipts and adds their scope index.

| User-visible result | Code | Trigger |
| --- | --- | --- |
| "The agent couldn't complete that request. Please try again." | `turn_failed` | Agent error chunk (`agent_error`, `agent_work_failed`, `agent_progress_unavailable`, cancelled/dead-letter work), runtime not ready, missing installation/provider, empty model response, unresolvable terminal approval message, or any infrastructure exception |
| "...exceeded the N-minute safety limit..." | `timeout` | Turn hard timeout (`ChatTurnOptions.HardTimeout`) |
| "The agent completed its work without providing a response." | `agent_no_response` | Work completed with no final chunk |
| "The recalled context for this queued request is no longer valid. Please retry as a new chat turn." | `memory.recall_stale` | Queue delivery rejected missing, malformed or changed immutable recall evidence before releasing the payload |
| "The reply was interrupted because the agent's memory context changed." (with existing-document/approval and review-before-retry guidance) | `memory.runtime_reset` | Delivered work was fenced and settled while retained-context recovery waits for confirmed shutdown |

Before the fallback is written, `ChatTurnWorker` publishes an `agent.error` trace event with the
agent's sanitized failure text and stores `ErrorCode`/`ErrorMessage` on the turn; the final
`turn.completed` trace event repeats the code and detail.

## Where to look

For MCP `tools/call`, `McpGatewayEndpoints.CallToolAsync` returns invalid arguments as an HTTP 200
tool error with `_meta.csweet.failureCode=platform.capability.validation_failed` and `retryable=false`.
`ValidateToolInput` prevents dispatch and records a failed capability audit. Existing SDK 3.59.0
reads this metadata into `PlatformCapabilityException`; the runtime preserves the failure code.
It must not be diagnosed as a retryable `runtime.transport` outage. Malformed RPC envelopes and
actual transport failures retain their separate error paths.

The Naomi Producer-documentation blocker observed on October 8 was a schema mismatch in
`McpToolCatalog`: `suggest_user_action` excluded the supported `approval.review.v1` workflow.
The schema now admits approval `{ approvalId }` and hiring `{ role, recommendationId? }` using
separate `oneOf` alternatives. `ApprovalUserActionWorkflowResolver` and `UserActionService`
still enforce proposal ownership, the private approver chat, and idempotency. This correction
requires updating the platform host; it does not require a Creative Director package change.

For governed canonical work, `PlatformLlmCapabilityHandler.StreamAsync` now projects current published case instructions
through `MemoryRecallDispatchEvidence.PrepareCaseInstructionsAsync`. A change before the provider sends that prepared
context produces a dispatch denial with no retained read or reset. A change after dispatch still invokes retained-context
safety checks and can fence the runtime. `AuthorizeDispatchAsync` uses an independent configured EF context for those
checks: pending provider-start telemetry must not produce `A reset request cannot commit unrelated pending changes`
instead of recording the safety reset. `CSweetDbContext.RequiresContentFreeModelAudit` also omits model request/response
audit bodies and output previews for actual chat/recall/native-input work and work on memory-sensitive runtimes,
before any automatic case instruction is added. The handler binds the model log to its server-authenticated work
before the first diagnostic save. Operational responses still stream normally; read receipts, source IDs, typed
usage counts and statuses remain available. `MemoryWorkErasure.ReadModelDiagnosticsAsync` requires review for
historical copied audit bodies or unverified model ownership. Reviewed forgetting clears model preview/settings
copies atomically and fences late writes; already reviewed content-free audit events can finish outbox delivery.
An ordinary authorized chat provider call does not request reset because its diagnostic content is omitted.
Ordinary chat/project handoffs and routine-runtime
rotation remain separate unfinished work in the Memory System Implementation plan.

1. Turn dialog in Communications (the thinking/detail button on the message) — trace events, activity
   durations, tool calls, and retry.
2. `ChatTurns` — `Status`, `ErrorCode`, `ErrorMessage`, `PartialResponse`, `Attempt`.
3. `ChatTurnTraceEvents` — ordered trace; `activity.*` rows carry tool names and outputs, and
   `agent.error` carries the agent's own failure text.
4. `AgentWorkItems` — `Status`, `AttemptCount`/`MaximumAttempts`, `Error`
   (`agent-failure:v1;code=<platform.capability.denied|unavailable|validation_failed|agent.invalid_operation|runtime.transport|rate_limited>;diagnosticId=…`).
5. `AgentRunLogs` — LLM/plugin run records (`Status`, `FailureMessage`, `PromptPreview`, `ChatTurnId`).
6. `AgentRuntimeInstances.LogExcerpt` — runtime lifecycle excerpt when the agent never answered.
   Memory-reset validation diagnostics are on `AgentRuntimeEvents.Reason`: server-authored
   `validation`, `receipt`, `work`, and `error` fields identify the rejected check without copying
   recalled content. The runtime's `MemoryResetReasonCode` remains the broad reset classification.
7. Console output: the API process logs `Chat turn {TurnId} failed.` with the exception, and the
   AgentHost process logs platform LLM stream failures. The application has no file log sink, so the
   AppHost console holds the current run's output.

Endpoint equivalents: `GET /communications/hub/chats/{chatId}/turns[/{turnId}[/trace|/events]]`,
`POST .../retry`, `POST .../cancel` (`CommunicationChatTurnEndpoints`).

## Recovery

The October 10 Naomi/Gabriel pitch-refinement session `e2dd55a1-6c0d-4131-bded-37e747f9ea92`
exhausted three deliveries of Naomi's reply. The first two attempts reported `JsonReaderException`
and each consumed 8,192 output tokens; the final attempt reported `InvalidOperationException`
with diagnostic `b7f2adb2-db1b-4b3e-ab6a-f7708f4d02be`. The response bodies and original final
stack were not retained, so truncation and the particular failed field validation are not proven.
`ReviewProducerPitchAsync` requested a hidden 8,192-token cap despite the agent's 128,000-token
output default. `PlatformLlmCapabilityHandler.StreamAsync` now uses the installation's effective
`AgentTokenBudget` for all agent inference, overriding legacy per-call caps. Deploy the platform
correction before using manager recovery to resume the saved collaboration and pending speaker.
The exact cause of the rejected reply remains unknown. `AgentWorkFailure.PresentCollaborationFailure`
describes the rejected reply and provides the diagnostic ID. Overview shows manager review as the next
step until a current decision calls for the viewer’s input. Automatic recovery eligibility is determined
by `AgentCoordinationService.RecoverTransientFailuresAsync`.
`RequireProgressingHandoff` repeatedly threw during attention reviews of the failed session.

The October 10 Prism Break Producer handoff failed in the Creative Director's final acknowledgement after the Producer completed and the planning package was approved. A concurrent package-submitted event advanced the project operating state from revision 4 to 5. `McpAgentRuntimeClient.InvokeAsync` previously classified every MCP tool error as `Unavailable`, so `VideoGameCreativeDirectorAgent.SaveStateAsync` could not catch the typed `Conflict` and reread/merge. SDK 3.62.2 preserves typed capability errors from legacy enum names and current `platform.capability.*` metadata; Creative Director 1.18.4 pins this fix. Deploy the updated agent runtime, then resume the existing failed coordination session through `AgentCoordinationService.ResumeForManagerAsync` (Communications recovery), preserving its transcript and approved artifacts. Routine project reviews do not resume a terminal nonretryable coordination failure.

All supported provider types use the shared response contract described in
[Uniform provider responses](features/provider-response-compatibility.md).
The adapter makes one corrective request for reasoning-only or empty responses,
never replays usable answers or tool calls, and preserves reported usage. A
persistent failure reaches agents as `llm.tool_protocol` or `llm.response_invalid`
with a configuration/retry explanation; it is not a transient provider outage.

`PlatformLlmJobService.StartAsync` records queued calls against their authenticated
work attempt through `InferenceAttribution.CaptureAsync`. `CurrentActivityService.MapAsync`
distinguishes provider-capacity waits from an employee's inbox backlog. With employee
audit access it can name the employee occupying the same provider, without exposing
another board's task content.

`ProviderInferenceGate` admits durable coordination turns, personal commitments,
and stage execution ahead of conversational requests. Priority comes from stored
work, never request telemetry. Admission is FIFO within each class, non-preemptive,
bounded by the configured concurrency/queue limits, and admits one waiting
conversational request after three delivery admissions. A running generation still
occupies its slot until completion or cancellation.

`PlatformLlmCapabilityHandler.StreamAsync` uses `ModelStreamCoalescer.ReadAsync`
to combine ordinary text fragments before audit writes and forwarding. The first
update is immediate; accumulated text flushes on the next update after 500 ms,
32 fragments, 4096 characters, or a message/nontext/terminal boundary. Reasoning,
tools, usage and terminal updates keep their boundaries. Buffered text is retained
before a stream failure, and every forwarded chunk is persisted first.

`PlatformLlmCapabilityHandler.ReleasePersistedStreamAudits` detaches only the current
model run's successfully saved audit outbox receipts from its long-lived EF context.
The database still holds those receipts for normal audit delivery. Run/authority
entities remain tracked; failed saves retain pending receipts for the next save,
and an explicit outer transaction retains its tracked receipts until its owner commits.
Without this cleanup, every streamed fragment adds another tracked row and later
`CSweetDbContext.SaveChangesAsync` calls repeatedly scan the entire accumulated set.
An idle inference server can then coexist with a `Running` model log and fresh
`model.response.chunk` timestamps while the application slowly drains buffered output.
Current Activity treats those timestamps as progress, so its working indicator does
not establish that the provider is still generating.

The October 15 Adrian investigation reproduced this through the production handler:
2,048 reasoning fragments retained 2,053 audit rows and took 39.5 seconds. The first
fixed run retained at most two and took 4.1 seconds, without changing fragment
boundaries. `PlatformLlmStreamPersistenceTests` covers bounded tracking, complete
output/usage, encrypted audit receipts and recovery after an injected save failure.
`PlatformLlmStreamLiveTests` is opt-in with `CSWEET_STREAM_TEST_PROVIDER`,
`CSWEET_STREAM_TEST_MODEL` and `CSWEET_STREAM_TEST_DATABASE`; it requires loopback
services, creates/deletes only its own randomly named PostgreSQL database and uses
the real provider adapter and stream handler with synthetic work. The application
database and active employee work are not used. A rebuilt AgentHost must be loaded
at a safe restart to apply the fix to installed work; restarting during an inference
call can lose its process-local response buffer and expire the old work lease.

Verification on October 15: 105 focused inference/queue/authority/audit/activity
regressions passed, followed by the opt-in live test using `qwen3.8-27b` and a
disposable PostgreSQL 18.3 database. The live call completed in 33.1 seconds with
952 reported output tokens, 80 ordered encrypted chunk receipts and a peak of two
tracked audit rows. Both long-stream cases also passed with exact persisted
reasoning/sequence assertions, including the injected save failure. This verifies
the patched handler and real provider/database path, not an installed-agent rollout.
Adrian's resumed attempt was left running on the existing application host.

- Retry a failed turn from the turn dialog; the durable work item allows 3 attempts.
- For `memory.runtime_reset`, the runtime retained memory that is no longer valid, lacks verifiable
  evidence, or reached its receipt limit. `AgentMemoryRuntimeReset.RequestAsync` fences sessions and
  attempts; `AgentWorkInbox.SettleMemoryResetAsync` records a nonretryable result for delivered work.
  Review possible side effects before submitting a new request. Pending work waits for a fresh
  runtime after `AgentRuntimeManager` confirms shutdown. When the incompatibility is detected at
  claim time (`AgentWorkInbox.ClaimAsync` → `MemoryRecallDispatchEvidence.RequireRetainedConsumerAsync`),
  the work is never delivered: the runtime event reason records `validation=claim.*` and the item
  stays Pending for the replacement runtime instead of failing. Unknown fleet attempts keep recovery
  blocked; a cancelled assignment alone is not proof that its workload stopped.
  While a runtime with retained memory has live delivered work, the claim check validates the running
  consumers and holds additional pickups using durable `AgentWorkAttempts`. An incompatible candidate
  cannot itself terminate the current reply. After the running work finishes, candidate validation
  resumes. A retained delivered work lease/deadline that expires requests reset before ordinary expiry
  can automatically requeue it (`validation=claim.consumer-lease-expired`); delivered work settles
  nonretryably and the never-delivered candidate remains pending. Invalid retained sources/authority and receipt capacity still
  reset immediately; dispatch checks are not bypassed. Terminal `memory.runtime_reset` work errors
  retain that code on the chat turn instead of becoming generic `turn_failed`. Already streamed
  document links are preserved; the fallback does not claim that any particular artifact was saved.
  A reset can also follow a successfully completed chat when the next queued background consumer
  cannot use its retained context (`validation=claim.queued-recall.consumer-kind`). Compare the
  reset request time with the delivered attempts' `FinishedAt`/work `CompletedAt` before describing
  it as a failed memory fetch or interrupted reply. A normal authorized read does not itself request
  shutdown; recording a read can trigger the explicit receipt-capacity safeguard. Runtime replacement
  clears transient process context; it does not delete the employee's durable memories. The current
  runtime-wide boundary still causes routine restart churn. M02/M03 in
  [Memory System Implementation](features/memory-system-implementation.md) now require authorized
  task handoffs and verified task context isolation so supported agents can retain lasting knowledge
  and continue ordinary work without restarting the process.
- For `memory.recall_stale`, retry as a new turn to prepare current recall. `AgentWorkInbox.ClaimCoreAsync`
  atomically dead-letters the stale work with a protected, content-free failure result and releases no
  payload or lease. `ReadStateAsync` and `WaitForResultAsync` retain the code; `ChatTurnWorker` preserves
  it on the visible failure. Later queued work can proceed. Database availability failures remain
  pending, and an invalid runtime or full receipt budget requires runtime recovery rather than
  being mislabeled as stale work. See [memory hardening](features/agent-memory-hardening.md).
- Cancel a running turn. Pending unmaterialized suggested actions are cancelled with it.
- Agent-side failures (`platform.capability.denied`, `unavailable`, `validation_failed`) usually mean
  the installation grant is missing or stale, or the agent called a capability it was not approved
  for; compare `AgentWorkItems.Error` with the installation's approved grant set.

## Accepted pitch does not advance to Producer staffing

If a pitch revision is `Accepted` but the Creative Director remains in `HighLevelReview`,
inspect its `AgentPlatformEventOutbox` `ArtifactRevisionDecidedV1` record and the corresponding
`AgentWorkItems.SourceId`. A saved approval alone does not establish event delivery.

The October 14 Block Cascade incident in Really Cool Games had a pending approval event
behind an owner-report event whose 143-character idempotency key overflowed the inbox's
128-character correlation column. `AgentWorkRouter.EnqueueEventWithRecipientsAsync` copied
that key directly, and `AgentPlatformEventDispatcher.DispatchPendingAsync` reused the failed
EF context across its batch. Failed tracked inserts prevented later events and retry receipts
from saving; all 28 pending events still showed zero attempts.

`AgentWorkRouter` now retains correlations up to 128 characters and uses the immutable source
event ID for longer correlations. `DeliveryKey` preserves existing recipient keys up to the
200-character inbox limit and hashes the complete event-plus-recipient key above it. Source
event IDs, target/subscription checks and payload conflict checks remain authoritative.
`AgentPlatformEventDispatcher` discovers a bounded set of IDs, processes each in a fresh
scope, and records failures in another fresh scope. Successful delivery acknowledgement,
bounded retry/dead-letter bookkeeping, and cancellation survive an unrelated insert failure.
Lost publication acknowledgements reuse persisted inbox work on retry.

Regression coverage: `AgentPlatformEventDispatcherTests.Recovery` checks both length boundaries,
distinct shared-prefix keys and recipients, old-key compatibility, replay and shutdown
cancellation. Its PostgreSQL case uses a uniquely named disposable database and real trigger
failures before inbox insertion and after inbox persistence. Set
`CSWEET_EVENT_DELIVERY_TEST_DATABASE` to a disposable loopback PostgreSQL server to run it.
Rebuild/restart AgentHost to resume the existing pending events; preserve approvals, original
event identities, inbox history and hiring authority.

Live recovery verified October 14 at 20:54 Pacific: the hash-matched `EventDeliveryVerified`
AgentHost output replaced the stopped host's Debug output through a controlled Aspire restart.
All 64 affected tests passed, including the real PostgreSQL case (no skipped tests). The
original owner-report event and pitch-approval event published on their first recorded
attempt. Naomi consumed the existing approval, completed vision/staffing tasks and submitted
resource-change request `cc606ffb-6ff2-40e6-a07e-7010e5ba38d0` for one Video Game Producer.
That proposal remains Pending for the owner's decision. The outbox contained zero Pending
and zero Failed events after recovery. No direct live database mutations or hiring decisions
were used. Test and deployed assembly hashes plus rollback files are retained under the
local `artifacts/event-delivery` verification directory.

## Overlapping onboarding review interrupts Naomi's first reply (October 20)

Nemotron Games conversation `a83d43ed-309c-4c49-885f-4f56951c5b18`, turn
`4a1a072b-9791-4f1f-83be-9ce614c16097`, failed at 19:24 Pacific with
`memory.runtime_reset`. Read-only diagnostics showed an attention-review lease
overlapping the chat lease on runtime `59a9315a-019c-471d-9392-bd34b3d70f95`.
The reset event recorded `validation=receipt.work-binding`. Recall selected no
memories, but ordinary chat delivery still correctly recorded its input receipt.
`PlatformMemoryReadEvidence.AuthorizeDispatchCoreAsync` resolved the exact chat
attempt, then called `BeginAsync`, whose runtime-wide single-lease requirement
rejected the two live callbacks and incorrectly requested a retained-evidence reset.
Both delivered items were settled without replay. No artifact, artifact revision
or approval existed in the organization. The `milestone-review` decision was
answered, but Naomi's operating state remained `InvolvementConfirmation` with no
explicit involvement evidence or discovery inputs; her agent had not saved the answer.

`PlatformMemoryReadEvidence.BeginCoreAsync` now validates provider dispatch against
the already authenticated work and attempt at every recheck. Public `BeginAsync`
still rejects ambiguous unattributed memory reads. Identity, grant, source,
audience, receipt-budget and current-attempt checks remain in place. This is a
platform AgentHost correction; Creative Director 2.1.5 requires no package edit.
Rebuild/restart AgentHost before explicitly retrying the failed turn through
Communications. Preserve the original answered decision and failed attempt history;
do not edit operating state or replay delivered work through database updates.
The resumed answer may request initial game direction before drafting the pitch.

Local verification: the package-only `MemoryOverlapVerified` build succeeded;
all **155 affected tests passed**, with zero failures/skips, including three new
overlap cases. `AgentMemoryOverlappingDispatchTests` covers empty/populated queued
recall, an explicit read, unrelated live work, stale attempts, unattributed read
denial, and genuine source invalidation. Existing authority and actual HTTP retry
cases also ran. Results: `artifacts/memory-overlap/memory-overlap-regression.trx`.
The live application was inspected read-only; no restart, retry or state repair
was applied. This verifies the local correction, not live pitch recovery.

## Employee timeline

The employee details **Timeline** tab correlates chat traces with messages, work attempts, tool/model calls, and runtime events using the shared audit ledger. See [Employee audit timeline](features/employee-audit-timeline.md) for capture coverage, privileged diagnostic access, and historical limitations.
