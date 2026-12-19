# Purchasing a hosted Headquarters through Marketplace

[Overview](README.md) · [Linux deployment](13-linux-headquarters-deployment.md) · [Implementation evidence](11-evidence-and-sources.md)

**Managed hosting is implemented.** As of December 14, 2026, the Market code uses
Stripe test subscriptions. In service mode, eligible pilot accounts can provision
a real Headquarters. Mock mode simulates setup and returns a test address.

## The first purchase

1. Open **Hosting** (`/hosting`) in Market and choose **Build Plan**. Sign in with
   the account that will own the workspace.
2. Review the plan at `/hosting/review`. The hardware pilot starts with one
   Headquarters at $99/month. Mock checkout also lets you select Office quantities.
   Continue to Stripe Checkout with a test card.
3. Open **My Headquarters** (`/account/headquarters`). **Billing** and **Workspace**
   show separate states. You can leave the page and come back to the same order.
4. Once the workspace is **Ready**, open its address and sign in with the purchasing
   account. Name the workspace and complete setup. [Linking an Office](../../implementation/office-device-onboarding.md)
   and configuring models are separate steps.

### Following an order

Open **Order details** at `/account/hosting/orders/{orderId}` for the specific purchase.

| What you see | What to do |
|---|---|
| Awaiting payment | If you left before paying, use **Return to Stripe Checkout**. If you completed payment, allow time for confirmation. |
| Paid and setting up | Keep the original order. Market retries provisioning under the same order ID. |
| Setup delayed | Check the order details and keep the order ID for support. Starting a second subscription will not repair the first. |
| Ready | Open the workspace from **My Headquarters**. A mock address only demonstrates the handoff. |

## Service ownership and handoff

| Step | Implementation |
|---|---|
| Checkout | Market’s `HostingCheckout` checks eligibility, saves the owner, plan and provisioning mode, and creates a first-party subscription. |
| Payment | `HostingWebhook` verifies Stripe’s signed event and payment details. Returning to Market in the browser cannot authorize provisioning. |
| Deployment | `HostingFulfillment` sends `HostingDeploymentRequest` to the private Hosting service with `PUT /v1/deployments/{orderId}`. It repeats the same request to read progress after an interruption. |
| Readiness | CSweet.Hosting provisions a [Linux VM on TrueNAS](13-linux-headquarters-deployment.md) and checks the buyer reservation through the tenant’s HTTPS route. Market checks the order ID, ready state and workspace origin in `HostingDeploymentResult` before showing the link. |

## Workspace address

The assigned address is `https://hq-<order ID without hyphens>.c-sweet.app/`.
[HostedWebTenant.From](../../../src/CSweet.Api/Auth/HostedWebSignIn.cs) checks
the hostname against the deployment ID. The buyer’s Market identity controls
first access. Sharing the URL grants no ownership rights.

## Subscription lifecycle

Use **Manage billing** to open the Stripe portal. For a paid workspace, **My Headquarters**
offers two cancellation choices. Both require confirmation and remove hosted data
when access ends.

- **Cancel renewal** keeps the workspace available through the paid period.
- **Delete now** ends access and billing immediately.

Market confirms the subscription has ended and retries `DELETE /v1/deployments/{orderId}`
until Hosting confirms retirement. Market then removes the installation and its
hosted sign-in credentials. The Market account and billing history remain.
**Set up a new Headquarters** creates a new order and workspace address.

## Verification and original design

See the [Market walkthrough](../../../../CSweet.Market/docs/HOSTED_HEADQUARTERS.md)
for Stripe test setup, mock and hardware deployments, and cancellation checks.
The [acceptance scenarios](10-acceptance-scenarios.md) cover broader recovery,
capacity and billing requirements.

The November 20, 2026 [interactive prototype](design/purchase.html),
[Aurora Light board](design/aurora-pages.webp) and [Black & Gold board](design/gold-pages.webp)
preserve the original design. They use sample accounts, prices and simulated handoffs.
