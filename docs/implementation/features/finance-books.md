# Finance · Books and planning

Open **Finance → Books & planning**. Choose Business or Personal first. Each book belongs to one organization, scope and currency. In Personal the current human member owns the book. In Business the current human CEO has access. No agent hire or bank connection is needed to start with a statement.

## Setup

Deploy the API and UI together. Use the normal migration path through `20261212221000_FinanceWorkspace`, `20261212234000_FinanceBooks` and `20261212235500_FinanceDeliveries`. Back up the database and preserve the existing ASP.NET Core Data Protection key ring. The book and its recovery file depend on those keys.

Open **Employees → Agent marketplace** and filter by **Finance**. Each specialist has an independent GitHub repository and release registered in `src/CSweet.Api/first-party-agents.json`. Review the requested permissions when hiring. Use **Installed Agents** for subsequent updates. See the [Finance agent guide](../finance-agent-and-connectors.md) for SimpleFIN, wage documents and the CFO and preparer handoff.

| Specialist | Catalog name | Repository |
| --- | --- | --- |
| Accounts Payable Specialist | Diego Navarro | [AccountsPayable](https://github.com/CrosswiredStudios/CSweet.Agent.Finance.AccountsPayable) |
| Accounts Receivable Specialist | Fiona Walsh | [AccountsReceivable](https://github.com/CrosswiredStudios/CSweet.Agent.Finance.AccountsReceivable) |
| Bookkeeper | Camille James | [Bookkeeper](https://github.com/CrosswiredStudios/CSweet.Agent.Finance.Bookkeeper) |
| Financial Document Reviewer | Minh Pham | [DocumentReviewer](https://github.com/CrosswiredStudios/CSweet.Agent.Finance.DocumentReviewer) |
| Financial Analyst | Grace Han | [FinancialAnalyst](https://github.com/CrosswiredStudios/CSweet.Agent.Finance.FinancialAnalyst) |
| Internal Auditor | Karim Haddad | [InternalAuditor](https://github.com/CrosswiredStudios/CSweet.Agent.Finance.InternalAuditor) |
| Payroll Specialist | Anita Rao | [PayrollSpecialist](https://github.com/CrosswiredStudios/CSweet.Agent.Finance.PayrollSpecialist) |
| Personal Financial Planner | Simon Blake | [PersonalFinancialPlanner](https://github.com/CrosswiredStudios/CSweet.Agent.Finance.PersonalFinancialPlanner) |
| Property Manager | Darius Grant | [PropertyManager](https://github.com/CrosswiredStudios/CSweet.Agent.Finance.PropertyManager) |

## A first walkthrough with synthetic data

Choose an empty personal USD book and set the report year to 2025. Save the following as a local CSV. These are fictional amounts.

```csv
Date,Account,Currency,Amount,Description,Reference
2025-03-01,Checking,USD,1500.00,March rent,rent-03
2025-03-05,Checking,USD,-120.00,Plumber,repair-03
2025-03-07,Checking,USD,-250.00,Transfer,out-03
2025-03-07,Savings,USD,250.00,Transfer,in-03
```

1. Create a property called Cabin with ownership 100 in **Properties & units**. In **Review**, stage the file twice. Four postings should remain.
2. Select the rent and use Rent received, then choose Maintenance for the plumber. Assign both to Cabin. Confirm each posting. Match the two transfer legs together.
3. In **Statements**, check income 1,500, expenses 120, result 1,380 and total cash 1,380. Compare with Cabin. Changing the unit filter leaves the all-unit download unchanged.
4. In **Journal**, reconcile Bank · Checking to 1,130 and Bank · Savings to 250 through March 31. Close March. A reversal affecting that month requires a reasoned reopening and new reconciliations.
5. In **Tax center**, select rental activity. Check the evidence requests. Choosing the same topics twice preserves earlier checks. Next year, optionally copy the prior document names. Amounts and answers stay with their original year.
6. Open **Ask a Finance specialist**, choose a hired reviewer and inspect the private draft. Sending a summary shares only the text shown. An individual review question can include a transaction description. Confirm the intended recipient and content before Send.
7. Download the workpapers. In **Access & history**, create a protected backup. A read-only snapshot can be shared with another active human member through a selected UTC date up to 90 days ahead. Reload to see summaries shared with you. Revoking access prevents future reads. It cannot recall saved copies.

## Supported workflows

| Area | What the user can do | Boundary |
| --- | --- | --- |
| Books | Stage a bank snapshot or historical CSV, split a posting, match a transfer, mark a duplicate, record a journal, reconcile, close and reopen | Only confirmed entries affect statements. A transfer across different dates needs separate entries through a clearing account. |
| Review | Find unposted rows, missing tax evidence, potential duplicates and approaching or overdue obligations. Enable private reminders. Snooze or restore a decision. | The list is calculated on open or refresh. The navigation count updates in the background. Dismissal never posts a row or settles a bill. |
| Operations | Compare incoming and outgoing amounts overdue, in the next seven days, in days 8–30 and later. Track invoices, bills, payroll totals, subscriptions, leases and maintenance. Download invoice drafts. Match a settlement to a posted or pending bank transaction or record it manually. | Open items stay outside the ledger. Repeated items advance one interval on completion. No transfers, payroll processing or customer delivery occur. |
| Personal, property and business | Use separate units, record ownership, review results by activity, track goals, mileage, loans and asset schedules. Compare companies where the user holds current CEO access. | Tag entries with the owner's share. Company comparison keeps one currency and does not eliminate transactions between companies. |
| Investments and planning | Record lots and sales, or preview the brokerage template below. Compare monthly scenarios against current assumptions and save a scenario. | Book gains are computed on the selected lot. Prices, tax adjustments, withholding and corporate actions require separate review. Scenarios use the entered assumptions. |
| Tax preparation | Build a year-specific organizer, track payments and follow-ups, export workpapers and request the preparer's source review. | An organizer completion count describes the user's list. It cannot certify a filing, tax code coverage or a deduction. A return draft still needs independent review. |
| Collaboration | Share account totals, save the company review in Documents, prepare a private message or export a workpaper package. | Document grants, summary grants, feed permissions and chat retention are independent. External reviewers receive only the previewed totals. |

### Private reminders

Under **Review → Private reminders**, subscribe for the active currency and scope. The badge beside Finance counts open obligations, reminders, goals, document requests, tax questions and filing checks starting seven days ahead. This is an in-app reminder. It sends no email or calendar invite. Only the subscriber sees the badge. Business book decisions still apply to all authorized operators of that book.

`BankFeedService.ScheduleDeliveriesAsync` saves the book and routing rows atomically. `FinanceReminderWorker` activates up to 250 due rows per minute using UTC dates. The navigation indicator refreshes once per minute. The queue survives restarts. Snoozing or clearing an item updates it on the same write. Authorization is checked again on reads. Backup recovery resets subscriptions and grants. The routing table contains the organization, member key, currency, recipient ID, item or grant ID, date and delivery flags.

### Reviewing outside the client organization

1. Sign in to the same C-Sweet installation with a verified account at `/finance/reviewer`. Generate a pairing code and provide it to the client with the verified email. The pairing code expires in 24 hours and only permits receiving a new share.
2. In **Access & history → Share totals with an external accountant**, enter the email, code, a non-identifying alias and a UTC end date within 30 days. Check the recipient and exact preview. Confirm only the intended year and currency.
3. The reviewer refreshes the portal to see active summaries. It shows up to 100 snapshots by expiration. Each contains the alias, year, currency, expiration date, income, expenses, assets, liabilities, cash and pending count. No bank grants or organization membership change. The client can revoke a grant or replace that year's snapshot.
4. Each read checks the verified account, email, expiration and issuer's current authority. Losing access stops new reads. An already viewed copy or open page cannot be recalled. Use a private channel to exchange pairing details.

### Preparing a review file

Choose the report year and currency, then open **Operations → Prepare a bill or payroll review file**. Choose one register and select open entries. Review the total and warnings about matching bank activity and possible duplicates. Confirm compensation and deductions with a payroll provider separately. The file cannot initiate a payment or run payroll.

In **Tax center → Jurisdiction checks**, add manual reviews for the federal return, selected states, DC or territories. Each selection requests an applicability check, year-specific source and form review, reconciliation and human sign-off. The selection is a user decision. Repeating the selection preserves prior checks. The tax export includes all organizer items for the year and shows incomplete jurisdictions and book coverage. It always requests a federal check and only checks the regional jurisdictions added to the organizer. These checks cannot determine tax liability or filing eligibility.

`FinanceHandoffs.Prepare` generates the `csweet.finance.review.v1` preview. The server checks authorization, year, original revision, item identity, status and membership in the selected register on download. The UI compares the server response to the preview before saving. An expired selection requires a refresh. A file includes up to 1,000 records with labels, unit names, reference IDs, dates, values and review flags. Free-text notes and attachments stay in the book. The JSON file is unencrypted. Use aliases, inspect it before sharing and confirm any subsequent external activity independently.

### Document revisions and archives

In **Finance → Documents**, select **Include archived** to find older company records. Change the filter from **Reports** to **All accessible files** to include other document types. Open a file and choose **History** to compare revisions. Archived files are available for review only in this view. The accepted revision can differ from the latest one. Document review status and filing status are separate. For private tax snapshots, see [earlier documents and filing events](finance-filing.md#find-earlier-documents-and-filing-events).

### Filing options and personal records

Open **Tax center → Filing options**. The directory works without hiring an agent, connecting a bank or setting up a filing vendor. Choose US for federal resources or select a jurisdiction. The panel separates individual programs from business filing options. Check the applicable return, tax year, eligibility and fees on the linked site before entering data. See [Free filing and direct e-file](finance-filing.md) for program limits and the engineering path to direct transmission.

To record an original calendar-year return filed elsewhere, use the USD book for that scope, select the completed tax year, choose a jurisdiction and record the actual event date. Check the confirmation box and use **Save to my log**. After a rejection, follow the agency's directions and correct the filing outside C-Sweet. Record a resubmission only after sending it. To fix a mistaken log entry, undo the most recent event for that jurisdiction. The correction stays in the book's audit history.

`FilingLog` and `BookEditor.RecordFiling` keep each year's federal and regional records separate. A log entry has no receipt number, attachment or free-text note. Entries never initiate a filing or payment, clear organizer tasks or establish acceptance with an agency. Preserve the official confirmation securely. The business log also separates entities by optional alias. Use the same alias as in Tax prep and leave it blank for the original case. Each year, jurisdiction, book and alias tracks a single original return. Keep amendments and fiscal years separate. Personal log entries cannot use business aliases.

### Comparing Stripe payouts and Gusto payroll

In a business USD book, post the bank entries, then open **Operations → Compare Stripe payouts and Gusto payroll with the bank**. Choose the provider and month. Review excluded records, amounts and dates. Use **Hide matched transactions** to work through the remainder. Check the bank account and the destination in the provider before confirming. **Remove match only** removes the association. Reversing the journal removes the match as well. Neither action changes the provider.

An administrator must configure each connection on the API server. Use a server secret store with configuration prefix `CSweet:Finance:Providers:<organization>:<provider>:`. Substitute the lowercase, 32-character organization GUID without hyphens. In environment variables replace each colon with a double underscore. Keep secrets out of the client, source tree, chat and agent configuration. Remove the configuration and revoke the provider token to disconnect. Saved associations stay in the encrypted book until removed.

| Provider | Settings under its prefix | What is compared |
| --- | --- | --- |
| Stripe | `Mode` of `Test` or `Live`, `AccessToken` with a restricted key for that mode and read access to payouts | [Paid positive USD payouts](https://docs.stripe.com/api/payouts/list) by expected arrival date. Verify reversals and returns separately. A payout can combine multiple sales, fees and refunds. |
| Gusto | `Mode` of `Test` or `Live`, externally maintained `AccessToken` with `payrolls:read`, `CompanyId` with the provider company UUID | [Processed regular payrolls](https://docs.gusto.com/embedded-payroll/v2026-02-01/reference/get-v1-companies-company_id-payrolls) by check date. [Debit components](https://docs.gusto.com/embedded-payroll/v2024-04-01/docs/payroll-fundamentals) must sum to the total company debit. Review corrections and off-cycle runs separately. |

Only the business CEO can request a comparison. Test mode allows previews only. `FinanceProviderClient` uses read-only requests and rejects incomplete responses and reports over 20 pages. Renew expired credentials on the server. For a live confirmation, `BankFeedService.MatchProviderAsync` checks authorization and book revision and re-reads the provider first. `ProviderReconciliation.BankEntries` requires an unused, active journal with one bank source. The signed amount must match exactly and the dates must fall within seven days. A suggestion alone never posts a journal, changes payroll or confirms a payment. If the confirmation response is lost, use **Retry the same confirmation**. On a later comparison, investigate saved transactions that changed or disappeared.

### Linking an existing bank payment

Under **Operations**, choose **Record settlement**. If the payment has already posted, check the possible matches ordered by proximity to the due date. Verify the payee, date and account before choosing **Link posted payment**. This records a link and closes the item without adding a journal entry. A review file warns when an available posted debit matches a selected obligation on the same date.

`BookAnalysis.SettlementCandidates` requires an open period, the same unit, exact signed amount and a single unsplit source. Transfers, manual journals, reversed entries and previously used payments are excluded. A match by amount alone cannot establish that a bill was paid. Manually review split payments, other dates and different currencies. For a mistaken link, open the completed item and use **Remove link and reopen**. The original journal remains posted. Reversing that journal also removes the link.

### Correcting mistakes and planning ahead

* In **Review → Matched duplicates**, return a transaction to review to correct a mistaken match. Reversing the original also releases its matches. Reopen any affected locked periods first.
* In **Operations**, cancel an open item with a reason to stop repeats without recording any payment. For an incorrect settlement, reverse its journal entry. The open item returns and the automatically created next occurrence is withdrawn. Reverse later settlements first.
* In **Planning**, load a recorded loan or enter a remaining principal, annual rate and remaining months. The illustration uses fixed monthly payments with a final principal adjustment. It excludes fees and extra payments. Verify it against the lender's schedule.

### Importing brokerage trades

Create the cash account and optional unit first. Use a stable reference per account. The following file uses the built-in Cash account and leaves the optional Unit blank.

```csv
Date,Symbol,Currency,Action,Units,Amount,Lot,Reference,CashAccount,Unit
2025-01-01,FUND,USD,Buy,3,100,,buy1,Cash,
2025-01-10,FUND,USD,Sell,1,50,buy1,sale1,Cash,
2025-01-11,FUND,USD,Sell,2,70,buy1,sale2,Cash,
```

Use positive total cost or proceeds after fees, in date order. Each sale refers to a purchase reference from this file or an earlier import. Preview should report three new trades, USD 20 more cash and USD 20 book gain. Confirmation revalidates the batch. A bad sale rejects the entire change. Exact repeats are skipped, including reversed trades. Correct a mistake by reversing dependent sales in reverse order and using new references. Cross-check manual trades and bank imports separately.

### Specialist capabilities

`BookBriefing.Draft` produces an inspectable numeric summary. Eight independent profiles read this format in a private human conversation. Bookkeeper checks pending work, Accounts Payable and Accounts Receivable review open balances, Financial Analyst compares results, Property Manager reviews rental activity, Payroll Specialist checks recorded obligations, Personal Financial Planner reviews savings goals and Internal Auditor reviews exceptions. Their calculations use supplied amounts. They cannot see the underlying book.

Financial Document Reviewer uses `AgentAttachmentRequest` from the SDK. Send one redacted file with the exact message `review document` in a direct chat. The configured model receives the file and the conversation retains it. Check the proposed document type, date, year and receipt or invoice total manually. The proposal cannot change the books or the return. Use **Tax prep** for the separate W-2 interview.

## Data integrity and recovery

* `FinanceEndpoints` derives the actor from the authenticated organization membership. `BankFeedService.BookAsync` verifies scope on reads, previews and writes. `BookEditor` validates a detached copy. `SaveBook` persists the encrypted payload and event together with an optimistic revision. Retry an uncertain write with its original request ID and body. Reload after a conflict.
* Statement files support up to 50,000 rows per batch. Brokerage files support 2,000. Both have a 3 MB UI limit. Each book is a single encrypted aggregate limited to 24 MB of serialized data, intended for small books. Review scale before using large histories. Dates use UTC and amounts have at most two decimal places.
* Staging creates an independent copy. Repeating the same snapshot refreshes review and evidence indicators without copying attachments or private notes. A feed disconnect leaves staged rows, journal, past exports and messages in place. Evidence flags describe the last staging. Verify source availability before relying on them.
* Workpapers are plain text containing descriptions, notes and unit names. The encrypted backup includes the book, excluding the original feed and attachments. Restore accepts an empty book with the same keys, organization, member scope and currency. Restore clears grants. Preserve separate source documents and backups.
* For a production rollout, verify key recovery and the upgrade on a staging copy. Exercise live document extraction with synthetic data. Verify read-only provider access in a configured test account before using live credentials. Automatic credential renewal, provider write operations and jurisdiction-by-jurisdiction validation of filing workflows remain open. Payment execution and electronic filing are disabled.

## Regression coverage

`FinanceDeliveryEndpointTests.ReviewerGetsOnlySharedTotalsAndOwnerExportsOnlyTheReviewedRevision` runs the HTTP routes in a configured test installation. It checks anonymous and cross-organization refusals, private cache headers, review scope, stale exports and grant withdrawal.

Run `./scripts/Test-FinancePostgres.ps1` in PowerShell 7 with a local Docker engine and a cached `postgres:17-alpine` image. The test starts a disposable loopback database, seeds an encrypted pre-upgrade book, migrates, exercises competing writers and notification workers, verifies grant revocation and stops the container. No host directories are mounted. The script restores prior process environment settings.

Run the Headquarters Release tests for `BankFeedTests`, `FinanceWorkspaceRenderingTests`, `FinanceSpecialistTests` and `AgentCatalogServiceTests`. `FinanceBookPostgresModelAndRecoveryMigrationAgree` checks the PostgreSQL model against migrations offline. The recovery and import tests use separate in-memory contexts. The specialist tests use `AgentTestHost` with the actual summary draft and a scripted model for attachment responses. A live provider check needs separate configuration.

`LiveDocumentReviewerClassifiesSyntheticWageImageWithoutCopyingAmounts` uses the production request and a pinned synthetic PNG. Set `CSWEET_TAX_VISION_URL` to a loopback chat completions endpoint with structured vision support and `CSWEET_TAX_VISION_MODEL` to its model ID. Without these settings the live case skips. The model should identify a 2026 W-2 and omit receipt totals. This distinct reviewer does not extract wage boxes.

Run `./scripts/Test-FinanceSpecialists.ps1` to assemble fresh sources under `artifacts`, pack each project, load its manifest in a self-test and check the package ID, version, embedded manifest and DLL.
