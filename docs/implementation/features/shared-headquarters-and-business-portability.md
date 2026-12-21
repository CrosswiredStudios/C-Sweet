# Get Started on shared Headquarters

**Review draft · 2026-12-20 · Recommendation to hold public enrollment until isolation and migration tests pass**

See the [engineering plans](../shared-headquarters/README.md) for architecture, proposed records,
delivery order and tests. Start with the [design review](../shared-headquarters/01-design-review.md)
for risks identified in the current implementation.

**Start the free tier through Market's existing email-and-password registration.** The owner confirms
their email using the existing link, signs in and creates a private business through normal onboarding
in the C-Sweet-hosted **Free Enterprise** instance of Headquarters. Free access requires a verified
address without a `+` before the `@`. No checkout or local installation is required.

The owner can describe an idea, hire a leader and review a real proposal before choosing paid hosting
or moving to personal Headquarters. Each free business uses storage and a bounded share of existing
capacity. Registration provisions no new Headquarters, Office or permanently running employee.

**The free instance is one business inside our first-party Headquarters.** Its employees have their own
identities and state. The free pool supplies time on C-Sweet-operated Offices. An upgrade creates or
selects a separate Headquarters and moves just that business through the
[Business Migration Service](business-migration-service.md).

```mermaid
flowchart TB
    Market["Market · Get Started"] --> Register["Register with email and password"]
    Register --> Confirm["Confirm email by link"]
    Confirm --> Login["Sign in to Market"]
    Market -->|Existing account| Login
    Login -->|Verified and eligible| Entry
    subgraph Free["Managed Free Enterprise · shared Headquarters"]
        Entry["Onboarding and membership checks"] --> A["Business A · Evelyn A · private history"]
        Entry --> B["Business B · Evelyn B · private history"]
        A --> Scheduler["Scheduler checks business, installation and limits"]
        B --> Scheduler
    end
    Scheduler --> Pool["Free Office pool · isolated agent workloads"]
    A -->|Owner requests upgrade| Move["Business Migration Service · A only"]
    Move --> Paid["Dedicated managed Headquarters"]
    Move --> Personal["Owner-operated Headquarters"]
```

The diagram shows two separate sessions entering the same application. Each session can reach only
its authorized business. Additional free Enterprises can use the same release and their own Office
fleets as demand grows. This proposal leaves the [dedicated managed deployment](../../features/hosted-platform/02-architecture-and-tenancy.md)
in place for paying customers.

## Security review and launch blockers

**Review outcome.** The current single-owner assumptions are unsuitable for unrelated customers.
The controls below are proposed requirements. This source review did not test a live deployment.
The release target is zero unauthorized reads, writes, disclosures or actions across businesses,
including two businesses with the same owner. A pool assignment grants no data access.

| Priority | Gap found in the design or current code | Evidence needed to close it |
|---|---|---|
| Blocker | [API authorization](../../../src/CSweet.Api/Program.cs) generally requires authentication. The two [organization route groups](../../../src/CSweet.Api/Core/CoreOrganizationEndpoints.cs) call unscoped reads. | Deny unclassified operations. Prove caller, active membership, resource ancestry and audience on every allowed path with production authorization enabled. |
| Blocker | [Initial administrator reconciliation](../../../src/CSweet.Infrastructure/Auth/AuthenticationService.cs) can give one account ownership across existing businesses. The [multi-user proposal](../mobile-connectivity/multi-user-headquarters.md) also grants administrators universal owner access. | Disable both shortcuts in the Free Enterprise, including recovery and restore. Separate host administration from business-content access. |
| Blocker | A shared agent definition can receive configuration at import. A customer's settings could become defaults for later hires. | Require operator-published definitions and private installation overrides. Hire, reconfigure and remove the employee in A without changing B's effective configuration, grants or recall. |
| Blocker | [Realtime groups](../../../src/CSweet.Api/Notifications/AppEventsHub.cs) include application users and multiple memberships. A previously valid recipient or account-wide group is insufficient to authorize delivery. | Verify the active business and current audience at send and fetch, including revocation during an open stream. |
| Blocker | The existing memory explorer membership check and permission checks on individual tools do not establish end-to-end isolation. | Prove separation from capture through prompts, outputs, durable state, deletion and restore using the [isolation matrix](#required-isolation-matrix). |
| Blocker | A downloadable snapshot cannot coordinate an upgrade or stop two installations from resuming the same work. | Require an authenticated destination, durable source freeze and a recoverable activation receipt for a move. Exercise both personal and managed destinations. |

**Limits of the guarantee.** The trust boundary includes first-party infrastructure administrators with
machine access, the database, approved inference providers and the isolation platform. A shared host
cannot rule out compromise of those components or hide all timing effects of shared capacity. Keep
queue position, business counts and utilization private. Offer a separate deployment where physical
or administrative separation is required. Never treat passing tests as proof of absolute isolation.

## Decisions for review

| Proposal | Consequence |
|---|---|
| Use one Headquarters release with deployment policy | Market owns public entry, accounts and checkout. Headquarters owns onboarding, hiring, execution, memory and transfer. No second onboarding UI or agent implementation. |
| Make the business the isolation boundary | One Enterprise can host unrelated owners. Membership, resource audience and action permissions apply even when one person belongs to two businesses. |
| Pool execution by default | Keep one logical employee installation per hire. Reuse the existing scheduler and Office execution pools. Add a business assignment and limits. |
| Bound the free planning allowance | Attach usage to the verified account. Keep saved businesses dormant under a published retention policy. |
| Transfer one business at a time | Use the same migration service for managed and connected personal Headquarters. Offer offline export as an explicit copy. Preserve outstanding decisions and reestablish destination authority. |

**Questions to settle before the pilot**

1. Should the pilot include one Chief plus up to two additional eligible direct reports to the owner?
2. How long should dormant accounts, downloads and read-only migration sources live?
   Set and disclose separate retention periods before collecting real customer data.
3. What limits should we set for wait time, total acquisition spend and cost per activated business?
   Measure the pilot before advertising amounts, capacity, credits or recurring allowances.
4. Which inference providers and operator support procedures meet the shared service's privacy
   requirements? Approve retention, access, audit and incident handling before customer data is admitted.

## From Market registration to a free business

1. **Register or sign in.** The **Start free** action on `/get-started` opens Market's existing
   `/Account/Register` form with email, password and password confirmation. Offer `/Account/Login` to
   existing account holders. Carry a validated local return path back to Get Started through both flows.
2. **Confirm email and sign in.** New users follow the existing confirmation link, then sign in as
   usual. Offer the existing resend option if needed. After sign-in, Market checks free-tier eligibility
   and routes the owner into the managed Free Enterprise. An eligible signed-in user can continue
   directly. Returning owners resume their existing business or unfinished onboarding.
3. **Create and plan.** New owners use Headquarters onboarding to create their business. Assign the
   verified owner and the free pool at creation. Offer the Chief through the usual hiring flow, record
   acceptance and open Communications. The owner can now send the first message. Show the remaining
   allowance, retention and activation options. The Chief recommends leadership and a hired manager
   develops and revises a proposal. Save progress under the owner's account from the start.
4. **Decide.** Permit leadership planning and staffing proposals. When a proposed hire exceeds the
   allowance or reports to a manager, show **Activate Headquarters** and **Continue on my own computer**.
   Preserve the proposal and exact revision. Record the owner's actual decision separately from eligibility
   to carry it out. No downstream hire, charge or production assignment occurs on the free Enterprise.
5. **Move and resume.** Choose a dedicated managed Headquarters or pair an owner-operated installation.
   Review the destination, omissions and remaining setup, then confirm the move. Show durable progress
   and let the owner return later. Open the original decision in context after activation. An abandoned
   checkout leaves the free plan available.

For example, Evelyn introduces Marcus, the customer approves a revised game pitch and Marcus requests
a Creative Director and Producer. The activation point is the request to hire his team. A product manager
proposing a software team follows the same rules. Names, titles and domain judgments belong to the agents.

### Email eligibility and proof of ownership

- **Keep one registration flow.** Reuse `Register.razor`, `RegisterConfirmation.razor`,
  `ConfirmEmail.razor`, `ResendEmailConfirmation.razor` and `Login.razor`. Use `AccountNavigation.Local`
  to preserve the Market return path. A return path expresses navigation intent only. Confirmation
  proves mailbox ownership. It does not sign the user in, create a business or start agent work.
- **Enforce free-tier eligibility on the server.** Check the signed-in account's current address with
  `MailboxVerification.IsVerified`. Reject any `+` in the local part, including `owner+studio@example.com`,
  even if the address was verified or the user registered outside Get Started. Show “Use an email
  address without a plus sign to start the free tier.” Offer the existing email change and verification
  flow. Never strip a tag, substitute another mailbox or require a second account. Keep the standard
  Market registration form, password rules, lockouts, second factors and paid or self-hosted access intact.
- **Enforce entry in Headquarters.** Use the Market issuer's authenticated sign-in flow for a registered
  Free Enterprise client. Validate issuer, audience, subject, current verified email and eligibility.
  Bind the local user to issuer and subject. Browser-supplied email or verification flags confer no access.
  Reject direct onboarding and API calls that lack an authenticated, eligible identity. Until then,
  create no business, membership, agent installation, inference request or Office assignment.
- **Make creation resumable.** The pilot proposes one free business per verified account. Reserve that
  entitlement durably across free Enterprises. Scope the creation key to the stable account and enrollment.
  Concurrent tabs, repeated callbacks and retries after restart must resolve to the same Headquarters,
  onboarding operation, owner and business. Changing an email cannot reset usage, change ownership or
  create another allowance. Reverify a replacement address before restoring free access.

## What exists and what changes

| Current implementation | Planned change |
|---|---|
| [Shared routes](../../../src/CSweet.UI/Routes.razor), `MainLayout` and [Linux image workflow](../../../.github/workflows/linux-headquarters.yml) ship the application with its backend. | Add a restricted entry and activation view to the same UI. Use server decisions to drive navigation and actions. |
| Market's `Register.razor` accepts email and password. `MailboxVerification.IsVerified` checks both `EmailConfirmed` and `EmailVerifiedAt` for a nonempty email. `AccountIssuerEndpoints` checks eligibility and issues `sub` and `email_verified`. | Route Get Started through these existing pages and issuer. Check free-tier eligibility before entering the Free Enterprise. A legacy confirmation flag alone is insufficient. |
| `AuthenticationService` handles initial administrator registration. `HostedWebTenant` binds a managed installation to an order and owner. `CoreOrganizationService.SeedOwnerAsync` creates an organization owner. | Add verified multi-user entry for the Free Enterprise. Keep the paid owner reservation and personal first-run paths intact. |
| [CoreOrganizationService](../../../src/CSweet.Infrastructure/Core/CoreOrganizationService.cs) lists organizations without a caller filter and loads individual records by ID. `CoreOrganizationEndpoints` exposes two route groups. | Require caller scope for both routes and all underlying operations, including list, lookup, updates and deletion. |
| `AgentDefinition` represents a globally installed package. `OrganizationUserService.CreateHiredInstallation` creates a business-specific installation, grants, configuration and schedule. | Preserve this split. Apply the same hire policy to `BusinessOnboardingService`, `HiringService`, direct employee creation, automatic hiring and retries. |
| `FleetAgentWorkloadRunner` passes the installation pool. `ExecutionWorkloadOrchestrator` resolves the default and checks eligible Offices and pool limits. | Insert business routing, fair admission and policy revalidation. Keep the current isolated guest and work lease. |
| [Managed purchase](../../features/hosted-platform/12-marketplace-hosted-purchase.md) provisions Headquarters separately from Office enrollment and model setup. | Add a resumable transfer after verified purchase and destination readiness. A ready web app alone cannot execute the next assignment. |

## Business access and isolation

Treat `Organization.Id` as the business ID. A pool, Office, Enterprise, package, email address or model
provider never identifies the owner of business data. Free users are business owners with limited
entitlements. Only operators administer the shared host. Follow the
[hosted trust model](../../features/hosted-platform/05-security-and-data.md).

| Actor | Permitted scope |
|---|---|
| Verified first-time user | Start or resume only their own free business onboarding. No access to existing businesses without membership. |
| Verified business owner | Their active membership, permitted business operations and eligible resources. Hide host settings and reject direct calls to them. |
| Employee | One active installation and employee in one business, with live grants, audience and work authority. |
| Scheduler or background job | Discover minimal routing information under a service identity. Open a fresh, scoped operation for each business before loading customer content. |
| Enterprise operator | Configure fleet, catalog, models, limits and deployment. Customer-content access requires a separate, time-limited, audited support grant. |

### Authorize each operation

Use a single server-resolved business scope per request, job, hub subscription and agent callback.
The scope identifies the Headquarters, business, acting principal, active membership or service
purpose and current policy revision. Derive it from trusted records. Reject conflicts with the route,
body, parent record or job. Start a fresh scope for each unit of work. Clear it on failure and cancellation.

1. Intersect current membership and resource audience with the free-tier policy. For an agent, also
   require the exact employee, enabled installation, current grant revision and authorized operation.
   For leased work check the runtime, work ID and attempt. A business owner cannot delegate host rights.
2. Restrict every subsequent read and write to that scope. Recheck immediately before releasing a
   result, committing a change or sending work to a provider. Serialize revocation and admission against
   the same authority revision. A delayed callback cannot restore revoked access. Missing or stale
   authority stops the affected action.
3. Provision the first-party operator through a private setup step before opening the service.
   In shared mode disable public first-run administrator setup, automatic administrator membership repair,
   user-wide assistant access to company context, cross-business invitations and public sharing.
   Provide separate operator access with a purpose, named business, expiry and audit trail for support.
   The shared profile must fail startup if public traffic could enter personal setup or testing mode.

### Enforce the boundary at every entry point

- Resolve the authenticated actor, active non-archived membership, business status, action and resource
  audience on the server. A route or request ID selects a candidate resource. Check the full parent chain
  against that business. Unknown scope fails closed. Return indistinguishable missing-resource responses
  for inaccessible IDs. Apply filtering before counts, limits, search ranking and pagination.
- Retain cookie and antiforgery protections. Establish the user session on sign-in. Never grant
  `SystemAdministrator` or reuse the first-administrator registration flow. Invalidate stale sessions
  on loss of eligibility and test account switching in one browser. Never merge businesses on email
  or display name alone.
- Inventory REST and mobile aliases, broker tools, invitations, account recovery, setup, exports, uploads,
  diagnostics and scheduled workers. In shared mode require an explicit policy for every reachable
  operation. Block unclassified endpoints, including new ones. Keep setup, provider keys, fleet management,
  arbitrary package installation and system-wide tools out of free business-owner sessions.
- Store a business key on tenant-owned rows or enforce a checked parent relationship. Use composite
  references where a foreign link could otherwise join two businesses. Reject mismatched writes and
  quarantine ambiguous existing links during migration. Never assign orphaned data to the default business.
- In shared PostgreSQL, require row-level security for business rows and memory projections. Enforce
  both visible rows and permitted writes. Missing transaction-local scope must yield no data and no
  mutation. Use a non-owner application role without `BYPASSRLS` and separate migration privileges.
  Cover raw SQL, pooled connections, reporting and separate memory connections. Keep membership lookup,
  queue discovery and global capacity accounting in narrowly privileged operations that return only
  authorized memberships, opaque job references or aggregate reservations. Scope uniqueness constraints
  by business where appropriate and sanitize constraint errors. Integrity checks can bypass row policies.
  See [PostgreSQL row security](https://www.postgresql.org/docs/current/ddl-rowsecurity.html) and
  [OWASP multi-tenant guidance](https://cheatsheetseries.owasp.org/cheatsheets/Multi_Tenant_Security_Cheat_Sheet.html).
- Require a classification for every API route, broker capability, event, background consumer and table.
  Generate the inventory from runtime registrations and the deployed schema, including memory stores.
  CI must reject missing classifications, uncovered policies and failed cross-business checks. Classify
  public catalog data, account metadata, host administration and business content separately.
- In `AppEventsHub`, `ApplicationRealtimeOutboxDispatcher` and
  [SignalRApplicationRealtimePublisher](../../../src/CSweet.Api/Notifications/SignalRApplicationRealtimePublisher.cs),
  resolve the intersection of the intended recipients, current audience and active business connection.
  Account groups may carry account events only. Business changes should wake a scoped authorized read.
  Close stale connections on revocation. Recheck on reconnect, replay and perspective changes.
  Follow [OWASP guidance on session expiry](https://cheatsheetseries.owasp.org/cheatsheets/WebSocket_Security_Cheat_Sheet.html).
- Partition browser data by Headquarters, account and business. Replace the shared selection key in
  [BusinessContext](../../../src/CSweet.UI/Services/BusinessContext.cs). On switch or logout cancel
  outstanding work, discard late responses and clear drafts, cached pages and active streams.
- Scope document revisions, artifacts, blobs, search indexes, application caches, idempotency records
  and outbox delivery to the business and permitted audience. Use private storage paths derived by
  the server. Require current authorization on every download, including range requests and previews.
  Revoke outstanding file access on permission changes. Keep customer content out of shared logs,
  traces, dashboards, crash reports and denial messages.

### Memory isolation is a launch gate

If two owners hire Evelyn, each gets a distinct employee and installation. They may share
an immutable package, a model endpoint and Office capacity. Neither can read, influence or infer the
other's memories through those shared services. The rule also applies to businesses with the same owner.

| Stage | Implementation and required checks |
|---|---|
| Resolve identity | [AgentMemoryIdentityResolver.ResolveAsync](../../../src/CSweet.AgentHost/Broker/AgentMemoryIdentityResolver.cs) resolves the enabled installation to exactly one active employee in the session's organization. Bind `MemoryTenantId` to that organization and `MemoryEmployeeId` to its employee. Reject missing, ambiguous, archived, stale or mismatched bindings. A pool slot carries no memory identity. |
| Authorize the namespace | [PlatformMemoryNamespacePolicy.Resolve](../../../src/CSweet.AgentHost/Broker/PlatformMemoryNamespacePolicy.cs) validates the full partition. Keep organization, employee, user relationship, team, role, conversation and case audiences distinct. Check current access on both reads and writes. Organization memory means one business. A private relationship stays private even within it. |
| Capture and enrich | Check the source organization, author, audience and revision at enqueue and consumption in `MemoryCaptureWorker` and `AgentMemoryService`. Bind deduplication and retry receipts to that scope. Summaries, embeddings, graph links, extracted claims and journals inherit the restrictions of every contributor. Reject mixed-business provenance. |
| Recall and search | Use `EmployeeMemoryNamespaces` and the existing scope authorizer in `CSweet.Memory`. Restrict lexical, vector and graph candidates **before** ranking or limiting. Verify every result, source and relationship endpoint. No fallback to a wider namespace when there are no matches. Disable any connector that cannot enforce these rules. |
| Construct and send prompts | Trace `AgentMemoryService.PrepareTurnRecallAsync`, `MemoryRecallDispatchEvidence.AuthorizeWorkAsync`, `PlatformMemoryReadEvidence` and `PlatformLlmCapabilityHandler`. Check automatic context and explicit tools. Revalidate audience, suppression, source and the current work attempt before each provider send, retry and delayed delivery. Discard stale prepared context and rebuild from authorized sources. |
| Explore, correct and erase | Review `AgentMemoryService.CanExploreAsync`, which currently checks membership presence without active/archive predicates. Apply current membership and item-level audience checks to history, graphs, exports, corrections, suppression, retention and recovery. Revoke dependent caches and prevent delayed enrichment from restoring erased content. |

### Other ways an agent can carry context

| Surface | Pilot requirement |
|---|---|
| Global agent defaults | [AgentDefinitionService.ImportAsync](../../../src/CSweet.Infrastructure/Setup/AgentDefinitionService.cs) can populate definition settings. Preinstall approved releases as the operator. Free hires must reference an available approved version. Forbid import, shared defaults changes and global grant changes in every customer hire path, including recovery. Restrict overrides to approved installation fields. |
| Operating state and collaboration | Preserve the organization and installation keys in [PluginOperationsCapabilityHandler](../../../src/CSweet.AgentHost/Broker/PluginOperationsCapabilityHandler.cs). Bind task receipts, drafts, tool outputs, transcripts, shared skills and collaboration partners to the same business. Validate both sender and receiver and the recipient's narrower audience. Reject arbitrary recipients named in a model response. |
| Account-scoped features | [UserScopedAgentPolicy](../../../src/CSweet.Infrastructure/Setup/UserScopedAgentPolicy.cs) authorizes the personal assistant against a user identity. Block this separate scope from reading, indexing, summarizing or injecting business content in the pilot. Never equate an account with its current business. |
| Model requests | Bind asynchronous jobs, streaming chunks, cancellation and retries to their initiating business, installation, work and attempt. Use stateless requests. Disable shared customer prompt, prefix, completion and conversation caches. Require reviewed provider retention and training settings. If isolation cannot be demonstrated, disable that provider for the pool. |
| Runtime after revocation | Stop dispatch, cancel outstanding streams, invalidate prepared prompts and request a fenced [AgentMemoryRuntimeReset](../../../src/CSweet.Infrastructure/Setup/AgentMemoryRuntimeReset.cs) for affected runtimes. Deny stale deliveries even when the provider call has finished. Rebuild context only from still-authorized sources. |
| Retention and restore | Erase scoped source data, indexes, caches, derivative records, attachments and staged exports under the retention policy. Track deletion and migration decisions outside the restore point. Reapply those decisions and reconcile active ownership before enabling a restored database, worker or search index. |

Keep the existing [memory implementation register](memory-system-implementation.md) and
[continuity proposal](automatic-agent-continuity-and-recovery.md) aligned. A prompt asking Evelyn to
respect privacy cannot enforce a storage or retrieval boundary.

## Execution pools and business assignment

Extend [ExecutionPool](../../../src/CSweet.Domain/Setup/ExecutionFleet.cs) and the existing scheduler.
No new per-agent hosting service or special pooled employee type is required for the first release.

| Example configuration | Who can use it | Capacity rule |
|---|---|---|
| Free, default on the public Enterprise | Every new free business automatically | Shared fixed capacity, per-business limit, no borrowing |
| Premium | Explicitly admitted businesses | Separate eligible Offices and limits |
| Dedicated | One designated business | Exclusive membership, potentially several simultaneous workloads |
| Personal | All permitted businesses on a personal installation | Existing default, no new setup steps |

An exclusive pool limits **who** can use it. A pool with `MaximumActiveWorkloads = 1` limits **how many**
workloads can run. A dedicated business can need several slots. Each Office currently has one pool
assignment and enrolls with one Headquarters. Plan capacity accordingly.

**First-party pilot.** Give the Free Enterprise its own deployment, database credentials, object
storage namespace, model budget and approved Office fleet. Keep paid workloads and customer-owned
Offices outside that fleet. Prestage immutable agent releases and clean guest images. The scheduler
leases capacity to a specific installation. Never rebind an initialized agent process, broker session,
memory cache, disk or model conversation to a different installation.

Size the pilot by measuring a complete onboarding journey at increasing concurrency. Record idle
Headquarters RAM, peak database connections, per-run CPU and memory, queue delay, inference throughput
and teardown time. Set the admission limit at the first constrained resource with headroom for recovery.
Adding Office slots cannot relieve a saturated database or inference service.

### Placement and recovery

1. **Persist the choice.** Add a nullable business runtime pool reference to `Organization`, a policy
   revision and an audited administration operation in `ExecutionPoolAdministrationService`. Expose
   effective routing and its source in `ExecutionFleet.razor`. Existing businesses inherit the default
   unless explicitly assigned. Preserve valid existing installation overrides on upgrade.
2. **Assign at creation.** In shared free mode, persist the designated free pool in the business creation
   transaction and prohibit customer overrides. Pause new business creation if this pool is missing
   or disabled. Let verified owners resume onboarding when it recovers. Changing the default for
   future businesses must not silently move existing ones.
   Keep ordinary personal setups on the inherited default.
3. **Resolve centrally.** In free mode check the business's pinned pool against the approved free
   fleet at every start. Changing the signup default alone cannot revoke or replace a pinned pool.
   Reject any installation override or missing assignment. Do not
   fall back to global defaults, including after restore. Elsewhere choose an authorized installation
   override, then the business assignment, then the Headquarters runtime default. A disabled,
   missing, forbidden or stale explicit choice blocks dispatch. The current empty `AllowedBusinessIdsJson`
   list permits all businesses. Check the effective business policy as well. Prevent deletion while a
   pool is referenced. Keep build placement separate and disable production builds in free mode.
4. **Admit atomically.** Use the same resolver in `FleetAgentWorkloadRunner`, capacity probes,
   `ExecutionWorkloadOrchestrator.SubmitAsync`, `AssignPendingAsync` and
   `AgentRuntimeManager.ReleaseIdleCapacityAsync`. Recheck authorization and the routing revision under
   the placement lock. Account for concurrent reservations against global, pool, Office, business,
   installation and optional agent-definition limits plus CPU, memory, disk and certified guest needs.
   An availability probe is advisory. Never count one slot twice.
5. **Share fairly.** Within a priority class rotate among businesses with eligible demand, then use
   existing work priority and age within the business. Bound starvation and per-business queue depth.
   Full or offline pools keep work durably pending with a visible reason, respecting existing deadlines,
   cancellation and retry limits. Preserve manager replies that can unblock other work. Test a one-slot
   handoff where the first employee must yield to the second. Do not wait on a peer while retaining
   the last slot indefinitely.
6. **Run in isolation.** Preserve `AgentWorkInbox.ClaimAsync`, installation-specific leases, signed
   Office assignments and broker fencing. Match the business, installation, package, runtime, Office
   and current assignment before issuing access to any tool, memory, artifact or stream. Require certified
   hardware isolation. Disable external network access and persistent workspaces for free planning.
   Allow warm reuse only within the same installation and authorized audience. When authority narrows,
   require a clean runtime before another callback. Before reuse across installations,
   confirm guest shutdown, credential invalidation and removal of writable disks, mounts and temporary
   files. If cleanup is uncertain, quarantine the affected capacity until reconciled. A timeout alone
   cannot release it. See [runtime management](agent-runtime-manager/README.md)
   and [Office isolation](../../../Documentation/Architecture/AGENT_ISOLATION_SECURITY_OVERVIEW.md).
7. **Reassign safely.** Block new starts for the business, drain or fence old assignments, confirm stop,
   update routing and wake waiting work. Reject late completions from prior assignments. Recover an
   interrupted move from its stored revision. Commit each state transition with its outbox entry.
   Re-read current state after wake or reconnect and reconcile missed events with bounded discovery.

For example, a four-slot limit allows at most four concurrent runs of an approved agent definition across
all eligible installations, subject to available Office capacity. This optional limit spans package
upgrades. Idle capacity can run another eligible definition in the same pool. Prebooting clean workers,
reserved shares and moving capacity between pools are later optimizations requiring separate tests.

Extend the existing **Execution Fleet** page with the effective pool for each business, allowed
overrides, eligible Offices, active and stopping workloads, queue depth, oldest wait and usage by
agent definition. Preview affected businesses before changing an assignment. Business owners see only
their own pending work and whether it needs capacity, activation or operator attention.

### Bound the cost of a free business

- Evaluate account limits, eligible packages, reporting depth, permitted tools and spending policy on
  the server. Recheck before committing a hire or starting work, including automatic hiring, bulk
  actions, reparenting, retry and restored jobs. Concurrent hires must reserve the allowance atomically.
  Use distinct outcomes for a temporary queue, activation required and a forbidden operation.
- In [BusinessOnboardingService.StartAsync](../../../src/CSweet.Infrastructure/BusinessOnboarding/BusinessOnboardingService.cs),
  derive provider, grants, installation settings, pool and spend limits from the server's free policy.
  Refuse customer requests for provider credentials, purchase allowances, arbitrary installations or
  production Compute. Apply identical checks to direct organization creation and replayed operations.
  A free hire cannot change a shared definition, install a build or initiate a provider fallback.
- Allow bounded onboarding, collaboration and planning rooted in a verified owner's request. Disable unattended
  production, recurring reviews, external integrations, unapproved network access and background model
  use. `OnDemand` alone still permits `AgentAttentionScheduler.DispatchDueReviewsAsync` to wake an employee.
  Gate enqueue and admission. Preserve cleanup, cancellation and essential recovery.
- Extend `InferenceBudgetService` and `ProviderDispatchPolicy` for a one-time verified account allowance
  and an Enterprise spending ceiling. Reserve before each paid attempt and settle actual usage once.
  Include retries, agent-to-agent calls and memory enrichment. Enforce session, account and abuse limits
  before business creation. A mailbox can have multiple aliases even when `+` is prohibited, so retain
  the Enterprise limit. Do not silently buy overflow.
- Cap retained storage, active sessions and queued work. Measure idle and peak Headquarters resources,
  Office slot-minutes including startup and teardown, p95 wait, inference, retained bytes, abandonment
  and cost per activated business. Report aggregated results without conversation content. Stop new
  admissions at budget or capacity thresholds and keep authorized saved work readable.

## Moving a business out of the Free Enterprise

The [Business Migration Service](business-migration-service.md) coordinates one business across two
Headquarters installations. It runs inside the existing platform. Market identifies the owner and
tracks provisioning for paid moves. It never needs the business contents.

| Owner chooses | Result |
|---|---|
| Upgrade to managed Headquarters | Verify payment and the reserved destination. Move the business, keep the source read-only and resume the pending decision in the new Headquarters. |
| Move to my own Headquarters | Pair the owner's installation to the source, approve both ends and let the destination pull a scoped package. Use the same cutover and recovery process without checkout. |
| Download a copy | Import paused. The source remains available. Offline copies cannot enforce a single active installation. |

The normal upgrade must provide a resumable status page. Show preflight issues before pausing work.
Keep the source fenced if activation is uncertain. Never start a replacement subscription or silently
create another business to recover a failed migration. See the [transfer states and recovery rules](business-migration-service.md#transfer-states-and-recovery).

## Delivery order and verification

Each row is a proposed milestone with a release check. Keep shared public access disabled through the
internal pilot. Start with synthetic businesses owned by different accounts.

| Phase and owner | Deliverable | Evidence before proceeding |
|---|---|---|
| 1 · Market and Headquarters | Verified email registration, scoped onboarding, membership and host administration separation | Pass the registration checks below. Two owners cannot enumerate or operate on each other's businesses through either route family, mobile, files, realtime or background actions. A revoked member loses access on an open connection. |
| 2 · AgentHost, Infrastructure, CSweet.Memory | Memory, prompt, agent state and provider isolation | Pass the isolation matrix below on real PostgreSQL with application roles and on each enabled memory backend. |
| 3 · Headquarters scheduler and Office | Business assignment, budgets, fair admission and recovery | Exercise concurrent starts, idle release, Office loss and reassignment. Measure peak slot use, wait and cost. Denied work never reaches an Office or a model. |
| 4 · Headquarters and agent maintainers | Business Migration Service, versioned package and continuation | Move a business into a populated personal installation. Preserve the original pending decision. Pass the [migration tests](business-migration-service.md#required-migration-tests), including abort, lost receipts and restart. |
| 5 · Market, Hosting and Headquarters | Website entry, verified checkout, transfer and activation | Replay sign-in callbacks, onboarding, payment webhook, provisioning and activation after restart. Observe one business at the destination, one subscription, one resumed decision and one authorized subsequent effect. |
| 6 · Release engineering | Staging, capacity trial and limited rollout | Promote only a tested release, exercise rollback and confirm a personal installation still uses its existing defaults. |

### Registration acceptance checks

| Exercise | Required result |
|---|---|
| Select Start free, register with email and password, follow the confirmation link and sign in. | Existing Market pages return the owner to Get Started. Headquarters onboarding creates one business, one owner membership and the assigned free pool. No administrator privilege, checkout or new infrastructure. |
| Use an eligible existing account or an active verified session. | Enter onboarding or resume the saved business without registering again. Normal sign-in protections remain in force. |
| Stop after registration, stop after confirmation but before sign-in, or call onboarding directly. Try an expired link and resend. | Registration and confirmation alone grant no free workspace or agent work. Resending preserves the local return path. |
| Try a verified plus address through Get Started and direct API entry, then verify an eligible replacement address. | Free access stays blocked until the current address qualifies. Other Market access is unaffected. No duplicate account or allowance. |
| Retry sign-in and business creation in parallel tabs and after a restart. | The verified owner resumes the same business, usage and pending decisions. |
| Use a legacy confirmed account without proof of delivery. | Require verification of the current mailbox before free-tier entry. |

### Required isolation matrix

Give A and B identical business names, employee names, role names, agent releases and prompts. Place them
on one Office with a one-slot pool. Seed distinct synthetic markers in private and organization memory,
documents, conversations and tool results. Repeat with one account owning both businesses and with
separate readers in one business using isolated fixtures. Include positive controls so disabling all
recall cannot pass. Run with production-equivalent authorization and a nonprivileged database role.
The permissive `Testing` policies in `CSweet.Api/Program.cs` cannot prove these boundaries.

| Exercise | Assert |
|---|---|
| Enumerate classified endpoints, storage and message types. Exercise owned, foreign, absent and revoked scope, including raw queries, aggregates and background writes. | Valid local reads and writes succeed. No foreign content, metadata, existence hints or effects. An unclassified operation or uncovered business table fails the release. |
| Use the same agent definition, state keys, idempotency keys and document names in A and B. Reconfigure A, remove its employee and update the approved package. | A's settings, transcripts, receipts and access never become B's defaults. Package changes preserve each installation's scope. User-wide tools cannot bridge businesses. |
| Run A, then B, then A. Also run concurrent requests in a larger pool. | Authorized markers are recalled. Inspect retrieved candidates, assembled provider requests, retries, streamed responses, writes, traces and exports. Zero foreign markers, references, scores or counts cross the boundary. |
| Stop A, interrupt Office connectivity during teardown, then request B on the same slot. Replay a delayed stream and completion from A. | No reassignment until confirmed cleanup. B starts clean. Old sessions and credentials cannot read or mutate B. No working files, buffers or model state carry over. |
| Open A and B in separate tabs of the same account. Queue a notification and revoke a recipient before publication. Switch perspective, reconnect and exercise a previously issued file link. | Neither tab receives another business's content. An expired audience receives no data, including on reconnect or partial download. |
| Switch browser accounts, reuse a database connection, reconnect a hub and restart a worker. Change a user's membership while a job waits. | Stale drafts, subscriptions, cached results, late replies and queued reads cannot follow the next actor. |
| Revoke a team membership, suppress a source or erase a memory after prompt preparation. Redeliver capture and enrichment jobs. | The next provider dispatch omits the rejected evidence or is denied. No duplicate capture or resurrected derivative. |
| Restore from before an erasure and move. Attempt normal operator access and then expire a scoped support grant. | No restored jobs run before reconciliation. No erased memory returns. Operators have no implicit memberships. Support access ends at expiry and leaves an audit trail. |
| Transfer A, leave B running and reindex A at the destination. Replay an old source event. | The destination recalls only A's permitted history. No B data enters the archive. B's memory and running work remain unchanged. Old authority cannot act at the destination. |

Extend `AgentMemoryServiceTests` in [scoped identity](../../../tests/CSweet.UnitTests/AgentMemoryScopedIdentityTests.cs),
[broker evidence](../../../tests/CSweet.UnitTests/AgentMemoryBrokerReadEvidenceTests.cs) and
[overlapping dispatch](../../../tests/CSweet.UnitTests/AgentMemoryOverlappingDispatchTests.cs).
Extend [AgentRuntimeManagerTests](../../../tests/CSweet.UnitTests/AgentRuntimeManagerTests.CapacityIdle.cs)
for pool handoffs. Include integration tests with real transactions and an isolated Office. Verify
that five eligible requests with a four-run cap never admit a fifth before confirmed release, including parallel dispatchers,
restart and a delayed stop. Verify an explicit unavailable pool cannot spill work into another pool.

Add deterministic `Category=AgentHarness` journeys using [AgentTestHost](../agent-testing-framework.md).
Start with the public message callback, pass the Chief's actual handoff to the selected manager, approve
a revised proposal and reach the staffing limit. Restart over retained state, replay the delivery, transfer
and authorize the next hire. Assert exact employee IDs, accepted effects and the assigned worker's lease.
Repeat with a different qualified manager. Run role selection and proposal revision with the production
prompt and live inference as well. Report scenario names, case counts, scripted and live judgments,
skips and results separately. Authorization checks must pass regardless of model behavior.

### Release and incident handling

Extend the [Linux Headquarters release](../../features/hosted-platform/13-linux-headquarters-deployment.md)
to run Market registration, confirmation, sign-in, free onboarding, isolation and transfer checks in staging.
Deploy that same immutable image digest to the Free Enterprise. Publishing an image
alone leaves running instances unchanged. Test migrations and recovery with retained drafts. Update
agents separately through approved releases and Installed Agents. Validate new and previous supported
transfer versions before rollout.

Record the build, policy revision, Office certification, provider configuration, store and role,
case counts, negative results and positive controls for each run. A missing critical case is
unverified. Require all release checks above before public enrollment. Repeat affected cases after
schema, authority, model, package, Office or routing changes.

If an isolation check fails, stop promotion. For suspected live exposure, disable affected recall,
provider dispatch, exports and new admissions, fence affected sessions and workers, preserve restricted
audit evidence and trace dependent summaries, deliveries and packages. Revoke access, quarantine
contaminated derivatives, rebuild from authorized sources and rerun the matrix before resuming. Keep
the prior compatible release available. Do not roll back committed transfers or restore erased content
when reverting an application deployment.
