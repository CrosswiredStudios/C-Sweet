// Each row holds seconds, artwork cue, on-screen copy, spoken line, then camera/action.
// Timing is cumulative. A new sheet begins every six shots.
const films = [
{
  id: 'A', opening: 2, title: 'Can you send me the link?', who: 'Mira  /  Blue Kiln Pottery', format: '92s  •  16:9  •  Launch film',
  heads: ['Mira knows how to teach pottery. Her first customer has a question she can’t answer yet.', 'Mira answers questions about her class. Her AI team handles the paperwork, the site and the invitation.', 'Follow the customer from the link to a seat at the table. Listen for the question Mira has been waiting for.'],
  sound: ['Carry the logo’s last note into the wheel and a phone buzz. Add a soft tap for each stool as Mira describes her class.', 'Paper rustle, camera shutter and the tap of a mug build the beat. Leave a breath before Mira rewrites the headline.', 'A checkout chime becomes the bell above the studio door. Drop the music for the lesson. Finish on two mug taps.'],
  note: ['Start with configured services. Keep setup off camera. Mira chooses the outcome and approves the team.', 'Show real work on a sample project before filming. Wyoming filing stays with Mira. External hosting and payments require setup.', 'Custom site concept and simulated payment. Show a confirmed provider test before filming. The student and booking are fictional.'],
  shots: [
    [4,'s1','Can you send me the link?', 'Customer · Where can I book your class?', 'Hold on the clay marks on Mira’s phone. The message lands beside her signature blue mug.'],
    [4,'p0','', 'Mira · I know how to teach someone to make a mug.', 'Close on her hands. The wall of a mug rises between her fingers in one confident motion.'],
    [5,'s3','Eight stools. Zero websites.', 'Mira · But building a website? Filing paperwork? I just want to teach.', 'Pull straight up to eight empty stools. The wheel coasts to a stop.'],
    [5,'s4','C-Sweet  /  Personal Assistant', 'Mira · So I told C-Sweet, “I want to teach Saturday workshops.”', 'Mira describes Blue Kiln in her own words. Her assistant turns that into a brief for her to review.'],
    [6,'cast chief','Evelyn  /  AI Chief of Staff', 'Evelyn · Tell me about Saturday. How many people can you teach at once?', 'Evelyn brings the plan back to one decision Mira knows how to make. Let the empty table linger behind her question.'],
    [6,'classbrief','', 'Mira · Eight per class. Ten and two. Sixty-five dollars, including clay.', 'Mira confirms the details. She reviews the proposed team and its access. Match each stool to a seat on the plan.'],
    [5,'cast affairs formation','Wyoming LLC  /  Filing checklist', 'Mira · I chose an LLC. My team checked Wyoming’s filing steps.', 'Simone and Theo prepare a checklist. Highlight the missing registered agent information. Cut to Mira reviewing the packet.'],
    [5,'p1','Mira reviews and files', 'Mira · They showed me what was missing. I filed with the state.', 'Match a draft to the owner’s next step on the state site. Cut ahead without showing private details or a seal of approval.'],
    [6,'shop','', 'Mira · Daniel built my website. Now students could see the class and pick a time.', 'Match the developer’s assigned work to the mobile preview. Show the actual mug, class price and booking button.'],
    [5,'cast dev qa','Eight seats. No ninth booking.', 'Mira · Priya even tried to book a ninth stool.', 'On the test site, show the full class refusing another booking. Mira approves the preview before the separate deployment.'],
    [5,'p2','One photo. Two invitations.', 'Mira · I sent one picture. My marketing team made a flyer and a post.', 'Follow her shot of the mug into two drafts, each with a route to the booking page.'],
    [4,'edit Throw your first vessel.|Make your first mug.','', 'Mira · I changed one line. Now it sounds like me.', 'Mira keeps the new headline. Show her approving the post and the flyer before either goes out.'],
    [5,'s7','We’d love to have you.', 'Mira · I wrote, “We’d love to have you.” We.', 'Mira replies to the original message with the class link. She smiles at that little word, then taps send.'],
    [5,'times','', 'Customer · Saturday at two. That works.', 'Match her thumb to the customer’s. Open Blue Kiln on the customer’s phone and select the afternoon session.'],
    [4,'pay','', 'Customer · Sixty-five, clay included. Perfect.', 'Follow the customer to the payment provider’s hosted checkout. Show the total and a test payment only.'],
    [5,'paid','', 'Mira · She got her confirmation. I got a name for that stool.', 'Only after payment succeeds, match one confirmation to one entry on the studio roster. Cut to the blue door opening.'],
    [6,'p6','Saturday  /  2 PM', 'Student · How do I make the handle?  /  Mira · Oh, that I can show you.', 'Hold their hands and the lopsided handle in the same shot. Mira helps her student find the right curve.'],
    [5,'wink','From “I” to “we.”', 'VO · You know your craft. Build your AI team with C-Sweet.', 'Match the mug handle to the C. Let the coral eye wink after the voiceover, then hold on the original mark.']
  ]
},
{
  id: 'B', title: 'I chose an LLC. Now what?', who: 'Mira  /  Wyoming', format: '36s  •  9:16  •  Business setup',
  heads: ['The team catches a gap before Mira files. She sees exactly what to check and where to go next.'],
  sound: ['Match a clay stamp to the click of a checklist. End on the calendar chime and the studio door opening.'],
  note: ['Use the Wyoming Secretary of State’s LLC materials. No real filing, identity, payment or agency acceptance on camera.'],
  shots: [
    [5,'s0','Blue Kiln Pottery LLC?', 'Mira · I’d picked a name and an LLC. What did Wyoming need from me?', 'Start on the studio window. Hold the proposed name, then reveal Mira at her wheel.'],
    [6,'paper Business Affairs|Wyoming LLC|Prepare formation packet','', 'Mira · I told my C-Sweet team where I was opening.', 'Record the chosen state and structure. Open a formation record. Mira checks the details to share.'],
    [6,'cast affairs formation','Who’s your registered agent?', 'Mira · Simone and Theo spotted something I’d missed.', 'Show a specialist checking the formation packet. Pause on the open question about the registered agent.'],
    [7,'paper State checklist|Articles of Organization|Registered agent · Consent','', 'Mira · They pointed me to the state instructions. I checked the consent and address.', 'Open the Wyoming source. Mira checks the state form against the draft and confirms the missing information.'],
    [6,'p1','Your review. Your signature.', 'Mira · I reviewed the draft, then signed and filed with Wyoming myself.', 'Show the filing guide beside the state portal. Cut before any real submission. The owner saves her own receipt.'],
    [6,'date Annual report review|9 AM','', 'Mira · I put the next review on my calendar. Back to the wheel.', 'Set a reminder from the annual report record. Show the generic calendar title, then the C-Sweet mark.']
  ]
},
{
  id: 'C', title: 'One mug. Two invitations.', who: 'Mira  /  Local marketing', format: '36s  •  9:16  •  First campaign',
  heads: ['Mira knows her students. The team turns that knowledge into an invitation and follows it to a booking.'],
  sound: ['A camera shutter starts the beat. Echo it with a tape dispenser, a phone tap and the studio bell.'],
  note: ['Use test accounts and an illustrative order. Carry the source through the custom checkout or record the order manually.'],
  shots: [
    [5,'p2','Who’s it for?', 'Mira · People who’ve always wanted to try pottery, but feel nervous.', 'Mira sends the mug photo and one sentence about her students to her C-Sweet marketing team.'],
    [6,'paper Campaign|8 first-timers|Saturday · 2 PM · $0 ads','', 'Mira · Fill the afternoon class. Keep it friendly. No paid ads.', 'Open Brand and Campaign. Save the audience, voice, goal and budget. Send the brief to Elena.'],
    [6,'cast cmo social','Make your first mug.', 'Mira · Elena wrote the invitation. Maya made it work on a phone.', 'Compare a private draft with Mira’s wording. Keep the beginner-friendly headline and the approved image.'],
    [7,'split CAFE|SOCIAL','One link per source', 'Mira · I picked the photo, checked the post and gave them the go-ahead.', 'Download a cafe QR. Review the social account, link, image rights and posting time before scheduling.'],
    [6,'p3','Scan. Pick a class.', 'Mira · Someone spotted the flyer over coffee and booked the two o’clock class.', 'Follow the cafe QR to the offer, then the studio booking site. Match a confirmed sample order back to its source.'],
    [6,'paper Results|Cafe flyer|1 order · $65 revenue','', 'Mira · Now I know where to put the next flyer.', 'Highlight one attributed order, separate from visits. End on Mira leaving another flyer and the C-Sweet mark.']
  ]
},
{
  id: 'W', title: 'Who built the booking site?', who: 'Mira  /  Website and payments', format: '36s  •  16:9  •  Behind the scenes',
  heads: ['“I have eight stools” becomes a rule the website can enforce. Mira never has to write that rule in code.'],
  sound: ['Eight soft wooden knocks. On the ninth, cut to silence. Let the doorbell ring as the student arrives.'],
  note: ['Proposed custom site, external host and payment provider. Verify the build and sandbox checkout before claiming delivery.'],
  shots: [
    [5,'s3','What if nine people book?', 'Mira · I only own eight stools. What happens to person nine?', 'Match eight circles around the table to eight available places. Show this as Mira’s question to her team.'],
    [6,'cast pm dev qa','Maya plans. Daniel builds. Priya tests.', 'Mira · My C-Sweet team turned eight stools into a plan for the website.', 'Open the approved brief and trace a real assignment into the developer’s work branch.'],
    [6,'shop','', 'Mira · Daniel built the page around my mug and my two Saturday classes.', 'Match a reviewed website change to a phone preview. Mira confirms the times, price and photo.'],
    [6,'pay','', 'Mira · I connected my payment account. Daniel wired up checkout.', 'Show the provider’s setup separately, then a hosted test checkout. A canceled test must leave the seat available.'],
    [7,'full','', 'Mira · Priya booked the last spot. The next person got the other time.', 'Verify the last seat is sold once. A fresh visit shows the afternoon class full. Mira reviews the result before deployment.'],
    [6,'p5','Build your web team in C-Sweet.', 'Mira · She found us, booked and paid. I got to teach.', 'After a separate test deployment, follow a confirmed student through the blue door. End on the brand mark.']
  ]
},
{
  id: 'D', title: 'What was the $86 for?', who: 'Luis  /  Shop owner', format: '36s  •  9:16  •  Finance',
  heads: ['A bike mechanic follows one unfamiliar charge from his cash report to a tax-prep question he can answer.'],
  sound: ['Use a freewheel ticking under the search. Replace it with one clean gear change when the receipt matches.'],
  note: ['Fictional US shop and bank activity. A connected business feed needs a provider. Show draft workpapers only.'],
  shots: [
    [4,'f0','What was the $86 for?', 'Luis · Eighty-six dollars. What did I buy?', 'A wheel spins into the transaction amount. Stop hard on the number.'],
    [6,'cast cfo','Priya  /  AI finance chief', 'Luis · I gave Priya read access to just my shop account.', 'Open Accounts & access. Choose one synthetic business account for the appointed CFO. Hold the unchecked second account.'],
    [6,'paper Cash movement|−$86.00|Cycle Supply   /   May 8','', 'Luis · Her cash report took me straight to the week I needed.', 'Cut from the report period to Transactions. Match date, amount and supplier in the same currency.'],
    [6,'f1','Two pedals. One receipt.', 'Luis · Pedals for the shop bike. I attached the receipt and flagged it.', 'Match the printed sum to the entry. Add a note and a review flag. Keep the bank line intact.'],
    [8,'cast tax','Tax prep  /  Draft for review', 'Luis · I shared the report with Elena. She helped me list what I still needed for my preparer.', 'Save a company draft. Grant document access and check the year and recipient. Send its reference for a private review.'],
    [6,'f2','Get organized with C-Sweet.', 'Luis · I’ve got a draft to review. My preparer and I handle the filing.', 'Return to the counter. Luis sets the workpapers beside the receipt. End on his bike bell and the mark.']
  ]
},
{
  id: 'E', title: 'The unplugged session', who: 'Zee  /  Independent producer', format: '36s  •  16:9  •  Self-hosting demo',
  heads: ['Zee has unreleased music and a release plan to write. Can her team work with the internet disconnected?'],
  sound: ['Cut the backing track at the cable click. Rebuild it from a desk tap, a pencil and the studio’s room tone.'],
  note: ['Require a continuous offline take with local inference and saved work. Keep the local network up. No public posting.'],
  shots: [
    [4,'f3','Can the team work offline?', 'Zee · This track isn’t out yet.', 'Pan past the studio glass to a blank release plan. The audio never enters the demo.'],
    [7,'stack Office|Headquarters|Local model','You can self-host C-Sweet.', 'Zee · We run C-Sweet here, with a local model and our own storage.', 'Trace Headquarters and data, then Office and the model. Start after provisioning the agents, dependencies and services.'],
    [6,'f4','Internet off. Local network on.', 'Zee · Everything this job needs is here. Let’s unplug.', 'Pull the internet uplink. Keep the local switch connected. Show the disconnected status and clock in one uncut view.'],
    [7,'ticket Communications|Plan a listening party|Text brief only','', 'Zee · Give me a launch checklist for a listening party. Just use these notes.', 'Send the new brief after disconnecting. Keep the local provider visible alongside the arriving response.'],
    [7,'check Confirm guest list|Check speakers|Print lyric sheets','', 'Zee · There’s our plan. We can send invitations when we reconnect.', 'Save the reviewed text in Documents. Reopen the revision with internet still off. No external service lights up.'],
    [5,'f5','Run locally with C-Sweet.', 'VO · When everything this job needs runs locally, no internet required.', 'Hold the brand mark. Add “Setup required. Online services still need a connection.” Keep it legible.']
  ]
},
{
  id: 'F', title: 'Just the shop account', who: 'Luis  /  Trust and permissions', format: '36s  •  16:9  •  Security demo',
  heads: ['Luis gives his AI finance chief a narrow permission, uses it, then takes it away. Watch the next request.'],
  sound: ['Two identical switch clicks bookend a small bass pulse. Leave silence after the denied read.'],
  note: ['Use an isolated demo with synthetic accounts. Demonstrate a fresh request, never deletion of prior reports.'],
  shots: [
    [5,'f1','What can my AI team see?', 'Luis · Who gets to see my bank activity?', 'Start on the receipt from film D. Pull back to the access decision that made the report possible.'],
    [6,'accounts','', 'Luis · I choose the shop account. The other one stays off the list.', 'In the business account selection, give the designated CFO read access to Shop only. Save the grant.'],
    [7,'stack Headquarters|Broker|Office VM','Hardware isolation', 'VO · C-Sweet Office runs agent code in a separate, hardware-isolated virtual machine.', 'Replace the desk with a simple diagram. Show no direct route from the guest to the bank or company database.'],
    [6,'ticket Access check|Read shop activity|Approved scope only','', 'VO · C-Sweet checks each request. The agent never gets Luis’s bank login.', 'Trace the approved read to Headquarters. Show only the selected posted activity arriving in the report.'],
    [6,'denied','Access revoked', 'Luis · Now I remove access. Same question. No fresh bank data.', 'Clear the saved selection. Request a new read and hold the real refusal. Match it to a redacted diagnostic record.'],
    [6,'end','Give access. Take it back.', 'VO · Review your team’s permissions in C-Sweet. Earlier reports still exist.', 'Keep the earlier report visibly separate from the denied read. Finish on the preview address.']
  ]
},
{
  id: 'G', title: 'Where do I park?', who: 'Mira  /  Growing an existing website', format: '36s  •  16:9  •  Product walkthrough',
  heads: ['Months later, Mira has a website and the same question in her inbox every week. Her team can fix that.'],
  sound: ['Repeat the same message ping three times. Turn it into the downbeat as the work changes hands.'],
  note: ['Use a sample website and repository. A reviewed code change still needs a separate deployment to reach visitors.'],
  shots: [
    [4,'s2','Where do I park?', 'Mira · Third time this week.', 'Stack three customer questions over the same phone. Freeze on the parking question.'],
    [6,'paper Existing business|Blue Kiln website|Review the project brief','', 'Mira · We brought our existing site into C-Sweet.', 'Cut back to onboarding. Select the authorized codebase and confirm its brief. Return to today’s project.'],
    [7,'cast pm dev qa','One change. Three owners.', 'Mira · I asked for directions people could find on a phone. Maya wrote the brief.', 'Track the request through product, development and QA. Land on the assigned work card in the sprint.'],
    [6,'diff','', 'Mira · Daniel put the parking note right under the address.', 'Open the proposed change. Highlight the new sentence in the work branch, then the small-screen preview.'],
    [7,'ticket Review|Check mobile layout|Priya Shah  /  QA','', 'Mira · Priya checked that version. I reviewed the change before we merged it.', 'Match QA to the same revision. Use a project with owner approval enabled. Keep deployment as a separate step.'],
    [6,'site','', 'Mira · Now the answer’s there before they ask. Bring your website to C-Sweet.', 'After a separate test deployment, zoom into the phone view. Cut from the blue door on the site to the real studio.']
  ]
},
{
  id: 'H', title: 'Can the frog jump twice?', who: 'Ken  /  Indie studio and creator', format: '36s  •  9:16  •  Creator series',
  heads: ['A viewer’s question becomes a small game milestone, then the subject of Ken’s next development video.'],
  sound: ['Use the wind-up key as a metronome. Play one plucked note on the first jump and a higher note on the second.'],
  note: ['Illustrative game concept. Verify a real build before showing play. Channel reads and edits require a connected account.'],
  shots: [
    [5,'f6','“Can the frog jump twice?”', 'Ken · Best comment on my devlog all week.', 'Push in on a fictional viewer question. Match the circular avatar to the toy’s winding key.'],
    [5,'f7','One jump. Then one more.', 'Ken · I took that idea to my C-Sweet team.', 'Sketch the second arc. Ken shares the idea as a brief with his game leadership team.'],
    [7,'cast creative producer artist','A tiny sprint', 'Ken · Creative worked out the feel. Production lined up art, sound and code.', 'Follow one approved design into sprint planning. Isolate the change to the second jump and its sound cue.'],
    [7,'cast engineer gameqa','One press in midair', 'Ken · The test was simple. Two jumps, yes. Three, no.', 'Show the assigned engineering task and QA evidence. Hold the second arc, then demonstrate the limit in a verified build.'],
    [6,'cast youtube','The frog jumps twice!', 'Ken · My YouTube manager drafted a new title. I checked it.', 'Ken records his own update. For an existing test video, compare the proposed title to the current one before approval.'],
    [6,'f8','Build your studio in C-Sweet.', 'Ken · And that’s how a comment became our next episode.', 'Show Ken holding the controller. The second pluck becomes the C-Sweet sign-off. No simulated upload or view counts.']
  ]
},
{
  id: 'I', title: 'What does the software cost?', who: 'Founder montage  /  Open source', format: '30s  •  16:9  •  Launch companion',
  heads: ['Separate what founders can freely use from the hardware, models and services they choose to run.'],
  sound: ['Sample a wheel, a freewheel and a tape reel. Let each founder add one sound to a three-part loop.'],
  note: ['Use named Apache-2.0 components until the full bundle has cleared review. See the alternate launch card on the last page.'],
  shots: [
    [4,'s0','What’s free?', 'Mira · Before I start, what’s free?', 'Turn the pottery wheel into a spinning source-code reel. Hold the question on a clean patch of light.'],
    [6,'license Office|Apache 2.0','', 'VO · C-Sweet Office is open source and free to use.', 'Show the Office repository and its license. Trace the name back to the machine that runs agent work.'],
    [5,'license Memory|Apache 2.0','', 'VO · So is C-Sweet Memory. Read the code. Make it yours.', 'Turn the page to Memory’s own license, then its source. Keep the component name beside the claim throughout.'],
    [5,'f3','Your hardware. Your model.', 'Zee · We run our model in the studio.', 'Match the source-code reel to studio equipment. Indicate local inference without implying zero operating costs.'],
    [5,'paper Your choices|Hosting · bank feed|Check provider fees','', 'Luis · I check the price before I connect a service.', 'Cut to the shop. Separate optional subscriptions and infrastructure from software terms. Show no invented prices.'],
    [5,'end CSweet.Office','Explore the source.', 'VO · Check each package’s terms. Start with C-Sweet Office.', 'Use the Office repository address. End on the two ceramic taps, then loop back to the wheel.']
  ]
}
];

const loops = [
  ['A01','Got a link?', '0–2s  Incoming question.','2–5s  Match the mug to A09’s site.','5–7s  Hold the reply, then match-cut to the mug.'],
  ['W05','The eighth stool', '0–2s  Eight stools around the table.','2–5s  The afternoon session fills.','5–7s  Circle the open time, then cut to a stool.'],
  ['C04','From flyer to booking', '0–2s  Match the blue mugs.','2–5s  Follow a scan to C06’s sample order.','5–7s  Fold the receipt back into the flyer.'],
  ['D04','Found the receipt', '0–2s  Land on the $86 posting.','2–5s  Match it to the two pedals.','5–6s  A receipt curl wipes to the amount.'],
  ['E03','Offline rehearsal', '0–2s  Internet off, LAN on.','2–6s  Open the local plan from E05.','6–8s  Keep “All services local” as the plug returns.'],
  ['F05','Permission revoked', '0–2s  Frame the saved scope.','2–5s  Revoke, then show a fresh read denied.','5–7s  Cut through the logo. Never imply automatic regrant.']
];
