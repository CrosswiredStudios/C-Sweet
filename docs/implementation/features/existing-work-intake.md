# Business setup

`NewBusinessDialog` asks **Have you already formed a legal entity?** An author
can choose New business and bring a finished book. An established LLC can start a
brand-new project. See the [Add Project proposal](manager-led-project-intake.md)
for choosing a manager and bringing in existing work.

## Create once and return later

`NewBusiness.razor` takes a working name, optional industry, mission and optional
spending limits. `BusinessOnboardingService.StartAsync` stores the creation key,
start mode and destination. New goes to Overview. Existing opens `BusinessSetup.razor`
at `/organizations/{id}/business-setup`. Background completion honors saved destinations,
including historical [project imports](personal-assistant-repository-onboarding.md).
The setup page creates no import draft and starts no GitHub checks.

The human CEO can open **Business Affairs → Existing business setup** at any time.
`EntityWizard` reads the protected register on entry and after each successful save.
It has two steps. Company collects registration details. Tax ID shows the saved
EIN status or offers a choice, including deferral. Back allows corrections.
**Finish and go to Overview** saves the answer and opens Overview. The owner can
also save and open the startup checklist or EIN guide. Reopening a completed step
preserves the previous answer. An unconfirmed save requires a fresh read.
Leaving for Overview keeps completed steps and discards unsaved edits and raw pasted text.

## Check a California company

1. Choose **New business → Existing business**, enter a working name and create the workspace.
2. Select **California (CA)**. Check the registered name or enter the state entity number.
3. Open [California Business Search](https://bizfileonline.sos.ca.gov/search/business).
   The [state provides free searches](https://www.sos.ca.gov/business-programs/business-entities/information-requests).
   Skip paid orders and certificates.
   Select one company. Copy its public details panel including the heading with
   the name and number. Paste into **Public record text** and choose **Preview details**.
   `BizfileText.Parse` recognizes common labels and a name followed by a number in
   parentheses. If the layout differs, enter the fields manually. Keep tax IDs,
   login details and private documents out of this box.
4. Check the name, number, address and status. **Use these registration details**
   fills the form for review. Check the expanded details, then choose
   **Save company and continue**. The registration state and name are required
   to save this step. All supported US states and DC allow manual entry.

`AffairsCompany` and `EntityRegistration` keep the registered name separate from
a trade name, the registration state separate from the formation jurisdiction,
and the filing date separate from formation. Optional details include structure,
entity type, status, foreign name, management, agent, principal and mailing addresses,
officers, and Statement of Information dates and frequency. Saving a record schedules
no reminder and submits no filing. A public match cannot establish ownership or
[confirm an EIN](https://www.sos.ca.gov/business-programs/business-entities/information-requests).

### Registry access and cost

For C-Sweet, leave the California subscription key unset. The public record preview
and manual entry work without any subscriptions, paid inference or per-record charges.
Do not depend on trial credits or a paid commercial provider for onboarding.

California lists [CBC API Production](https://calicodev.sos.ca.gov/product#product=cbc-api-production)
as restricted to government agencies. Public developer registration alone does not grant
production access. The following configuration applies only to eligible deployments.

The [California Secretary of State guide](https://calicodev.sos.ca.gov/content/California%20SOS%20BE%20Public%20Search%20API%20Guide%20v1.0.4.pdf#page=4)
describes the [developer portal](https://calicodev.sos.ca.gov/) and subscription process.
An authorized production subscription is required. Set the API host secret
`BusinessAffairs:California:SubscriptionKey` (environment variable
`BusinessAffairs__California__SubscriptionKey`) and restart the API host.
Keep the key out of browser settings and source control.

`BusinessAffairsEndpoints` accepts a POST to
`/api/organizations/{organizationId}/business-affairs/california/search`.
`AffairsService.CaliforniaSearchAsync` checks authorization before and after lookup.
`CaliforniaRegistry` uses CALICO v1 business entity details or keyword search,
sends the key in a header and projects up to ten results. A missing or invalid
key, timeout or unrecognized response leaves manual entry available. Results are
suggestions until the owner reviews and saves them.

## EIN and startup guidance

| Owner response | Saved result and guidance |
| --- | --- |
| I have an EIN | Save Issued alone or enter the number when protected storage is available. |
| I don’t have an EIN | Keep the startup checklist and offer help deciding which steps apply. |
| Enter it later | Leave issuance unknown and offer a different next step in Business Affairs. |
| I’m not sure | Offer Find or check before discussing an application. |

`AffairsService.ChangeAsync` stores `EinPreference` separately from `EinStage` and
the number. A later answer cannot erase a confirmed EIN. A missing or deferred
EIN uses the same [Business Affairs](business-affairs.md) guidance as a new business.
`SetupPlan.Start` and `AffairsChecklist.Build` keep existing registration facts
so startup help does not automatically add a second formation. See the
[IRS guidance on single-member LLCs](https://www.irs.gov/businesses/small-businesses-self-employed/single-member-limited-liability-companies).

## Later financial help

Business setup makes no assumption about accounts. It never requests bank settings,
imports transactions or triggers a CFO recommendation. When the owner raises a financial
need later, the Chief of Staff can review existing coverage and suggest a CFO through the
[normal hiring workflow](hiring-suggestion-lifecycle.md). The owner decides whether to hire.
Account connections and statements stay in [Finance](finance-books.md).

## Regression coverage

`BusinessFirstOnboardingTests` covers creation, replay and saved routes.
`BusinessAffairsTests` and `EntityWizardTests` use synthetic filing data for lookup,
paste, registration persistence, deferred answers and EIN protection.
`BusinessAffairsRenderingTests` covers resume, each EIN choice and navigation after
save. It verifies the wizard makes requests only to Business Affairs.
These tests require neither live registry credentials nor bank access.
