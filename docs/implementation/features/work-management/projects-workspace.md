# Projects workspace

`Projects.razor` consolidates the project portfolio and work directories at
`/organizations/{organizationId}/projects`. The `view` query selects `portfolio`,
`boards`, or `personal`. Board and personal directory views load through
`WorkBoards.razor` independently of project inspection permissions.

The portfolio header links to All boards (`?view=boards`). Project boards are reached
from the project Work section; personal boards live in employee details. Existing
directory URLs remain supported, including the project Work section's All boards fallback.
`ProjectPortfolioCard.razor` links both the project name and chevron to
`?tab=overview`. The card includes the manager, team roles, an expandable brief,
delivery readiness and the latest accessible build or approved document. The
icon opens `ProjectIconPicker` for the accountable manager or a human organization
manager or owner. See [project icon documents](../collaborative-documents.md#project-icon-documents).
Search and expanded filters retain their original behavior.

**Latest deliverable** opens the running HTTP(S) preview for the displayed
build in a new tab when one is ready and unexpired. For a packaged web build,
`ProjectBuildPlayer.razor` starts the exact build at `/play/{buildId}` in an
isolated full-tab frame. It checks the same archive digest as the build picker.
If the build requires local installation, the link opens Delivery. Delivery
offers a direct download for the latest web or binary package. A project with
only an approved document still opens that document.

`AppearanceState` stores the browser preference under `csweet.appearance`.
`Appearance.razor` exposes the selector at `/settings/appearance`. `MainLayout`
loads it after interactive render and applies `data-appearance`; shared
`.aurora-page` tokens in `app.css` style Overview, the Projects portfolio and all project detail tabs,
and the layout attribute styles navigation. Page-local theme selectors are removed.
Storage failures keep the choice for the session and show a persistence notice.

## Verified phase changes

`ProjectPortfolioCard` shows the saved `Workstream.LifecycleStage` when setup
and blocker badges do not take precedence. A sprint number, a development URL
and project completion are separate facts. A phase identifies the work the
team has reached. The corresponding gate can still be awaiting formal review.

`SpecialistAgent.ReconcileLifecycleAsync` in the Video Game Producer checks
the current portfolio on startup, recovery, periodic reviews and milestone
events. For approved or active projects using `video-game-production.v2`,
the accountable manager advances one allowed phase at a time.

- The original accepted vision in the approved project plan or its approved
  gate supports entering Pre-production.
- An approved planning package and a completed playtest with a passing
  observation on the exact successful build support entering Prototype.
  Failed or blocked validation prevents this transition. A URL alone is
  insufficient.
- An approved destination milestone also supports its phase. Each later
  phase through Release Candidate needs its own approved gate. A review in
  progress, a rejection or a request for changes stops automatic advancement.
  Launch remains a separate human decision.

`PlatformCapabilityClient.AdvanceWorkstreamLifecycleAsync` uses the separate
`platform.workstream.lifecycle.advance.v1` grant. `WorkstreamLifecycleService`
checks manager participation, delegated authority, current project and gate
revisions, the pinned profile, and evidence. It saves the new phase, command
receipt and `WorkstreamEventNames.ChangedV2` outbox entry together. It leaves
gate decisions, work items, sprint execution, project status and scope intact.

For rollout, publish Work Management Contracts 5.26.0, then SDK and Testing
5.68.0. Update Headquarters and AgentHost before updating Producer 6.34.0
through Installed Agents. Review the new capability and gate decision
subscription. Existing projects require no migration or sprint restart.
Check for one `lifecycle.advanced` event per verified step. If progress
stops, inspect the current gate, accepted revisions, validation and playtest
for the same build. Preserve pending human decisions.

`ProjectLifecycleJourneyTests` exercises the production manager and governance
handler with retained records. `ProjectLifecycleTests` in the Producer repository
covers missed acknowledgments and duplicate events on fresh hosts.

## Project gate selection and review

For game production, the Director offers a milestone catalog through
`VideoGameDirectorAgent.OfferMilestones`. The Producer uses the accepted brief to
select the relevant checkpoints in `SelectMilestones`. The Director reviews this
selection with the project proposal. The accepted vision stays linked and launch
requires the human owner. A private prototype can end at prototype validation.
`WorkstreamManagedActionExecutor.CreateAsync` records only the proposed milestones.
`WorkstreamLifecycleService.ValidateSelectedPath` checks every intermediate profile
edge and reserved stage when the approved plan omits a checkpoint.

`SpecialistAgent.ReviewGatesAsync` evaluates outstanding gates when completed work,
sprints, builds, accepted documents, evaluations or release evidence change.
Startup and periodic reviews recover missed events. The manager re-reads the project
and caches judgment by evidence and completed work. `WorkstreamGateReviewService`
checks the current accepted revisions, successful build, matching passing evaluation
and release readiness again before approval. `WorkstreamGovernanceCapabilityHandler`
records a progress explanation for incomplete work, a submission with exact proof,
or an explicitly delegated decision. `ProjectResourceSection` shows the explanation.
A request for changes needs revised evidence. A rejected gate stays closed.

Publish Work Management Contracts 5.27.0 first. Deploy Headquarters and AgentHost,
then update Producer 6.35.0 and Director 0.19.0 through Installed Agents. Review the
gate read, submit and decide grants and validation and release subscriptions.
Existing game projects with submission authority receive a proposed `gatePlan`
through `workstream.change.v1`. A human owner must approve delegation and retirement
of untouched, out-of-scope gates. Existing reviews and decisions remain in history.
A phase update alone never approves a gate.

Run `ProjectLifecycleJourneyTests` and `ProposalBillingRecoveryTests` in the game
workflow suite. For live judgment on synthetic projects, set `CSWEET_GATE_URL`,
`CSWEET_GATE_MODEL` and `CSWEET_GATE_OUTPUT_TOKENS` and run
`Live_manager_selects_and_reviews_demo_gates`. Optionally set
`CSWEET_GATE_KEY_VARIABLE` to the environment variable holding the API key.

## Project sections

`Projects.razor` uses the same section list and URLs for desktop tabs and the
compact section picker. Members can be managed from **Work & people** on
Overview or from the People section. Authorized managers can select the
project title to rename it in place.

`Projects.ReadPortfolioAsync` requests `includePortfolio=true&projectId={id}` on
Overview and People. `WorkstreamInspectionEndpoints.InspectPortfolioAsync` filters the caller's
accessible projects before loading reports, sprints and usage. Other project tabs
only need inspection. The 30-second usage refresh skips the audit history. An
unavailable portfolio read leaves inspection links and evidence usable.

`ProjectTeamGraph` shows one card per visible project member. `ProjectReportingHierarchy.GroupByManager`
uses the employee directory's `ReportsToOrganizationUserId` for direct reporting lines across teams.
Members whose supervisor is outside the project or hidden by a filter start their own branches.
Project manager and team lead labels describe responsibilities independently of chart position.
`EmployeePortraitScope` refreshes the directory on reconnect and on `EmployeeDirectoryChanged`,
which `CSweetDbContext.CaptureEmployeeDirectoryEvents` also emits for reporting changes.

`ProjectOverviewWork` reuses `ProjectTicketStrip` and `ProjectPortfolioDisplay`.
Completion measures completed tickets in each visible sprint. Between sprints,
the last completion, current activity and next planned scope are separate.
`ProjectOverview` keeps project-wide open and blocked work totals below the
sprint details. It groups outstanding decision, gate and document counts with
the reviews, links decisions and gates to their rows in
`ProjectResourceSection`, and shows the latest
lead update, brief, team roles and boards. The inspection's playable build can
come from a pipeline even when there is no legacy Build evidence row. Only
recorded release readiness determines the release badge.

`ProjectPresentation.IsRoutineRead` filters successful read events, including
versioned operations, from recent changes and the default Audit view. Failed
reads remain visible. Audit retains the original event summaries, identifiers,
hashes and correlations.

`ProjectResourceSection` adds name/type/status search, group counts and sorting by
attention, recency or name. Unavailable technical fields are omitted rather than
rendered as repeated placeholders. Dates are formatted for display; resource
deep links remain authoritative. `ProjectReleases` leads with recorded readiness,
the delivery manager, accepted epic counts and a next action.
`ProjectReleases.Presentation` derives conservative labels from current plan/check
state; no blockers does not imply readiness. Open findings and current blocked-check
reasons are deduplicated into Current blockers, with the manager accountable for
resolution. Active checks name their assigned owner and next action; blocked-check
recovery belongs to the manager. Past findings and completed, cancelled or superseded
checks are retained under closed History disclosures. Superseded is not described
as resolved. `ProjectReleaseEvidence` keeps exact commits, documents, repository
promotion receipts and review outcomes behind technical disclosures. Scope,
staffing and cancellation controls sit under Release scope and settings; exact
candidate review and activation/pause/resume retain their existing principals.
Recovery forms are expandable. `Projects.razor` also collapses the supporting
builds, previews and evidence directory by default. Existing realtime updates remain.

`Projects.razor.css` scopes Aurora styling to the embedded Work and Efficiency
components. The Work board keeps its original commands and grants. In
`WorkEfficiencyPanel`, a missing selected project/item shows an empty state rather
than company totals. Measurement context is expandable; project views omit company
overhead and label the existing export explicitly as a business report.

The project route retains its project ID and uses `tab` for Overview, Efficiency,
People, Work, Documents, Communications, Decisions, Delivery, and Audit.
`ProjectPresentation.Tab` preserves the older `teams`, `governance`, and `evidence`
tab names. `ProjectResourceSection` groups the existing inspection records while
keeping their links, revisions, hashes, providers, and identifiers available.

The Work section embeds the existing `WorkBoards` workspace. Its `board`, `item`,
and `sprint` query parameters select an authorized project board and optionally
open a ticket or sprint. Board operations continue to use their own grants;
project membership does not confer board access.

`WorkBoards.GetBoardReadAsync` retries board detail, sprint and orchestration-policy
reads after timeouts, transport failures, HTTP 408 and server errors, with at most
three retries after 1, 2 and 4 seconds. Authorization and not-found responses remain
terminal; mutations are not retried by this helper. `RunBoardReadAsync` serializes
board loads and refreshes and cancels pending reads/backoff when the board scope
changes or the component is disposed. Background retries retain the loaded board.
`RefreshDetailCoreAsync` clears stale load errors after a successful refresh.
`OnRealtimeEvent` matches the requested board ID even before detail has loaded,
and `RefreshFromRealtimeAsync` reloads missing detail on scoped board/sprint events
or connection recovery. After retries are exhausted, the error and manual Retry
remain available; the next event/reconnect can recover automatically.
`WatchForActiveSprintAsync` checks the authorized sprint list every 30 seconds while
the open Active sprint view is waiting for a sprint on an unarchived board. If a
start notification was missed, discovering an active or paused sprint triggers the
same board refresh. The page renders the sprint and tickets before refreshing the
board directory and open detail panels.
`WorkBoardPageTests` covers transient and exhausted timeouts, scoped event/reconnect
recovery, retained board content, terminal access errors and disposal during backoff.

`CurrentActivityNavigation.WorkItemHref` links project tasks directly to
`projects/{projectId}?tab=work&board={boardId}&item={itemId}` for both the activity
card and provider popover. `WorkBoards.OpenBoardAsync` uses the project Work section
for project boards. Standalone legacy `work/boards/{boardId}` and
`projects/boards/{boardId}` routes resolve the authorized board and replace the
current history entry with that project URL, retaining `item` and `sprint`.
Boards without a project retain the standalone workspace; personal activity links
retain the owner's employee personal-board tab.

When embedded in a project, `WorkBoardWorkspace` starts with its view tabs and
board controls instead of repeating the project title or a "Project board" label.
`WorkBoardWorkspace` combines sprint selection, completion, search, attention,
display options, and primary actions in one desktop toolbar; controls wrap on
smaller screens. Completion exposes sprint dates in its tooltip and accessible
label. Add tickets, Execution, Refresh board, and permitted board settings share
the overflow menu. Full goals remain in the sprint directory. Cards omit the
repetitive execution-stage summary; execution details remain in the ticket pane,
while blockers and document revision links stay on cards. Workflow names and
counts appear in the columns themselves without a second navigation strip.

`WorkBoards` keeps its temporary ticket drawer mounted so opening and closing
can animate. `WorkBoards.razor.css` sizes it to `min(1180px, 92vw)`, uses the full
viewport below 800px, and places requirements beside delivery controls on desktop.
The header and close footer stay visible while the body scrolls. The closed pane
is inert with its focus trap disabled; reduced-motion preferences disable sliding.

`WorkItemDetailsContent` implements the Editorial presentation inside that drawer.
Its Overview tab prioritizes the outcome and numbered acceptance criteria, with
requirements, constraints, and the architecture digest in native disclosures.
The delivery sidebar retains the authorized sprint control, approvals, current
stage, and exact revision links from `WorkEvidenceLinks`. Discussion reuses
`WorkItemComments`; Activity reads the existing collaboration endpoint on demand.
Visited tabs stay mounted to preserve comment drafts. The host retains estimate,
move, retry and more-actions commands, and refreshes the pane on board events and
reconnect. Revision requests are scoped to the selected ticket and sprint, and
late responses cannot replace a newer selection's references or activity.

`WorkBoards` also handles `/projects/boards/{boardId}`. The original `/work` and
`/work/boards/{boardId}` routes remain valid for existing links. The sidebar has a
single Projects entry, and switching organizations returns to a directory rather
than carrying a resource ID into another organization.

## Sprint planning

`WorkBoardWorkspace.VisibleColumns` omits an empty Backlog workflow column from
active and paused sprint views, including the stage navigation. A Backlog column
with sprint tickets remains visible; search and attention filters do not change
this decision. Planned and historical sprints and All work retain every column.

`WorkBoardWorkspace` exposes Add tickets for planned and active sprints.
`SprintScopeEditor` lists current sprint tickets and unfinished backlog tickets.
Users can add tickets or return them to the backlog; the ticket drawer also has
a Sprint selector. `WorkBoards.SetItemSprintAsync` uses the existing revision-
checked, idempotent assignment endpoint and refreshes authoritative board state.

Preflight & start remains the orchestration action: it validates the sprint and
then starts its execution. It requires the existing start grant, a planned sprint,
an unarchived board, and no active or paused sprint. Planning access and start
access remain separate. Starting execution can dispatch assigned agents.

## Portfolio health

`ProjectPortfolioReader.PopulateAsync` returns current sprints on standard boards
where the caller can read the board, sprints and work items. Forecasts require
report access and use `WorkSprintReportBuilder`. `ProjectTicketStrip` renders
one button per executable, non-cancelled, unarchived sprint ticket. Hover previews
a ticket. Tap, click or keyboard activation keeps it open until dismissal.

`ProjectPortfolioReader.PopulateAsync` reads each ticket's board column and
current stage assignment together. `WorkBoardCardOwner` resolves the same
stage and assignee for both views, including repeat visits to a review stage.
`ProjectTicketStrip` orders tickets by column position and rank, colors them
by column category and lists each open column separately. A review can be in
an InProgress column while the task is still Ready. It stays blue and shows
the assigned reviewer as queued until pickup. Tickets without a column fall
back to their task status. The completion count still uses Completed tasks.

When no current sprint is visible, `ProjectPortfolioReader.ReadTransitionsAsync`
selects the last completed sprint, the next planned sprint and one current
ticket across the same readable boards. Planning does not imply execution.
Planned counts exclude archived, cancelled and non-executable work. Board
activity includes acceptance tickets outside sprint scope. Running tickets
take priority, followed by waits and then the latest blocked, failed or
assigned ticket. Ready backlog alone does not indicate activity. `Projects`
matches running tickets to Overview activity by project, board and ticket,
so a queued agent can be distinguished from one executing a task.

`ProjectPortfolioReader.ReadBlockersAsync` independently selects the latest
visible open blocker, including work outside the current sprint. A running
ticket cannot displace it. `ProjectBlocker` links to that specific ticket.
`BetweenSprintWork` shows the board's open blockers, scheduled scope and
visible manager follow-up when no sprint is selected.

`WorkCorrectionProgressReader.ReadAsync` joins the rejected execution to its
explicit follow-up plan and replacement tasks on readable boards. It requires
delivery read access. `CorrectionProgress` separates the plan manager, intended
author and current assignment. `CommandCenter` shows linked corrections as team
follow-up alongside the existing user decision queue. `WorkItemComments` formats
automation comments of kind `delivery-remediation` with a short list and expandable
original text. Stored receipts, ordinary discussions and retry permissions remain intact.

`ProjectPortfolioReader.ReadSoftwareReviewsAsync` summarizes pending software
decisions for human organization owners. A compute block requires the linked
operation to be blocked for software approval in the current generation of
that project's environment. The review link opens `SoftwareReviewPanel` under
`?tab=delivery&review=software` without selecting or approving any request.

`Projects.razor` refreshes the portfolio every 30 seconds while displayed and
also responds to realtime events. Changes during a read trigger one follow-up
after that snapshot renders. A reconnect starts a fresh read immediately and
discards any late response from before the disconnect.
Human owners and managers see estimated USD
and input plus output tokens. Project totals use the captured project on provider
calls, excluding queue and benchmark rows. Sprint totals include the portion
attributed to its current tickets since the sprint started. Calls without a
ticket stay in the project total. Missing price or token data produces a partial
total or a dash. A recorded zero cost remains visible.

`WorkstreamInspectionEndpoints` supplies `ProjectPortfolioItem.AccountableManagerName`,
`BlockedItems`, and `ReleaseReady`. Blocked counts exclude completed and cancelled
work. Readiness uses the same recorded release evidence as project inspection;
status, lifecycle phase, and absence of failures do not imply readiness.

## Verification

`ProjectsWorkspaceTests` covers the portfolio, section aliases, record metadata,
and directory access independent of inspection. `WorkBoardWorkspaceTests` covers
sprint visibility, scope separation, permissions, and archive restrictions.
`WorkBoardPageTests`, `ProjectSetupRenderingTests`, and `BusinessNavigationTests`
cover the reused board, membership, and organization-navigation behavior.
