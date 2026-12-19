# From “I” to “we.”

[Watch Mira’s second cut](../../../output/film/C-Sweet-Mira-v2.mp4) · [Leave timecoded notes](../../../output/film/Mira-review-v2.html) · [Film sources and both versions](film/README.md)

The second cut expands the story to 2:57 and opens with Mira at the wheel. The earlier storyboard and its 92-second timings below describe the first cut.

[Review the boards](index.html) · [Print edition](../../../output/pdf/C-Sweet-launch-storyboards-v3.pdf) · [Illustration sources and prompts](art/README.md)

**Mira knows pottery.** She can tell you how many beginners she can teach and exactly when a handle will hold. She should be able to open a studio without becoming a web developer, a marketer and a filing specialist. Let the team do the preparation. Show Mira making choices she cares about.

## The conductor and the wink

Press **Play intro** or **Play outro** on the cover. Switch between landscape and vertical in the player. Page 2 shows the motion as six still frames. The first C in the wordmark is the logo itself. Only the hyphen and “Sweet” are typeset beside it. Use the full spelling in text and links.

| Film A | Landscape master | Portrait master |
| --- | --- | --- |
| 00:00–00:02 · Yellow cues the team. The C sweeps around the smile. | [Intro](../../../output/brand/C-Sweet-intro.mp4) | [Vertical intro](../../../output/brand/C-Sweet-intro-vertical.mp4) |
| 01:27–01:32 · Cut from the mug handle into the C. The coral eye winks at 01:30.76. | [Outro](../../../output/brand/C-Sweet-outro.mp4) | [Vertical outro](../../../output/brand/C-Sweet-outro-vertical.mp4) |

Film A runs 92 seconds. The opener precedes A01 and the outro occupies A18. Mira’s illustrated first cut includes synthetic dialogue, an original score and ceramic taps. The closing voice finishes before the wink. The four standalone bumpers contain the original synthesized motif only. Reframe the picture and preserve each short’s own closing line when adapting this sequence.

## First review

Read A01 through A18 aloud. Give the opening question and the final answer room to breathe. On pages 3–5, the first customer asks how to book. The AI team takes care of the steps between that question and the student's first mug. Mira’s “we” in A13 is the first payoff. “Oh, that I can show you” in A17 is the second.

Use **Walk through a customer booking** on the cover to try the morning and afternoon classes or a full session. The rehearsal uses fictional Saturday times and a $65 class fee. It is a local storyboard with simulated checkout. It never takes details, reserves a seat or contacts a processor. Current edits are stored separately from version 1.

| Founder’s words | What the audience should see | Decision Mira keeps |
| --- | --- | --- |
| “I chose an LLC here in Wyoming.” | B · A formation checklist catches missing registered agent details and leads to an owner-reviewed packet. | Confirm facts, sign and file directly with the state. |
| “They’ve never touched clay.” | C · A beginner-friendly headline becomes a cafe flyer and a scheduled post, each with its own source. | Approve the voice, image, audience, budget and publication. |
| “I only own eight stools.” | W · The web team builds a class selector, connects provider checkout and tests a sold-out session. | Choose hours, capacity and price, authorize her provider and review the site. |

Open the HTML in a browser and use **Edit shot** to change a line, headline or action and add a private note. **Export notes** creates a Markdown handoff keyed by shot, including changed copy. Browser storage is local to the current profile and file location when available. Export before moving the file. **Restore shot** removes edits to that shot. Printing includes the edited copy and leaves out private notes. Long rewrites may require another layout pass.

For a durable revision, edit [boards.js](boards.js). Keep shot positions stable while collecting notes. Durations are seconds. Update the total in the film header if the runtime changes. Use [review.js](review.js) for the cover, example graphics, insert menu and copy review, and [board.css](board.css) for framing. The illustrated founders are fictional. The agent portraits and logo are product assets. The review graphics stand in for planned shots. Only the feature map contains native screenshot references, using sample records.

## Three ways into the campaign

| Audience and first placement | Watch next | Copy to test | Action |
| --- | --- | --- | --- |
| New solo founders on the homepage and YouTube · A | B for paperwork, C for marketing, W for booking, D for tax preparation | “The first person who wants to take your class asks for a link. You have eight stools and no website. Who do you call?” | Open the [local setup guide](https://github.com/CrosswiredStudios/C-Sweet#run-c-sweet-locally) and prepare one business brief. |
| Owners who want to run their own systems · E | F for revocable access, I for costs and code | “We pulled the internet cable before we sent the brief. Here’s what happened.” Use only after capturing the offline test. | Inspect the setup and [Office source](https://github.com/CrosswiredStudios/CSweet.Office). |
| Founders with a product already underway · G | H for a second industry and a creator workflow | “The third time a customer asks where to park, give the question to your web team.” | Bring an authorized project or start with a sample repository. |

Shorts B, C, D and H have their own portrait staging. A, W, E, F, G and I are landscape. Retain a clear C-Sweet identifier in the first product shot of every standalone cut. Keep captions above player controls. Leave time for the result before the final call to action. Make a reduced-motion poster for every planned loop.

## What to verify before recording

These are proposed demos for a developer preview. This storyboard pass did not start Headquarters, run agents, verify provider access, connect accounts or publish anything. Use synthetic businesses, customers, records and test accounts. A ready Office, models, reviewed agent packages and appropriate grants are prerequisites for agent work. Confirm each feature is in the build being filmed. Record actual outcomes and label condensed timelines. Keep any invented products and results visibly illustrative.

| Frames | Product evidence and filming decision |
| --- | --- |
| A04–06 | [First session](../../../README.md#your-first-session), [hiring suggestions](../../implementation/features/hiring-suggestion-lifecycle.md) and [Current Activity](../../implementation/features/current-activity.md). Show who recommended a role, who approved it and when it became ready. Avoid implying that creating a business provisions every service. |
| A09–10, A14–16 and W | Show the custom website as a separate project. Verify the team’s work through its [reviewed code and QA](../../implementation/internal-git-hosting.md), deploy an authorized sample, then use the payment provider’s test mode. Confirm a cancellation leaves capacity available, a repeated confirmation creates only one paid reservation and the ninth student is offered another time. The site needs its own hosting and merchant account. Until verified, keep the scenes labeled as concepts. |
| A11–13 and C | [Marketing Studio](../../implementation/features/marketing-studio.md) and [MarketingEndpoints](../../../src/CSweet.Api/Core/MarketingEndpoints.cs). Give the cafe flyer and social post separate links. Let a test offer link lead to the class website. Pass its source through checkout to a confirmed test order or record the order manually. A contact request, click or scan alone does not count. A13 is Mira’s separate direct reply. |
| A07–08 and B | [Business Affairs](../../implementation/features/business-affairs.md). Wyoming is a fictional setting with a [covered formation workflow](../../../tests/CSweet.BusinessAffairsWorkflow.Tests/GuidedHandoffTests.cs). Check the [Secretary of State’s business center](https://sos.wyo.gov/Business/Default.aspx) and [LLC Articles of Organization and consent form](https://sos.wyo.gov/Forms/Business/LLC/LLC-ArticlesOrganization.pdf) before capture. Keep the original private. Show a confirmed company draft and a generic reminder. Never show issued numbers, claim legal advice or imply registration was completed inside C-Sweet. |
| D and F | [Finance workspace and bank grants](../../implementation/finance-agent-and-connectors.md). Check active appointments, selected accounts and explicit report sharing. A transaction flag is a review prompt. Show workpapers as drafts. No claim of a deduction, complete return, submission or payment. |
| E | [Local prerequisites](../../../README.md#run-c-sweet-locally) and [internal Git limits](../../implementation/internal-git-hosting.md). Pre-stage infrastructure, local models, packages, tools and data. Disconnect the internet uplink while retaining the local network. Submit a new, distinctive text brief, inspect the local model response, save the document and reopen it. Keep a continuous recording. If the test fails, use “Self-host C-Sweet and choose a local model” and omit the unplugging sequence. |
| F | [Runtime threat model](../../../Documentation/Security/AGENT_RUNTIME_THREAT_MODEL.md). Prove a scoped read, revoke, then check a new read under the same identity. Never confuse a prior report with fresh access. Authorized capabilities still carry risk. Say what was tested and leave out comparative rankings. |
| G | [Internal Git](../../implementation/internal-git-hosting.md). Match the change, QA evidence and review to the same revision. The optional Namecheap path is a separate solo-business setup, verified in the sibling infrastructure agent’s README. Its starter page does not deploy the custom app. |
| H | [Catalog roles](../../../src/CSweet.Api/first-party-agents.json) and [existing explainer provenance](../../../assets/readme/ARTWORK.md). The wind-up frog is an original concept illustration. Capture a working build or keep it a sketch. Use a test channel and the supported YouTube connector for a real metadata review. |
| I and end cards | The sibling Office and Memory LICENSE files each contain Apache 2.0 terms. This checkout has no root license. The [catalog](../../../src/CSweet.Api/first-party-agents.json) contains proprietary and unspecified entries. Confirm the precise included software, terms, fees, public repository access and [brand review](../../11-brand-and-naming.md) before extending “free and open source” to the full bundle. Recheck the catalog at release. |

## More founder questions

The feature map has 16 alternate inserts for the main films. Keep these additional walkthroughs for a product tour so the launch story stays focused.

| Founder question | Screen sequence to verify |
| --- | --- |
| What changed while I was out? | Overview → current activity and attention → approvals → executive briefings → a decision in Communications. |
| Who can see the work? | Employees and reporting lines → group and direct conversations → document access and revision history → a shared project resource. |
| Can we handle another project? | Boards → backlog and estimates → sprint capacity → work tracking → delivery analytics. |
| What is the model costing us? | Model provider settings → employee model and reasoning choices → inference receipts and budgets → usage analytics → administrator benchmarks. |
| Can I use the tools I own? | Local and hosted model options → media providers and ComfyUI → plugins and toolchains → permitted external connections or remote MCP accounts. |
| Can we grow beyond this computer? | Office enrollment and fleet health → Compute workspaces → storage settings → internal source control and optional external repositories. Verify the target platform before filming. |
| Can I get back in and work comfortably? | Account security and recovery setup → appearance and language → phone settings on a supported build. Keep recovery codes, contacts and enrollment tokens off screen. |

## Rebuild and check

Use Node, FFmpeg and ffprobe, the Playwright installation in `tools/csweet-promo`, Chromium and the Segoe UI and Georgia fonts. From the repository root, render the 60 fps H.264 masters and 48 kHz stereo cues first. The renderer uses the original [C-Sweet vector paths](../../../src/CSweet.UI/wwwroot/images/csweet-icon.svg). Pass `--study` to render just timing sheets under `.artifacts/launch-review`.

```sh
node docs/marketing/launch/brand/render.cjs
node docs/marketing/launch/print.cjs
```

The script checks timing, internal links, 72 shots, six loop plans, both available class times, the full-class alternative, four viewport widths, saved changes, Markdown export and reset. It prints the unedited 17-page review copy to `output/pdf/C-Sweet-launch-storyboards-v3.pdf` and builds a portable HTML copy with embedded media under `.artifacts/launch-review/`. The portable page includes all four MP4s and can be shared by itself. Its review notes remain local. Inspect the PDF again after edits, especially captions and vertical crops.
