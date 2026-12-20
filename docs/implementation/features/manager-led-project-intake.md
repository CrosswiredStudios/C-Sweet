# Add Project

Design proposal · Companion to [Business setup](existing-work-intake.md)

Overview and Projects each have one **Add Project** button. Both open the same
wizard for the selected company. Business age and legal status have no bearing
on how the project starts. An established company can start a new project and a
newly created company can bring in years of work.

## What the owner sees

### 1. How would you like to start?

| Choice | Supporting copy |
| --- | --- |
| **Start a new project** | I have an idea or goal. Help me turn it into a plan. |
| **Bring in existing work** | I’ve already started. Help me bring my work together and pick up where I left off. |

Show the business name so the owner can catch a wrong selection. No file picker,
integration list or interview on this screen. Back preserves the draft. If an
owner later mentions work they forgot about, the manager can bring it in without
restarting setup.

### 2. Tell us a little about the project

Collect just enough information to recommend the right project manager. Both
paths use a short description in the owner's own words. Suggest a working title
from the description and let the owner change it. A name can wait.

| Starting point | First prompt | Optional follow-up |
| --- | --- | --- |
| New | What would you like to create or accomplish? | What would a good first result look like? |
| Existing | What are you already working on? | What would you like help with next? |

**Find a project manager** continues to the same decision on either path.
Reuse any owner-approved context already provided. Keep uploads, account
connections, repository choices, team setup and technical configuration out of
this step. Save the request as a draft in Projects so the owner can leave.

### 3. Choose a project manager

Every project needs a dedicated manager agent before import, organization or
project work begins. Show one recommendation with a short reason tied to the
owner’s goal, what the manager will receive and any costs or setup requirements.

**Recommend a specialist whenever one fits.** Consider both available employees
and candidates the owner can hire. Match the work the owner wants done using
the manager’s declared capabilities. For example, an author who wants to build
a writing app may need a software manager. When candidates fit equally well,
prefer the available employee.

**Offer a general-purpose Project Manager** for any project. This manager can
lead the interview, organize existing work, build a plan and identify where
specialist help would be useful. Recommend them when no eligible specialist
fits or the goal is still open. The owner can get started without figuring out
which discipline the project belongs to.

| Available options | Recommendation | Other choice |
| --- | --- | --- |
| A suitable specialist is available on staff | Assign the specialist | Choose another eligible manager |
| A suitable specialist is available to hire and a generalist is available on staff | Review the specialist hire | Assign the generalist without a new hire |
| No suitable specialist is available | Assign an available generalist or review a generalist hire | Save for later |

The owner confirms who leads the project. Keep the alternative visible when
the recommendation involves a hire.

- **Assign an available manager.** Show qualified, active agents at this company
  with no other current project assignment or pending reservation. Check again
  when the owner confirms.
- **Hire a project manager.** Show qualified candidates for the work described.
  Use the existing hire review and approval process. Never assume approval.

There is no skip, self-assignment shortcut or mandatory Chief of Staff interview.
**Save for later** preserves a draft without creating an unmanaged project. If
the match is unavailable, authorization is missing or setup fails, retain all
answers and explain the next useful action. Reuse a completed hire on retry.
A candidate appearing in an example does not imply a catalog listing.

### 4. The manager takes over

After assignment, open the manager’s project conversation automatically. Their
first message should demonstrate what they already know. Ask one useful question
at a time. A user should never have to restate the intake or find the right
employee in Communications.

For new work, the manager develops a brief, proposes the smallest useful outcome
and organizes a starting plan. For existing work, the manager discovers the
sources, asks for the minimum access, performs supported imports, identifies
duplicates, organizes materials, records progress and proposes what comes next.
Let the owner authorize a specific source inline. If a provider requires a
manual step, explain where to go, what to select and how to return. Keep making
progress with what is available if they defer access.

Separate a manager assignment from permission to read private files, change
originals, publish, deploy, spend or hire a team. Show what came in, what was
left untouched, what still needs input and an editable first plan. Preserve
existing [project approvals](project-approval-review.md). Pausing after a hire
returns to that manager in the same conversation.

## User stories for design review

### A new idea at Muse Games

The owner selects **Start a new project** and writes “I want to make a cozy
game about a bakery run by forest animals.” A general-purpose Project Manager
is available at Muse Games. A Video Game Producer is available to hire.

> **Recommended · Video Game Producer**
>
> A producer can help you turn the bakery idea into a playable scene and
> plan your first playtest.
>
> **Review hire** · **Assign my available Project Manager**

The owner chooses the producer and approves the hire.

> **Manager** · I’ve got the bakery idea. What’s the one thing you’d like
> players to enjoy doing most?

The owner says “Getting to know the regulars.” The manager proposes a short
playtest centered on one customer visit. The owner reviews the plan before
production. No repository or production team was needed to start.

### An author with an edited novel

The owner selects **Bring in existing work** and writes “My novel is edited.
I want to find a literary agent.” With no publishing specialist available,
C-Sweet recommends the company’s unassigned general-purpose Project Manager.
The owner assigns them.

> **Manager** · Your edits are done. Are you looking for help with the pitch,
> finding agents, or something else?

The owner needs a pitch. The manager asks for a synopsis or a one-sentence
premise, explains why that is enough and offers to organize the approved
material in Documents. The brief records the completed manuscript and the
first deliverable, a pitch draft. The manuscript stays private unless shared.
No query is sent.

### An active codebase

The owner writes “We have a live checkout app. Payments are slow and we
release on Thursdays.” After assignment the manager asks where the delay
appears, then offers the authorized repository picker or a redacted trace.
The owner chooses a repository. The manager checks for an existing association
before importing, organizes a read-only inventory and surfaces release constraints.
If already linked, offer to resume the existing project. Resolve any manager
conflict explicitly. No duplicate project, code execution or deployment.

### An established shop

The owner writes “I need my Etsy and Square listings to match by Friday.” The
manager asks which listings should stay exclusive. If a connector is unavailable,
the manager walks the owner through providing a catalog export, then groups
the approved listings by product and flags differences for review.

> **Manager** · I matched 32 products and found 4 price differences. I kept
> your 3 Etsy exclusives separate. Would you like to review the prices together?

The owner can see which products matched and why. Customer details, banking and
changes to live listings stay out of scope.

## Implementation path

| Current behavior | Proposed work |
| --- | --- |
| `CommandCenter.razor` links to import. `Projects.razor` offers separate import and create actions. | Show one **Add Project** action on each page. Both open `/organizations/{id}/projects/new` with the same starting choices. Preserve callbacks and resume links for existing imports. |
| `ProjectSetup.razor` also edits members and handles developer `?intake=` links. `ProjectSetupService` creates an active software prototype. | Keep member editing separate. Reuse authorized intake context for new requests. Require a manager on both paths and keep incomplete requests as drafts. |
| `ProjectSetupService.OptionsAsync` and `ValidatePeopleAsync` allow people or software product managers. `ReserveManagerAsync` covers selected roles. | For this wizard, offer only qualified active manager agents in the company. Check current project assignments and reservations again when confirming. Reserve the manager atomically so two drafts cannot claim the same employee. Release the reservation on cancellation or project completion. |
| `ProjectIntakeService.RetainAsync` requires a developer installation, message and turn. | Save the owner request before hiring. Bind the starting choice, description, desired outcome, initiating human, organization, revision, manager selection, conversation and eventual project ID. No fake developer, repository or ticket. |
| `HiringService` restricts `AssignAsProjectManager` to the current Chief, an unassigned imported project, repository association and accepted supported profile. | Add a separately authorized manager assignment for an owner request. Reuse [hiring review and recovery](hiring-suggestion-lifecycle.md). Match declared capabilities, availability and authority. Preserve the existing import checks. Keep interview judgment in manager profiles. |
| [Communications](../native-communications-hub.md) owns private direct messages and durable turns. | Reuse `ContextualAgentChat` and the manager’s direct conversation. Link a project-specific interview to the request and its turns. Use an authorized assignment event to start the manager’s first question once. Do not fabricate a human message. |
| [Repository import](personal-assistant-repository-onboarding.md) can already create or reuse a proposed project per repository. `ImportedProjectAdoption` requires that association. | Let the manager request a scoped source through a public capability. Resolve existing projects before attaching a repository. If it already belongs to another project, offer to resume that project and resolve any manager conflict explicitly. Never silently reassign it or create a duplicate. Keep documents in [Documents](collaborative-documents.md). |

Keep the owner request separate from active work until the destination is known.
When a governed plan is approved, adopt the matching proposed project or create
one project for the request. Carry the approved manager and brief forward. Protect
the current revision and revalidate assignment on every handoff. Existing domain
leadership, staffing, execution and approval requirements remain in force.

Save transitions and notification outbox records together. Events prompt an
authorized read. Reconcile independently completed hires against their receipts.
Use stable identities for the hire, assignment, opening question, source attachment
and plan. Recover after missed events with bounded discovery. Allow the owner to
resume a paused interview, retry a failed hire or choose a replacement. Explain
what remains if they cancel. Never silently fire an employee, rehire, expand grants
or send a previous private conversation to a replacement.

## Delivery and proof

1. Verify both pages open the same choices in the selected company. Take each path
   through the required manager step. Assign an available manager in one journey
   and approve a hire in the other. Verify that an assigned or reserved agent is
   excluded, including when another owner claims the same agent during selection.
   Test a specialist hire alongside an available generalist, an equally suitable
   specialist already on staff and a generalist with no specialist match. Verify
   the owner can choose the generalist without triggering a recommended hire.
   Saving a draft starts no work. Observe one first question with the right context.
   Pause, resume and approve a brief without uploading anything.
2. Add contextual source requests. Prove both restricted document selection and
   repository reuse, including declined access and a disconnected provider. Keep
   external writes off. Add providers only after verifying the actual handoff.
3. Use the [agent testing guide](../agent-testing-framework.md). Start deterministic
   `Category=AgentHarness` journeys at the public callback. Pass the actual recommendation
   to hiring and the approved request to the assigned manager. Restart with retained
   state and redeliver. Assert one accepted hire or assignment, one opening question,
   the same interview and one resulting project. Verify the worker lease if execution
   is authorized. Test changed ownership, stale answers, no matching manager, denial,
   an already assigned repository and a manager who goes offline.
4. Exercise the production prompt with live inference for a completed novel, active
   codebase, unknown project type and a goal that changes mid-interview. Evaluate the
   manager's next action, repetition, preservation of existing work and least access.
   A fixed list of domains, keyword routing or a scripted first reply cannot establish
   that the manager understood the owner.
