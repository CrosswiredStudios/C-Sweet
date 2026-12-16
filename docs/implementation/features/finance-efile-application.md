# C-Sweet e-file application and testing plan

Reviewed December 13, 2026 for tax year 2026. The operator has no approval on record. Release status is **review drafts only**. The [Finance guide](finance-filing.md) covers free external options and their limitations.

## Start the application

1. Choose the legal entity that will operate the software and transmission service. Gather its legal name, EIN, business structure, locations, contact information and the people authorized to act. The operating firm's application covers its role as provider. The LLCs whose returns the product prepares are separate tax cases.
2. Start at [IRS E-file Provider Services](https://www.irs.gov/tax-professionals/e-file-provider-services) and select **Access e-file application**. Each principal and responsible official needs their own e-Services access. Complete the identity checks on the official site. Use **Individual** on the organization screen to start an application for a new firm TIN. For a firm already listed, inspect the existing application and resume or revise it where applicable.
3. Choose **New Application → e-file Application**. Start **Firm Information** using the firm's records. Save and resume later if needed. Follow the [IRS application tutorial](https://la.www4.irs.gov/PeopleBooks/tutorials/IEP/ESAM/Creating%20Your%20Application%20to%20Become%20an%20Authorized%20IRS%20e-file%20provider.pdf) and the live prompts.
4. For **Provider Options**, review **Software Developer** for building the filing software, **Transmitter** for sending directly to IRS MeF and **Online Provider** as the secondary option for taxpayer self-preparation, including downloadable software. Include the individual 1040 and partnership 1065 products where prompted. If a separate service prepares and originates clients' returns, review **Electronic Return Originator** and applicable preparer requirements. Confirm the combination with the [IRS e-help Desk](https://www.irs.gov/e-file-providers/e-help-desk-for-tax-professionals) at **866-255-0654** before signing if options are missing or the business model differs.
5. List all required principals, responsible officials and a primary contact. Each person should personally complete the applicable suitability questions and agreements using their own credentials and PIN. Check the summary for outstanding actions. Only an authorized person may submit. Save the tracking number and submission date privately.
6. Follow the [IRS suitability instructions](https://www.irs.gov/e-file-providers/become-an-authorized-e-file-provider). If fingerprinting is required, after submitting use the appointment link under **Terms of Agreement Signature(s) & Personal Information** on the application summary. Monitor the application and correspondence for follow-up. A saved draft does not start the approval clock. Allow up to 45 days for review after submission.
7. After acceptance, verify the actual provider roles, EFIN and applicable test ETINs. Ask e-help about software IDs, secure mailbox access, testing contacts and communications testing for each product. Keep those details in restricted storage. A safe development update is simply the status and the approved role or product names.

An [EFIN is free](https://www.irs.gov/e-file-providers/faqs-about-electronic-filing-identification-numbers-efin). Budget for operating the service, including the independent security scans required for covered online providers under [Publication 1345](https://www.irs.gov/pub/irs-access/p1345_accessible.pdf). Keep an alternative filing route available until each product has production approval.

## Decisions for the operating firm

Plan for a self-preparation product that develops its own software and transmits directly. This avoids a compulsory paid intermediary. The firm would fund operations, security, support and annual maintenance to offer a zero-price service to filers. Confirm the actual operating model and roles with the IRS. Keep a separate decision for a service that prepares other people's returns.

| Owner | Next action | Evidence to keep in a restricted system |
| --- | --- | --- |
| Firm principal | Identify the operating firm, locations, principals, responsible officials and primary contact. Review [Publication 3112](https://www.irs.gov/pub/irs-pdf/p3112.pdf) and determine whether Software Developer, Transmitter, Online Provider or additional roles apply. | Approved scope and responsible people |
| Responsible officials | Establish individual e-Services access and [submit the firm's e-file application](https://www.irs.gov/e-file-providers/become-an-authorized-e-file-provider). Complete required suitability and identity steps. The IRS says to allow up to 45 days for approval. | Application record, approval, assigned identifiers and authorized roles |
| Security lead | Review [Publication 1345](https://www.irs.gov/pub/irs-pdf/p1345.pdf), current MeF guidance, access controls, encryption, retention, incident response and credential rotation. Separate test access from production. | Security assessment and service ownership |
| Release owner | Use the authorized developer mailbox for each supported product. Check every replacement or correction, including releases with unchanged version labels. | Original agency notices, files, independent digests and effective dates |
| Test lead | Map supported forms, schedules and attachments to agency scenarios. Implement exact XML, business rules and communications tests under [MeF guidance](https://www.irs.gov/e-file-providers/modernized-e-file-mef-user-guides-and-publications). Track [ATS](https://www.irs.gov/e-file-providers/modernized-e-file-mef-assurance-testing-system-ats-updates) and production separately. | Per-product testing evidence and authorization |

Only authorized people should submit applications and accept declarations. Keep credentials, applicant data, production identifiers, private keys, restricted files and taxpayer data out of chat, Git, client resources and test reports.

## Independent release decisions

Each row starts blocked. An upstream approval never releases another return type. Recheck current requirements and version dates before testing.

| Scope | Work before release |
| --- | --- |
| US individual | Obtain the [2026 1040 release](https://www.irs.gov/tax-professionals/tax-year-2026-modernized-e-file-schema-and-business-rules-for-individual-tax-returns-and-extensions) and run applicable [1040 ATS scenarios](https://www.irs.gov/e-file-providers/tax-year-2026-form-1040-series-and-extensions-modernized-e-file-mef-assurance-testing-system-ats-information). Begin with a narrowly supported wage case. Independently cover dependents, Schedule 3-A, rental losses, depreciation, multiple K-1s, both spouses' SE amounts, credits and QBI before accepting complex cases. |
| US partnership | Obtain the [2026 1065 release and corrections](https://www.irs.gov/tax-professionals/ty-2026-valid-xml-schemas-and-business-rules-for-form-1065-modernized-e-file-mef) and evaluate [1065 ATS scenarios](https://www.irs.gov/e-file-providers/tax-year-2026-form-1065-modernized-e-file-mef-assurance-testing-system-ats-information), including the separate K-1 aggregator scenarios where applicable. Track each entity, partner, schedule and correction independently. |
| California | Follow [FTB developer participation](https://www.ftb.ca.gov/tax-pros/efile/efile-for-developers.html). Confirm IRS EFIN and ETIN, IRS testing, state suitability, developer participation form and letter of intent. Obtain specifications and complete annual PATS. Qualify individual and business products separately, including Form 568 for eligible LLCs. |
| Other states and DC | For each authority and product record the official enrollment link, authorized participants, accepted federal dependencies, required forms, tests, signing rules, payment options and acknowledgements. Confirm the obligation even where a general personal return does not apply. A worksheet or portal link cannot establish coverage. |

### California timing for 2026 returns

As of December 13, 2026, the [FTB individual calendar](https://www.ftb.ca.gov/tax-pros/efile/individual-ftb-xml-schemas.html) and [FTB business calendar](https://www.ftb.ca.gov/tax-pros/efile/corporation-and-partnership-ftb-xml-schemas.html) list version 2026v4.0 for Forms 540 and 568. They schedule restricted distribution on December 14, testing from December 21 and production from January 4, 2027. Check for changes before each step. Those dates apply to the schema version. Each product still needs authorization.

While federal approval is pending, the operator can ask the [FTB developer coordinator](https://www.ftb.ca.gov/tax-pros/efile/efile-for-developers.html) about enrollment timing. A suggested inquiry follows.

> We are developing self-preparation software with direct transmission and are seeking federal provider approval. Can a first-time developer still join the tax year 2026 California program for individual Form 540 and LLC Form 568? Which participation and letter of intent steps can we start before our federal testing is complete, and what are the deadlines for each product?

## Offline package intake

Use a controlled local folder per agency, form, year and version. Keep an inventory outside that folder that binds the exact profile digest to the authorized version. Check the source and dates independently. If an agency has no announced end date, set a conservative internal review date. Refresh the profile and independent digest after re-verification. The tool treats the date boundaries as inclusive UTC dates.

```powershell
dotnet test tests/CSweet.Finance.FilingCheck.Tests -c Release
dotnet build tools/CSweet.Finance.FilingCheck -c Release
dotnet tools/CSweet.Finance.FilingCheck/bin/Release/net10.0/CSweet.Finance.FilingCheck.dll suite 2026 US 1065 $localProfile $trustedProfileDigest
```

This fictional example illustrates the JSON format. The placeholders deliberately fail validation. Use the real schema entry and document root only in the controlled folder.

```json
{
  "Year": 2026,
  "Authority": "US",
  "Form": "1065",
  "Version": "example.v1",
  "StartUtc": "2026-12-13",
  "EndUtc": "2026-12-31",
  "Schemas": { "File": "schema.zip", "Sha256": "<digest>" },
  "Rules": { "File": "rules.zip", "Sha256": "<digest>" },
  "Entry": "sample/form.xsd",
  "RootName": "Sample",
  "Namespace": "urn:example",
  "Cases": [
    { "Xml": { "File": "positive.xml", "Sha256": "<digest>" }, "ShouldMatch": true,
      "Checks": [
        { "Total": "Book/Result", "Add": ["Book/Receipts"], "Subtract": ["Book/Costs"], "ShouldBalance": true }
      ] },
    { "Xml": { "File": "negative.xml", "Sha256": "<digest>" }, "ShouldMatch": false }
  ]
}
```

`Program.RunSuite` verifies the profile and file hashes, scope, testing window and root declaration. Supply 2–128 distinct local synthetic XML files, including both expected outcomes. A negative control must be well-formed with the correct root and violate the XSD. Use simple filenames alongside the profile, no links or network mounts. The combined asset limit is 256 MiB. Exit 0 means all configured expectations matched, 1 means a case differed, and 2 means the suite was unusable. The rules digest identifies the package only. This command does not execute agency rule files or contact any agency.

Optional `Checks` apply only to cases expected to pass schema validation. `Program.CheckAmounts` compares the total with the sum of additions less the sum of subtractions using decimal arithmetic. To test a one-cent error, add a separately pinned, schema-valid fixture and set `ShouldBalance` to false for that comparison. Keep a balanced control as well. Both cases need `ShouldMatch` set to true.

Use paths relative to the root, in the profile namespace, up to 16 levels deep. Every path must resolve to one explicit amount with at most two decimal places. Duplicate references within one comparison, missing values, repeated amounts at the same path and malformed numbers invalidate the run. Each case supports 64 comparisons with at most 32 terms each. Use separate fixtures for structures with repeating paths. The output reports counts and failing indices only.

## Rehearse the 2025 household and LLCs locally

Use `CSweet.TaxFilingService` 0.3.2 and TaxPrep 0.51.0 with synthetic files only. Run `scripts/Test-Release.ps1` in the service repository with the 2025 [annual run](finance-annual-rules.md) directory as `-PacketDirectory2025`. Include the linked Windows OCR cases. Use `-PacketDirectory` for the separate 2026 draft checks. The service README has the commands to review all six simulations manually.

* `LinkedJourney.PhotoToLinkedLlcAndHouseholdReceipts` starts at the preparer's chat callback with scripted image recognition. It confirms the W-2, imports two members through their preview replies, reviews two rentals and checks the resulting numeric and member records against the supplied annual run. The service gets only the projected amounts and opaque IDs. Check three pairs of federal and California receipts, including both household approvals after restart. Use `ordinary25` to verify two LLCs without guaranteed payments. Each business must still reconcile its member’s share, self-employment earnings, California adjustment and Statement A. A missing service split on a paid member fails the comparison.
* `CaliforniaMembers2025.Compare` verifies the direct `qbiMembers` order against the planned filers and Schedule E. The simulator rejects repeated lists and mismatches before staging. An older file without a list keeps the previous checks. A refreshed file has a new digest. Keep the original plan and receipts and check for existing submissions before staging a replacement.
* `LinkedJourney.MixedMembersPreserveOrdinaryShareWithoutInventingServicePay` checks one service recipient and one ordinary share. TaxPrep writes zeroes for boxes 4a and 4b when the user supplied a zero total. If a pre-0.45.1 draft lacks those fields, request a new export, recheck the household and replace the local plan only after reconciling existing receipts. Never retry a submitted return just to refresh documents.
* `LinkedJourney.CorrectedMemberCannotReuseLinkedSnapshotOrStageHouseholdAfterRejection` checks changed member allocations, an incorrect recipient and a rejected LLC. Dependent cases must stay on hold. The simulator cannot detect a correction outside the selected files.
* For a new year, verify the local member mapping, amount reconciliation, rejected cases and restart tests before enabling the edition in `LinkedPlan`. The year-specific comparison is separate from staging and consent. A simulation does not exercise the actual agency schemas, signature process or communications tests.

## Production boundary

Before accepting a real return, complete protected identity intake, final form generation, full rule execution and signature collection outside chat. Bind review and authorization to the exact return bytes and responsible signer. Invalidate approval on edits. Require a separate decision for payments. Store submission intent, stable identifier and dispatch record atomically. Test interrupted requests, unknown status, duplicate acknowledgements, rejections, corrected returns and restart recovery. Resolve uncertain status with the agency before retrying. Keep separate acknowledgements for every entity, individual, federal and state submission. Never infer acceptance from a local check or a portal visit.
