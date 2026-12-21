# 2. Enrollment, identity and business authorization

[Plan index](README.md) · [Product journey](../features/shared-headquarters-and-business-portability.md#from-market-registration-to-a-free-business)

**Goal.** An eligible owner can resume the same free business on any device. Public users cannot
enter first-run administration or acquire access to an existing business by creating a new account.

## Current code and proposed boundaries

- Keep Market `Register.razor`, `ConfirmEmail.razor`, `ResendEmailConfirmation.razor` and `Login.razor`.
  `MailboxVerification.IsVerified` supplies the delivered-mail check. Apply the no-plus rule to the
  current address at free enrollment and access, even if registration happened elsewhere.
- `HostedWorkspaceAccess` and [HostedWebTenant](../../../src/CSweet.Api/Auth/HostedWebSignIn.cs)
  assume an order and reserved owner for managed access. Register an explicit free OpenIddict client
  per approved Enterprise with its exact callback origin. Validate client, issuer, audience, current
  subject, session and enrollment. Do not relax the paid-client checks or the personal first-run flow.
- In a new deployment profile `SharedFree` require provisioned operator identity, enabled free client,
  nonprivileged database role, policy, storage and designated Office pool. Keep the public endpoint
  unavailable on missing configuration. A browser, agent or business setting cannot select this mode.
- Reuse HQ `ApplicationUser` and Identity's external login mapping. Link by issuer and subject.
  New free users have no system role and cannot register a local administrator. Keep operator and
  customer identity paths separate. Honor lockout, logout, account retirement and loss of eligibility.

## Proposed entity changes

Fields below are in addition to the [plan conventions](README.md#persistence-conventions-for-all-plans).
A question mark means nullable. Persist the authoritative value once.

| Store and entity | Change | Keys, allowed transitions and cleanup |
|---|---|---|
| Market `FreeEnterpriseRegistration` | New. `Id, InstallationId, ClientId, Origin, State, AdmissionsEnabled, PolicyRevision`. Reference the approved installation identity. | Unique installation and client, operator managed. `Ready → Draining → Retired`. Draining permits existing owners. Never relocate existing enrollments by changing a default. |
| Market `FreeBusinessEnrollment` | New. `Id, UserId, EnterpriseId, State, EligibilityRevision, CreatedAt, ActivatedAt?, LastConfirmedAt?, UpgradeOrderId?`. | Unique user for the pilot, FK to Market Identity and Enterprise. One optional paid order bound to that buyer. Preserve the binding through retry, email changes, suspension and migration. Minimize retained data under the deletion policy. |
| HQ `FreeEnrollmentBinding` | New. `EnrollmentId, ApplicationUserId, EnterpriseId, EligibilityRevision, State, ValidUntil, OnboardingOperationId?, OrganizationId?`. This is the local projection of verified enrollment. | Primary key enrollment, unique local user, unique non-null organization and operation. Never accept an older eligibility revision. Lost or expired proof blocks privileged reads and actions until renewed. |
| HQ `BusinessOnboardingOperation` | Add nullable `EnrollmentId` and request fingerprint. Retain `InitiatedByApplicationUserId`, `IdempotencyKey`, `ResultOrganizationId` and existing statuses. | Unique non-null enrollment. Keep existing user/key unique index. Dismissing the notification never clears the entitlement. |
| HQ `Organization` | Add nullable `RuntimeExecutionPoolId`, restricted FK to `ExecutionPool`. | Null preserves personal inheritance. Free creation requires an enabled, approved pool. See [routing](04-execution-and-limits.md). |
| HQ `BusinessBoundary` | New one-to-one record. `OrganizationId, AccessRevision, RoutingRevision, ExecutionGeneration, Mode, PolicyRevision, ActiveMigrationId?`. | PK and FK organization. `Live, Draining, Frozen, Staged, Moved, Quarantined`. The existing organization status still controls deletion. Both must permit work. Retain migration receipts independently. |
| HQ `OrganizationUser` | Reuse human and agent rows. Reuse `PermissionLevel`, `IsActive`, `ArchivedAt`, `Revision` and existing unique membership and installation indexes. | Reactivate only by authorized action. Add a unique pair `(OrganizationId, Id)` where needed for composite references. No implicit access for the Enterprise administrator. |
| HQ `BusinessSupportGrant` | New if customer-content support is enabled. `Id, OrganizationId, OperatorId, ApprovedBy, PurposeCode, AllowedActions, ExpiresAt, RevokedAt?`. | Separate operator authorization. Require a different approver, bounded read-only actions, expiry and audit. Exclude export, impersonation and employee tools. Disable content support until available. |

Register the Market entities in `ApplicationDbContext`. Register HQ relationships through
[CoreConfigurations](../../../src/CSweet.Infrastructure/Persistence/CoreConfigurations.cs) and
`CSweetDbContext`. Use a single FK direction for dependent records. Where both sides store correlation
IDs, validate agreement on transition and avoid circular mandatory inserts. Do not cascade a login
deletion into organization deletion or erase an outstanding move.

### Identity and state ownership

Provision each Free Enterprise privately. Bind an operator-approved installation identity and exact
origin to its Market client. Keep deployment credentials separate from user sessions and outside
business backups. Replacing an installation requires a verified handover and fencing of its predecessor.
An installation ID copied from a database cannot authenticate a replacement service. On startup compare
deployment profile, enrollment registration and database identity. Refuse public traffic on disagreement.

Market owns the entitlement. Headquarters owns business creation and local authority. Each transition
increments the owning record's revision. The receiving side can restrict access immediately. It can
only restore access after an authoritative current read.

| Market enrollment state | Permitted behavior | Transition evidence |
|---|---|---|
| `Reserved` | Resume only the original onboarding on the selected Enterprise. | Change to `Active` on verified HQ confirmation of the committed business. Never allocate a second reservation on expiry alone. |
| `Active` | Enter the existing business when the local boundary and membership also permit it. | A checkout does not change ownership. Track the related order independently. |
| `Suspended` | Permit account recovery and applicable privacy actions. Stop customer sessions, provider submissions, unsent deliveries and new execution. | Reverify the subject, mailbox and existing binding. Resume `Reserved` or `Active` according to the committed local result. Keep prior usage. |
| `Moved` | Show only the authorized destination link and permitted recovery history. | Require a confirmed activation receipt. Between source commitment and receipt show pending status. The local `Moved` boundary takes precedence over stale Market status. |
| `Closed` | No new access or automatic allowance. | Require confirmed deletion or cancellation with no creation in flight. Apply the approved retention policy. Resolve any future eligibility explicitly. |

Keep the bound Enterprise fixed for the pilot. A cancellation before business creation first invalidates
the local reservation under the creation lock and acknowledges any in-flight result. A result already
committed requires the ordinary business lifecycle. Reconcile lost acknowledgments through current-state
reads. Never reopen a moved or closed enrollment from a late event.

## One registration, one business

1. **Take the owner through existing Market registration.** Keep the local return path through sign-in.
   A confirmed email alone cannot create a business. `Start free` checks authenticated eligibility,
   including an active mailbox without `+` in its local part. Explain how to change a rejected address.
2. **Reserve in Market.** Proposed `FreeEnrollmentService.StartOrResumeAsync` locks or inserts by
   user in one transaction. Choose an admitting Enterprise once. Persist `Reserved` and the binding.
   A simultaneous insert loser rereads the winner. Do not create a second reservation on a timeout.
3. **Start the HQ session.** Resolve the external subject using the existing issuer. Use a protected
   back-channel enrollment read scoped to that client and subject. Establish the non-admin local user
   and `FreeEnrollmentBinding`. Never pass account or business contents in redirects. No organization
   exists yet. A user in this state can only resume their own onboarding and account actions.
4. **Submit onboarding.** Server chooses one operation key per enrollment. In
   [BusinessOnboardingService.StartAsync](../../../src/CSweet.Infrastructure/BusinessOnboarding/BusinessOnboardingService.cs)
   check current authority and lock the binding. Resolve a previous result first. Validate input, pin
   the free pool and policy, then commit organization, owner, CEO assignment, `BusinessBoundary`,
   onboarding result, binding and notification outbox together. No network calls under the lock.
   Keep the standard Chief suggestion. A hire requires an explicit owner decision. Accept the business
   fields only. Derive provider policy and limits internally. Reject submitted packages, install settings,
   pool overrides or purchase allowances in this flow.
5. **Confirm asynchronously.** A durable event containing the enrollment reference wakes Market.
   Verify with the registered HQ, mark `Active` and deduplicate by enrollment and revision. If the
   response is lost, read back the existing result. Restrict lookup to authorized accounts and
   the bound installation. Handle cancellation through the reservation protocol above.
6. **Suspend or close.** Market publishes revised eligibility on lockout or email change. Invalidate
   sessions and stop further work on receipt. Check current eligibility before sensitive transitions,
   including file release and migration. Use short-lived proofs for ordinary actions and define the
   maximum allowed revocation delay before launch. On expiry or uncertainty deny access and offer
   reauthentication. Reinstatement reuses the original binding. After transfer show its destination.
   After deletion follow the approved retention and abuse policy before any new entitlement.

### The second onboarding transaction

`StartAsync` creates the organization and a `Starting` operation. The existing
[BusinessOnboardingOperationWorker](../../../src/CSweet.Infrastructure/BusinessOnboarding/BusinessOnboardingOperationWorker.cs)
finishes setup separately. Distinguish entitlement consumption from readiness. Keep the customer on
resumable setup until `CompleteCoreAsync` commits the profile, initial board and operation result.
Block ordinary work until the binding is ready. A failure keeps the same business and operation.

For free enrollment use the existing no-package path. Disable the worker's definition-import path
and unattended management reviews in shared mode. On each attempt recheck the lease, enrollment,
owner, original `ResultOrganizationId` and organization status inside a scoped transaction.
Serialize completion with a conditional state update. A lost lease or duplicate delivery cannot
duplicate a profile, management cycle or suggestion. A missing result organization requires recovery.
Never let a replay create a replacement. Apply the same gate to direct creation and completion APIs.

### Business lifecycle and effective permissions

Use independent revisions for access changes, placement changes and invalidation of running work.
Membership, audience, grant or eligibility changes invalidate the affected authorization. A policy
edit cannot leave cached grants valid. The code that checks authority and the code that revokes it
must serialize at the final local effect. Keep transactions short and recheck in each separate store.

| `BusinessBoundary.Mode` | Allowed customer behavior | Service behavior |
|---|---|---|
| `Live` | Authorized business operations under the active product policy. During setup allow onboarding only. | Enforce the current membership or installation, ready binding and generation for normal work. |
| `Draining` | Read progress. Block new starts and conflicting operations. | A route change may finish valid work. A migration advances the generation immediately and permits only reconciliation. Record which operation owns the drain. |
| `Frozen` | Read authorized status and request cancellation before commitment. | Only scoped snapshot, transfer, cleanup, privacy and recovery operations. |
| `Staged` | Review authorized import status only. | Exclude the business from discovery, subscriptions, hire, scheduling and ordinary search. Require the exact activation decision. |
| `Moved` | Show source status and the permitted destination link. | No execution. Reconcile receipts and run retention and deletion. |
| `Quarantined` | Show a safe recovery message. | Only restricted diagnosis, privacy and recovery. Require verified disposition before leaving quarantine. |

An absent boundary in shared mode denies access. Existing personal businesses retain ordinary
behavior under the private deployment profile. Create a boundary before opting them into managed
routing or transfer. Deletion and suspension restrictions always take precedence over this table.
The operator path in [AuthenticationService](../../../src/CSweet.Infrastructure/Auth/AuthenticationService.cs)
must skip `ReconcileExistingOrganizationsAsync` in shared mode, including recovery and rotation.

## UI and public operations

| Proposed entry | Behavior |
|---|---|
| Market `/get-started` and `StartOrResumeAsync` | Register, sign in, correct address, resume, show capacity pause or open destination. Use owner-scoped antiforgery-protected commands. |
| HQ auth status and [Routes](../../../src/CSweet.UI/Routes.razor) | Add an additive entry state for onboarding, active, restricted or moved. Suppress operator setup and hosted Office review in shared mode. Never expose credentials or host inventory. |
| HQ `IBusinessAccessService` | Resolve current business scope for the requested action. Use the same service for both organization route families, application reads, writes, subscription dispatch and background consumers. |
| HQ Overview, hiring and [BusinessContext](../../../src/CSweet.UI/Services/BusinessContext.cs) | Show own usage and correct next action. Key local preferences by host, subject and business. Clear identity-dependent state on switch. |

## Verification and recovery

Use the production authorization pipeline. Check fresh signup, invalid confirmation, same email after
an account replacement, changed or plus-tagged email, existing session, parallel devices, stale
eligibility events, pool outage before submit and restart after each commit. Expect one reservation,
one owner membership, one business and one onboarding result. Verify no new customer gains administrator
or support access. A removed or archived membership must lose access without deleting history.
Test personal bootstrap and order-bound hosted login with shared mode disabled.
