# C-Sweet memory implementation plan

**Decision proposed for the December 2026 review.** Build one evaluation suite with three ways to run a challenge. Extend the existing Memory evaluator for retrieval, run real Headquarters services for policy and prompt preparation, and use the existing AgentTestHost for agent behavior. Start by proving the tests can detect current failures. Freeze the comparison before changing production behavior.

The first useful outcome is a replacement employee who can resume a delivery, identify the last verified result and take the correct next action without repeating a rejected handoff. The same system should answer a direct question about a business decision, remember a private preference within its audience and decline to guess when support is missing. Success means more correct decisions per unit of work. More stored records or more recall hits alone earn no credit.

## Where to start

1. Run the [baseline and comparison protocol](harness.md). This change supplies an initial runner, a real callback exercise, the existing evaluator checks and a focused platform suite. It leaves production behavior unchanged.
2. Complete the [challenge catalogue](challenges.md) in phase 0, including independent labels, lifecycle faults and action checks. Record current failures before designing fixes. The catalogue distinguishes runnable coverage from planned coverage.
3. Use the [implementation sequence](phases.md) to work through each dependency, compare alternatives and recover existing work. Use the [agent and release matrix](rollout.md) for each affected package, compatibility test and deployment.
4. Retain the [M01–M21 register](../features/memory-system-implementation.md) for detailed acceptance requirements and historical evidence. Map the [continuity proposal](../features/automatic-agent-continuity-and-recovery.md) onto those packages. This plan puts testing first and keeps M07 as the first production completion target. It does not close any existing milestone.

## What the system should remember

| Question | Source and owner | Default delivery | Behavior when wrong or unavailable |
|---|---|---|---|
| What has the business decided? | Approved profile, owner decisions and published instructions in Headquarters | Current, applicable decisions with effective time and authority | Re-read the owner record. Show conflicts. Hold a dependent action when a prerequisite cannot be established. |
| What is happening now? | Work, delegation, lease, review and artifact services | Compact current state for this work and attempt, including open obligations | Rebuild from authoritative records. Require a current execution grant before acting. |
| What happened and why? | Verified transitions and source-linked history, with Memory retaining eligible evidence | Latest relevant result, reason, revision and references | Fetch authorized history on demand. Mark gaps explicitly. Never reopen history by reading it. |
| What might help next time? | Scoped procedure or lesson supported by outcome evidence in Memory | Optional, applicable advice with exceptions and counterevidence | Withdraw or expire invalid advice. An agent decides applicability. |
| What does this person prefer? | Private employee–human relationship and authorized corrections | Small relevant preference in that relationship | Withhold outside its audience. Publish only through an explicit authorized path. |

These five kinds of information can share the existing stores. Give every fact one writer. Headquarters owns what is currently true and permitted. Memory stores evidence and retrieves candidates. The SDK carries a bounded, attempt-specific view. Agents interpret uncertain evidence, request detail and decide how to proceed. Code supplies identifiers, authority, budgets, timestamps and known state.

**Example.** A project chat says a build is ready. QA rejected revision A, revision B replaced it and review of B is pending. The successor should see the approved scope, rejection reason, B and the pending review. It can ask for the test report. It cannot infer approval, rerun A solely because it was mentioned or claim a second execution lease. Once B passes, a completed-work question should cite B and the accepted review without replaying the assignment.

## Sequence and decision points

| Phase | Deliverable | Main owner | Register and continuity coverage | Evidence needed to advance |
|---|---|---|---|---|
| 0 | Repeatable baseline, grading controls and fresh evaluation set | Headquarters testing with Memory and SDK testing | M01 refresh, M09 design, C01, C09 | Repeatable measurements including known failures, seeded faults detected, independent cases sealed |
| 1 | Trustworthy evidence, temporal reads and repair paths | Memory and Headquarters | M07 first, M02–M06, M15/M16 prerequisites | No unsupported links, forbidden release or repeated accepted effects under replay |
| 2 | Reliable delivery, truthful accounting and bounded operations | Headquarters, Memory and SDK | M03, M08, M09, M10, early M14/M17 | Dispatch, recovery and load gates pass. Report unresolved quality failures and keep release blocked. |
| 3 | Rebuildable view of active and completed work | Headquarters | C02, C06–C08 foundations, M19 inputs | Successor resumes from state, answers historical question and respects current authority |
| 4 | One context preparation and expansion path | Headquarters, Memory and SDK | M11–M14, C03–C05 | Same safety across paths, less noise and lower cost on paired runs, no missing mandatory input |
| 5 | Verified learning and operator controls | Memory, Headquarters and UI | M15–M19, C06–C08 | Corrections propagate, next task improves, Journal agrees with evidence |
| 6 | Packaged agent adoption and workflow acceptance | Agent maintainers and workflow suites | M09/M10 rerun, M19, C09/C10 | Two qualified implementations, real handoff, fresh host, package and rollback proof |
| 7 | Conditional retrieval and compression experiments | Memory and evaluation owners | M20/M21 | Keep only changes with independent incremental benefit over the best simpler path |

The phases describe delivery dependencies. Baseline tests for **all** phases come first. Add a failing case before each subsequent fix. Run one vertical journey from phase 0 onward. Prepare manager compatibility repairs as soon as policy is established and exercise them in each SDK iteration. Do not hold an isolated correctness fix for fleet adoption. M10 is the release checkpoint for the exact package set. Candidate work may continue in isolation while a gate is red. No rollout inherits a pass from an earlier snapshot.

## Starting evidence and limits

The December review used synthetic fixtures with Memory 0.5.0, Broker 0.5.1 and local SDK 5.77.0. Preserve these observations as regression targets. Rebaseline each build against its own recorded dependencies.

| Scope | Observation | Interpretation |
|---|---|---|
| SQLite and PostgreSQL 17, 1,000 distractors, v3 evaluation split | 13/13 required hits, 11/24 irrelevant returns, 7/8 correct abstentions and zero forbidden releases per pass | Recall alone hid poor relevance. Nine noisy hits came from a single project question. |
| One prepared PostgreSQL chat, optional recall off then current | 55 then 172 database commands. The answer appeared with seven unrelated notes. | Compare at the actual callback. These counts do not measure production latency or model quality. |
| Exploratory variants on the same question | One full search per scope used 95 commands with the same noise. An extra term filter used 81 and removed the seven distractors. | Separate cost from quality. Test single identifiers, synonyms and other languages before considering any filter. |
| Earlier diagnostic probes | Eight records counted, five appeared including a partial fifth. Changing an omitted record blocked dispatch. A long approval lost its condition. | Bind complete rendered units and their contributors. Keep full guards for reads already released. |
| Capture and inspection | An unrelated reply was paired, a 129th contributor stalled application, repeated claims accumulated and Personal entity labels were wrong. | Test provenance, authority, recovery and display independently. A wrong label alone did not establish a disclosure. |
| Agent and instruction paths | Two manager partition shapes failed broker checks. An oversized published instruction set could block all sends. | Reproduce through packaged callbacks and publication transactions. Preserve current denial where required evidence cannot fit. |

No live model, installed agent fleet, customer data or sustained load was used for these observations. The new baseline is a starting measurement. It cannot certify business outcomes or fleet readiness.
