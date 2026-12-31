# Phased delivery and recovery plan

[Overview](README.md) · [Harness](harness.md) · [Challenge IDs](challenges.md) · [Agent and release matrix](rollout.md)

Use this order for implementation. Every increment starts with the old build failing or exposing the gap and ends with an independent check against the persisted result. Keep supported operation IDs, human decisions, assignments and retry limits through migration. Changes to authority, durable effects and provider dispatch always require deterministic tests. Changes to judgment also need live production-prompt evidence.

## Phase 0 · Establish the experiment before changing behavior

**Entry** is the current set of repositories and package pins. **Owners** are the C-Sweet test suites, Memory maintainers and SDK testing maintainers.

1. Run the [starter](harness.md) and preserve provider reports, callback measurements and TRX. Refresh M01 by building package-only and local-source variants and recording actual loaded assemblies. Resolve any divergence before attributing a change to ranking.
2. Complete increments 0B–0F in the harness protocol. Inventory every capture producer and prompt path, including direct chat, event, coordination, claim, tool follow-up and optional framework injection. For each, identify grant, owner, source, attempt, data exposed, failure mode, budget and durable effect. Include the installed manifest as a separate evidence source when available.
3. Build the [challenge families](challenges.md) first. Prioritize P01/P02, L04/L05, W01 and W02/W03. Preserve one real sender-to-receiver journey and one unrelated qualified implementation through all phases. Add both success and denial controls before experimenting with a different design.
4. Compare prototypes offline on cloned synthetic inputs with delivery, provider side effects and learning writes disabled. Only move a candidate into an isolated end-to-end run when it improves its stated metric. Log negative results as well as positive ones.

**Exit** requires two repeatable runs of the current system, a functioning fault detector, a baseline for all challenge families, a declared holdout and a recorded decision rule for each intervention. Current product failures should be visible. Missing baseline data, a broken scorer or an unverified positive control blocks tuning. The starter alone does not complete phase 0.

## Phase 1 · Repair evidence and authorization at capture

**Dependencies** are phase 0 and refreshed source and package inventories. Start with M07 using the existing M02/M04 prerequisites. Close gaps in those prerequisites before signing off temporal coverage. Keep ranking fixed.

### 1A · Establish when evidence is eligible

- **Memory** owns shared valid-time and provenance rules in `CSweet.Memory.Abstractions`, both stores' search, graph, revision and transfer paths. Exercise one-result limits, 100-nanosecond boundaries, offsets, late events, secondary contributors, aliases, copied generations and expired packages. Filter before limits and ranking. `AsOf` describes validity at the requested time. It cannot reconstruct what a user knew then.
- **Headquarters** owns current membership, grant, employee and contributor checks in `MemoryRecallPolicy`, `PlatformMemoryNamespacePolicy`, `PlatformMemoryWritePolicy` and `AgentMemoryReviewService`. Recheck actual readers even on historical queries. Require the most restrictive applicable contributor policy. Keep proposal-only writes distinct from authorized publication.
- **SDK and agents** add compatibility tests for missing/revoked grants and legacy partitions now. An early manager repair may use an existing authorized canonical read if it passes W01. Otherwise disable that optional path visibly for incompatible installations until phase 4. Never infer access from an old profile or widen a grant to make recall work.

### 1B · Prevent false provenance and stalled extraction jobs

- In `AgentMemoryService.PairEpisodeAsync` require a verified reply or turn relationship in the correct conversation and audience. Capture unlinked input on its own. Trigger any paired work from the committed terminal event with a stable key. Preserve original message IDs and content digests. Cover late replies and races with standalone capture.
- In `ApplyExtractionAsync` and Memory persistence separate stable identity from evidence for names, aliases and individual assertions. Store bounded, independently traceable support for each disclosed field. Avoid unioning the person's entire mention history into every claim. Preserve all required restrictions and the existing 128-source integrity bound for each supported record. Route genuinely indivisible overflow to explicit repair.
- Extend the durable capture outbox and generic episode job handlers to every supported producer. Capture the original attributable input once. Persist accepted model output and an input/version fingerprint before applying it. Commit derived writes atomically where supported and use deterministic idempotency keys across store boundaries. Distinguish transient errors, stale ownership, unsupported input and deterministic capacity failure. Only transient work uses the existing retry policy.

### 1C · Repair existing data, retention and transfer

1. Produce a read-only, paged inventory of ambiguous reply pairs, saturated entities, stalled accepted jobs, legacy partitions and unresolved erasure or transfer ownership. Record only opaque references and reasons in normal reports.
2. Build replacement evidence alongside old rows under a migration version. Validate both stores and compare eligibility. Keep ambiguous or unverifiable derivatives out of ordinary recall. Preserve governed originals and holds. Require authorized review for identity merges, uncertain ownership or new extraction from ambiguous inputs.
3. Reapply the same accepted extraction once when the input and restrictions are proven. Check the derived claim and job status after a fresh host restart. No second provider charge. Add explicit handling for `memory_erasure_ownership_review_required` and retained certificate cases without restoring erased data.
4. Propagate corrections, transfer revocation, expiry, suppression and erasure through descendants, prompt receipts, pending jobs and any later projections. Keep audit retention separate from ordinary read authority.

**Exit** passes L01–L06 and L08 across database providers and real platform boundaries. Verify a 129th ordinary source creates the intended claim while invalidating an unrelated source leaves that claim eligible. **Rollback** stops new writers, retains old evidence and reverts readers only where equivalent protections remain. Keep stricter suppression and invalidation active.

## Phase 2 · Make delivery, accounting and background work reliable

**Dependencies** are proven audience and provenance checks. This phase addresses measured dispatch blockers before broad changes to ranking or prompt structure.

### 2A · Bind the exact disclosure

- Split `AgentMemoryService.RecallForConversationCoreAsync` into selection, complete-unit rendering and evidence capture. In `PrepareTurnRecallAsync` bind the rendered roots and full contributor closure, exact prompt digest, current binding and policy versions. Exclude wholly omitted, independent candidates. Do not trim dependencies used to derive a visible result.
- In `MemoryRecallDispatchEvidence` and its Prompt, Reads, Instructions and delivery consumers, preserve checks on enqueue, pickup, dispatch and each provider retry. Keep complete raw broker read receipts even if an agent later omits that text. Preserve sealed instruction, attachment and current-message checks. Do not reuse evidence across callbacks.
- Stop counting selection as use. Give selection, rendering, disclosure to an agent, provider submission, verified citation and reported usefulness separate idempotent facts. Instrument the boundary that can prove each one. Preserve old receipt semantics for in-flight work. Reprepare stale work through the supported path, respecting prior accepted effects.
- Replace `PlatformChatClient.CountMemoryCharacters` tag scanning with structured section accounting. Remove memory excerpts from routine `ChatTurnWorker` tracing. Distinguish policy denial, omission, no match, exhausted allowance, unavailable store and timeout. Maintain an authorized detail path for investigation.

### 2B · Prevent impossible mandatory instruction sets

Use one validation function for the publication preview, authorized commit/edit transaction and dispatch. Measure active instructions, combined raw size, discovery completeness and serialized model fit where the model is known. Enforce the current 16-item and 32,768-character limits. Resolve the 128-comment discovery boundary with indexed active records or bounded complete paging. Serialize competing final-slot writes. Preserve dispatch denial if prerequisites change afterward.

Give owners a repair view showing active revisions, capacity, affected work and explicit supersession choices. Retain the history and issue a committed wake event when repair makes work runnable. Never silently trim mandatory material. Verify the next authorized action and exactly one accepted effect.

### 2C · Bound processing and expose health

Measure `MemoryCaptureWorker` and `ProcessPendingAsync` before changing throughput. Compare today's single-job passes and delay with durable event wakes plus bounded reconnect discovery. Use small fair batches per tenant, bounded provider concurrency, leased ownership, backoff within existing limits and a separate repair queue. Reuse accepted outputs. Keep expensive enrichment from starving foreground work. Track backlog age, capture lag, attempted and accepted extracts, cost per supported fact, repair counts and time to drain.

**Exit** passes P01–P08, L06 and S01–S03 for the affected paths. Report M08/M09 and M10 gaps explicitly. A build with red quality gates stays outside general release. **Rollback** restores the old scheduling policy and compatible readers while preserving outbox entries, current authority checks, strict mandatory limits and new-format receipt validation.

## Phase 3 · Build a current work view and linked history

**Dependencies** are valid source references, committed events and accepted effect identities. Begin with a single delivery and review chain. Avoid a new model-authored work journal.

1. **Source owners** inventory the authoritative records behind goals, decisions, constraints, assignment, active lease, blockers, handoff acceptance, revision, failure, verification, cancellation and follow-up. Reuse existing work, review, artifact and delegation services. Emit stable references and revision changes from the transaction that accepts the effect and persists its outbox record. Treat notifications as wake hints.
2. **Headquarters** builds a rebuildable projection indexed by business, work, revision and relationship. Record source revision and coverage watermark. Link predecessor, replacement, evidence, review and current obligation. Reject cycles and foreign associations. Process duplicates and out-of-order delivery idempotently. Use bounded catch-up after downtime. Never turn an event into an execution grant.
3. **Read service** resolves the actual employee and attempt, current goal and approved scope, active owner, lease state, open obligations, latest verified outcome, failed or replaced revision, evidence references and pending decisions. Recheck current authority with source owners. If stale, refresh critical state from them or block the dependent action. Return paged history with explicit gaps for optional detail.
4. **Recovery** connects `AgentWorkInbox`, `ManagerWorkRecovery` and `WorkRecoveryService` to the same facts. Preserve pending reviews, reporting responsibilities, dependencies and subscribers on reassignment. Fence the former owner. Keep inspection distinct from execution. Agents infer the next move, discover capable peers and use existing authorized commands.
5. **Memory** indexes only permitted historical evidence and explanations. A result links to the canonical accepted revision. Never use remembered text to reconstruct current approval, budget, owner or lease. Backfill only verifiable historical links, preserving active work and existing human decisions.

**Exit** passes W02–W04 and W07 after restart, rebuild and reassignment, including a non-game agent. Compare time to the first correct durable action and the number of repeated handoffs. **Rollback** disables projection reads, uses authoritative direct reads and keeps replay checkpoints. Never reverse an accepted work transition.

## Phase 4 · Use one authorized context path and one model allowance

**Dependencies** are phases 1–3 for work inputs. Shadow the composer before enabling it for a single approved audience.

### 4A · Minimal shared interfaces

| Boundary | Responsibility | Keep out |
|---|---|---|
| Memory Abstractions and stores | Bounded eligible candidate pages, stable references, supporting sources, valid time, trust, retrieval signals and explicit coverage | Organization-specific role decisions and provider dispatch |
| Headquarters preparation | Resolve authenticated context, load authoritative work and instructions, request eligible evidence, deduplicate, render and bind dependencies | Model-generated permissions, history guesses and hard-coded role workflows |
| SDK and broker | Request the current context or authorized detail with a purpose, optional query and cursor. Carry version, coverage, references, section measurements and receipt handle. | Caller-chosen audience grants, hand-built profile partitions or unrestricted search |
| Agent | Select intent, request expansion, interpret ambiguity and propose actions or an evidence-backed lesson | Re-serializing the entire snapshot or declaring its own action accepted |

Extend `IAgentMemoryService`, broker handlers, `PlatformCapabilityClient.Memory` and the existing SDK runtime only at the needed boundary. Keep read, expansion, proposal and review capabilities independent. Include a protocol-only consumer and legacy negotiation. The model never supplies organization, budget, identity or attempt fields already known to code.

### 4B · Compare retrieval strategies

1. Reuse Memory's lexical parser and candidate policy. Compare today's up-to-21 sequential searches with one full query per applicable scope, then with bounded expansion only when coverage is insufficient. Preserve single-token identifiers, aliases and historical queries.
2. Compare layer-first selection, `MemoryEngine.RecallAsync` rank fusion and a shared ranker incorporating exact work links, current authority, subject and intent. Log why a candidate was selected. Cap optional pin pressure. Preserve all required instructions independently. Calibrate abstention on unsupported and ambiguous cases.
3. Centralize policy for automatic chat, explicit tools and framework reads. Measure candidates before and after filtering, packing and final serialization. Preserve different authorized audiences and purposes. Select the simplest variant that wins the paired comparison. Do not ship the exploratory two-term filter from one example.

### 4C · Compose once and check the final request

- Derive the effective model capacity from the actual route. Reserve output, tool definitions, platform and role instructions, current input, mandatory case material and essential current work first. Fail with an actionable reason if those cannot fit.
- Give optional context the remainder. Include relevant changes, pending issues and short source-linked evidence. Deduplicate across `ConversationPromptRenderer`, claims, episodes, snapshot, tool returns and evidence already in the invocation. Preserve independent contributors, exceptions and genuine conflicts. Supply complete conditions, source type, date, authority and revision where material.
- Count the final escaped request after serialization at the provider boundary. Use provider-specific counting or a conservative measured bound with explicit uncertainty. Recompute on tool follow-up, retry, model switch or expanded detail. Keep one owner for each section and account for repeated tokens across the whole task.
- Integrate `AgentRuntimeWorker`, `AgentDeliveryDispatcher`, `InferenceExecutionScope`, `PlatformChatClient`, `PlatformLlmCapabilityHandler` and the Microsoft Agent Framework adapter. Attach context once per active attempt. Nested and concurrent work gets independent state. Clear it on termination. Respect the existing direct-chat payload to avoid double injection.

**Exit** passes R01–R06, P01–P08, W01 and W06. Require the proposed retrieval gates on both stores plus a paired improvement in final context quality and cost without losing correct actions. **Rollback** turns off the new composer by scope. Keep mandatory content, receipt compatibility, current work reads and the stricter authorization path.

## Phase 5 · Learn from verified outcomes and make learning inspectable

**Dependencies** are source-level reconciliation, actual supply records and verified outcomes.

1. **Reconciliation.** In `AgentMemoryService.Enrichment` and `AgentMemoryReviewService` match assertions by stable entity, predicate, scope and effective interval. Repeated independent support adds evidence without reprinting the assertion. Preserve distinct values and conflicts. Apply explicit reviewed corrections, supersession and expiry. Keep operational keys distinct from proposed alias or identity changes.
2. **Learning.** Starting from an accepted outcome, link the attempted decision, failure, corrective action, artifact or checkpoint and independent verification. Derive a proposed lesson only for information that could transfer. Keep preconditions, exclusions, applicability, expiry and counterevidence. Use code for known fields and a model only for interpretation. Preserve proposal sensitivity and existing publication authority. Validate citations against what was actually supplied.
3. **Validation.** Replay a later comparable assignment with and without the lesson. Test a counterexample. Compare repeated errors, first correct action and cost per independently verified outcome. Down-rank, withdraw or route disputed advice for review. Never promote a lesson based only on recall counts, model praise or a self-reported completion.
4. **Journal.** Replace repeated full exports in `GetSummaryAsync`, `BrowseAsync`, `GetItemAsync` and `LoadExportsAsync` with authorized server-side filters, cursors and batched activity reads. Replace per-item history calls in `AgentMemory.Journal.cs`. Use effective sensitivity and explicit unknowns in `ToItems`. Separate discovered, reinforced, corrected, scheduled expiry, superseded and withdrawn. Display selection, actual disclosure and validated usefulness distinctly.
5. **Operator recovery.** Show evidence, availability, source coverage, invalidation scope and actionable repair reasons to authorized users. Support suppression, correction, hold, transfer review and erasure with impact preview. Rebuild display indexes and reconcile counts without copying private content into general traces.

**Exit** passes L03, L05, L07, L08, W05, W08 and S02. Show a later task benefits while a misleading lesson can be withdrawn. **Rollback** disables lesson supply and the new presentation independently. Keep operator corrections, expiry, retention and erasure enforcement active.

## Phase 6 · Ship through real agents and prove recovery

Apply the [agent matrix and release procedure](rollout.md). Start the first pilot during phase 4. Require phase 5 only for cohorts consuming learned guidance. Repeat affected tests on actual packages after the final change. Verify package-only upgrades, user-visible recovery, interrupted migration and rollback. Reassess M09/M10 and C09/C10 on the exact candidate.

**Exit** requires W01–W08 and S03–S05, matching delivery and action evidence across qualified agents, an explicit report of live versus scripted judgments and no unexplained open release gates. **Rollback** pauses the affected cohort and returns to a compatible released package and reader. Preserve work and reconcile accepted outcomes before any replay.

## Phase 7 · Earn the complexity of additional retrieval

**Entry** requires a stable best lexical baseline and named residual failures. Either experiment may be declined.

- **M20.** Test indexed semantic or hybrid retrieval only for demonstrated synonym, paraphrase or language misses. Bind vectors to exact source revisions, audience and embedding version. Restrict retrieval before limiting results, recheck current policy before release and remove invalidated entries. Include rebuild, migration, latency, storage and embedding cost. Synthetic vectors do not establish semantic quality.
- **M21.** Test compact summaries only where repeated authorized history still dominates the final request. Generate asynchronously from exact references and revisions. Preserve qualifications, dissent and chronology. Suppress immediately on source change and rebuild only from allowed sources. Compare against direct excerpts and the best eligible retrieval arm separately.
- **Decision.** Test each alone before combining. Require independent gains in grounded answers or verified actions within declared budgets, with all lifecycle and replay controls intact. Otherwise leave it disabled and remove unnecessary infrastructure. Roll back by dropping the optional read path and retiring the derived index or summaries under the same retention rules.
