# 3. Business data, memory and delivery isolation

[Plan index](README.md) · [Access model](02-enrollment-and-access.md) · [Required isolation matrix](../features/shared-headquarters-and-business-portability.md#required-isolation-matrix)

**Invariant.** Work in A may depend on A's authorized records and explicitly public information.
No record, ranking, suggestion, recipient, model context, write or attachment from B can influence it.
Apply the same rule when both businesses belong to one account. Within A, private audiences stay private.

## Build an inventory before changing persistence

Produce a versioned classification file from the EF model, deployed PostgreSQL catalogs, memory
schema, HTTP endpoint metadata, broker catalog, background consumers and storage adapters. Review
it in CI with every schema or capability change. Each entry names its owner, classification, scope
source, allowed operations, retention, transfer behavior and corresponding tests. The inventory
describes expected authorization. Enforcement lives in the server and store.

| Class | Examples | Access path |
|---|---|---|
| Public catalog | Approved manifest display fields, published portraits | Read-only sanitized projection. No customer settings, usage counts or private configuration. |
| Account | Identity, enrollment, personal preferences | Exact authenticated user. No fallback to the currently selected organization. |
| Host | Office, model credentials, global definitions, admission counters | Operator or narrowly permitted service procedures. A business owner cannot enumerate these tables. |
| Business | Employees, projects, messages, files, proposals, memory, checkpoints | Verified business key and resource audience. A caller needs both. |
| Mixed or unclassified | Legacy string identities, shared logs, jobs with optional business | Explicitly split the allowed variants or keep the feature disabled. A null scope is never public by default. |

## Proposed persistence changes

| Existing or new record | Plan | Verification |
|---|---|---|
| `Organization` and `OrganizationUser` | Use root `Id` and existing `OrganizationId` as business keys. Add composite candidate keys on scoped parents used by cross-table references. | A role, manager, employee and reported-to membership must belong to the same business. |
| `AgentInstallation`, `AgentWorkItem` and `ExecutionWorkloadAssignment` | Retain string `BusinessId` or `OrganizationId` for existing contracts. Add a validated nullable UUID `BusinessScopeId` for the business variant. Derive it from the verified parent. Require canonical equality on that variant. | Keep account and system scopes separate. A business workload cannot use their nulls. An invalid legacy mapping remains quarantined. |
| `AgentRuntimeInstance`, `AgentWorkAttempt`, `PluginOperationalState` and grants | Reuse parent ownership where an indexed relationship proves a single path. Add a checked business column where the store must enforce isolation without an ambiguous join. Validate existing organization columns against the installation. | A work attempt and runtime must share an installation and authorized business. Reject a valid work ID combined with another runtime. |
| `ApplicationRealtimeOutboxItem` and native notifications | For business events require `OrganizationId` plus explicit audience or a resolvable canonical resource. Add the access revision observed at enqueue. Separate account-only event kinds. | A recipient snapshot remains intent. Revalidate on send and client read, including after membership changes. |
| `AgentMemoryNamespaceRegistration` and `CSweet.Memory.PostgreSql` | Keep existing namespace registration. Add a library-owned `MemoryPartitionOwner` lookup for shared deployments where tables have only `partition_key`. Store storage key, canonical tenant ID, application ID, namespace version and immutable partition identity. | Unique storage key and checked mapping to the full canonical partition. On disagreement quarantine the partition. A tenant ID alone cannot grant an audience. |
| Files, thumbnails, previews and immutable objects | Bind business, resource, revision and audience to the existing attachment reference. Require a private business namespace and a separate authorized reference for every read. | A shared blob digest never grants access. Purging one reference preserves unrelated owners' authorized bytes. |

Use the existing partition catalog instead of introducing `MemoryPartitionOwner` if the schema inventory
proves it already has complete immutable tenant coverage. Document that decision in the migration.
No new vector service or common employee memory is required. Classify hidden derivatives, indexes,
job payloads and revision tables as rigorously as current records.

## Database transaction boundaries

1. **Resolve.** Proposed `BusinessAccessService` first invokes a minimal authenticated membership lookup
   with the actor and requested business. A separate service lookup validates a job or lease. These
   return only authorized IDs and revisions. Account discovery can list membership references for that
   actor. It cannot issue an unrestricted organization query.
2. **Bind.** A proposed `BusinessDataSession` opens a short transaction and sets its verified scope for
   that transaction only. A caller-provided ID cannot set scope directly. Reject reentry with a different
   scope. Never perform provider calls, stream to clients or wait on an Office inside a database transaction.
3. **Constrain.** In the Free Enterprise use non-owner, non-bypass runtime roles. Apply row-level policies
   to business tables for reads and writes, including parent references and both old and new values on
   update. Scope unique business keys, indexes and conflict lookups. Keep DDL and migration credentials
   off the request path. Test constraints, views, raw SQL, bulk updates and exception text. See
   [PostgreSQL row security](https://www.postgresql.org/docs/current/ddl-rowsecurity.html).
4. **Separate discovery.** Scheduling, deletion, billing and outbox processing need bounded cross-business
   discovery. Restrict service permissions to operations returning opaque IDs or capacity totals.
   Process each result in a newly authorized scope. A service identity with aggregate access cannot
   hydrate arbitrary business records. Review procedure permissions and schema changes separately.
5. **Commit.** Check access revision and operation generation again where effects commit. Roll back on
   disagreement. Commit the state change and required outbox rows together. Clear tracked entities and
   dispose connections on completion, cancellation and error. Test a reused physical connection.
6. **Inventory independent connections.** Include `InferenceBudgetService.Open`, memory enrichment,
   raw Npgsql paths, queue workers and read models. Every separate transaction binds explicitly.
   Keep policy installation specific to shared deployments. A deployment cannot silently switch out of
   isolation after restart. See [OWASP multi-tenant guidance](https://cheatsheetseries.owasp.org/cheatsheets/Multi_Tenant_Security_Cheat_Sheet.html).

### Bootstrap and independent stores

**Creation requires a special path.** Before the first membership exists, allow a narrow creation
operation that consumes a locked, eligible enrollment and allocates a server-owned organization ID.
Authorize inserts for that ID and verified owner only. Create the root, boundary and membership
together. Continue via ordinary scoped access. A separate importer can create a staged root only
for its reserved target. Neither path grants general access to existing organizations.

**The application remains trusted.** A transaction-local business setting helps reject accidentally
unscoped queries. Keep arbitrary database access out of guests, model tools and customer plugins.
Require a trusted binding operation, narrow database privileges and independent audience checks.
Exclude owner, schema modification, row-policy bypass and whole-table privileges from ordinary roles.
Review shared uniqueness checks for data disclosure through conflicts. An isolation test must match
the deployed role and connection pooling mode.

**Keep revocations effective across connections.** A separate store cannot rely on the caller's
transaction still being current. For shared writes require atomic validation of the relevant authority
revision at that store, or co-locate the authoritative operation in the same transaction. For multiple
stores, first block new admissions, drain older operations, then confirm the revision at every required
store before reporting completion. An unavailable store stays closed until reconciled. A durable
notification alone cannot certify revocation. Treat an unverified file, memory or search backend as
ineligible for shared mode.

## Memory implementation sequence

- **Identity.** [AgentMemoryIdentityResolver](../../../src/CSweet.AgentHost/Broker/AgentMemoryIdentityResolver.cs)
  resolves one active employee. Compare session business, installation, grant revision, employee and
  current work attempt. Use [PlatformMemoryNamespacePolicy](../../../src/CSweet.AgentHost/Broker/PlatformMemoryNamespacePolicy.cs)
  to validate every partition field. Never build a memory partition from a package, role label,
  global account, pool or worker ID.
- **Storage.** Production [dependency registration](../../../src/CSweet.Infrastructure/DependencyInjection.cs)
  uses a connection-string store. For shared operations prefer the library's existing transaction-bound
  `PostgreSqlMemoryStore` where the operation supports it. Move schema initialization to the privileged
  migrator. Enlist partition ownership and writes in the same transaction, including the first write.
  Do not rely solely on registration created after capture. Enumerate stores with independent open or
  initialization paths. Block shared mode for any enabled operation that cannot honor the scope.
- **Retrieval.** Limit search to canonical authorized partitions and permitted source audiences before
  ranking, limiting or traversing relationships. The current conversation path also checks shared
  audiences after retrieval. Verify eligible rows cannot be displaced by ineligible contributors.
  If private audience checks cannot precede a backend's ranking, partition that index or disable it.
  Never expand an empty result to all employee or tenant history.
- **Dispatch.** Trace `AgentMemoryService.PrepareTurnRecallAsync`, `PlatformMemoryReadEvidence`,
  `MemoryRecallDispatchEvidence` and `PlatformLlmJobService`. Bind prompt, retrieval and tool history to
  business, employee, job, work, attempt and audience. Reauthorize before every request, retry, chunk
  delivery and persisted result. On revocation stop further delivery, discard invalid prepared context
  and request `AgentMemoryRuntimeReset`. A provider may already have processed sent data. Restrict pilot
  providers and define retention, incident response and deletion responsibilities before release.
- **Mutation and expiry.** Apply identical scope checks to capture, enrichment, review, memory exploration,
  erasure and export. Check active and non-archived membership in `CanExploreAsync` and every consumer.
  Suppress derivatives on source revocation, including journals and summaries. Recheck delayed jobs before
  publishing. Preserve existing [memory recovery rules](../features/memory-system-implementation.md).

## Realtime, files and browser state

Replace business-content publication to application-wide groups with a business-bound authenticated
subscription. A connection switch removes old groups and increments the client scope generation.
`ApplicationRealtimeOutboxDispatcher` intersects original recipients with current resource access.
`SignalRApplicationRealtimePublisher` publishes a minimal change notice. Clients reload the scoped
resource, discard replies from prior generations and reconcile on reconnect. Check links at delivery
and retrieval, including older revisions, thumbnails and range requests. Protect user-generated
documents from active content on the trusted application origin.

## Evidence to attach to the implementing change

Record the database role, policy inventory and scope classification diff. Use synthetic markers only.
Verify the first, last and failed operations of each transaction type, including memory-only access,
same-name users, accounts with two simultaneous business tabs and expired support access. Inspect
retrieval candidates and actual provider payloads. Pair every denied case with an allowed local case.
An empty feature cannot pass by denying everything. The SQLite testing environment cannot certify
the PostgreSQL deployment.
