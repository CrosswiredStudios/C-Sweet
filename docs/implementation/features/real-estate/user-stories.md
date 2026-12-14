# Real estate user stories

[Product proposal](README.md) · [Plugin design](plugin-design.md)

Each story describes a proposed outcome. Release groups establish a suggested order. A later group can be piloted manually while earlier software is being tested. “Agent” here means a human real estate professional. The Client Coordinator is an optional AI colleague.

## 1 · A morning review the team trusts

**RE-01 · Separate businesses.** As an agent who also buys property, I want to switch between brokerage and acquisitions so that I never approach a client under the wrong identity.

- Switching clears the current selection, draft audience and sender. A deep link to another business rechecks access. Unauthorized records, including counts, stay hidden. Drafts remain in the originating business.
- When only the analyst has a RealtyLeads.AI connection, the manager can work from a permitted brief. The screen names any unavailable refresh and the person who can restore access.

**RE-02 · Save a market brief.** As a listing agent, I want to repeat a defined research request so I can focus on changes since my last review.

- Start with `research-brief.v1 state=TX county="Travis" minScore=70 limit=10`. Preserve the actual filters, retrieval time, provider IDs, missing fields and duplicate count. Link to the source brief.
- A repeat marks new, changed and already reviewed rows. A capped result says coverage is limited. An omitted row stays open. An empty result, denied access and a failed read have different states. No silent expansion of geography.

**RE-03 · Capture an inbound request.** As the person covering an open house, I want to record what each visitor asked for so the next person can follow through.

- Accept a manual note or a permitted handoff from a form. Retain the source, request, time zone, preferred channel, applicable disclosure and evidence. A tour request creates one opportunity and one follow-up even if the intake is replayed.
- A form submission without permission for promotional messages stays out of marketing. A QR visit without a submission remains anonymous.

**RE-04 · Understand the parties.** As a researcher, I want separate property and person records so a shared address never turns into an assumed identity.

- Two distinct lead IDs for one property remain traceable. Two owners can have different contact preferences. A buyer without a property can still request help.
- Show possible links with evidence and allow a reviewed merge or split with history. Neither action silently extends consent. Reimporting a closed record creates no new task.

**RE-05 · Choose my next three actions.** As an agent between showings, I want a short phone-friendly list so urgent promises stay visible.

- For the [sample report](prospect-review-example.md), show Jordan's requested call and Robin's requested scheduling reply ahead of two research checks. Keep Casey out of today's contact list. Show assignee, reason, local due time, last touch, restrictions and source on each item.
- Completing, deferring with a reason, or handing off updates the shared queue. A stale edit reloads the current owner and decision. Never mark a drafted response as a conversation.

**RE-06 · Prepare a property or client report.** As an agent preparing for a consultation, I want an evidence-backed brief so I know what to ask and what I can safely share.

- Separate verified facts, provider assertions, client statements and open questions. Include relevant property links, source dates, conflicts, prior commitments and next action. A missing valuation or unknown owner stays unknown.
- Generate a separate client preview from approved fields only. No internal scores, private family information, unrelated parties or unlicensed photos. The human chooses if and how to share.

**RE-07 · Cover absences.** As a team lead, I want an explicit handoff when someone is unavailable so a client gets one accountable contact.

- A proposed transfer retains the original assignee until accepted or deliberately reassigned. Show uncovered requests after the team's configured response window. Competing claims yield one owner.
- An offline coordinator can resume with the same task and history. A backup sees only assigned records. A manager can see overdue counts without reading every private message.

**RE-08 · Close the loop.** As an agent returning a call, I want to log a result in one step so the next action reflects what actually happened.

- Distinguish unreachable, wrong party, do not contact, later, consultation booked and no opportunity. Record the owner, time and evidence. Suppression is immediate. A no-answer does not trigger a different channel.
- A scheduled consultation needs confirmation, time zone and one calendar reference. A reschedule changes that appointment. Mark held or no-show separately. Only a held appointment counts toward acquisition cost.

## 2 · One campaign from proof to appointment

**RE-09 · Build an addressed mailing.** As a listing agent, I want a neutral neighborhood market update with a clear offer so homeowners can request a pricing conversation.

- Use a permitted list and verified mailing destinations. The property address alone is insufficient. See one proof, sender, disclosures, exact audience, selected variant, exclusions by reason, response link, expiry and all-in quote.
- For the [sample batch](plugin-design.md#worked-mailing), 120 inputs reconcile to 100 pieces and $110. At a $100 cap, release is blocked. Removing records changes the proof. Approval of the document alone cannot buy postage.

**RE-10 · Compare postal approaches.** As a broker, I want to compare a named mailing with a whole-route campaign so I can reach a neighborhood without assembling a list of individuals.

- The route option shows coverage, route eligibility, current quote, campaign-specific code and preparation steps. It makes no claims about who lives there. Advertising gets a housing review.
- If an applicable exclusion cannot be honored for a route, block that route. Record actual acceptance and undeliverable mail separately. A returned addressed piece holds future mail pending correction.

**RE-11 · Launch and adjust advertising.** As a listing agent, I want to approve a coherent campaign across a flyer, social post, landing page and paid ad so all channels show the same authorized facts.

- Check listing authorization, photo rights, brokerage attribution, required disclosures, audience, housing category, spend cap and expiry. A new price, withdrawn listing or revoked image holds pending versions and flags already-live placements for correction.
- Generate a distinct link or code per source and variant. Unsupported placements create a manual task. Require a provider receipt or documented manual evidence to call a placement live. A budget reservation alone cannot launch an ad.

**RE-12 · Measure business outcomes.** As a broker, I want a Friday report by campaign and source so I can decide what to repeat.

- Count unique opportunities, appointments booked and held, signed clients, closings, posted commission and actual costs for a consistent cohort. Keep unknown source visible. A second click or reschedule creates no extra conversion.
- Show the calculation, attribution choice and underlying records. At $330 for three held meetings, display $110 per meeting. With none held, show “No held meetings.” Missing spend is unknown. Let me record a decision without automatically changing spend.

## 3 · Manage conversations without losing control

**RE-13 · Respond by text.** As an agent, I want a short draft tied to the person's request so I can offer times while I am away from my desk.

- A supported scheduling request with valid evidence can produce a draft containing available slots. Recheck availability, sender, applicable permission, local time and suppressions before dispatch.
- A number from enrichment alone offers no send action. A reply arriving before release pauses the old draft. One accepted provider request, one receipt and one thread entry survive retries.
- Once a confirmed tour has separate reminder permission and an approved reminder policy, schedule one text in the agreed window. A reschedule replaces the pending job. Cancellation, a reply or revoked permission stops it. Never append promotional copy to the reminder.

**RE-14 · Respect a change of mind.** As a prospective client, I want “stop texting me” or “do not contact me again” to reach the entire responsible team without repeating it.

- Process configured opt-out keywords, free-text objections, verbal requests and wrong numbers. Pause ambiguous cases for human resolution. A universal refusal stops all promotional channels for that sender. Never switch channels to circumvent a refusal.
- Invalidate pending jobs in scope, record in-flight exceptions and retain a minimal restriction under the approved retention policy. Reimports, merges and provider changes cannot silently restart outreach.

**RE-15 · Work a human call list.** As a team member, I want a list of eligible callbacks with context so I can spend my time talking with people who requested it.

- Show requested window, reason, identity check, latest outcome and whether applicable calling checks passed. Unknown location, unavailable screening or a recent refusal holds dialing. Recheck when the person presses Call.
- Automate scheduling, preparation and reminders. The agent places and conducts the call. Disable recording, prerecorded pitches and synthetic sales voices. Capture a factual recap for review and the next agreed action.

**RE-16 · Nurture a relationship.** As an agent, I want to remember a client's preferred timing so I remain helpful without over-contacting them.

- “Check back in March” creates a private dated task. It permits no immediate marketing and does not subscribe the client to a newsletter. Review preferences again when due.
- For approved email updates, preview the sender, unsubscribe path and frequency across campaigns. A new reply or appointment pauses competing sequences. A past client's introduction does not transfer their permission to the referred person.

**RE-17 · Keep my existing CRM.** As an agent with an established client database, I want C-Sweet to reflect decisions there so I do not update two unrelated pipelines.

- Select an authoritative system per field. Preview a dry run with conflicts, holds and proposed links. A reviewed sync preserves external IDs, origin and revision. Replaying our own update creates no new interaction.
- Restrictions take precedence over a stale positive preference. Disconnection reveals the last successful sync and holds actions that depend on current evidence. Support manual review without a connector.

## 4 · Serve clients through closing and beyond

**RE-18 · Prepare a listing appointment.** As a seller's agent, I want a reviewable comparison of recent sales so I can explain pricing choices.

- Show licensed comparable records with dates, distance, status, property differences and source permissions. Explain inclusion and missing data. Without authorized comparable sales, produce questions and a research task. The agent chooses any price recommendation.

**RE-19 · Organize a buyer tour.** As a buyer's agent, I want to match a client's stated property requirements and availability so I can propose a feasible itinerary.

- Record the buyer's own requirements, budget and must-haves. Show objective property matches, conflicts, travel buffers and access confirmations. Exclude demographic steering and private showing instructions from client copies.
- A cancellation updates the appropriate stop and holds affected reminders. Store feedback on each property and return a revised shortlist for the buyer's review.

**RE-20 · Report to the seller.** As a listing agent, I want a weekly update with evidence so the seller knows what happened and what needs a decision.

- Distinguish published activity, inquiries, confirmed tours, anonymized feedback and offers. Include next dates and decision options. Suppress private identities and third-party terms. Review before sharing. No automatic price or listing changes.

**RE-21 · Protect a transaction deadline.** As a transaction coordinator, I want obligations anchored to the signed version so amendments cannot silently invalidate the calendar.

- Each proposed milestone links to the source revision and clause, time zone, responsible person and confirmation. Missing or ambiguous dates go to the agent. A signed amendment flags affected dates for renewed confirmation and replaces stale reminders once.
- Escalate overdue items with the evidence needed to act. Humans direct offers, negotiations, legal interpretation, signatures and fund transfers. A changed payment instruction never triggers a payment.

**RE-22 · Reconcile a closing.** As a broker, I want the closing tied to its original source so I can compare net business contribution across channels.

- Record confirmed closing, gross commission, splits, referral costs, receipts and approved expenses separately. A forecast stays out of received income. Link one finance entry per external transaction and reconcile corrections.
- Close active sequences and check for an optional service follow-up or review request under current preferences. Preserve referral attribution without exposing the client's file.

**RE-23 · Evaluate a purchase as a principal.** As an investor, I want a separate acquisitions review so an exploratory purchase never becomes a brokerage solicitation by mistake.

- Retain the manager's lead ID, stage, brief and archived outcomes. Show independently sourced estimates and assumptions separately. A person approves any offer and disclosures.
- A role conflict or uncertain authority pauses outreach for broker review. A decision in the investor business cannot contact or enroll someone in the brokerage business.
