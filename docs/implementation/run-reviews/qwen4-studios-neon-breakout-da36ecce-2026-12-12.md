# Qwen4 Studios · Neon Breakout hiring

December 12, 2026 · [Observation ledger](qwen4-studios-neon-breakout-da36ecce-2026-12-12.events.json)

This focused incident review covers organization `da36ecce-3668-4c85-9790-365a1106b74c`
and project `27fe46a1-888b-45dc-8f59-4fc57d97423a`. Installed versions, inference settings,
creation time and pitch approval time were unavailable. The immediate need was an engineer
for a Chromium playfield and a playable core loop. No delivery or sprint result was verified.

## Owner intervention and company response

The owner reported a GitHub limit, an ineffective retry and an unavailable request when
choosing Adrian. The exact failed response was no longer visible. The owner requested a
staffing correction before inspection. At approximately 9:41 a.m. Pacific the Overview
listed the correction under Gabriel Reyes. The hiring history showed an engineer in
revision 3, a subsequent QA change in revision 4 and an approved replacement in revision 5.
At approximately 9:51 a.m. Evelyn Brooks had recommended Adrian Silva for one open position.
At 9:54 a.m. the active org chart showed Adrian Silva once as Video Game Engineer and
Overview showed zero pending items. The observer submitted no correction or hiring action.
The replacement and hire appeared independently of the source changes.

## Prevention and verification

The old Marketplace lookup required the originating request to stay Approved, even after
an unrelated addition superseded it. The original error response was unavailable, so the
connection to this run remains an inference. The hiring worker separately enforces GitHub's
retry time. A second potential gap occurs when a correction cancels an opening and a later
approval retains the role without increasing planned headcount.

`HiringService.ResolveHiringApprovalAsync` and `ResourceChangeService.RestoreCorrectedVacancy`
cover these cases. Isolated callback tests observed one fulfillment on replay for equivalent
plans and one new recommendation for an approved correction. No stored company work was
edited by the observer. The identity of the person who confirmed the hire was unverified.

## Post-hire delivery coverage

Evelyn's 9:45 a.m. replacement recommendation retained the project but omitted the
approved request, role key and team. The 9:52 a.m. fulfillment for Adrian carried the
same omissions. Gabriel's 10:01 a.m. roster read returned revision 5 with five members,
excluding Adrian. Production Sprint 1 remained planned with four unassigned items.
The engineering stage on VG27FE46A188-11 lacked an eligible owner.

### Intervention and recovery boundary

The observer inspected the dashboard and timeline and changed source and isolated tests.
No employee, membership, sprint or stored company record was changed in the running instance.
After upgrade, the outstanding staffing request can surface an available employee for
human review. Check for one membership, project enrollment and a new roster read after
approval. Sprint dispatch still requires the Producer's readiness checks. Live recovery
of the sprint has not been verified.
