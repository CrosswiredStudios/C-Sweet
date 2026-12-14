# Finance specialists

The separate Financial Document Reviewer accepts one redacted image or PDF up to 10 MB with
the message `review document`. Sending the file authorizes extraction by the configured model.
Remove names, IDs, addresses, signatures, barcodes and account numbers. Chat retains the file.
Check the proposed fields against the original before recording them. An uncertain response
requires manual review. This permission is absent from the eight summary reviewers.

Open Finance → Books & planning. Choose a specialist, check the amounts in the summary draft, then send it privately. The report is based on the selected currency, year and posted records. The response contains arithmetic and follow-up questions. There is no automatic account grant, model call, payment, filing or ledger mutation. Messages follow the chat retention policy.

The [individual GitHub repositories](../../docs/implementation/features/finance-books.md#setup) own the released agents. Make release changes in those repositories. Headquarters retains these original profiles and the shared runtime for its existing test fixtures. Run `scripts/Test-FinanceSpecialists.ps1` to package the fixtures in an isolated directory. Hire and update agents through the marketplace and Installed Agents.
