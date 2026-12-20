# Live run analysis playbook

How to analyze a company run while it is in progress: where the data is, how to read it, how to
get from a symptom to the line of code, and how to record the result. Written after the Qwen Games
breakout analysis on 2026-11-09. Keep it current; each pass should make the next one shorter.

## Access

| What | Where |
|---|---|
| Web app | `https://localhost:7125` (https profile) or `http://localhost:5097` (http profile) |
| API | `https://localhost:7033` (https) or `http://localhost:5149` (http). `GET /health` returns `Healthy` |
| Database | PostgreSQL in Docker on a random host port. Not reachable from a sandboxed shell |

Notes for AI assistants:

- Read run data through the API from a signed-in browser page:
  `fetch('https://localhost:7033' + path, { credentials: 'include' })`. Use GET requests only.
- The Claude desktop app's built-in browser pane blocks the app's calls to the API port
  (`net::ERR_BLOCKED_BY_CLIENT`), so sign-in shows "C-Sweet can't reach its server". This is the
  pane, not C-Sweet. Use the owner's signed-in Chrome instead.
- Tool output cuts long strings at about 1,000 characters. Return long text in chunks.
- No .NET SDK is available in assistant sandboxes. Code written there is uncompiled. Say so in the
  hand-off and write `Validation: not yet run` in the release notes.
- Connect every agent repository the run uses before starting. The Video Game Director's source
  was not connected on 2026-11-09, which left its template and resume rules unverified.

## Read endpoints

`{org}` is the organization id from `GET /api/core/organizations`.

| Question | Endpoint |
|---|---|
| Who is on the team | `/api/core/organizations/{org}/users`, `/api/organizations/{org}/roles` |
| What is each agent doing now | `/api/core/organizations/{org}/dashboard/activity` |
| CEO-visible chats | `/api/organizations/{org}/communications/hub`, then `/hub/chats/{chat}/messages` |
| Agent-to-agent chats | Same two calls with `?perspectiveOrganizationUserId={managerId}` |
| Collaboration state | `/api/organizations/{org}/communications/hub/chats/{chat}/coordination-sessions` (`status`, `canRetry`, turns) |
| Boards and sprints | `/api/organizations/{org}/work/boards`, `/work/boards/{board}`, `/work/boards/{board}/sprints` |
| Project decisions, gates, document types and health | `/api/core/organizations/{org}/workstreams/{workstreamId}/inspection` using the board's workstream ID. Inspect `governance` entries of type Decision and their metadata. |
| Personal boards | `/api/organizations/{org}/work/personal-todos/` |
| Everything an agent did | `/api/core/organizations/{org}/employees/{id}/timeline?from=…&cursor=…` (50 per page; follow `nextCursor`) |
| One event in full | `/api/core/organizations/{org}/employees/{id}/timeline/{eventId}` |
| Tokens per agent | `/api/organizations/{org}/analytics/inference` |
| Tokens and effort per work item | `/api/organizations/{org}/analytics/efficiency` |
| One document | `/api/organizations/{org}/documents/{artifactId}` (ids are on chat messages under `artifacts`) |

Known defect: the document list `GET /api/organizations/{org}/documents` returned 500 on 2026-11-09.

## Procedure

1. **Snapshot.** Team, activity, boards, token totals, and the time. State how old the company is.
2. **Read the conversations.** The CEO's chats first, then each manager's perspective. Note every
   decision asked of the CEO, every raw identifier or JSON shown to them, and every repeated message.
3. **Find where progress stopped.** The activity feed's `currentAction` and the coordination
   sessions' `status` name the blocker. `Blocked` sessions do not recover on their own; only
   `Failed` sessions with a transient cause do (`AgentCoordinationService.RecoverTransientFailuresAsync`).
4. **Page each agent's timeline and count by `eventType`.** Ignore `agent.capability.started`,
   `agent.work.claimed/leased/pending/attempt.*` and `chat.trace.recorded` when reading; keep them
   when counting. Look for `outcome: Failed`, `agent.runtime.failed`, and
   `chat.turn.completedwithwarnings`.
5. **Open the failed event.** `payloadContent` holds the exact arguments the agent sent.
6. **Open the model call that produced it.** The `model.call.started` event with outcome `Running`
   holds the full request, including any template. The `model.response` event holds
   `modelResponse.text` and the model's reasoning in `modelResponse.contents`.
7. **Compare three values:** what the template contained, what the model returned, what was
   submitted. The step where the value changes is the cause.
8. **Map to source.** Search the platform for the error text, then read the agent's prompt and its
   local validator.

## When a manager answered but planning still waits

1. Join the board's workstream to `WorkstreamInspectionEndpoints.InspectAsync`. Compare the current decision's status, option, authority and revision with the exact draft session and artifact digest in its type data. Distinguish the original escalation from a later admission of a revised draft.
2. Check the original personal task's `wait.dependency`, `workContext.decisionId`, `updatedAt` and `wait.nextReviewAt`. A reason naming the old decision can remain visible after the new one is decided. Record any missing dependency before retrying anything.
3. Follow the recipient's timeline from decision creation through the next actual planning claim. Separate a generic decision event claim, personal task availability, task execution, board publication, sprint activation and worker lease. A scheduled review timestamp alone proves none of these.
4. For an overhead sample, page to both ends of a fixed interval. Count distinct `AgentRunLog` IDs in Running `model.call.started` events. Join the authorized detail's `source.AgentWorkItemId` to the claimed work's `entityId`, including any claim just before the interval. Keep unmatched rows separate. Use analytics for reported tokens and label prompt characters separately. Avoid retaining raw requests or responses.

The [December 11 Prism Breaker review](run-reviews/qwen-games-prism-breaker-029f94b2-2026-12-11.md) shows why this matters even when project health reports zero blocked board items.

## QA repository contention and browser controls

For an interrupted QA inspection, check the current stage, attempt and `RetryAt`.
When GitHost reports `workspace.repository_busy` for `git.workspace.inspect.v2`, the task orchestrator records
`stage.repository-busy.retry-scheduled` and retries the same QA stage within its configured attempt limit.
The original failed inspection stays in the attempt history. A retry does not produce a QA verdict.
The first Neon Breaker failure predates that GitHost error code. For that older result,
`RecoverUpdatedExecutorsAsync` recognizes the exact retained inspection diagnostic and requires
a newer installed QA executor before reopening the stage. Other generic conflicts remain blocked.

For an unexpected asset request, compare the request URL with the saved independent QA script.
A negative control can exercise the real browser request without adding an asset to the candidate.
After measuring the unchanged page, QA 5.10.8 can serve a valid PNG at a unique URL for the test.

```javascript
const url = await provideTestImage();
await page.evaluate(async src => {
  const image = new Image();
  image.src = src;
  document.body.append(image);
  await image.decode();
}, url);
```

Capture requests before adding the image. Feed the observed requests into the candidate's own checker and assert
that it identifies the exact URL as an image and rejects it. Keep the original clean-page check and all browser
error checks. The PNG exists only in the test response. This needs neither an external connection nor an art asset.

For an already failed check, `repair_missing_test_image` reserves one fresh measurement on the same build.
The tool checks the retained script and original assertions before it replaces the QA image URL.
It keeps the failed evidence. A missing product asset still needs the asset named by the ticket.
The platform can reopen the legacy #18 processing failure after a verified upgrade from an older QA
version to 5.10.8 or later. The upgrade schedules QA and grants no verdict.

## Root-cause questions

Answer these before proposing a fix:

- Was the correct value in the model's input?
- Did the model change it, and did its instructions tell it to?
- Was the model told the rule it broke?
- Does the agent's local validation match the platform's?
- Is a result cached or frozen before the platform accepts it?
- After the failure, which agent or person owns the next step, and can they actually take it?
- After the fix ships, what re-runs the blocked step?

## Numbers to record every pass

| Metric | Source |
|---|---|
| Minutes since last real progress | Chats and activity |
| Model calls, input and output tokens, per agent | `analytics/inference` |
| Capability calls per model call, per agent | Timeline counts |
| `attention.review-due` claims per agent | Timeline `agent.work.claimed` summaries |
| Runtime starts, cancels and failures per agent | Timeline `agent.runtime.*` |
| Cards on each personal board, system versus real | `personal-todos` |
| Decisions asked of the CEO before work starts | CEO chats |

## Recording results

- One project document per pass: `claude/<company>-<game>-journey-pass-<n>-<date>.md`.
- One document per root cause that needed code: `claude/<short-name>-root-cause-<date>.md`.
- Keep the findings tracker for the run current; it carries status between passes.
- Recurring contract or recovery behavior belongs in this repository under
  `docs/implementation/`, next to the feature it describes.
- Mark anything not verified as not verified, with the reason.

## Development context and checkpoint recovery

For an apparent return from review, match the item, stage, traversal and assignment revision to the actual review outcome. A new runtime attempt alone does not prove rework. Check the last confirmation, deadline and AgentHost `csweet/work/renew` status. `WorkExecutionConflictRetry.WriteAttemptAsync` serializes same-attempt writes on PostgreSQL. `McpAgentRuntimeClient.RenewWorkAsync` retries transient responses inside the last confirmed lease. A terminal `runtime.lease_renewal` identifies an interruption. Older generic deadline messages require log correlation.

Compare the final checkpoint of the interrupted callback to the first checkpoint of its successor. The source fingerprint, assignment and environment must match before reusing any successful receipt. `WorkspaceValidationInputs` includes the guest toolchain, allocation and dependencies. `WorkspaceResumeSummary.PassingChecks` excludes duplicate, failed and unbound receipts. Verify the final publication count and the independent review of the integrated commit. See [Neon Breakout ticket 19](run-reviews/muse-games-neon-breakout-747e0e89-2026-12-18.md).

For a stopped developer, join the stage execution attempt to its agent work item before attributing a provider error. Compare the largest single provider-reported input with the sum of inputs across calls. The inference audit records instruction, message, tool-schema and memory character counts separately. Open the provider in LLM Providers to compare its largest input in one call, automatic output-budget adjustments and terminal context failures over 30 days. An output ceiling is a reservation and the reported output count is actual generation. A successful provider ceiling adjustment records `context_requested_output_tokens` and `context_applied_output_tokens` in additional usage. An exhausted context failure reaches ticket feedback as `llm.context_length`.

For shell timeouts, check the operation digest and the retained checkpoint on the current stage. `AgentWorkInbox` binds the local script name to the digest when verified progress is available, so the first ticket comment can name the command. The Producer consumes the stage-stopped wake on repeated failure and sends the existing worker the checkpoint and failed operation. `FreshTeamSprintJourneyTests.Workspace_timeout_names_the_command_on_the_ticket_and_preserves_recovery_evidence` covers both automatic and manager-directed recovery through the broker, including redelivery after restart. The developer suites exercise the Chromium capture, approved-document paging and final checks that rewrite tracked evidence.
