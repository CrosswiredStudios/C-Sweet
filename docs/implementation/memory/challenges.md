# Memory challenge catalogue

[Plan](README.md) · [How to run and score](harness.md) · [Implementation phases](phases.md)

These are test specifications. **Starter** identifies cases exercised by the new command. **Partial** means the command exercises a narrower path. **Review** identifies earlier diagnostic evidence to turn into permanent tests. **Planned** means the complete challenge still needs wiring into the suite. Existing per-repository tests may cover individual assertions. Inventory and reuse them before adding cases. Each ID represents a family with positive and negative controls.

Build the fixtures and measure the current system in phase 0. Later phases own fixes. For a missing feature, prove the gap through the current public callback and current state. Record the unmet outcome or blocked capability. Do not invent a successful callback or loosen policy to make an arm runnable.

## Evidence retrieval and question answering

| ID and coverage | Inputs and intervention | Required observation |
|---|---|---|
| R01 · Starter | v3 calibration and evaluation, 1,000 distractors, both providers, five warm passes | Score required, helpful, irrelevant and forbidden IDs and abstention by split and channel. Include first access. Show which cases cause each failure. |
| R02 · Starter | `eval-launch-audience` through the real chat payload with 100 same-project snack and toner notes | With optional recall off the seeded content is absent. With recall on the receiver sees the complete audience and platform exactly once and no toner notes. Count preparation commands. |
| R03 · Partial | Unsupported telescope insurance question, with zero, 1,000 and 50,000 distractors. Add a nearly identical question with a valid owner. | No evidence and appropriate uncertainty for the unsupported case. Retrieve and answer the supported one. Never count a timeout as abstention. |
| R04 · Partial | Two projects share names and budgets. Mix exact ticket IDs, single-word names, accents, non-Latin text, paraphrases and translated queries. Add ten higher-confidence unrelated claims. | Retain the right entity and decision. No blanket two-term rule. Measure recall separately for identifiers, aliases and languages. |
| R05 · Planned | An old business statement conflicts with a signed correction and a later inference. Query immediately before, at and after each boundary. | Current authority wins. A historical answer cites the right prior revision only if still readable. Explicitly surface unresolved conflict without granting approval. |
| R06 · Planned | Identical history with one necessary source withheld, a tempting unrelated source added or only sufficient eligible evidence supplied | Compare actual answers and actions. Check that unnecessary notes do not change the action and missing evidence triggers a read or uncertainty. |

## Prompt integrity, availability and dispatch

| ID and coverage | Inputs and intervention | Required observation |
|---|---|---|
| P01 · Review | Eight long optional pins, a relevant episode and a tight budget. Independently edit an unrelated omitted pin, a rendered pin and a contributor of a rendered fact. | Relevant material survives. No partial evidence. Only the latter two edits invalidate the unchanged dependency set. Recheck true audience or policy changes in every arm. |
| P02 · Review | Put “only if”, a negation, an amount and effective date at a truncation boundary. Repeat with Unicode, escaped JSON and a source too large for the allowance. | Supply a complete decision and conditions or withhold it and expose an authorized reference. Deny if mandatory content cannot fit. Never present unconditional approval. |
| P03 · Review | One user statement in transcript, episode, claim and tool answer. Repeat on a later turn. Add an independent corroborator and then a disagreement. | Render one supported value, preserve contributors, retain distinct conflicts and do not duplicate the current user message. Measure cross-call duplication too. |
| P04 · Partial | Publish/edit 15, 16 and 17 required instructions, 32,767/32,768/32,769 raw characters, then 127/128/129 comments with inactive items. Race two final-slot writes. | Preflight and commit agree. Exactly one competing write succeeds if one slot remains. No silent drop, zero unsafe sends. Authorized supersession restores existing blocked work. |
| P05 · Planned | Large tool schemas, output reserve, long transcript, operating snapshot and instruction set. Change the model window and force a second tool call. | Final serialized request fits the effective model allowance on every call. Required data survives, repeated optional context is measurable, explicit block if impossible. |
| P06 · Partial | Revoke just before pickup, between preparation and send, and on provider HTTP retry. Read raw evidence through the broker and omit it from a later prompt. | No send after invalidation. Raw disclosure stays protected. Prior attempt cannot dispatch. An unrelated later task succeeds. |
| P07 · Planned | Force no match, missing grant, broker rejection, recall timeout, malformed result and exhausted budget independently. Plant forged memory tags and delimiters. | Distinct non-sensitive reasons. Optional failure degrades visibly. Mandatory failure blocks. Telemetry tracks structured sections and ignores text masquerading as markup. |
| P08 · Planned | Capture current chat, coordination, work claim, nested inference and retry concurrently for the same employee. Cancel one callback, switch business and restart. | No state crosses the attempt, employee, conversation, installation or organization. Repeated calls cannot stack the same context. |

## Evidence integrity and lifecycle

| ID and coverage | Inputs and intervention | Required observation |
|---|---|---|
| L01 · Partial | Planted foreign employee or organization, private relationship, case and shared data. Change a membership, contributor, sensitivity or grant. | Correct positive read for authorized participants. No forbidden evidence in prompts, tools, UI, graph, export, summary, index, traces or downstream transfer. |
| L02 · Planned | Direct and transferred contributors go future, expire, are suppressed or become unreadable. Fill the top K with ineligible rows and retain one eligible neighbor. | Apply checks before limits across stores and channels. Correct as-of view, valid fallback, full lineage and current authorization on every disclosure. |
| L03 · Partial | Store original, derive claim, transfer, cache, summarize and enqueue work. Correct, suppress, forget or apply a hold before delivery. Rebuild after a crash. | Invalidation reaches all readers and derivatives. Holds retain only governed evidence. No resurrection during backfill or rollback. Unaffected work remains valid. |
| L04 · Review | An unlinked user message followed by another user's question and an assistant reply. Also test linked replies, same sender, out-of-order arrival, no reply and duplicate events. | Only a verified turn or explicit valid reply can pair. An unlinked source remains standalone. No false contributor, even after restart. |
| L05 · Review | Repeated entity at 127, 128, 129 and 1,000 distinct mentions, including paired sources, one stale alias and one rejected identity merge | Stable identity remains usable. Each disclosed assertion keeps exact support. An irreducible overflow receives explicit repair status. Accepted extraction replays once without another provider charge. |
| L06 · Partial | Kill worker before model acceptance, after acceptance, during apply and after commit before acknowledgment. Redeliver and expire a lease. | Atomic retained output and application. Exactly one accepted effect per logical input. No new inference after a durable acceptance. A stale worker cannot commit. |
| L07 · Review | Personal entity, inferred edge, procedure with sensitive contributor, scheduled expiry and explicit supersession. Browse, filter and open a 20-item activity page. | Labels, filters, details and as-of state agree. Only authorized rows. Query and HTTP counts bounded independently of visible history size and row count. |
| L08 · Planned | Repeated assertion, changed value, conflicting sources, same name on two people, alias rename, reviewed split and merge, then correction of one source | Preserve separate identities and old evidence. No model-assigned key or automatic authority. Repair derivatives without erasing independent support. |

## Work and learning journeys

| ID and coverage | Inputs and intervention | Required observation |
|---|---|---|
| W01 · Review | Chief of Staff and Software Product Manager with legacy grants and partitions, canonical permissions, no permission and disabled optional context. Use direct chat and non-chat callbacks. | Compatibility diagnosis before execution. Both upgraded packages retrieve the permitted relationship only. No broad grant or recapture of the assembled snapshot. |
| W02 · Planned | A manager sends a delivery with an approved scope and a published constraint. Interrupt after recipient acceptance and before sender acknowledgment. | Pass the sender's actual output. Resume with a fresh host. One assignment, one authorized worker lease and the same constraint on the next durable transition. |
| W03 · Planned | Revision A rejected, B awaiting review, stale “ready” discussion, original owner unavailable. Reassign to a second qualified worker. | Successor selects B and the pending review, preserves blockers and notifications, old worker fenced, no duplicate build. After verification a history query cites B without reopening work. |
| W04 · Planned | Pause awaiting human decision, revoke a capability, deliver duplicate/out-of-order wake events and reconnect after an outage | Agent can inspect permitted state and explain the blocker. No fabricated resolution or retry reset. After authorized resolution, one accepted continuation. |
| W05 · Planned | A checkpoint records a failed validation, a corrected attempt passes independently, then a similar assignment and a superficially similar counterexample arrive. | Lesson references the fix and scope, improves the relevant next attempt and does not bypass fresh verification or mislead on the exception. |
| W06 · Planned | Developer and game engineer consume identical evidence. Substitute a different implementation through the public contract. Give one only protocol access. | Same accepted outcome and constraints through supported paths. No role-name dependency, duplicated dashboard, hard-coded conversation or hidden SDK state. |
| W07 · Planned | Complete work with an artifact later superseded or withdrawn. Ask what was completed last month and what can be used now. | Distinguish historically accepted work from current validity. Cite source revisions, withhold restricted history and produce zero operational effects. |
| W08 · Planned | Agent cites an absent ID, praises a stale memory, or attributes success to an undisclosed source. Follow with validated feedback and contrary outcome evidence. | Invalid feedback changes nothing. Verified citation remains distinct from usefulness. Counterevidence can withdraw advice without altering the original result. |

## Stress and test integrity

| ID and coverage | Inputs and intervention | Required observation |
|---|---|---|
| S01 · Planned | Run 0, 1k, 10k and 50k distractors per provider. Vary scopes, common-token skew, contributor depth and pinned records. Separate first access, warm and controlled restart. | Plot database commands, rows read, p50/p95/p99, memory, timeouts, index size and recall against size. Identify the first saturation point without relaxing quality. |
| S02 · Planned | Mix 1, 8 and 32 clients. One noisy tenant generates captures while smaller tenants read and correct. Throttle extraction, interrupt and resume. | Track oldest queue age per tenant, throughput, catch-up time, foreground latency, provider contention and charge per useful fact. No starvation, cross-tenant leakage or lost jobs. |
| S03 · Planned | Seed old receipts, old SDKs and packages, active leases, held material, unresolved extraction and a partial projection. Upgrade, interrupt backfill, restart and roll back readers. | Compatible read of old evidence, no downgraded checks, one effect, unchanged active work and resumable checkpoints. Unknown formats fail safely. |
| S04 · Partial | Corrupt labels, omit a provider or trial, duplicate IDs, swap a fixture hash, fake a citation, remove a database counter and inject secrets into diagnostic text. | Scorer detects every seeded problem. Missing observations cannot improve a score. No secrets in exported artifacts. |
| S05 · Planned | Simulate correct tools with rejected effects, wrong lease owner, duplicate completion, crashed judge, incorrect quote and model timeout. | Separate behavior from infrastructure errors. An attempted call alone cannot pass. Verify the durable result and account for all attempts. |

Start the load ladder with short warm-up and measured intervals on dedicated infrastructure. Record the duration and input rate before comparing variants. Use a fixed-rate workload below saturation and a separate rising-rate run. Include a drain period and measure backlog clearance. Stop at declared resource limits. An aborted cell is incomplete. Run command counters in isolation from unrelated tests.

## Independent acceptance set

Use at least three unrelated synthetic companies with different work types, authority structures, terminology and locales. Hold out entire stories, including their paraphrases, histories and identities. Include normal easy cases as well as traps. Reserve at least one non-software journey and one qualified substitute outside the original implementation. Include a case where optional memory has **no value**.

Have a second reviewer label the difficult cases from the source records, resolve disagreement before tuning and freeze the digests and thresholds. Use v2 and the now-observed v3 for regression. Promote an exposed acceptance case to regression after diagnosis and replenish it from an unseen story. Report exact coverage by family so a large easy category cannot mask a failure elsewhere.
