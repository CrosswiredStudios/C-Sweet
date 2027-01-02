# Phase 4 handoff for OmniBook

January 2, 2027, UTC. The latest recorded OmniBook run is **Glimmer Games / Glimmer Blocks**.
The [January 2 UTC recheck](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#verified-recovery-on-omnibook-january-2-utc)
confirmed the original assembly and downstream delivery. Check current assignments before further work.
The desktop runs **Glimmer Studios / Neon Breakout**, a separate company and project.

## Continuation prompt

```text
Continue C-Sweet Phase 4 on OmniBook in the existing csweet checkout. Keep the running
Glimmer Games / Glimmer Blocks business, project, tests, assignments and evidence intact.
Read AGENTS.md and docs/implementation/features/work-management/orchestration-phase-4-handoff.md
first. Follow the four linked plans, tracker and run reviews. If this file is absent locally,
read it from origin/main without switching branches or modifying the running checkout.

January 2 after 20:16 UTC. Gabriel updated while idle to Producer 6.50.9. The
scheduled wake produced one replacement request. Marcus approved Rohan testing
Adrian’s unchanged implementation under decision 52c303a3 revision 2. The
earlier operator restriction was superseded. Installed Agents confirmed
QA 5.20.10. One board return created quality stage f59d3ecc and work
c432a5be. Rohan leased it and spent the one approved measurement. He observed
the wall shift but missed floor rotation. The script exceeded 35 seconds.
QA blocked and saved a correction. Marcus requested capacity under 11ffeb37
revision 2. Do not treat that request as another authorized run.
Three preceding QA starts failed to allocate VM memory on OmniBook.
The unrelated attention task later reached a placement refusal and a
separate 4 GiB allocation failure at 18:41. After the owner separately
authorized one further bounded run, Installed Agents confirmed QA 5.20.11.
The original card Retry at 18:52 produced one QA lease at 18:54.
Preflight revised the draft. The one authorized launch at 18:57 consumed
the allowance. No archive was confirmed. The stage blocked at 18:58.
Decision ea17ccf3 revision 2 directed Gabriel to investigate. Reconcile
request f4fdf07e before any further testing. Do not retry the card again.
Gabriel recorded the missing result and then rejected his own investigation
reminder cd898a51. Producer 6.50.10 can reconcile it on a scheduled review.
Check installed versions and current authority before any idle update. Look
for one report to the decision owner and one wait on the original reminder.
The suspected validator fault is unproven. No browser allowance remains.
At 19:49 five background reviews waited for Office capacity. Gabriel’s
review cycled through startup and cleanup. Headquarters #219 requires
an operator rebuild and Visual Studio launch at a safe break. Leave
Debug alone. A new build cannot replace missing browser evidence.
The 20:16 UTC recheck found #44 unchanged at revision 38. Installed
Agents displayed Producer 6.50.9 and QA 5.20.11. No new update applied.

Start with read-only checks. Identify the active build, installed versions, original work IDs,
current leases and latest accepted results. Compare with main, including c095733f and 2a69f493.
Do not interrupt active tests or restart Debug. I launch Debug from Visual Studio.

#32–37 completed. Preserve the submitted #34 assembly, exact 7/7 review and delivered plan.
Do not replay them. In sprint 5, #39 and #41 completed. The user-approved idle update to
Producer 6.50.5 enabled automatic #42 recovery. Victor approved the combined candidate and
Rohan passed 6d020660. The owner then approved idle updates to QA 5.20.6 and Producer
6.50.7 and one browser retry for #44. The original QA stage was retried once.
The fifth measurement later ran on the returned candidate. Read the January 2
review and current decision. Do not repeat Retry or a prior resubmission.
The normal unchanged-candidate action was already used once at 18:05:54.
Require independent proof of both kicks in one normal 35-second journey
on d1da8268. Keep #45 and #47 gated on actual
prerequisites. Preserve the #44 personal card and management review, and the three older
#42 reminders. Do not retry a personal card to run project QA. Keep the desktop Neon Breakout
#8 incident and its seven Office stops separate. Never clear them from OmniBook.

Complete Phase 4 of the seven-phase outcome-driven orchestration plan. Fix the earliest failed check, recover
existing work through normal platform paths, add AgentTestHost coverage, and verify restart,
redelivery, negative controls and agent substitution. Use Glimmer first and synthetic inputs
only for external tests on the approved endpoint. Defer Qwen compatibility work and notify
me when a model switch is needed. Preserve the retry budget and independent approvals. Never edit
business state, forge receipts, patch installed agents or bypass Windows permissions.
Record live evidence separately from simulations and interventions. Keep the tracker and
run reviews current. Test, commit, push and merge verified in-scope changes. Report what
remains blocked and the next safe action. Keep Phase 5 on hold until Phase 4 qualifies.
```

## Read in order

1. [Outcome-driven orchestration](orchestration-extensibility-plan.md), [acceptance scenarios](orchestration-extensibility-tests.md), [refactoring plan](orchestration-refactoring-plan.md) and [adoption](orchestration-adoption.md).
2. [Implementation tracker](orchestration-tracker.md) and [agent testing guide](../../agent-testing-framework.md).
3. [OmniBook run review](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md), [accepted corrective inputs](accepted-corrective-inputs.md) and [live run analysis](../../live-run-analysis-playbook.md).
4. [Desktop run review](../../run-reviews/glimmer-studios-neon-breakout-49eacb28-2026-12-31.md) before any separate desktop work.

## What is on GitHub

| Component | Verified source | Deployment boundary |
|---|---|---|
| Rejected browser evidence | [QA 5.20.13](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/43) | [Released](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/actions/runs/53350446389). Classifies a new failed archive or report. No retroactive diagnosis. |
| Investigation | [Producer 6.50.10](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/48) | [Released](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/actions/runs/53347650666). The incident occurred on 6.50.9. Reconciliation cannot launch the browser or resolve #44. |
| Interrupted capture | [QA 5.20.12](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/42) | [Released](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/actions/runs/53344738576) after the hold. Rohan ran 5.20.11. The diagnostics cannot restore the lost result or grant another run. |
| Office startup | [Headquarters #219](https://github.com/CrosswiredStudios/C-Sweet/pull/219) | Applies on a future Visual Studio launch. An admission wait and a Hyper-V allocation failure are distinct. |
| Returned QA retry | [QA 5.20.11](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/41) | [Time and draft checks](orchestration-tracker.md#january-2--returned-review-deadline). Verify installed version and approval before any further measurement. |
| Historical journal | [QA 5.20.10](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/40) | [Cross-revision check](orchestration-tracker.md#january-2--returned-review-across-revisions). Preserve the original evidence on assignment 1. |
| Review conditions | [SDK 5.85.1](https://github.com/CrosswiredStudios/CSweet.Agent.Sdk/pull/49), [Producer 6.50.9](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/47), [QA 5.20.9](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/39) | [Current review](orchestration-tracker.md#january-2--reconsidering-a-review-condition). A management decision permits measurement only. |
| Headquarters | [PR 203](https://github.com/CrosswiredStudios/C-Sweet/pull/203), merge `c095733f` | [Linux image published](https://github.com/CrosswiredStudios/C-Sweet/actions/runs/53252163367). Check the build actually running on each machine. |
| OmniBook fixes | [`2a69f493`](https://github.com/CrosswiredStudios/C-Sweet/commit/2a69f493bb01d663a5eac6187eb958e33b599ffe) on Headquarters main | Adds stream silence detection, restart handling and resolution of replaced documents. Verify the running version independently. |
| Producer | [PR 42](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/42), merge `be3d07a` | [6.50.4 released](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/actions/runs/53242923289). Confirm installation through Installed Agents. |
| Consultation and revision recovery | [Producer 6.50.5](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/43) and [6.50.6](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/44) | #42 complete. Preserve the separate blocked reminders. |
| QA | [5.20.6](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/36) and [5.20.7](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/37) | 5.20.6 executed attempt 2. The 5.20.7 release isolates private plans and reviews ambiguous findings. |
| Browser recovery | [Producer 6.50.7](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/45), [6.50.8](https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame/pull/46) and [Headquarters #213](https://github.com/CrosswiredStudios/C-Sweet/pull/213) | 6.50.7 saved the hold. 6.50.8 adds decision-dependent wakes. No wake grants capacity. |
| Headquarters recovery | [Lease and input checks](https://github.com/CrosswiredStudios/C-Sweet/pull/205), [consultation](https://github.com/CrosswiredStudios/C-Sweet/pull/206), [reviewed omissions](https://github.com/CrosswiredStudios/C-Sweet/pull/207), [reconnect](https://github.com/CrosswiredStudios/C-Sweet/pull/208), [provider results](https://github.com/CrosswiredStudios/C-Sweet/pull/209) | All merged. Debug was left running on its existing build. |
| Office | [PR 28](https://github.com/CrosswiredStudios/CSweet.Office/pull/28), merge `4c3470e` | 0.20.9 source verified. An upgrade requires a supported bundle and a drained Office with zero active assignments. |

Use `git status -sb`, `git log -1 --oneline` and `git fetch origin main` before comparing the checkout
with `origin/main`. If tests are active, read newer documents using `git show origin/main:<path>`.
Do not assume that a source commit, package release or image publication changed the installed runtime.
The separate Qwen experiment is archived on [five GitHub branches](orchestration-phase-2-review.md#qwen-compatibility-archive).
Keep those pins out of the Glimmer baseline.

## What to verify on OmniBook

* Confirm the business ID `d712e838-ca35-4414-ab5a-b61fcb0f0c4f`. Locate #34 by ID
  `68b25f64-793e-480c-b140-0fe9db80b882`. Use the current platform read, even if the UI still shows an old wait.
* #32 recovered after a diagnostic capture and a lease-renewal interruption. Its second attempt delivered
  the art specification with a 5/5 review. The new stream fix was absent during that recovery.
  #33 was also complete. Preserve both verdicts and verify the silence fix on an isolated run.
* #34 used accepted corrections #29 and #30 in place of #23 and #25, plus eight unchanged inputs.
  Gabriel passed the exact revision 7/7. The document remained Submitted without an accepted
  revision. #35–37 completed and delivered the plan. Preserve these distinct records.
* Read [the #44 hold](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#wall-kick-verification-hold-january-2-utc).
  Then read [the retry and conditional hold](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#one-authorized-retry-and-a-conditional-hold-january-2-utc).
  The [later idle updates](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#idle-updates-and-runner-decision-january-2-utc)
  preserved the original integration. [QA 5.20.8](https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame/pull/38)
  can reconcile a future claimed launch. It cannot reconstruct an older missing receipt.
  The original stage measured four runs. The returned stage consumed the fifth
  and the separately approved retry claimed the sixth without a confirmed result.
  Read the [reconsideration](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#reconsidering-the-extra-operator-on-january-2-utc)
  and [local startup failures](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#historical-browser-budget-and-office-memory-on-january-2-utc).
  Check decision `52c303a3-74e3-4a0e-9239-c59a238c044a` and the current stage.
  Read [the blocked measurement](../../run-reviews/glimmer-games-glimmer-blocks-d712e838-2027-01-01.md#independent-measurement-on-january-2-utc).
  A normal board retry must be separately authorized. Never repeat the candidate
  return. QA 5.20.11 checks the shorter duration against the local 45-second
  watchdog. Require both shifts in one normal session on the unchanged commit.
* For an interrupted handoff, compare the clean control and the fault case after reconnect and another
  reconciliation pass. Verify one accepted effect per authorized operation and no commitment from a
  superseded lease. Use synthetic fixtures for fault injection. Do not interrupt the live project to test.
* Update the [Phase 4 matrix](orchestration-extensibility-tests.md#phase-4-tests) evidence for G4, S4,
  R4, C4, A4, O4, P4 and X4. Preserve unverified cases, including external receipt lookup on a deployed
  gateway, live upgrade recovery and remaining agent substitutions. Evaluate each against the plan.
  An inconclusive provider result remains a hold with an owner. No automatic resubmission is authorized.

## Remaining qualification

Start with the [January 2 review](orchestration-phase-4-review.md) and the
[tracker](orchestration-tracker.md) for each build and case. Record the observed effect, worker
lease, independent verdict, elapsed time, recovery attempts and any intervention. Retain negative and
failed results. Keep the original Prism Break and unfamiliar-business cases. The Glimmer-first MVP
does not waive the eventual Qwen 4 and Muse Glimmer 1.5 comparison on identical frozen inputs and
builds. Only one model can be loaded at a time. Do not switch during an active company test.

Once recovery qualifies, Phase 5 proves SDK cooperation, Phase 6 compares execution architectures
and Phase 7 qualifies the release. Preserve all ten recommendations, all 56 scenario groups, the
P9 comparison, supplemental checks, T11–T15 portfolio, mixed-model handoffs, independent acceptance,
package-only verification, upgrade rehearsals and rollback proof. Do not mark the overall goal complete
from a successful lease, a green build or one finished project.

## Separate desktop follow-up

The Windows account could read application events but lacked permission for the privileged Office journals
and Hyper-V inventory. The user asked to continue without elevation. Leave the seven runtime holds in place.
A heartbeat proves connectivity only. The desktop review records the two repeated teardown failures,
the independent incident-delivery exception and the evidence required to resume #8. None of these
observations establishes the current state of OmniBook.
