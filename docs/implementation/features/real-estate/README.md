# A real estate workspace for C-Sweet

Product proposal · December 12, 2026 · US residential brokerage pilot

**Start with the ten minutes before the first appointment.** A solo agent or small team should be able to open C-Sweet, see who asked for help, decide which properties deserve more research, and leave for a showing knowing who owns every promise. By Friday, the broker should know which activities led to actual appointments.

[User stories and acceptance criteria](user-stories.md) · [Plugin design and delivery controls](plugin-design.md) · [Sample report](prospect-review-example.md) · [Document plugin](ProspectReview.csdt)

## What a working day could look like

**8 am, between appointments.** Alex opens Today on a phone. Jordan scanned a valuation postcard and requested a call this morning. Robin wants two tour times by text. A property with a match score of 94 has no verified contact. Jordan gets the first slot, Robin gets a draft pending checks, and the property goes to research. Alex sees the reasons without reading three chat threads.

**10 am, back at the office.** Sam compares a new RealtyLeads.AI record with an existing opportunity. Both point to the same property. Sam links supporting evidence, keeps Alex's promised follow-up and prevents a second letter. A different address has no reliable mailing destination. It stays out of the batch.

**Noon, campaign review.** Alex reviews one proof for a neighborhood market update. Of 120 candidate rows, 9 are duplicates, 4 are suppressed and 7 lack a verified destination. The remaining 100 pieces cost an illustrative $110 against a $125 cap. A QR code offers a pricing conversation. The review identifies the brokerage, exact audience, cost and response owner. Changing any of them requires another review.

**4 pm, listing and closing work.** A seller changed the asking price. C-Sweet holds scheduled copy with the old price and collects revised drafts for review. A buyer's inspection deadline is tomorrow. The coordinator shows the signed source, responsible person and missing confirmation. Alex decides how to advise the client.

**Friday, business review.** Two sources each generated 12 inquiries. Postcards led to three held consultations for $330, paid search to one for $240. That is $110 versus $240 per held consultation. Both channels signed one client, so paid search cost less per signing. Alex can inspect appointment evidence, no-shows and unattributed business before deciding on the next test. These fictional totals cover multiple campaigns. Four meetings alone cannot establish a winning channel.

## Three customer groups

| Customer | First job to solve | Evidence of value |
| --- | --- | --- |
| Solo listing or buyer's agent | Keep commitments from referrals, open houses, website inquiries and prospecting together between showings | Fewer overdue replies, more consultations held, less time reconstructing context |
| Team lead or managing broker | Allocate each opportunity once, supervise advertising and see uncovered deadlines | No duplicate contacts, named coverage, traceable decisions and actual spend |
| Investor or acquisitions team | Research a defined market, verify parties and evaluate a possible purchase | Fewer repeated checks and fewer unqualified offers brought to a decision |

Keep brokerage representation and principal buying distinct. A person can operate both businesses. Each gets its own sender, disclosures, credentials, records, restrictions and budget. A combined personal view may show permitted counts and due times with a business switch. It must never pool contact lists, imply rights to reuse data or approve across businesses.

Warm relationships belong in the first pilot. In its [2026 Member Profile summary](https://www.nar.realtor/news/economists-outlook/the-feature-sheet-2026-member-profile), NAR reports that the typical member attributed 28% of 2025 business to repeat clients and 22% to referrals from past clients. A promised spring check-in deserves a place beside today's new research.

## What exists and where the gaps are

These are observations from the local checkouts, including work in progress. They do not establish which releases are installed or what a live subscription returns.

| Starting point | Reuse | Missing for this experience |
| --- | --- | --- |
| `CSweet.Plugin.RealtyLeadsAI` 0.2.1 | Read-only inheritance lead search and ID lookup. Results can include a property ID, address, owner label, status, score and optional obituary-derived fields. | No general parcel query, comparables, verified ownership, owner mailing address, phone, email, consent or sending capability in this manifest. Confirm upstream rights and available tools before promising enrichment. |
| `CSweet.Agent.RealtyLeadsAI` 0.3.2 | `ResearchBrief`, `LeadResearchService` and `LeadBriefRenderer` create a bounded, de-duplicated research report with criteria, source IDs and missing values. | Saved searches, change tracking, evidence verification and a current report across sources. A bounded result cannot establish complete market coverage. |
| `CSweet.Agent.RealtyLeadsAI.Acquisitions` 0.1.2 | `PipelineBoard` tracks lead IDs including archived cards. `acquisitions.pipeline.summary.v1` supplies counts and IDs. `OutreachDrafter` saves a draft and can fall back to card data. | Personal cards and a buyer letter are a poor fit for a shared brokerage. The draft assumes purchase intent and a family transition. Give listing and buyer representation their own workflows. Never release cached drafts automatically. |
| [Marketing Studio](../marketing-studio.md) | Brand, creative review, manual placement reminders, selected social publishing, trackable links, QR codes, cost records and inbound contacts | Its owner workspace and order attribution need a permitted handoff to a team opportunity. Add appointment and closing outcomes, evidence of permission, print fulfillment, two-way messaging and actual ad spend reconciliation. |
| [Work management](../work-management/README.md), [Communications](../../native-communications-hub.md), Documents, Calendar and [Finance](../finance-books.md) | Assignments, internal discussion, document revisions, reminders and books | Customer conversation history, appointment evidence, listing permissions, contract milestones and deal-to-ledger links. A posted chat message does not prove a consumer received anything. |
| [Document tools](../document-tools.md) and `DashboardWidgets` | Business-scoped document views and native Overview ordering | Document cards work for a snapshot. The current Overview validates a fixed widget set. A live business page needs a reviewed read contract and a native renderer. |

## What counts as a quality prospect?

Keep **property evidence**, **a person's stated needs** and **permission for a specific interaction** separate. One property may have several interested parties. One person may be buying and selling simultaneously. Someone can ask for a tour before identifying a particular property.

| Queue | Evidence and ordering | What the human can do |
| --- | --- | --- |
| Respond | An inbound request or agreed next step, sorted by missed promise then requested window. Show source wording, owner, local time and current channel eligibility. | Review one response or record the outcome. If restricted, show the reason and a resolution task. |
| Research | An in-scope property or referral with a concrete question. Show provider, retrieved date, record age if known, identifier, match score, conflicting facts and missing evidence. | Verify a record, request an authorized lookup, link a duplicate, defer or dismiss. |
| Wait or exclude | Future preference, unresolved relationship, possible duplicate, wrong party, expired data rights or suppression | Show a due date or hold reason. An opt-out never becomes a timed reminder to try another channel. |

A score of 94 is a provider match score. It conveys neither a 94% likelihood of selling nor permission to call. Do not rank people by inferred hardship, protected traits, proxies, death dates or heir counts. Keep sensitive evidence restricted. Exclude it from ad audiences, generated copy and ordinary dashboard previews. Record outcomes such as wrong match, already represented, requested a later date, appointment held or no opportunity. Review errors by source before changing priorities.

**Two reports, two audiences.** The morning report covers new or changed records, promised follow-ups and exclusions with reasons. The property or client brief expands one item into dated source facts, unresolved claims, a relationship timeline, relevant documents and the next decision. A customer-facing update starts from explicitly approved facts and excludes private notes and third-party details.

## Which agents are worth creating?

| Responsibility | Recommendation | Handoff and limits |
| --- | --- | --- |
| Research | Reuse the Lead Research Analyst | Return the existing lead brief. Add a separate reviewed parcel tool when available. No contact authority. |
| Acquisitions | Keep the Acquisitions Manager for principal buyers | Continue its current pipeline and preserve existing work. Keep investor templates out of brokerage campaigns. |
| Follow-up | **First new role, Client Coordinator** | Propose the next task, flag conflicts, prepare reply drafts and summarize handoffs. A qualified teammate can do the same work through the public contract. Humans handle advice, relationship disputes and negotiations. |
| Advertising | Reuse the Chief Marketing Officer, Social Media Manager and available creative colleagues | Supply approved listing facts and brand context. Return a campaign proof and source plan. The broker approves audience, copy and spending separately. |
| Listing and transaction operations | Add a Transaction Coordinator after the first pilot if deadline work warrants it | Assemble a checklist from confirmed dates, flag missing signatures and request review. Never interpret disputed terms, execute contracts or change payment instructions. |
| Business review | Reuse Chief of Staff and finance support | Summarize authorized counts and reconcile actual costs and commissions. Link back to source evidence. |

Address validation, permissions, duplicate checks, sending, budget controls and receipt reconciliation belong in software. A new AI employee for each channel would complicate supervision without improving these guarantees.

## Proposed rollout

1. **Prove the morning review.** One brokerage, an agent and a backup. Combine an authorized analyst brief with manually entered inquiries and past-client commitments. Start with the sample below. Build a shared opportunity record and a read-only Today view with links into existing work. Record human outcomes. No provider sends.
2. **Prove one measurable campaign.** Add approvals and suppression before connecting one print provider. Start with a neutral mailer and attributable response page. Capture a requested callback, assign it once and reconcile the mailing receipt with actual cost. Keep paid placements manual.
3. **Prove two-way follow-up.** Add a single messaging provider with inbound opt-outs and a human call queue. Test limited automation for requested appointment reminders. Keep prerecorded and AI sales calling disabled. Integrate one existing CRM if the pilot needs it.
4. **Carry the relationship through closing.** Add licensed inventory, listing launch, tours, transaction milestones, client updates, commission reconciliation and repeat business. Expand advertising automation only after source and budget reconciliation work.

### Pilot scorecard

Run one baseline week using the team's current process, then two weeks with the review. Carry the same opportunities forward for 30- and 90-day outcome checks. These are suggested experiments, not measured results.

- **Daily usefulness.** Measure median minutes to plan the first three actions, promises missed per 100 due, and time to first human response within business hours. Count unanswered inquiries separately so a fast subset cannot hide them.
- **Quality.** Track verified in-scope records divided by reviewed records, duplicate rate, wrong-party reports and reasons for holds. Compare sources separately. Check a sample of deferred items for missed opportunities.
- **Business value.** Track unique inquiries, held consultations, signed engagements, closings and received commission by source cohort. Report actual spend per held consultation, show unknown costs as unknown and leave a zero denominator blank.
- **Release decision.** Continue if daily preparation time and overdue rates improve without losing eligible requests. A duplicate dispatch, ignored opt-out, unauthorized data exposure or spend above the approved cap stops expansion pending investigation.

Before adding providers, observe how the pilot agent handles their last five inquiries, which CRM or transaction system must stay authoritative, who can approve ads, and which jurisdiction, brokerage rules and data licenses apply. Choose the first connector from that evidence.

## Try the snapshot with synthetic data

On a build that includes [document tools](../document-tools.md), preview [ProspectReview.csdt](ProspectReview.csdt) under **Settings → Plugins → Install → Upload bundle**. In a test business, the reviewed sample contributes **Prospect cards** and **Call and research list**. Create a document of type `real-estate.prospect-review.v1`, use the raw [example Markdown](prospect-review-example.md) and switch views. Both read the same five H2 sections. Move the requested callback and compare the draft before saving.

This sample has no runtime, network, schedule, lead access or sending capability. Editing a card changes the report draft only. Keep the analyst's machine-readable artifact separate. A future report producer can create the same document type from authorized current records.
