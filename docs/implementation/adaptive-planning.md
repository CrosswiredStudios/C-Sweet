# Adaptive planning

## Reading the evidence

Any authorized agent can use `work.flow-metrics.read.v1` through
`context.Platform.Work.ReadFlowMetricsAsync` or the MCP tool `read_work_flow_metrics`.
`WorkManagementCapabilityHandler.ReadFlowMetricsAsync` requires both board read and
flow metrics read on the requested board. Personal boards are excluded. Supplying
team and workstream IDs lets the broker reject a mismatched scope.

```csharp
var report = await context.Platform.Work.ReadFlowMetricsAsync(
    new ReadWorkFlowMetricsRequest(boardId)
    {
        WorkstreamId = projectId, TeamId = teamId, IncludePlanning = true
    }, cancellationToken);
var observations = report.Planning;
```

Use Work Management Contracts 5.28.0 or later. The SDK method is unchanged.
Omitting the flag preserves the original wire shape. Older hosts can omit
`Planning`. Missing observations do not establish low risk or zero cost.

`WorkFlowMetricsBuilder.BuildAsync` defaults to a 28-day window and up to six
completed sprints. `WorkPlanningEvidenceReader.ReadAsync` adds the following facts.

* The open work snapshot covers executable items in the active sprint, or the
  board when there is no active sprint. Queued items are ready or assigned.
  A prerequisite without visible completion counts as open. The queue count
  cannot establish that a worker may start. Unestimated work is counted separately.
* Item time measures execution creation through completion, including waits.
  Revisited executions have a positive traversal. Other observations include
  scope changes, pending project decisions and decisions replacing earlier ones.
* Board managers can include a `WorkPlanningIncrement` as `boardIncrement` on
  a board coordination request. Reuse its key for the same increment. Set
  `provisional` for work prepared ahead of acceptance. The reader examines up to
  64 recent terminal requests from the current manager on this board and project.
  The provisional sample is a subset of the total. Older unmarked increments
  contribute only to the total.
* A final `WorkPlanningDeferral` reply records a decision to wait. The requesting
  agent verifies the sender, cycle, key and revision. The report counts deferred
  sessions separately from returned detail and excludes them from turnaround.
  Publication requires an executable work item linked to the session.
  Earlier unpublished returns have a later return with the same key. They may
  contain reusable work, so their measured tokens are only a sign of possible rework.
* Costs and tokens cover attributed provider calls on sampled coordination turns,
  including deferrals. They exclude queue entries, erased logs and unrelated calls.
  Check coverage counts before using totals. Missing values are null. This excludes
  separate management reviews and is not a total project bill.

`Planning.Revision` hashes these measurements independently of report generation
time and the staffing revision. No part of Headquarters selects a horizon, assigns
priority, initiates generation or authorizes delivery from the measurements.

## Planning in the game studio

`SpecialistAgent.ReviewAdaptivePlanAsync` in Producer 6.36.0 uses ordinary planning
wakes, including work, execution, decision and sprint changes. It compares draft
lead time and likely use against open dependencies, staffing, changes of direction
and rework. The agent can pause, reuse a draft or select several independently
eligible successors. Its receipt stores the decision, cited evidence, timing
observations and condition for revisiting the choice. An unchanged review reuses
that receipt. A draft's own metering and turnaround cannot trigger a paid review.
Before acting on a decision to draft ahead, the Producer rechecks project
direction and ticket state. A change during inference leaves the choice for the
next review. No new timer, cost setting or inference service is required.

`AdvanceProgressivePlanningAsync` marks speculative requests explicitly.
Technical Director 6.26.0 uses `ReviewTimingAsync` to check technical assumptions
before generating the task index and briefs. This bounded judgment runs for a new
provisional request. Ordinary detail uses the existing task planning call.
The technical owner can return a deferral with a reason and observable trigger.
The original request and validated assessment survive agent restarts.
`ReadTechnicalAdviceAsync` retains the advice for the next material change.
If acceptance races a deferral, the Producer restores the previous published
session and requests fresh detail on the new basis. A provisional draft still
passes the normal admission, estimation, readiness and execution checks.

## Verification and rollout

`AdaptivePlanningJourneyTests.cs` in `CSweet.GameRoleWorkflow.Tests` covers scoped
measurements, remaining work, duplicate deliveries, a decision during inference,
one or several provisional requests and a technical deferral. The tests deliver
the actual requests and replies through `AgentTestHost`, restart participants
and check the assigned worker's lease. The live tests use the production prompts
for the planning choices. Other model responses are scripted.

Run the following with the workflow suite's normal repository references configured.
For the live cases set `CSWEET_PLANNING_URL` to an OpenAI-compatible API base URL,
`CSWEET_PLANNING_MODEL` to its model ID and `CSWEET_PLANNING_OUTPUT_TOKENS` to
an output limit within the context window. Leave the URL unset for offline testing.

```powershell
dotnet test tests/CSweet.GameRoleWorkflow.Tests --filter "FullyQualifiedName~Adaptive_planning_while_engineering|FullyQualifiedName~Planning_evidence_counts"
```

### Verification of Producer 6.36.0 and Technical Director 6.26.0

The focused run passed all eight cases with the managed assemblies from the
verified Linux x64 bundles and Contracts 5.28.0. The board and inference history
were synthetic. Actual customer savings remain unmeasured.

| AgentHarness test | Cases | Observed result |
| --- | ---: | --- |
| `Planning_evidence_counts_scoped_returns_dependencies_and_measured_cost_only` | 1 | Both agents could read the same board facts. A foreign board, a queue record and private text stayed out. A five-second deferral contributed usage without changing the two-minute draft median. |
| `Adaptive_planning_while_engineering_holds_the_lease` | 4 | Scripted judgments paused, requested one or two drafts, accepted technical advice and dropped a stale selection when a decision arrived during inference. Restart and redelivery retained the original work and a single worker lease. |
| `Live_adaptive_planning_while_engineering_holds_the_lease` | 3 | Muse Glimmer 1.5 ran the production prompts for four Producer and four Technical Director decisions. After scope confirmation Gabriel chose one draft in the single-candidate case and both stable drafts in the mixed case. He left replay serialization alone. In a separate scripted request for serialization, Victor independently deferred before generating a task index. |

The live cases used scripted kickoff, decomposition, ticket review, estimates and
readiness. The test checked the actual lease and session identities through
the public callbacks. These tests used local builds in isolation. Company
installations and project data stayed unchanged.

### Release order

Make the contracts source pin available before agent CI, then release the
contract and Headquarters update. Use published agent bundles and Installed
Agents. Review the Technical Director's new board flow metrics read permission.
The Producer already declares the team read. Existing projects retain their
boards, decisions and drafts. No data migration is required.
