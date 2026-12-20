# Tool and library approvals

[Architecture](README.md) · [Implementation sequence](implementation.md) · [Acceptance tests](verification.md)

**The team chooses what to propose. The owner decides by default. C-Sweet enforces
every use.** This is a proposed requirement for development, pipeline, QA and release
environments. It also applies to direct agent commands outside a pipeline.

## Decisions and delegation

Follow the [hiring autonomy](../features/chief-hiring-autonomy.md) pattern of
owner-confirmed policy, revisions, recorded decisions and rechecks. Keep software
approval independent of hiring, project management and compute permissions.

| Setting | Behavior |
|---|---|
| **Ask me** (default) | Every uncovered item goes to the human owner. Agents can recommend choices and compare alternatives. They cannot approve them. |
| **Let an agent decide** | The owner explicitly names the deciding agent and confirms scope. Each covered item still needs that agent's recorded decision. Everything outside the delegation goes to the owner. |

* Missing policy, incomplete setup, a new organization or an upgrade defaults to
  **Ask me**. No implicit delegation from staffing, title, trusted publisher, repository
  access, autonomous hiring, project activation, a budget or permission to reach a registry.
* In organization settings and project settings, show current mode, decision maker,
  affected projects, tool and library categories, permitted sources, limits, expiry
  and exceptions. The owner can delegate tools and libraries separately. A broader
  scope requires a deliberate choice. Preview exactly what the agent could decide
  before saving. No preselected opt-in. A chat preference can open this review.
  Only an authenticated owner action can create or widen a delegation.
* Bind delegation to organization, selected projects, specific installation and a
  policy revision. No onward delegation. An agent deciding its own requests requires
  explicit owner consent for that case. A replacement does not inherit the previous
  installation's authority. A disabled, unavailable or ineligible delegate, an
  expired policy, or an unresolved decision at the response deadline routes the
  same request to the owner. The owner can inspect or take over immediately.
* Explicit owner denials and reservations prevail. An agent may approve within
  bounds, decline with a reason, request a change or refer to the owner. A refusal
  is visible to the owner. It cannot be bypassed by a different agent or a retry.
  Platform restrictions and independent spend, license, network, credential and
  release approvals still apply.
* Changing delegation applies to future decisions. A pending human decision stays
  with the owner unless explicitly transferred. Revocation stops new delegated
  decisions immediately. Show affected existing grants and offer bulk revocation.
  Existing item approvals retain only the scope the owner previously authorized.
  Recheck the current policy and request revision when a response arrives.

## Future IT administrator

An owner acting as CEO should be able to hire an IT administrator, get advice
and decide later which decisions to delegate. Hiring alone grants no authority.
Keep four questions separate throughout setup, review and recovery.

| Question | Who controls it |
|---|---|
| What can the project actually run? | C-Sweet verifies the environment and enforces what is accessible. An agent cannot vouch for its own computer or waive a failed check. |
| How much risk is acceptable? | The owner sets the security policy. An agent may suggest a stricter or more permissive policy and explain the consequences. |
| Who can decide? | The owner chooses whether to keep decisions, receive recommendations or delegate specific decisions. Headquarters checks the saved limits on every action. |
| How should we explain it? | The agent can adjust explanations to the user's questions and stated preferences. Always offer the exact details. Technical fluency grants no permissions and cannot lower safeguards. |

For example, two owners can choose the same strict security policy. One might want
to review every new program. The other might delegate routine test tools and
reserve decisions about outside connections or spending. Ask the owner to
confirm any change to scope, autonomy or security settings in plain language.
An unanswered suggestion leaves existing settings intact. A CEO agent can
recommend a delegation under today's rules. Only the human owner can authorize it.

### Extension points

* Today, `SoftwareReviews.SetPolicyAsync` records a project-specific delegation.
  `SoftwareReviewAuthority` resolves the same assignment for Overview, agent reads
  and submitted decisions. Use the existing `ProjectPipelineCapabilities.Software`
  capability and `ProjectPipelineClient.SoftwareAsync` for any qualified reviewer.
  Keep roles, model prompts and user experience preferences out of authorization.
  A reviewer can refer the same request to the owner with a reason.
* A future hiring flow can offer delegation as a separate step. Show the named
  reviewer, projects, decision types, exceptions, expiry and self-review rules.
  Support advice without decision rights. A recommendation must leave the
  request pending. Enforce any new limits in Headquarters before offering them
  in the UI. The current tools category covers more than routine test tools.
  Never substitute that broad permission for a narrower choice.
* [Automatic Office verification](runtime.md#automatic-office-verification)
  checks the built-in computer and the tools for managed tests independently
  of who approves project software. A future IT reviewer can help resolve
  setup problems without receiving host administration rights. General-purpose
  environments still require an enforced inventory.
* `IndependentReviewerRespectsOwnerScopeAcrossRestart` exercises the current
  public callback with a project team member. Extend it for future profiles,
  owner overrides and policy changes. Identical authority must produce the
  same permitted actions regardless of explanation style or job title.

## What the user sees

Use one durable request across **Overview → Needs your approval**, **Project Delivery**
and **Compute**. Surface it during planning or setup as soon as the agent proposes
the items. A failed build or QA reservation is never a prerequisite. Notifications
are links to the request. Dismissing a card cannot approve or hide the outstanding
decision. Include a searchable history for human and delegated decisions.

For example, a single review card could look like this.

> **Brickwave wants to use 3 new items**
>
> Adrian needs a compiler and a test library to build and verify the game.
> The library brings in one more dependency. No added spend requested.
>
> **Review 3 items** · **Ask for alternatives**

The review lists every item, including indirect dependencies. Show the requesting
agent, project, intended use, dependent work, exact version, source, verified digest,
dependency path, changed permissions or install behavior, and known cost and license
information. Flag missing information. Explain what changed from the last approval.
Show existing approvals separately and identify who made them.

* Allow **Approve once**, **Approve these versions for this project**, **Decline**
  and **Request alternatives**. Show the lifetime and covered uses before confirmation.
  One-time approval covers the identified operation and its authorized recovery only.
  Project approval covers repeat use of those exact items within the approved scope.
* Support individual selection, partial decisions and an explicit batch confirmation
  over a frozen list. Include all pages in the count. Group a large dependency graph
  by parent and surface every item for inspection. Never silently include new items
  in a batch, preapprove upgrades or treat **Approve all** as delegation.
* Show **Let an agent decide** as a separate policy action. It opens the scope
  confirmation and does not itself approve the current request.
* Show authorized users pending decisions across projects. Keep owner action controls
  restricted to the appropriate owner. Delegated decisions appear in activity and
  history with the deciding agent, rationale and policy revision.

## What needs an item decision

Include compilers, runtimes, CLI tools, package managers, SDKs, engines, operating
system packages, plugins, extensions, installers, binary downloads, container images,
and direct and transitive libraries, including development and test dependencies.
A tool already present on a VM, in a cache, in a repository or in a prepared image
still needs coverage. A signed image or reachable registry alone grants no permission.

For a base environment, expose a versioned inventory of project-usable tools and
libraries. Let the owner explicitly approve the listed inventory as a batch. Keep
platform infrastructure used solely to boot, isolate and monitor the guest separate.
Changed image contents require a fresh comparison. A bundled tool exported to a
project must appear in the review even if the provider calls it a default.

Resolve identities using trusted metadata and immutable content references before
making software available to the guest. Show a proposed item with unresolved
details as pending. Request missing information or a different source. Never approve
unknown future dependencies, mutable tags or a version range as exact content.
A changed release, source, digest, purpose or wider scope requires a fresh decision
unless already covered by an exact grant. A user reviewing a library does not approve
its unseen dependencies.

## Enforcement and recovery

1. Introduce a shared Headquarters policy service and durable records for delegations,
   request revisions, item decisions, grants and operation receipts. Expose authorized
   request, list, detail, decide, revoke and policy reads. Only the human owner can
   write delegation policy. Code binds identities, scopes, hashes, versions, timestamps
   and request keys. An agent supplies its choice and reasoning.
2. Resolve the requested inventory and compare it with current grants. For each
   uncovered item, create or join one outstanding review in the same scope. Link all
   consumers without widening a one-use grant. Preserve the original action, owner
   and wait state with an atomic notification outbox. Only dependent work waits.
3. Resolve every item to a valid approval before admitting its use. Verify reviewer,
   delegation, current assignment, requested scope, policy revision and manifest
   digest at decision time. Reject a stale batch and show the delta. Repeated delivery
   returns the prior receipt. A late delegate response cannot override an owner action.
4. Enforce at environment preparation, artifact import, fetch, install, mount, job
   admission, direct commands, retained workspace resume and reuse of cached inputs.
   Share the decision service across `ComputeBroker.SubmitWorkloadAsync`,
   `ComputePackageProxy`, `PipelinePackageReview.ReviewAsync`, `BuildPackageRestore`
   and their replacements. Recheck at the trusted execution boundary. Never rely
   solely on an agent prompt, a package manifest or an install-command filter.
5. Expose only approved software to project jobs. Mediate external acquisition and
   inspect imported archives, images and vendored dependencies before exposure.
   Restrict direct outbound downloads and unreviewed mounts. Installer hooks and
   secondary downloads must satisfy the same policy. If a guest cannot enforce the
   approved inventory, withhold that execution path and surface the limitation.
   Arbitrary source can embed third-party code. Document detection limits and test
   the supported boundaries before promising coverage for a new execution mode.
6. A denial returns the reason to the team so it can propose alternatives. A revoked
   item blocks future use, invalidates affected cached environments and stops or
   isolates active use under the cancellation policy. Preserve historical receipts.
   New approvals wake the original work once. Re-read current state, verify all
   applicable grants and resume without consuming a repair attempt or duplicating
   an installation, charge or work item.

## Migration and rollout

Preserve existing [pinned package approvals](../features/work-management/compute-dependency-restore.md)
only for the exact source, bytes, project, purpose and lifetime they covered.
Do not reinterpret download permission as broader permission to execute software.
Preserve unanswered cards, explicit refusals and revocations. Do not create an
agent delegation from an old grant. Inventory retained instances and display
uncovered items before their next use. Show the owner a dry-run diff before cutover.

Ship the review queue and enforcement together before enabling agent-managed installs.
Start with **Ask me** end to end. Enable opt-in delegation only after the delegated
decision, revocation, restart and fallback tests pass. A missing policy service or
unverifiable receipt leaves the affected operation waiting with a visible reason.
