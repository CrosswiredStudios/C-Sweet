# Qwen Games and Brickwave

Organization `83057197-8a04-49ad-a612-0168f0afb1c9`, project `bbda1f8c-c530-48a3-a4d2-7dbee829b075`.

## Observation on December 18, 2026, around 09:34 Pacific

Current Activity showed two sprint estimate requests from Gabriel at about two minutes
old. Adrian was waiting for runtime capacity. Victor was already replying to Gabriel
on a different refinement and had several background items aged three to four minutes.
Gabriel was also generating a response. The board showed a feasibility Story and
two proposed increments. The project efficiency panel counted 47 model calls with
zero failures and marked the history incomplete. The dashboard snapshot cannot
establish the order of the next claims or how much of the wait was VM startup.

## Intervention and verification

Read-only observation. The running hosts and company work were left in place.
The [runtime handoff changes](../features/work-management/runtime-handoffs.md)
are local source changes. In the prior code, two-minute-old background events could
tie a new coordination turn and win by age. A routine review could also displace
an idle participant after 45 seconds during a longer exchange. The separate
platform outbox had a two-second polling interval.

After the normal Headquarters upgrade, existing eligible work is ranked on the
next scan or claim. No resubmission is needed. Check the original estimate IDs,
the responding agents' leases and the resulting planning action before attributing
any improvement to the changes. No live recovery or speedup was measured.

## Isolated verification

All 235 selected Release cases passed, including the migration and PostgreSQL
commit, rollback and concurrent claim checks. Two scripted AgentTestHost scenarios
cover the changed flows. No model judgment changed or ran live.

| Scenario | Cases | Observed outcome |
|---|---:|---|
| `Slow_coordination_reply_uses_the_original_runtime_ahead_of_an_aged_review` | 2 | A queued or leased peer turn kept the sender available. After restart and redelivery, the original runtime claimed and completed the reply once. The peer then claimed the older delivery hint. |
| `One_wake_drains_multiple_pages_and_delivers_the_followup_once_without_a_timer_tick` | 1 | A burst of 51 rows reached publication before the recovery tick. The subscribed follow-up produced one completed inbox item and one attempt. |

## Package approval and build checks on December 18, 2026

At 10:21 Pacific the owner authorized the pinned dependencies. The pipeline retried
`4726471f3` once. Its provenance records an offline cache fill and successful restore.
Node TypeScript 1.2.0 then failed at `npm run lint`. The project already built with
`tsc && vite build` and had its own scenario runner. The Phaser recipe applied the
certification fixture's command sequence to every project. Its later checks also
expected specific test tools. The recipe catalog did not declare project deliverables.

### Autonomous recovery

One diagnosis and one manager response released the QA reservation and returned
ticket 14 to its original author. Adrian added `lint` using the existing TypeScript
dependency. The team reviewed and integrated the repair. Builds for `4dc0180f3` and
`2ba1a21f3` then failed at `npm run smoke` on the same installed provider. No
successful build or independent QA result was observed through 10:52 Pacific.

### Intervention and verification

Company observation was read-only. Local source changes separate provider certification
from project builds and carry selected recipe requirements into reviewed acceptance
criteria. See [Project requirements](../project-pipelines.md#project-requirements-and-provider-certification).
Use published updates for Headquarters, Node TypeScript 1.3.0 and Technical Director
6.20.0, certify the provider and confirm the project selects that version before
retrying an eligible candidate. Preserve existing tickets, approvals and retry limits.
Check the new build's source and provider provenance before attributing recovery.

| Scenario | Cases | Isolated result |
|---|---:|---|
| `ProjectBuildLeavesVerificationToTeamAndCertificationKeepsFixtureChecks` | 6 | Scripted commands for Phaser, Babylon and Vite. Each project ran only restore and build. Both game fixtures retained their checks. Redelivery produced one report. |
| `UnusableProjectBuildIsNeverReportedAsPassing` | 2 | A failed command or missing site entry point produced a failed build with no passing validation. |
| `MissingCacheResumesOnlyVerifiedBuildOnce` | 5 | Approval, denied access, changed bytes and interrupted authorization remained distinct across restart. |
| `ComputePlanAdoptsOnceWithoutReplayingCompletedWork` | 12 | The decided build was visible before activation. The broker returned the recipe deliverable and preserved existing authorization checks. |
| `Selected_recipe_deliverable_reaches_one_published_ticket` | 4 | Scripted Technical Director to Producer handoffs published one criterion for a planned or active recipe. Empty and unrelated providers added none. |
| `Live_recipe_deliverable_reaches_one_published_ticket` | 1 | With a scripted brief and catalog, Qwen4-35B-A3B drafted the tasks, reviewed boundaries, routed checks, wrote briefs and judged admission. The Producer requested a split, then accepted a revision. The isolated board contained the recipe requirement once. |

In the first live trial the Producer questioned the manifest requirement because
its source was missing. The revised handoff names the selected recipe and target.
An intermediate trial exhausted its generation budget. The passing trial used a
24,576-token output ceiling. No live model chose the recipe or executed a build.
