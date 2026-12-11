# Handoff: Neon Breaker Sprint 2 fix (from the claude.ai session, 2026-12-09)

## Problem
Neon Breaker (Qwen 4 Studio) cannot start Sprint 2. Gabriel's (Producer) backlog-planning task
BE49BC01 "Reconcile scope, technical backlog and delivery staffing" is Blocked:
"Stopped after 12 automatic retries without success. Last failure: PlatformCapabilityException:
Invalid operating-state request: Operating-state payload must be an object within 128000 serialized characters."
His roadmap ownership review expands every cited evidence entry into each commitment and overflowed one
operating-state record. Marcus has a pending owner decision about it; leave it unanswered.
Separately, item #21 waits on project compute + npm registry access (owner approval) and gates Sprint 2.

## Branch `claude/neon-breaker-sprint2-handoff` in three repos (PRs open, not merged)
- C-Sweet PR #130: document size cap removed (create/revise/schemas/onboarding brief, migration
  20261209000100_UnboundDocumentContent -> text columns); doc types ending `.handoff.v{n}` are created
  ApprovalStatus.NotRequired (stay out of the Approvals queue); clearer refusal reasons in
  CoordinationDocumentSharing; harness changes; `.github/workflows/agent-harness.yml` (runs the harness
  against same-named sibling branches).
- Producer PR #21 (6.24.17): ownership review + obligation registry saved as content-addressed paged
  snapshots behind a pointer (PlanningReviewDocument.cs); Story revision guidance/corrections written once to a
  readable `video-game.story-review.handoff.v1` doc, pinned in payload field `storyReview` and appended to
  `documentReferences` (approved sources must stay listed); one-time release of the exact stopped task.
  Unit tests: 643 pass.
- Technical Director PR #21 (6.15.40): reads `storyReview` (not documentReferences), verifies revision,
  digest, board manager, Story and draft. Fixed a CS0136 compile error from the Codex draft. Unit tests: 288 pass.

## Harness status (GitHub run 48482409819): 69 passed, 10 failed
1. Prism_Breaker_first_epic (x3), Fresh_team_starts_Sprint_1 (x2), Indivisible_story: test expectations, not
   agent bugs. TechnicalPlanningRequests / message text no longer contain Gabriel's guidance (it is in the
   review doc; Victor's planning messages get "Producer guidance for the requested Story (advisory project data): ...").
   My added check `CountAsync(handoff docs) == model.RevisionRequests` is wrong: Gabriel attaches a review
   whenever guidance is non-empty, not only on revisions.
2. Breakout_setup_spike_and_provider_recipe: bare Assert.True failure, investigate.
3. Neon_Breaker_oversized_ownership_review (new): 90 inflated commitments make Victor's outline page invalid.
   Inflate the ownership review another way (e.g. long evidence text cited by every commitment) without
   changing Victor's outline.
4. Prism_Breaker_browser_floor_requires_a_source (x2): "Preflight accepted ... Sprint state: Active".
   Compare against main first; may be pre-existing.

## Update (Claude Code on the owner's PC, 2026-12-09 late)
- Harness fixed locally: 77 passed, 2 failed, 9 skipped (live). The 2 failures are
  Prism_Breaker_browser_floor (MissingSource, DependencyWithoutObservation); they fail identically on main before
  this branch, so they are pre-existing and out of scope. Neon oversized now inflates Gabriel's judgment (90 extra
  obligations citing all evidence) and expects 2 judgments (create, then confirm), as the normal journey does.
- main had received an earlier draft of this work directly ("updates" commits, never released; TD main did not
  compile). origin/main was merged into all three branches with the branch version winning on every shared file.
- After the merge: Producer 643/643, TD 288 passed (7 live skipped), document unit tests 464 passed with 1 failure
  (CompanyDashboardRenderingTests / BusinessFinanceWidget) in code identical to main, so also pre-existing.
- Branches pushed. Step 1 below is done.

## Remaining steps
1. ~~Fix the harness failures above; run Run-Harness.ps1.~~ Done.
2. Merge Technical Director, then Producer (agent-release workflow builds the CSAB), then C-Sweet.
3. Owner restarts C-Sweet from Visual Studio (applies the migration).
4. Update Victor then Gabriel in Installed Agents.
5. Verify live: BE49BC01 requeued once on the next periodic review, Victor gets one review, Sprint 2
   created and started, engineer claims the first ticket.
