# Model output contracts for agents

Rules for any agent step that asks a model for structured output and then submits it to the
platform. They exist so that small local models succeed, not only strong hosted ones.

## Why

Qwen Games, 2026-11-09, Producer 6.4.1 on `qwen3.8-flash-next`. The Director's project template
listed `game-producer` among the authorized staffing roles. The Producer prompt told the model to
"narrow it to roles justified by the approved scope". The model removed `game-producer`, reasoning
that the delivery lead was already hired. The platform requires every active profile staffing role
in the envelope and rejected the proposal. The Producer's local validator only checked that the
list was a subset of the template, so the draft passed, was cached as accepted, and every retry
replayed it. The call used 10,410 output tokens and 53 seconds.

The model did what it was told. The contract was wrong.

## Rules

`PlatformLlmCapabilityHandler` includes an agent-supplied response schema in the model instructions. It sends a normal text-generation request across providers. Agent code parses and validates the JSON before accepting or submitting it. Tool parameter schemas still describe tool calls.

1. **Code computes what code can compute.** If a field is fixed by a template, a profile, a
   policy or arithmetic, the model does not return it. Authority, identity, keys, dates, budgets
   and role lists are never model output.
2. **Ask for changes, not copies.** Do not ask the model to return a structure "exactly as given".
   Ask for the few values it should author and merge them into the template in code.
3. **Tell the model only rules it must apply.** If the model does not need a rule because code
   enforces it, leave it out of the prompt. Never give an instruction that conflicts with a
   platform rule.
4. **Validate with the platform's rules before caching.** The local validator must reject
   everything the platform rejects for that request, using shared code where it exists.
5. **Cache a command as accepted only after the platform accepts it.** A draft that passed local
   validation is not accepted.
6. **Return the platform's exact rejection to the model once.** One corrective generation, under
   its own cache key, then a terminal blocker that quotes the rejection.
7. **Heal on read.** When a release changes what code owns, apply that ownership to drafts and
   commands cached by earlier releases before dispatch.
8. **Give every terminal failure an owner who can act.** A message asking another agent to "check
   the validation error" is not ownership. State who retries and what must change first.
9. **Design recovery around what changed.** After a fix ships, the blocked step must be re-run by
   something. Prefer "the participating package version, schema digest or template digest changed
   since the blocked turn" over a rule that matches one error message.
10. **Record the failing reply as a test.** Each incident adds the model's actual output as a
    fixture, run through the same validation the platform applies.
11. **Select roles by name, never by position.** Supply named capability choices and let code
    bind the selected choice to its canonical role and authority. Catalog reordering must not
    change identity. Require a new assessment rather than replaying an older positional choice.
12. **Approve the submitted object.** Distinguish an underlying justified need from approval
    of the exact proposed package. Record required corrections explicitly; a package that needs
    changes cannot be approved as submitted. Validate that relationship without guessing from prose.

## Review checklist for a prompt that requests JSON

For reviews that call tools, validate the entire final assistant answer. The combined
`ChatResponse.Text` can include progress messages from earlier Git calls. SDK 5.69.1
`GitHistoryTools.ReviewClient` separates the answer at the tool boundary. An unfinished
tool request, a truncated response or a final answer containing prose and JSON still
fails validation. Preserve complete findings and questions on correction. Use the submitted
browser measurements for observation claims and check source and provenance when resolving
open questions. A history page offset and a file section offset address different text.

After `TechnicalReviewJson.ReadAsync` exhausts corrections, a technical reviewer can return
the `blocked` outcome with no evidence, a single diagnostic, the same diagnostic in
`output.reviewProcessingError` and `output.reviewProcessingFailure` set to
`invalid-review-response`. This category describes processing failures with no decision.
`WorkOrchestrator.IsReviewResponseFailure` excludes mixed outcomes. Headquarters retries
within the stage budget using normal dispatch. A reviewer upgrade can also recover the
specific older untyped failure after `CanResumeReviewResponseAsync` checks the original
assignment and publication. See the [Glimmer Games incident and test cases](run-reviews/glimmer-games-neon-breaker-b24c5a06-2026-12-20.md#why-24-and-the-revised-22-stopped).

`BranchDiffTechnicalReview` asks for one disposition per proposed finding.
`unresolved` means current evidence shows a violated obligation under supported
conditions. A source trace can establish the defect before anyone encounters it.
`resolved` means contrary evidence clears the allegation. `advisory` preserves a
useful concern whose trigger falls outside the supported case. Code binds the finding
to the reviewed revision and keeps advisories out of developer rework. Failed criteria
and confirmed independent blockers still reject a mixed submission.

When a single required observation remains ambiguous and there is no confirmed defect,
`DeliveryTaskTechnicalReview.Outcome` records the criterion and one independent check
for the assigned reviewer and manager on the blocked review stage. This request grants
no compute authority and does not launch a command supplied by the model. Use the
normal authorized verification workflow and review the resulting current-candidate evidence.
`ScaffoldScopeReviewTests.cs` exercises these outcomes using the recorded Neon Cascade
rejection. The live full-publication replay also runs all file inspections on the exact patch.

Native manager recovery (`ManagerWorkRecovery.AssessWorkRecoveryAsync`, SDK 5.33.0) asks only for
an action judgment and reason. Code reads current reporting/work evidence, binds identities and the
reviewed revision, atomically saves the judgment and retry intent, and replays one stable command
after interruption. A model judgment cannot grant permissions or mark delivery complete. Producer
ownership review similarly authors impact (`Scoped`, `FutureWork`, `Unassessed`); code validates index
bindings and retains unresolved obligations. The minimized actual Prism Break first-increment outline
is covered by Technical Director `AdaptiveRoadmapTests`: full-ledger validation cannot be satisfied by
an increment-only outline. Semantic completeness still requires the full-source inventory and ownership
judgments; structural source indexes alone cannot prove it.

- [ ] Every requested field needs judgment. No field could be copied or computed in code.
- [ ] No sentence asks the model to preserve, retain or exactly reproduce input.
- [ ] No instruction can be followed in a way the platform would reject.
- [ ] Extra or missing fields in the reply cannot change authority or identity.
- [ ] The corrective message names the actual failure.
- [ ] A platform rejection reaches the model once and cannot be replayed from a cache.
- [ ] A test feeds a weak model's real reply through platform-equivalent validation.
- [ ] Output is small: the reply does not re-emit the input.

## Applied

- SDK 5.32.0 `PlanningResourceContext` copies current staffing and resource facts from authorized
  platform reads. Director 0.10.0 planning review authors only judgment and rationale; request/decider
  identities, context fingerprints, decision replacements and idempotency keys are owned by code.
  The actual Prism Break prohibition reply is retained as `Fixtures/prism-planning-authority-loop.json`.
  Typed planning receipt/finalization requires no model output. Reassessment preserves human answers,
  including answered predecessors, and checks current facts before applying its judgment.

- Producer 6.4.2 `ProjectProposalDraft.cs`, `ProjectFoundation.cs`: staffing authority fixed to the
  template, milestone details merged in code, one platform-rejection correction, cached drafts and
  frozen commands healed before dispatch.
- Director 0.6.9 `GddSemanticValidation`: the model judges semantic coverage and selects
  supporting evidence; code derives finding codes, disposition and exact revision bindings.
  The reviewer gets one correction for invalid/unsupported evidence. GDD document layout
  remains unrestricted, and accepted state is saved only after platform acceptance is confirmed.

Producer 6.13.0 `RoadmapOwnership.cs` follows this contract: code constructs ownership evidence
identities, exact text and affected scope; the model judges meaningful coverage and selects supplied
indexes. `BindOwnership` rejects invented references and ungrounded conflict evidence. The minimized
conditional-FPS incident reply is retained as `Fixtures/conditional-fps-ownership-gap.json` in the
Producer tests. A missing criterion is reconciled as planning responsibility, without fabricating a
failed measurement or a user-reserved decision. Historical review feedback is not manager authority.

## Not yet applied


- Producer project metadata (`profileData`) is still copied back by the model and checked for
  exact shape.
- The proposal rules live only in `WorkstreamGovernanceCapabilityHandler.ProposePlanAsync`. Agents
  cannot run them before submitting.
- The generate, validate, correct-once loop is hand-written per agent. It belongs in the SDK.
- Other Director, Technical Director and Creative Director JSON prompts still need review
  against this checklist; the GDD semantic reviewer above covers only that operation.
