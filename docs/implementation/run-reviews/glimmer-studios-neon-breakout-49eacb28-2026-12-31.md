# Glimmer Studios · Neon Breakout · December 31, 2026

Targeted observation of ticket VGB3C614F3CF-8, from the company created at 18:44:14 UTC. The [event ledger](glimmer-studios-neon-breakout-49eacb28-2026-12-31.events.json) identifies the organization, project and work item. The investigation covered the ticket, stage history, QA journal, work discussion, management direction and follow-up through 20:08 UTC. It did not audit the entire business.

## What happened

The first playable foundation called for a directly served Chromium Canvas 2D site with no installation step. The installed Producer was 6.50.0, Director 0.23.0, Engineer 4.18.0, Technical Director 6.30.0 and QA 5.20.0. QA used Muse Glimmer 1.5. Other inference settings were not independently verified.

Engineering published `bb6a8ee9bc0b6164d88f6a16797378724bf7e3c9`. The reviewer suggested checking a separate output if a build produced one, with direct launch as a fallback. One root smoke check succeeded. QA saved browser probes, then reported generic tool failures and insufficient independent evidence. The precise underlying exception was unavailable. The [isolated reproduction](../features/work-management/orchestration-phase-2-review.md#root-site-verification) demonstrated a fingerprint change caused by saving a probe inside the served directory.

The Producer routed the investigation under decision `24dfeced-36ba-4ca6-8a3c-e63da76a7598`. A personal follow-up blocked, returned to Ready and blocked again. The Producer's checkout tracker expects a different stage and evidence type. Technical review remained in backoff and `review-verification` remained blocked at 20:08 UTC.

## Interventions and recovery

Investigation was read-only. There was no operator retry, reassignment, installation, data change or replacement project. Tests ran on synthetic work. Retain the original submission and independent evidence. A future recovery observation must distinguish a requeued reminder from a leased verification run and an accepted result. Record installed versions again at that point.

## January 1 follow-up

At 20:13 UTC the original verification stage was still blocked, #10 depended
on #8, and no new verification lease had been accepted. QA 5.20.0,
Technical Director 6.30.0 and Producer 6.50.0 remained installed.

A later infrastructure incident also prevents pickup. The system volume
ran out of space. Three runtime starts reported Hyper-V configuration
storage failures. At 20:32 UTC seven runtimes were stopping, with four
cancelled and three failed assignments still lacking confirmed stop times.
Office heartbeats continued. The Node log showed cancelled reconciliation
requests. No evidence established that the virtual machines had stopped.

Operator actions were limited to relocating verified test archives off
the system volume and attempting a Node service restart. Windows denied
the restart. Node remained connected and reported zero active work.
No service was stopped, no agent was installed and no business records
were changed by the operator. The disk incident happened after the
original QA failure.

Observe stop acknowledgments and restored pickup first. Then use Installed
Agents and, if the original stage remains blocked, one authorized board
retry. Verify one new lease on the original candidate, independent evidence
and one accepted outcome. Keep the old attempt, decision, and follow-up
visible until the platform reconciles them. Repeating the personal reminder
alone does not establish recovery.

At 21:35 UTC on January 1 a read-only check still showed seven stopping
runtimes. The node heartbeat was current but its last assignment was at
19:30 UTC. The original review-verification stage remained blocked.
The synthetic browser trials and published fixes confer no credit for
this company's recovery.

At 21:50 UTC Office still reported seven stopping runtimes and no new
assignment. Sprint 1 retained one blocked task and one ready task.
Published QA 5.20.3, Technical Director 6.30.2 and Producer 6.50.2 passed
bundle verification. Installation still requires the signed-in administrator.
Preserve the terminal session while resolving Office reconciliation.

At 22:17 UTC all eight Headquarters PR checks had passed and the merge
was on main. The live instance still had seven unconfirmed stops, a
current heartbeat and no newer assignment. The original verification
stage had no new lease. No operator retry was submitted.

## Phase 4 observation on January 1 at 20:15 Pacific

The read-only Headquarters check showed seven runtimes still stopping. The Office heartbeat was three
seconds old. The most recent node assignment was at 11:30 Pacific. Ticket 8 still held its original
`review-verification` stage. Earlier inspection found three failed assignments without an instance ID
and four cancelled assignments with an instance ID, all without a confirmed stop. No runtime was cleared.

[Office PR 28](https://github.com/CrosswiredStudios/CSweet.Office/pull/28) addresses a reproduced risk that
slow cleanup can starve later journal entries. The local service account's journal was unavailable for
inspection. The cause on this machine remains unconfirmed. Synthetic Glimmer recovery established one
lease on a retained publication after restoration. It did not release an Office slot on this instance.

Verify the installed provider's stop evidence through the Office administrator before retiring any runtime.
After a supported upgrade, check the original assignment, remaining budget, provider acknowledgment and
single QA pickup through another reconciliation cycle. Record any installation or operator intervention
separately. No business, ticket, grant, release installation or running service was changed during this check.

## January 1 at 21:36–21:39 Pacific · Desktop investigation

The original `review-verification` stage `bd33a242-3ee1-461a-8b10-1d92fc501285` remained blocked.
The Office heartbeat was current. Each of the seven Hyper-V attempts still lacked a `StoppedAt` receipt.
All were fencing epoch 2. The assignment prefixes below identify the observed rows for an authorized
lookup. Resolve full identities, node, provider and epoch from current records before taking any action.

| Assignment prefixes | Headquarters observation | RuntimeHost observation |
|---|---|---|
| `62bba813`, `1cd4168c` | Failed, no recorded provider instance | Repeated `DestroyWithAttemptAsync` helper failures |
| `7887f942` | Failed, no recorded provider instance | No corresponding attempt observed in the recent sample |
| `fbb9e524`, `68767348`, `c2d4fa5d`, `be518de9` | Cancelled with recorded provider instances | No corresponding attempt observed in the recent sample |

The 1,200 most recent Office Node and RuntimeHost application events included 93 unconfirmed teardowns
for each of the first two attempts, 93 failed reconciliation replies and 93 client cancellations.
The helper returned `helper-failure` and a server reply encountered a broken pipe. The sample is consistent
with the shared timeout starving later entries. It does not establish the internal cause of the helper
failure or the physical state of any VM. Office 0.20.9 separates the time allowances. Its source change
alone cannot prove shutdown. The installed services were running the December 24 development build.

**Separate delivery failure.** The application log showed `ProjectHealthWorker` repeatedly failing in
`ProjectHealthService.DeliverAsync` at the required incident lookup. A read-only join found 40 of 41 pending
deliveries had no matching incident. The remaining open escalation belonged to this project. Its link to
#8 was not confirmed. Across all delivery states, 1,216 rows lacked an incident. The origin of those rows
is unverified. Check incident retention and deletion paths. Test orphaned deliveries ahead of eligible
ones, including a full page, then prove that a current authorized recipient receives exactly one notice
after restart. An alert cannot confirm a provider stop or grant a worker lease.

**Intervention boundary.** Windows denied access to the protected Node and Hyper-V journals, VM inventory
and VMMS administrator log. The user requested no elevation and switched testing to OmniBook. Only existing
logs and read-only platform queries were used for the live investigation. No service, data, approval,
assignment or VM was changed. Preserve all receipts. An authorized desktop operator still needs to inspect
the exact provider failure, confirm each stop through the supported provider path and check for one QA
lease on the retained submission. Keep this separate from [OmniBook Glimmer Blocks](glimmer-games-glimmer-blocks-d712e838-2027-01-01.md).
