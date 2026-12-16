# 2026 tax return rollout checklist

See the [January MVP checklist and future goals](finance-tax-mvp.md) for release scope and priorities.

**Current scope** · TaxPrep and Finance can prepare selected 2026 worksheets and PDF drafts. The 2025 offline companion has no 2026 equivalent yet. Keep the 2026 filing action unavailable until the relevant return and submission checks below pass.

Start in the C-Sweet repository with a matching TaxPrep checkout. Set `$agent` to its path. Use synthetic cases only. For dependencies, project ownership and how to rebuild resources, see [annual rules](finance-annual-rules.md). For the interview and limitations, see [filing guide](finance-filing.md#private-federal-wage-draft-for-2026) and TaxPrep `docs/coverage-2026.md`.

## 1. Reproduce the starting point

```powershell
$agent = (Resolve-Path ../CSweet.Agent.Finance.TaxPrep).Path
python scripts/tax-rollover.py 2025 2026 --tax-prep-root $agent --check
./scripts/Test-TaxEdition.ps1 -Year 2026 -TaxPrepRoot $agent -DownloadPublicForms
```

- [x] A reviewed 2026 edition exists in TaxPrep. The generated Finance limits match its fingerprint.
- [x] Verify the pinned forms, California table, federal wage table and standalone Form 1040 template. The annual check rebuilds both wage resources in memory.
- [x] Pass synthetic TaxPrep replies to Finance and inspect the draft PDFs, including household, partnership, state worksheet and activity cases. Reopen the standalone single, joint and zero-balance wage PDFs and verify every widget.
- [x] On Windows, repeat the 2026 command with `-WindowsOcr`. Check that the confirmed synthetic photo produces `wage-drafts/synthetic-worksheet.txt` in a fresh run, Finance consumes it, and `synthetic.pdf` passes both pages and all 207 field checks. Confirm that adding two properties and two K-1s closes the wages-only path. See [how to reproduce the handoff](finance-annual-rules.md#rebuilding-and-checking-a-release).
- [x] Verify the federal wage draft’s payment section. With the synthetic photo, check $6,721 of withholding, $1,096 of estimates and prior payments, $5,299 in tax, a $1,618 refund and $900 applied to 2027. Verify an undecided allocation, full refund, full application, exact payment, amount owed and rejection of excessive allocations. These checks cover only the restricted wage draft.
- [x] Verify the 2026 photo handoff with `-LiveVision` alone. The [local model run](finance-annual-rules.md#run-the-production-image-prompt-locally) passed with the synthetic image, all nine wage PDFs and the activity restriction. Repeat for the intended provider at release.
- [ ] Before enabling the Schedule SE recipient review, verify the year's wage cap in the payroll edition, boxes 3 and 7, lines 8a through 10 and the skip at the cap. Update `ReturnFile.SocialReviewKey` and `FinanceTaxInterview.ReadSocialJobs` together. Exercise one earner, both earners, a changed statement and the manual totals. Keep the 2025 release fixtures intact.
- [ ] Before enabling the optional 2025 withholding review in a new year, confirm payment definitions and affected lines in both jurisdictions. Update `ReturnFile.WithholdingOnly` and `FinanceTaxInterview.ReadWithholding` together. Recheck two jobs, an outdated total, existing estimates and a corrected W-2. Keep full entry available.

The checked items were reverified December 15, 2026 with TaxPrep 0.51.0 using a freshly built Finance client and `-SkipClientBuild`. Repeat the command above with a full build for release. Keep `agent.trx`, `client.trx`, draft archives and `wage-drafts/` under the same `artifacts/tax-editions/2026/<run>/`.

- [ ] For the 2026 official forms, repeat [the W-2 recovery and corrected household comparison](finance-annual-rules.md#verify-w-2-recovery). The 2026 test currently checks two manually confirmed jobs through the federal wage worksheet.
- [ ] Check the new [cash accounting loss test](finance-filing.md#cash-accounting-for-a-2025-llc-with-a-loss), member definitions, exceptions and election rules for 2026. Repeat the [linked six-return test](finance-annual-rules.md#2025-household-and-two-llcs) with the new forms, including the combined California supplement for each member. Repeat `ordinary25` without guaranteed payments and check boxes 1, 4a–4c and 14A separately against both filers’ Schedules E and SE.
- [ ] Check `BusinessAssembly.partnershipFiling.calendar` against the 2027 filing calendar for tax year 2026. Confirm the ordinary and extended deadlines separately, the [election and first K-1 delivery review](finance-filing.md#filing-a-prior-year-llc-return-now), the Form 568 penalty and balance lines and the two California payment vouchers. Run timely and late first filings for both LLCs.
- [ ] Recheck annual tax on both fixed profit and fixed loss shares. Confirm the new year’s California treatment of a line 18c expense before enabling the [basis and passive sequence](finance-annual-rules.md#annual-tax-on-a-partnership-loss). Run the expense, excess, zero-basis and sign-change scenarios with the new forms.

## 2. Review changes before copying any 2025 behavior

- [ ] Recheck federal K-1 and Form 8082 instructions alongside the California Schedule K-1 (568) member disclosure instructions. Review `PersonalAssembly.memberFiling`, the [statement placement](finance-annual-rules.md#verify-filing-separately-from-a-k-1-match) and identity fields. Test both filed and only federal filed, including a changed status, two members in the same LLC and a household with two LLCs.

- [ ] [Stage both principal activity lists](finance-annual-rules.md#updating-principal-activity-codes) from the final 2026 instructions. Review removed, renamed and agency-specific codes. Pin the reviewed edition and verify offline corrections.

- [x] Generate the draft field comparison from the pinned public PDFs. With forms revisions 21 and 3, 15 field numbers on Form 1040 and 66 on Schedule E are assigned to a different line than in the prior edition. Compare page and field number together. Identical positions can have different meanings.
- [x] Check placement of the mapped numeric amounts on Form 1040, Schedule E, Form 1065 and Schedule K-1 in both years’ generated drafts. The [printed box checks](finance-annual-rules.md#comparing-two-draft-form-editions) verified 162 positions in 2025 and 163 in 2026. In the 2026 draft, verify the two interest rows for each property, the rental totals on page 2 and the combined total on page 3. Repeat after any template update.
- [ ] Review the changed lines against the printed forms and instructions. Start with Schedule E properties and partnership allocations, then check the Form 1040 totals that depend on them. Record tests for each change. Review the five missing draft maps separately. A passing placement check says nothing about the legal effect of an entry.

```powershell
python scripts/fetch-return-sources.py --year 2025
python scripts/fetch-return-sources.py --year 2026
python scripts/compare-return-forms.py 2025 2026 --output artifacts/rule-review/2026/field-review.md
```

The first two commands reuse verified files and fetch missing blanks. Add `--offline` to each to require the cache. The last command refuses to overwrite notes. Choose a new file for another revision or omit `--output` to print a fresh comparison.

- [ ] Recheck federal box 19 codes and ordering, California member line 19 totals, debt and contribution fields and the annual tax adjustment. Validate `memberMatch.distributions` against the new K-1s, including one cash-only and one service-payment example. Do not infer opening basis from capital or reuse a prior household's amounts.
- [ ] Compare the two rule files. Review each retained, expired or new rule against the final instructions. Record publication, tax year, revision, URL, checksum and affected tests. Keep the existing 2026 edition. Staging a new rule file over it would discard reviewed work.
- [ ] Check the [2026 Form 1040](https://www.irs.gov/pub/irs-pdf/f1040.pdf) line by line. In particular, review 24a–24c including Form 1062, 32b and Schedule 3-A. Reconcile payments against 24c. Explicitly stop unsupported cases. Recheck against [IRS instructions](https://www.irs.gov/instructions/i1040gi) when the page covers 2026.
- [ ] Review the [federal tables](https://www.irs.gov/pub/irs-pdf/p1040.pdf), credits, deductions, payroll, residency, California conformity and carryovers. Test below, at and above each boundary. The wage table covers a limited range and two filing statuses.
- [ ] Update TaxPrep `Rules/2026.json`, its revision and tests. Use a shared calculation when both projects need the same formula. Regenerate limits with `--write` only after reviewing the rule diff. Recheck the previous year unchanged.

```powershell
$rules = Join-Path $agent src/CSweet.Agent.Finance.TaxPrep/Rules/2026.json
python "$agent/scripts/tax-edition.py" compare 2025 $rules
python scripts/sync-return-checks.py $rules --year 2026
```

## 3. Complete each return path

For each row, confirm the agency sources, interview questions, calculation and limitations, line mapping, attachments, printed pages and correction behavior. Test a supported case and a case that must stop. Record the evidence before checking the row.

- [ ] **Household** · W-2 photos for both spouses, multiple employers, duplicate and corrected forms, dependents, child and care credits, earned income, interest, itemization, employee deductions, additional taxes and minimum tax.
- [ ] **Multiple employers** · Follow the [annual Social Security review](finance-annual-rules.md#annual-social-security-review). Confirm the employee rate and wage cap, repeat-employer handling, Schedule 3 payment fields and print position, both Schedule SE wage totals and the Form 2210 withholding rule. Repeat the extension, change-of-recipient and two-partnership cases.
- [ ] **Additional taxes** · Follow the [annual additional tax and family credit checks](finance-annual-rules.md#annual-additional-tax-and-family-credit-checks). Both editions have draft maps for Forms 8959 and 8960. The 2026 Schedule 2 draft maps eight fields and the 2025 draft maps four. Review employment, self-employment and investment taxes separately against the 2026 instructions. Recheck 25c, the order on Form 8959, both sides of every threshold, zero investment income above the threshold and the change in the child credit. Require a 2026 packet that passes the original-form and print checks before marking this complete.
- [ ] **Qualifying children** · Follow the [annual dependent review](finance-annual-rules.md#annual-dependent-review). Check the new 1040 columns, Schedule EIC age shortcut and months, Schedule 8812, California exemptions and care rules. Re-measure the dependent positions on all three forms and test swapped columns. Test a newborn, the January 1 age boundary, different student and disability answers by child, and a changed count that must stop. Repeat the print and privacy checks for both returns.
- [ ] **Rentals** · Two properties, depreciation by asset and date, improvements, prior deductions, basis, passive loss limits and separate California carryovers. Check both Schedule E pages and all applicable statements.
- [ ] **Partnerships** · Two separate LLC cases with reconciled books, ownership, disclosures, elections, distributions, capital accounts and one K-1 per member. Feed each actual K-1 to its correct household recipient. Verify self-employment and qualified business income treatment.
- [ ] **Prior-year loss records** · Compare the alias, recipient, jurisdiction and source year separately. Use only verified `PassiveSuspended` for opening passive balances. Keep `BasisSuspended` distinct from both closing basis and passive losses. Reconcile edited and replaced records before any future import.
- [ ] **Rental business income** · Review the [Form 8995 workflow](finance-annual-rules.md#review-rental-eligibility-in-the-household) and the edition’s instructions. Match the applicable QBI rate and limit, allowed losses, ordering, source identity and any new elections in both the agent and Finance.
- [ ] **Independent comparison** · Recheck each [household calculation](finance-annual-rules.md#compare-the-household-with-opentaxsolver) against a verified reference for the new year. Review lines 14a and 14c, the gross allocation confirmation, code AJ and the self-employment rounding independently. Never reuse the 2025 calculator, results or known rounding difference for another edition.
- [ ] **Member obligations and signer details** · Review the [annual disclosure tests](finance-annual-rules.md#check-the-partnership-disclosures). Recheck the K-1 questions for each agency, box 20 code order and statement content, the 568 signature section and the recipient instructions. Confirm that a related person and a member can give different answers. Carry the reviewed activity and obligation rules into the household comparison. Test a marked but missing statement and a successful replacement with both LLCs. Derive manager shares and statement rows from the new edition’s book fixtures, following `partnership_reference_2025.Books`. Rebuild the six-return benchmark against the correct edition before accepting its field inventory.
- [ ] **Partner outside basis** · Follow the [basis checks](finance-annual-rules.md#2025-partnership-losses). Compare both opening balances and every cash movement. Verify independent closing basis, basis suspensions and passive losses even when state and federal totals agree. Keep prior basis suspensions separate until the release calculation and reporting are supported.
- [ ] **Allocation rows** · Follow the [annual allocation row checks](finance-annual-rules.md#annual-allocation-rows) for Form 8582 and FTB 3801. Verify the number and printed order of rows for each year. Include two rentals and two losing partnerships, different state activity counts and overflows.
- [ ] **Fixed member shares** · Leave `MemberWorkflows.json` field `Agreement` unset until the year's 1065 line 23, K-1 items J through L and boxes 1, 4, 14 and 20, Statement A and the state adjustment are checked together. Compare published example amounts and replay the fixed-share interview with changed books, cancellation and a restarted approval. Verify both LLCs and household transfers before enabling `fixed-cash-full-se` for that edition.
- [ ] **Form 8995 identity and amounts** · Verify the target [linked member workflow](finance-annual-rules.md#build-the-form-8995-proposal) for a single business per filer, shared deductions and qualifying rentals. Check the direct `qbiMembers` order, each recipient’s deductible tax, Statement A and the name and identifier copied from Schedule E. Swap two rows while keeping the total unchanged. Recheck manual entry and the simulator with the same confirmed files.
- [ ] **Owner-approved K-1 imports** · Compare the target year's 1065, 568 and Schedule E rules for signed income, payments, box 14 and California adjustments. Reconcile the new projection with both entity replies and the manual household control. Only after review, register the edition and rule revision in TaxPrep’s `MemberWorkflows.json` and enable the corresponding Finance controls. Leave `Qbi` null until Statement A, Schedule SE and Form 8995 match the manual control. Replay all `MemberImport2025` scenarios with target-year data and retain the cross-year rejection. For `gross-income-by-filer`, review the allocation rule, verify the owner’s gross amounts against the new box 14 instructions, test a gross-only correction and reconcile both ownership cases through the printed PDFs. Keep the single-business option if only that path has passed.
- [ ] **Separate passive balances** · Follow the [annual passive loss checks](finance-annual-rules.md#annual-passive-loss-checks). Reconcile both jurisdictions’ prior balances, service payments, K-1 offsets and the new ending balances by activity.
- [ ] **Business activity and section 704(c)** · Recheck [partnership disclosures](finance-annual-rules.md#check-the-partnership-disclosures) against the new IRS and FTB instructions. Verify both code slots with and without Statement A, independent AJ allocations for a profit and a loss, statement order, recipient isolation, and the two agencies’ beginning and ending balance fields. Enable each method only after comparing the saved and printed forms.
- [ ] **K-1 item C** · Review the target Form 1065 instructions, [service centers](https://www.irs.gov/filing/where-to-file-your-taxes-for-form-1065), electronic entry, paper eligibility and K-1 field placement. Update `BusinessAssembly.filingCenter` and `FilingFields.K1.center` together. Check named, blank and large rosters, member-only ZIPs, electronic, paper and manual choices. Verify that a filing method never changes submission history.
- [ ] **Federal paper eligibility** · Check the new year’s [return-count rules](https://www.ecfr.gov/current/title-26/section-301.6011-3) and waiver procedure. Review `partnershipFiling.count`, its authority URL, income, information, employment, excise and other categories, and both thresholds. Count a prior-year 1065 due in the target calendar year once. Run `test-print-assembly.py` and the linked browser and print tests on both sides of the threshold. Inspect each company guide and each K-1. Update `partnershipFiling.k1Print` and `paperEntry` with the edition validator. Compare the downloaded blank to the new IRS original and test unavailable fonts and long entries. Inspect the actual-size print with a licensed typeface against the new instructions and verify California filing separately.
- [ ] **LLC delivery** · [Recheck the partnership filing rules](finance-annual-rules.md#updating-partnership-filing-instructions) for the target year. Verify the form answers, electronic filing thresholds, signatures, printed destinations, waiver and payment routes. Compare with the prior year independently of personal returns.
- [ ] **Paper checklist** · Recheck the [IRS Form 1040 addresses](https://www.irs.gov/filing/where-to-file-addresses-for-taxpayers-and-tax-professionals-filing-form-1040), [FTB directory](https://www.ftb.ca.gov/help/contact/mailing-addresses.html) and both annual instructions. Review `PersonalAssembly.postal` including the balance lines, vouchers, signatures, method choices, USPS scope, mandatory e-pay and any conflicting sources. Confirm that address changes, split refunds, already-submitted returns, private checklist printing and cleanup are tested.
- [ ] **Nonpassive partnership losses** · Review `PersonalAssembly.partnershipLoss` against final Schedule E, Schedule SE, Schedule 8812 and California Form 3801. Recheck the [2025 worked example](finance-filing.md#nonpassive-losses-and-spouses), direct loss column, stopping rule, rounding, earnings by spouse, limitations and California adjustment. Verify the short and full schedules, named recipients, return attachments and private loss export through the agent harness.
- [ ] **K-1 box 14** · Review the [nonfarm self-employment worksheet](finance-annual-rules.md#nonfarm-self-employment-items) and the target year’s member classifications. Test net losses, zero earnings, gross income and mixed treatment on the same roster.
- [ ] **Partner and member instructions** · Replace both sources and check every reported item against the new year’s instructions. Run the [private download checks](finance-annual-rules.md#recipient-instructions) before releasing any member copies.
- [ ] **California LLC annual tax** · Follow the [annual tax checks](finance-annual-rules.md#california-annual-tax-checks). Reconcile the business, each resident member and the household. Retest corrections, statement privacy and the separate payment record.
- [ ] **Guaranteed payments for services** · Follow the [annual service payment checks](finance-annual-rules.md#annual-service-payment-checks). Recheck 2026 boxes 4, 14 and 19, federal and California expense lines, both capital reconciliations and the section 199A exclusions. Verify two separate spouse transfers, one member without a payment and a correction. Keep unreviewed service or capital payments outside the official transfer.
- [ ] **LLC and recipient copies** · Recheck `BusinessAssembly.supportingSheets` with the 2026 instructions and [separate statement tests](finance-annual-rules.md#separate-llc-and-recipient-copies). Compare both LLC packets and every member copy. Reject stale facts, incorrect recipients, missing confirmations and outstanding items.
- [ ] **Operating expenses** · Follow the [annual attachment checks](finance-annual-rules.md#annual-attachment-checks). Verify both years’ federal and state source lines and any different treatment. Test a full category list, an expense replacement, a missing statement, and a zero total. Confirm the two statements print with the correct entities and stay out of member downloads.
- [ ] **Schedule P business income** · Review `minimumTax.california.businessExclusion` against the [annual minimum tax checks](finance-annual-rules.md#minimum-tax-for-2025-california-residents). Reconcile income and adjustments across Schedule E, Schedule 1, Schedule SE, Schedule CA and the two California K-1s. Verify the receipts limit, independent rental decisions, attributable deductions, worksheet-only case and saved Schedule P with tax due. Clear approval after a member or rental change.
- [ ] **Member receipts** · Follow the [annual California member receipts review](finance-annual-rules.md#annual-california-member-receipts-review). Check both K-1 columns, field formatting, interest rules, zone disclosures and each recipient’s statement. Carry one share per owner to the household with two rentals. Test a joint return one cent below, at and above the 2026 Schedule P threshold. Keep the new workflow off until the year’s forms and instructions are verified.
- [ ] **California** · Review [FTB forms by year](https://www.ftb.ca.gov/forms/). Complete Form 540, California adjustments, Form 568, member schedules, fee and annual tax. Verify e-file obligations, any waiver and paper attachment rules.
- [ ] **Home and renter’s credit** · Follow the [annual residence review](finance-annual-rules.md#annual-residence-and-credit-review). Verify when to ask about the 2025 resident return, physical address, suffixes and prior names. Recheck 2026 AGI cutoffs, rent period, homeowner exemptions, Schedule P ordering and tax after care credits. Test blank and changed addresses, the separate private record and federal copy privacy.
- [ ] **Other jurisdictions** · Track individual and business coverage separately for every applicable state, DC, territory and locality. Record residency, sourcing, reciprocal credits, official forms, no-return exceptions and remaining gaps. Rate comparisons alone cannot establish filing readiness.
- [ ] Review the [final Form 540 balance](finance-filing.md#check-the-final-california-household-balance) against the new instructions. Update `Payments.personal`, both dates, the charge field and the line 98 election. Confirm `test_resident_interest_and_payment_edition` and the refund, offset and payment cases using the new forms.
- [ ] **Estimated tax** · Review [the installment policy](finance-annual-rules.md#annual-estimated-tax-review) against the 2026 Form 2210 and FTB 5805 editions. Confirm regular effective dates including weekends, exception thresholds, 2025 tax and withholding definitions, new refundable credits, current-year-only limits, installment percentages and mandatory attachments. Check federal line 24c and any special treatment of installment tax separately. Repeat the refund with late payments and the same amounts paid early.
- [ ] **Settlement** · Extend the federal wage checks to the full household and state returns. Test refunds, allocation to 2027, direct deposit, $0, outstanding balances, late charges and payments already made. Recheck voucher eligibility, government destinations and e-pay requirements for 2026 before enabling them.

## 4. Package the private companion

- [ ] Stage the partnership interview once. Compare the candidate to the 2025 interview with the commands below.
- [ ] Recheck the final 2026 Schedule K line 16 and K-1 attachment fields, both K-2 exceptions, partner types, foreign activity, standing requests and the K-3 notice timing and wording. Replace the staged `partnerNotice.extendedLast` marker with the reviewed 2027 cutoff. Confirm that any request stops the no-request flow. Inspect each member ZIP and both entity print sets for misplaced notices. See [partnership configuration](finance-annual-rules.md#updating-a-partnership-interview).
- [ ] Review changed branches and source hashes. Promote the reviewed flow to `scripts/return-forms/flows/2026.json` and register it in the forms manifest.
- [ ] Review the inventory below. Resolve each difference by adding the 2026 source and mapping, documenting its replacement, or explicitly narrowing coverage. Confirm field names, geometry, radio exports, print order and which pages stay with the user.
- [ ] Review `memberDelivery` and `memberInstructions` against the current federal and California K-1 codes and notice rules. Check initial and prior K-3 notice delivery separately from a filed Schedule B-2 election. Verify each recipient’s actual PDFs with `verify_delivery`.
- [ ] Recheck `memberMatch` against both final K-1s, Schedule E and the applicable QBI and Schedule SE rules. Pass each actual member ZIP to the household guide in both ownership cases. Recheck Statement A, the California receipt supplement, the minimum tax worksheet and clearing an imported amount after a correction. Reject prior-year templates, the wrong spouse, stale amounts and changed PDFs. Follow the [offline comparison checks](finance-annual-rules.md#verify-the-household-against-the-actual-member-downloads).
- [ ] Check `prepared.federalCopyFolder`, `deposit.editable` and the new agency split form against the [annual refund checks](finance-annual-rules.md#annual-refund-instructions). Compare ordinary and private downloads for federal copies, election changes and bank detail isolation. Verify the copies are identical where required and absent for an exempt return.
- [ ] Review `prepared.savedCheck` for both annual assemblies. Confirm the new writer’s revision IDs and federal copies. Reject stale fields, swapped members and changed statements. Repeat the [saved return comparison](finance-annual-rules.md#reconcile-the-saved-forms) on the final downloads.
- [ ] Set `prepared` in both assemblies using the new main form IDs and signature pages. Check the household, LLC and separate member ZIPs with `verify_prepared` and `verifyPrepared`. Reopen the filled forms and verify the required federal copy, notices, statements and state filing rules against final instructions.
- [ ] Configure each assembly's `originals` policy with the final federal and California instruction URLs. Check `verify_originals` against every public template, including each rental and K-1 copy. Recheck recipient topics such as box 20 code AJ, confirm the final California attachment rules, and import and re-export all six returns with `-PdfBoxJar`. Reconcile both the original labels and numeric states for radio buttons.
- [ ] Extend the year-specific companion compiler, checks and embedded resources. Select them by the validated return year. Reject mismatched years and stale fingerprints. Keep prior return history readable.
- [ ] Rebuild the printed W-2 specimen for 2026. Repeat the [two-company reconciliation](finance-annual-rules.md#reconcile-the-saved-forms) from the three real harness replies. Independently check the new tax worksheets, changed fields, unused boxes and six print sets. Keep the 2025 comparison runnable.
- [ ] Extend `-WindowsOcr` from the 2026 federal wage draft to all supported 2026 returns. Enable `-Browser` and `-PrintCheck` for the 2026 companion when it exists. Those two options currently require 2025.

```powershell
python scripts/partnership_review.py stage 2025 2026
python scripts/partnership_review.py compare 2025 artifacts/rule-review/2026/partnership.json
```

## 5. Release by verified capability

- [ ] From a clean checkout, fetch reviewed sources once, then rerun with the cache offline. Run both years through the harness, including the full photo → household → two rentals → two LLCs → member documents → updated household journey. Validate independently calculated totals and rendered pages. Verify that edits invalidate old downloads, revisiting history preserves versions, and private data stays local.
- [ ] Compare each supported return with independent reference results and obtain tax and form review. Resolve missing required fields, signatures, attachments and filing instructions before changing any review-only label.
- [ ] Verify [filing service readiness](finance-efile-application.md) separately for each jurisdiction, year and return family. Require applicable approvals and agency test evidence before transmission. Exercise rejection, correction, duplicate prevention and acknowledgement history. Keep paid and filed statuses separate.
- [ ] Synchronize agent manifest, versions and release notes when changing TaxPrep. Test and package the release, then use Installed Agents updates. Record the supported scope and any skipped tests in the release notes.

## Inventory from the two repositories

The comparison uses source IDs, so a renamed file for the same table is counted once. A shared ID says nothing about changed values, form layouts or legal applicability. Review new programs even if no prior-year key exists. Use `--refresh` in place of `--check` to update only the inventory below. It preserves the checklist and never activates rules.

The configuration table also compares individual workflows inside the two assemblies, payment lists and the standalone wage draft. Shared method names can have different parameters. Review changed inputs even if both columns show the same name or entry count. An absent configuration means that part of the forms kit still needs a decision. A standalone wage draft does not cover the household workflow.

<!-- tax-rollover:begin -->
| Inventory | 2025 | 2026 |
| --- | --- | --- |
| TaxPrep rule revision | 7 | 1 |
| Forms revision | 54 | 3 |
| Pinned public sources | 37 | 13 |
| Partnership interview | reviewed r5 | absent |
| Official transfer bundle | present | absent |

- **Source IDs** · 2025 only (24) · `1040V`, `2441`, `4562`, `6251`, `8582`, `8888`, `8995`, `A`, `B`, `B1`, `B2`, `CA3506`, `CA3522`, `CA3582`, `CA3588`, `CA3801`, `CA540`, `CA568`, `CAAdj`, `CAK1`, `CAP`, `EIC`, `S3`, `table.Residential`
- **Form mappings** · 2025 only (5) · `8995`, `CA540`, `CA568`, `CAK1`, `S3`
- **Forms configuration** · 2025 only (21) · `AnnualTaxFields`, `BusinessAssembly`, `CareFields`, `CareOrganizations`, `DependentFields`, `DepositFields`, `EmployeeDeductions`, `FilingFields`, `InterestSchedule`, `MemberReceiptFields`, `MinimumTaxFields`, `PartnershipReview`, `PassiveAdjustmentFields`, `PassiveAllocationFields`, `PassiveAllocationRows`, `Payments`, `PersonalAssembly`, `PersonalDeductions`, `ServicePaymentFields`, `SocialSecurityFields`, `VoucherFields`
- **Forms configuration** · 2026 only (1) · `WageDraft`
- **TaxPrep rule sections** · 2025 only (8) · `Bank`, `EarnedCredit`, `FederalTableSha256`, `Itemization`, `Passive`, `Qbi`, `ResidentDefaults`, `Residential`

| Configuration | 2025 | 2026 | Next review |
| --- | --- | --- | --- |
| Business · `activityCodes` | `partnership-activity-v1` | absent | Review for 2026 |
| Business · `annualTax` | `fixed-profit-or-loss-shares-v2` | absent | Review for 2026 |
| Business · `businessActivity` | `single-ordinary-trade-v1` | absent | Review for 2026 |
| Business · `cashLoss` | `current-nonfarm-fixed-v1` | absent | Review for 2026 |
| Business · `federal` | 4 entries | absent | Review for 2026 |
| Business · `federalStatements` | 3 entries | absent | Review for 2026 |
| Business · `filingCenter` | `partnership-item-c-v1` | absent | Review for 2026 |
| Business · `memberDelivery` | `individual-k1-delivery-v1` | absent | Review for 2026 |
| Business · `memberInstructions` | `member-instructions-v1` | absent | Review for 2026 |
| Business · `memberReceipts` | `year-end-interest-v1` | absent | Review for 2026 |
| Business · `nonfarmAllocation` | `review-gross-shares-v1` | absent | Review for 2026 |
| Business · `nonfarmEarnings` | `ordinary-share-or-zero-v2` | absent | Review for 2026 |
| Business · `obligations` | `recognized-payments-v1` | absent | Review for 2026 |
| Business · `originals` | `paired-xfdf-v1` | absent | Review for 2026 |
| Business · `partnershipFiling` | `original-ca-partnership-usps-v1` | absent | Review for 2026 |
| Business · `prepared` | `filled-agency-v1` | absent | Review for 2026 |
| Business · `servicePayments` | `ordinary-services-v1` | absent | Review for 2026 |
| Business · `signer` | `member-contact-v1` | absent | Review for 2026 |
| Business · `state` | 2 entries | absent | Review for 2026 |
| Business · `stateStatements` | 1 entry | absent | Review for 2026 |
| Business · `supportingSheets` | `identified-llc-statements-v1` | absent | Review for 2026 |
| Business · `unrecognizedBalances` | `verified-zero-704c-v1` | absent | Review for 2026 |
| Household · `dependentCare` | `work-related-care-v1` | absent | Review for 2026 |
| Household · `dependents` | `qualifying-child-v1` | absent | Review for 2026 |
| Household · `deposit` | present | absent | Review for 2026 |
| Household · `federal` | 19 entries | absent | Review for 2026 |
| Household · `installments` | `regular-calendar-v1` | absent | Review for 2026 |
| Household · `memberFiling` | `consistent-llc-k1-v1` | absent | Review for 2026 |
| Household · `memberMatch` | `positive-ordinary-statements-v5` | absent | Review for 2026 |
| Household · `minimumTax` | `ordinary-income-v1` | absent | Review for 2026 |
| Household · `originals` | `paired-xfdf-v1` | absent | Review for 2026 |
| Household · `partnershipLoss` | `cash-outside-basis-v3` | absent | Review for 2026 |
| Household · `postal` | `original-resident-usps-v1` | absent | Review for 2026 |
| Household · `prepared` | `filled-agency-v1` | absent | Review for 2026 |
| Household · `rentalQbi` | `direct-162-current-year` | absent | Review for 2026 |
| Household · `residence` | `ca-resident-v1` | absent | Review for 2026 |
| Household · `socialSecurity` | `w2-excess-v1` | absent | Review for 2026 |
| Household · `state` | 5 entries | absent | Review for 2026 |
| Household · `surtaxes` | present | absent | Review for 2026 |
| Payment · `business` | 1 entry | absent | Review for 2026 |
| Payment · `personal` | 2 entries | absent | Review for 2026 |
| Standalone · `WageDraft` | absent | `wages-only-v1` | Check new flow |
| TaxPrep · `Form 8995 from Statements A` | `gross-income-by-filer` | absent | Review for 2026 |
| TaxPrep · `K-1 box 19 cash` | `partner-services-v1` | absent | Review for 2026 |
| TaxPrep · `K-1 import` | `ca-ordinary-1065` | absent | Review for 2026 |
| TaxPrep · `Schedule E to Form 8995` | `direct-162-current-year` | absent | Review for 2026 |
<!-- tax-rollover:end -->
