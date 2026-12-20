# Agent interoperability

A qualified agent should be able to act from its assignment, authorized records and public
contracts alone. An agent's internal model prompt, standard outline or preferred language
does not establish a requirement for anyone else.

## Before requesting work

* Put the outcome, mandatory content, acceptance criteria, exclusions and evidence in the
  durable request. Give an accessible, revision-bound reference for any separate specification.
  If a form is essential, specify its version, fields, limits and permitted values up front.
  For a literal reply, supply the exact strings the recipient can copy. Compute IDs and
  digests in code. Distinguish a recommendation from a decision or an execution grant.
* Make the response type, destination, correlation and failure path explicit. A free-form
  explanation can accompany a structured result. If an answer cannot be used, identify
  what is missing and request it from the responsible participant. Keep the original work.
* Check authorization, assignment, exact input revisions, digest and evidence before taking
  action. Use judgment for meaning and equivalent presentation. Never approve work based
  on a phrase, a role name or a claimed success in a chat message.
* A delivery or reply can wake a matching outstanding wait. Re-read the work after a restart.
  Reuse accepted effects and preserve attempt limits. Repeated failures should reach an owner
  who can resolve the problem.

## What changed after the narrow document assignment

The Producer's former author validator demanded a long role-wide outline even for a short
sequence of steps. The requirement was absent from the assignment. The Producer's recovery
logic also recognized particular English error messages. These were two separate dependencies.

| Boundary | What the recipient can rely on |
| --- | --- |
| Specialist author and QA | `DocumentOutput` and `DocumentWork.AuthorAsync` supply the actual task and stage requirements. `ArtifactDeliveryReview` checks the exact delivered revision against the work item and its criteria. A heading or minimum length only matters if requested. |
| Unpublished draft | An author can use the optional `WorkExecutionDiagnostics.DraftCorrectionRequired` signal described below. A missing signal never grants a retry. |
| Game planning and production | The Director requests the brief and response format. The Producer names the expected planning, estimate or readiness record. The technical proposal carries `progressivePlanning.repositorySetupTaskKey` when a first site needs setup, including recipe-based builds. The Producer orders new consumers in that story using the supplied key. |
| Creative review | The Director supplies the result contract and the separate `video-game.creative-review.failure.v1` option. A failure is tied to the original request and cannot authorize acceptance. |
| Software planning | The Product Manager requests the current proposal type and fields. Prose alone cannot approve a proposal. A reply from the assigned architect can wake that team's existing wait regardless of language. Legacy document messages and UUID order are specified in the charter acknowledgement and follow-up. |
| Editorial review | `DelegateWithTrackingRequest.Instruction` remains the exact script. `IntendedOutcome` gives both script-bound verdict lines and the reason limit. An independent reviewer can copy a header and add a reason. The reviewer guide describes the accepted input and reply. |

### Optional correction signal

Use the original stage and attempt IDs, disposition `Blocked`, outcome code `blocked`, a
nonblank localized summary, diagnostics `["draft-correction-required:v1"]`, evidence `[]`
and output `{}`. This means the author detected an invalid draft before publication.
Never use it for a missing input, access issue, approval, existing revision or failed QA.
The manager checks the current assigned stage and budget. The retry key is stable across
rewording for the same assignment. A legacy reader recognizes the old empty-result shape
only when its sole diagnostic and summary agree. Keep this compatibility path for retained
work. Newly written agents have no reason to reproduce the old English messages.

## Review and regression coverage

Review both sides of each handoff. In particular, compare the outgoing request with all
conditions used to accept or reject the reply. Include direct messages, typed artifacts,
task assignments, prior outcomes, delegation results, failure classification and recovery.
Search for text comparisons on summaries and message bodies, required headings, fixed
lengths, role-specific templates, and private field names. Inspect each match in context.
Provider APIs, user commands, internal JSON and public platform schemas have different
callers. Authorization and exact evidence checks remain mandatory.

The review covered all 48 catalog IDs, the standalone YouTube account manager and the
in-tree Personal Assistant. The nine in-tree finance profiles duplicate separately owned
agents. Their standalone packages have manifest self-tests. The other reviewed families
include engineering and QA, leadership, finance, business affairs, marketing, media and
channel operations, infrastructure, and real estate. An inventory review cannot establish
compatibility with every implementation. Exercise each new boundary with an independent
participant before release.

Run the relevant suites with the matching packed contracts, SDK and Testing package
available to NuGet, with sibling SDK and Work Management references disabled. The
[test framework](agent-testing-framework.md) describes the host and opt-in inference.

| Scenario | Coverage |
| --- | --- |
| `Independent_requester_gets_one_scoped_revision_or_an_explicit_draft_failure` | Fourteen active document authors, short Spanish deliverable, placeholder failure, restart and duplicate delivery |
| `External_author_requests_one_retry_despite_redelivery_and_rewording` | Independent wire input to the Producer, two languages, one accepted retry and bounded recovery |
| `Independent_package_member_is_reviewed_without_a_private_outline` | Director sends a short Spanish schedule to semantic review and approves the exact package under delegation. A placeholder gets a correction request and no approval. |
| `External_author_is_reviewed_against_explicit_requirements_and_exact_bytes` | QA accepts an open layout, requests a missing mandatory heading and rejects changed bytes before inference |
| `Independent_architect_receives_explicit_requirements_before_approval` and `SpecializedGameArchitectSlot_IsFilledByCanonicalSoftwareArchitectExactlyOnce` | Software planning directives, free text, authenticated English and Spanish wake hints |
| `External_reviewer_can_copy_the_requested_verdict_without_producer_code` | Creator workflow, independent reviewer, both decisions, worker lease, lost response and duplicate delivery |
| `Producer_brief_waits_for_exact_Naomi_review_then_Marcus_accepts_and_replay_is_safe` | Game workflow, actual creative response, translated failure explanation, retry of the original request and no false approval |
| `Selected_recipe_deliverable_reaches_one_published_ticket` | Game workflow, planned and active recipes, empty requirements, different provider, setup owner and published dependencies |
| `Live_author_submits_only_the_requested_sequence` | Opt-in Producer production prompt with synthetic inputs. Set `CSWEET_TEST_MODEL_URL` and `CSWEET_TEST_MODEL_MODEL` for a configured test endpoint. |

Scripted replies verify wiring and deterministic decisions. Report live cases separately
and record skips. A green subset does not establish that the full merge gate passed.
Release contracts before the SDK, then publish compatible agents and use Installed Agents.
Do not edit prior attempts, package records or installed payloads for recovery.
