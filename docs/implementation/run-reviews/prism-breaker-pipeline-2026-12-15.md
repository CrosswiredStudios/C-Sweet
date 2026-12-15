# Prism Breaker pipeline and QA, 15 December 2026

## Observed run

The assigned builder proposed a web pipeline around 07:55 Pacific. Sprint execution allowed managed browser reviews while the definition was still proposed. The owner could see the activation control in Project Delivery, but Overview omitted this decision. Ticket 11 used source verification. Tickets 15, 17 and 12 waited for a QA site.

## Human intervention

The owner enabled the proposed definition around 09:56. The subsequent builds failed at the Office gateway before running the project. The submitted workload encoded `workloadId` where the signed workload reader expected `WorkloadId`. At 10:17 tickets 15, 17, 12, 14 and 16 had queued reservations on failed builds. No ticket, merge, approval or reservation was changed during diagnosis.

## Recovery to verify after deployment

The build broker uses the Office serializer. On the next reservation check, an exact legacy rejection can requeue once on the same QA reservation for the same project, repository and commit. The original exhausted build remains in the audit trail. The new submission receives normal authorization checks and retry limits. Other failures stay visible to the owner.

Verify the new build reaches Office, a site is pinned to the original integrated commit and the assigned QA reviewer claims its stage. Confirm no extra merge, reservation or sprint start. Automated regression results are separate from live delivery evidence.
