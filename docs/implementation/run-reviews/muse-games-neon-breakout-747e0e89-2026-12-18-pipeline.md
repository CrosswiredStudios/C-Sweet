# Neon Breakout ticket 10 and build setup

This follows the [Muse Games sprint review](muse-games-neon-breakout-747e0e89-2026-12-18.md).
It covers ticket `VGE70CE76A59-10` and the handoff to the first runnable site.

## Observed incident

The engineer published a standalone Node scenario verifier. Technical review
approved it with advisory findings. Its plan declared no browser verification.
A repository build still ran against the integrated commit `81ae6656a348…`.
The approved path `.csweet/pipeline.json` was absent. Recovery returned the
ticket to development before a QA attempt existed. The review discussion
writer had no verdict to publish. The author resubmitted the verifier without
establishing a runnable site.

## Engineering intervention

Headquarters separates standalone verification from packaged QA. It reconciles
obsolete queued reservations and publishes an automation comment for a retained
build return. The SDK, developer and QA workspace handling now preserve the
root pipeline declaration without exporting runtime receipts. Planning assigns
setup to the first runnable implementation and orders new consumers after it.
The [runtime guide](../agent-managed-builds/runtime.md#first-runnable-task-and-recovery)
describes authorization, recovery and rollout.

The changes were tested and packaged locally. No live ticket, comment, branch,
installation, approval or project data was changed as part of this intervention.

## Isolated verification

| Regression | Cases | Observed result |
|---|---:|---|
| `FailedCandidateReachesAssignedResponderOnce` | 6 | The builder and Producer callbacks coordinated a bounded retry or repair. Standalone and historical cases reached the assigned QA lease. Replays kept one explanation and one assignment. |
| `FailedBuildRequiresBothCurrentAssignments` | 18 | A current authorized assignment reached the intended worker. Revocation, paused sprints, expired authority and conflicting recommendations prevented automatic repair. |
| `RepositoryRepairRequiresEvidenceOfARepositoryProblem` | 6 | Declaration, command and output failures were distinguished from transfer failures and misleading diagnostic text. |
| `Adaptive_roadmap_and_selected_story_replay_without_model_generation` | 3 | Scripted planning kept the custom declaration path on the first runnable task and replayed the same proposal without more inference. |
| `First_site_owns_the_approved_binding_and_standalone_tools_stay_independent` and `Only_new_site_consumers_wait_for_the_first_runnable_build` | 2 | The verifier stayed independent. New site consumers gained one dependency. |
| `RecommendBoundedRecovery`, `DiagnoseAssignedBuild` and `CoordinateRepositoryRepairOnlyForCurrentDeclaration` | 15 | Both qualified builders classified failures. The Producer refused an obsolete declaration. |
| `Runnable_assignment_delivers_pipeline_in_the_verified_checkpoint` | 2 | Each developer's scripted public execution callback saved the declaration without private runtime files. |
| `Repository_setup_checks_the_site_and_only_fingerprints_the_declaration_in_runtime_state` | 2 | Both developers rejected missing and invalid static output and invalidated receipts after a declaration change. |
| `Retained_clone_and_archive_export_only_the_root_pipeline_declaration` | 1 | A retained clone, snapshot and pushed branch preserved only the permitted declaration from the runtime directory. |
| `VerificationDeliveryTests` | 3 | QA replayed one complete record and rejected mismatched content and an unsuccessful capture. |

The six agent suites passed 2,257 enabled cases before the two additional
developer validation cases. The SDK suite passed 1,050 cases. The focused
Headquarters suite passed 138 cases. Seven cross-agent cases passed, including
the six recovery paths above. Developer parity matched 94 files.
No live inference endpoint was configured for the opt-in tests.

## Autonomous recovery still to observe

After rollout, check the next active sprint reconciliation for a single build
service explanation on the original return. Verify that the current candidate
reaches independent QA on its integrated commit. A running review or a newer
accepted outcome must stay intact. Verify that the first runnable implementation
provides the approved declaration, produces a site on its own exact build and
reaches QA with the corresponding artifact. Record any real approval requests
or manual interventions separately. No live recovery or QA pass is claimed.
