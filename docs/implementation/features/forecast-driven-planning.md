# Forecast-driven planning

C-Sweet plans from outcomes, priority, acceptance criteria, dependencies and authorized resources.
Missing dates never prevent planning, feasibility work, estimates or a staffing proposal. Sprints
are delivery increments; readiness and acceptance evidence govern transitions. Dates do not create
capacity or grant spending, quality waivers or release authority.

## Platform policy and forecasts

`ForecastDrivenPlanning.Instructions` supplies the policy to every brokered agent model invocation
through `PlatformLlmCapabilityHandler.StreamAsync`, and to platform workflow model runs through
`AgentFrameworkAgentRunner.BuildMessages`. Existing packages receive the platform policy after a
host restart. It explicitly supersedes the assumption that an absent deadline needs human approval.

`WorkSprintReportBuilder.BuildAsync` reads the current executable scope, excluding cancelled work.
`DeliveryForecast.WithCompletionRange` derives a completion range from actual elapsed seconds per
delivered point in the latest twenty completed increments on the same board. It requires at least
two valid samples and no unestimated work or unresolved blockers/approvals. Sparse evidence returns
an explanation with no invented dates. Remaining work changes refresh the range on the next read.
This whole-sprint rate remains the fallback when comparable ticket history is sparse.

`TicketForecast.RefineAsync` prefers completed tickets at exactly the remaining point values on
this board. It uses completed work in the active sprint and retained estimates in the latest
twenty sprint snapshots, excluding pending acceptance. Each size needs two distinct valid tickets.
The most recent twenty per size contribute elapsed time from first dispatch to completion,
including retries and reviews. The optimistic end follows the longest dependency chain at the
fastest observed times. The other end assumes sequential work at the slowest observed times.
Both subtract time since dispatch for open work. A cycle or an open ticket beyond the observed
range suppresses the ticket estimate. New waits and changes in capacity can invalidate either bound.
These are planning estimates without a statistical confidence guarantee or delivery commitment.

`WorkSprintForecastResponse` and WorkManagement.Contracts 5.1.0 `WorkSprintForecast` expose generation
time, range endpoints, history count, unestimated/blocked item counts and basis. Both the authorized
human report and `WorkManagementCapabilityHandler.ToWireReport` expose the same values.

The active board uses the authorized sprint report with `forecastOnly=true`. The same range and
sample details reach agents through `ReadSprintReportAsync`. Producer 6.48.2 includes the range
and basis when answering a management check-in. It creates sprints without synthetic dates or
digest-bearing goals. `WorkBoardWorkspacePresentation.SprintGoal` hides the two historical goal
templates. `WorkBoardWorkspace.SprintDates` suppresses their generated fourteen-day window while
retaining explicitly planned dates on ordinary sprints. Project `TargetDate` remains optional.
Runtime limits, leases, scheduled operations, legal obligations, decision aging and stalled-work
detection retain their operational semantics. No historical date or approval is rewritten.

## Naomi and Gabriel

Creative Director `PlanningIntake.CapturePlanningConstraints` retains exact manager statements and
source-message IDs. Initial intake asks for external dates and reasons, resource limits and reserved
decisions while explicitly offering forecast-driven delivery when dates are absent.
`PlanningContext` is appended to the pitch before approval, making it part of the exact document
Gabriel receives. `BuildExplicitMemoryProposals` scopes project constraints to the project or intake
conversation; only explicitly standing planning preferences enter relationship memory. Current
operating state remains authoritative when governed memory is unavailable.

`ReviewProducerPitchAsync` distinguishes planning readiness from production, spending and release
lock. Missing specialist feasibility evidence can be planned work. `DirectorReview.RequiresOwner`
and `OwnerQuestion` identify a real authority gap. Repeated unchanged, unready reviews also trigger
a bounded management decision instead of more automatic discussion.

`PitchEscalation.EscalatePitchAsync` creates an idempotent `video-game.management-direction.v1`
decision under the existing human-required `material-strategy-change` rule, retaining exact session,
project, Producer, document/revision/hash and pitch bindings. The platform persists the decision and
its event outbox together and presents its normal owner decision card. Naomi returns `Blocked`,
which parks that collaboration and preserves its draft; no polling loop or synthetic approval is used.

`HandleDecisionDecidedAsync` and bounded portfolio reconciliation call
`ReconcilePitchDecisionAsync`. They re-read current authorized decisions/session, leave pending or
owner-paused work parked, and resume only Naomi's matching blocked session. An event that arrives
before the pause commits is recovered by the next normal review. On resumption Naomi relays the
recorded outcome and rationale as a `PitchReply` with `OwnerDecisionId` before Gabriel reassesses
readiness. Duplicate discovery sees the active session; transcript receipts prevent repeating a
committed relay. A new unresolved issue after an answer receives a distinct stable decision key.
Gabriel reuses an identical immutable revision and submits it only on genuine planning readiness.
Naomi still must accept that exact submitted revision before staffing can proceed.

## Verification and rollout

### Ticket forecasts and Producer 6.48.2

The filtered Headquarters run passed 235 tests and skipped 6. The Producer suite passed
747 and skipped 6 live inference tests. Forecast arithmetic and presentation are deterministic.
The following Producer `Category=AgentHarness` scenarios used scripted platform responses.

| Scenario | Cases passed | Verified result |
| --- | ---: | --- |
| `Approved_correction_wakes_the_blocked_planning_card_and_reaches_its_specialist_once` | 4 | Replayed notifications retained one undated sprint without the revision digest. Only a current correction woke the card. |
| `Accepted_increment_recovers_planning_and_starts_successor_once_across_restart_and_duplicate_wakes` | 7 | Draft and direct creation kept dates open. Each scenario reached one successor start. |
| `CheckInUsesOnlyTheRequestedBoardsCurrentForecast` | 2 | Fresh hosts returned one current estimate or one explanation for missing history, scoped to the requested project. |

`WorkManagementCapabilityHandlerTests.SprintReportForecastsMatchingTicketsAcrossParallelAndDependentWork`
passed both active and historical ticket cases through the agent report capability.
`WorkBoardWorkspaceTests.ExistingGeneratedSprintShowsForecastInsteadOfDigestAndSyntheticFortnight`
verified the rendered board and preservation of a manually planned window.

Deploy Headquarters and use the published Producer release through Installed Agents.
No stored sprint changes are required. Local packaging and the published-output self-test
do not update a running installation.

### Earlier forecast rollout

Regression coverage: platform `DeliveryForecastTests`, `WorkSprintServiceTests`,
`WorkManagementCapabilityHandlerTests`, `PlatformLlmCapabilityHandlerTests`, `ProjectsWorkspaceTests`;
contracts `ForecastRangeIsAdditiveAndOldPayloadsRemainReadable`; Director `PitchEscalationTests`,
`PlanningIntakeTests`, `PitchRefinementTests`; Producer `PitchRefinementTests`.

Deploy the rebuilt hosts and Creative Director 2.1.5 / Producer 4.0.1 with the added reviewed
`communication.coordination.resume.v1` request for Naomi. WorkManagement.Contracts 5.1.0 is additive.
Do not equate source tests or package creation with live installation, owner approval or recovery
of an existing run. Historical accepted pitches stay immutable; new drafts incorporate the current
policy without deleting existing revision history.

Verified locally on October 18, 2026: platform package-consumer checks passed 148 tests (7 existing
skips); Creative Director passed 182; Producer passed 378; WorkManagement.Contracts passed 49.
Both agents passed identity self-tests. All three `.nupkg` versions and agent dependency metadata
were verified, including Contracts 5.1.0 pins. Platform and agent package-consumer builds disabled
sibling SDK/contracts references; the Director also disabled sibling memory references. Live
installation, the newly requested resume grant, and recovery of the running Muse Games session
remain rollout acceptance, not outcomes established by these tests.
