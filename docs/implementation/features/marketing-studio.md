# Marketing studio

## Finding work

`MarketingStudio` fills the available business workspace. `StudioHome` offers a goal planner before the first campaign is saved. With saved campaigns it shows the selected plan, upcoming posts and reminders across campaigns, combined results, and available marketing teammates. The illustration is decorative when no campaign image is available. Counts and recommendations come from the current business.

Use **Campaigns** to compare plans and **Content** to switch between the editor, review queue and media library. **Calendar** shows all campaigns in the business time zone. **Results** is scoped to the working campaign. **More** opens the inbox, research, brand kit, publishing controls and the emergency pause action. Existing campaign and view links still work.

## A first campaign

1. Open Marketing for the business as its owner or human CEO. Choose **Brand kit** on the overview or open **More → Brand kit**. The starting kit uses the business profile. Add examples of the right voice, approved statements and anything to avoid.
2. Choose a goal and add your own description or use an example. **Create draft** opens the editor. Set a date, customer target and budget. A zero budget works. Choose any available colleague or lead it yourself. Open **Team**, select a teammate and choose **Draft a plan**. Review the context before sending. Only **Save plan** records the plan.
3. Use Compare and use on a teammate’s reply. Choose the field, check the current text and edit the suggestion. Use in editor changes the local draft. Save plan records it. Changes to a saved plan hold outstanding deliveries for another review.
4. Prepare the copy under Content. Use **Content → Media** to open a private conversation with a colleague, attach an example or request changes from a capable artist. The media library supports more detailed revisions. Send the request explicitly. Media generation depends on the selected colleague, their available tools and the configured model. A caption rewrite only produces text.
5. Choose a destination. **More → Publishing controls** opens the installed publisher’s account setup. Refresh accounts after connecting. For offline ads or unsupported publishing, choose a channel and use Remind me to post in Review. No social account is required for this route.
6. Save a draft or send it to review. Confirm the exact account, copy, media, time and rights before scheduling. Stop a pending delivery to reschedule it. A provider receipt means the network accepted the request. Check visibility before marking a publication verified. Check the account before replacing any unconfirmed delivery.
7. Create a separate source in Results for each channel or test variant. Add the link to a post or download a QR image for print. With no public server, give the source a promo code and record orders manually. Record completed costs in Research. Release unused reservations.
8. Check the weekly reminder, open questions and any held posts. Use the customer and revenue figures to decide which ideas merit another test. Public searches in Research send just the phrase when the owner presses Send. The search requires a teammate with research access.

## Product photography and social layouts

In **Content**, choose **Create product images**. `ProductStudio` lists artists that have
the approved `generative-art.product-photo.v1` capability. Deploy the API, UI, worker
and agent host together. Install or update the artist through Installed Agents. Kai
1.7.0 needs local image editing enabled. Opening the private workspace retrieves the
recent direct conversation, including photos from other campaigns with that artist.
Nothing is sent to the artist until you confirm the brief.

1. Upload a photo or select one from the conversation. **Keep original** fits or crops
   the source locally. **Style a scene** uses one local reference edit for the entire
   set. You can insert brand style explicitly. Check for changed labels, proportions
   and product details after generation.
2. Select feed (1080 x 1350), square (1080 x 1080), story (1080 x 1920) or landscape
   (1920 x 1080). Adjust the crop separately for each. The first selected format in
   display order determines the styled scene framing. Safe area guides are approximate.
   The preview shows the source photo until the new scene is available.
3. Optional headlines and calls to action use a separate title band. To reuse a scene
   with different copy, create a clean image first, then **Use as reference** and
   **Keep original**. Text on an existing PNG is part of the image.
4. Review the photo, placements and exact message. `ProductPhotoBrief` carries campaign
   and saved post IDs for grouping. The chat attachment supplies the authorized source.
   The request excludes budget, caption, inbox and unselected brand fields.
5. Compare the results with the original. **Use in post** replaces one media selection
   in the editor and leaves the caption in place. Use **Undo change** before navigating
   away or saving. You can save a media-only draft. Add a caption before review or
   scheduling. Generated files still require disclosure and manual publication.

Unsent controls are local to the open editor. After reconnect, `ProductStudio.Refresh`
reads the last 60 messages and recent scoped library requests. Only succeeded jobs
matching the message, conversation and output dimensions supply candidates. Requests
made before a post was saved are visible within that campaign. Older files remain
available in the conversation. Reopening the editor never sends a new request.

### Product studio verification

Run `MarketingCollaborationTests`, `CampaignStudioTests` and `MediaFinisherTests` plus
the artist's `Category=AgentHarness` tests. For the optional cross-repository test,
set `KAI_PHOTO_PROOF` to an isolated absolute directory. Run
`ProductPhotoRequiresReviewAndRecoversOnlyTheMatchingJob` to capture the UI brief,
then the artist's product harness to consume it and emit the two production plans.
Place the reference and a locally rendered scene in that directory as `original.png`
and `styled-source.png`. Run `ProductPhotoFinishesFourRealLayoutsFromOneArtistPlan`
to verify all eight files using the production finisher.

## Commercials and video storyboards

In a saved campaign, open **Content** and choose **Create commercial**. Install an
artist that provides `generative-art.commercial.v1` and approve its updated capabilities.
Kai 1.8.0 uses local video editing. Each campaign keeps one board per artist. Opening
the workspace reads that direct conversation. The first selected photo fills all
shots. Select a shot and another image to change only that reference.

* **Plan** two to four shots, each lasting two to ten seconds. Drag the time slider
  or play the stills to review pacing before rendering. Set direction for each moving
  shot and use a still as the final product card. Script notes stay in Marketing.
* **Save and approve** the storyboard, then review and send one shot at a time.
  Motion uses one local image-to-video render. Still shots hold the photo without a
  generative pass. Confirm labels, color and motion before accepting a clip.
* **Revise** by selecting a shot and reviewing a replacement. Rejecting a replacement
  keeps the earlier accepted clip. A new reference, duration or motion invalidates only
  the changed shot. A new aspect ratio requires a full set. Timing and caption changes
  require a fresh assembly. Reapprove after saving changes.
* **Assemble** after accepting every shot. The brief includes ordered clips and
  on-screen copy. Assembly produces a silent 24 fps H.264 MP4 with straight cuts in
  landscape (1280 x 720), portrait (720 x 1280) or square (1080 x 1080). No audio
  rights are assumed. Review the cut, then choose **Use in post**. Publishing is
  separate. The last approved cut stays available when a draft changes.

### Recovery and verification

`CampaignStudioService.Commercial` uses campaign revision checks to reserve a single
pending request per artist. `CommercialStudio.Send` uses the saved request ID as the
message idempotency key. After an interrupted send, reopen the same workspace and
refresh status. If still ready to send, resend the same request. `Progress` verifies
the private room, sender, brief, attachment set, artist installation, job and output
dimensions and duration before enabling acceptance. Refresh never resubmits a job.
The latest 60 review decisions with clips are retained along with current selections.
Unsent local edits require **Save storyboard** before leaving the panel.

Run the `Commercial` tests in `CampaignStudioTests`, `MarketingCollaborationTests`
and Kai's `MediaJourneyTests`. For local media verification use an isolated directory
in `KAI_COMMERCIAL_PROOF`. Run the UI test first to write `studio.txt`, then Kai's
harness to consume it and export shot and assembly plans. Provide `product.png`
and the three five-second H3 renders named `subtle-render.mp4`, `balanced-render.mp4`
and `dynamic-render.mp4`. `CommercialFinishesRealShotsAndReplacesOnlyTheMiddleClip`
finishes the sources and verifies both 15-second cuts.

## Approvals, spend and privacy

`MarketingStudio` provides a single owner workspace. The first authorized human who saves becomes the owner. Conversation membership governs private files. Teammates get only the context and files the owner sends or an approved, currently due publication. Selecting a lead is an attribution choice. Assign actual work by messaging the responsible person. Realtime events invalidate views. Concurrent changes to an edited item require a reload, so copy unsaved text first.

Advice permits planning. Draft adds private content. Review requires individual approvals. Managed adds owner approval of a specific batch within network, expiry and daily post limits. Budget adds capped internal reservations. Neither recording a cost nor reserving money makes a purchase. After saving permissions, use the studio for publication. The updated publishing agent holds standalone chat deliveries for review. Pause also suspends public offer pages and order imports. Requests already in flight may finish. Resume restores active links and requires fresh publication decisions. Disable an individual link to retire it permanently.

Open **Team** from any view or **Refine with team** in an editor. The panel can be closed without losing an unsent message. `StudioTeam` suggests the selected lead, publishers and people with related skills. An owner can choose any available teammate. Opening the panel never sends a message. **Shorten caption** stages a request about the selected review post or local draft. **Revise selected media** stages a reference only when the file belongs to that private chat. Check the attachment and enter the requested changes before sending. **Undo change** reverses the last suggestion applied to the editor before saving or leaving the view.

`StudioChat` supplies campaign context, comparison controls and media actions to the [shared module agent panel](../native-communications-hub.md#shared-module-agent-panel). Deploy the API and UI together so `CampaignStudioService.GetAsync` supplies `MarketingSnapshot.MemberId` for participant verification. Opening a private chat shows the ten most recent direct messages with that colleague, which can span campaigns. Changing campaigns or colleagues clears the local message and staged files. Use **Open direct conversation** for the full history.

The six specialist starting points concern editorial planning, SEO, growth measurement, media buying, email drafts and community responses. They work with existing qualified people. They do not require installing six other agents. Contact details and order evidence are excluded from automatically shared metrics. Review any pasted text or imported message before sharing. An opt-in lead is a request for follow-up, with no automatic email subscription. Delete contact removes that record and its contribution to the lead count.

## Public access and store setup

`MarketingEndpoints` exposes an authenticated organization API at `/api/core/organizations/{org}/marketing`. Set `CSweet:PluginConnections:PublicBaseUrl` to the public HTTPS base address routed to the API for offers, QR codes and media delivery. Keep the server’s data protection keys persistent for encrypted contacts. The public routes need to be reachable without a login. Private draft review and manual attribution can operate without publishing a site. No intermediary scheduling account is required. Network access, hosting, inference, production and placements may cost money.

`CampaignStudioService.Visit` counts page loads and outbound clicks separately. Links append `utm_source`, `utm_campaign` (the link ID) and `utm_content` (the variant). Carry the link ID through checkout. Choose one matching source per order. Use the store’s server to post JSON to `/campaigns/orders/{linkId}` with `X-Campaign-Key` from Results. Rotating a key replaces it immediately. Keep it on the server. A sample request body follows.

```json
{"order":"invoice-1042","revenue":45.00,"newCustomer":true,"evidence":"POS receipt 1042"}
```

A successful import returns 204. Order references are unique across the business after trimming and uppercasing. Only set `newCustomer` for a first purchase. Visits may include repeats or link previews. Return on spend is attributed revenue divided by recorded spend. Cost per customer uses first purchases. Neither number estimates incremental sales or profit.

## Execution and upgrade

`CampaignStudioService.ChangeAsync`, `Broker` and `Review` share optimistic revisions in `CampaignWorkspace`. An approved delivery and its outbox wake are committed together. A publisher declares `platform.publication.queue.v1` and subscribes to `com.csweet.publication.changed.v1`. It reads pending work on wake or attention review, claims a single current job and reports a receipt with the matching claim. Wake payloads have no authority. Changed permissions, expired approval windows, invalid files or changed account versions prevent delivery. A lost response after a send is unconfirmed and requires verification. A private manual reminder does not create a network job.

The social publisher handles direct service connections. Supported account types and formats vary. Use manual reminders for disclosure-sensitive generated media and unsupported formats. The current automated reply import covers public Mastodon replies on an accepted post. Other inbox items can be entered manually. Draft responses stay private until a human acts on the originating service. Placement comparison, email drafts and competitor notes do not buy ads, broadcast mail or continuously crawl websites.

Apply `20261212180500_CampaignStudio` through the normal database migration process. Upgrade Headquarters and AgentHost before approving new agent grants. Publish the verified agent releases through the usual process and update via Installed Agents. Do not replace running packages or stored approvals. The Debug instance is started by the owner in Visual Studio.

## Verification for Chief Marketing Officer 0.2.0 and Social Media Manager 0.3.0

The focused C-Sweet Release run passed 215 cases, including the studio tests, all eleven views, the model snapshot and the dashboard regressions. The event dispatcher case requiring `CSWEET_EVENT_DELIVERY_TEST_DATABASE` was skipped. `MarketingCollaborationTests.PrivateConversationStreamsAndOnlySelectedCopyAndMediaEnterTheDraft` exercised the Razor buttons, a simulated Communications stream and a media attachment. The test verified that selecting a response leaves the original unchanged until the owner applies it, and that a subsequent revision references the selected asset.

The AgentHarness suites passed 26 CMO cases with the optional artist assembly and 56 social cases with the optional coordinator assembly. Each suite skipped one live model test. Agent decisions were scripted and network responses simulated. The production agent bundles have no dependency on those test assemblies.

| AgentTestHost scenario | Cases passed | Observed result |
| --- | ---: | --- |
| `StudioRevisionReturnsPrivateDraftWithoutSchedulingOrDelegation` | 2 | Both agents returned a private revision without external action. |
| `StudioWakeRechecksClaimAndPublishesOnceAcrossRestart` | 1 | Duplicate notifications and a new host produced one simulated write and one receipt. |
| `StudioPolicyBlocksChatApprovalOutsideReview` | 1 | A disallowed chat approval was held before upload or submission. |
| `Actual_CMO_launch_becomes_one_private_CEO_review_across_restart` | 1 | The social team received the CMO’s actual instruction and prepared one private review. |
| `Actual_marketing_brief_reaches_artist_once_across_restart` | 1 | The real marketing brief reached the artist once over retained state. |
