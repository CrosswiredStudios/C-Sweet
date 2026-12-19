# Free hosted services for your personal Headquarters

Choose **C-Sweet account** during registration to use hosted connections automatically. Connecting your personal instance is **free**. Headquarters still runs on your machine, so keep it online when you want to connect remotely.

Want C-Sweet to run Headquarters for you? See [managed Headquarters hosting](features/hosted-platform/README.md).

## What you get

- **Find Headquarters from your phone.** Sign in to the C-Sweet mobile app and pick your linked installation from **My Headquarters**. You can recognize it by name without remembering a server address. Once phone access is set up, C-Sweet relays encrypted traffic between the app and Headquarters.
- **Use one C-Sweet account across installations.** The app lists the installations your account can access. Linking an existing Headquarters preserves your local sign-in and recovery codes. You can still sign in locally if the hosted service is unavailable.
- **Connect only the accounts you choose.** Pair Headquarters once, then sign in through each supported plugin when you need it. C-Sweet manages the provider application credentials, so you can skip creating and storing those credentials on your machine. Checking availability grants no account access.
- **Leave service maintenance to C-Sweet.** You can skip setting up a public domain, HTTPS certificates, updates and backups for a separate Connection Service. You still manage your own Headquarters and its backups.

## Manage connections

New installations with a **Local account** start with managed connections off. You can change either registration default in **Settings → Connections**.

| In Settings → Connections | When to choose it | What happens next |
| --- | --- | --- |
| **Use C-Sweet hosting** | You want mobile access or plugin sign-in with less setup. | Headquarters connects to the mobile relay automatically once linked. Pair supported apps separately. |
| **Host my own** | You want to control the service infrastructure or already run a compatible service. | Connect an existing HTTPS address or follow the installation guide on your machine or another server. You manage the service and its configuration. |
| **Turn off app connections** | You want to stop using the service. | Headquarters disables managed app connections and disconnects the automatic mobile relay. |

Choose the service address carefully before pairing. A paired installation cannot switch directly to another service. Turning off app connections preserves the original pairing.

## Get connected

1. **Link your account for mobile access.** Choose **C-Sweet account** during registration and approve the named Headquarters. If you chose **Local account**, you can link later under **Settings → C-Sweet account** when linking is enabled. Both sign-in options are free. The current phone setup still requires a linked account. [Account-free pairing for self-hosted relays](implementation/mobile-connectivity/phase-3-devices.md#3-implement-private-and-discovered-bootstrap) is pending.
2. **If you started locally**, go to **Settings → Connections**, select **Use C-Sweet hosting** and **Save and check availability**. Skip this step if you registered with a C-Sweet account. Linking an account later preserves your connection settings.
3. **Open the mobile app**, sign in with your C-Sweet account and select your Headquarters. Approve the new phone in **Settings → Phones**. You can revoke it there too. Headquarters sets up the encrypted relay connection automatically and retries if the service is unavailable. **Check phone setup** shows the current status. You can skip that check.
4. **For plugins**, follow **Prepare pairing** and verify the enrollment details from the service administrator. Then open the plugin, sign in and review the requested permissions. You can do this independently of phone setup.

See [Connection Service setup](implementation/connection-service-owner-pilot.md) for administrator instructions.

## Filing taxes

If your version includes the U.S. filing tools, you can use them with **any** connection choice. In **Finance → Books & planning → Tax center → Filing options**, choose the year and jurisdiction to find filing sites, including free options where available. Finish and submit your return on the site you choose. Opening a filing link sends no return data. C-Sweet does not sign or submit returns. Check eligibility and any fees on the filing site.
