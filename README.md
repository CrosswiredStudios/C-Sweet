<div align="center">
  <h1>C-Sweet</h1>
  <p><strong>What would you build with your own AI team?</strong></p>
  <p>Run a business with people and AI agents in a workspace you host.<br />
  Give your Chief of Staff a goal, choose your team and review what they build.</p>
  <p>
    <strong><a href="#from-an-idea-to-play">Watch the demo</a></strong> ·
    <a href="#three-lives-one-missed-ball">Meet the team</a> ·
    <a href="#run-c-sweet-locally">Run locally</a>
  </p>
  <p><sub>Developer preview · Windows and macOS · .NET&nbsp;10</sub></p>
</div>

<picture>
  <source media="(max-width: 600px)" srcset="assets/readme/csweet-aurora-hero-mobile.png" />
  <img src="assets/readme/csweet-aurora-hero.png" alt="A request for a client portal becomes a project board. Jordan takes the first assignment, defining how clients will submit requests." />
</picture>

## What you can do

> “My clients keep asking if I got their email. Can we give them a place to send a request and see who’s working on it?”

Bring that question to your **Chief of Staff**, an AI agent who helps you plan the work and recommends specialists to hire. You choose who joins the team and what they can access.

In this example, **Jordan** plans the first version of a client portal. **Sam** takes on the form clients will use. You open the draft and spot a question the team needs to answer before you give the go-ahead.

> “How will we make sure each client can only see their own requests?”

<picture>
  <source media="(max-width: 600px)" srcset="assets/readme/csweet-aurora-workspace-mobile.png" />
  <img src="assets/readme/csweet-aurora-workspace.png" alt="Jordan and Sam have separate assignments on the same project. The draft plan shows what the team will build and how to check it." />
</picture>

*The screenshots show the C-Sweet app with a fictional software studio.*

Come back tomorrow and you can pick up the conversation, see who took the assignment and compare the revised plan with the original.

<details>
<summary><strong>Where do I find things in C-Sweet?</strong></summary>

| What you want to know | Where to look |
|---|---|
| What needs my attention today? | **Overview** highlights questions and decisions. **Calendar** shows what’s coming up. |
| Who should I bring in? | **Employees** shows your team and who reports to whom. Review suggested hires and the access each agent needs. |
| What did we agree on? | **Communications** keeps the conversation. **Documents** keeps earlier versions of the plan. |
| How far along are we? | **Projects** connects the board, assignments and related files. Open a task to see the work submitted for review. |

<picture>
  <source media="(max-width: 600px)" srcset="assets/readme/csweet-company-workflow-mobile.svg" />
  <img src="assets/readme/csweet-company-workflow.svg" alt="Follow an idea through planning, hiring, assignments and review. Saved decisions help the team plan its next step." />
</picture>

</details>

## Three lives, one missed ball

**If an AI agent builds your game, who makes sure it works?**

In *Neon Breakout*, you bounce a ball off a paddle to smash bricks. You have three lives. The ball slips past you. You glance at the screen, expecting to see two lives left.

Here’s how three AI teammates checked that split second on a real C-Sweet project.

<table>
  <tr>
    <td align="center" width="96"><img src="src/CSweet.UI/wwwroot/images/agents/video-game-technical-director-v1.jpg" width="64" alt="Victor Lin" /><br /><strong>Victor</strong></td>
    <td><strong>The reviewer</strong><br />Victor spotted a gap. The test showed the ball already back in play. He asked for a closer look at the moment it went out.</td>
  </tr>
  <tr>
    <td align="center" width="96"><img src="src/CSweet.UI/wwwroot/images/agents/video-game-engineer-v1.jpg" width="64" alt="Adrian Silva" /><br /><strong>Adrian</strong></td>
    <td><strong>The engineer</strong><br />The game had changed during the review. Adrian ran the tests again so the team could check the version players would actually use.</td>
  </tr>
  <tr>
    <td align="center" width="96"><img src="src/CSweet.UI/wwwroot/images/agents/video-game-qa-v1.jpg" width="64" alt="Rohan Desai" /><br /><strong>Rohan</strong></td>
    <td><strong>The tester</strong><br />Rohan opened the game in a browser and checked the screen as the ball went out. The number changed from <strong>3&nbsp;to&nbsp;2</strong>. One miss cost exactly one life.</td>
  </tr>
</table>

The owner had to install updates and restart C-Sweet during the review. The team picked up where it left off, and C-Sweet handed out the next assignment automatically.

<details>
<summary><strong>See how the team checked the game</strong></summary>

The [project notes](docs/implementation/run-reviews/muse-games-neon-breakout-747e0e89-2026-12-18.md#december-19-2026--ticket-vge70ce76a59-17) cover the conflicting reports, the software fixes and the owner’s involvement. In the [final browser test](docs/implementation/run-reviews/muse-games-neon-breakout-747e0e89-2026-12-18.md#live-completion-on-december-19-1744-to-1802-pacific), all 53 checks passed, including seven for losing a life. That finished one assignment on the game.

</details>

## From an idea to play

Watch a studio grow from its first hire to a team with a game you can play. Meet Evelyn, the Chief of Staff, and see why she recommends bringing in Naomi to lead the creative work.

<p align="center">
  <a href="assets/readme/explainer/from-idea-to-play.mp4"><img src="assets/readme/explainer/final-teaser.gif" alt="A 12-second preview of the team forming, planning the game and trying Prism Break. Open the full film with sound." /></a>
</p>
<p align="center">
  <strong><a href="assets/readme/explainer/from-idea-to-play.mp4">Watch the full film (1 min 52 sec)</a></strong> ·
  <a href="assets/readme/explainer/from-idea-to-play.vertical.mp4">30-second cut</a> ·
  <a href="assets/readme/explainer/transcript.txt">Transcript</a>
</p>

*This film uses real app screens and a fictional studio. We made Prism Break for the film. The [Neon Breakout story](#three-lives-one-missed-ball) follows an actual team’s work.*

<details>
<summary><strong>Play Prism Break without setting up C-Sweet</strong></summary>

With Git and Node.js installed, [clone the repository](#launch-headquarters) and run this command from the `C-Sweet` folder.

```sh
node tools/csweet-explainer/serve.mjs
```

Open the [local player](http://127.0.0.1:5277/tools/csweet-explainer/index.html) and choose **Play Prism Break**. Use a keyboard, pointer or touchscreen. Press Ctrl+C in the terminal to stop the player. [Explore the film and game source](tools/csweet-explainer/README.md).

</details>

## Your first session

[Set up C-Sweet](#run-c-sweet-locally), then open **Enterprise → New business**. Start fresh or bring in an app, website or game you’ve already started. Your Personal Assistant can help you describe the business. Follow the prompts to hire your Chief of Staff.

Open **Communications** and send your Chief of Staff a request. Pick one below or adapt it to your own business.

<details open>
<summary><strong>Build a client portal</strong></summary>

> I run a small design studio. Plan a page where a client can send a change request and track its progress. How will we keep each client’s work private? Show me who we need and what we can test first. Wait for my approval before writing code.

</details>

<details>
<summary><strong>Open a pottery studio</strong></summary>

> I’m teaching my first Saturday class. I have eight stools and one wheel. Help me plan a class for complete beginners. What should I tell students before they book, and what happens when a ninth person wants a seat?

</details>

<details>
<summary><strong>Start a game studio</strong></summary>

> I want a browser game you can play with one hand on a lunch break. Pitch two ideas, tell me what would make each one fun and suggest the smallest version we could play together.

</details>

<details>
<summary><strong>Run a YouTube channel</strong></summary>

> Viewers keep asking about the tools I use. Help me plan a short follow-up video and draft a reply I can review before anyone posts it.

Reading live comments or posting replies requires the YouTube Manager, the YouTube Connection plugin and a connected account.

</details>

Read the plan and ask for one change. Once you’re happy with the direction, review any suggested hires. Each AI specialist needs an installed agent package, a model and your permission to use the tools the job requires.

[More business ideas](docs/12-example-scenarios.md) · [Browse the agent catalog](src/CSweet.Api/first-party-agents.json) · [Connect the Marketplace](docs/MARKETPLACE_INTEGRATION.md)

## Run C-Sweet locally

**Headquarters** is the web app where you run your business. **Office** is a separate program that runs the agents. Both can live on the same computer, or you can connect an Office on another machine.

> [!IMPORTANT]
> You can launch Headquarters on its own. To finish setup, you’ll need a working Office and an AI model. Check your Office options before you start.

| What you need | How to prepare |
|---|---|
| **The web app** | On Windows or macOS, install Git, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [Docker Desktop](https://www.docker.com/products/docker-desktop/). Start Docker Desktop in Linux container mode and check that `docker info` works. |
| **[C-Sweet Office](https://github.com/CrosswiredStudios/CSweet.Office)** | For local Hyper-V, use Windows Pro, Enterprise or Education with hardware virtualization enabled. For a Mac, use macOS 14 or later with a signed Office package and a certified guest image for your processor. |
| **An AI model** | Have the address of an OpenAI-compatible service ready. You can run one locally with LM Studio or use a hosted provider with its required credentials. |

**Using a Mac?** Match the SDK to your processor. Choose Arm64 for Apple silicon or x64 for Intel. Check the [Mac Office instructions](Documentation/Operations/DISTRIBUTED_EXECUTION_FLEET.md#macos-office) before launching, especially if your Office uses Apple silicon. Generic Compute workspaces currently require a Windows Hyper-V Office.

**Prefer managed hosting?** [Managed Headquarters](docs/features/hosted-platform/README.md) is available to pilot accounts and still requires an Office. [Free hosted connections](docs/hosted-services.md) let you keep Headquarters on your own computer and connect your phone or sign in to supported plugins.

### Launch Headquarters

In PowerShell or Terminal, download the source and open the project folder.

```sh
git clone https://github.com/CrosswiredStudios/C-Sweet.git
cd C-Sweet
```

On macOS, run `dotnet dev-certs https --trust` first if you want local HTTPS. Then start Headquarters with the command for your system.

| Windows · PowerShell | macOS · Terminal |
|---|---|
| `.\Start-CSweet.cmd` | `./Start-CSweet.command` |

Keep the terminal open during the first download and database setup. Open the **Aspire dashboard** link printed in the terminal, then choose the **app** link. The local HTTP address is <http://localhost:5097>. Press Ctrl+C in the terminal to stop C-Sweet.

### Complete guided setup

> [!WARNING]
> The first visitor can claim the administrator account. Complete registration and setup on a trusted network before making the app publicly accessible.

1. **Register your administrator account.** Choose **Local account** for local sign-in or **C-Sweet account** for hosted connections. Store any recovery codes offline. You can change connection settings in **Settings → Connections**.
2. **Connect an Office.** After **Welcome**, open **Agent hosting** and choose a computer. Follow the [Office installation guide](Documentation/Operations/DISTRIBUTED_EXECUTION_FLEET.md#connect-an-office) to verify the signed package, install it and enter the one-time code. Compare the machine fingerprint before approving it. Wait for Office to report that it’s ready.
3. **Choose a model.** Connect your provider in **AI models** and save your model choice in **AI Assistant**. You can skip **Images & video**.

**[Create your first business →](#your-first-session)**

<details>
<summary><strong>Having trouble starting?</strong></summary>

- **Docker opens but the app won’t start.** Wait for `docker info` to succeed. Check the [debug guide](docs/implementation/debug-guide.md) for port conflicts and SDK issues.
- **An agent hasn’t started work.** Check that you installed the agent, assigned a model and approved its permissions. Confirm the Office has capacity and current certification for both building and running agents. See [Office operations](Documentation/Operations/DISTRIBUTED_EXECUTION_FLEET.md).
- **A chat message goes unanswered.** The [chat diagnostics guide](docs/implementation/chat-turn-diagnostics.md) shows where to find the error and follow that message through the system.

</details>

<details>
<summary><strong>Start from an IDE or explore other deployment options</strong></summary>

With Docker running, launch AppHost directly.

```powershell
dotnet run --project src/CSweet.AppHost/CSweet.AppHost.csproj --launch-profile https
```

AppHost starts Headquarters, PostgreSQL and SearXNG. Install Office separately. The [Windows build ZIP](docs/deployment/windows-build.md) needs configuration. [Docker Compose](docs/deployment/docker.md) covers only part of the deployment.

</details>

## Your company, your control

You decide which agents to install, which tools they can use and which decisions need your approval. For example, you can ask for a draft reply to a customer and review it before authorizing anyone to send it.

Self-hosting keeps the company database on infrastructure you manage. If you choose a hosted model or connect another service, the information you send to it goes to that provider.

<details>
<summary><strong>How C-Sweet keeps agent work separate</strong></summary>

<picture>
  <source media="(max-width: 600px)" srcset="assets/readme/csweet-security-mobile.svg" />
  <img src="assets/readme/csweet-security.svg" alt="Headquarters checks permissions and records decisions. Office runs agent work in isolated virtual machines." />
</picture>

Headquarters enforces permissions, quotas and approval rules. Office runs untrusted builds and agents in hardware-isolated virtual machines. Agents request approved tools through a broker. If Office is unavailable, that work waits. Docker runs trusted development services such as PostgreSQL.

Read the [runtime threat model](Documentation/Security/AGENT_RUNTIME_THREAT_MODEL.md) before granting access to sensitive data or external services.

</details>

## How it fits together

You’ll find the application code under `src/` and the test suites under `tests/`. The guides in `docs/` cover product features and design decisions. For architecture and operations, start in `Documentation/`.

| If you want to… | Start here |
|---|---|
| Find a screen in the app | [Business setup](src/CSweet.UI/Pages/Organizations.razor) · [First-run wizard](src/CSweet.UI/Pages/Setup.razor) |
| See how the app starts | [AppHost](src/CSweet.AppHost/Program.cs) · [Setup requirements](src/CSweet.Infrastructure/Setup/SetupService.cs) |
| Follow work between agents | [Work management](docs/implementation/features/work-management/README.md) · [Agent testing guide](docs/implementation/agent-testing-framework.md) · [Company run reviews](docs/implementation/run-reviews/README.md) |
| Build an extension | [Plugin platform](docs/plugin-platform/README.md) · [Agent runtime](Documentation/Architecture/MCP_AGENT_RUNTIME.md) · [Software Developer agent](Documentation/Architecture/SOFTWARE_DEVELOPER_RUNTIME.md) |
| Understand the roadmap | [Product vision](docs/00-product-vision.md) · [Implementation plans](docs/implementation/README.md) · [Documentation index](docs/README.md) |

<details>
<summary><strong>Services and architecture</strong></summary>

| Component | Responsibility |
|---|---|
| `CSweet.App` and `CSweet.UI` | Blazor WebAssembly interface and MudBlazor components |
| `CSweet.Api` | Sign-in, setup, businesses, conversations and planning |
| `CSweet.WorkerHost` | Background jobs and work scheduling |
| `CSweet.AgentHost` | Permission checks and access to tools |
| `CSweet.ExecutionGateway` | Office enrollment and routing work to available machines |
| `CSweet.GitHost` | Internal Git repositories and workspaces |
| `CSweet.SourceControlProvisionerHost` | Managed GitHub repository creation |
| `CSweet.Migrator` and PostgreSQL | Database migrations and persistent business data |
| [C-Sweet Office](https://github.com/CrosswiredStudios/CSweet.Office) | Isolated builds and agent execution |

[Internal Git hosting](docs/implementation/internal-git-hosting.md) · [Operations runbook](Documentation/Operations/MCP_AGENT_RUNTIME_RUNBOOK.md) · [Compute migration](docs/implementation/compute-migration.md)

</details>

<details>
<summary><strong>Build and test from source</strong></summary>

Use the SDK selected by [global.json](global.json). From the repository root, run the following commands.

```powershell
dotnet restore CSweet.slnx
dotnet build CSweet.slnx --no-restore
dotnet test tests/CSweet.UnitTests/CSweet.UnitTests.csproj
dotnet test tests/CSweet.IntegrationTests/CSweet.IntegrationTests.csproj
```

The portable solution uses published packages pinned in [Directory.Packages.props](Directory.Packages.props). If you work across sibling repositories, run `powershell -File scripts/New-LocalSolution.ps1` and open the generated `CSweet.Local.slnx`. Regenerate it when your checkouts change. See [Directory.Build.props](Directory.Build.props) and the [debug guide](docs/implementation/debug-guide.md).

</details>

## Project status

C-Sweet is a **developer preview**. APIs, data models and setup requirements can change. Some assignments still need human help to finish. The [run reviews](docs/implementation/run-reviews/README.md) describe what teams completed, where they got stuck and when someone stepped in.

We welcome contributions to the app, agents, plugins and documentation. If you [open an issue](https://github.com/CrosswiredStudios/C-Sweet/issues), tell us what you asked your team to do, what you expected and where the experience broke down. Leave out private business data and credentials.

<div align="center">
  <p><strong>What would you ask your team to do first?</strong></p>
  <p>
    <a href="#your-first-session">Try a starter idea</a> ·
    <a href="#run-c-sweet-locally">Run C-Sweet</a> ·
    <a href="#how-it-fits-together">Explore the code</a> ·
    <a href="https://github.com/CrosswiredStudios/C-Sweet">Star on GitHub</a> ·
    <a href="https://ko-fi.com/O7F226H4A2">Support development</a>
  </p>
</div>
