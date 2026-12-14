# Free hosted services for your personal Headquarters

Choose **Use C-Sweet hosting** if you want to reach Headquarters from your phone or connect accounts to plugins without running another service. Connecting your personal instance is **free**. Headquarters still runs on your machine, so keep it online when you want to connect remotely.

## What you get

- **Find Headquarters from your phone.** Sign in to the C-Sweet mobile app and pick your linked installation from **My Headquarters**. You can recognize it by name without remembering a server address. Once phone access is set up, C-Sweet relays encrypted traffic between the app and Headquarters.
- **Use one C-Sweet account across installations.** The app lists the installations your account can access. Linking an existing Headquarters preserves your local sign-in and recovery codes. You can still sign in locally if the hosted service is unavailable.
- **Connect only the accounts you choose.** Pair Headquarters once, then sign in through each supported plugin when you need it. C-Sweet manages the provider application credentials, so you can skip creating and storing those credentials on your machine. Checking availability grants no account access.
- **Leave service maintenance to C-Sweet.** You can skip setting up a public domain, HTTPS certificates, updates and backups for a separate Connection Service. You still manage your own Headquarters and its backups.

## Choose during setup

| At the Connections step | When to choose it | What happens next |
| --- | --- | --- |
| **Use C-Sweet hosting** | You want mobile access or plugin sign-in with less setup. | Check the service now, then finish pairing or phone setup as needed. |
| **Host my own** | You want to control the service infrastructure or already run a compatible service. | Connect an existing HTTPS address or follow the installation guide on your machine or another server. You manage the service and its configuration. |
| **Decide later** | You want to start locally. | A new installation starts with managed app connections off. Return to **Settings → Connections** when ready. An existing saved choice is preserved. |

Choose the service address carefully before pairing. A paired installation cannot switch directly to another service. Turning off app connections preserves the original pairing.

## Get connected

1. **Link your account for mobile access.** If registration offers **Hosted**, sign in or create a C-Sweet account and approve the named Headquarters. If you chose **Private**, you can link later under **Settings → C-Sweet account** when linking is enabled.
2. **Choose the connection service.** In **Connections**, select **Use C-Sweet hosting** and **Save and check availability**. If the choice is already saved, select **Check availability**. You can finish setup and return to **Settings → Connections** if the service is unavailable.
3. **For your phone**, expand **Connecting your phone?** and select **Check phone setup**. If a hosted route is required, ask your C-Sweet service administrator to enable it and follow the displayed instructions. Open the mobile app, select your Headquarters and approve the request in **Settings → Phones**. You can revoke the phone there too.
4. **For plugins**, follow **Prepare pairing** and verify the enrollment details from the service administrator. Then open the plugin, sign in and review the requested permissions. You can do this independently of phone setup.

See [Connection Service setup](implementation/connection-service-owner-pilot.md) for administrator instructions.

## Filing taxes

If your version includes the U.S. filing tools, you can use them with **any** connection choice. In **Finance → Books & planning → Tax center → Filing options**, choose the year and jurisdiction to find filing sites, including free options where available. Finish and submit your return on the site you choose. Opening a filing link sends no return data. C-Sweet does not sign or submit returns. Check eligibility and any fees on the filing site.
