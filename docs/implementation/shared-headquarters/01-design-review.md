# 1. Design review before implementation

[Plan index](README.md) · [Product and security requirements](../features/shared-headquarters-and-business-portability.md)

**Recommendation.** Start with an internal two-business test of the existing Headquarters release.
Keep public access closed. Prove the business boundary, a one-slot handoff and a reversible migration
before spending time on onboarding polish. All findings below are based on source inspection and
design analysis. No exploit, workload benchmark or deployment was run.

## Architecture decisions

| Decision | Alternatives considered | Reason and condition for revisiting |
|---|---|---|
| One C-Sweet-operated Free Enterprise with shared PostgreSQL and isolated business rows | Dedicated Headquarters per visitor, separate database per business | Sharing avoids per-signup services and lets one enrolled Office fleet serve the Enterprise. If storage coverage or permission isolation cannot be demonstrated, keep public signup closed and evaluate separate installations with their own enrollment and capacity plan. |
| One installation per employee and one scheduler | Four permanent Evelyn processes serving arbitrary businesses, dedicated runtime per hire | The broker, memory and inbox already depend on installation identity. Reuse capacity and immutable artifacts. Consider clean preboot only after measuring startup and demonstrating teardown. |
| One shared software release with explicit deployment policy | Separate preview frontend and backend | Ordinary product changes should reach all deployments through release promotion. New capabilities need an explicit shared-mode policy before exposure. |
| Market owns enrollment and billing. Headquarters owns business operations and migration. | Represent free access as a zero-dollar hosting order, let Market copy database rows | Free signups need no deployment. Business data and grants can only be validated at the two Headquarters. |
| Start with one human owner and planning work | Port every historical workspace at launch | Multi-human consent, production repositories, third-party credentials and ongoing external side effects require separate export contracts. Refuse unsupported moves with a report before pausing work. |

## Findings that change the proposed implementation

| Risk | Evidence or failure case | Required design change and proof |
|---|---|---|
| Critical · bootstrap authority | [AuthenticationService.ReconcileExistingOrganizationsAsync](../../../src/CSweet.Infrastructure/Auth/AuthenticationService.cs) can establish a new administrator as an owner in existing businesses. The [multi-user proposal](../mobile-connectivity/multi-user-headquarters.md) allows universal administrator access. | Keep private bootstrap separate from free entry. Verify operator rotation, recovery and a restored database create zero customer memberships. |
| Critical · incomplete filtering | [CoreOrganizationService](../../../src/CSweet.Infrastructure/Core/CoreOrganizationService.cs) accepts bare organization IDs. Many tables carry only a parent ID. An outer route check alone cannot validate a child reference. | Require the resolved actor and full ownership chain across all verbs, including raw SQL, counts and file reads. Gate new database objects and endpoint registrations. See [data plan](03-business-data-and-memory.md). |
| Critical · transaction scope | [DependencyInjection](../../../src/CSweet.Infrastructure/DependencyInjection.cs) can construct `PostgreSqlMemoryStore` from its own connection string. [InferenceBudgetService.Open](../../../src/CSweet.Infrastructure/Llm/InferenceBudgetService.cs) creates a new context. A setting on the request's EF transaction does not establish either scope. | Explicitly bind each transaction, including separate provider attempts. Run A then B on one reused connection and after a cancelled request. No ambient global or permissive fallback. |
| Critical · identity collisions | `AgentInstallation.BusinessId` and `AgentWorkItem.OrganizationId` are strings. [UserScopedAgentPolicy](../../../src/CSweet.Infrastructure/Setup/UserScopedAgentPolicy.cs) supports a distinct user scope. `MemoryPartition.StorageKey` identifies a partition. Viewer authorization is separate. | Keep compatible string representations at existing boundaries. Validate canonical business IDs and typed relationships. Reject missing ownership and keep user-wide data out of business recall. |
| Critical · shared configuration | [AgentDefinitionService.ImportAsync](../../../src/CSweet.Infrastructure/Setup/AgentDefinitionService.cs) can populate shared configuration from the request. A free hire could initiate an import under existing workflows. | Preapprove the exact package and definition. Enforce the same policy for employee creation, onboarding, staffing, assisted hiring and recovery. Compare B's defaults before and after A's hire. |
| High · stale recipients | [AppEventsHub.OnConnectedAsync](../../../src/CSweet.Api/Notifications/AppEventsHub.cs) joins multiple memberships. [SignalRApplicationRealtimePublisher](../../../src/CSweet.Api/Notifications/SignalRApplicationRealtimePublisher.cs) can target account groups. | Authorize each business subscription and publication, use minimal wake notifications and reread with the current principal. Test two tabs, delayed outbox and revocation. |
| High · duplicate signup | [BusinessOnboardingService.StartAsync](../../../src/CSweet.Infrastructure/BusinessOnboarding/BusinessOnboardingService.cs) deduplicates by local user and key. Two valid keys can represent two requests. | Reserve a stable entitlement in Market and enforce a second uniqueness constraint during local creation. Simulate lost acknowledgments and a second Enterprise. |
| High · stale scheduling | [ExecutionWorkloadOrchestrator.SubmitAsync](../../../src/CSweet.Infrastructure/Setup/ExecutionWorkloadOrchestrator.cs) can return an existing assignment. The current pool lock does not serialize a definition limit spanning different pools. | Recheck existing assignments and generation on retry. Reserve shared limits under common locks before placement. Never let a pending assignment cross a reassignment or freeze silently. |
| Critical · teardown evidence | [Runtime history cleanup](../../../src/CSweet.Infrastructure/Setup/AgentRuntimeCleanupService.cs) checks stop evidence. Attempt history can disappear with its parent. A new capacity-release requirement could diverge from that cleanup rule. | Apply [one release rule](04-execution-and-limits.md#one-release-rule-for-all-consumers) across runtime retirement, cleanup and placement. Run retention while a stopped guest is awaiting cleanup evidence. |
| High · apparent inactivity | [Runtime attention](../features/agent-runtime-manager/README.md) can wake on-demand agents. A manager awaiting a worker can also occupy the last slot. | Suppress unattended demand at both ends and persist a waiting continuation before yielding a lease. Prove progress with one slot or raise the minimum supported capacity. |
| Critical · import and cleanup | [CSweetDbContext.SaveChangesAsync](../../../src/CSweet.Infrastructure/Persistence/CSweetDbContext.cs) runs capture hooks. [OrganizationDataPurgeService](../../../src/CSweet.Infrastructure/Core/OrganizationDataPurgeService.cs) examines entity metadata for cleanup. | Stage away from live workflows. Classify every new table for purge. Test no welcome, capture or charge before activation and no loss of the cutover decision on deletion. |
| Critical · two active copies | The owner may restore the source after the destination commits but before acknowledgment. A second copy of the same database cannot attest to a newer decision. | Record an external recovery decision before releasing activation. Reconcile both installations after restore. Keep disconnected downloads explicitly labeled as copies. |

## What this design can protect

Treat owners, uploaded content, model responses, guest processes and delayed messages as untrusted.
The platform must enforce confidentiality and integrity even if an agent asks for another business's
data or ignores its instructions. Isolate credentials, mutable storage, network access, prompts and
result delivery. Assume independent tenants can notice contention. Never reveal another owner's place
in a queue, budgets, identity or workload details.

The first-party host, identity issuer, scoped services, database engine, approved model processors and
Office isolation layer remain trusted. An administrator with control of a machine, a compromised
service with unrestricted credential access or a provider retaining customer data exceeds the
guarantee of an application filter. Review those controls separately. If the required trust model
excludes these dependencies, reassess deployment isolation before accepting customers.

## Decisions still requiring evidence

| Unknown | Experiment on disposable data | Stop or redesign when |
|---|---|---|
| Can the shared application apply data isolation everywhere? | Inventory deployed tables, views, functions, stores, HTTP handlers, broker operations, hubs and workers. Run a real authorized read and denied foreign read/write for each enabled category. | An unclassified path is reachable, the application depends on database-owner rights or a memory connector cannot partition retrieval. |
| Will shared capacity deliver a usable first interaction? | Measure verification to Overview, message to first response, slot occupancy, wait by business and cold start on a certified Office. Repeat with a busy neighbor. | A stalled customer can monopolize capacity, limits can be exceeded, or the agreed latency and acquisition budgets cannot both be met. |
| Is state portable across versions? | Move one actual approved proposal and open staffing decision with the current and previous supported contract, including an interrupted migration. | Agent checkpoints embed unresolvable IDs, unsupported private data, source secrets or old execution authority. |
| Can operations recover safely? | Restore an older database with an unreachable destination and missing journal access. Rotate an operator account. | Either side starts automatically from ambiguous evidence or support needs direct data edits. |

Approval of these plans authorizes no deployment. Record the owner, measured result and disposition
of each experiment during implementation. Keep disabled paths out of the customer interface and enforce
the same restriction server-side.
