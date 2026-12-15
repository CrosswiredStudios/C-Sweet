# Prism Breaker recovery review, December 15

## Observed incident

The [pipeline review](prism-breaker-pipeline-2026-12-15.md) records the seven failed candidates. Package restore succeeded, then the selected build expected scripts absent from those commits. An unbuildable candidate could never start its QA attempt, so the normal review rework path never ran. The Technical Director also subscribed to incoming communications without committing an answer for an ordinary direct turn.

## Operator interventions

The owner authorized a recovery message to the builder and manager. The temporary launch timeout experiment ended with the original 60 seconds restored. The owner then chose a fresh start. No further messages, retries, approval changes, replacement commits or resets were requested for that project.

## Automated behavior and evidence

Technical Director 6.19.0 answers ordinary messages. A message grants no build authority. WorkManagement.Contracts 5.20.0 defines the builder recommendation and project manager response. Producer 6.29.0 checks the current candidate before agreeing.

WorkOrchestrator.RecoverBuildAsync binds both responses to the reserved failed build. A transient error can requeue that exact commit once. An actionable source failure can use the existing bounded return path to the assigned author once per ticket execution. The next submission must still pass the pipeline and independent QA. Package approvals, revoked authority, missing responders and repeated failures remain visible exceptions.

BuildRecoveryJourneyTests.FailedCandidateReachesAssignedResponderOnce exercises the two agent callbacks through the work inbox. WorkDispatchRecoveryTests.FailedBuildRequiresBothCurrentAssignments checks redelivery, policy changes and the author lease. These checks do not establish a successful live build or live QA verdict.
