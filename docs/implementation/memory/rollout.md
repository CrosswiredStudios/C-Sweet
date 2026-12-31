# Repository, agent and release matrix

[Plan](README.md) · [Harness](harness.md) · [Challenges](challenges.md) · [Phases](phases.md)

The versions below describe the reviewed source snapshot. Re-read manifests, resolved packages and installed versions for each run. A missing direct Memory dependency does not imply that an agent gets no chat context. Headquarters can prepare it upstream. Inventory both paths.

## Change ownership and order

| Repository or project | First tests | Production responsibility | Compatibility evidence |
|---|---|---|---|
| `csweet/tools/CSweet.Memory.Evaluate` and its tests | R01–R06, S01, S04 | None. Keep fixtures, grading and variant comparison outside runtime packages. | Record exact provider binaries, dataset and source digests. Keep command exit codes machine-readable. |
| `CSweet.Memory` | L01–L08, R01–R05, S01 | Extend Abstractions, Memory, PostgreSql and Sqlite for provenance, eligible paging, reconciliation and ranked candidates. Keep Broker and MicrosoftAgentFramework adapters thin. | Shared tests on both stores, old records and mixed versions. Pin each actually changed package, including differing broker versions. |
| `csweet` Infrastructure, Application, Domain and persistence | P01–P08, L01–L08, W02–W04 | Capture and review, current work projection, receipt lifecycle, transactional outboxes, context preparation and recovery | Isolated PostgreSQL, transaction fault injection, migration resume, current authorization and durable effects |
| `csweet` AgentHost, Api, UI and LLM dispatch | P04–P08, L07, W01, S02 | Broker policy, capability negotiation, chat and provider boundaries, content-free counters, operator diagnostics and bounded Journal | Test actual wire payloads, retries, install checks, UI filters, browser paging and denied access |
| `CSweet.Agent.Sdk` · SDK runtime | P05–P08, W01, W06 | Typed current-context and detail calls, per-attempt lifetime, automatic composition for opted-in paths and section usage accounting | Old agent and protocol-only client against new platform, new SDK against old supported platform, no double injection |
| `CSweet.Agent.Sdk` · `CSweet.Agent.Testing` | W02–W08, S03–S05 | Public delivery helpers, retained state and trial observation where existing APIs fall short | Same dispatcher as production. Test-only extension cannot introduce a runtime dependency on the test harness. |
| Individual agent repositories and in-tree agents | Single-agent public callback tests in each affected repository | Domain reasoning, relevant snapshot fields, expansion decisions and reaction to unavailable evidence | Actual package and manifest, scripted policy tests, live judgment and substitution |
| C-Sweet workflow suites | Real sender output, restart, reassignment and verified completion | Shared journey fixtures and acceptance evidence | Compare both agents' actions with independent state reads. Report effect IDs, leases and retries. |

Use existing contracts before adding new ones. Keep context access optional and versioned. Add to `CSweet.WorkManagement.Contracts` or `CSweet.Office.Contracts` only if an independently owned public relationship or state read cannot be represented today. Keep Memory independent of individual agent packages. No role names or fixed conversations belong in Headquarters.

## Wave A · Managers and direct memory consumers

Start each test in phase 0. Resolve incompatible grants and capture in phases 1–2. Complete adoption when the shared path is available in phase 4.

| Agent and entry point | Change | Verify through the public callback |
|---|---|---|
| Chief of Staff 2.22.1 · `ChiefOfStaffAgent`, `ChiefPlatformMemoryStore`, `ChiefOfStaffOrchestrator` | Replace hand-built framework partitions. Remove redundant optional enrichment on pre-grounded chat. Supply the current business decision and relevant operating changes. Preserve `CaptureExplicitFactsAsync` as the separate validated path for attributable human facts. | Ask about a corrected decision in a new conversation, then deliver an unrelated task. Check private continuity, no leaked history, one authoritative update and a bounded snapshot. |
| Software Product Manager 4.4.1 · `ProductManagerAgent`, `ProductManagerOrchestrator` | Use the same authorized request. Replace repeated indented business, finance and organization snapshots with relevant fields and references. Keep active work and acceptance criteria current. | Resume a plan after a changed dependency, then replay the manager handoff. Verify the recipient's actual accepted assignment and no duplicate proposal. |
| Video Game Director 0.21.1 · `VideoGameDirectorAgent.RecallApprovedMemoryAsync` | Replace three separately budgeted 600/400/1,000-token calls with one purpose-bound request. Distinguish recalled evidence, proposals and owner-authorized decisions. | Change a proposal without approval, submit a genuine correction and revoke a contributor between turns. Only the supported decision can guide a dependent action. |

**Manager migration.** The reviewed Chief references Memory 0.3.0 and Product Manager 0.2.1. Their manifests use `memory.business.*` and `memory.user.*` while the broker adapter calls `platform.memory.query.v1` and `platform.memory.write.v1`. Verify declarations, effective grants and canonical employee–human scope separately. A matching grant alone cannot fix the legacy installation/profile/conversation partition.

1. Add install and upgrade diagnostics for unsupported scope, missing optional permission, rejected write and unavailable provider. Show the owner the narrow capability required. Keep an existing denied grant denied.
2. Prefer platform-prepared context. Remove unnecessary direct dependencies or align the remaining adapters and manifest entries. Grant reads and proposals separately. Use the broker-derived identity. Preserve private historical partitions and require authorized transfer for any wider use.
3. Capture only attributable input or an accepted outcome. Prevent any framework hook from learning the grounded prompt, operating snapshot or recalled memories. Verify no write on failed authorization or duplicate delivery.
4. Keep `PlatformMemoryWritePolicy` intact. Agent proposals receive at least Personal sensitivity and cannot supply trusted operational references. Broad publication needs an authorized source and decision. Test that a proposal cannot become a shared instruction.

## Wave B · Delivery, learning and substitution

| Agent | Implementation work | Acceptance journey |
|---|---|---|
| Producer.VideoGame 6.48.6 | Keep `PlayableDemos.DemoJournal` and its revision-safe owner. Link accepted demo, feedback, scope and replacement revisions to current work. Read the latest obligation before redelivery. | Use actual Producer output with CreativeDirector.VideoGame or another qualified recipient. Interrupt after acceptance. Preserve the open review through restart. |
| CreativeDirector.VideoGame, TechnicalDirector.VideoGame and SoftwareArchitect | Supply relevant decisions, changed constraints and source-linked review history. Request design detail only when necessary. | Compare a rejected revision with its replacement. Changed guidance affects only applicable work. A historical query creates no new assignment. |
| SoftwareDeveloper 2.16.1 and Engineer.VideoGame 4.17.1 | Update `AssignedDevelopmentService` and `VerificationMemory` together. Replace regex or fixed-text lesson selection with scoped, verified procedure evidence. Keep real checkpoint identity, current criteria, validation and workspace recovery. | Same retained assignment, interrupted checkpoint and unrelated second task in both repositories. Verify the assigned lease, fresh independent validation, exact accepted result and no repeated execution. |
| SoftwareDeveloper.OpenHands | Exercise the same public work view through its own execution and response recovery path. Preserve agent-owned state and validation. | Substitute this implementation where capabilities match. Compare durable effects without requiring identical prompts or conversation wording. |
| SoftwareQA, QA.VideoGame and PlaytestResearcher.VideoGame | Supply candidate revision, criteria and prior relevant failures. Keep test execution independent of the author's assertion or lesson. | Reject A, verify B, withdraw a result and ask what passed. Reading an old success must never validate a different artifact. |
| BuildReleaseEngineer.VideoGame | Retrieve the current verified artifact and release prerequisites from source owners. Keep historical release context optional. | A remembered approval cannot bypass a missing gate. Duplicate events cannot produce a second release effect in the isolated fixture. |

Update the two developer cores together, including progress reporting, recovery and regression tests. Run [Test-DeveloperAgentCoreParity.ps1](../../../scripts/Test-DeveloperAgentCoreParity.ps1) and investigate every mismatch. Preserve separate role profiles, manifests and version histories. Use the independent OpenHands implementation for substitution testing.

## Wave C · Remaining agents and third parties

Start with an inventory of shipped packages, callbacks, existing context producers and grant requests. For agents already receiving the right bounded context, add contract coverage and leave their implementation alone. Refresh this matrix for newly discovered packages. These adoption checks apply whether context arrives through Headquarters or a direct Memory integration.

| Cohort | What the agent needs | Required challenge |
|---|---|---|
| GameDesigner, LevelDesigner, NarrativeDesigner, ArtDirector and Artist | Current brief and relevant prior review, linked to the accepted revision | A superseded style choice stays historical. A substitute receives the same active constraints. |
| AudioDesigner, TechnicalArtist and UiUxAccessibilityDesigner | Current interface and artifact requirements, exceptions and evidence | A crowded prompt retains the full constraint and never substitutes an old artifact. |
| In-tree PersonalAssistant, FinanceSpecialists, ChiefFinancialOfficer and finance agents | Private preferences or authorized financial facts, clearly separated from operational approvals | Same human across conversations, different employee, withdrawn permission and changed financial decision. No private preference in a shared answer. |
| Chief Business Affairs, Legal, filing, records, research and related specialists | Current human decisions, scoped evidence, hold and transfer status | Pending review blocks a dependent action. Protected history does not reappear in a summary. |
| YouTubeAccountManager, Platform.YouTube, creator, editorial, art and marketing agents | Current asset, account, owner decision and publication state | Stale release advice and duplicate delivery cannot republish. Use isolated transports. |
| InfrastructureEngineer.Namecheap, Platform.SmarterAspNet, RealtyLeadsAI and Acquisitions | Current account or project, authorized action and most recent verified result | Similar project names and reassignment cannot cross account, lead or business boundaries. |
| Legacy and protocol-only clients | Normal event payload and authorized expansion without SDK internals | Older clients continue supported operations. Unsupported access returns a clear reason. A capable substitute reaches the same effect. |

## Cross-agent test procedure

Use `CSweet.DeliveryWorkflow.Tests` and `CSweet.GameRoleWorkflow.Tests` for the first journeys. Extend `CSweet.BusinessAffairsWorkflow.Tests` and `CSweet.CreatorWorkflow.Tests` for unrelated organizations and `CSweet.TicketReplay.Tests` for retained evidence where applicable.

1. Start from `DeliverEventAsync`, `DeliverCoordinationTurnAsync` or `ExecuteCapabilityAsync` with the actual sending agent. Tag deterministic tests `Category=AgentHarness`. Use `AgentTestRuntime` to register only supported capabilities. Keep the actual authorized acceptance handler for the effect under test.
2. Capture the sender's emitted data and deliver it unchanged to the recipient. Verify the accepted assignment, worker and lease using the retained platform. The tool call journal alone cannot certify acceptance.
3. Stop after a commit and before acknowledgment. Create fresh hosts over retained state. Replay the original event and test an out-of-order wake. `AgentTestHost` currently allocates a new delivery work ID. Retain the original logical effect key and use the real platform work record for lease and attempt checks. Add a test-only helper if exact transport identity must be replayed.
4. Verify the next durable state, number and identity of effects, unchanged retry budget and absence of repeated provider charges after accepted extraction. Repeat with a qualified substitute and an unrelated task.
5. For judgment, run production prompts live with the same tools and budgets. Verify the resulting action and compare with the deterministic controls. Record test names, executed counts, skipped live cases and reasons, corrections, latency, handoffs, tokens and time to verified completion. Keep manual intervention separate from autonomous recovery.

## Release and rollback for every production slice

1. **Resolve the package source.** Headquarters pins Memory 0.5.0, Broker 0.5.1 and SDK/Testing 5.77.0 in the reviewed snapshot. `Directory.Build.props` prefers the sibling `CSweet.Agent.Sdk` when present and falls back to `CSweetAgentSdk`. The SDK project here is in `../CSweet.Agent.Sdk/src/CSweet.Agent.SDK`. The legacy path in contributor guidance has no SDK source in this checkout. Resolve the actual project and package ID and reconcile that path before editing. Never publish two divergent SDK builds at one version.
2. **Version in dependency order.** Build, test and pack changed Memory packages and any changed public contracts first. Increment changed SDK and corresponding testing packages, update downstream pins, samples, templates and documented versions. Follow semantic versioning. Bump WorkManagement or Office contracts in the same change when touched. For Office update both consuming repositories and verify both with sibling references disabled.
3. **Verify package-only behavior.** Inspect produced `.nupkg` identities, versions and hashes. Build consumers with `UseLocalCSweetMemory=false`, `UseLocalCSweetAgentSdk=false` and relevant contract-local flags disabled. Check resolved assets and actual loaded binaries. Test the new platform with old supported agents and the new client with the oldest supported platform. Re-run affected tests using the intended release artifacts.
4. **Package agents.** Synchronize each changed agent's version before writing `releases/<version>.md` from the final `csweet-plugin.json`. Verify filename, heading, implementation and package. Publish through normal releases and the Installed Agents update flow. Never patch approved package records, hashes, stored manifests or installed payloads.
5. **Deploy readers before writers.** Add compatible receipt readers, schema and controls first. Dry-run the migration on a representative isolated copy with synthetic identities. Checkpoint backfill per organization. Compare source counts, invalidations, replay and unresolved items. Keep old-format validators until outstanding work drains. Switch reads only after coverage and policy checks pass.
6. **Stage adoption.** Begin with offline comparisons. In authorized shadow runs discard candidate output, never dispatch a second action or write extra memories. Start opt-in deployment for one scope and workload, then a second qualified agent, then cohorts. Record a complete normal task, interrupted task, denied case and historical query before expansion. Pause if any safety gate fails or the predeclared quality or cost budget regresses.
7. **Recover.** Disable optional composer, lesson, index or summary paths independently. Stop affected consumers without deleting jobs. Retain accepted effects, current grants, validated receipts and erasure decisions. Use the last compatible reader, reconcile leases and issue supported wake events only for unresolved work. Resume from checkpoints. Escalate only unresolved authority, conflicting human decisions, identity ambiguity or irreducible evidence overflow to an authorized owner.

**Completion record for each slice.** Link the failing baseline, exact candidate revisions and package versions, changed responsibilities, before/after per-case diff, verified effects, remaining failures, migration counts, rollback proof and next dependency in the [implementation register](../features/memory-system-implementation.md). Record any autonomous company intervention separately in the [run review](../run-reviews/README.md).
