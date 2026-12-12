# Autonomous company runs

Use this guide when a company is responsible for delivering an owner's brief and Codex is
improving C-Sweet as the work proceeds. The company owns planning, staffing, execution, review
and delivery. Codex diagnoses failures, improves capabilities and independently verifies results.
These checks guide contributors. They impose no sequence of steps on the company.

## Start or resume a run

1. Find the business in the [run reviews](run-reviews/README.md). Match the organization ID,
   project ID when available, and original request. Names can recur. Preserve the owner's brief,
   constraints, exclusions and approved changes. Avoid resubmitting a request already in progress.
2. Read the latest observation and follow the [live run analysis playbook](live-run-analysis-playbook.md)
   to confirm current state and installed versions. If local Debug is needed, the user launches
   it from Visual Studio. Continue offline investigation and testing while it is unavailable.
3. Identify the last verified outcome, who owns the next action, what could wake them and what
   work can continue independently. Distinguish a legitimate wait for approval or external work
   from a missed continuation. Activity counts alone cannot establish progress or a stall.

## Investigate each incident

Trace the original request through the relevant agent inputs, judgments, commands, platform
responses and persisted effects. Identify the first point where available evidence and expected
behavior diverged. Separate observed facts from hypotheses. Include any human intervention
and why it was needed.

| Question | Evidence to look for |
|---|---|
| How did the failure arise? | What the agent could read, the action it chose, what the platform accepted and the state left behind. |
| What prevents recurrence? | A change at the source of the failure and a regression that exercises the original trigger. |
| How will existing work resume? | A wake or reconnect path, an authorized read of current facts and a safe next action on the original obligation. |
| Who else is affected? | Other callers, agents or workflows using the same capability, including a qualified replacement for the original agent. |

For example, if a manager answered but planning still waits, follow the decision revision
through delivery to the waiting task. An inbox acknowledgement proves receipt. Look for the
original task to resume and produce the next accepted result. Check that redelivery neither
reopens the decision nor creates a second task. A new company cannot demonstrate this recovery.

## Choose where the fix belongs

- **Agent or profile** — Give the agent the relevant facts and let it judge quality, revise
  a plan, break down a problem or consult a colleague. Preserve useful work between attempts.
  When evidence and outcome remain unchanged, reconsider the approach or surface a specific
  blocker to someone who can act. Respect the [model output and rejection rules](agent-model-output-contracts.md).
- **SDK or plugin** — Share reusable execution, recovery or tool capabilities where callers
  need the same behavior. Expose results through public contracts so another implementation
  can participate without knowing a peer's prompt or private state.
- **Headquarters** — Enforce authorization, identity, revisions, validation and durable effects.
  Support [event delivery and recovery](durable-events-and-recovery.md). Keep industry decisions
  in [domain extensions](domain-neutral-extensions.md) or agents.

Review whether the fix would still work with different wording, staffing and task ordering.
Keep legitimate approval boundaries intact. If safe recovery needs an owner decision, explain
the missing authority or information and verify how work continues after the decision.

## Prove prevention and recovery

1. Follow the [agent testing guide](agent-testing-framework.md). Start a deterministic
   `AgentTestHost` regression at the failing public callback. Cover both the original trigger
   and the state an older installation left behind. Assert the next accepted effect, its identity
   and count. For restart or redelivery, use a fresh host over retained state and replay the delivery.
2. Exercise judgment with live inference through the production prompt. Verify the action taken.
   Record scripted and live coverage separately, including unavailable checks and reasons.
3. Follow the [release and installation instructions](../../AGENTS.md). Verify the version
   actually installed in the affected company. Observe the original obligation through its next
   durable outcome without an operator retry, manual reassignment or direct state repair.
4. Record assisted outcomes honestly. If someone had to nudge the run, capture what was missing
   and test unaided recovery separately. Keep unobserved live recovery open. A fresh comparison
   run can assess generality when practical and authorized.

## Keep the next session informed

Append a dated checkpoint to the existing business report at meaningful changes and before
handoff. Use the [run review conventions](run-reviews/README.md) for the event ledger and index.
Link to detailed investigations and evidence. Keep secrets and unrelated company data out of the record.

- **Run** — Organization, project, original brief reference, capture time and last verified result.
- **Incident** — Evidence, cause, affected workflows, preventive change, recovery path and interventions.
- **Verification** — Test names, case counts, outcomes, live judgments, source and release versions,
  installed versions and observed effects on retained work.
- **Next session** — Open acceptance criteria, blockers, responsible party, expected wake or action
  and the first observation that would confirm or disprove progress.

## Verify delivery against the brief

Check the actual delivered revision and the company's own review evidence. Confirm the completion
decision and reconcile open obligations. Report what was inspected, what changed after feedback
and what remains unverified. A green build or closed board alone cannot establish product quality.

For a desktop web game with code-generated graphics and sound, open the delivered preview, play
through representative gameplay and listen to the result. Check responsiveness, visual feedback,
effects, musical variation and sound cues against the brief. Inspect the delivered source for how
assets are generated. Tie findings and retests to specific revisions. Respect scope exclusions
such as profiling and stress testing. Keep these checks specific to that brief.
