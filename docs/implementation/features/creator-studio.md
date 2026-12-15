# Creator Studio proposal · A daily STEM show

**Implemented pilot** · Series Producer 0.3.2, Editorial Reviewer 0.1.3 and Generative Artist 1.3.0 have separate repositories. The producer owns the episode and its decisions. A public research grant, a tracked review and the `generative-art.storyboard.v1` capability let the team prepare a plan from an approved pitch. The optional Creator Studio document plug-in adds calendar, shot list and release checklist views. Media Production supplies timed captions. TikTok Handoff prepares an adult-facing checklist.

The [live harness](../../../tests/CSweet.CreatorWorkflow.Tests/README.md) uses the public agent callbacks. The owner selects a topic and separately approves the reviewed plan. Local H3 production can then request audio, continuity and callouts. The producer evaluates sampled frames and can use one corrective render. Two local edits of the same approved master return to the private owner conversation. The platform limits unattached input reuse to a local edit from that installation, organization and original request. Agent upgrades require release and installation with the necessary grants. Publication, account verification and moderation remain manual. The Shows screen, automated staffing and scheduled delivery below remain proposals.

**Product exploration · December 12, 2026.** The example business, staffing plan and screens below are proposals. The [current capabilities](#what-we-can-reuse) describe local source, including work in progress. Installed versions, connected accounts and live publishing still need verification.

> I want to run a business that teaches kids one surprising thing a day. Bring me ideas worth making, let me shape the show, then show me exactly what viewers will see. Tell me what went live, what needs my help and what we should teach next.

Build around a **show**. A creator should be able to approve next week's ideas in one sitting and come back to finished cuts. The show keeps its audience, voice, visual references, evidence standards, calendar, budget and team across episodes. An episode keeps the lesson, original sources and production history together. Each destination gets its own cut, decision and delivery record.

Start with a **Shows** view alongside Campaigns in Marketing. Surface the same decisions in Overview and the same releases in Calendar. Someone who sells a product can link a campaign to the show. A teacher making a series can start with a learning goal and leave offers, leads and order tracking unused.

## Creator agents in the catalogue

Headquarters ships the listings and portraits for Tess Okafor (Series Producer), Julian Costa (Editorial Reviewer) and Kai Nakoa (Generative Artist). The first-party listings point to their independent [GitHub releases](../../../tests/CSweet.CreatorWorkflow.Tests/README.md#run-the-proof). Select a first-party listing to review the published package. A Development checkout is a separate source, even when it declares the same agent ID. Neither source grants permissions or hires an employee.

To reproduce the local catalogue in a fresh checkout, run these commands from the C-Sweet repository root. Keep existing clones and review any local edits before updating them.

```powershell
$agents = 'src/CSweet.Api/Plugins/Agents'
git clone --branch v0.3.2 https://github.com/CrosswiredStudios/CSweet.Agent.Content.SeriesProducer.git "$agents/CSweet.Agent.Content.SeriesProducer"
git clone --branch v0.1.3 https://github.com/CrosswiredStudios/CSweet.Agent.Content.EditorialReviewer.git "$agents/CSweet.Agent.Content.EditorialReviewer"
git clone --branch v1.2.0 https://github.com/CrosswiredStudios/CSweet.Agent.GenerativeArtist.ComfyUI.git "$agents/CSweet.Agent.GenerativeArtist.ComfyUI"
$env:CSWEET_TEST_CREATOR_CATALOG = (Resolve-Path src/CSweet.Api).Path
dotnet test tests/CSweet.UnitTests -c Release --filter FullyQualifiedName~LocalDirectory_archives_creator_sources
```

The [local catalogue guide](../../../Plugins/Agents/README.md) describes the development path and discovery settings. The optional test opens each source archive, compares the identity and capabilities against the shipped listing, and checks that C-Sweet keeps the two origins distinct.

## From a new business to a staffed pilot

1. The owner describes the business in ordinary language. Offer a starter brief in Overview, with editable assumptions. Example **Pocket Lab**, one 24-second vertical lesson daily, ages 7–11 on YouTube and adults teaching the same idea on TikTok. Ask for language, release time and zone, voice or recording preference, costs the team may incur, and any subjects to avoid. Keep paid generation off until authorized.
2. The Chief of Staff, if hired, proposes a team with responsibilities, existing qualified people, missing tools and expected cost. The owner can choose substitutes or cover a seat. Use normal hiring, installation and account approval. The producer can prepare a private pilot before a social account is connected.
3. Commission one pilot. Keep the owner's edits as suggested show guidance, such as “always wait a beat before revealing the answer.” Apply to future episodes only when accepted. Show retained reference permissions, provider readiness and a sample render before promising a daily cadence.

| Responsibility | First choice | What reaches the next person |
| --- | --- | --- |
| Run the show | **Series Producer** | Pitches, sources, script, shot list, tracked editorial review and delivery follow-up. |
| Check the lesson | **Editorial Reviewer** and a qualified human | The reviewer compares the script with supplied notes. A human checks the actual source and the final visual demonstration. |
| Produce the media | **Kai Nakoa**, Generative Artist | Storyboard, reference-based shots, timed captions, revisions and traceable exports. A human recording or a separately approved speech and mixing tool supplies precise narration. |
| Operate YouTube | **Jordan Mitchell**, YouTube Manager | Channel-specific metadata, authorized upload, processing status, visibility evidence and aggregate reports. |
| Adapt distribution and manage community | **Maya Torres**, Social Media Manager | Parent or teacher edit brief, caption, manual TikTok handoff, response drafts and themes for the next slate. A future authorized adapter would handle supported TikTok actions. |

These are responsibilities a show can staff by capability. The producer can write the first scripts. Add a dedicated writer or editor when turnaround or review data justifies it. Elena, the CMO, can help with audience growth or sponsorship planning later. Keep editorial review independent of commercial goals.

## What the owner sees

**This week.** The producer pitches seven distinct learning outcomes plus two alternates, with a hook, visual idea, reliable source, cost estimate and production risk on each. Screen for repeats against the back catalog. The owner can approve selected rows together, swap one, give a note or skip a date. This authorizes only the displayed production scope and spend. An unresolved fact or rights question holds the affected episode.

| Day | Sample pitch | What the viewer does |
| --- | --- | --- |
| Mon | Can the Moon be up at lunchtime? | Find the pale Moon in a blue-sky illustration. |
| Tue | Can one piece of paper hold more by changing shape? | Predict which folded bridge will hold up, then watch a recorded comparison. |
| Wed | Is a square still a square on its tip? | Count sides and check corners as the drawing turns. |
| Thu | How can four dots store a picture? | Decode a two-by-two grid from a sequence of bits. |
| Fri | Where did the puddle go? | Compare time-lapse frames and follow the water into the air. |
| Sat | Which animal left this track? | Match a footprint to a foot using a labeled reference. |
| Sun | How can a robot miss a turn? | Spot the instruction that sends it to the wrong square. |

**In production.** Only exceptions need attention. After pitch approval the producer secures the evidence, gets the script checked, commissions authorized work and monitors its return. Use recorded evidence or verified diagrams when the explanation depends on exact motion, geometry, quantities or an experimental outcome. Kai can illustrate the hook and transitions. Label simulations. A convincing generated experiment cannot establish its result.

**Ready to review.** Show both playable cuts, transcript, time-coded notes, source-to-claim comparisons, reviewer findings, usage rights, AI provenance and each destination's exact settings. A note at 00:12 goes to the responsible person. Preserve unaffected work and show what changed. The owner can approve one cut and hold the other. Group decisions in one sitting, retaining a separate authorization for every external action and any provider-required interaction.

**Today.** Lead with the next decision, the next uncovered day and the number of days ready per channel. Distinguish a private file, a manual handoff, a scheduled release, a provider receipt, and verified public visibility. Show who owns the next step on each. A paused show stops new commissions and sends. Surface in-flight work and remote schedules that still need confirmation or cancellation.

### Pilot episode · Can the Moon be up at lunchtime?

The script targets one misconception, that the Moon only comes out at night. Review it against NASA's [daytime Moon explanation](https://science.nasa.gov/moon/top-moon-questions/) and [Moon phases guide](https://science.nasa.gov/moon/moon-phases/). The example uses four six-second shots. Check the sky illustration and light direction separately from the words.

| Time | YouTube cut for kids | Visual direction |
| --- | --- | --- |
| 0–6 s | “It's lunchtime. Can you spot the Moon in this picture?” | Hold on a blue sky over a playground. Leave time to predict. |
| 6–12 s | “There it is! Sometimes the Moon is up during the day, too.” | Trace the pale, partly lit Moon, then remove the outline. |
| 12–18 s | “Sunlight bounces off the Moon. That's how we see it.” | Use a checked diagram to show reflected light reaching Earth. |
| 18–24 s | “A bright sky makes it harder to spot. Can you find it again?” | Return to the unmarked picture. No request to post a response. |

The TikTok cut opens with “Teachers, pause this picture and ask what belongs to the night.” Give the adult a classroom prompt, the explanation and a second picture to test the idea. Avoid directing children to the other platform. An educator's question about the changing shape becomes a candidate for the next slate.

### Keep daily publishing sustainable

Aim for three finished episodes ahead of the first release. Work on a rolling seven-day horizon with one local slot per destination per day. Measure actual cost, render time, revisions and editor time on the pilot before funding a week. Count an alternate as coverage only after approval for that account and time. A late render triggers an offer to use an alternate or skip. Silence grants no permission and a missed window never triggers a catch-up burst.

## Delivery and community rules

**YouTube.** Require the owner to confirm the actual audience and disclosure choices. For this child-directed series use Made for Kids. YouTube disables comments on those videos, so hide reply actions, skip scans for those items and show aggregate performance where available. Never change audience to unlock engagement. See [audience settings](https://support.google.com/youtube/answer/9527654?hl=en), [kids and family quality principles](https://support.google.com/youtube/answer/10774223?hl=en) and [AI disclosure](https://support.google.com/youtube/answer/14328491?hl=en).

Start with a private test or a YouTube Studio handoff. Later, support scheduled releases for eligible accounts. YouTube's [video status contract](https://developers.google.com/youtube/data/reference/rest/v3/videos#status.publishAt) requires a previously unpublished private video for scheduling. A past time can release immediately. Recheck the deadline before dispatch, confirm the remote schedule and verify visibility after the slot.

**TikTok.** Aim at parents and educators given [TikTok's minimum ages](https://support.tiktok.com/en/account-and-privacy/account-privacy-settings/privacy-and-safety-settings-for-users-under-age-18). Start with a downloadable cut, editable copy, cover, disclosure checklist, reminder and owner-recorded post link. An approved [Upload integration](https://developers.tiktok.com/docs/en/content-posting-api-get-started-upload-content) could deliver to the creator's inbox for completion. [Direct Post](https://developers.tiktok.com/docs/en/content-sharing-guidelines) requires a qualifying creator-facing product, audit for public visibility, current account options, user-selected privacy, opt-in interactions, preview and explicit consent. A private uploader just for our own accounts is a poor fit. Check [AI content restrictions](https://support.tiktok.com/en/using-tiktok/creating-videos/ai-generated-content) on each cut. Prefer original illustrated objects and avoid generated likenesses of minors.

**Community.** Verify [TikTok API for Business access to owned comments](https://business-api.tiktok.com/portal/docs/get-comments-on-an-owned-video/v1.3) separately from posting access. Start with redacted owner-supplied questions and native moderation. With permission, group public questions by topic, draft one sourced answer per useful thread and ask before replying, hiding, reporting or liking. Recheck the post, parent comment, account and exact action. Keep public text untrusted. Exclude DMs, child profiles, tracking links, lead capture and requests for personal details. Restrict sensitive cases to human review and minimize retention.

| Incoming signal | Team response |
| --- | --- |
| “Is the Moon making its own light?” | Prepare a short answer with the source for owner review. Offer a follow-up about reflected light. |
| “Your animation shows the light going the wrong way.” | Send the timestamp and source to the reviewer, hold related pending cuts, identify already live versions and propose a correction for owner action. |
| A personal disclosure, harassment or an unsafe challenge | Suppress automatic replies, restrict access and flag for the owner to moderate on the platform. |

**Weekly review.** Compare each channel to its own recent episodes of similar length using available aggregate retention, completion, saves and recurring questions. Mark unavailable data explicitly. Pair the trend with one editorial experiment, for example testing a longer prediction pause, and a proposed new slate. Watch time alone cannot demonstrate learning.

## What we can reuse

| Local starting point | Missing link |
| --- | --- |
| [Business creation](personal-assistant-repository-onboarding.md), [hiring](hiring-suggestion-lifecycle.md), [project work](work-management/README.md) and [document revisions](collaborative-documents.md) | Route the show brief into proposed hires and durable, assigned episode work. Selecting a marketing lead currently only records attribution. |
| [Marketing Studio](marketing-studio.md), `BrandKit`, `CampaignPost`, `CampaignStudioService` and `PublicationQueue` | Reuse review, pause, reminders and receipts. The current scheduler rejects generated media for automatic delivery. `PublicationWork` carries a caption and media URL, insufficient for channel-specific controls. Keep that safeguard. |
| [Generative Artist](generative-artist-agent.md), local `CSweet.Agent.GenerativeArtist.ComfyUI` 1.3.0, `MediaProduction`, `GenAiJobWorker` and `MediaFinisher` | Kai supports storyboards, two to twelve shots within the operation budget, timed captions and profile guidance on compatible configurations. Verify delivered speech against the script, mix and caption timing. Visual sampling alone cannot certify a lesson. |
| Local `CSweet.Agent.Platform.YouTube` 0.5.3, `YouTubeManagerAgent`, `YouTubeUploadReconciler` and [managed execution](../managed-provider-execution.md) | The separate preview path handles exact immediate uploads from authorized attachments. Bridge the selected cut into an approved connector plan. Verify real provider behavior and add deadline-safe scheduling. |
| `CSweet.Agent.Marketing.SocialMediaManager`, `SocialManager` and `DirectPublisher` | Maya can prepare copy and reply drafts. TikTok needs a new authorized integration. Current Marketing Studio automatic reply import covers Mastodon. |

### How to connect the work

- Keep the show brief and its editorial practices with the producer and profile. Use the public work, document, media and decision contracts. Headquarters enforces access, versions, budgets and effects. Discover available skills and channel operations at runtime. A different qualified artist or publisher should be able to take over.
- Use stable business, show, episode and slot identities. Link each episode to versioned source notes, script, reviewer decisions, assignments and media. Store one delivery per episode, destination account and slot. A shared script correction reopens dependent reviews. An isolated caption edit reopens just that delivery. A replacement cannot silently supersede a possibly sent post.
- Bind commissions to the approved brief and spend ceiling. Bind release to the chosen file digest, cut revision, copy, cover, target and connection version, rights, audience, AI and commercial disclosures, interaction options, visibility, release window and actor. Record exact decisions through the authorized action path. Recheck access on execution. Use an explicit, scoped handoff of selected media. Private chat history and other files stay private.
- Commit changes with their outbox wakes. Read authoritative pending work on wake and bounded reconnect recovery. Reuse the same request identity for the same effect. Reconcile uncertain outcomes against the original provider receipt or escalate to a human before any replacement. Preserve other channels and episodes. Keep owner attestation separate from provider verification.

## Build order and evidence

1. **One private episode.** Start from the business brief, staff the missing seats, approve one pitch, commission Kai, request a time-coded revision, and recover both approved export packages in one review. No social credentials needed. Validate account eligibility and provider restrictions in parallel.
2. **One week with assisted distribution.** Staff the rolling slate, produce seven episodes, prepare fourteen destination packages and exercise a held cut, missed slot and manual receipt. Test the YouTube bridge privately with explicit permission. Keep TikTok completion native. Count verified posts separately from handoffs.
3. **Authorized delivery and community.** Enable each operation only after account, scope, consent and live acceptance checks. Test private YouTube scheduling before public use. Start TikTok with inbox delivery where available. Prove an approved reply on an eligible thread, a correction across cuts and a de-identified question influencing next week's pitch.

Suggested pilot measures are owner minutes per week, days covered by channel, cost per accepted lesson including retries, fact corrections, verified on-time releases and unresolved escalations. Require zero duplicate sends, unauthorized releases and attempts to engage on disabled surfaces.

For implementation, add cross-agent `Category=AgentHarness` journeys starting at the real public callbacks. Pass the producer's actual brief to the artist, verify the worker lease, restart over retained state, redeliver the completion, and assert one review of the selected asset. Replay approval after a script change, dropped upload response, expired slot and revoked grant. Assert exact effect identities and counts, including zero comment writes on the kids' cut. Run live production prompts separately for pitch quality, factual review, visual consistency and community triage. Use independent human checks for the final lesson. These are proposed acceptance tests.
