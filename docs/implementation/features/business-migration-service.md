# Business Migration Service

**Review draft · Proposed companion to [Get Started on shared Headquarters](shared-headquarters-and-business-portability.md)**

The [migration implementation plan](../shared-headquarters/05-business-migration.md) maps this
contract to source and destination records, transactions, import adapters and recovery cases.

An owner leaving the Free Enterprise should open their new Headquarters at the decision they left
pending. Move one business, including its permitted history, without moving another customer's data
or starting work twice. This is a proposed Headquarters service, distinct from a
[whole installation migration](../../features/hosted-platform/08-hosting-and-migration.md) and
`AgentMemoryTransferService`, which handles knowledge handoffs between employees.

## Ownership and trust

| Participant | Responsibility |
|---|---|
| Source Headquarters | Verify the owner, authorize the selected business, hold the authoritative move record, freeze work and release a scoped snapshot. Only the source can authorize cutover. |
| Destination Headquarters | Verify the local administrator, accept the pairing, pull and validate the package, stage a new business and return a durable activation receipt. |
| Market and Hosting | For a managed destination, verify the order, buyer, deployment identity and readiness through [existing fulfillment](../../features/hosted-platform/12-marketplace-hosted-purchase.md). Show status and a link. Keep customer data in Headquarters. |
| Owner | Confirm the business and destination, review omissions, choose local setup and approve any new grants. Only authorized people can initiate or approve a migration. Agents cannot invoke it. |

### Establish the destination before sending data

- **Managed upgrade.** Bind the source owner’s verified issuer and subject to the paid order, deployment
  and reserved buyer. Use the authenticated readiness result from Hosting and verify the destination's
  installation identity. An order number, browser redirect or URL alone grants nothing. Recheck that
  the order is still eligible before cutover.
- **Owner-operated Headquarters.** In the destination's Add Business screen choose **Move from Free
  Enterprise**. A signed-in local administrator starts an outbound pairing with the first-party service.
  Show a short-lived matching code on both ends. The owner signs into the Free Enterprise, selects
  their business and confirms the destination identity. Require explicit acceptance by the destination
  administrator. Bind the request to both sessions and the authenticated installation identity. A code
  only correlates the two approvals. Limit attempts, expire unused pairings and reject reuse or substitution.
  The personal installation needs no public inbound port, paid order or permanent account link.
- **Both.** Require recent authentication at each approval. Show the source business, destination name
  and installation identifier, target owner, accessible content and exclusions. Explain that the
  destination administrator will control the imported data. Reauthorize before releasing any bytes and
  before activation. Invalidate the operation on a change of destination, owner or authority. After a
  cutover decision, keep execution fenced while reconciling any dispute. Never redirect data to an
  address provided by a caller. Encrypt transfers and staging using platform-managed transport and
  storage protection. Restrict temporary object access to the intended transfer and destination,
  expire abandoned uploads and audit downloads without recording links, credentials or private content.

## Service contract

Proposed symbols below describe responsibilities. Implement them in the existing Headquarters release.
Keep UI and Market clients on the public contract. No direct access to another installation's database.

| Proposed operation | Required behavior |
|---|---|
| `IBusinessMigrationService.PrepareAsync` | Resolve source membership, mode, destination and required versions. Return a stable transfer ID, authorized inventory counts, omissions and blockers. The plan grants no export authority. |
| `ApproveAsync` and `StartAsync` | Bind both confirmations to the exact plan revision. Serialize moves per business. Queue one durable operation. A stale approval or mismatched retry cannot change the target. |
| `GetStatusAsync` | Authorize every read. Return phase, progress, last confirmed step, safe reason, who can act and permitted recovery actions. Source and destination see only their side's authorized references. |
| `CancelAsync` and `RetryAsync` | Enforce the state transitions below. Retry the same operation and effect keys within bounded limits. Return an actionable owner decision when automatic recovery is exhausted. |
| `BusinessMigrationWorker` and destination importer | Transfer verified chunks by authenticated pull, stage, acknowledge, activate and reconcile. Service grants are limited to one transfer, direction, destination, revision, operation and lifetime. |

Store a revisioned move record keyed by source installation, business and transfer ID. Include mode,
destination installation and owner mapping, order reference when applicable, approval and policy
revisions, source execution generation, manifest digest, stage receipt, cutover decision, activation
receipt and deadlines. Record audit identities and counts without package bodies or secrets.

Use one active move per source business and a unique import per source installation and transfer ID
at the destination. Bind idempotency keys to caller and request content. On identical retries return
the retained result. Reject changed content. Commit each state change and notification outbox record
in one local transaction. Treat events as wake hints. Use bounded discovery and current-state reads
after restart or missed delivery. Never require both databases to commit simultaneously.

**Restore protection.** Before releasing activation authority, durably record the source decision and
execution generation in a recovery journal outside the source backup set. Publish from the committed
outbox only after the journal confirms that exact decision. A crash between commitment and publication
leaves both sides paused. Recover by completing publication from the same record. After restoring an
older backup, keep admission closed until the journal, destination receipts and deletion records agree.
If the journal is unavailable, require reconciliation before restarting work.

## Package contract

| Include after authorization | Recreate or exclude |
|---|---|
| Versioned manifest, transfer ID, source identity, snapshot revision, inventory, content digests and required package versions | No database dump, executable code, SQL or arbitrary archive paths |
| Business profile, roles, reporting lines, employee references and portable preferences | Bind the destination owner explicitly. Reissue local IDs, grants, provider choices and pool assignment under destination policy. |
| Authorized conversations, documents, attachments, exact revisions, decisions and provenance | Exclude unrelated private conversations, host diagnostics, bearer links, account credentials and Office enrollment material. |
| Projects, work, pending questions, completed-effect references and typed continuation checkpoints | Never replay source outbox entries, live leases, approvals to spend, broker sessions, runtime snapshots or arbitrary agent state. |
| Eligible memory with audience, lineage, revision and suppression metadata | Exclude caches, raw indexes, erased material and any memory whose contributors or audience cannot be verified. Rebuild authorized indexes locally. |

Start with single-human-owner planning businesses. Preflight every included record and all references
against that one business and export authority. A user who owns two businesses exports only the selected
one. A destination administrator can inspect downloaded bytes, so package only content the exporting
principal may receive and move. Defer multi-human private histories until audience mapping and consent
are defined. Report omissions and block transfer if required context cannot be preserved safely.

Use a versioned, validated agent checkpoint contract for the smallest state needed to resume. Require
approved compatible packages and migration support for their checkpoint schema. Track source-to-destination
IDs for employees, users, relationships, work and documents. Rewrite memory partitions and references
through the same map. Recheck audience access and retained source restrictions before indexing.
An unmappable private relationship must never become organization memory. Keep blocked imports inert.

### Import defenses

- Export only explicitly supported record types and fields. Resolve the complete reference graph inside
  the authorized business snapshot. Reject foreign records, foreign blob references and ambiguous
  identities even if the exporter is entitled to both businesses. Inspect nested state, rich text links
  and references inside checkpoint payloads. Refuse opaque state whose audience cannot be established.
- Verify authenticated origin, destination binding, schema and content integrity before import. Limit
  file count, compressed and expanded sizes and storage use. Reject path traversal, links, duplicate
  paths, nested archives, active content and undeclared entries. Use isolated temporary storage and
  normal attachment validation. See [OWASP file upload guidance](https://cheatsheetseries.owasp.org/cheatsheets/File_Upload_Cheat_Sheet.html).
- Stage outside live discovery. Bypass ordinary onboarding side effects such as suggesting a second
  Chief, sending welcomes or scheduling reviews. Enforce ordinary ownership, validation and audit
  rules. Never overwrite a business selected by name, change existing agent defaults, enable credentials
  or apply a package's requested privileges automatically. Resolve dependencies through approved
  releases and Installed Agents. A missing package or unsupported checkpoint blocks continuation.

## Transfer states and recovery

| Durable state | Action and next evidence |
|---|---|
| `Preparing` | Keep the source live. Check destination identity, supported schemas, approved package versions, quota, local ownership and dependencies. Surface missing model or Office setup before downtime. Refresh approvals if the reviewed scope changes. |
| `Freezing` | After both approvals, advance the business execution generation. Block new edits, hires, leases, transfers and agent wakeups for this business. Drain admitted writers, reconcile provider effects, fence old sessions and confirm Office teardown. Other businesses keep running. |
| `Frozen` | Snapshot data, artifacts, eligible memory and checkpoint revisions at one consistent boundary. Record a manifest and recheck deletion, suppression and ownership before release. Resume interrupted downloads against that exact snapshot. |
| `Staged` | The destination records a paused business, ID mappings and verified inventory. Compare counts, revisions, digests and pending work. Rebuild memory indexes only from permitted records. Return a receipt bound to the target, snapshot and transfer. No execution or live notifications yet. |
| `Committed` | The source verifies the receipt and current authority, then atomically records an irreversible cutover decision, read-only source and a pending activation outbox entry. Apply the restore protection above before publishing. Stale generations cannot claim work. Automatic unfreeze is forbidden. |
| `Active` | The destination checks the committed decision, exact snapshot and current local policy. In one transaction make the business visible, record acceptance once and enqueue one continuation for the pending decision. Keep work requiring missing grants or capacity paused. Return the same receipt on duplicate delivery. |
| `Complete` | The source records the matching receipt and redirects the owner. Retain the source read-only for the disclosed recovery period, expire temporary artifacts and use the [business deletion lifecycle](business-deletion.md) for cleanup. Keep sufficient control records to prevent replay or resurrection after restore. |

**Before commitment**, cancellation wins only through a revision-checked transition that prevents
commitment. Revoke transfer access, discard or quarantine the staged copy and reconcile any uncertain
actions. Resume the original business with fresh authority once safe. A missing destination cannot
activate an uncommitted snapshot. Never restore old leases.

**After commitment**, a lost response, expired grant, offline destination or stale database restore
requires reconciliation against the recorded decision. Resend the same authorization to the same
destination when still eligible. Recover a missing response by querying its receipt. Keep the source
read-only. Escalate conflicting receipts or loss of the destination to the owner and an authorized
operator. Require verified fencing of the old destination before any exceptional reactivation.
No timeout, refund or rollback can implicitly create a second active owner.

**Privacy changes during transfer.** Prioritize deletion, hold and revocation requests over ordinary
progress. Before commitment, invalidate a stale snapshot and prevent its activation. After commitment,
route the request to the authoritative destination and handle source remnants independently. Record
the limits of control over data already released to owner-operated systems.

**Offline export.** A download is a separate copy operation. Apply the same source authorization,
inventory, integrity and import checks. Bind the export to the authorized downloader and copy mode
instead of a connected installation. Resume the source after taking the snapshot. Import paused
and require a local owner decision before starting any work. No cutover authorization is included.
An offline export cannot guarantee single execution across independent installations. The owner can
archive the original separately.

## Required migration tests

Run each connected case against a paid destination and an owner-operated installation with unrelated
business C already present where supported. On the source, A moves while B uses the same agent pool.
The single-active-business check applies to cooperating Headquarters services. An administrator with
control of a personal installation can make independent copies of data released to that installation.

1. Verify owner and destination mismatch, revoked membership, stale approvals and changed orders are
   denied. Before authorization, the proposed destination receives no content or private inventory.
2. Reject a package containing B's attachment, mixed memory lineage or an unmapped relationship. Reject
   unsupported schemas and corrupt or oversized packages. Assert no live rows, jobs or notifications
   from staging. C's existing configuration, membership and files are unchanged.
3. Interrupt each transition with a fresh host over retained state. Race cancel against commitment,
   interrupt journal publication, drop the activation receipt and redeliver every event. Assert at most
   one writable business across both systems, one receipt on success and none on abort. Restore the
   source to before commitment and prove that a missing journal or conflicting receipt stops execution.
4. Transfer an approved pitch and a pending staffing request. Verify mapped identities, authorized memory,
   document revision, previous decisions and pending action. Confirm no new welcome, duplicate hire,
   charge, source lease or replayed model call. Approve the next action locally and observe one accepted
   effect and the assigned employee's lease. Check B's work continues throughout.
5. Verify offline import cannot consume a connected move's authorization. Test deletion, suppression,
   expiration and retention while the destination is unavailable. Record results separately from
   [the shared Headquarters isolation matrix](shared-headquarters-and-business-portability.md#required-isolation-matrix).
