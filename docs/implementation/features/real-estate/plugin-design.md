# Real estate dashboards and delivery controls

Design proposal · [Product](README.md) · [Stories](user-stories.md)

The only installable example here is [ProspectReview.csdt](ProspectReview.csdt). All proposed capability names, events, business records and dashboard layouts below are design sketches. No live connection is necessary to explore the sample.

## Start with two different kinds of view

**A saved briefing.** The sample uses [document tools](../document-tools.md). `DocumentToolCatalog` checks the declaration. `ArtifactDocumentService.ListViewsAsync` supplies installed views and `DocumentSections` partitions Markdown. The report can be reviewed, edited and compared over time. It deliberately uses its own document type. `LeadBriefRenderer.Brief` includes a machine-readable data block that `LeadBriefData.ParseLeads` consumes. Editing or moving sections in that source could damage the handoff. Generate a separate human report and retain the source revision.

**A live workspace.** Add a business-scoped page for current records through a generic native view host. A scheduled document is too stale for deciding whether to send a text. Every consequential action must consult the authoritative service again. Keep the current Overview order intact. Later, allow a small summary link from Overview via a separately versioned extension point.

| Proposed view | First thing visible | Drill-down and decision | Stories |
| --- | --- | --- | --- |
| Today | Overdue promises, requested windows, pending approvals and transaction deadlines in local time | Inspect reason, owner and evidence. Open the permitted task, calendar entry or review. | RE-01, RE-05, RE-07, RE-08, RE-15 |
| Prospects | People awaiting replies, properties needing research, review conflicts and holds | Inspect party relationships, provenance, changed fields, permissions and next verification. Save a separate brief. | RE-02–06, RE-17, RE-18, RE-23 |
| Campaigns | Proof, exclusions, approved cap, estimated and actual costs, pauses and unknown deliveries | Inspect an exact batch, check a receipt or open Marketing Studio. | RE-09–11, RE-13–16 |
| Clients and deals | Upcoming tours, current listing facts, signatures, deadlines and responsible teammates | Open a confirmed appointment, source clause or client-safe update. | RE-19–22 |
| Business review | Source cohorts from inquiry to held consultation, signed business, closing and received commission | Inspect underlying evidence, unknown sources and cost exceptions. Record the next experiment. | RE-12, RE-22 |

Show when the data was last checked. Distinguish empty, partial, stale, unavailable and access denied. Hide details on loss of access. A user who can read aggregate costs may lack permission to see the clients behind them.

## Keep Headquarters generic

1. **Install.** Extend the reviewed UI contribution contract with a versioned business view. `PluginManifest.Ui` and `PluginUiContribution` already carry ID, kind, title and capability. `AgentImportPreviewService` checks declared capabilities and `PluginSetupService` handles setup flows. None of those alone renders an arbitrary dashboard. `DashboardWidgets.IsValid` currently requires the fixed native set. Avoid appending an unknown widget key.
2. **Discover.** Add an authorized list of available views for the selected business. Resolve contributions from the active approved installation, digest, grants and viewer permissions. Keep an installation's view ID stable across compatible revisions. Use the normal review and staged upgrade flow. An incompatible host must reject unsupported declarations clearly.
3. **Render.** Headquarters supplies accessible list, table, metric and detail components. A bounded typed response supplies plain labels, timestamps, values and opaque resource references. No plugin HTML, JavaScript, arbitrary links, SQL, secrets or client-side authorization. Only host-recognized links open permitted resources. Start with one paged list and one detail panel.
4. **Act.** A view can open a native review. A separate authorized command handles assignment, approval or delivery. Enforce the business, viewer, resource, expected revision and grant again at every read and mutation. The viewer cannot inherit a service's broader privileges.
5. **Recover.** Disabling a view removes navigation and cached data. Keep underlying records, restrictions and history. A connector pause prevents new sends. Reconcile in-flight jobs independently of whether their dashboard is installed.

### Example of a proposed declaration

This fragment illustrates a future entry in `PluginManifest.Ui` on a separate workspace provider. It does not extend the current reviewed remote MCP plugin or the `.csdt` format. The provider would also declare the named read capability and closed request and response schemas.

```json
{
  "kind": "business-view.v1",
  "id": "real-estate.today",
  "title": "Today",
  "capability": "real-estate.today.read.v1"
}
```

The host supplies business and caller from the session. Accept a bounded page size, supported queue and opaque cursor. Validate cursors against the active scope, filters and revision. An example reduced response follows.

```json
{
  "asOf": "2026-12-14T14:00:00Z",
  "revision": 17,
  "layout": "list",
  "rows": [
    {
      "id": "op-17",
      "title": "Requested callback",
      "detail": "One conversation about a spring sale",
      "dueAt": "2026-12-14T14:45:00Z",
      "target": { "kind": "work-item", "id": "work-42" }
    }
  ],
  "nextCursor": null
}
```

All identifiers above are illustrative. Validate lengths, item count, schema version and allowed target kinds. Return only permitted rows and fields, including for search, counts, exports and drill-downs. Limit a first page to 25 rows and surface incomplete results. An event such as `com.example.opportunity.changed.v1` invalidates the page. On reconnect, read a bounded list of current changes or refresh the first page after cursor expiry. Never let a wake event grant access or trigger a send by itself.

## Divide ownership by capability

| Provider or service | Responsibility | Boundary |
| --- | --- | --- |
| RealtyLeads.AI reviewed remote MCP | Existing `realtyleads.inheritance.search.v1` and `realtyleads.inheritance.lookup.v1`. Seek an additional reviewed parcel lookup by jurisdiction and parcel ID, with field rights and source dates. | A provider property ID is not automatically a county parcel number. Confirm schema, address semantics, update cadence, coverage, costs and permitted use with the provider. Keep separate grants for enrichment. |
| Research consumer | The authorized analyst produces `realtyleads.lead-brief.v1` and callers with appropriate grants may use its typed research capabilities. | `AccountVault.GrantAsync` replaces the prior consumer on that connection. Use the permitted brief for handoff. If a manager requires direct refresh, authorize a separate supported binding or route through an authorized research capability. Never silently rebind. |
| Real estate workspace service or approved CRM adapter | Maintain scoped observations, relationships, opportunities, owners and outcomes. Publish read models and commands through reviewed contracts. | Pick one authoritative writer per field. Agent personal boards remain intact. Link existing cards once by scoped source ID and preserve terminal records. Never scrape card titles into the new shared record as authoritative state. |
| Marketing Studio and response intake | Keep creative, proof, source link and campaign identity. Add an authorized current-state read and change notification for intake, with durable handoff receipts. | `CampaignStudioService.Reports` presents recent contacts to its owner and caps its lead query at 200. A dashboard scrape can miss records. Do not grant a whole team access to an owner's private contacts. Honor removal and retention on derived copies. |
| Outreach service and separate channel connectors | Validate destinations, enforce permissions, reserve approved spend, submit jobs, receive replies and reconcile receipts. | Separate read, draft, authorize and submit grants. A provider receives only the minimum required fields. Identity, routing and credentials stay in the broker. |
| Calendar, work, documents and finance | Keep actual meetings, assigned work, reviewed revisions and ledger entries in their owning systems. | Store scoped references and receipts. Link a closing to a posted entry once. Avoid treating an appointment as a store order. |

The first read model can be constructed from an explicitly selected, accessible brief plus manually recorded commitments. A general MLS feed, automatic contact discovery and team-wide CRM synchronization can wait. If the source license or business mapping is uncertain, restrict the pilot to synthetic data.

### Records that must survive an upgrade

- **Observation and property.** Scope by business, provider account and external lead ID. Record source revision, retrieval time and permitted evidence. Keep property identifiers scoped to their issuing jurisdiction or provider. Preserve multiple observations per property.
- **Person and relationship.** A separate party can be a buyer, co-owner, authorized representative or referrer. Record assertion, verification source, dates and unresolved conflicts. Restrict contact endpoints. A match on address or surname only proposes a link.
- **Opportunity and commitment.** Store purpose, stage, accountable member, promised next action, due time, source and revision. Distinguish seller consultation, buyer search and principal purchase. Link one current work item per commitment. Keep terminal history and explicit reopening decisions.
- **Permission and suppression.** Bind the responsible sender, endpoint, channel, purpose, disclosure version, evidence, time, expiry, jurisdiction and revocation. Preserve the narrowest applicable scope for permission and the full requested scope for refusals. Apply a reviewed retention schedule and minimize the restriction record after deletion. A new model summary cannot reinstate permission.
- **Campaign, delivery and response.** Store proof digest, audience snapshot, quote, approval, per-recipient job, provider reference, events, actual charge and reply. Use an opaque campaign code without personal details. Keep raw private fields out of notifications, model prompts, analytics and logs.

## Worked mailing

Fictional addressed campaign for brokerage services. The list comes from a separately authorized source. Each exclusion below applies to the remaining rows in order, so every input is counted once.

| Review step | Removed | Remaining |
| --- | ---: | ---: |
| Candidate rows | 0 | 120 |
| Duplicate intended mail pieces | 9 | 111 |
| Mailing restrictions | 4 | 107 |
| Missing or unverified mailing destination | 7 | 100 |

At an illustrative all-in quote of $1.10 per piece, reserve $110 only after the authorized review. A $125 cap leaves $15. A $100 cap blocks the batch. The approval binds the exact proof, recipient set, sender, channel, quote, account, schedule, campaign revision and expiry. A new exclusion stops the affected job and holds any changed remainder for review. Never substitute a recipient to fill a quota.

**Example copy for review** — “Thinking about a move this spring? Oakline Realty can walk you through recent local sales and the steps involved in listing a home. Scan to request a conversation at a time you choose.” Add verified sender details and locally required disclosures before release. Keep the invitation neutral. Never mention an inferred death, financial problem or family relationship.

A route mailing is a different product. [USPS Every Door Direct Mail](https://www.usps.com/business/every-door-direct-mail.htm) describes route selection and a 200-piece minimum for EDDM Retail. The 100 addressed pieces above are outside that example. Use a fresh route quote and review coverage for housing advertising and applicable exclusions.

### Dispatch and recovery

1. Separate a draft, human approval, queued job, provider acceptance, delivery evidence, reply and held appointment. Display “unknown” when evidence stops. Approval to save or publish a document cannot send a private message.
2. Commit each local state transition with its notification outbox entry. Use an expiring claim and a stable idempotency key per business, approved batch, intended piece or recipient and channel. Reserve the budget atomically and prevent competing claims from exceeding the cap.
3. Recheck current authorization, endpoint, consent, restrictions, quiet hours, frequency, expiry, sender, content and spend before release. A pause or denial cancels pending work where possible. Flag irreversible submissions for reconciliation.
4. Authenticate inbound events and deduplicate by provider account and event ID. Apply refusals immediately even if older delivery events arrive later. Replies pause pending follow-ups. Never let a stale receipt reopen a conversation.
5. On a timeout after submission, look up the stable provider reference. If the outcome cannot be proven, hold for a human to check the account. Do not resubmit blindly. Reconcile charges against receipts, release unused reservations and escalate exceptions to a named owner.

## US outreach review before enabling providers

These are conservative product defaults for a US pilot. Applicability depends on jurisdiction, purpose, technology, seller and recipient. Have the brokerage and qualified counsel confirm the policy, provider rules, local advertising and licensing requirements, retention and data rights before live use.

| Channel | Proposed control and basis |
| --- | --- |
| Live telephone | Limit the pilot to requested human callbacks. Check applicable national, state and internal do-not-call lists, time windows and caller identification. Include registry freshness for covered calls. See the [FTC Telemarketing Sales Rule guide](https://www.ftc.gov/business-guidance/resources/complying-telemarketing-sales-rule). |
| Text and automatic calling | Require documented channel and purpose permission for automated texts, including prior express written consent where required for telemarketing. Honor revocation promptly. Keep synthetic sales calling disabled. See [47 CFR 64.1200](https://www.law.cornell.edu/cfr/text/47/64.1200) and the [FCC ruling on AI-generated voices](https://docs.fcc.gov/public/attachments/FCC-24-17A1_Rcd.pdf). |
| Commercial email | Use accurate identity and subject, required advertising identification, postal address and working opt-out. Apply suppression across providers. See the [FTC CAN-SPAM guide](https://www.ftc.gov/business-guidance/resources/can-spam-act-compliance-guide-business). |
| Housing advertising | Review creative, audience, lead ranking, geographic choices, exclusions and delivery for discriminatory treatment. Disable sensitive targeting, proxies and unreviewed audience expansion. See [42 USC 3604](https://uscode.house.gov/us/usc/119-136/t42/s3604/) and the [DOJ housing ad delivery settlement](https://www.justice.gov/usao-sdny/pr/united-states-attorney-resolves-groundbreaking-suit-against-meta-platforms-inc-formerly). |

## First implementation tests

Follow the [agent testing guide](../../agent-testing-framework.md) for future agent handoffs. These are proposed tests, not executed results.

- Dispatch the analyst's real brief into the coordinator's public callback in `AgentTestHost` with `Category=AgentHarness`. Recreate the host over retained state and replay. Check one opportunity per intended identity, one owner, one next task and no outbound job. Preserve an archived acquisition. If execution is assigned, verify the intended worker's lease.
- Exercise natural-language request classification and draft suitability through the production prompt with live inference and fictional fixtures. Separately script malformed replies, conflicting facts, absent consent and provider failure. Validate the actual action and preserve the original research evidence.
- Test two businesses, revoked access, stale cursors, zero rows versus denied and tool removal. Confirm no stale private preview or unintended grant transfer. Compare the native dashboard order before and after installation.
- Replay a duplicate mail acceptance after a restart, a timeout with no receipt and two competing budget reservations. Verify provider effect identity and spend. Deliver a text opt-out between approval and dispatch, then replay the old wake. Expect zero sends and one durable restriction.
- Replay a campaign response through booking, reschedule, no-show and confirmed attendance. Only the held appointment enters the cost denominator. Test one closing with two source touches, one primary attribution and one posted commission.
