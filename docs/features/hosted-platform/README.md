# C-Sweet hosted platform and hybrid Offices

**Managed Headquarters hosting is implemented.** Updated December 14, 2026.

In Market, choose **Hosting → Build Plan**. After checkout, return to
**My Headquarters** to follow setup and open the workspace with the purchasing
account. C-Sweet runs Headquarters and its database in a dedicated Linux VM.
You can close the browser while setup runs.

| What you need | Where to start |
|---|---|
| C-Sweet runs Headquarters | [Purchase and account management](12-marketplace-hosted-purchase.md). Market uses Stripe test mode and limits real deployments to pilot accounts. |
| You run Headquarters and want mobile access or plugin sign-in | [Free hosted connections](../../hosted-services.md). Your machine still runs Headquarters. |
| Your computer runs agents for a managed workspace | [Office setup and linking](../../implementation/office-device-onboarding.md). A ready Headquarters still needs an enrolled Office with capacity to execute work. |
| You operate the hosting infrastructure | [Linux release, provisioning and readiness](13-linux-headquarters-deployment.md). |

## Hybrid Office and model design

The diagram includes proposed options for rented execution capacity, private
model connections and managed inference. The initial hardware checkout covers
Headquarters only. See the [acceptance scenarios](10-acceptance-scenarios.md)
for the evidence needed for each combination.

```mermaid
flowchart LR
    Customer["Customer browser"] --> HQ["Hosted Headquarters"]
    LocalOffice["Customer Office"] -->|"Outbound authenticated session"| HQ
    HostedOffice["C-Sweet hosted Office"] -->|"Outbound authenticated session"| HQ
    HQ --> Models["Model broker"]
    Models --> API["Managed or BYOK provider"]
    Connector["Private model connector"] -->|"Outbound authenticated session"| HQ
    Connector --> LLM["Approved local or LAN model"]
```

Arrows labeled **outbound session** show which side opens the network connection.
Once established, the session carries authorized requests and responses in both
directions. Headquarters does not need to dial into the customer's home network.

## Agreed product direction

- Market serves the hosted Headquarters offer at `/hosting`.
- Customers receive separate Headquarters instances and can connect multiple Offices.
- Shared physical hosting is acceptable with appropriate customer isolation.
- Offer customer-owned and hosted Offices, managed inference, BYOK, and private models.
- The private-model connector must also work without installing an Office runtime.
- Charge a Headquarters subscription, an Office fee, active-agent fees, and managed
  inference usage. Customer-owned Offices carry a smaller connection/management fee.
- Charge an agent's full monthly fee if it works during that billing period.
- Hosted Offices have a fixed monthly tier fee. An entry Office may sleep when idle.
- Use TrueNAS for real provisioning tests. The developer manages VM cleanup between runs. The Mac
  Studio runs Market and CSweet.Hosting. The Windows PC can serve as a linked Office.
  See the [provisioning service](08-hosting-and-migration.md#first-provisioning-service).
- Keep a migration path to affordable hosting and later US managed cloud, with AWS
  the current candidate rather than an already purchased or certified deployment.

Office prices, tier sizes, recovery targets, and detailed billing policies
remain proposals. See the [decision register](09-decisions-and-questions.md).

## Read by question

| Your question | Document |
|---|---|
| What would a customer buy and experience? | [01 — Product and customer journeys](01-product-and-journeys.md) |
| What runs where, and what separates customers? | [02 — Architecture and tenancy](02-architecture-and-tenancy.md) |
| How can an Office connect without opening ports? | [03 — Office connectivity](03-office-connectivity.md) |
| How do local models, BYOK, and managed models coexist? | [04 — Model connectivity](04-model-connectivity.md) |
| Who can access data, keys, and customer computers? | [05 — Security and data boundaries](05-security-and-data.md) |
| What do we charge, and what does it cost us? | [06 — Pricing and unit economics](06-pricing-and-economics.md) |
| What can we build and validate on the owned PC? | [07 — Owned-server validation](07-owned-server-validation.md) |
| How do we choose hosting and move later? | [08 — Hosting and migration](08-hosting-and-migration.md) |
| Which choices are settled, proposed, or unresolved? | [09 — Decisions and questions](09-decisions-and-questions.md) |
| What evidence would make the feature ready? | [10 — Acceptance scenarios](10-acceptance-scenarios.md) |
| Which statements come from code or external sources? | [11 — Evidence and source map](11-evidence-and-sources.md) |
| How does a Marketplace purchase become a working Headquarters? | [12 — Marketplace hosted purchase](12-marketplace-hosted-purchase.md) |
| How do we build the Linux release and test it on the NAS? | [13 — Linux Headquarters deployment](13-linux-headquarters-deployment.md) |

For a product review, read **01 → 06 → 09**. For a technical review, read
**02 → 03 → 04 → 05 → 10**. For development and operating cost, read **07 → 08 → 06**.

## Illustrative customer bill

The pilot uses a $99/month Headquarters plan in Stripe test mode. Under the
proposed pricing model, one linked Office ($9) and three active agents ($30)
would bring the monthly total to **$138** before inference. Using a Standard
hosted Office ($69) instead would bring it to **$198**. With BYOK, the customer
pays the model provider separately.

## Important distinctions

| Distinction | Why it matters |
|---|---|
| Hired agents versus concurrent workloads | Ten hired agents do not require ten continuously running VMs. |
| Customer-owned Office versus hosted Office | Only the latter consumes C-Sweet-funded execution capacity. |
| Local inference versus local-only data | Hosted Headquarters still handles prompts, results, history, and policy. |
| Existing Office tunnel versus proposed model connector | The first exists; the second is a new bounded capability. |
| Tailscale development access versus customer connectivity | Customer Office connections must work without joining our tailnet. |
| Product validation versus production certification | Local success does not prove cloud isolation, availability, or capacity. |

## How to review and revise

Each topic owns its details. Update prices and formulas in document 06, record the
decision in document 09, then update dependent examples. Use decision IDs in review
comments, such as **Q-03** for first-use agent billing or **Q-07** for private endpoint
scope. Keep unvalidated assumptions visible instead of turning them into promises.

Keep the [implementation evidence](11-evidence-and-sources.md) current when
purchase, deployment or owner access changes.
