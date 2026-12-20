# Business Affairs

Open **Business Affairs** from the business navigation or Command Center. The current human CEO can manage one company register per organization. Adding records and scheduling reminders work without hiring an agent.

Use **Existing business setup** to resume [company registration and EIN guidance](existing-work-intake.md).
California owners can paste a free public search result. The Company tab also lets you edit saved registration details.

## Finding the team

Choose **Find a Business Affairs manager** in an unstaffed workspace to open the manager's Marketplace search for that organization. Searching the Marketplace for **Business Affairs** shows the full team. The manager also appears under **LLC** and **EIN**. The catalog only describes what is available. Review each installation and bind the required providers before relying on specialist actions.

| Role | What it handles | Verified release |
| --- | --- | --- |
| Chief Business Affairs Officer | Private conversations, EIN guidance and coordination of owner-reviewed packets | [v0.3.2](https://github.com/CrosswiredStudios/CSweet.Agent.ChiefBusinessAffairsOfficer/releases/tag/v0.3.2) |
| Formation Coordinator | Registration and organization checklists | [v0.1.1](https://github.com/CrosswiredStudios/CSweet.Agent.BusinessAffairs.FormationCoordinator/releases/tag/v0.1.1) |
| IP Records Specialist | Patents, trademarks, copyright and license records | [v0.1.1](https://github.com/CrosswiredStudios/CSweet.Agent.BusinessAffairs.IPRecordsSpecialist/releases/tag/v0.1.1) |
| Records Coordinator | Permits, annual reports, agreements and internal records | [v0.1.1](https://github.com/CrosswiredStudios/CSweet.Agent.BusinessAffairs.RecordsCoordinator/releases/tag/v0.1.1) |
| Public Research Specialist | Checks of selected official pages | [v0.1.1](https://github.com/CrosswiredStudios/CSweet.Agent.BusinessAffairs.PublicResearchSpecialist/releases/tag/v0.1.1) |
| Filing Coordinator | Filing instructions for the owner after packet and source review | [v0.1.1](https://github.com/CrosswiredStudios/CSweet.Agent.BusinessAffairs.FilingCoordinator/releases/tag/v0.1.1) |

## Owner journeys

Start on **Overview → Get started**. `AffairsPlanner` saves a private draft after each step. **Save & exit** leaves the company profile and records unchanged. Resume the draft, check the proposed company name, structure, state and topics, then choose **Create checklist**. Existing records of the same type are reused. Deselecting a topic preserves earlier work. Use **Add filing** or **Add IP record** for a second matter of the same type. **My checklist** derives progress from the saved records and opens the relevant task. A completed task reflects what the owner recorded.

**Review a document** from restricted Documents. The current CEO selects **Review notice**. `AffairsService.ReviewOriginalAsync` rechecks the revision and scans the bytes before reading up to the first five text PDF pages or using local image recognition on a PNG or JPEG. Use a short excerpt for an image-only PDF, missing text or an unsupported format within an accepted file. Exclude identifiers. The parser recognizes a limited set of English phrases and US or ISO date formats. It returns closed suggestions, never excerpts. Check the original before choosing a record or an EIN confirmation. Multiple distinct labeled dates require manual selection. Confirm the date separately, then choose a reminder in **Dates & notices**. Existing Calendar links protect the current date. EIN confirmation updates the reported status without extracting a number.

**Prepare a draft or handoff**. From a filing or IP record, choose a worksheet or professional review packet. Overview supports a company-only review. The downloaded ZIP contains a printable `Review.html` with owner-reported details, outstanding questions and, for worksheets, topic-specific prompts. It excludes the stored EIN value. Officer details, business activity, private notes and up to four originals require explicit selection. Check selected originals for sensitive information. The ZIP is unencrypted and stays with the owner. Nothing is sent to an external reviewer. Record access is audited.

On **EIN & tax IDs**, a partial [IRS Form SS-4](https://www.irs.gov/pub/irs-pdf/fss4.pdf) draft is available when the reviewed template matches. It fills registered name, trade name and optional owner-entered mailing lines. Verify the values in a compatible PDF reader and follow the [IRS instructions](https://www.irs.gov/instructions/iss4). The draft is unavailable during existing-number checks, after submission or issuance, or when the template cannot be verified. Other jurisdictions and topics use worksheets. No automated signing, payment or filing takes place.

**IP records** support rights owner, contributors, territory, filing and disclosure dates, ownership or license history, supporting evidence and a renewal or follow-up date. For independent follow-ups use additional records. Verify deadlines with a qualified professional.

- **Start a company**. Save the chosen structure and formation state in Company. In Filings, add a formation record, select it and choose **Prepare formation packet**. Review the proposed fields before requesting a specialist. Use **Check official source**, **Get filing steps** and **Create company draft** as offered. Each action requires a separate confirmation. A draft goes to company Documents under the owner's stewardship.
- **Get or recover an EIN**. Choose new, existing, recovery or other methods in EIN & tax IDs. The assistant can explain the routes. The owner completes the application directly with the IRS. Save the reported status, optionally store the issued number and link a confirmation letter. Reveal and download are separate recorded actions. Never put personal tax IDs in C-Sweet.
- **Track a filing or IP matter**. Enter the private label, owner-reported status, reference and date source. Add supporting originals from the record. For a patent, the assistant can use applicant type and disclosure status. Keep technical details and unpublished materials out of conversations. A status change does not verify agency action.
- **Follow up on a notice**. Use Dates & notices to schedule a 9 AM reminder in the business time zone. Calendar gets the generic title “Review business paperwork”. Check the underlying record for the details. Cancel before changing a linked date. If another editor changed the event, inspect it in Calendar and remove the link only when appropriate. Unlinking leaves any existing event active.

## Contracts and boundaries

**Sharing an agency response** requires a linked packet and the owner's decision. After completing the filing elsewhere, save **Submitted** in the register and choose **Share submission** in the assistant panel. Review the prompt and confirm. When the agency responds, save **Accepted** or **Returned**. The panel offers only the matching outcome. If the assistant has no submission on record, confirm that step first. These actions send the step and packet code to the private conversation. They never submit a filing, verify a decision or copy the notice into chat.

Manager 0.3.1 refuses to reopen a linked packet after submission. With 0.3.2, use Installed Agents to update the manager and open the same record with unchanged details. Choose the preparation action again to resume the previous packet and obtain current confirmation codes. No second submission, specialist review or data migration is needed. If a reported filing needs a correction, keep its history and create a separate record.

- `BusinessAffairs.razor` routes `/organizations/{organizationId}/business-affairs` and its section paths. `AffairsDesk` resets sensitive controls on navigation. `BusinessNavigation.SwitchDestination` drops selection on business changes.
- `BusinessAffairsEndpoints.MapBusinessAffairsEndpoints` exposes the matching authenticated API under `/api`. `AffairsService.Authorize` checks the active human CEO assignment on each operation. A replacement CEO inherits the register, not the outgoing CEO's private conversation. The organizational register and original bytes use separate ASP.NET Core Data Protection purposes. Preserve the key ring with backups. Protect key material independently in production and test recovery before storing sensitive originals.
- `AffairsService.ChangeAsync` accepts a single change guarded by the register revision. The encrypted register keeps the last 128 request IDs and a digest of the actor and change. An identical replay succeeds without a second effect. A different change, a different actor or an older ID lacking a digest returns a conflict. Reload the saved state before starting a new change. A register holds up to 1,000 records and 250 originals. Uploads require matching PDF, PNG or JPEG headers and extensions and a maximum of 5 MiB per file. After validation, the API requires a clean local scan for both storage and retrieval. The recent activity view includes 30 events without copies of the underlying contents.
- `AffairsService.SetReminderAsync` uses the native Calendar service and a common database transaction for event creation and the protected link. Cancellation checks the event revision. The reminder generation distinguishes a fresh reminder from redelivery. Calendar events created separately in a conversation remain independent.
- `AffairsAssistantPanel` discovers ready Business Affairs agents via `rolePolicy.specializationKeys`. The `business-affairs` key enables conversation and `business-affairs-workspace-v1` enables linked preparation and EIN actions. Page visits read history only. The first request opens or reuses a private two-person conversation after checking the current perspective. The panel listens for events, re-reads messages and turns, and reuses the original idempotency key on an ambiguous send. A conversation can cover multiple records. Confirmations belong to the latest preview and are cleared on a selection change.
- `AffairsConversation.Prepare` projects a record reference, category and applicable closed choices. Names, original files, dates, notes, EINs and receipt numbers are excluded. General questions are user-authored messages retained in Communications. The input guard is only a precaution. Anyone with access to a shared draft may read its contents. A protected original never becomes a shared draft automatically.

## Rollout and checks

1. **Validate release sources.** Use manager 0.3.2 and five 0.1.1 specialists or later reviewed builds. The original 0.3.0 and 0.1.0 manifests lacked `catalog.license.spdxId`. `PluginManifestReader.Read` rejects them before preview even if the Marketplace lists them. `LicenseRef-Unspecified` supplies the field without establishing distribution rights. Confirm the intended licensing terms with the publisher.
2. **Review and publish.** Run each repository's `scripts/Test-Bundle.ps1` and the [workflow suite](../../../tests/CSweet.BusinessAffairsWorkflow.Tests/README.md) against the release sources. After publication, verify the GitHub manifest, tag, reviewed version and digest. Preview all six through the target installation. Use Installed Agents for upgrades. Refresh failed previews from the corrected repository revision. Preserve previous records and work.
3. **Exercise a test organization.** Apply `20261212210000_BusinessAffairs` through the normal migration process. Configure an enabled provider for `ChatTurnWorker` even when selecting fixed guides. Bind the five providers. Use a synthetic owner to run a formation and a patent through review, public check, guide and draft. Verify that one shared draft appears, restricted originals stay private and a replay creates no duplicate. Restart the host, check the conversation and reminder, then revoke the CEO assignment and confirm loss of access. Verify monitoring for failed turns, stale source checks and Calendar delivery.
4. **Before real records.** Restrict and independently protect the Data Protection key ring, test a complete restore in an isolated environment and define retention for originals, chat and drafts. Validate malware scanning or quarantine for uploaded files. Review access to the manager's finance-profile permission, used to check the current executive. Test stale and unavailable agency pages and obtain appropriate professional review of guidance and supported jurisdictions.

Run `dotnet test tests/CSweet.UnitTests -c Release --filter "FullyQualifiedName~BusinessAffairs|FullyQualifiedName~BusinessCalendarTests"` for Razor interaction, storage, access, migration and Calendar checks. Run `dotnet test tests/CSweet.IntegrationTests -c Release --filter FullyQualifiedName~BusinessAffairs` for authenticated HTTP and database checks. The HTTP fixture uses test authentication and skips antiforgery middleware. The database test requires `CSWEET_AFFAIRS_TEST_POSTGRES` pointing to a disposable PostgreSQL database named with the prefix `affairs_validation`. It applies real migrations, rebuilds the Data Protection provider, interrupts a save and races three reminder requests. It leaves synthetic data in the disposable database. Never target a company database.

### Checking the Business Affairs layout

The seven `BusinessAffairsRenderingTests.WorkspaceActionsHaveLabelsAndKeepTheCurrentSection` cases can export synthetic markup from the real Razor components. Use an empty folder for each run. With Python Playwright and Chrome installed, run the following from the repository root in PowerShell.

```powershell
$ui = New-Item -ItemType Directory -Path "artifacts/affairs-ui-$([guid]::NewGuid().ToString('N'))"
try {
    $env:CSWEET_AFFAIRS_UI_FIXTURES = $ui.FullName
    dotnet test tests/CSweet.UnitTests -c Release --artifacts-path "$ui/build" --filter FullyQualifiedName~WorkspaceActionsHaveLabelsAndKeepTheCurrentSection
    if ($LASTEXITCODE) { throw "Fixture generation failed" }
} finally {
    Remove-Item Env:CSWEET_AFFAIRS_UI_FIXTURES -ErrorAction SilentlyContinue
}
python scripts/test-business-affairs-ui.py "$ui" --channel chrome --screenshots
```

The browser loads MudBlazor, the shared app stylesheet and the compiled component styles in the same order as the web app. It checks light and gold layouts at seven widths for overflow, visible navigation, labeled primary actions and at least 4.5 to 1 text contrast on filled controls. The snapshots are offline and use sample records. The separate Razor event tests exercise the EIN choices and assistant confirmations.

## Storage and recovery

Open **Settings → Storage → Set up protected storage** or `/settings/business-affairs` as a host administrator after initial setup. The guide builds a JSON or environment preview locally. The only server request is a no-store POST to `/api/administration/business-affairs/test`. The host tests a random value against the configured dedicated provider and a benign stream against the configured loopback scanner. These checks do not validate historical recovery, scanner signatures or text recognition quality. The browser cannot install services, set paths or rotate keys.

On a new Windows host choose a trusted, persistent parent directory. In elevated PowerShell review `./scripts/Initialize-BusinessAffairsStorage.ps1 -ServiceAccount 'DOMAIN\Account' -WhatIf` and substitute the actual API account. Run without `-WhatIf` to create an access-controlled key directory and print the settings to merge. The script refuses existing directories. For an existing deployment preserve the key directory and certificates. Install a local scanner using the guide, review the [ClamAV container instructions](https://docs.clamav.net/manual/Installing/Docker.html) if using Docker, and verify the selected image and signature update process. Apply settings to every API instance, restart, rerun the checks and complete any protection batches in Documents.

Configure the API service before collecting originals or an EIN. Use the same settings and key material on every API replica.

| Host setting | Operational requirement |
| --- | --- |
| `CSweet__BusinessAffairs__KeyDirectory` | An existing absolute path on durable storage separate from the database. Grant access only to the service identity and authorized recovery operators. Never use an ephemeral container filesystem. |
| `CSweet__BusinessAffairs__CertificateThumbprint` | Optional X.509 protection for new keys. In production, use this or separately managed encryption at rest. Protect access to the private key, retain older certificates for recovery and test rotation. |
| `CSweet__BusinessAffairs__ClamPort` | TCP port for a trusted local clamd on IPv4 loopback in the same network namespace. Keep signatures current, restrict the listener and allow at least 5 MiB per stream. Check scanner health separately. |
| `CSweet__BusinessAffairs__TesseractPath` | Optional absolute path to a trusted administrator-managed Tesseract executable with English data. Use a restricted API identity. Image recognition uses standard input and output with a 20-second limit. |

`AffairsStorage.Create` selects the dedicated ring for all new register writes when configured. Without it, owners can track status and existing records using the original ring. Saving a new EIN or original requires separate keys. Upload and download both require a positive local scan. A timeout, unexpected response or missing scanner prevents transfer. Configuration flags in the UI indicate configuration, not scanner health. Only the isolated Testing environment allows missing services for fixtures. Never designate a deployed environment as Testing. See [Data Protection key management](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview?view=aspnetcore-10.0) and the [ClamAV protocol](https://docs.clamav.net/manual/Usage/ClamdProtocol.html).

After a backup, use **Move next batch to separate keys** until the pending count reaches zero. `AffairsService.ReprotectAsync` rechecks CEO access and the revision and moves up to three originals with the register in one save. A repeated completed migration has no effect. A stale revision with more batches outstanding requires a refresh. Keep previous rings for old backups. For a decryption error, restore access to the original key material and verify the application name and certificate before retrying. A new empty directory cannot recover old data.

**Retention** records a review date and lets the owner block removal. Review does not schedule automatic deletion. A successor with CEO authority can change the setting. Define separate retention and access policies for backups, chat, shared drafts and audit history. This control does not implement an immutable preservation order.

## Monitoring and dates

`AffairsMonitor` runs shortly after startup and daily in non-test hosts. `AffairsSources.RefreshAsync` checks four fixed public URLs with redirects and cookies disabled. It compares California and Wyoming PDFs, normalized Delaware text and the official SS-4 PDF against reviewed SHA-256 values. No company data is in the requests. Changed, unavailable or stale sources pause affected estimates or form prefill. Check **Overview → Source monitoring & storage**. Recheck the original guidance before updating fingerprints or form fields. Run `ReviewedSourcesAndOfficialTemplateStillMatch` with `CSWEET_TEST_AFFAIRS_SOURCES=1` to test real downloads and reopen a synthetic draft.

`AffairsService.CheckDatesAsync` reads the protected register and groups generic in-app notifications by current human CEO and destination. It checks follow-ups within 30 days, within a week and overdue, retention reviews, upcoming supported estimates and source changes. Saved notification keys deduplicate repeat checks. These checks never confirm an estimate, change an owner record or create an event. The API must be running for checks to occur.

`AffairsService.AlertsAsync` checks active manager dependencies, due document reviews, elapsed open follow-ups and calendar links on each workspace read. Reminders are checked against the current CEO's durable Calendar delivery 15 minutes after 9 AM in the saved time zone. On a warning, check the event owner, revision and existing reminders before replacing a link. A specialist warning calls for a check of the requested capability, active provider and binding. Inspect failed conversation turns using [chat diagnostics](../chat-turn-diagnostics.md). These are workspace checks, with no out-of-band paging.

`AffairsSchedule.For` shows editable estimates for domestic LLCs based on the saved formation date. The initial California estimate is shown for one year after its date. Recurring estimates cover the latest elapsed and next cycles where applicable. The preview omits holidays, special cases and changes in company status. Review the state record and notice, then change the date source before adding a reminder. A planning record never invokes a specialist packet. The supported sources are the [California Secretary of State](https://bpd.cdn.sos.ca.gov/bizfile/welcome-letter-llc.pdf), [Delaware Division of Corporations](https://corp.delaware.gov/alt-entitytaxinstructions/) and [Wyoming Secretary of State](https://sos.wyo.gov/Business/docs/HowToCreateAWyomingCompany.pdf). Other jurisdictions and entity types use owner-entered notices.

Run `python scripts/test-business-affairs-sources.py` for the three state sources and the SS-4 template. The weekly GitHub workflow requires publication on the default branch and enabled Actions. It flags changes to PDF bytes, normalized HTML, availability or review age. A failure requires a person to review the official text, suspend affected guidance as needed, correct formulas and fixtures, update the reviewed fingerprints and advance `LastReviewed` only after review. CI does not update running instances. The UI suppresses estimates after 90 days. Run the research specialist's live page tests separately.

## Manager 0.3.2 release checks

All 56 [workflow cases](../../../tests/CSweet.BusinessAffairsWorkflow.Tests/README.md) passed using the downloaded releases. The 50 agent cases used production callbacks with scripted dependencies. The other six checked catalog previews. A separate installation test used GitHub and verified all five specialist bindings after reopening the test company's data. Public downloads worked without credentials. GitHub rate limits can interrupt repeated catalog checks.

| Regression | Cases passed | Observed outcome |
| --- | ---: | --- |
| `WorkspaceSharesOnlyConfirmedProgressAndResumesAfterEinHelp` | 2 | Formation and patent packets reopened after EIN guidance. Replaying the request preserved one review and one draft per case. |
| `ExistingSubmissionSurvivesManagerUpgradeWithoutResubmission` | 1 | The 0.3.1 failure reproduced. With the same stored state, 0.3.2 reopened the submitted record, rejected a stale code and produced one draft after fresh confirmation. |
| `ReopenReportedWorkspaceAfterSwitchAndReplayPreservesOneReview` | 1 | In the separate manager suite, switching records and replaying the request preserved the reported status and a single review. |

The manager's optional live inference check was skipped because no model endpoint was configured. These tests did not submit anything to an agency.

## Release acceptance and professional review

- `BusinessAffairsPublishedTests.PublishedTeamImportsVerifiesAndInstallsThroughCatalogServices` uses GitHub, a temporary artifact store, synthetic runtime settings and an in-memory company. Set `CSWEET_TEST_AFFAIRS_RELEASES=1` and filter the unit suite on `Category=LiveRelease`. Set `CSWEET_TEST_AFFAIRS_TOKEN` through a test secret only for a rate limit or private source. The app uses the saved GitHub catalogue credential or `GitHubAgentRepository__AccessToken` for private repositories. Use repository read access only. The test exercises import and installation with a test workload runner. A staging hire, live worker and real model are separate checks.
- For a recovery drill, give the first PostgreSQL test an empty temporary key directory via `CSWEET_AFFAIRS_TEST_KEY_DIRECTORY` and a disposable clamd via `CSWEET_AFFAIRS_TEST_CLAM_PORT`. Back up that directory separately. After the first test passes, use `pg_dump -Fc` and `pg_restore --exit-on-error` to restore into an empty isolated `affairs_validation_restore` database. Point `CSWEET_AFFAIRS_RESTORE_POSTGRES` to the copy and the key variable to the separate restored directory. Run only `RestoreIndependentKeysAndDatabaseWithoutDuplicateReminders`. Verify failure without keys, successful retrieval with keys and exactly one cancelled event. Destroy only the disposable resources after verification.
- Before enabling customer use, have the responsible reviewers record the supported jurisdiction and entity type, source and date, approved wording and exceptions, reviewer and next review. Cover the distinction between procedural information and personalized advice, entity selection, tax or EIN decisions, patent disclosure and deadlines, handoff to a qualified professional, consent before sharing and the limits of a draft. Confirm distribution rights for the packages. No professional approval is implied by a passing test.

External agency verification, automatic filing, fee collection, signatures, registered-agent service and guaranteed compliance deadlines are outside this module.
