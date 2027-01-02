# C-Sweet Implementation Plans

Current orchestration work is in [Phase 4, recover active work](features/work-management/orchestration-phase-4-handoff.md).
Use the machine-specific run reviews to distinguish the OmniBook assembly trial from desktop Office recovery.

> **Historical planning set:** Several phase documents in this folder describe the original
> Docker-first distribution and Docker agent-runner design. They remain useful as implementation
> history, but they are not current setup or security instructions. Use the repository
> [README](../../README.md), the [Docker infrastructure guide](../deployment/docker.md), and the
> [agent isolation security overview](../../Documentation/Architecture/AGENT_ISOLATION_SECURITY_OVERVIEW.md)
> for the current architecture. Docker is still required for trusted development infrastructure;
> it is no longer an untrusted-agent isolation mechanism.

Last updated: 2027-01-01

- [C-Sweet Operator](csweet-operator.md) — local observer access, workflow diagnosis, recovery and verification roadmap.

## Purpose

This folder breaks the proposed C-Sweet implementation into phased plans that can be handed to junior developers. The project vision is an open-source, self-hostable application that lets a user model a business, define executive-style goals, assign work to AI or human workers, review artifacts, and eventually connect to a live marketplace of third-party workers.

The first production goal is not the marketplace. The first production goal is a reliable local vertical slice:

> A user launches C-Sweet through Docker or the developer AppHost, completes first-run system setup, connects to a local or hosted LLM provider, creates their first business, runs a first agent-generated task, and approves the resulting artifact.

## Document map

[Business setup](features/existing-work-intake.md) covers the new and existing entity
paths, free California record intake and optional EIN guidance.
[Add Project](features/manager-led-project-intake.md) proposes one wizard for Overview
and Projects. Owners assign or hire a manager to lead planning and import existing work.

[Project pipelines and QA deployments](./project-pipelines.md) covers setup, merge triggers, reservations, demo access, and recovery.

[Developing C-Sweet on existing GitHub repositories](github-development/README.md)
proposes a first agent-authored pull request on the public platform repository,
selective workspaces, verified .NET builds and coordinated changes across repositories.
It includes the delivery design, recovery tests and rollout criteria.

[Agent-managed environments and build pipelines](agent-managed-builds/README.md) plans removal
of the toolchain plugin requirement. It covers project-owned setup, generic compute jobs,
exact-candidate review, staged migration and retirement of certified recipe dispatch.
The [tool and library approval policy](agent-managed-builds/approvals.md) specifies
human review by default and explicit, scoped delegation.

[Autonomous company runs](autonomous-company-runs.md) explains how to resume an existing run,
investigate stalls, verify recovery after an upgrade and assess delivery against the owner's brief.

[Game studio first-sprint implementation plan](game-studio-first-sprint.md) assigns the platform
and agent changes, gives the recovery sequence for the retained PRISM BREAK proposal, and defines
how a fresh team proves it can start a sprint and claim its first implementation task.

[Managed Headquarters hosting](../features/hosted-platform/README.md) covers the Market
purchase flow, Linux deployment, owner sign-in and Office linking.

[Get Started on shared Headquarters](features/shared-headquarters-and-business-portability.md)
reviews the launch blockers for hosting unrelated businesses on a first-party Free Enterprise.
It covers Market registration, business permissions, agent memory, shared Office pools and isolation tests.
The [Business Migration Service](features/business-migration-service.md) draft covers moving one
business to managed or personal Headquarters and recovering interrupted moves.
Start with the [shared Headquarters engineering plans](shared-headquarters/README.md) for the
design review, proposed entities, transaction boundaries, rollout order and verification cases.

[Unattended machine operations](unattended-machine-operations/README.md) covers Windows
Office compute setup and the remaining acceptance checks for private and hosted deployments.

[Standalone agent testing framework](agent-testing-framework.md) plans the shared SDK dispatcher,
incident and new-flow scenarios, and the Codex and Claude Code development workflow from a local
`dotnet test` run through pull-request and release verification.

[Agent evaluation and execution improvements](agent-performance/README.md) starts with
repeatable harness comparisons and advisory employee reviews in Headquarters. It then covers
execution costs, context compaction and bounded concurrent reads. This is a proposed plan.

[Agent interoperability](agent-interoperability.md) covers explicit handoffs, independent
participants, draft correction, and checks for assumptions about another agent's wording.

[Memory implementation plan and test suite](memory/README.md) starts with a runnable baseline
across the store, Headquarters and AgentTestHost. It maps the challenge catalogue, production
changes, agent packages and recovery checks to the existing memory register.

[Automatic agent memory and work recovery](features/automatic-agent-continuity-and-recovery.md)
proposes SDK-owned continuity, automatic journals, connected work history, shared memory prompt
composition and verified recovery through public interactions, with third-party compatibility,
failure tests, full delivery journeys and upgrade/release acceptance. This is a review draft;
implementation has not started.

[Staffing review continuation](staffing-review-continuation.md) maps exact dependency waits, latest-review
reassessment, full staffing narratives, generic third-party interactions and retained Brickfall recovery.

[Planning recovery and scoped progress](planning-recovery-and-scoped-progress.md) maps current
installation authorization, shared durable manager follow-through, future-outcome impact and retained
  Prism Break recovery, with regression coverage and publication order. Its resolution implementation
  describes self-resolving public interactions, current-operation recovery and additive future-work
  refinement usable without SDK inheritance, plus the automated journey boundaries and live rollout
  acceptance still required.

[Adaptive planning](adaptive-planning.md) covers board measurements, planning judgments,
technical deferrals, replay and harness verification.

[Current planning context and reply recovery](planning-context-and-reply-recovery.md) maps typed
planning advice, current staffing/resource facts, agent-owned decision reassessment and retained
Prism Break recovery, with package versions and rollout steps.

[Agent CI dependency fallback](agent-ci-dependency-fallback.md) maps exact-version
NuGet resolution, reviewed SDK/contracts source commits, temporary package feeds,
workflow coverage and dependency provenance across standalone agent repositories.

[Live run analysis playbook](live-run-analysis-playbook.md) covers API access, read endpoints,
the symptom-to-source procedure and the metrics to record for a company run in progress.

[Business startup run comparisons](run-reviews/README.md) tracks observed agent interactions,
decisions, installed versions and delivery milestones across fresh-business runs, starting with
the November 15 Qwen Games and Prism Break baseline.

[Overview work recovery](features/work-management/overview-work-attention.md) maps canonical blocked-work
cards, authorized retry choices, owner pause semantics, named staffing choices and exact-package review.

[Decision content and staffing recovery](decision-content-and-staffing-recovery.md) maps unbounded
authored decision text, PostgreSQL migration coverage, carried-forward staffing correction authority,
and the QFN Games Prism Break publish/retry steps.

[Meaningful planning ownership](meaningful-planning-ownership.md) maps obligation ownership,
agent reconciliation, evidence-based manager questions, scoped progress, unbounded personal reports,
and source-based upgrade recovery.

[Issue lifecycle and Overview proposal](features/work-management/issue-lifecycle-and-overview-proposal.md)
proposes durable issue identity, consolidated reconciliation, truthful record retirement, shared
attention eligibility, concise cards, and recovery of existing noisy business runs.

[Model output contracts](agent-model-output-contracts.md) lists the rules and review checklist
for agent steps that submit model-produced JSON to the platform.

[Durable resource fulfillment](resource-fulfillment.md) maps agent requests, exact manager
approval, published tool acquisition, verified readiness and restart-safe project continuation.

[Corrective delivery lifecycle and agent collaboration](features/work-management/corrective-delivery-lifecycle.md)
tracks durable correction handoffs, reporting separation, findings, dependency
contracts, proportional planning, verification and the Prism Break rollout.

[Reasoning effort](reasoning-effort.md) covers model support, provider and employee defaults,
bulk updates, per-call preferences and provider request formats.

[Agent model capacity](agent-token-budgets.md) maps configured model capacity, removal of
hidden task limits, context preservation and incomplete-generation diagnostics.

[Developer execution plans and progress recovery](developer-execution-workflow.md)
maps Adrian and Daniel's short persisted plans, evidence-based progress checks and
checkpoint handoffs for unavailable infrastructure.

[Standalone Office onboarding](office-device-onboarding.md) tracks the installer and local Office page,
private and managed Headquarters linking, phone approval, hosted gateway deployment, and the
operator README. Each phase names the repositories and the user journey that verifies it.

[Managed connection service](managed-connection-service-plan.md) plans provider-neutral, plugin-driven
one-click account connections with a central vault and optional customer-owned credentials. The
[Google registration checklist](../deployment/google-youtube-connection-setup.md) separates operator
registration, development testing and production review from ordinary customer consent.

[C-Sweet mobile product and implementation handbook](mobile-connectivity/README.md) covers the
standalone phone client, Enterprise landing and switching, shared and private identity, device
management, and the official or self-hosted relay. Eight issue-oriented phase guides connect
screen designs to workflow acceptance. Limited pilots precede general release with functional
parity for authorized running-Headquarters workflows. Runtime delivery is pending.

[Managed provider execution](managed-provider-execution.md) maps service-owned read/media relay,
Core approval and attachment provenance, native account authority and staged adoption boundaries.

[Living budgets and financial controls](living-budgets/README.md) proposes the $0 starting
budget, CFO and CEO approval journey, paid inference metering, Paperclip parity targets,
screen designs and financial acceptance scenarios.

[Finance Agent and financial connectors](finance-agent-and-connectors.md) plans the SimpleFIN
pilot, enterprise provider selection, client-owned connections for MSPs, and the path from
cash monitoring to reconciliation and bookkeeping.

[Books and planning](features/finance-books.md) describes the Finance workspace, specialist
catalog, synthetic walkthrough, reporting boundaries and recovery tests.

[Build provider setup](toolchain-build-setup.md) maps the current business-scoped toolchain
installation and certification flow. The [migration plan](agent-managed-builds/verification.md)
describes how to preserve existing builds and reviews during its retirement.

[Game studio startup recovery](game-studio-startup-recovery.md) maps Producer ownership, metadata validation, revised proposal recovery and platform token-budget configuration boundaries.

[Project-proposal contract and recovery](game-studio-project-proposal-recovery.md)
maps the Super Awesome Games fresh-start schema failure, contract-derived broker
validation, durable Director waits and idempotent Producer submission recovery.

[Game studio role boundaries](game-studio-role-boundaries.md) defines the Director/Creative/Producer split, exact pitch and creative review gates, SDK interaction primitives, and reproducible concept-to-demo verification.

[Playable demos, CEO feedback and production revisions](game-demo-feedback-and-revision.md) plans Marcus’s demo invitations, Gabriel’s assessment of the roadmap and active sprint, and delivery of the revised game to the CEO.

[Semantic GDD validation](gdd-semantic-validation.md) maps layout-independent planning
review, optional shared GDD wire contracts, scoped failures and third-party JSON tests.

[Production-brief review and correction](game-studio-production-review.md) maps bounded corrective passes, the stable creative checklist and finding history, compact briefs, and exact source evidence handoffs.

[Prism Break project setup recovery](prism-break-project-setup-recovery.md) documents
artifact-aware collaboration loop detection, repeated-failure self-requeue suppression,
notification reuse, Producer metadata corrections, project-state promotion, resumed
summary idempotency, technical planning schema compatibility and evidence-preserving recovery.

[Engineering prerequisites and pending planning decisions](planning-prerequisite-handoff-2026-10-23.md)
documents the Neon Shatter Phaser-pin planning deadlock, bounded prerequisite handoff,
subsequent missing QA output, prevention rules and tests, and live recovery evidence.

[Assignment-scoped QA Git history](internal-git-hosting.md#assignment-scoped-qa-history) maps the
read-only inspection boundary, conventional generated subjects, release rollout and remaining UI gaps.

[Browser testing compute](browser-testing-compute.md) maps the reusable offline Playwright/Chromium
workload, exact-build QA binding, durable completion recovery, retained evidence and rollout.

[OpenHands developer pilot](openhands-developer-pilot.md) maps the independent execution adapter,
SDK 5.1.0 research/checkpoints, protected storage, verification and opt-in rollout.

[Progressive game planning](progressive-game-planning.md) describes complete scope outlines,
bounded increment refinement, checkpoint recovery, independent delivery acceptance and the
verified Sweet Sweet Games rollout.

[Adaptive game planning](adaptive-game-planning.md) proposes earlier Epic publication,
staffing based on upcoming work, sprint reviews, and a comparative Breakout pilot.

[Planning through project completion](planning-to-project-completion.md) maps the current
cross-agent lifecycle, identifies handoff gaps, and defines the coordinated implementation
and acceptance plan from approved brief through successor sprints and final release.
Its [three code journeys](planning-lifecycle-code-trace.md) record the follow-up source
trace, representative specialist audit, revised recommendations and remaining runtime proof.

[Delegation with tracking](features/delegation-with-tracking.md) describes instruction publication,
canonical work, coordinator reporting, subscriptions, recovery and the future continuity boundary.

Current execution: [single execution contract](features/work-management/canonical-execution-contract.md) documents the breaking cutover, regression coverage and remaining live-run prerequisites.

Current delivery: [hierarchical orchestration and release integration](features/work-management/hierarchical-delivery.md) documents canonical assignments, scope activation, branch bindings, QA, aggregate acceptance, recovery and clean installation.

Read these files in order:

Current onboarding: [Personal Assistant and repository business onboarding](features/personal-assistant-repository-onboarding.md) documents business-first creation, durable suggestions, reusable import sessions, separate project profiles and governed adoption of existing projects.

1. [00 Architecture Baseline](./00-architecture-baseline.md)
2. [01A Phase 1A - Docker Containerization and Distribution](./phases/01a-docker-containerization-and-distribution.md)
3. [05 Phase 5 - Microsoft Agent Framework Integration](./phases/05-microsoft-agent-framework-integration.md)
4. [06 Phase 6 - Core Business Domain](./phases/06-core-business-domain.md)
5. [07 Phase 7 - Business Onboarding](./phases/07-business-onboarding.md)
6. [08 Phase 8 - First Agent Workflow](./phases/08-first-agent-workflow.md)
7. [09 Phase 9 - Worker Runtime and Worker Contract](./phases/09-worker-runtime-and-worker-contract.md)
8. [09A Phase 9A - Agent Broker and Personal Assistant](./phases/09a-agent-broker-and-personal-assistant.md)
9. [10 Phase 10 - Observability, Security, and Operations](./phases/10-observability-security-operations.md)
10. [11 Marketplace Readiness](./11-marketplace-readiness.md)
11. [12 Junior Developer Task Checklist](./12-junior-developer-task-checklist.md)

## Feature plans

- [Real estate workspace](features/real-estate/README.md) proposes a daily workflow for agents, a prospect report, outreach controls and dashboards. Includes user stories and a sample document tool.

- [Marketing studio](features/marketing-studio.md) covers live drafting, campaign review, publication recovery, public offers and order attribution.

- [Creator Studio](features/creator-studio.md) describes the daily STEM show. The [workflow harness](../../tests/CSweet.CreatorWorkflow.Tests/README.md) exercises a tracked editorial review, Kai's storyboard, two vertical videos and separate manual publication checklists.

- [Focused plugin account setup](features/focused-plugin-setup.md) maps the generic native account renderer, declaration/authority boundary, adapter limits and synthetic acceptance coverage.

- [Project names and continuity](features/project-naming.md) - human rename controls, approved agent changes, stable execution and memory identity, audit history and current chat context.

- [Forecast-driven planning](features/forecast-driven-planning.md) - optional external date constraints, elapsed-history completion ranges, intake memory and manager-owned pause/escalation/relay.

- [Business deletion](features/business-deletion.md) - durable deletion intent, automatic
  completion after compute teardown, tile progress and failure recovery.

- [Compute page and Linux preparation](compute-page.md) - Linux-only compute types, owner instancing, preparation milestones, process-health evidence, retry isolation and completion collapse.

- [Chief hiring autonomy](features/chief-hiring-autonomy.md) - owner policy, conversational setup, approved-plan delegation, shared hire review, and marketplace attribution.

- [Chief of Staff quality improvement](features/chief-of-staff-quality-improvement.md) - phased implementation in progress: first correctness increment and verification evidence, then durable focus, complete leadership coverage, follow-through, efficiency, and selective refactoring.

- [Project approval review](features/project-approval-review.md) - human-readable project proposals, inline Communications approval tools, exact decision binding and history.

- [Memory implementation plan](memory/README.md) starts with the [baseline runner](memory/harness.md) and [challenge catalogue](memory/challenges.md). Follow the [phases](memory/phases.md) and [agent rollout](memory/rollout.md) for delivery and recovery.
- [Memory System Implementation](./features/memory-system-implementation.md) retains the 21 work packages, dependencies, status and acceptance evidence. Use the phased plan above for the proposed delivery sequence.
- [Employee Memory workspace](./features/employee-memory-workspace.md) - embedded Learning Journal, browsing and graph views, preserved review/privacy/recovery tools, and bounded activity aggregation.
- [Agent memory hardening](./features/agent-memory-hardening.md) - historical assessment and implementation evidence. Superseded as the active backlog by **Memory System Implementation**; older checkpoints and handoff instructions may describe behavior or versions since changed.
- [Uniform provider responses](./features/provider-response-compatibility.md) - shared
  agent response contract, bounded formatting recovery, streaming fallback and diagnostics.
- [Agent upgrades and configuration readiness](./features/agent-upgrade-configuration.md) -
  provider-independent package upgrades, retained settings, and local readiness checks.
- [Producer ↔ Creative Director handoff stall](./producer-director-handoff-stall.md) - incident diagnosis, recovery behavior and the next-step/escalation convention for waiting agents. Current remaining acceptance is tracked in Memory System Implementation.
- [October 13 Breakout startup stall](./breakout-startup-stall-2026-10-13.md) - fresh-install Office image mismatch, OnDemand retry churn, V1/V2 staffing mismatch, misleading recovery alerts, and next-run acceptance gates.
- [October 16 Pulse Break planning stall](./pulse-break-planning-stall-2026-10-16.md) - incomplete planning responses, durable planning pages, verified retry reporting, bounded escalation and local recovery.
- [October 17 planning output recovery](./planning-output-recovery-2026-10-17.md) - 128,000-character responses/checkpoints, paginated outlines and coverage, accurate technical classification, manager-to-CEO escalation and existing-report correction.
- [October 17 saved-outline handoff recovery](./planning-digest-handoff-recovery-2026-10-17.md) - exact digest compatibility, terminal retry suppression, valid informational reports and reuse of the completed outline.
- [October 19 QwenGames planning stall](./planning-stall-overview-2026-10-19.md) - oversized coverage output, task-budget mismatch, persistent Overview issue cards and proposed resumable planner hardening.
- [October 17 workspace sync schema recovery](./workspace-sync-schema-recovery-2026-10-17.md) - SDK/gateway request compatibility for source download, checkpoint upload and resource recovery after sprint activation.
- [October 17 developer validation recovery](./developer-validation-recovery-2026-10-17.md) - quoted validation commands, real assertion exit codes, bounded completion correction and paired developer releases.
- [October 27 developer gateway recovery](./developer-gateway-checkpoint-recovery-2026-10-27.md) - small-ticket command batches, BOM-free file tools, bounded gateway recovery, paired releases and retained-checkpoint ticket recovery.
- [Prism Break Sprint 2 readiness](./prism-break-sprint2-readiness-2026-10-27.md) - #54 was never dispatched; truthful decision-gated readiness, durable recovery and unchanged-wake suppression.
- [Declared verification and QA compute waits](./declared-verification-and-qa-compute-waits.md) - one per-ticket browser-evidence declaration for engineer, reviewer and QA; QA waits instead of failing when browser compute is not prepared.
- [Delivery plan configuration rejections](./delivery-plan-configuration-rejections.md) - why a planned sprint waited forever on a rejected plan name, and how rejections are reported and escalated now.
- [Blocked tickets and retry](./blocked-ticket-retry.md) - where blocked sprint cards go, and how moving them back to Ready or pressing Retry restarts them.
- [Manager project health](./features/producer-project-health.md) - stall detection, bounded diagnostics,
  durable incidents, management escalation and rollout.
- [Adrian CI timeout](./adrian-ci-timeout-2026-10-16.md) - retained evidence, bounded command cleanup,
  runtime fencing, checkpoint recovery and informational CEO escalation.
- [Adrian heartbeat interruption](./adrian-heartbeat-interruption-2026-10-21.md) - shared Office
  connection failure, contained renewal conflicts, workload-preserving reconnects and fresh runtime recovery.
- [Prism Break runtime build interruption](./prism-break-runtime-build-2026-10-16.md) -
  VGAEBFF008A8-33 evidence, guest reproduction and the retained workflow improvement register.

Cross-cutting features are documented as a phased series in their own folder:

- [Work efficiency and business benchmarks](./features/work-efficiency-and-benchmarks.md) -
  inference accounting, historical work rollups, isolated business trials, and quality evidence.
- [Business Affairs](./features/business-affairs.md) - company records, EIN and filing preparation,
  restricted originals, calendar reminders and private assistance on each page.
- [Native Communications Hub](./native-communications-hub.md) - the authoritative in-app
  workspace for human and agent conversations, durable agent turns, unread state, realtime
  updates, and optional external-provider mirrors.
- [Plugin settings and bundles](./features/plugin-settings.md) - Installed, Find plugins, and Install tabs,
  non-agent discovery, reviewed repository installs, and verified prebuilt `.cspb` uploads.
- [GitHub Agent Import](./features/github-agent-import/README.md) - import public GitHub-hosted
  agent packages by URL, review the root manifest, approve bounded grants, and run community
  agents inside broker-governed sandboxes.
- [Agent Runtime Manager](./features/agent-runtime-manager/README.md) - run always-on and
  scheduled ephemeral agents, manage global container limits, build imported .NET agents, and
  spin containers up/down around broker-reported completion.
- [Office assisted installation](./features/office-assisted-installation.md) -
  provide a guided signed-package installation and one-use local enrollment handoff for **This
  machine**, while retaining portable instructions for **Another machine**.
- [Automatic Office updates](./features/office-automatic-updates.md) - focused dialog, verified preparation, confirmed job teardown, automatic reconnection/resume, and durable recovery.
- [Game production reliability](./features/game-production-reliability/README.md) - add
  deterministic game-production evaluations, criterion coverage, persistent review remediation,
  generated effective assignment contracts, curated playbooks, and safe proactive programs.
- [Producer vision-to-delivery review](./features/producer-vision-to-delivery-review.md) -
  observed Breakout FX Demo failures, disconnected kickoff and planning paths, and the required
  project/team setup, technical planning, and multi-sprint acceptance scenarios.
- [Collaborative documents](./features/collaborative-documents.md) - keep document creation,
  revisions, access, review, chat links, and agent capabilities on one canonical artifact model.
- [Work item comments](./features/work-item-comments.md) - make ticket discussion author-scoped,
  editable, and retractable on both team boards and personal boards.
- [Universal work management](./features/work-management/README.md) - canonical work items,
  board directory, sprints, personal boards, orchestration, and the symbol-first code map.
- [Orchestration and work management refactoring plan](./features/work-management/orchestration-refactoring-plan.md)
  proposes how to track the original request through verified delivery, recover existing work
  and qualify workflow changes before release.
- [Outcome-driven orchestration](./features/work-management/orchestration-extensibility-plan.md)
  maps the original ten recommendations to seven phases of remaining P9 work. The
  [Agent Test Harness plan](./features/work-management/orchestration-extensibility-tests.md)
  defines cross-domain controls, live trials and the evidence required to advance each phase.
- [Hiring suggestion lifecycle](./features/hiring-suggestion-lifecycle.md) - one actionable hiring
  suggestion per conversation, with created/completed/cancelled/superseded states, withdraw cascade,
  and owner-directed replacement semantics.
- [Employee audit timeline](./features/employee-audit-timeline.md) - employee-scoped replay of the shared audit ledger, full diagnostic evidence, permissions, and historical coverage.
- [Current Activity](./features/current-activity.md) - Overview work and executor rows, task-scoped reasoning/action feeds, permissions, and realtime recovery.
- [Chat turn diagnostics](./chat-turn-diagnostics.md) - use the persisted error code, turn trace,
  agent work-item error, and console locations to diagnose a failed Communications answer.

- [Repository directory](./features/repository-directory.md) - repository activity, project associations, C-Sweet access semantics, and click-only access popovers.
- [GitHub connection wizard](./features/github-connection-wizard.md) - compact platform setup, automatic callback completion, business repository selection, and optional creation setup.
- [GenAI media test bench](./features/genai-media-test-bench.md) - operator test runs against configured image/video operations (ComfyUI first), request preview, inline results, and worker/adapter fixes so provider failures are legible. Proposal; not implemented.
- [Generative Artist agent](./features/generative-artist-agent.md) - generic AI image/video artist, the `artist` role family (`game-artist` folds into it, SDK 5.53.0), provenance disclosure, platform media gaps and release sequence.

## Recommended implementation order

Do not start by building the marketplace or a complex autonomous company brain. Build in this order:

1. Solution structure and local dev orchestration.
2. Docker containerization and one-command self-hosted startup.
3. Database and first-run configuration state.
4. LLM provider profiles and connection tests.
5. First-run setup wizard.
6. Minimal Microsoft Agent Framework adapter.
7. Core organization, role, task, run, artifact, and approval entities.
8. Business onboarding.
9. One useful agent workflow: generate a 30-day operating plan.
10. Worker runtime and worker contract.
11. Brokered Personal Assistant agent vertical slice.
12. Observability, security, and deployment hardening.
13. Marketplace integration points.

## Core architectural assumptions

- C-Sweet is self-hostable first.
- Docker Compose is the default distribution path for people who want to run the platform without installing the .NET SDK.
- Aspire AppHost is still used for the developer inner loop.
- The default first provider is LM Studio running on the host machine, with Docker guidance for `host.docker.internal`.
- Provider configuration must be flexible enough to support local and hosted OpenAI-compatible endpoints, Azure OpenAI, OpenAI, Ollama, Anthropic, Microsoft Foundry, and later custom providers.
- Enterprise-ready .NET libraries are preferred over custom infrastructure.
- Microsoft.Extensions.AI should be used as the normal LLM abstraction layer.
- Microsoft Agent Framework should be used where agent behavior, multi-agent workflows, tool use, human-in-the-loop, or workflow orchestration adds value.
- Normal deterministic code should still handle CRUD, validation, security, persistence, billing, and state transitions.

## Reference docs

- [Windows local reset and disk reclamation](local-reset.md) — preview and reset default
  local runtime services, Hyper-V storage, generated builds and optional user/database data.

Use these official references when implementing:

- Microsoft Agent Framework overview: https://learn.microsoft.com/en-us/agent-framework/overview/
- Microsoft Agent Framework workflows: https://learn.microsoft.com/en-us/agent-framework/workflows/
- Microsoft Agent Framework human-in-the-loop workflows: https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop
- Microsoft.Extensions.AI: https://learn.microsoft.com/en-us/dotnet/ai/microsoft-extensions-ai
- Microsoft.Extensions.AI chat quickstart: https://learn.microsoft.com/en-us/dotnet/ai/quickstarts/build-chat-app
- .NET Aspire overview: https://learn.microsoft.com/en-ca/dotnet/aspire/get-started/aspire-overview
- .NET Aspire AppHost: https://learn.microsoft.com/en-us/dotnet/aspire/fundamentals/app-host-overview
- ASP.NET Core Blazor Hybrid: https://learn.microsoft.com/en-us/aspnet/core/blazor/hybrid/
- Build a .NET MAUI Blazor Hybrid app: https://learn.microsoft.com/en-us/aspnet/core/blazor/hybrid/tutorials/maui
- Razor class libraries for shared Blazor components: https://learn.microsoft.com/en-us/aspnet/core/blazor/components/class-libraries
- EF Core overview: https://learn.microsoft.com/en-us/ef/core/
- EF Core DbContext configuration: https://learn.microsoft.com/en-us/ef/core/dbcontext-configuration/
- EF Core migrations: https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying
- .NET Docker containerization: https://learn.microsoft.com/en-us/dotnet/core/docker/build-container
- Docker Compose overview: https://docs.docker.com/compose/
- LM Studio OpenAI compatibility: https://lmstudio.ai/docs/developer/openai-compat
- LM Studio local server: https://lmstudio.ai/docs/developer/core/server
- LM Studio chat completions: https://lmstudio.ai/docs/developer/openai-compat/chat-completions
- LM Studio embeddings: https://lmstudio.ai/docs/developer/openai-compat/embeddings
- LM Studio tool use: https://lmstudio.ai/docs/developer/openai-compat/tools

## Definition of done for the full first vertical slice

The first full vertical slice is complete when:

- `docker compose up -d` starts the platform from a clean checkout.
- A fresh database starts with `IsFirstRunComplete = false`.
- The UI redirects to `/setup` until setup is complete.
- The user can configure LM Studio using `http://host.docker.internal:1234/v1` from Docker or `http://localhost:1234/v1` from direct local development.
- The system can list or accept a model ID.
- The system can run a chat completion test.
- The system can store provider capability results.
- The user can create the first admin account or local owner profile.
- The user can create the first business.
- The system creates default executive roles and an initial strategic objective.
- The user can run “Generate 30-day operating plan.”
- A task run is persisted with logs and status changes.
- An artifact is created and shown in the UI.
- The user can approve or reject the artifact.
- Errors are visible in logs and task run history.

- [Project-required development](features/project-required-development.md) — SDK prerequisite policy, human setup, durable intake, Chief handoff, repository binding and rollout.
- [Project compute scope](features/project-compute-scope.md) — shared host preparation, existing project testing permissions, durable wakes and generated workspace cleanup.

- [Runtime public internet and dependency setup](features/runtime-public-internet.md) — reviewed execution permission, common Office egress, certified development guests and rollout gates.

- [Coding workload resources and recovery](coding-workload-resources.md) — resource policy, checkpointed VM replacement, guest memory evidence and rollout acceptance.

- [Video game portfolio leadership](features/video-game-director.md) — Director/Creative Director/Producer ownership, pitch approvals, shared teams and CEO reporting.

[Account import diagnostics](plugin-account-import-diagnostics.md) explains resume acknowledgments, worker attempts, safe failure metadata and upstream visibility limits.
