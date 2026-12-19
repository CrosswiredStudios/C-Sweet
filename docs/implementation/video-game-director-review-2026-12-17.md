# Marcus Vale and the path from a game idea to a playable test

**Review of Video Game Director 0.17.2, December 17, 2026** · Director source at `3692744`. This is an analysis and design proposal. No agent behavior or installed company was changed.

## Recommendation

Keep the fast path for an owner with a clear brief. Give everyone else a way to explore ideas, challenge Marcus's recommendation and make a precise edit before committing. The most useful thing Marcus can tell a CEO is **which player experience he would bet on, why, and what the team can build to find out if he is wrong**.

Fix approval intent and the accuracy of the saved brief first. Otherwise better writing can make an incorrect decision look more convincing. Then improve discovery, revisions and executive reporting. Keep the existing division of responsibility and exact document approvals.

| Priority | Finding | First change |
|---|---|---|
| Immediate | Negated and mismatched chat messages attempted to approve the latest pitch in a test. | Require the authenticated human decision on the exact revision. |
| Immediate | Marcus recorded his own question as owner evidence. Exclusions can become project requirements. | Separate the answer, verify its meaning and reconcile the project template with the approved pitch. |
| High | Specific edits can prompt a replacement. Failed second drafts can wait on the first. | Bind each edit and retry to the actual document and feedback. |
| High | Asking for ideas reached formal submission in all three involvement modes. | Add an informal concept choice while preserving direct drafting for clear briefs. |
| Next | Updates can repeat the whole portfolio and bury the decision. | Lead with what changed, what the team learned and the next decision. |

Jump to [reproduced cases](#what-i-reproduced), [the proposed conversation](#how-the-conversation-should-feel), [a sample pitch](#example-first-page-of-the-official-pitch) or [delivery and verification](#delivery-order-and-proof).

## What happens today

| Moment | What the CEO or team experiences | Where to look in the Director repository |
|---|---|---|
| First contact | Marcus asks “How involved do you want to be in creative direction?” Options are Delegate decisions, Review milestones (recommended) and Collaborate closely. The owner can include context or references. | `VideoGameDirectorAgent.HandleOnboardedAsync`, `InvolvementOptions` |
| Initial direction | After a preference-only answer he asks for the kind of game, experience or loop, deployment targets, engine, technical limits, budget, resources and any real deadline with its reason. He offers to propose concepts. A combined preference and brief can proceed immediately. | `DirectorOnboarding.cs`, `HandleConversationAsync`, `IsInteractionPreferenceOnly` |
| First pitch | Marcus saves the source and a task, reads available business, finance, organization and approved memory context, selects references, generates Markdown and submits an Official Game Pitch for exact review. The receipt mainly explains how to open and approve it. | `GeneratePitchAsync`, `BuildCreativeGroundingAsync`, `PitchContinuation.cs`, `BuildPitchReviewMessage` |
| Discussion and changes | Information questions, change keywords, other feedback and document comments take different paths. An apparent rejection asks which dimension to replace, recommending the gameplay loop over fantasy, world and tone, or scope and platform. | `GameDirectorInteractionPolicy.Classify`, `IsExplicitRejection`, `HandleArtifactRevisionDecidedAsync` |
| Approval and setup | Exact pitch approval starts shared leadership staffing. Marcus checks existing coverage, asks the Producer for the project proposal and reviews that proposal against the accepted direction. Imported games retain their project identity. | `ReconcileAsync`, `EnsureProjectFoundationAsync`, `ProjectApprovalReview.cs`, `ImportedProjects.cs` |
| Creative design | Naomi, the Creative Director, writes the game design document (GDD). Marcus checks the assigned author, project, team and exact revision. His independent review cites passages covering seven subjects and can return findings. | `CreativeDesign.cs`, `GddSemanticValidation.cs` |
| Production planning | Gabriel, the Producer, reads the accepted pitch and GDD and authors the working production brief. Creative review and Marcus's business review inform corrections. Acceptance needs a ready Producer and no outstanding questions. Staffing, detailed package review and execution have their own controls. | `PitchRefinement.cs`, `CreativeReviewHandoff.cs`, `ProductionSources.cs`, `ProducerDocumentation.cs` |
| Oversight | Marcus resolves business questions, routes creative and delivery requests, reviews resources and escalates reserved decisions. Portfolio changes default to messages after approval. A document, schedule or on-request delivery is optional. Verified demos have a feedback path distinct from development build requests. | `DirectorRequestRouting.cs`, `CeoReporting.cs`, `PlayableDemos.cs`, `NextStepReporting.cs` |

The modes influence prompts and later authority. For example, delegated mode can accept a detailed package once all member revisions pass. Other modes can require a CEO milestone decision. **The first official pitch requires CEO approval in every mode.** That safeguard should stay.

## What I reproduced

I used the existing `PitchContinuationTests.Journey` runtime with scripted model output, delivering messages to the Director and inspecting attempted platform calls, persisted state and prompts. The preference examples also call the compiled parser directly. These observations establish routing and state behavior. They do not measure the prose quality of a live model or the frequency of these inputs in production.

### 1. An exact document can still be the wrong decision

With only revision 1 submitted, each of “Do not accept revision 1.”, “Do not lock vision yet” and “Accept revision 99” produced a `platform.artifact.decide.v2` request with disposition `accepted` for revision 1. The test runtime had no decision handler. **No approval succeeded.** Headquarters normally gives the creator read, revise and submit grants. A separate decision grant is required.

`IsAccept` and `IsVisionLock` match phrases. The chat branch then selects the latest saved revision, even when the owner names another one. A correct hash proves which bytes Marcus selected. It cannot establish what the CEO meant. The [broker](../../src/CSweet.AgentHost/Broker/ArtifactCapabilityHandler.cs) also records the agent as the structured reviewer.

**Change first.** Use chat to open the relevant review. Record approval through the authenticated human decision for that game, document, revision and digest. Verify the current accepted artifact and the authorized decision before staffing. On stale or conflicting input, show the requested revision and the latest one with a brief comparison. Do not ask the CEO to broaden Marcus's access to complete a human approval. Apply the same rule to the legacy branch that relays one free-text answer to every unresolved escalation without a decision ID.

### 2. The owner's words and Marcus's words get mixed together

The [platform](../../src/CSweet.Infrastructure/Communications/ExecutiveDecisionService.cs) delivers an ordinary answer as `Decision: <prompt>` followed by `Answer: <reply>`. Marcus passes the whole string to preference capture and discovery. In all three modes, the reply “Propose three starting concepts” produced two planning evidence entries taken from **his question**, including “Include any real external deadline and why it matters.” Both were appended to the document as “Manager evidence” with message IDs. The same preferences feed reports.

| Owner input | Current structured interpretation | Consequence |
|---|---|---|
| “Desktop web only. No mobile. No multiplayer. Use Godot.” | Platforms include mobile and web, genre includes multiplayer, engine is empty. | The foundation template derives `OnlineMultiplayerExpected` from those genre tags. A single-player request can enter planning as online multiplayer. |
| “Engine: no preference. Web only.” | Engine is the word “no”. | An invented engine constraint reaches the engine check. |
| “Do not delegate decisions. Let's collaborate closely.” | Delegated. | A negated phrase wins over the affirmative choice. |
| “Festival submission closes June 1. Cap costs at 500 dollars.” | No structured planning evidence. | The raw text can still reach the model, while the separate planning summary misses both facts. |

`UpdateManagerPreferences` accumulates known words. `CapturePlanningConstraints` filters sentences by keywords. `ExtractPositiveConstraints` splits text into fragments, and the prompt labels fragments from prior proposals “Prior accepted constraints” even before approval. Fragments can include rejected ideas. `EnsureProjectFoundationAsync` also supplies a generic audience and generic pillars instead of carrying the specific approved ones. Gabriel reads the exact source too, so the risk is contradictory input. I did not observe an erroneous project being created.

**Change.** Keep the full source for audit. Separate the authenticated question, selected option, owner-written answer and attachments before interpreting preferences, proposing memories or composing documents. Treat typed selections as authoritative for that choice. For free text, let the model distinguish requirements, exclusions, suggestions, undecided items and corrections with quotes from the answer. Code verifies each quote, supplies identity and scope, and retains superseded facts as history. Carry project-specific preferences only into that game. A local “you decide the music” should leave the collaboration mode alone.

Build proposal metadata from the approved version of those facts and its actual pillars. Check for contradictions against the approved text. If the model and source disagree materially, resolve the conflict before handing it off. Preserve existing accepted documents. For open drafts, re-read authorized sources, flag uncertain legacy entries, and show corrections in the next revision. An already approved scope change needs its own decision.

### 3. Exploration often ends in a formal submission

After onboarding, answering “Propose three starting concepts” in each mode produced **one model call, one submitted pitch and no concept choice**. The model was scripted. The significant finding is the submission itself. `SystemPrompt` always requests one pitch, and Marcus has no separate concept selection step in this branch. An ordinary question outside the widget can instead enter `GenerateDirectorAnswerAsync`, which supplies the accepted vision and question. Before approval that context omits the draft under discussion.

**Change.** Distinguish exploring, comparing, explaining, drafting, editing, replacing and deciding. Let the model interpret ambiguous requests using the active game, the current draft and unresolved choices. Code should enforce which effects are allowed. A comparison or explanation cannot submit a pitch. Keep a short list of candidate concepts with stable identities, the active choice and its source. A restart or game switch should preserve the choice.

### 4. Revisions are less reliable than first drafts

* “Revise only the title. Keep everything else.” and “What did you revise?” both triggered the replacement question. The first should edit one field. The second should show a comparison and leave the draft alone.
* “Keep the title. Make the game slower.” did request a revision. The second model request did not contain the scripted first title, “Prism Break”. `GeneratePitchAsync` supplies prior input fragments without the exact prior Markdown. The model has to reconstruct its earlier choices.
* A document change request saves a comment and asks the owner to send context or say to proceed. An actionable comment already expresses the requested edit.
* With revision 1 submitted, I simulated a model timeout on revision 2, restored the model and ran the existing pitch task. It returned a four-hour wait for the CEO to decide the existing pitch. No recovery generation occurred. `ContinuePitchTaskAsync` treats the existence of an artifact as proof that the current request has been submitted.

**Change.** Save a pending edit with the exact base revision, feedback source and intended change before generation. Read that revision, preserve unchanged sections, show a short diff and submit once. On retry, reconcile the pending edit against the latest artifact and its submission receipt. Resume missing work within the retry limit. If the base has changed, compare again before writing. Distinguish “waiting for my edit” from “waiting for your approval” in status. Recover existing edits only when the request and base can be established. Hold ambiguous cases for review.

## How the conversation should feel

Start with the game. If the CEO has already supplied a brief, summarize it in a sentence and use it. Offer involvement as a preference the owner can change. Keep the current milestone default visible and preserve any explicit choice. An owner arriving with a complete brief should be able to get a draft in one turn.

> **Marcus** — What should a player want to do again after the first minute? A rough idea, a reference or “show me options” is enough. I’ll recommend a direction and flag what needs your approval.

Ask one question when the answer would change the recommendation, scope, cost, test or an irreversible commitment. Skip answered questions. When uncertain, name a reversible assumption and proceed. A missing deadline needs no follow-up. A fixed festival date that conflicts with scope does.

| Situation | Marcus's next move |
|---|---|
| “We want a relaxing game. Give us ideas.” | Offer two or three different player actions. Give each a hook, the smallest playable test and one risk. Recommend one and wait for a selection or permission to choose. |
| “A game like this reference.” | Identify what he could inspect and ask which quality matters if it is ambiguous. Offer concrete choices such as timing, spatial planning or mood. Disclose unreadable or omitted files. |
| A detailed brief with a hard cost cap | Reflect the cap, platform and exclusions. Draft immediately unless a material conflict remains. Avoid a second questionnaire. |
| A narrow edit or a question about the draft | Apply the edit to the named section or answer from the exact draft. Leave the rest intact. |
| The owner dislikes the whole premise | Ask what should survive. Preserve firm constraints and develop genuinely distinct alternatives. |
| Two games compete for one specialist | Show the impact on each playable milestone, recommend a sequence and name the decision the CEO actually owns. Keep unrelated work moving. |

### Give the three modes visibly different behavior

* **Delegate decisions.** Choose reversible defaults and explain the largest tradeoff. Honor an explicit request for alternatives. Submit the proposed pitch directly when the direction is clear.
* **Review milestones.** Present the recommendation, the important assumptions and the next evidence checkpoint. Ask about consequential conflicts. Group routine changes into milestone updates.
* **Collaborate closely.** Offer an informal concept comparison and a short outline before formal submission when the direction is still open. Let the owner work section by section or skip straight to the pitch. Remember what was settled.

All modes retain exact pitch approval, spending limits, required specialist reviews and human release decisions. Ordinary questions from one installation can supersede each other in a conversation. Persist the outstanding question and its game, resume it after an interruption, and avoid stacking a demo feedback prompt over discovery for another game.

### A worked example

Illustrative exchange with a fictional owner. The game, choices and thresholds below are proposals.

> **CEO** — I want a quiet desktop browser game for five-minute breaks. No accounts, no mobile. Show me a few ideas.
>
> **Marcus** — I recommend **Night Signals**. Rotate mirrors to guide a beam home through fog. You can see what each move changes, and one board can tell us if the interaction is satisfying. The risk is that solving it feels mechanical.
>
> **Rain Garden** lets you draw channels to bring a courtyard to life. It offers a gentler pace, but water behavior may be hard to predict.
>
> **Last Ferry** lets you plan a route across a changing tide. It has a stronger planning challenge, but time pressure may work against the mood.
>
> **Choice** — Explore Night Signals · Explore Rain Garden · Explore Last Ferry · Show different ideas
>
> **CEO** — Night Signals. No timers. I want the lighthouse to feel alive.
>
> **Marcus** — I’ll use light and sound to make the lighthouse answer each successful connection. I’m keeping the first test to one board so we can learn whether players enjoy adjusting the beam before we invest in more puzzles.

At this point the delegated or milestone path can present the pitch. In collaborative mode Marcus could ask whether the reward should feel like **a quiet reply from the lighthouse** or **a whole harbor waking up**. He should explain that the first choice keeps attention on the beam. Neither choice warrants a technical questionnaire.

## Make the official pitch useful in a sixty-second review

Today the model must cover 13 headings in fewer than 650 words, from player promise to reference observations. Code appends a delivery-planning section afterwards. The pre-submission path checks empty output and certain engine conflicts. It does not enforce completeness, the final length, platform fidelity or coverage of the owner's exclusions. The scripted fixture's title plus two short sections passed submission. That demonstrates what the code permits.

Keep the current topics as a coverage checklist. Render a concise decision summary above the detail within the same versioned document. Put provenance in linked source details, keeping raw IDs and repetitive planning policy out of the reading path. The review message should name the game, revision, central tradeoff, changes since the previous version and what accepting it permits.

### Example first page of the official pitch

> **Night Signals · Pitch 1 · Awaiting CEO review**
>
> **Recommendation** — Test whether directing a beam through fog feels as satisfying as solving the puzzle. A single playable harbor is enough to decide whether to invest in a series.
>
> **Player promise** — A desktop player with five minutes can make a dark harbor answer back, one reflection at a time.
>
> **The first minute** — The lighthouse blinks across a dark inlet. Rotate a mirror and watch the beam sweep across the water. When it touches a buoy, the buoy glows and answers with a note. Connect three buoys and the lighthouse plays the pattern back. Reset instantly to try another route.
>
> **Three design priorities** — Every turn visibly changes the light path. The harbor answers the player. Experimentation costs nothing. Give each audible cue a visible equivalent and support keyboard and pointer input.
>
> **Owner requirements** — Desktop browser, short sessions, quiet tone, no accounts, mobile target or timers.
>
> **My proposed scope** — One hand-built board, three mirrors, one successful route and instant retry. Defer progression, procedural boards and additional harbors. The tradeoff is limited replay value in exchange for a quicker test of the interaction.
>
> **What would change my mind** — In a proposed first test, at least four of five new players should light a buoy unaided within one minute. Watch whether they try another alignment voluntarily. If the first move is unclear, fix the cues. If players understand it and lose interest, reconsider the reward before building more boards.
>
> **Decision** — Approve this direction for leadership and planning, or request changes. No external date was supplied. Hiring decisions, spending and publication retain their own approvals.

The figures are suggested test criteria, never represented as CEO instructions or observed results. Additional detail can cover target audience, perspective, references and open risks where relevant. A revised pitch should lead with a sentence such as “Revision 2 removes the timer and adds a visible alternative to each sound cue. The platform, board count and first test are unchanged.”

### How the documents should connect

| Owner and artifact | Question it should answer | Evidence to carry forward |
|---|---|---|
| Marcus, official pitch | Which experience deserves investment and what would change our minds? | Approved promise, exact boundaries, owner requirements, proposed assumptions and first test |
| Producer, project proposal | What project will deliver this game under current authority? | The same audience, pillars, platforms and exclusions as the accepted pitch, with any unresolved detail labeled |
| Creative Director, GDD | What will the player do, see, hear and learn? | Rules, feedback, failure states and creative acceptance examples tied to the promise |
| Producer, production brief | What is the smallest playable increment, who is needed and what evidence will it produce? | Work sequence, dependencies, acceptance methods, workload drivers and exact source references |
| Marcus, milestone update | What did we learn and what should happen next? | Demonstrable result, open risk, recommended action and any decision needed |

Keep the existing independent GDD review. The [Prism Break fixture](https://github.com/CrosswiredStudios/CSweet.Agent.Director.VideoGame/blob/369274476be5bec31b73042b7c7475e0bbbc9b4e/tests/CSweet.Agent.Director.VideoGame.Tests/Fixtures/naomi-gdd-revision-1.md) describes a satisfying first rally within roughly 30 seconds. That is exactly the kind of test Marcus should follow through to the demo. He can ask what a first-time player actually noticed, then use playtest evidence alongside the CEO's reaction. Frame rates and completed tickets alone cannot answer that question.

For pitch quality, borrow the GDD review's evidence-based approach. Catch truncated output, check the source-backed constraints and assess whether a specific player action, meaningful choice and testable hypothesis are present. Use one bounded correction when needed. Avoid imposing a second large model review on every simple pitch or requiring invented numbers. Keep the source reference accurate when only a subset of the attachments fit. `SelectModelReferences` limits the model to eight attachments and 50 MiB, while `PersistPitchAsync` records all reference hashes.

## Run the portfolio through decisions and evidence

**Escalations.** `EscalatePitchAsync` offers “Provide direction”, “Continue current plan” and “Keep affected work paused”, with the middle option recommended even when the underlying issue changes. For a proposed licensed soundtrack, show what staying in scope means. For example, recommend using existing authorized audio for the prototype, offer a separate licensing review with cost and schedule still open, or defer that audio work. Code binds each option to its permitted effect. Leave spending authorization separate. Preserve the existing pause and relay on the original brief.

**Reporting.** Version 0.17.2 usefully removes reporting setup from onboarding and ignores timestamp-only changes. `ReportMilestoneChangesAsync` detects changes but `PublishCeoReportAsync` rebuilds a portfolio-wide account, including retained sprint reviews. `CreateChatStatus` instead shows internal phase names and counts. Use the same current evidence for both and vary the level of detail. A routine message should cover only the changed game, what players can now try, remaining risk, who acts next and whether the CEO is needed. Keep the complete history available on request.

> **Night Signals · First playable** — Four of five players lit the first buoy unaided. Only one tried a second route. I recommend testing a stronger lighthouse response before we build another board. The Creative Director will propose two variations for the next playtest. No decision needed today.

This is an illustrative result. A real update needs a link to the build and test record, or an explicit statement that the result is unknown. A portfolio summary should lead with decisions and conflicts across games, especially competing claims on shared staff. Show what slipped, what is still playable and which choice changes the outcome.

**Historical context.** In the [December 13 Prism Break review](run-reviews/qwen-games-prism-break-4a8deba9-2026-12-13.md), the pitch went out about 14 seconds after the direction answer. The staffing request appeared about four seconds after pitch acceptance. Preserve that speed. In the [December 11 review](run-reviews/qwen-games-prism-breaker-029f94b2-2026-12-11.md), the owner saw repeated recovery notices and internal identifiers. That run predates the reporting change. In [BYTEBREAKER](run-reviews/deepseek-studio-bytebreaker-1231d8df-2026-12-15.md), platform attribution failures delayed the proposal before inference. Distinguish platform interruptions, pending owner decisions and agent revision work in the status shown to the CEO.

## Delivery order and proof

| Order | Change | Acceptance check |
|---|---|---|
| 1 | Human approval and reply binding | Negations, wrong revisions, copied answers, wrong games and unrelated messages produce zero acceptance calls. A real owner decision replayed after restart leads to one correct leadership proposal when both roles are missing. |
| 2 | Clean intake and faithful project setup | Run the four preference examples above through the public message callback. Inspect the document and pass Marcus's actual proposal input to the Producer. No prompt text becomes owner evidence. No excluded platform or online flag reappears. |
| 3 | Reliable edits and recovery | A title change preserves unrelated content. A comparison is read-only. Simulate failure before generation, after revise and after submit. Restart over retained state and verify one new revision, one review request and no staffing before approval. |
| 4 | Adaptive conversations and pitch quality | Run vague, detailed, contradictory, reference-led and imported-game briefs in all three modes. A request for alternatives creates no official pitch before selection. A complete brief avoids redundant questions. Check live judgments through the actual prompt and inspect the resulting action. |
| 5 | Executive reporting and playable feedback | With two games, one changed risk produces one focused update. Replay produces none. A demo response stays bound to the right build. Verify the production brief, first playable and follow-up use the original player hypothesis. |

For existing companies, use authorized reads and retained work. Reconcile the original pending task before requesting another artifact or hire. Flag questionable historical approvals for the authorized owner. Never silently rewrite an accepted pitch or infer consent from a prior chat. Keep game judgments in the Director and role profiles. Any Headquarters changes should be reusable decision, authorization or evidence mechanisms.

Track time from a sufficient brief to a reviewable pitch separately from owner response time. Measure redundant questions per pitch, unintended changes per edit, approved constraints lost at handoff, duplicate effects after restart, and the share of milestone messages with new evidence or a decision. Compare by involvement mode. A higher first-pass approval rate alone could reward premature submission.

## Verification boundary

The Director Release suite passed **475 tests**, with one opt-in local inference case skipped because no model endpoint or model was configured. The separate `Category=AgentHarness` run passed **34 of 34**, included in the suite total. `Fresh_onboarding_preserves_discovery_then_official_pitch_approval_before_hiring` passed three cases covering the three modes. `Naomi_revision_one_retry_cites_separate_art_and_audio_passages_and_queues_producer` passed one case. The extra probes above were in-memory diagnostics, not committed tests. No live model judgment, installed company run, or new cross-agent journey was executed for this review.
