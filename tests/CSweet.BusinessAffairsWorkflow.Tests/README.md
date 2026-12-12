# Business Affairs workflow tests

Run from C-Sweet with .NET 10 and all six source repositories under one parent.

```powershell
dotnet test tests/CSweet.BusinessAffairsWorkflow.Tests -c Release -p:CSweetSourceRepositoriesRoot=D:\Repositories --filter Category=AgentHarness
```

The default parent is the directory containing the C-Sweet checkout. The workflow suite is separate from the portable solution. It references the six agent projects and loads their individual manifests under distinct paths.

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
| `OwnerPacketReachesOneSpecialistAndOneDocumentAcrossReplay` | 14 | Each topic reaches its own checklist provider once. A stale preview cannot create a draft. |
| `ReviewResearchHandoffAndOwnerReceiptSurviveFreshHosts` | 12 | The checklist result and page check feed the guide. The packet hash must match the actual preview. The owner can record a response and save one draft. |
| `UnsafeHandoffCannotAdvanceAndOwnerCanRecover` | 7 | Redirect, expired check, revoked CEO, mismatched hashes, inappropriate patent route and injected authority leave the previous case intact. Redelivery keeps the original key. A new request can recover. |
| `CorrectionRequiresANewSpecialistReviewAndAConfirmedDestination` | 1 | Changing the state invalidates the checks, guide command and original destination. |
| `LaunchWithFormationPatentAndPermitKeepsEachPacketSeparate` | 1 | All five providers serve a single conversation. Switching cases cannot mix packets, dates or evidence. |
| `RenewalReviewSchedulesOnlyOneCalendarEventAndCancelsTheRightRevision` | 3 | Permit, report and agreement cases create one event for the owner, recover lost replies and cancel the original revision. |

The manager and each specialist execute their production callbacks. Chat membership, the CEO directory, storage, Calendar, public HTML and broker transport use fixtures. The tests check the actual provider requests and responses against the published schemas and mutate responses only for the failure scenarios. No model is needed for the coordination decisions.

For service-level checks run `dotnet test tests/CSweet.UnitTests -c Release --filter FullyQualifiedName~BusinessCalendarTests`. In the Public Research repository, set `CSWEET_TEST_PUBLIC_PAGES=1` and run `dotnet test -c Release --filter Category=LivePublicPage` for anonymous GETs through a test transport. `OwnerTests.LivePublicQuestionSelectsPublishedGuidanceOnly` in the manager repository covers optional model routing with synthetic questions.

These local tests do not install agents or validate live bindings. The pilot has no filing integration, professional authority or dashboard publishing grant. Use reviewed published releases and Installed Agents for deployment.
