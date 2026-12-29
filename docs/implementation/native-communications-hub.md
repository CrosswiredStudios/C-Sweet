# Native communications hub

`/organizations/{organizationId}/communications` is C-Sweet's authoritative communication workspace. External providers such as Discord are optional mirrors configured beneath `/communications/providers/{provider}`.

The canonical deep link for a conversation is `/organizations/{organizationId}/communications/{chatId}`. Employee and briefing entry points resolve the appropriate conversation and navigate to that route; there is no separate employee-chat page.

## Agent direct messages

- A human-agent relationship has one private, deletion-protected direct conversation.
- A human message in that direct conversation creates a durable chat turn. The turn worker starts the runtime, recalls memory, publishes execution trace events, persists the response, and captures memory.
- The Communications UI streams trace/output events and supports cancellation, retry, reconnect, and page-reload recovery.
- Human direct messages and group-channel messages are persisted normally. Merely adding an agent to an in-app channel does not invoke it.
- Turn list, trace, stream, retry, and cancel operations are scoped beneath the Communications chat API and require active membership in that conversation.

## Project manager updates

`ProjectManagerUpdate` posts to `POST /api/core/organizations/{organizationId}/workstreams/{workstreamId}/status-requests`.
`ProjectStatusService.RequestAsync` opens or reuses the requesting human's private conversation with the current accountable manager.
The server tags the question with `ProjectStatusRequest` and the project ID. The normal turn owns delivery, cancellation,
retry and history. Repeat request IDs reuse the original turn. Under the direct chat lock, a new card request or retry
within a minute of the last status turn returns 429 with `Retry-After`. An unrelated active turn can also keep the manager busy.

`ProjectStatusService.ReadScopeAsync` limits the SDK to projects the sender can see and the recipient manages.
For ordinary direct messages the SDK checks whether the latest question asks only for a brief status on one project.
Ambiguous requests continue through ordinary chat. The card supplies an explicit project. Both paths use the same
read-only SDK handler and the manager's current project evidence. The reply aims for 12 words and must fit one sentence
of at most 160 characters. `ChatTurnWorker` and `ProjectStatusService.TagReplyAsync` verify the final reply, scope,
sender and current assignment before tagging the saved assistant message with `ProjectStatusReply`.

`ProjectStatusService.PopulateAsync` reads the viewer's own completed replies alongside published project reports.
The timestamp of a chat update opens the original message. Pending, failed and cancelled turns preserve the previous
answer. `CommunicationEvents.ProjectStatusUpdated` wakes the Projects page to read the current portfolio. Reloads and
reconnects use the same read. Private answers stay in the viewer's conversation and never create a shared report.

Managers need a release using SDK 5.71.0 or later with project read and streaming inference access. Upgrade via
Installed Agents. Older packages may answer in chat without supplying a tagged update.
Regression coverage includes `ProjectStatusTests`, `ProjectsWorkspaceTests` and the SDK's `ProjectStatusInquiryTests`.
The opt-in live case uses `CSWEET_REVIEW_MODEL_URL` and `CSWEET_REVIEW_MODEL`.

## Shared module agent panel

`ContextualAgentChat` is the reusable direct chat panel. `AddCSweetApiClients` registers
`AgentConversationService`. Its `Create` method returns a separate `AgentConversation` for
each panel. Creating a session or selecting a shortcut makes no request. Open, Attach or Send
resolves the private conversation and verifies the exact human and agent participants.
The hub still authorizes each operation and owns the durable messages and turns.

To add a module, supply the organization, the signed-in human's organization membership ID
from the authorized workspace response, and an agent from its eligible directory.
Use a Blazor `@key` that changes when the record or privacy scope changes so the old draft,
attachments, previews and in-flight work are discarded. Keep the module's choice of agents,
access rules and context composition in the module.

| Extension | Use |
| --- | --- |
| `Suggestions`, `Prefix`, `Choose` | Stage commands for review. Only Send submits them. |
| `ComposerTools`, `ComposeMessage` | Show controls and a context preview, then format the user's message with the selected context. |
| `HistoryLimit`, `MessageTemplate` | Show recent direct messages with module actions. The default displays only the current exchange. Direct history spans modules and records. |
| `AllowAttachments`, `StageAttachment` | Enable multiple files and stage revisions from the open conversation. Use `AttachmentCommand` for a single file with a fixed command. |
| `Sent`, `Completed`, `HistoryUpdated` | Clear local inputs after confirmation, reload output after a successful turn, or refresh related files after a history read. |

The session reuses the delivery key for the same unconfirmed text and ordered file IDs.
It checks the returned chat, sender, user message, turn and target agent. Streamed output is
a preview. After interruption or completion the panel reads the authorized turn again.
After leaving a panel, check the direct conversation before resending an uncertain request.

See `FinanceDesk` for scoped commands and `StudioChat` for campaign context, draft comparison
and media revisions. `AgentConversationTests.LostConfirmationQueuesOneDirectTurnAndRecoversTheAgentsReply`
exercises delivery through the real hub with a scripted SDK agent.

## Platform capabilities

Communication access is deny-by-default for agents. A plugin must declare a capability in its manifest and an administrator must grant it to the installed revision.

| Capability | Authority |
| --- | --- |
| `communication.chat.read.v1` | List chats visible to the agent employee, or list one chat's messages. |
| `communication.chat.create.v1` | Create direct or group chats. |
| `communication.chat.modify.v1` | Rename a group, change its description/privacy, and reconcile membership. |
| `communication.chat.delete.v1` | Archive a group while preserving its history. |
| `communication.message.send.v1` | Send a message to a chat in which the agent is an active member. |

Create and modify payloads accept explicit `participantOrganizationUserIds` plus `audienceRoleIds` and `audienceWorkstreamIds`. Audience IDs expand to active organization employees. Workstreams include active responsibility holders and the accountable manager.

Modify, archive, and send payloads include `chatId`. Send also includes `content`. Read accepts an empty payload to list the hub or `{ "chatId": "..." }` to list messages.

Agents may also attach a platform-resolved workflow action with `platform.user-action.suggest.v1`. Hiring actions (`hiring.marketplace.browse.v1`) render as the suggestion carousel described in [Hiring suggestion lifecycle](./features/hiring-suggestion-lifecycle.md).

## Project decision routing

`McpToolCatalog` exposes open-ended questions through the existing `ask_user` tool
(`platform.user-input.request.v1`): send `options: []` and `recommendedOptionId: ""`.
`ExecutiveDecisionService.CreateAsync` persists the ordinary pending decision with no
predefined choices, retaining conversation/turn authority, supersession, idempotency,
transactional realtime events, and pending-question discovery. Configuration, project
action, and task-merge decisions still require predefined choices.
`Communications` renders a multiline custom answer immediately. `AgentQuestionCard`
renders the same input inline in Overview, with a right-aligned **Send response** button.
Both forms reject blank answers and use a stable answer key across retries; a confirmed
answer starts one durable agent turn and removes the pending attention item.
Naomi's `VideoGameCreativeDirectorAgent.HandleManagerMessageAsync` uses this question
after an involvement-only answer to request initial game direction or permission to
originate concepts. Existing prose messages are not retroactively converted to decisions.

On company Overview, `CommandCenter` places `PendingAgentQuestions` inside
`EmployeePortraitScope`. Each pending question renders `AgentQuestionCard` in Overview
mode, using the requesting employee ID with `PersonAvatarContent` for the installed
agent portrait. `DecisionPrompt` renders safe Markdown and caps Overview previews at three lines.
`decisionPreview.js` observes content and width changes, showing **More** only when text overflows.
The link opens `/communications/{chatId}?decision={decisionId}`; `Communications.OnAfterRenderAsync`
focuses that exact decision without being pulled to the latest incoming message. The full question
and answer controls stay in the structured decision widget, including Markdown headings, lists and
emphasis. `DecisionMessageBody` suppresses message text that repeats its attached question, including
the former generated project-review wrapper, while preserving distinct context and mentions.
`WorkstreamDecisionChatReview.PresentAsync` now stores only the question as its searchable message
body and attaches the actionable decision to it, without adding a second prose request.
`DecisionPrompt` displays the agent's saved question verbatim. **Choose an answer** opens a
dropdown with the authored option labels. Selecting an option opens its details panel and
requests an explanation from `DecisionExplanationService.GetWordingAsync` for that option.
The panel shows the saved description and impact while loading or if generation fails.
Switching options updates the panel and reuses explanations already loaded on the card.

**Ask a follow-up** works in Overview, Approvals, incident cards and Communications, including
questions with fixed answers. `DecisionFollowUpService.AskAsync` starts an idempotent employee chat turn.
`DecisionInquiryEvidence.ReadAsync` binds the decision and selected option to the employee and current
conversation audience. The shared SDK reads eligible documents and asks a responsible colleague for
missing facts through `AgentCoordinationService`. The specialist’s reply and the final clarification
remain in Communications. **Open conversation** carries the decision and selected option into the
regular chat composer. **Return to regular messages** ends that context. The card reloads on open,
new messages, completion or failure of a question, and reconnect. The legacy `/explain` route queues
the same durable turn and returns its location.

The common employee handler ships in `CSweet.Agent.SDK` 5.45.0. Publish that package and
`CSweet.Agent.Testing` before building consumers. Deploy Headquarters and update employee bundles
through Installed Agents. The authoring template declares the coordination subscription and capabilities.
Custom protocol implementations receive the same evidence context and can implement the same handoff.
Only an explicit answer goes to the response endpoint. Free-form direction
is available once when permitted. Confirmed submissions dismiss the card using its stable answer
key and refresh pending questions. A failed submission keeps the card available for retry.

`OverviewAttentionItems.IsInvalidationEvent` is shared by `CommandCenter` and
`OverviewAttentionState`. `CommunicationEvents.DecisionUpdated` must reload the grouped
`OverviewIssueDirectory` as well as the pending-question list, including standalone Chief
questions with no project or board. Reloading only `PendingAgentQuestions._questions` leaves
Overview's grouped cards stale until navigation. Existing refresh coalescing handles questions
arriving during an earlier read; reconnect rediscovers current state. The rendered dashboard
regressions cover new open-ended and option questions, wrong-business events, resolution and
in-flight refreshes without remounting the page; the shared badge uses the same trigger.
`OverviewIssueReader.ReadAsync` also needs to accept the actual stored question shapes:
standalone questions have a null `workstreamDecisionId`, older option lists may be arrays,
and older wrappers can omit the link entirely. These are ordinary questions, not broken
project decisions. Calling `JsonElement.TryGetGuid` on null (or `TryGetProperty` on an array)
throws and breaks the whole grouped endpoint, even though the pending-question endpoint
still returns the saved widgets.

On a failed grouped read, `CommandCenter.LoadAsync` clears that projection so
`PendingAgentQuestions` can show independently loaded source requests. The warning belongs
in Needs your attention, and an incomplete read must not claim the queue is clear. A later
successful read restores grouped cards without remounting or duplicating the widgets.
`ExecutiveDecisionOverviewTests.cs` exercises actual decision creation, stored JSON, grouped
projection and answering; `CompanyDashboardRealtimeTests` covers endpoint failure after
empty and populated snapshots, current widgets, stale-card removal and recovery in place.
Verification: 82 focused decision, dashboard, badge, question, issue-card and blocked-work
tests passed. Recovery requires the updated API and UI plus an Overview refresh; saved
questions do not need recreation, a database repair or an agent package update.


`WorkstreamGovernanceCapabilityHandler.RequestDecisionAsync` records a decision and emits
`DecisionRequestedV1` for subscribed project agents. `WorkstreamDecisionChatReview.PresentAsync`
creates a human review card only when the requesting agent reports directly to an active
human owner and the requested action is not solely agent authorized under the approved
`WorkstreamAuthorityEnvelopeRecord`. An agent manager receives the durable event and
resolves delegated decisions or explicitly escalates a material change under a human
required action key. `ExecutiveDecisionService` keeps superseded or decided cards
outdated so an old answer cannot overwrite the current project decision.

## Human authority

`ShareWorkInstruction` adds **Share instruction with a work item** on the human's own messages in a private direct agent chat. Highlight relevant text, choose a canonical work item, review the exact selection/destination, then publish as a human-authored instruction in that item's comments. The original chat remains private. `WorkInstructionPublicationService` rechecks source/target authority, binds exact-text consent and commits the immutable receipt, comment, audit and agent/human wakes together. Response-loss retries reuse the operation ID; saved-publication discovery reports current edit/withdrawal status and reauthorizes after reconnect. This explicit publication flow does not yet automate Naomi-to-Producer instruction delegation or eliminate runtime resets. See the [Memory System Implementation](./features/memory-system-implementation.md) M02 publication boundary for symbols, tests, migration and remaining work.

`WorkInstructionMemorySource.CaptureAsync` also commits the selected text as a sealed case-memory source and queues the existing durable enrichment worker. Human edits replace the source revision; withdrawal and hard deletion suppress all old instruction recall. `WorkInstructionMemoryLifecycle` protects monotonic revisions and withdrawal in the database, and `MemoryRecallDispatchEvidence` rechecks the current shared comment before delivery. `PrepareCaseInstructionsAsync` now projects bounded current published instructions into model calls for actual stored canonical consumers, including work-item coordination, and freezes/rechecks sources and every recipient's authority at dispatch/retry/output. Changing an unread prepared prompt does not request a runtime reset. Diagnostics omit that automatic memory text. A memory erasure removes supported instruction memory/job copies without deleting the canonical comment; publication replay cannot recreate erased memory. Delivered native work still requires full input-audience review before erasure can apply. These paths require the new migration and platform build. Prior-publication backfill, ordinary-chat automatic delegation, transient context disposal and live acceptance remain tracked in the implementation plan.

- Active organization members can create direct messages and participate in chats to which they belong.
- Managers and owners can create and maintain group chats.
- The creator is a coordinator and can maintain that group later.
- Archive is used instead of hard deletion so communication history and auditability are retained.
- Hiring an agent employee creates one private, deletion-protected direct conversation between that logical agent instance and the hiring human. Separate installations of the same agent therefore keep separate histories and memory contexts.
- Agent onboarding creates the protected conversation and a durable targeted lifecycle event; the agent decides whether to send an introduction through the communication capability.

## Unread state and live controls

Messages have monotonic sequences and each participant stores the last sequence they read. Self-authored messages never contribute to unread totals. The hub exposes `GET /hub/unread-summary` and `POST /hub/chats/{chatId}/read`; the read request includes the last sequence actually displayed so a racing message remains unread.

Authenticated browser sessions connect to `/hubs/app-events`. Communication changes, employee-directory changes, and persisted `UserNotification` changes enter the transactional `ApplicationRealtimeOutbox`, then publish through a versioned `AppRealtimeEventEnvelope` only to server-resolved recipients. Active humans may bind the connection to one active agent perspective in their organization. The server validates that perspective and sends only communication events for the selected agent to its dedicated perspective group; agent notifications and unrelated application events remain scoped to their normal recipients. The WebAssembly client removes the prior perspective binding when the selection changes, restores the selected binding after reconnect, deduplicates stable event IDs, and reconciles authoritative state through REST.

The Direct Messages roster combines existing direct conversations with every active employee in the organization. Contacts without a conversation are directory entries rather than persisted empty chats; opening one from the signed-in user's perspective creates or reuses the durable direct conversation. Read-only agent perspectives show only the agent's existing conversations and never create a chat on the agent's behalf. `com.csweet.app.employee-directory.changed.v1` causes open Communications workspaces to reconcile the roster after hires, activation changes, deactivation, renames, and role or employee-type changes.

Agent dots and the direct-chat availability banner use `CommunicationHubService.ResolvePresence`.
`CSweetDbContext.CaptureAgentPresenceEvents` captures runtime status/reason, installation
readiness, and schedule changes into the transactional application outbox as
`AppRealtimeEvents.AgentPresenceChanged`. Heartbeats, runtime logs and timestamp-only
updates do not emit presence events. Notifications contain no runtime diagnostics and
are scoped to active organization members. `Communications.OnRealtimeEvent` reconciles
the hub from REST, updating both directory people and selected-chat participants;
connection/reconnection also reconciles current state. Events are wake hints, so late
or duplicate events cannot restore an old runtime state. A running runtime is available
(green); a queued chat turn alone does not establish runtime readiness.
`AgentPresenceRealtimeTests` and `BusinessWorkspaceRenderingTests.Presence` cover
state transitions, recipient isolation, refresh and reconnect recovery.

### Notification sounds

`CommunicationUnreadState.UnreadMessagesArrived` fires when a `com.csweet.communication.message.created.v1` event raises the signed-in user's unread total, so self-authored messages and agent-perspective traffic stay silent. `AppRealtimeCoordinator` answers it with `NotificationSoundPlayer.PlayAsync(NotificationSoundEvents.CommunicationMessageReceived)`, which plays through `wwwroot/js/notificationSounds.js` and throttles bursts per event type.

Sounds are mapped per event key in `NotificationSoundOptions`, bound from `CSweet:NotificationSounds` (`src/CSweet.App/wwwroot/appsettings.json`): `Enabled`, `Volume` (0-1), `MinimumIntervalMilliseconds`, and `Sounds` (event key to URL; an empty URL silences that event). Code defaults map `communications.message-received` to `_content/CSweet.UI/sounds/notification.mp3`. `approvals.requested` is reserved for pending-approval sounds: map it in `Sounds` and call the player with `NotificationSoundEvents.ApprovalRequested` when approvals start raising it. Browsers block playback until the user has interacted with the page.

## Conversation events

Every replication-relevant mutation to a conversation, participant, or message is written to the transactional `CommunicationEventOutbox` in the same database save. The API dispatcher publishes events in global `sequence` order and retries transport failures. Each JSON payload uses a `CommunicationEventEnvelope` containing a stable `eventId` for idempotency, the organization, sequence, event type, canonical resource subject, occurrence time, and typed event data.

Plugins can declare and receive these subscriptions:

- `com.csweet.communication.chat.created.v1`
- `com.csweet.communication.chat.updated.v1`
- `com.csweet.communication.chat.archived.v1`
- `com.csweet.communication.chat.deleted.v1`
- `com.csweet.communication.participant.added.v1`
- `com.csweet.communication.participant.updated.v1`
- `com.csweet.communication.participant.removed.v1`
- `com.csweet.communication.message.created.v1`
- `com.csweet.communication.message.updated.v1`
- `com.csweet.communication.message.deleted.v1`
- `com.csweet.communication.read.updated.v1`

Suggested-action state changes (`com.csweet.communication.user-action.created.v1`, `...superseded.v1`, `...cancelled.v1`) are published through the application realtime outbox to conversation participants rather than the plugin event subscriptions above.

Dispatch is installation-targeted rather than broadcast. An organization-scoped plugin must belong to the event's organization. A system plugin must have a server-owned `PluginOrganizationGrant` for that organization. In both cases, its active installation grant must contain the exact subscription. This prevents one Discord installation from observing another organization's conversation data.
