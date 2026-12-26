# Agent-managed environments and build pipelines

Implementation plan · December 18, 2026 · [Current implementation, usage and rollout limits](runtime.md)

The sections below describe the target architecture. The new repository path is in
source. Existing installations and retained builds have not been migrated.

**Decision. Retire mandatory toolchain plugins completely.** A new company with zero
toolchain plugins installed must be able to choose a stack, develop, integrate, build,
test, preview and prepare a release. A new language, engine or package manager must
be usable on compatible compute without shipping a C-Sweet update. Agent teams own
their environments and pipelines. Headquarters enforces the limits of their authority
and records what actually ran.

**Approval default — Ask me.** Agents can research, choose and propose tools and
libraries. C-Sweet must surface every item without a current, matching approval to
the human owner before use, unless that owner explicitly delegates the decision
to an agent. C-Sweet validates every decision and enforces permission at use time.
See [tool and library approvals](approvals.md) for scope, review screens and enforcement.

Start with the [delivery sequence](implementation.md). Use the [verification and migration
matrix](verification.md) to review each change and decide when to remove the old path.

## Why change the boundary

In [Brickwave](../run-reviews/qwen-games-brickwave-83057197-2026-12-18.md), an owner
approved the packages, the offline restore passed, and the selected provider failed on
a missing lint command. The team repaired that command. The provider then failed on
the next missing command, smoke. The project already had its own checks. The local
Node TypeScript 1.3.0 changes separate fixture checks from project builds, but the
provider still chooses the restore method, build entry point and output layout.

Replacing Phaser with a universal build plugin would leave every project dependent
on installing, selecting and certifying a plugin. Use the existing compute service
directly. Office and Compute may still attest to a guest image, isolation and supported
infrastructure operations. No project needs a certified programming stack. Existing
plugins are a transition dependency for pinned work only. Optional tooling follows
the same approval policy as other software.

## Ownership

| Decision | Owner | Durable source |
|---|---|---|
| Technical choices, proposed tools and versions, setup, commands, tests and output layout | Qualified project agents | Repository history and reviewed project work |
| Permission to use each tool or library | Human owner by default, or their explicitly authorized agent within scope | C-Sweet item decision and current authority checks |
| Who may decide on the owner's behalf | Human owner only | Versioned, revocable tool and library delegation |
| Whether a deliverable needs a build, source inspection, a service or a device | Team applying the brief, project policy and accepted criteria | Delivery plan and work item verification declarations |
| Compute placement, image identity, quotas, grant checks, credentials, cancellation and teardown | Platform and trusted infrastructure | Grants, environment generations, signed dispatch and operation receipts |
| What may run automatically, for which repository, triggers, cost and access | Project authority within owner policy | Versioned pipeline binding and explicit decisions |
| What ran, which outputs were captured and which candidate QA received | Platform and trusted infrastructure | Candidate, run, attempt, output manifest and transfer receipt |
| Whether the product meets its obligations | Authorized reviewers and release decision makers | Independent findings, verdicts and release decisions |

A role name is never an execution requirement. A replacement agent with the right
assignment and current grants must be able to continue from repository and platform
state. Removing a framework rule must not erase an accepted test, human reservation
or contractual obligation. No language-specific branches in Headquarters.

## What a team does

1. Inspect the brief, repository, existing decisions, available templates, tools,
   resource ceilings, grants and costs. Pick a stack on merit. An absent compiler
   is a setup problem if the team can install it within its authority.
2. Submit the proposed inventory for review. Provision or resume an isolated
   development environment and use only approved tools and libraries inside it.
   Experiment, inspect logs, revise the approach and checkpoint work.
   A developer can keep a warm workspace within existing retention limits.
3. Commit the setup and build entry points with the code. Reuse existing project
   conventions. A thin declaration tells the platform which steps to invoke and
   which outputs to collect. A repository can use scripts, a build system, a
   container build where supported, or a checked-in static deliverable.
4. Run the candidate on clean compute. Inspect actual results. Revise the pipeline
   or work when needed. The agent can request additional authority only for a
   concrete shortfall that the current grants cannot cover.
5. Activate automation within delegated project authority. A managed integration
   records the exact input and schedules the build. The project can keep working
   while compute is busy. A successful eligible build can update development.
6. QA receives the exact candidate output, or a service provisioned from that
   output. Independent review, release and external publication keep their existing
   decision boundaries. Another agent can rebuild from scratch after the original
   machine is gone.

## Three kinds of compute

| Use | Lifetime | What survives |
|---|---|---|
| Development | Agent-managed, reusable within project and grant limits | Guest-local state while retained. Commit source, setup and checkpoints before replacement |
| Integration and release build | Fresh isolated environment per attempt, or a verified clean reset | Receipts, logs and immutable outputs. A warm read-only cache may accelerate a build |
| Review and preview | Isolated per reservation or controlled deployment generation | Candidate digest, artifact identity, reviewer evidence and last healthy deployment |

Development success is useful feedback. Only a platform-observed execution against
the selected candidate supplies build evidence. Never depend on a developer's
uncommitted files, a mutable guest ID, an agent staying online or a running shell.
A later optimization can snapshot an approved base plus setup, keyed by image,
platform, input and policy digests. The cold path remains testable.

## Proposed public model

Names in this section are proposals. Extend existing capability families where possible.
Keep a small versioned JSON contract for the first implementation. The team can select
its path, with `.csweet/pipeline.json` as a discovery convention. The normal repository
review process covers it. No special language-specific configuration, natural-language
command parsing or general-purpose workflow interpreter is needed.

```json
{
  "version": 1,
  "environment": {
    "os": "linux",
    "architecture": "x64",
    "resources": { "cpuCount": 2, "memoryMiB": 4096, "diskMiB": 12288 }
  },
  "steps": [
    { "id": "prepare", "argv": ["sh", "ci/prepare.sh"] },
    { "id": "package", "argv": ["sh", "ci/package.sh"] }
  ],
  "outputs": [
    { "id": "demo", "kind": "static-site", "path": "out/web" },
    { "id": "download", "kind": "file", "path": "out/game.zip" }
  ]
}
```

This example assumes an authorized Linux image with a shell. The scripts are ordinary
project files. They can use any available tool. The team may add, remove or combine
steps and choose its checks. A static project may declare an output and no commands.
A validation-only job can return evidence without producing a deployment. A missing
promised output fails that delivery. A step failure is reported accurately. No
`npm`, lockfile, Dockerfile, lint, test, smoke, browser, `dist` or fixed script names
are universal requirements.

The declaration describes requested work. The platform resolves an allowed template,
bounds resources and time, and supplies the immutable source. A binding separately
defines authorized repository, path, trigger refs, allowed event types, output uses,
automatic execution limits and revision. A change to ordinary code or scripts inside
those limits can flow through existing repository review. Every run still checks
the tools and libraries it uses. Merging a script cannot authorize a new dependency.
Increases in access, spend, trigger scope, secrets or external effects require
a separate decision.

### Managed npm site builds

`RepositoryPipelineReview.GuestsAsync` can offer `office-node-static-v1` to a
repository without a bound guest. Use it only when the root npm build script
produces `dist/index.html`. Copy the offered `environment` exactly, set
`managedBuild` to the offered value, leave `steps` and `software` empty, and
declare one `static-site` output at `dist`. Keep the root package manifest and
lockfile in source control. An empty list of guest tools grants no right to
specify arbitrary commands.

`OfficeComputePlacement.OffersNodeBuildAsync` reports a registered capability.
At dispatch, `ComputeSoftware.CheckAsync` verifies the live Office image and
software decisions, and `OfficeNodeBuild.PrepareAsync` checks restore support
and exact package pins. The project job uses the existing scoped restore,
then runs the build in the offline Node container. Each command still has
the 30-second Compute limit. Only regular files from the output directory
can enter the bounded site archive. A successful build still requires the
normal independent QA and release decisions.

### Discovery and planning

* Expose compatible base environments, observed tools and versions, supported job,
  artifact and service operations, available capacity, applicable limits and grant
  gaps. Distinguish temporary unavailability from a missing capability. Inventory
  is advisory and may be incomplete. Agents may probe their own guest.
* Preserve the useful idea behind `ToolchainRecipeDefinition.ProjectRequirements`.
  The new read returns scoped project obligations from the accepted brief, active
  delivery target, selected environment or explicit project decisions. Each
  carries an origin, revision, stable source identity and applicable scope.
  Keep runtime facts, optional suggestions and mandatory outcomes separate.
  A provider fixture, installed tool or arbitrary repository comment cannot create
  a business requirement.
* The planner compares these with existing implementation, evidence, open tasks and
  dependencies. It can satisfy a need in existing work, create a focused item,
  choose another compatible approach, or explain a genuine conflict. Code attaches
  the original source to the chosen work item. The model supplies judgment, never
  platform identity, permission, digest or dates. Retain the source through review,
  splits, reassignment and restart. Do not create one ticket per tool by default.
* Empty requirements create no work. A changed target triggers a scoped reassessment.
  Preserve completed work and historical evidence. Reopen only affected obligations
  through normal revision and review. Never wait for a pipeline to exist before
  assigning the work that creates it.

## Scope and sequencing

The first complete path is one repository on Linux x64 with arbitrary project commands,
approved dependency retrieval, downloadable files and web previews. Prove it with
a stack C-Sweet has no plugin for. Follow with service previews, multiple repository
inputs, other operating systems and specialized hardware before retiring any active
legacy path that needs them. Availability is reported by infrastructure. Unsupported
requirements remain visible and actionable.

No new plugin requirement, permanent dual pipeline system, global package approvals,
unrestricted host installation or automatic production publishing. New agent work
must use the generic path once enabled. Existing projects migrate explicitly without
replaying merges or discarding their history.
