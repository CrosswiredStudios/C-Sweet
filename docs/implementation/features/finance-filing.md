# Free filing and direct e-file

Reviewed December 12, 2026 for US calendar-year income tax returns. Tax year 2026 is generally filed in 2027. The [IRS filing page](https://www.irs.gov/filing/individuals/how-to-file) distinguishes the return year from the filing season. Recheck program availability, official editions, due dates and individual eligibility at filing time.

## What users can do today

**Finance → Books & planning → Tax center → Filing options** works without a paid filing integration or agent. The selected scope and year control which resources appear. Links open an official landing page in a separate tab with no query strings or referrer. The external site handles any sign-in, disclosures, signatures and submission. No consent, signing data, tax amounts, file uploads or application credentials pass through these links.

| Situation | Start here | Check before continuing |
| --- | --- | --- |
| Federal personal return, comfortable entering forms | [Free File Fillable Forms](https://www.irs.gov/e-file-providers/free-file-fillable-forms) | Federal only, any income level. Confirm current season and [forms and attachment limitations](https://www.irs.gov/e-file-providers/free-file-fillable-forms-program-limitations-and-available-forms). Enter each original separately. |
| Guided personal preparation | [IRS Free File](https://www.irs.gov/e-file-do-your-taxes-for-free) | Start through IRS.gov. Check this year's income and partner conditions and state charges. |
| Help with a qualifying return | [VITA and TCE](https://www.irs.gov/individuals/irs-free-tax-return-preparation-programs) | Confirm volunteer site availability, documents and scope. |
| Avoid commercial software | [Forms](https://www.irs.gov/forms-instructions) and [mailing addresses](https://www.irs.gov/filing/where-to-file-paper-tax-returns-with-or-without-a-payment) | Verify paper is permitted. Allow for printing, postage and proof of timely filing. |
| State, DC or territory | Choose the jurisdiction in the Tax center | Check residence, nexus, forms, portal conditions, obligations in other jurisdictions and any payment fees. Verify territory sourcing against [Publication 570](https://www.irs.gov/publications/p570). |
| Business | [IRS e-file for businesses](https://www.irs.gov/e-file-providers/e-file-for-business-and-self-employed-taxpayers) | A sole proprietor may need Schedule C on the owner's return. For partnership and corporate returns, check the entity's filing mandate and [waiver rules](https://www.irs.gov/taxtopics/tc803) before considering paper. No universal free entity route is assumed. |

Treasury [announced the suspension of IRS Direct File](https://home.treasury.gov/system/files/131/Report-Replacement-of-Direct-File-2025.pdf). Free File is a separate [public-private program](https://www.irs.gov/e-file-providers/about-the-free-file-alliance). As of the review date, the IRS pages for both Free File paths direct users to check again in January 2027. No threshold, opening date or entitlement is hardcoded.

`FilingSites.Individual` lists 23 jurisdiction programs that describe a no-fee individual option. Each listing links to the source for review. Examples include [California CalFile](https://www.ftb.ca.gov/file/ways-to-file/online/calfile/), [Pennsylvania myPATH](https://www.pa.gov/services/revenue/file-a-pennsylvania-income-tax-return) and [Direct File Oregon](https://www.oregon.gov/dor/programs/individuals/pages/direct_file_or.aspx). Government pages may use contractors. The directory records neither backend ownership nor eligibility. All other regional routes use the [IRS state directory](https://www.irs.gov/businesses/small-businesses-self-employed/state-government-websites) or a territory authority. Recheck links and costs before each filing season.

TaxPrep 0.8.0 answers `filing options` or `filing options PA` using the selected case. Run `check return` to look for missing information. Retrieve official forms separately, reconcile every amount, review the final return in the chosen channel and keep its receipt. Never submit a C-Sweet JSON review file as a return. The [owner log](finance-books.md#filing-options-and-personal-records) records external events only. For a missing acknowledgement, check the original channel before sending again. Follow a rejection notice promptly.

## Private federal wage draft for 2026

Open **Finance → Personal → Tax prep**, choose **2026** and expand **2026 wage draft · Form 1040**. The manual path needs no agent, bank connection or filing provider.

1. Select Single or Married filing jointly. Enter boxes 1 and 2 in dollars and cents for each distinct W-2. Include both spouses on a joint worksheet. Verify zero withholding explicitly.
2. Alternatively, complete the private personal 2026 interview with TaxPrep 0.8.0, confirm each redacted W-2 and request `1040 worksheet`. Copy just the block starting with `W2-2026` and choose **Replace rows from worksheet**. Confirm the row count, status and amounts against the originals. The block is an editable snapshot. Request a fresh one after a correction.
3. Check the scope and review each displayed line, including the deduction and tax. Verify duplicates before continuing. Changes invalidate the preview and approvals. Confirm the totals to download an editable, unencrypted review PDF. It leaves identity, other declarations, signatures, banking and refund elections blank. It cannot recalculate edits. **Never file the draft.**
4. Clear the worksheet and any clipboard copy. Keep downloads private. Manual entry, calculations and PDF creation run on the client. Asking TaxPrep uses private chat history and any image analysis uses the configured model. Redact source images before sharing. Clearing the worksheet does not erase chat, case history, downloads or the clipboard.

This first worksheet supports 1–20 W-2s, at least $40,000 in rounded wages and taxable income below $100,000. It assumes full-year US residents born after January 1, 1962, no blindness, no dependents, no filer claimable as a dependent, no territory issue and only the basic standard deduction. The user must rule out other income, adjustments, extra deductions, credits, additional taxes, payments and other required forms. Check all W-2 boxes, including tips and overtime, and use the full interview whenever uncertain. Excluded cases include rentals and business activity. This worksheet does not prepare state returns or assess eligibility for savings.

`FinanceWageDraft` asks for explicit review. `WageDraft2026` adds cents before rounding each total and uses the published tax table. The resources are pinned to the reviewed editions of [Form 1040](https://www.irs.gov/pub/irs-pdf/f1040.pdf) and [Publication 1040](https://www.irs.gov/pub/irs-pdf/p1040.pdf). The [general instructions](https://www.irs.gov/instructions/i1040gi) still showed 2025 during this review. Reconcile the final 2026 instructions and any revisions before expanding coverage. Always check the year on a live link.

### Reproducing the review

- Use Python 3.13 with pypdf 6.21.4 and ReportLab 4.4.9 for development only. From the repository root, run `python scripts/build-wage-draft.py path/to/f1040.pdf path/to/p1040.pdf` with the reviewed public PDFs. Changed source hashes stop the build. Verify regenerated hashes against `WageDraft2026.Read` call sites before accepting changes.
- Set `CSWEET_TEST_WAGE_PDF_DIR` to an empty temporary directory for the synthetic outputs. Run `dotnet test tests/CSweet.UnitTests -c Release --filter "FullyQualifiedName~FinanceWorkspaceDraftWritesBothAppearances"`, then `python scripts/verify-wage-draft.py path/to/directory`. Check the status and amount alignment on both rendered pages with a PDF viewer.
- For the optional live handoff, run TaxPrep's `LiveSyntheticWageImageBecomesAProposalThenConfirmedIncome` with its vision configuration and the same PDF directory. Set `CSWEET_TEST_WAGE_HANDOFF_DIR` to that directory and run `FinanceWorkspaceAcceptsSyntheticPreparerReplyForThePublished2026Form` in the UI tests. Repeat the Python check with `--handoff`. The live test writes only an exact match to a known synthetic worksheet. Keep all fixtures outside source control.

## Direct C-Sweet transmission

An in-house transmitter would avoid purchasing an intermediary's submission service. It would still depend on the IRS and the applicable state systems. The [IRS charges no EFIN fee](https://www.irs.gov/e-file-providers/faqs-about-electronic-filing-identification-numbers-efin). Budget for engineering, security, annual testing, rule changes, infrastructure and customer support. No production transmitter is enabled.

1. **Responsible firm.** Identify the legal operator, principals and responsible officials. Review [Publication 3112](https://www.irs.gov/pub/irs-pdf/p3112.pdf) and [apply through e-Services](https://www.irs.gov/e-file-providers/become-an-authorized-e-file-provider). Evaluate Software Developer, Transmitter and Online Provider roles for self-prepared returns. Reassess roles for professional preparation. Allow up to 45 days for application review. Approval and software testing are separate.
2. **First supported return.** Start with a narrowly defined set of 1040 wage cases. Obtain the [year-specific MeF schema and business rules](https://www.irs.gov/tax-professionals/tax-year-2026-modernized-e-file-schema-and-business-rules-for-individual-tax-returns-and-extensions) through an authorized [software developer's e-Services mailbox](https://www.irs.gov/e-file-providers/release-memo-for-tax-year-2026-modernized-e-file-schema-and-business-rules-for-individual-tax-returns-version-5-point-0). Record approved package hashes, form coverage, versions and effective dates in a restricted release inventory. Keep the material and credentials out of Git, chat and client bundles.
3. **Deterministic preparation.** Build a dedicated protected intake for identity and signing data outside agent messages. Map verified fields to the exact filing version. Apply schema, business rules, tax computations and unsupported-case checks. Present the complete rendered return, declarations and precise amount for explicit human approval. Any edit invalidates approval.
4. **Testing.** Complete [2026 Form 1040 ATS](https://www.irs.gov/e-file-providers/tax-year-2026-form-1040-series-and-extensions-modernized-e-file-mef-assurance-testing-system-ats-information) and required communications testing using [MeF publications](https://www.irs.gov/e-file-providers/modernized-e-file-mef-user-guides-and-publications). Apply [Publication 1345](https://www.irs.gov/pub/irs-pdf/p1345.pdf) and current security requirements. Verify support for each subsequent family and filing season separately.
5. **Transmission and recovery.** Bind authorizations to the exact signed return. Persist the submission intent, stable ID and outbox atomically. Retrieve official acknowledgements separately for each return. Resolve unknown outcomes by identifier before retrying. A rejection requires correction and renewed review. Financial transfers and state releases require their own authorization.
6. **Regional approvals.** Track enrollment, tests and live approval for each form, year and jurisdiction. Examples include [California PATS](https://www.ftb.ca.gov/tax-pros/efile/efile-for-developers.html) and [New York form testing](https://www.tax.ny.gov/bus/efile/Ind_income_tax_home_page.htm). Continue offering state portals while a jurisdiction is unsupported.

## Offline XML development check

`tools/CSweet.Finance.FilingCheck` uses the .NET XML schema validator. Use only approved local schema ZIPs and synthetic fixtures on a controlled development machine. Use the SHA-256 from an independently verified inventory. A matching hash identifies the supplied bytes and does not establish the issuer's identity.

```powershell
dotnet test tests/CSweet.Finance.FilingCheck.Tests -c Release
dotnet build tools/CSweet.Finance.FilingCheck -c Release
dotnet tools/CSweet.Finance.FilingCheck/bin/Release/net10.0/CSweet.Finance.FilingCheck.dll $localZip $approvedSha256 $entryXsd $syntheticXml
```

Specify the exact forward-slash entry path inside the archive. The CLI validates one document. It reads relative schema dependencies only from the pinned ZIP, prohibits DTDs and ignores instance-provided schema locations. It does not extract files or open network connections. Limits are 64 MiB for the ZIP, 12,000 entries, 128 MiB of XSD data and 16 MiB per schema or XML document. Supply simple ASCII file names. No nested ZIPs. Use local storage without remote mounts.

Exit code 0 indicates a match to the supplied XSD. Code 1 indicates document validation failure. Code 2 indicates invalid inputs, package or schema. Diagnostics omit values and paths. The tests use fictional schemas, including relative imports, malformed XML and missing or external dependencies. The tool does not produce returns, test eligibility, run IRS business rules, sign data or transmit anything. An official schema test and agency acceptance remain outstanding.
