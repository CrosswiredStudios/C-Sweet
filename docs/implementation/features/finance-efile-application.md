# C-Sweet e-file application and testing plan

Reviewed December 13, 2026 for tax year 2026. The operator has no approval on record. Release status is **review drafts only**. The [Finance guide](finance-filing.md) covers free external options and their limitations.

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
    { "Xml": { "File": "positive.xml", "Sha256": "<digest>" }, "ShouldMatch": true },
    { "Xml": { "File": "negative.xml", "Sha256": "<digest>" }, "ShouldMatch": false }
  ]
}
```

`Program.RunSuite` verifies the profile and file hashes, scope, testing window and root declaration. Supply 2–128 distinct local synthetic XML files, including both expected outcomes. A negative control must be well-formed with the correct root and violate the XSD. Use simple filenames alongside the profile, no links or network mounts. The combined asset limit is 256 MiB. Exit 0 means all schema expectations matched, 1 means a case differed, and 2 means the suite was unusable. The rules digest identifies the package only. This command does not execute business rules or contact any agency.

## Production boundary

Before accepting a real return, complete protected identity intake, final form generation, full rule execution and signature collection outside chat. Bind review and authorization to the exact return bytes and responsible signer. Invalidate approval on edits. Require a separate decision for payments. Store submission intent, stable identifier and dispatch record atomically. Test interrupted requests, unknown status, duplicate acknowledgements, rejections, corrected returns and restart recovery. Resolve uncertain status with the agency before retrying. Keep separate acknowledgements for every entity, individual, federal and state submission. Never infer acceptance from a local check or a portal visit.
