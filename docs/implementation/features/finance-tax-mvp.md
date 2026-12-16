# Tax preparation MVP and future goals

**Decision on December 15, 2026** · Close the 2025 work as a local preparation pilot. The next customer milestone is a tax year 2026 return starting with one W-2, with or without qualifying children, for January 2027. Keep the first state limited to full-year California residents. Federal preparation and California preparation should each show their own readiness.

## What can be demonstrated now

| Case | Evidence | Boundary |
| --- | --- | --- |
| 2025 joint return, one W-2, no children | `wages25` checks the original 1040 and 540 using a synthetic wage record. | Review the completed forms and remaining questions. |
| 2025 joint return, one W-2, two children | `family25`, `ocr-family25` and `live-family25` cover the wage image, confirmation, child and earned income credits, Schedule 8812, Schedule EIC, 1040 and 540. | Vision reads the image. The test supplies the household answers and confirmations. |
| 2026 single or joint wages | `ReturnFile.WageWorksheet` and `WindowsOcr2026PhotoHandsOffConfirmedWagesAndStopsAfterActivities` cover a federal wage draft. | Family data stops this export. The complete 2026 federal and California family packet is still open. |
| Electronic submission | The filing service supports synthetic journeys. | There is no production transmission or acceptance receipt. Saving a PDF does not file a return. |

For a short demo, use the same fictional joint household both times. Its W-2 shows $60,000 wages, $6,000 federal withholding and $1,800 California withholding. The 2025 test expects federal and California refunds of $3,054 and $1,356 with no dependents, or $8,382 and $1,800 with the fixture’s two qualifying children. These are regression values for those exact facts. Never carry them into the 2026 tests.

Use the [filing guide](finance-filing.md) for the interview and the [annual test instructions](finance-annual-rules.md) to reproduce the checks. Use synthetic or redacted documents only for the pilot. Local test builds do not update installed agents.

## January release checklist

1. [ ] **Confirm eligibility before uploading.** Support single and married filing jointly, standard deduction, one W-2 and zero, one or two qualifying children. Ask about filing status, residence and any income or credit outside the supported path. Route unsupported cases to review without silently dropping information or choosing a different filing status.
2. [ ] **Verify one wage record.** Accept a redacted photo or typed boxes. Show the extracted year, wages and withholding beside the source. Require correction or confirmation. Test real-world image quality, rejection of the wrong year, editing, restart and no duplicate wages.
3. [ ] **Finish the family flow.** Ask the necessary child eligibility questions, validate the relevant child and earned income credits, and keep private identities in the local forms step. Recalculate both jurisdictions and invalidate previous approvals after changes.
4. [ ] **Generate and check both returns.** Follow the [2026 rollover checklist](finance-2026-rollover.md) for the figures, final forms and field mappings used here. Test one W-2 with zero, one and two children through the agent, Finance, saved PDFs and print preview. Compare each balance, credit, schedule and required attachment with an independent preparation. Include a balance due and a refund.
5. [ ] **Test the customer experience.** From a clean install, complete the interview, reopen a saved return, make a correction, and retrieve the current documents and status. Show what still needs review, signature, attachment or payment. Verify an available filing route and instructions before calling a packet fileable.
6. [ ] **Release with an accurate promise.** Publish the tested versions through the normal release and Installed Agents paths. A preparation pilot can ship separately from electronic filing. Advertise submission only after [agency onboarding and tests](finance-efile-application.md), explicit authorization, and verified acceptance, rejection, correction and duplicate prevention. Verify costs before promising free electronic filing.

## Later goals

Keep the existing work and its regression coverage. Resume expansion after the simple household path meets the checklist.

| Priority | Goal | Starting point |
| --- | --- | --- |
| 1 | Common 1099 income | Verify domestic 1099-INT entry for 2026. Then add photo extraction and distinct workflows for contractor income, dividends, retirement and broker sales. |
| 2 | More household cases | Head of household, more dependents, multiple employers, itemization and other states. Publish a tested scope for each year and state. |
| 3 | Rentals and partnerships | Resume the [six-return review](finance-annual-rules.md#2025-household-and-two-llcs). Compare both LLCs to an independent preparation from the books. Reconcile member copies, rental depreciation and the household. Verify each filing route. |
| 4 | Broader filing service | Add approved federal and state transmissions, acknowledgments and self-hosted operator guidance as access becomes available. |

Run the supported household regressions before extending an annual profile. Keep year-specific values, official sources and field mappings in their editions. A change to one year must preserve earlier saved returns and their history.

## Verification at closeout

TaxPrep 0.52.0 and Finance forms revision 54 passed 573 TaxPrep tests, 236 Finance tests, 114 synthetic kits and 62 browser scenarios in the 2025 run. The separate 2026 OCR handoff was skipped in that run. The filing simulator passed 16 tests. No agency received data.

| Agent harness scenario | Cases passed | What it demonstrated |
| --- | ---: | --- |
| `Live2025WageImageToFederalAndCaliforniaForms`, `WindowsOcrSyntheticPhotoToCaliforniaKit` | 1 each | Local vision and Windows OCR produced the same family handoff after scripted confirmation. |
| `Finance2025OfficialKitUsesOriginalFormsAndOfflineInputs` | 3 | Finance generated the local guides. The two one-W-2 browser cases verified downloads and clearing private entries. |
| `CashBooksReopenAfterCapitalOrDebtChangesAndKeepDistributionsOutOfProfit`, `MemberImport2025OrdinarySharesReachBothSpousesWithoutGuaranteedPayments`, `Finance2025MatchesOrdinaryPartnershipIncomeWithoutServicePayments` | 1 each | The existing LLC examples carried service partner distributions through to the household without inventing guaranteed pay. |
| `ConfirmedW2ToLinkedCaliforniaSimulationsSurvivesRestart`, `MixedMembersPreserveOrdinaryShareWithoutInventingServicePay` | 4 and 1 | The simulator received the agent's output, retained linked cases and checked the member amounts. |
