# 5. Move one business to another Headquarters

[Plan index](README.md) · [Service contract and transfer protocol](../features/business-migration-service.md)

**Success case.** A has an approved proposal and a staffing decision waiting for its owner. B uses
the same Free pool. After a connected move, A's owner opens the same decision on a personal or
managed Headquarters. B keeps running. Any existing business C at the destination is unchanged.
The destination creates no hire until the owner acts there.

## Where to implement it

- Put `IBusinessMigrationService` and versioned request, inventory and status contracts in the
  Headquarters application layer. Expose authenticated owner operations for preparation, approval,
  start, status, cancellation and retry. Keep transfer endpoints separate from browser commands.
  Neither the agent broker nor general support access can authorize export.
- Run `BusinessMigrationWorker` and the importer in existing Headquarters hosts. Either installation
  can support the destination role subject to deployment policy. Use a source-side coordinator,
  a destination-side pull client, scoped readers and a staging store. Each side commits locally.
  A wake event asks a worker to read durable state. It never authorizes a download or activation.
- Use Market and Hosting to verify buyer, paid order, destination identity and readiness. For personal
  installs use the [two-party pairing flow](../features/business-migration-service.md#establish-the-destination-before-sending-data).
  The destination initiates outbound connections. Require recent source-owner and destination-admin
  approvals in both flows. Keep purchase, provisioning and business move separately retryable.
- Offer the same progress view from the source business and the destination's Add Business flow.
  Show the approved destination, inventory, omissions, downtime, next authorized action and whether
  cancellation is still possible. An owner must be able to recover after closing the browser.

## Proposed records

Use `TransferId` scoped by `SourceInstallationId` across systems. Local child rows reference the
local parent. Validate the other installation through the authenticated service contract. Bind all
evidence to the reviewed plan revision, transfer, destination and snapshot as applicable.

| Owner and new entity | Minimum persisted data | Constraints and retention |
|---|---|---|
| Source `BusinessMigration` | `Id, OrganizationId, SourceInstallationId, DestinationInstallationId, Mode, State, PlanRevision, PlanDigest, OwnerId, TargetOwnerRef, OrderRef?, AccessRevision, ExecutionGeneration, SnapshotId?, ManifestDigest?, Deadline, FailureCode?` | Unique transfer per source. One outstanding operation per business, including recovery. Use `BusinessBoundary.ActiveMigrationId` under lock. Retain the final decision beyond source cleanup. |
| Source `MigrationPairing` | Transfer, authenticated destination identity, challenge reference, expiry, attempt count, acceptance and consumption times | Single-use, short-lived. A displayed code cannot authorize access. Never persist bearer credentials in audit. |
| Each approving side `MigrationApproval` | Transfer, side, local approver, reviewed plan digest, identity and policy revisions, approval, expiry and revocation times | Unique approval per side and plan revision. Invalidate a changed plan. Record the other side's confirmation by authenticated receipt. |
| Each participating side `MigrationPart` | Local operation, snapshot, ordinal, kind, length, integrity digest, protected object reference, verification time, expiry | Unique operation, snapshot and ordinal. No caller-supplied paths. Restrict temporary objects to this transfer and delete on abort, expiry or completion. |
| Destination `BusinessImport` | `Id, SourceInstallationId, TransferId, SourceBusinessRef, TargetOrganizationId, TargetOwnerId, PlanDigest, ManifestDigest, State, LocalPolicyRevision, DecisionRef?, ActivatedAt?` | Unique source and transfer, unique target business. Reserve a new local ID. A conflicting retry cannot overwrite an import. |
| Destination `MigrationObjectMap` | `ImportId, ObjectKind, SourceId, TargetId, SourceRevision, ValidationState` | Unique by import, kind and source ID. Disallow accidental many-to-one mappings. Resolve approved shared catalogs separately. Remove detailed maps after the recovery window. |
| Both sides `MigrationReceipt` | Transfer, kind, issuer, destination, snapshot digest, generation, committed decision reference when applicable, time and verification result | One immutable accepted receipt per transfer and kind. Identical redelivery returns it. Conflicting evidence pauses the operation. |
| Independent recovery store `MigrationRecoveryDecision` | Source installation, business reference, transfer, fenced generation, destination, manifest digest, decision reference and recording time | Append-only, conditional insert. Unique transfer and source business generation. Exact retry only. No conversations, memory, account details or package bytes. |

Reuse the [operation outbox](README.md#persistence-conventions-for-all-plans) for transfer notifications.
Use a separate immutable snapshot manifest per operation and snapshot. Include schema versions,
record counts, part digests, reference inventory and checkpoint versions. A revision to reviewed
scope or exclusions requires a new plan and approvals. Never append new bytes to a frozen snapshot.

### Approval and replay rules

The reviewed plan binds the source, business, destination, target owner, mode, supported versions,
inventory scope, exclusions and policy revisions. Prepare while the source remains usable. Recompute
the reviewed inventory at the frozen boundary. A changed approval input blocks release until the
owner reviews the revised plan. Expire previous grants and discard superseded parts. A destination
cannot request a different business by supplying a different object key or receipt.

Keep the source move and destination import as separate state machines. The source enters `Staged`
only on receipt of the durable destination stage confirmation. The source boundary stays `Frozen`.
After `Committed` the destination may become `Active` while the source is still awaiting its receipt.
Keep this intermediate status visible. Persist `Cancelled` on a successful pre-commit cancellation.
On transient failure retain the last confirmed phase, retry count and safe reason. Exhausted retries
require a named recovery action. A retry never changes destination or weakens the required evidence.

## Preflight and mapping

Construct the transfer from an explicit list of supported types. Each adapter must inventory, authorize,
serialize, validate references, map, import and compare the result. Read only through the source's
scoped access path. Classify every reference as mapped, deliberately recreated, excluded with a reason
or blocking. Include hidden references in attachments, checkpoint fields and memory lineage. A count
comparison alone cannot show that the intended records moved.

| Source | Destination action | Block or exclude |
|---|---|---|
| `Organization`, owner, `OrganizationUser` and reporting graph | Create a fresh organization and map the single approved human to a verified local account. Rebuild the reporting graph after allocating IDs. Establish a local boundary and route. | No copied accounts, Market enrollment, existing sessions, global roles, pool IDs or source onboarding jobs. Block unsupported private contributors. |
| `AgentInstallation` and approved definition references | Resolve approved installed packages and compatibility locally. Create new installations and remap employee IDs. Require explicit local grants. | No shared default changes, installation secrets, live runtimes or automatic package installation. Missing dependencies block readiness. |
| Conversations, proposal, document revisions, files and decisions | Preserve authorized history, authorship, ordering, revision references and the exact pending decision. Revalidate stored objects and rewrite internal links. | No temporary URLs, foreign blobs, unauthorized private audiences or unresolved required references. |
| Work, staffing and agent state | Map open work and completed-effect references. Preserve a typed continuation referring to the decision and expected revision. Recreate the next permitted action once. | No source work leases, queued deliveries, provider jobs, old spend approvals or wholesale `PluginOperationalState` copies. Block unresolved external effects. |
| Memory | Rebuild [partitions](03-business-data-and-memory.md#memory-implementation-sequence) for the mapped business, employee, audience and relationships. Preserve restrictions, suppression and provenance. Rebuild permitted indexes locally. | Exclude erased data, caches, recall dispatch evidence and provider sessions. Block required memory with uncertain ownership. A narrower audience must never widen. |

Propose a small versioned checkpoint contract for participating agents. Include package identity,
schema version, supported resume operation, typed references, expected workflow revision and the
last accepted effect key. The agent supplies its domain state. Headquarters verifies references,
compatibility and authority. Require a demonstrated export and import for each enabled definition
before a free owner can depend on it. Report unsupported versions while the source is live.

## Transactions and recovery

1. **Preparing.** Lock the source boundary briefly to reserve a move. Recheck ownership and profile.
   Confirm destination readiness, disk, local policy, package support, grants needed and eligible
   content. Record both approvals for the same plan. If material facts change, return to review.
2. **Freezing.** Serialize with routing, hiring, deletion and ordinary writes. Change the boundary
   to `Draining`, advance its execution generation and revoke outstanding delivery authority. Block
   new work, edits and admission. Reconcile provider holds, leased work and [Office cleanup](04-execution-and-limits.md#placement-sequence).
   Drain independent memory writers and enrichment jobs. Allow only fenced cleanup and accounting.
   Uncertain effects block the snapshot. Readiness events carry no source content.
3. **Frozen.** Set the boundary to `Frozen`. Capture a consistent cut across database revisions,
   memory and immutable file versions. Pin those versions until expiry. For stores with independent
   commits, record a verified high-water mark per store after draining writers. If a store cannot
   prove stability, stop. Revalidate authority, exclusions and privacy changes before each release.
4. **Staged.** Pull and verify bounded parts. Validate in isolated staging outside live discovery.
   Build ID mappings first, then references. Use a dedicated importer with no onboarding, welcome,
   attention, billing, notification or memory-capture side effects. Keep normal ownership checks.
   [CSweetDbContext.SaveChangesAsync](../../../src/CSweet.Infrastructure/Persistence/CSweetDbContext.cs)
   runs capture hooks, so an unrestricted global suppression flag is unsafe. Materialize only under
   an import-specific transaction and `Staged` boundary. Compare inventory, links, pending effects,
   revisions and digests. Persist the receipt with the destination state before returning it.
5. **Committed.** Verify the exact stage receipt and fresh owner, buyer and destination authority.
   Under the source lock conditionally commit `Staged → Committed`, `Frozen → Moved`, revoke source
   writes and persist an activation outbox entry together. This ends ordinary cancellation. Before
   publishing, obtain independent durable journal confirmation of this exact decision. An unavailable
   journal holds publication. Retry the same insert and delivery after a crash. The activation sender
   must load and compare the journal on every attempt. Queue possession alone cannot release the move.
6. **Active.** The destination validates the authenticated decision, exact import, generation and
   current authority. Transition once from `Staged` to `Live`, persist acceptance and add a single
   owner-facing continuation keyed by import and pending decision in the same transaction. Reuse the
   original mapped decision. Missing model, budget or Office permissions keep affected work paused.
   A redelivery returns the retained receipt without recreating anything.
7. **Complete.** Record the receipt at the source, update Market by reference, show the destination
   and schedule retention. Keep the source read-only. Classify the new records explicitly in
   [OrganizationDataPurgeService](../../../src/CSweet.Infrastructure/Core/OrganizationDataPurgeService.cs),
   including `PreservedEntityTypes` and its organization-key discovery. Remove temporary bytes, maps
   and customer content on schedule. Retain minimal anti-replay and deletion evidence separately.

**First Office interaction.** A fresh destination may already have an ID reserved for its first
business. Coordinate staging with [FirstOfficeBusiness.LockAsync and ConsumeAsync](../../../src/CSweet.Infrastructure/Setup/FirstOfficeBusiness.cs).
Bind an existing reservation only to its authorized creator and consume it atomically with the new
organization. Block mismatches and competing onboarding. On abort reconcile the Office's allowed
business and reservation before reuse. On a populated destination allocate a fresh business ID.

**Restore interaction.** Journal entries must be discoverable by source installation even when
the backup predates the entire transfer. Fence the prior installation's service credentials before
admitting a replacement. Quarantine restored businesses until a complete journal reconciliation
has applied newer decisions and deletion evidence. An absent transfer in the backup is insufficient
to reopen execution. If an older restore loses a commitment before it reached the journal, there
can be no published activation. Reconcile the staged import and surviving outbox evidence under
operator control before deciding whether to resume. Never infer cancellation from silence.

### Failure review

| Interruption | Safe recovery | Evidence to check |
|---|---|---|
| Payment succeeds but provisioning stalls | Keep source live. Resume the same order and deployment. | One payment, one deployment, zero data released. |
| Cancel races commitment | A conditional source update picks one outcome. If cancellation wins, revoke transfer reads and quarantine or remove staged data. Resume with fresh authority after reconciliation. | No activation from an aborted snapshot. An unreachable destination has no authority to run it. |
| Privacy or ownership changes | Before commit invalidate the plan and affected bytes. After commit keep execution fenced until the authoritative destination can apply the change. | No suppressed content resurfaces in recall. Explain limits over copies already released to a personal administrator. |
| Journal write or activation acknowledgment lost | Read the exact decision and receipt. Retry the same command. Keep the source moved. | Zero or one active copy during recovery, exactly one after successful completion. |
| Old source or destination backup restored | Start quarantined. Compare independent decisions, surviving receipts, deletion records and generations before opening access. Fence the previous deployment. Require operator reconciliation on missing or conflicting evidence. | A backup alone cannot grant execution or recreate deleted data. |
| Destination lost after commitment | Keep source read-only. Require owner and operator recovery with verified fencing of the previous target. | Never reactivate on a timeout, refund or manual status edit. |

**Limit.** Connected moves depend on cooperating installations. A personal administrator controls
data received locally. An optional offline export is a separate authorized copy without activation
authority. Import it paused and require an explicit local start. Exclude it from single-writer claims
and defer it until the connected path passes [verification](06-rollout-and-verification.md).
