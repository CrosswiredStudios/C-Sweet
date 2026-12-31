# Glimmer Studios · Neon Breakout · December 31, 2026

Targeted observation of ticket VGB3C614F3CF-8, from the company created at 18:44:14 UTC. The [event ledger](glimmer-studios-neon-breakout-49eacb28-2026-12-31.events.json) identifies the organization, project and work item. The investigation covered the ticket, stage history, QA journal, work discussion, management direction and follow-up through 20:08 UTC. It did not audit the entire business.

## What happened

The first playable foundation called for a directly served Chromium Canvas 2D site with no installation step. The installed Producer was 6.50.0, Director 0.23.0, Engineer 4.18.0, Technical Director 6.30.0 and QA 5.20.0. QA used Muse Glimmer 1.5. Other inference settings were not independently verified.

Engineering published `bb6a8ee9bc0b6164d88f6a16797378724bf7e3c9`. The reviewer suggested checking a separate output if a build produced one, with direct launch as a fallback. One root smoke check succeeded. QA saved browser probes, then reported generic tool failures and insufficient independent evidence. The precise underlying exception was unavailable. The [isolated reproduction](../features/work-management/orchestration-phase-2-review.md#root-site-verification) demonstrated a fingerprint change caused by saving a probe inside the served directory.

The Producer routed the investigation under decision `24dfeced-36ba-4ca6-8a3c-e63da76a7598`. A personal follow-up blocked, returned to Ready and blocked again. The Producer's checkout tracker expects a different stage and evidence type. Technical review remained in backoff and `review-verification` remained blocked at 20:08 UTC.

## Interventions and recovery

Investigation was read-only. There was no operator retry, reassignment, installation, data change or replacement project. Tests ran on synthetic work. Retain the original submission and independent evidence. A future recovery observation must distinguish a requeued reminder from a leased verification run and an accepted result. Record installed versions again at that point.
