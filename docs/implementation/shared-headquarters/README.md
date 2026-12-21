# Shared Headquarters implementation plans

**Design review · no implementation or deployment in this change**

The owner registers in Market with email and password, confirms the address, signs in and creates
a business in C-Sweet's Free Enterprise. Each hire gets a private installation. Office capacity is
shared. When the owner needs a team to execute work, a connected move carries the approved plan
to a separate Headquarters. Keep the [product requirements](../features/shared-headquarters-and-business-portability.md)
and [migration protocol](../features/business-migration-service.md) alongside these engineering plans.

**Start with [the design review](01-design-review.md).** Three decisions affect every team.
All database clients must enforce the same business scope. Reassigning an Office slot must end
the prior installation's authority. Importing a business must leave its workers paused until the
source has given up the right to run them.

## Reading and implementation order

| Plan | Owner and deliverable | Dependency |
|---|---|---|
| [1. Design review](01-design-review.md) | Architecture and security. Trace failure cases and approve the trust boundaries. | Before implementation |
| [2. Enrollment and access](02-enrollment-and-access.md) | Market and Headquarters. Add the enrollment record, business controls, scoped access and UI flow. | Agree on issuer, deployment identity and authority model |
| [3. Business data and memory](03-business-data-and-memory.md) | Infrastructure, AgentHost and Memory. Bind storage and every delivery channel to the business. | Scope contract in 2. Prove this before exposing customer content |
| [4. Execution and limits](04-execution-and-limits.md) | Scheduler, Office and inference services. Enforce pool selection, fairness, costs and cleanup. | Business lifecycle in 2 and isolation in 3 |
| [5. Business migration](05-business-migration.md) | Headquarters, agent maintainers and Hosting. Move one business with resumable checkpoints. | Fencing, scope and reservations from 2–4 |
| [6. Rollout and verification](06-rollout-and-verification.md) | Release engineering and owners of each feature. Define evidence, rollback and operator recovery. | Tests accompany each increment |

Each plan labels proposed types. The tables describe logical persistence contracts. Extend a
suitable existing implementation where the constraints match.

## Deployment and authority

```mermaid
flowchart TB
    Owner["Owner in a browser"] --> Market["Market · identity, enrollment, checkout"]
    Market -->|Verified enrollment| Entry
    subgraph Free["First-party Free Enterprise · one Headquarters release"]
        Entry["API and shared UI"] --> Scope["Business access checks"]
        Scope --> A["A · employees, work, memory"]
        Scope --> B["B · employees, work, memory"]
        A --> Scheduler["Shared scheduler · authorized references only"]
        B --> Scheduler
        A --> Move["Migration service · selected business only"]
    end
    Scheduler --> Gateway["ExecutionGateway"]
    Gateway --> Fleet["Free Office pool · isolated guests"]
    Fleet --> Broker["AgentHost broker · current assignment"]
    Broker --> Scope
    Broker --> Provider["Approved inference under budget"]
    Move -->|Scoped transfer| Target["Personal or managed Headquarters · staged import"]
    Move --> Journal["Independent recovery journal · decisions only"]
```

The arrows show responsibility. Office retains the authenticated outbound connection described
in [Office connectivity](../../features/hosted-platform/03-office-connectivity.md). Guests have no
direct database or model-provider access. Market never processes the business package. One shared
PostgreSQL deployment is the proposed pilot, with scoped runtime roles and separately protected
operator metadata. The decision journal must survive a restore of the source database.

### Existing projects and planned changes

| Layer | Reuse | Add or change |
|---|---|---|
| `CSweet.Market.Web` | Identity, OpenIddict issuer, account navigation, hosted order and readiness | Free client registration, unique enrollment, owner status and upgrade link |
| `CSweet.App` and `CSweet.UI` | One published web application, routes, business switcher, hiring, Communications and documents | Eligibility-aware entry, restricted navigation, allowance and migration progress |
| `CSweet.Api`, `CSweet.Application`, `CSweet.Infrastructure` | Identity, business services, EF Core, existing workers and outboxes | Scoped operations, lifecycle and migration services. Add background processing to existing hosts |
| `CSweet.AgentHost` and `CSweet.Memory` | Broker session, canonical partitions and dispatch evidence | Bind transactions and model attempts, recheck audiences and privacy actions |
| `CSweet.ExecutionGateway` and `CSweet.Office` | Signed assignments, pool selection, Office enrollment and hardware isolation | Verify placement generations and cleanup evidence. Change Office contracts only if measurements expose missing evidence |
| Installed agents and SDK | Standard callbacks and installation identity | Validate typed portable state for eligible releases. Keep roles and domain judgments in agent profiles |
| `CSweet.Hosting` | Paid provisioning and deployment readiness | Attest the chosen managed destination. No free deployment per signup |

## Entity map

The diagram shows the main relationships at runtime. Dashed lines cross a service boundary or
reference an external ID. They require verification by the receiving service. Source and destination
each own their local organization. The same diagram applies to a private pool with one eligible business.

```mermaid
flowchart LR
    subgraph Market["Market"]
        Account["Identity user"] -->|one free entitlement| Enrollment["FreeBusinessEnrollment"]
        Enterprise["FreeEnterpriseRegistration"] -->|many| Enrollment
    end
    subgraph HQ["Source Headquarters"]
        Binding["FreeEnrollmentBinding"] -->|one operation| Setup["BusinessOnboardingOperation"]
        Setup -->|one result| Org["Organization"]
        Org -->|one| Boundary["BusinessBoundary"]
        Org -->|many| Member["OrganizationUser"]
        Member -->|agent only| Hire["AgentInstallation"]
        Hire -->|many| Work["AgentWorkItem"]
        Hire -->|many over time| Runtime["AgentRuntimeInstance"]
        Runtime --> Placement["ExecutionWorkloadAssignment"]
        Pool["ExecutionPool"] -->|capacity| Placement
        Org -->|runtime route| Pool
        Placement --> Attempt["ExecutionAssignmentAttempt"]
        Org --> Move["BusinessMigration"]
    end
    Enrollment -.-> Binding
    Move -.-> Import["BusinessImport at target"]
    Import -->|fresh local ID| Target["Destination Organization"]
```

| Change set | Proposed records | Primary existing records affected |
|---|---|---|
| [Enrollment](02-enrollment-and-access.md) | `FreeEnterpriseRegistration`, `FreeBusinessEnrollment`, `FreeEnrollmentBinding`, `BusinessBoundary`. Optional `BusinessSupportGrant` | Identity login mapping, `BusinessOnboardingOperation`, `Organization`, `OrganizationUser` |
| [Data isolation](03-business-data-and-memory.md) | `MemoryPartitionOwner` only if the existing catalog is insufficient | Installation, work, grants, partitions, protected state, attachments and realtime outbox |
| [Pool scheduling](04-execution-and-limits.md) | `RuntimePoolChange`, `RuntimeDefinitionLimit`, `PoolServicePosition` | `ExecutionPool`, assignment, assignment attempt, runtime, work attempt and hire operation |
| [Allowances](04-execution-and-limits.md#inference-and-background-costs) | `FreeTierPolicy`, `PlanningUsageAccount`, `PlanningUsageEntry` | `AgentWorkItem`, `InferenceSpend` and existing budget and provider limits |
| [Portability](05-business-migration.md) | `BusinessMigration`, `MigrationPairing`, `MigrationApproval`, `MigrationPart`, `BusinessImport`, `MigrationObjectMap`, `MigrationReceipt`, `MigrationRecoveryDecision` | Business lifecycle, first Office reservation, decisions, approved package references and purge rules |

`BusinessDataSession`, `ExecutionPoolResolver` and `BusinessMigrationWorker` are application services.
They need no separate deployment or persistent identities of their own. Use the existing inbox for
employee work. A first-party deployment requires a separately recoverable decision journal.

### Persistence conventions for all plans

- Use UUIDs for new Headquarters keys, UTC timestamps, and an incrementing `Revision` for mutable
  records with conditional updates. Market Identity subjects remain opaque strings. Local and Market
  IDs belong to separate stores. Never join on email or use a cross-database foreign key.
- Keep `Organization.Id` as the local business identity. Across installations use the pair of
  installation identity and local business ID. A new destination gets new local identities.
- Successful commands record an operation key, request fingerprint and stable result under a unique
  scope. Identical retries return that result. Reusing the key for another intent is a conflict.
  Store only content-free failure codes in control records.
- Prefer existing domain-specific outboxes. Where none applies, add a local `PlatformOperationOutbox`
  in the owning database with `Id, Kind, AggregateId, Revision, BusinessScopeId?, NextAttemptAt,
  LeaseUntil?, Attempt, DeliveredAt?`. Unique on kind, aggregate and revision. Store references only.
  Commit with the change, claim in bounded batches, reread under current authority, deduplicate effects
  at the receiver and retain exhausted deliveries for authorized recovery. No customer-facing broadcast.
- Every new store requires an owner, scoped readers and writers, retention policy, deletion behavior,
  restore test and migration path. Logs, dashboards and control outboxes contain no customer text,
  tokens, provider requests or credentials.

## Choices for the first review

1. Accept one verified human owner per free planning business and one entitlement per Market account
   for the pilot. Agree on the initial leadership allowance and which approved definitions qualify.
2. Select a deployment and privacy owner for the free fleet, model endpoints, support grants, independent
   recovery storage and retention periods. Measure capacity before promising a wait time or price.
3. Decide which checkpoint versions and agent packages qualify for migration. An unsupported required
   checkpoint blocks the move while the source remains usable.
4. Keep warm cross-installation process reuse, pool borrowing, collaboration between businesses,
   invitations, production compute and arbitrary plugins outside the pilot. Revisit each through its
   own security and capacity review.
