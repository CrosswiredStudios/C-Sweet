# Annual tax rules and form checks

The agent owns calculations and evidence. Finance owns the private preview, checks on the reply and local downloads. Each release pairs a reviewed edition with a compatible client. The [filing guide](finance-filing.md) covers the interview and limitations.

## Updating a year

1. In TaxPrep, follow `docs/annual-rules.md`. Use `python scripts/tax-edition.py stage 2026 2027` for a separate candidate and checklist. Compare the edited candidate with `python scripts/tax-edition.py compare 2026 artifacts/rule-review/2027/2027.json`. Verify every continuing, expiring or new rule against official publications for the new year. Keep prior years reproducible.
2. Use the TaxPrep `Rules/<year>.json` edition for limits and conventional brackets. Add explicit calculation code and eligibility tests for new programs or unusual bases. Cover inception and expiration, amended limits, boundary cases, prior year replay and corrected records. Increment the revision for a change to behavior. Never enable a candidate from downloaded text or model output.
3. Run `scripts/sync-return-checks.py` on the reviewed edition. It checks the generated `TaxLimits<year>.g.cs` for the selected `--year`. Use `--write` to update after review. Inspect the diff. The fingerprint binds the agent reply to the reviewed rule data including the California table digest. Regenerate drafts when editions change.
4. For changed forms, verify agency, year, revision, SHA-256, field names, page geometry and the official line instructions. Keep hashes and widget mappings in `scripts/return-forms/<year>.json`. Check line producers in TaxPrep, reconciliation in `ReturnSchedules2026` and the PDF writer in `ReturnForms2026`. Use `python scripts/build-return-forms.py <folder> --year <year>` to rebuild after review. Update the corresponding client template digest only after inspecting the result. Verify rendered pages as well as fields.
5. Register supported years explicitly. The release check targets 2025 and 2026. A new year requires a reviewed interview, form implementation, release script entry and synthetic handoff tests. Keep regional comparisons, state-specific calculations, official forms and agency filing approval separate in coverage reports.

## Updating a partnership interview

Finance bundles the reviewed disclosure flow with the original PDFs. No network lookup or writable configuration on an end user's device is required. The TaxPrep numerical rules and the private Finance interview have separate release checks. Use this process for the private federal Schedule B and California Form 568 questions.

1. Run `python scripts/partnership_review.py check 2025`. The reviewed file is `scripts/return-forms/flows/2025.json`. Compare it with [Form 1065 Schedule B](https://www.irs.gov/pub/irs-prior/f1065--2025.pdf), the [instructions](https://www.irs.gov/pub/irs-prior/i1065--2025.pdf), [Schedule B-2](https://www.irs.gov/pub/irs-pdf/f1065sb2.pdf) and [Form 568](https://www.ftb.ca.gov/forms/2025/2025-568.pdf).
2. Use `python scripts/partnership_review.py stage 2025 2026` to create a candidate in `artifacts/rule-review/2026/partnership.json`. This leaves reviewed files alone, refuses to overwrite a previous candidate and clears the form digests. Use `python scripts/partnership_review.py compare 2025 artifacts/rule-review/2026/partnership.json` for a normalized diff. Staging grants no coverage for the new year.
3. Check each limit, prompt, question group, branch, printed page, widget and export value against the new publications. The two Schedule B question 4 limits are exclusive. The `{year}` placeholder uses the edition year. Reorder groups or add a question using an existing operation in the candidate. For a new calculation, conditional statement or required attachment, implement the operation and test its effect in the forms before enabling the branch.
4. After review, set the new PDF digests, revision and reviewed status. Place the approved file in `scripts/return-forms/flows/<year>.json`. Record the expected question IDs independently under `PartnershipReview` in the annual forms manifest, with the same revision. Check those IDs against the actual numbered form, including questions that have no printed No option. Never remove an ID simply to satisfy validation.
5. `partnership_review.compile_review` validates the edition and generates the offline prompts and operations. `build-official-kit.py` uses the same definitions to bind the reviewed PDF widgets. The shipped client uses its pinned kit and serializes the flow only for a business. Verify the matching year-specific client, regenerate the kit and compare every changed field before updating its pin. Run the annual checks, the browser workflow and the print checks after changing an edition.

| Operation | When the user answers Yes | When the user answers No |
| --- | --- | --- |
| `noOnly` | Requires separate preparation | Select No |
| `reviewOnly` | Requires separate preparation | Leave the positive-only box empty |
| `zeroCount` | Requires separate preparation | Enter a count of zero |
| `smallPartnership` | Test both limits and all other conditions | Select No |
| `auditRegime` | Check the election and eligible roster | Check representative authority |
| `answer` | Select Yes | Select No |
| `cashDistribution`, `tradeName`, `remittance` | Validate the additional information for this question | Omit the dependent details |

All questions in an active review require an answer. None of these operations grants consent or files anything. Federal targets are one-based pages and zero-based widget indices. California targets are numbered radio fields with choices resolved from the original export options.

## What a clone needs

A normal build uses the files in Git. A user needs a compatible Finance client and installed TaxPrep agent. Building the application, starting the agent and generating a draft do not download public PDFs or require Python. Image reading uses the configured vision provider. Optional publication research is a separate operation and cannot change calculations.

| Location | Supplied by |
| --- | --- |
| TaxPrep `src/CSweet.Agent.Finance.TaxPrep/Rules/<year>.json` and the federal, earned credit and California CSVs | The agent repository. The build embeds these reviewed resources. |
| `src/CSweet.UI/Components/Finance/Forms/ReturnForms<year>.bin` and `TaxLimits<year>.g.cs` in the Finance component | The C-Sweet repository. The client uses the reviewed templates and checks the edition of the agent reply before export. The separate `OfficialTransfer2025.bin` embeds the unchanged agency PDFs, their original field names and the tables needed for an independent calculation. |
| `scripts/return-forms/<year>.json` | The C-Sweet repository. This is the reviewed manifest for rebuilding templates and locating source documents. |
| `artifacts/public-forms/<year>` | Optional, ignored cache of public sources for verification. Never put a taxpayer document here. |

## Rebuilding and checking a release

Use PowerShell 7, .NET 10, restored C-Sweet dependencies, Node.js 22 or later for the 2025 companion checks, and Python 3.13 with pypdf 6.21.4 and ReportLab 4.4.9. From C-Sweet, point `-TaxPrepRoot` at a checkout of the corresponding agent. This command can start with an empty cache.

```powershell
./scripts/Test-TaxEdition.ps1 -Year 2025 -TaxPrepRoot ../CSweet.Agent.Finance.TaxPrep -DownloadPublicForms
```

To prefetch the blank forms and source tables separately, use Python's standard library. Repeat with `--year 2026` for the other edition.

```powershell
python scripts/test-fetch-return-sources.py
python scripts/fetch-return-sources.py --year 2025
python scripts/fetch-return-sources.py --year 2025 --offline
python scripts/build-return-forms.py artifacts/public-forms/2025 --year 2025 --check
./scripts/Test-TaxEdition.ps1 -Year 2025 -TaxPrepRoot ../CSweet.Agent.Finance.TaxPrep
```

Use `--output <folder>` and `-PublicForms <folder>` for a custom cache. Without `-DownloadPublicForms` the annual check only reads cached public documents. NuGet restore may still need package feeds. The downloader derives HTTPS paths only for approved IRS and California FTB documents, rejects redirects and verifies PDF headers, sizes and SHA-256 hashes before caching. A verified file is reused. A changed, unrecognized or corrupt file stops the check and stays untouched. Inspect any agency revision before changing pins. If the agency removes an old file, supply a previously verified copy in the cache. Do not accept new hashes automatically.

The check compares generated limits, imported table data and template bytes, runs the agent harness, passes fresh synthetic replies to the client tests and inspects their exported PDF archives. Reports and examples go under `artifacts/tax-editions/<year>/<run>`. Run live vision checks separately. The fast path uses the last build under `bin/TaxEdition/`. Repeat the gate before release without `-SkipClientBuild`.

## Simplified qualified business income

The 2025 edition at revision 3 adds Form 8995. The annual rules contain both income thresholds, the rate and IRS sources. The field map pins Form 8995 and maps Form 1040 line 13a. TaxPrep and Finance independently reconcile the activity amounts, carryover, income limitation and deduction. The separate wage-only transfer excludes these cases. Recheck the thresholds, applicable return lines, exclusions and loss fields each year. The release test covers a synthetic household with two partnership K-1s, first without a deduction and again with reviewed section 199A amounts.

The 2025 edition at revision 4 adds reviewed passive loss parameters and the original [Form 8582](https://www.irs.gov/pub/irs-prior/f8582--2025.pdf) and [Form 3801](https://www.ftb.ca.gov/forms/2025/2025-3801.pdf) attachments. `ReturnFile.PlanLosses` computes the proposed current-year allocation. `ReturnForms2026.PassiveForms` independently validates Schedule E and generates both sets of loss worksheets. Review the active participation limits, MAGI exclusions, filing exceptions, annual form field names and California conformity before rolling forward. Reconfirm records and refresh state calculations from earlier editions.

`Photo2025AllocatesPassiveLossesAndRejectsStaleConfirmations` exercises two loss properties and two K-1s. `Finance2025RecomputesLossAllocationsAcrossFederalAndCaliforniaForms` checks the actual agent handoff and rejects a shift between properties that leaves totals unchanged. `Finance2025MatchesLiabilitiesAndTaxCapitalToBothMemberCopies` consumes the agent's fixed-share roster. Check the split whole and fractional percentage fields on the California K-1 when updating the field maps.

Revision 5 adds a pinned [2025 Form 4562](https://www.irs.gov/pub/irs-prior/f4562--2025.pdf). Rebuild the verified public cache before running the offline checks. The original form resource also uses the existing [Schedule SE](https://www.irs.gov/pub/irs-prior/f1040sse--2025.pdf) and Schedule 2 sources. Use the generated payroll and residential rules in `TaxLimits2025`. For the next year, review service conventions, recovery period, rounding of annual worksheets, per-person wage caps, family earned income, QBI adjustments and state conformity independently.

`ReturnForms2026.BuildingForms` checks each property's date, basis and Schedule E row. `MemberForms` reconstructs each spouse's Schedule SE from reviewed earnings by recipient. `PartnershipEarnings` checks the separate operating LLC’s K-1 roster against Schedule K. The personal and entity interviews remain separate. The additional rows use the order of the existing alias lists. Missing sections leave manual entries for offline completion. Reject partial or mismatched sections.

`TwoNewRentalsAndTwoMemberReturnsFlowToSeparateSpouseSchedules` and `WindowsOcrSyntheticPhotoToCaliforniaKit` provide synthetic production replies for `Finance2025ReconcilesRentalBuildingsAndSelfEmploymentPerSpouse`. Use the PDFBox option to check round trips including spouse identity, the line 8a skip at the wage cap, building months and the amounts in box 14.

The original forms kit also pins [IRS Schedule B-1, August 2019](https://www.irs.gov/pub/irs-pdf/f1065sb1.pdf) in the 2025 attachment registry. The 2025 cache verifies 25 public files, including [Schedule 3](https://www.irs.gov/pub/irs-prior/f1040s3--2025.pdf). The generic IRS URL is acceptable only for the reviewed digest. Review any replacement before changing the pin. `ReturnForms2026.PartnershipLines` uses the confirmed member order and the maximum direct share. The offline guide rechecks the roster before pairing names, IDs and citizenship with the Part II rows. `Finance2025MatchesLiabilitiesAndTaxCapitalToBothMemberCopies` covers the 50% boundary. `scripts/verify-official-kit.py` checks the XFDF fields and isolates the Form 568 expense statement from other print content.

`TaxCaseHistory.ReadAsync` reads existing private replies only after matching current member and preparer. `FinanceWorkspaceReopensPrivateReturnHistoryAndSeparatesRecordedFilings` reopens retained replies across component changes and checks that a failed refresh clears previous results. Keep historical text readable when a new edition invalidates old exports. Never silently recalculate a prior snapshot with updated rules.

## Testing the 2025 transfer

Use TaxPrep 0.26.0 with this client. `scripts/build-official-kit.py` consumes the same pinned 2025 files including Schedule EIC, Schedule 3 and Schedule B-2 and checks the agent table digests. After reviewing a new edition, regenerate the original form resource separately, inspect each widget and update `ReturnForms2026.OfficialPin` only after verification. Use `--check` for read-only comparison.

```powershell
python scripts/build-official-kit.py artifacts/public-forms/2025 ../CSweet.Agent.Finance.TaxPrep --check
./scripts/Test-TaxEdition.ps1 -Year 2025 -TaxPrepRoot ../CSweet.Agent.Finance.TaxPrep -WindowsOcr
```

The 2025 form profile revision 3 adds Form 540 line 72 and Schedule 3 lines 10 and 15 with their Form 1040 transfer. `ReturnFile.PaymentEvidence` and `WageEvidence.Read` preserve the first version of the wage and activity rows for households with withholding alone. Rows starting with `CA-W2/2` and `CA-E/2` add five amounts after the child count. The order is federal estimates including the applied amount, California estimates, California prior-year amount applied, California extension payment and federal extension payment. Reconcile each component to the case before rounding. Never infer estimates from a larger payment total. Form 1040 line 31 must have matching Schedule 3 evidence. Review drafts retain cents for federal settlements. The official kit calculates using whole-dollar lines.

Run `Finance2025RequiresExtensionEvidenceAndMatchingSchedule3`, `Finance2025ReconcilesPrepaymentsSeparatelyFromW2s` and `Finance2025AddsRoundedPaymentLinesInsteadOfRoundingTheFinalBalance` with the annual fixtures. The `ocr-estimates25` journey includes a W-2, rentals, K-1s, basis limits and both extension payments. `applyToNextYear` in the offline page checks explicit elections against each jurisdiction independently, then updates the downloaded entries. Confirm that blank choices, a partial application and applying all of an overpayment leave the underlying evidence unchanged. The print verifier exercises the partial election with both payment schedules. See [the worksheet instructions](finance-filing.md#personal-payments-and-refunds).

The separate `official forms` request can export a verified household with activities or one partnership LLC. `ReturnFile.WriteActivityOrder` labels the Schedule E rows. `ActivityTransfer2025.cs` in Finance checks the source lines, allocation order, California amounts and selected schedules before the offline kit is available. For a new year review the original PDFs, update `scripts/build-official-kit.py`, field mappings in `OfficialTransfer2025.html` and independent expectations in `scripts/verify-official-kit.py`. Exercise both the table and rate-schedule paths. Keep a separate K-1 per member for each jurisdiction.

`Photo2025TwoRentalsAndTwoPartnershipsStaySeparate` exercises the agent with scripted photo fields. With `-WindowsOcr`, `WindowsOcrSyntheticPhotoToCaliforniaKit` also exercises the synthetic W-2 through the two rentals and two partnership interests. `Finance2025TransfersScheduleEAndMatchedEntityCopies` consumes generated agent output when the release script sets the packet directory. Run the annual script for the cross-repository check. Standalone client tests use local fixtures.

The optional Windows run uses Windows PowerShell 5.1 and local OCR with the agent's fixed synthetic image. The test adapter binds the extracted fields to the image digest and verifies the real attachment reference at the model boundary. The coordinates describe this fixture only. Separately use `Live2025WageImageToFederalAndCaliforniaForms` for model inference with an approved local endpoint. Neither test accepts taxpayer images. The ordinary release check works without Windows OCR.

`verify-official-kit.py` compares the original PDFs byte for byte, checks the offline page against source, runs the repository's transfer functions on synthetic examples in Node, and parses each generated XFDF against the PDF field definitions. It also saves a review ZIP, reopens every editable PDF and checks that it begins with the exact agency file. `verify_filled` compares text, selected widgets, printable appearances and hybrid XFA entries with the expected data. Add `--print-check` to the offline verification command below with pypdfium2 5.13.0 and Pillow 13.0.0 available. It prints the blank and filled forms to memory at 144 dpi and checks for new ink in every expected field rectangle, including each repeated widget and the selected option in each group. This check uses PDFium’s AcroForm renderer. It cannot rule out clipped text or confirm the display in Adobe Reader. With `--browser`, the verifier exercises offline downloads and clearing private details in Chromium.

`scripts/official_pdf.py` compiles the editable field and widget definitions from hash-checked originals for `scripts/build-official-kit.py`. Review any changes to text limits, button export values, XFA bindings and the Form 1040 ID dividers. `OfflineTaxPdf.js` appends updated fields and printable appearances to those originals using these definitions in the extracted page. For a replacement edition, check text fit, checkbox display and all repeated fields in print preview, including in an XFA-aware reader. Keep the blank forms for manual completion if a viewer ignores a change or the guide rejects a value.

For an actual import round trip, supply `-PdfBoxJar path/to/pdfbox-app-3.0.8.jar` to the annual script with Java available. The test checks the [published SHA-512](https://downloads.apache.org/pdfbox/3.0.8/pdfbox-app-3.0.8.jar.sha512) before running the [local Apache PDFBox importer](https://pdfbox.apache.org/3.0/commandline.html). It reloads each synthetic PDF, checks text and button values and confirms the selected widget state. For federal Forms 4562 and K-1 it also checks imported text on the corresponding page widgets and verifies that the viewer has a saved appearance stream. The verifier also uses PDFBox to export fields from the direct downloads for the combined household and partnership examples. The JAR is optional and does not ship with the product. Rendering can differ even when all fields match. Inspect checkmarks and text at print size. Paper acceptance and live electronic filing remain separate.

A passing run verifies the supported draft paths. Remaining work includes federal schedules for additional credits and business activity, state-specific adjustments and official returns, authorized versioned schemas, agency tests, signing, submission and acknowledgments. See [e-file application](finance-efile-application.md).

### 2025 residential assets and member statements

TaxPrep 0.21.0 uses revision 5 without changing the rate table or recovery period. `ReturnFile.RecordBuilding` and `ReturnForms2026.BuildingForms` separately validate whole-dollar basis, available days, asset months and the Schedule E line 18 cross-check. In `|build=` a current-year building uses a month and basis pair followed by at most one new improvement pair. Legacy transfers for a prior building use its four-digit year, month and basis followed by one or two improvement pairs. Zero indicates no Form 4562 for the property. The agent includes each improvement in the loss review fingerprint.

TaxPrep 0.25.0 adds a verified prior register. The new row starts with `h`, followed by one to eight `year:month:basis:method:prior` records separated by `~` and up to two new `+month:basis` pairs. The first asset is the building. In the mixed case, earlier assets flow to line 17 once and 2025 additions to separate rows on line 19i. If only earlier assets exist, check line 18 without emitting Form 4562. Keep existing period and rules digests stable. Earlier transfers remain readable but a new official transfer for an earlier building requires the history.

`scripts/build-residential-table.py` in TaxPrep transcribes outlined artwork from [Publication 946, page 73](https://www.irs.gov/pub/irs-prior/p946--2025.pdf) in thousandths of one percent. Inspect the table when changing the PDF digest. Check the column sums and both resource pins. Keep the July–December printed precision. `ReturnFile.MatchedHistory` and `ReturnForms2026.CheckResidentialHistory` replay full calendar years using opening records, with no catch-up or method change. `PriorAssetReplayRespectsMethodAndRemainingRecovery` checks the final half-month and annual rates. `verify-offline-guide.cjs` checks the downloaded CSV against the mixed-method household.

`ReturnFile.WriteRoster` appends optional `|qbi=` rows after any box 14 rows. `ReturnForms2026.PartnershipStatements` requires one ordinary share, qualified W-2 wage amount and UBIA amount for each member in order. Each signed ordinary share must match box 1. Keep W-2 wages and UBIA nonnegative. Use the signed Statement A and the separate reviewed personal Form 8995 amounts in `WindowsOcrSyntheticPhotoToCaliforniaKit` to check that the partnership return never applies personal limits. Check wages, UBIA, the trade classification and partner adjustments independently. Earlier kits remain separate snapshots.

The offline `businessReview` and `scheduleB` functions in `OfficialTransfer2025.html` require reconciled cash books for the detailed federal questions. Check pages 2–4 when updating this edition. Question 33 can also be reviewed separately. `auditRegime` separates the representative from an authorized election for eligible individuals. Verify the [Schedule B-2](https://www.irs.gov/pub/irs-pdf/f1065sb2.pdf) revision and mapping independently. Part I holds 15 partners. Part IV starts with the 16th. Check the total on Part III line 3 against both sets of K-1s and Schedule B. Keep private data out of the agent transfer.

TaxPrep 0.26.0 appends an optional `|ftb=annual:fee:extension:credit` to the 2025 LLC transfer. Reconcile all four integers with the total before populating Form 568 lines 8, 10 and 12. Verify the line 17 overpayment and the line 18 election in `californiaSettlement`. Check `californiaQuestions` and `californiaEntries` against sides 1–3 and the [FTB instructions](https://www.ftb.ca.gov/forms/2025/2025-568-booklet.html). Keep unsupported branches on the manual path.

Run `ThirtyTwoIndividualsKeepBothK1RostersAndLlcCreditsAcrossRestart`, `Finance2025CarriesTheWholePartnershipRosterIntoTheOfflineKit` and `Finance2025ReconcilesBooksAndSeparatesCashFromDebtRelief` together. In `scripts/verify-official-kit.py`, `roster25` checks the continuation, `election25` checks two individuals and `books25` checks the separate designation. `scripts/verify-offline-guide.cjs` checks the private and redacted downloads and clearing hidden values.

Run `Test-TaxEdition.ps1` with Windows OCR and PDFBox. `WindowsOcrSyntheticPhotoToCaliforniaKit` uses a synthetic photo and retained case. `Finance2025SeparatesPriorBuildingAndStructuralAdditionsOnForm4562` and `Finance2025BindsStatementAToEachReviewedK1` consume the resulting transfers. `verify-official-kit.py` tests the two Form 4562 rows, prior depreciation, both settlements, K-1 box 20, per-recipient statement isolation and print cleanup.

### 2025 partnership books and rental disclosures

`ReturnFile.BooksQuestion` checks the entered ledger and every closing review. `WriteBookRows` adds `|close=` in roster order and `|books=` for the cash, net income and short and long note balances. `ReturnForms2026.ReconcileBooks` independently checks both sides of Schedule L and reconstructs the income analysis, M-1, M-2 and Schedule K. Recheck [box 19 and the analysis rules](https://www.irs.gov/pub/irs-prior/i1065--2025.pdf) and [California conformity](https://www.ftb.ca.gov/forms/2025/2025-568-booklet.html) each year. Reject older transfers with unreviewed withdrawals or falling liabilities. Request a new interview review and transfer for that entity. Keep past downloads separate.

`CashBooksReopenAfterCapitalOrDebtChangesAndKeepDistributionsOutOfProfit` checks corrections through the public callback. `Finance2025ReconcilesBooksAndSeparatesCashFromDebtRelief` consumes the business transfer. The `books25` test checks $6,000 of cash and $200 of debt relief against $6,200 on Schedule K, $26,000 of closing capital and $26,800 of assets. For the household, `OfficialTransfer2025.html` uses `paymentEntries` to require fresh answers to Schedule E questions A and B and a shared line 19 description when applicable. This same function handles Form 1065 Schedule B 16a and 16b independently for each entity. Reject positive Statement A UBIA for a cash-only balance sheet. The Windows OCR tests exercise these entries in the combined rental and partnership kit. Verify printed checkbox appearances in the intended viewer even after successful PDFBox imports.

To exercise the offline controls, run `python scripts/verify-official-kit.py <synthetic-run-directory> artifacts/public-forms/2025 --browser` after the annual test. Add `--windows-ocr` for a run with those fixtures. This optional test needs the Playwright Node module and Chromium. For existing installations set `CSWEET_TEST_PLAYWRIGHT` to the local module directory and `CSWEET_TEST_CHROMIUM` to the browser executable. No browser dependency ships with the kit.

`verify-offline-guide.cjs` opens the verified synthetic guides for `books25`, `improvements25`, `prior25`, `basis25` and `estimates25` in fresh offline contexts. It tests unanswered questions, the warning for outstanding forms, invalidation of stale output, PDF, ZIP and XFDF downloads with and without identity, separation of member details and cleanup. Never run the verification scripts against taxpayer files.

### 2025 partnership losses

`ReturnFile.SetBasis` records the partner's opening outside basis and cash movements independently of item L. The optional last `|basis=` section contains one row for each recipient in order. A zero denotes an income share. A loss row carries the alias, recipient, original loss magnitude, opening federal and California bases, cash contributed and cash distributed. `ReadBasis` checks the roster and redoes the limit. A fully basis-suspended current loss alone does not start Form 8582. `PassiveForms` uses only the current amount admitted plus any separate passive carryover. Preserve both carryovers in the offline review. On an entity return only net book income may be signed in the cash input, and `AddMemberDetails` checks loss percentages when Form 1065 line 23 is negative.

Run `Photo2025UsesActualLossK1FromLlcAndSeparatesBasisFromPassiveLimits` through the annual harness. Check both generated packets against the [2025 partner instructions](https://www.irs.gov/pub/irs-prior/i1065sk1--2025.pdf) and [California Form 568 booklet](https://www.ftb.ca.gov/forms/2025/2025-568-booklet.html). Verify the zero, partial and fully admitted cases and the independent limits in the offline guide.

### 2025 Schedule E carryovers

`ReturnFile.RecordPrior` retains both opening amounts for each alias and recipient. `PlanLosses` binds the 2025 confirmation to the sources and reviewed edition. The optional `|prior=` section follows any payroll rows and requires `|pal`. It contains the ordered rentals and then the K-1 recipients, with both opening balances for each entry, including zeros. `ActivityOrder.Read` rejects mismatched balances, names, ordering and malformed fields. `PassiveForms` recomputes each amount from Schedule E before Finance permits a transfer. Earlier cases require a fresh review if their confirmation predates the changed inputs.

Recheck [2025 IRS instructions](https://www.irs.gov/pub/irs-prior/i8582--2025.pdf), [Schedule E](https://www.irs.gov/pub/irs-prior/i1040se--2025.pdf) and [California instructions](https://www.ftb.ca.gov/forms/2025/2025-3801-instructions.html) for each new edition. Parts IV and V keep current income and losses separate from prior suspensions. Cap Part II by the smaller of the overall rental and combined losses. Allocate the allowance to eligible rental rows in Part VI, then use remaining overall losses for Part VII. Part VIII uses the gross losses from columns (b) and (c) before subtracting the suspended amount. Preserve whole-dollar totals and the line 3 stop condition.

`Photo2025CarriesSuspensionsByRentalAndRecipientThroughTwoPartnerships` tests a state mismatch, redelivery and corrected allocations. `Finance2025MatchesEachPriorLossToItsSourceAndScheduleE` rechecks the actual packets including a profitable rental, a passive K-1 without rentals and a mixed household. `WindowsOcrSyntheticPhotoToCaliforniaKit` produces the additional `ocr-prior25` kit using two children and both actual agent-generated K-1 amounts. The fixed example assumes the released spouse loss reduces the separately reviewed qualified business income. Never infer that adjustment from the loss alone.
