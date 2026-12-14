# Business Affairs workflow tests

Run from C-Sweet with .NET 10 and all six source repositories under one parent.

```powershell
dotnet test tests/CSweet.BusinessAffairsWorkflow.Tests -c Release -p:CSweetSourceRepositoriesRoot=D:\Repositories
```

The default parent is the directory containing the C-Sweet checkout. The workflow suite is separate from the portable solution. It references the six agent projects and loads their individual manifests under distinct paths.

Run all 56 cases for a release. `--filter Category=AgentHarness` selects 50 coordination cases, including one upgrade case that requires the previous release. The six remaining cases in `BusinessAffairsImportTests.CatalogSourcePreviewsOnceAndRejectsMissingLicense` use the catalog, manifests, `AgentImportPreviewService`, a fixture for GitHub transport and an in-memory database. They reject a missing license before any writes and check that a fresh preview reuses the same package version and audit entry.

### Verify published agents

Use a new directory for each run. The script fetches the six public Linux bundles, previous manager and checksum files without credentials. It checks the reviewed SHA-256 values in `RELEASES` and `PREVIOUS` before extracting only the manifests, managed agent assemblies and research parser. Review each new release digest independently before updating that list.

```powershell
$run = Join-Path (Resolve-Path .) ("artifacts/affairs-release-" + [guid]::NewGuid().ToString("N"))
python scripts/verify-business-affairs-release.py "$run/team"
if ($LASTEXITCODE) { throw "Release verification failed" }
dotnet test tests/CSweet.BusinessAffairsWorkflow.Tests -c Release --artifacts-path "$run/build" "-p:BusinessAffairsReleaseRoot=$run/team" -p:UseLocalCSweetAgentSdk=false -p:UseLocalOfficeContracts=false
```

This mode uses the published callbacks with the test broker. Run the separate `BusinessAffairsPublishedTests.PublishedTeamImportsVerifiesAndInstallsThroughCatalogServices` acceptance check for real GitHub API discovery, package validation and the five individual capability bindings. See the [rollout guide](../../docs/implementation/features/business-affairs.md) for opt-in settings. Anonymous API rate limits can affect that check even when all public assets are reachable.

### Team

| Checkout | Responsibility |
| --- | --- |
| CSweet.Agent.ChiefBusinessAffairsOfficer | Private CEO conversation, working checklist, owner confirmation and draft |
| CSweet.Agent.BusinessAffairs.FormationCoordinator | US business setup evidence |
| CSweet.Agent.BusinessAffairs.IPRecordsSpecialist | Patent, mark, copyright and license evidence |
| CSweet.Agent.BusinessAffairs.RecordsCoordinator | Permit, annual report, agreement, privacy and governance evidence |
| CSweet.Agent.BusinessAffairs.PublicResearchSpecialist | Approved public page checks and content digests |
| CSweet.Agent.BusinessAffairs.FilingCoordinator | Procedure-specific handoff bound to the reviewed packet and source |

`BusinessAffairsJourneyTests.OwnerPacketReachesOneSpecialistAndOneDocumentAcrossReplay` starts at the real message callback. It registers the specialists using their manifests and dispatches the manager's exact request through the selected specialist's `AgentTestHost`. Both directions pass through `ManagedRequestSchemaValidator`. The fixture retains operating state and creates a new manager for every message. Stale commands must have zero effects. Replaying the same delivery must yield one review and one document under the CEO's stewardship. The reviewer receives no exact dates, private history or owner identity.

## Coordination scenarios

| Test | Cases | Observed effect under test |
| --- | ---: | --- |
| `GuidedSetupToNoticeAndPrivateReviewSurvivesReplay` | 3 | Approved plans create formation, patent and permit records. Each case runs its specialist, research and filing callbacks, interrupts for EIN guidance and reopens the encrypted register for a reviewed notice, Calendar alert and consent-based export. |
| `OneCompanySwitchesBetweenSpecialistsWithoutMixingApprovals` | 1 | Three active records share one private conversation. Outdated commands do not advance a different packet. Reverse-order replay yields nine distinct provider requests and no shared document. |
| `BusinessAffairsJourneyTests.PagePreparationThroughRealProvidersProducesOneCompanyDraft` | 5 | The page's request for a formation, patent, trademark, copyright or permit reaches the appropriate provider. Confirmations create one draft across redelivery. Private record details stay out of the requests. |
| `WorkspaceSharesOnlyConfirmedProgressAndResumesAfterEinHelp` | 2 | Report submission, switch to EIN guidance, return to the same record and report acceptance or return. Fresh hosts and replay preserve a single review, lookup, guide and draft. This regression requires manager 0.3.2 or later. |
| `ExistingSubmissionSurvivesManagerUpgradeWithoutResubmission` | 1 | Use the 0.3.1 manager to record submission and reproduce the failed reopen. Retain platform state, replay the delivery on the new manager and reopen the record. Old confirmation codes must fail. A fresh confirmation leads to one draft with the owner's reported outcome. |
| `OwnerPacketReachesOneSpecialistAndOneDocumentAcrossReplay` | 14 | Each topic reaches its own checklist provider once. A stale preview cannot create a draft. |
| `ReviewResearchHandoffAndOwnerReceiptSurviveFreshHosts` | 12 | The checklist result and page check feed the guide. The packet hash must match the actual preview. The owner can record a response and save one draft. |
| `UnsafeHandoffCannotAdvanceAndOwnerCanRecover` | 7 | Redirect, expired check, revoked CEO, mismatched hashes, inappropriate patent route and injected authority leave the previous case intact. Redelivery keeps the original key. A new request can recover. |
| `CorrectionRequiresANewSpecialistReviewAndAConfirmedDestination` | 1 | Changing the state invalidates the checks, guide command and original destination. |
| `LaunchWithFormationPatentAndPermitKeepsEachPacketSeparate` | 1 | All five providers serve a single conversation. Switching cases cannot mix packets, dates or evidence. |
| `RenewalReviewSchedulesOnlyOneCalendarEventAndCancelsTheRightRevision` | 3 | Permit, report and agreement cases create one event for the owner, recover lost replies and cancel the original revision. |

The manager and each specialist execute their production callbacks. Chat membership, the CEO directory, storage, Calendar, public HTML and broker transport use fixtures. The tests check the actual provider requests and responses against the published schemas and mutate responses only for the failure scenarios. No model is needed for the coordination decisions.

For service-level checks run `dotnet test tests/CSweet.UnitTests -c Release --filter FullyQualifiedName~BusinessCalendarTests`. In the Public Research repository, set `CSWEET_TEST_PUBLIC_PAGES=1` and run `dotnet test -c Release --filter Category=LivePublicPage` for anonymous GETs through a test transport. `OwnerTests.LivePublicQuestionSelectsPublishedGuidanceOnly` in the manager repository covers optional model routing with synthetic questions.

These local tests do not install agents or validate live bindings. The pilot has no filing integration, professional authority or dashboard publishing grant. Use reviewed published releases and Installed Agents for deployment.
