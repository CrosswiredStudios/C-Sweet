# Finance UX proposal

**Design goal.** A business owner should be able to answer “Who will bill me?”, “How much can this work spend?” and “What happens if I say yes?” on the screen where they decide. Keep Finance inside the existing business. Open the same decision from Overview, Communications, a waiting task, or Approvals. Each entry point reads the same underlying record. [Existing Command Center](../../../src/CSweet.UI/Pages/CommandCenter.razor) · [Native communications](../native-communications-hub.md)

## First spend with or without a CFO

1. **On day one** the Overview Finance widget reads **Paid spending is off · $0 approved**. Secondary action **Set up a budget** is always available. Quietly record eligible local usage. Do not interrupt initial setup to hire a CFO or enter bank details.
2. **At the first paid need** the task remains visible in its original project. A single attention card says **Your launch brief needs up to $2**. Under it, show the selected provider account, payer, one-time maximum, and what can still run locally. Actions are **Review spending**, **Choose a local option** when an eligible option exists, and **Keep waiting**. Unknown price gets **Review provider pricing** and no invented dollar estimate.
3. **Offer the right adviser.** When an active, authorized CFO exists, show **Ask your CFO**. Otherwise show **Review CFO recommendation** with role, price to hire, expected ongoing costs and requested access. The CEO confirms the hire separately. A free installation grants no paid inference. If the CFO itself requires paid inference, offer the native form, a verified local route or a separately priced CEO-approved initial allowance. If the only available hire costs money, the zero-cost native route is still available. Offer **Set it up myself** on this screen even when the marketplace is offline.
4. **CFO or native setup** asks which work to fund, who pays, what amount the CEO is comfortable authorizing, and when it ends. Suggest a platform-calculated one-job maximum and, where quotes support it, an optional wider plan. Explain the assumptions in ordinary words. The first proposal defaults to an end date and leaves automatic renewal off. The CEO can change the draft, ask for a smaller plan, or leave paid spending at zero.
5. **CEO signs one review.** Show amounts before and after, time zone, affected work, current exposure, payer, and who may act. Distinguish this approval from hiring, credential consent and any separate purchase approval. Use action text **Approve $20 through December 31**. A changed revision reopens comparison. Declining records the decision and leaves the original work waiting with an owner.
6. **After approval**, return to the same task. Show **Budget approved · Checking whether work can resume**, followed by the actual state and timestamp. If another hold exists, name it and its owner. Never announce that work resumed from the approval response alone.

### CEO review card

```text
Launch brief                                      Waiting for your decision

Business spending this month                      $0  →  $20
Set aside for Launch                              $0  →   $8  within the $20
Next provider request                             Up to $2
Who pays                                          Studio API account
Ends                                              December 31 · Los Angeles
Repeats                                           No

CFO recommendation
Fund the brief and leave $12 available for other work.

[Approve $20 through December 31]   [Request changes]   [Keep paid spending off]
```

The first approval permits qualified future Launch attempts within the allocation and its restrictions. Offer **Only fund this request** for an owner who wants a single operation. In that mode use **Approve up to $2 once**, show the original work identity and expiry, and disclose the exact one-time authority being created at the business level. A smaller chosen amount that cannot fund the request is valid as a business budget. Explain that this task would remain waiting.

## The Finance workspace

| Surface | What the customer sees and can do | Important states |
|---|---|---|
| **Overview** | Show approved, spent, set aside for work already underway, and available. Label the business, period and currency. Below, show pending decisions, largest cost changes and the CFO's dated explanation. Reveal unallocated funds and child envelopes on drill-down. | At $0 show setup. For a deficit show amount over limit and new paid work paused. Before receipts arrive show the number pending and an as-of time. When a CFO report is old show its date beside the current ledger figures. |
| **Accounts & connections** | **Add account** offers “Track a bill”, “Connect a provider”, and “Connect a bank or card”. Choose purpose, payer and business, verify access, pick accounts and grant read permissions. Show connector terms, last sync, visible account nicknames and what can incur a fee. | Manual tracked account, connection pending, account verified, no selected accounts, partial sync, expired, revoked and duplicate seat each have a next action. If the connector requires a subscription, disclose who pays before setup. Money-movement rights require their own explicit review. |
| **Budgets** | Display business limit with project/department envelopes, employee/task caps and renewal. **Change budget** offers increase, decrease, move funds, pause future spending, fund once and schedule a change. Advanced controls include warning %, hard/advisory sublimits and per-attempt caps. | Show exact source of transferred funds, current/after balances, exposure and effective date. Show a scheduled change apart from the active revision. A competing change gives **Review updated figures**. A manual freeze survives unrelated approvals. |
| **Decisions** | A CFO worklist groups similar blocked needs. Each request lists job, supplier, quote, maximum, reason and alternatives. CEO sees the exact proposal, monthly impact and waiting work. CFO can request evidence, propose a revision or explain a decline. | Awaiting CFO, awaiting CEO, returned, denied, expired, superseded, approved awaiting dispatch and resumed. Notifications link to the same decision and show its current state after a later edit. |
| **Activity & receipts** | Drill from business to project, employee, task and actual paid attempt, with provider, biller, purpose and billing code. Filter by period, account, responsible user, model, cost status and currency. Export only authorized rows with source IDs and price version. | Use “Included in subscription”, “No provider charge”, “Estimated”, “Waiting for receipt”, “Price unavailable” and “Adjusted”. Let authorized staff retry **Record saved receipt** separately from **Run task again**. Preserve original amounts and decision notes. |
| **Subscriptions & quotas** | Show the seat price, frequency, monthly equivalent, covered agents, any overage and the provider's reset clock. Link two entries for the same seat after showing the result. Label market-rate equivalents as estimates and make them opt-in. | Unknown price, quota unavailable, stale reading, provider outage, ended tracking, outside usage and actual provider cancellation have distinct labels. Tracking a seat ends on confirmation and preserves historic fee and usage data. |
| **Statements & cash** | Import a supplier invoice or daily provider report, compare lines, review differences and link bank/card payments. Read-only bank balances have account, posting date and freshness. CFO can prepare a month-end report, reconciliation queue and scoped export. | Identify exact, plausible, ambiguous and unmatched lines. Corrections require reason and review of the original. Display different currencies separately. Missing bank access shows **Connect an account** or **Continue with budgets only**. |
| **History & rules** | A timeline lists who proposed/approved each effective revision, who delegated authority, what changed and why. Show how warnings, automatic renewal, local routing and financial actions behave. Select an old revision for historical context. | Display revocation, expiry, late correction, forecast revision and period close. Restoring a prior plan creates a new proposal with current impacts. |

### An in-month change

Launch has used $6 of its $8 and is holding $1 for work underway. Only $1 remains available there. A lead requests up to $3 for the next task. The card offers a $2 transfer from unallocated business funds or keeping the task waiting. Review shows **Launch $8 → $10**, **Business total $20 → $20** and **Available for Launch $1 → $3**. On approval the same task competes for current authority. If another task used the money first, show the new shortfall. Do not increase either limit silently. History links the proposal, decision and resulting attempts.

### Planning the whole month

Give the CFO a period worksheet with rows for income, people, models, tools and other operating expenses. Each row shows the approved plan, posted amount, outstanding commitments, expected month-end amount and difference from plan. The CEO can open a row to see its assumptions or start **Move funds**. Show expected revenue, available cash and authorized spending as individually labeled amounts. A new deposit can improve the cash forecast and prompt a proposal. Only an approved amendment can increase spending authority.

### What happens when an account changes

Opening a connection takes the user through the existing C-Sweet provider-consent experience, then explicitly selects the business, accessible accounts and permitted operations. Show **Read transactions** and **Make payments** as separate permissions. Editing an API key or switching from a local endpoint to a paid gateway changes the reviewed billing classification. Show **Review how this service bills you**, invalidate open quotes and preserve existing receipts against the original account. Changing bank access affects freshness and available actions. It cannot erase settled expenses. [Focused plugin setup](../features/focused-plugin-setup.md)

### Mobile, accessibility and usability acceptance

Use existing localized Blazor components and business navigation. On narrow screens, stack labels above amounts and render a full-width review sheet with the decision below the amounts and scope. Retain the currency code for ambiguous symbols, tabular digits for comparisons, and the business time zone alongside effective dates. Expose status text in addition to color, preserve readable focus after errors, announce asynchronous updates once, keep all controls keyboard accessible, and put advanced fields behind **More options**. An agent and the native UI must display the same reviewed amounts and cannot expose secrets in messages.

For design acceptance, hand a first-time owner a paid-only account and a waiting task. Without coaching, ask them to fund one task, distinguish a bank balance from available spending authority, reject a recurring charge and explain whether the task actually resumed. Repeat with a CFO, a keyboard-only CEO and an MSP operator switching businesses. Record errors, false assumptions and time to decision. A mistaken recurring authorization, accidental client switch or belief that a budget transfers cash requires a redesign before pilot expansion.
