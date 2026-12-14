# Finance Agent and financial connectors

The Finance workspace uses the Headquarters SimpleFIN connector. Its contextual actions target CFO 0.6.1 and TaxPrep 0.20.0 with Agent SDK 5.56.0. See [Books and planning](features/finance-books.md) for the journal, read-only Stripe and Gusto reconciliation, specialist reviews, year organizer and remaining release work. See [Annual rules and form checks](features/finance-annual-rules.md) for the yearly release workflow. The original roadmap below is historical.

In **Tax prep**, choose **Explore filing options** to stage a private question for the selected year and scope. `filing options` uses local case information. For one jurisdiction, try `filing options US` or `filing options PA`. [Filing options](features/finance-filing.md) in the Tax center also work independently of the agent.

In **Tax prep**, select the year and the personal or business case. **Check return** stages a private message for the preparer. Review the unanswered questions, W-2 evidence, source editions and worksheet differences. Use `check return PA` to inspect a single jurisdiction or `refresh PA` to search for a more recent edition for this case. Older cached research needs a fresh edition check. The preparer works from the interview and locally cached publications. The check leaves answers, book entries and sign-off decisions unchanged. Verify the official forms, jurisdiction obligations and any differences before filing separately.

## Finance workspace

Apply the normal Headquarters migrations through `20261212235500_FinanceDeliveries` and deploy the API and UI together. Keep the existing data protection key ring. Update the agents through their published releases and Installed Agents. There is no separate connector plugin. Viewing and annotating transactions does not require an agent.

Open **Finance** for the selected organization at `/organizations/{organizationId}/finance`. `FinanceEndpoints` derives the active human member from the signed-in application user. A human CEO can switch between company records and their own personal data. Other active human members start in their own personal workspace. The scope switch discards the prior selection, local chat draft, filters and company document list.

1. In **Accounts & access**, connect SimpleFIN or import an annual personal statement. Choose the accounts for any agent separately. Check the UTC window against the original statements. The business feed covers recent history only. Personal imports replace a single year.
2. From **Overview**, open a total or an attention item. `BankFeedService.BuildWorkspace` calculates totals across the selected period, account and currency before search and pagination. A debit above three times the median of at least five debits is flagged. A repeated account, description and debit amount in distinct months suggests recurrence. Both checks use the full snapshot for that account selection.
3. In **Transactions**, set a category, note or review flag. Upload one receipt of up to 4 MB or link an accessible company revision. The bank entry stays intact. CSV export includes all matching rows, including notes. A flag by itself neither shares evidence nor claims a deduction.
4. In **Reports**, check reviewed cash movement, compare monthly inflows and outflows, set a monthly outflow limit per currency or download Markdown. Current balances and the 13-week projection use the latest snapshot even when viewing a past month. The projection extends the average daily net movement across the available window, including transfers. A bank statement alone cannot establish profitability or a balance sheet.
5. Save a company draft, then use **Documents** to check the revision and grant explicit view access. Check existing permissions before replacing a recipient's grants. A tax review request sends the document reference. The preparer selects the accepted revision if present, otherwise the latest, and rechecks it on later reads. Personal reports download locally and stay out of company Documents.
6. In **Tax prep**, check the recipient, case and year before sending. The checklist, publication editions, redacted W-2 upload, manual answers, business evidence requests and workpapers use the existing private conversation. For a first test use the synthetic image in the TaxPrep repository. Compare boxes before confirming. The agent prepares review drafts only. It does not file a return, pay tax or guarantee jurisdictional completeness.

Use **Review W-2 totals by state** to check confirmed amounts, missing rows and discrepancies. A duplicate warning requires a separate decision. Follow the interview instructions to discard a repeat or explicitly approve a distinct job. Revisit the affected state liabilities and payments after corrections. No amounts are applied to a state return automatically.

`FinanceRecord` encrypts annotations and receipt bytes separately. Each review is bound to the source, member or business, account, currency and exact posting. A changed entry requires a fresh review. Replacing a snapshot can leave old reviews inaccessible until the same posting returns. Disconnect cascades to local records. It leaves prior exports, chat history, data already sent to the configured provider and documents in place. An edit invalidates the snapshot revision for stale readers.

`FinanceDesk` uses the [shared module agent panel](native-communications-hub.md#shared-module-agent-panel). `ContextualAgentChat` shows the outgoing request and waits for Send. `AgentConversationService` verifies the direct participants and reuses the delivery key for an unchanged, unconfirmed request. Posting shortcuts send a revision and opaque reference. Each agent resolves that reference against its own currently authorized pages. Receipt bytes and review notes stay out of the request. The Finance panel shows its current exchange. Full history lives in Communications and can span multiple years and filing tracks.

Run `BankFeedTests`, `BankAccountsRenderingTests` and `BusinessNavigationTests` in Headquarters. The agent harness scenarios `FinancePostingRequiresTheSelectedSnapshotAndGrant`, `FinanceDeskReviewsOnlyTheBoundPostingWithoutChangingTaxFigures`, `FinanceDeskConfirmsWagesInTheSelectedCaseAcrossRestart` and `LiveSyntheticWageImageBecomesAProposalThenConfirmedIncome` cover the contextual actions. The live image case requires the local inference configuration described in the TaxPrep README.

## Optional reviewer and preparation workflow

A human CEO can choose a second agent under **Approvals → Bank accounts → Additional agent with read-only access**. Saving grants that reviewer the same selected accounts as the appointed CFO. `BankFeedService.IsCurrentReviewer` verifies the employee, installation, current officer and active selection. Clear the reviewer and save to stop future reads. Separate document grants and prior copies require their own review.

`WorkforcePlatformCapabilityHandler` accepts `financeContacts` through the finance read capability. Agents discover the current human CEOs and CFO in their own organization. The reviewer ID is visible only to the officer and the reviewer. Every page of a bank read requires current access. Other finance commands keep their existing authority checks.

Install Elena Morales as Tax Preparer. In a CEO direct chat send `business 2025`, select an entity, then try `ask CFO`. `TaxPreparer.DispatchAsync` sends the year and correlation identifiers. `FinancialOfficer.ReviewAsync` returns a reference to a CEO-stewarded aggregate report for the available year overlap. The reviewer needs an independent document read grant before attaching a revision. Use `document` to save workpapers. The rolling snapshot is partial. Obtain the annual ledger separately.

For a separate individual case, send `personal 2025` in a direct chat. TaxPrep keeps structured facts in installation operating state by sender, conversation, track and year. Personal answers stay out of company artifacts. Platform retention still applies. Use `years`, `sources`, `fetch US`, `lookup CA credit` and `research education` to check the dated publication cache. Web discovery needs public search and approved HTTPS access. Downloaded publications supply evidence only. Treat all outputs as drafts for human review.

Run `FinanceJourneyReturnsRealCfoReportAndRechecksDocumentAccess` in the TaxPrep harness with the CFO checkout beside it. This journey passes real agent messages and a verified revision through both public callbacks. `BankFeedTests.ReviewerCanOnlyReadTheCfoSelectionUntilRevokedOrReplaced` covers the platform boundary.

## Personal activity and document intake

`PersonalBankAccounts` opens at `/businesses/{BusinessId}/personal-bank` from the agent's `bank` link. Apply the `PersonalBankFeed` migration through the normal Headquarters upgrade. `InferenceBudgetEndpoints.AsMemberAsync` derives the owner from the signed-in human. `BankFeedService.ConnectPersonalAsync` claims a one-use SimpleFIN token. `RefreshPersonalAsync` requests consecutive UTC intervals, keeps a single year per member, and marks failed scans stale. The manual cooldown is six hours. `ImportPersonalAsync` replaces the encrypted statement snapshot after validating all rows. Imported and connected sources are mutually exclusive.

`SharePersonalAsync` binds selected accounts to an active agent and installation. A year change or statement replacement clears sharing. Revocation applies to subsequent reads. Disconnect removes the local encrypted source. Review provider-side authorizations and existing chat history separately. The business CFO grant confers no access here.

`WorkforcePlatformCapabilityHandler.PersonalActivityAsync` accepts `personalTurnId`, `year`, `offset` and a pinned `revision` on the existing finance read capability. Each page requires a current private human-agent conversation, active sender, matching reviewer installation and matching year. Only the selected account keys, currencies, posted entries and snapshot metadata are returned. Use `BankFeedTests.BrokerReleasesOnlyPostedActivityAndOnlyForTheRunningTurn` to exercise the broker boundary.

With TaxPrep 0.3.0 use `personal 2026`, then `w2` or `bank`. For `read w2` the generic SDK `AgentAttachmentRequest` requests fields through the configured model profile. Send only redacted images. The full attachment can be retained by chat and processed by the model provider. Confirm extracted values before use. `review bank` uses local keywords and never applies suggestions to the return. A connected source cannot establish completeness without reconciling statements.

## Running the pilot

Deploy the `ProtectedBankFeed` migration with Headquarters, the API background worker, UI and agent host. Use the published CFO release through Installed Agents. As CEO, appoint an agent CFO in Approvals, then open **Bank accounts**. A [disposable demo token](https://beta-bridge.simplefin.org/info/developers) can exercise setup without connecting a bank. Use a business-only feed for live use. Paste the one-time token in the password field and choose **Connect SimpleFIN**. Review the discovered accounts, select cash accounts only, optionally enter a threshold per account and save the grant. Ask Priya privately for a cash flow document. Check the currency totals against **Export saved selection to CSV**. Remove grants by clearing the selection. Disconnect to delete the local feed and revoke the app at Bridge to disable the credential there. Existing reports and chat messages remain.

- `BankAccountsPanel` and `InferenceBudgetEndpoints` use the business's human CEO membership. `BankFeedService` verifies current appointments, protects both the access URL and the latest snapshot with business-specific Data Protection purposes, and binds grants to a named CFO employee. Protect and back up the shared Data Protection keys with the database. No credential goes into agent settings or capabilities.
- `SimpleFinBridge` is a built-in adapter. It pins the two Bridge hosts, disables redirects and transport logging, requests version 2 and replaces a rolling 89-day snapshot. Only posted transactions in standard currency codes are included. Source references combine connection, account and transaction identities. The one feed per business may include several institutions. The encrypted snapshot contains all returned accounts. The saved selection limits CFO reads and the CEO review export.
- `BankSyncWorker` resumes due work after restart. Healthy connections refresh daily, manual refresh is limited to once an hour, and transient failures retain the dated snapshot and retry after three hours. Revoke responses clear access and stop sync. The worker and API use a revision check to prevent stale updates from restoring removed grants. Notifications for a newly low available balance (or current balance if unavailable) and unhealthy feeds use the financial attention outbox in the same database commit.
- `WorkforcePlatformCapabilityHandler` accepts `bankActivity: true` on `platform.finance-profile.read.v1` with a zero-based offset and, on subsequent pages, the first response's revision. Every page rechecks the authorized officer. Priya computes reports without model inference. A document adds a weekly projection and up to 100 recent transactions per currency. Confirm categories and transfers separately before preparing ledger statements.
- Run the agent's `Category=AgentHarness` suite and the platform's `BankFeedTests`, `BankAccountsRenderingTests` and `FinanceBriefingToolContractTests`. Set `CSWEET_SIMPLEFIN_DEMO=1` to include the live public demo exchange in `PublicDemoSmoke`.

Separate provider installation, switching providers, multiple Bridge credentials per business and a reviewed accounting ledger remain future work.

## Original roadmap

The [living budgets plan](living-budgets/README.md) covers spending authority, the CFO and CEO
workflow and how bank, card and supplier evidence reconcile with operating budgets.

C-Sweet should offer a Finance Agent that can monitor cash, notify business owners, and prepare
reports using financial data from plugins. SimpleFIN Bridge is the first bank data provider. The
Finance Agent and SimpleFIN connector are free to install. Customers buy their SimpleFIN subscription
directly and authorize C-Sweet with a one-time setup token. The first release focuses on read-only cash
monitoring and tax preparation support for U.S. businesses.

Over time, C-Sweet can own the books for businesses that want a replacement for QuickBooks. Businesses
can keep their existing checkout, billing, or payroll systems. Banks, payment providers, and accounting
vendors can publish their own connectors and agents as the platform grows.

## Provider selection and business access

1. **Install at the enterprise level.** Install a provider plugin once. During setup, an authorized
   enterprise admin chooses the plugin that supplies a capability when more than one approved plugin
   offers it. Require an explicit choice to keep the current provider or switch when a new candidate
   creates a conflict. Select related bank account, balance, and transaction tools together so they use
   the same account identifiers and connection.
2. **Use the enterprise choice as the business default.** Allow an authorized business-level override
   for clients who use a different provider. When a different provider is selected, require that
   business to authorize the new connection and accounts before it can sync. A missing, stale, or
   revoked binding results in an actionable status for an authorized operator. Provider changes
   require an explicit selection.
3. **Connect and grant access inside the business.** The person authorizing access chooses the
   connected accounts the Finance Agent can read. The host checks the current business, agent,
   connection, account, and requested operation on every call. An enterprise provider choice grants
   eligibility to use the plugin. Financial access requires the business-scoped grant.
4. **Enable feeds that serve distinct purposes together.** SimpleFIN can supply the bank feed while
   Stripe supplies sales and payouts. A business can connect both for reconciliation. If two feeds
   contain the same bank activity during a migration, reconcile duplicate records before using both
   in reports.

## SimpleFIN setup and MSPs

An authorized business user links accounts in SimpleFIN Bridge and pastes the setup token into a
protected C-Sweet connection form. C-Sweet claims it once and stores the returned access credential
in protected storage. The connector validates the claim and access endpoints before contacting them.
Credentials stay in the connection service or host vault. Agents receive account references and
authorized data. After setup, the business administrator reviews the discovered accounts and grants
access to the selected accounts. [SimpleFIN developer guide](https://beta-bridge.simplefin.org/info/developers)

Support multiple connections per business as well as connections across businesses. One Bridge
subscription can cover multiple linked banks and apps. SimpleFIN advertises up to 25 institutions and
25 apps on a subscription, at $1.50 per month or $15 per year plus tax as of November 25, 2026.
That limit applies to the Bridge subscription. Each Bridge credential may expose multiple accounts,
so the connector must enforce C-Sweet's account grants even when the provider returns a broader set.
[SimpleFIN pricing and limits](https://bridge.simplefin.org/) · [SimpleFIN data-sharing policy](https://beta-bridge.simplefin.org/info/privacy)

For managed service providers (MSPs), use client-owned subscriptions by default. Client A can connect
one subscription and Client B another through the same enterprise installation. A client with several
connections can authorize each independently. The client owner can authorize setup directly or
delegate setup to an MSP staff member whose permissions cover that business. An MSP operator can see
connection health across authorized clients while each Finance Agent run stays scoped to its business.
Offboarding removes the MSP's delegated access and leaves the client in control of its connection,
sync history, and reports. Pilot this with two clients and test both directions of the access boundary.

## Tool contract and synchronization

Define versioned, provider-neutral read capabilities for listing granted financial accounts, reading
balances, and listing transactions for an account and date range. Normalize amounts and currency,
stable account and transaction references, balance timestamps, posting dates and states, pagination,
and source provenance. Include freshness and partial-sync information so cash reports can show the
period they cover. Use stable source identities to make repeated pulls idempotent. In SimpleFIN v2,
account IDs are scoped to a connection, so use both identifiers when resolving source accounts.
[SimpleFIN protocol](https://www.simplefin.org/protocol.html)

Keep credential exchange, discovery, provider requests, normalization, and grant enforcement outside
the model. The Finance Agent calls the tools, explains findings, and suggests categories for review.
Platform code computes totals, threshold crossings, and source identities. The host owns the provider
binding and the authoritative status of each connection and sync.

Schedule provider sync in a durable platform worker, with daily refresh as the initial SimpleFIN
cadence. Overlap recent transaction windows for late postings and keep backfill requests within
provider date-range and quota limits. Retry transient failures within those limits, keep the latest
successful data visible with its timestamp, and surface access revocation or stale data to the
business owner. Commit new data and any notification outbox record together. Agent events are wake
hints. On restart or redelivery, the agent reads authorized current state and uses an idempotent
notification effect. Track which accounts completed a sync so a partial result cannot make missing
data look current. [SimpleFIN sync guidance](https://beta-bridge.simplefin.org/info/developers)

## Implementation milestones

### 1. Connect and authorize

Extend the dependency model to bind a versioned capability to an approved provider while preserving
existing package-specific dependencies. Reuse the explicit selection and business grants in
[`ConnectorBindingService`](../../src/CSweet.Infrastructure/Setup/ConnectorBindingService.cs) and
[`PluginAccountAuthorityService`](../../src/CSweet.Infrastructure/Setup/PluginAccountAuthorityService.cs).
[`PluginDependencyDeclaration`](../../src/CSweet.Contracts/Plugins/ConnectorContracts.cs) currently
names an exact plugin and publisher. Reuse the existing protected secret store and connector execution
checks. Determine how the SimpleFIN claim and access URLs fit the current transport before choosing
the adapter seam. [Managed connection service plan](managed-connection-service-plan.md)

Accept this milestone when a business can claim a setup token, authorize selected accounts, revoke
access, and see connection health. Demonstrate explicit selection between two providers with the
same contract, test two businesses with independent credentials, and test one business with multiple
connections. Pilot with a real Wells Fargo account of the intended business type.

### 2. Monitor cash and prepare reports

Publish the Finance Agent with SimpleFIN as the initial supported provider. Deliver a cash activity
summary, current and available balances when supplied, low-balance alerts, and stale-connection
notices. Let the business set alert thresholds. Give the owner or accountant a reviewable transaction
export and a list of uncategorized activity or missing support for tax preparation. Keep bank-derived
cash reports distinct from ledger-based financial statements. Deposits can represent loans, transfers,
or net payouts. Tax preparation also needs supporting records and reviewed classifications.
[IRS recordkeeping guidance](https://www.irs.gov/businesses/small-businesses-self-employed/what-kind-of-records-should-i-keep)

Accept this milestone when scheduled sync works across a restart, repeated imports avoid duplicate
transactions, and a replayed wake yields one notification for the same threshold crossing. Use
deterministic `AgentTestHost` scenarios tagged `Category=AgentHarness` for agent dispatch, reports,
and durable alerts. Exercise connector authorization, expiry, revocation, and tenant isolation in
platform tests. [Agent testing framework](agent-testing-framework.md)

### 3. Reconcile payments and build the books

For a bakery using Stripe Checkout, connect Stripe to import gross sales, refunds, fees, and payout
details. Match each payout to the bank deposit and record it as a settlement of the Stripe balance.
Keep unmatched items available for review. Add the bookkeeping records needed for a double-entry
ledger, reconciliation, and later financial statements. Preserve CSV import for fallback and backfill.
[Stripe payout reconciliation](https://docs.stripe.com/reports/payout-reconciliation)

Accept this milestone when a sample batch with $100 in sales, $3 in fees, and a $97 bank deposit
reconciles to one sale, one fee, and one settlement. Connect a second provider without changing the
Finance Agent's bank read contract. Use the same books for businesses with different checkout tools.

### 4. Add optional invoicing and filing workflows

Offer native invoicing for businesses that bill customers directly. Use customer records, numbered
invoices, an authorized sender, and auditable delivery and payment status. Send email through the
business's configured mailbox within its plan limits. Offer automated SMS through a customer-owned
messaging provider that handles carrier fees and applicable registration. Businesses with an existing
billing system can continue to feed its activity into the same books. [U.S. SMS pricing and fees](https://www.twilio.com/en-us/sms/pricing/us)

Extend tax support from an owner- or accountant-reviewed packet to specific document workflows as
jurisdictions and entity types are selected. Add submission through the appropriate authorized
provider or agency process, with human sign-off and retained filing acknowledgments. Payroll and
sales tax data enter through their respective records and providers. [IRS business e-file](https://www.irs.gov/e-file-providers/e-file-for-business-and-self-employed-taxpayers)

## Decisions for the pilot

- Choose the contract versioning and provider conformance checks for account IDs, timestamps,
  pending transactions, and pagination.
- Verify SimpleFIN coverage and revocation on the intended Wells Fargo business account. Confirm
  the hosted data processing terms and the connection limits that matter for MSP onboarding.
- Set the bank history retention period, report export format, and offboarding policy for client
  data and credentials.
- Choose the first bookkeeping reports and tax packet fields with a pilot business or accountant
  before extending into filing integrations.
