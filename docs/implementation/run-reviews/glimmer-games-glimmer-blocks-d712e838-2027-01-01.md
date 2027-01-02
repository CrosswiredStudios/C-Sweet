# Glimmer Games: Glimmer Blocks inference stall, January 1

Organization `d712e838-ca35-4414-ab5a-b61fcb0f0c4f`, project
`b695b1a3-3927-450d-ac52-2143b8f44332`, ticket #32
`54d70495-44c2-423a-8c9c-ed5030c9f98e`. UTC capture window January 2,
03:14–03:55 (January 1 Pacific). This is a focused incident observation,
not a complete business-startup comparison. [Event ledger](glimmer-games-glimmer-blocks-d712e838-2027-01-01.events.json).

## Verified delivery and intervention

The original specialist stage `0de095db-1d4a-45f8-85f5-8d070f702c69`
completed at 03:42:11.126013 UTC. Marcus Bennett submitted art-bible revision
`82a6304d-f871-4c38-9651-f8c02177a118`, digest
`ef0d513e5317cc9c9016e7dfb8e438d3607fce0275da2fd9a28deff6352032cb`.
The quality stage `e8bb0c8b-b1a7-4524-8bbc-aed6f5feba1b` passed all five
acceptance criteria at 03:42:59.557458. The item execution is Completed,
stage `done`, still assignment revision 1; the specialist stage records two
attempts. This was confirmed through the sprint-execution API at 03:54.

The new silence/restart fix described below was not deployed to this run.
A local heap dump of the existing AgentHost was captured at approximately
03:40:38 to locate its awaited operation. Capture can pause the host. The
original worker failed with `runtime.lease_renewal;retryable=true` at
03:40:38.933318, contemporaneous with that capture. The capture may have
contributed to the lease-renewal interruption; causality is not proven.
Treat the subsequent recovery as following a diagnostic intervention,
not as unassisted recovery or live verification of the new fix.

No task state, assignment, artifact, package installation or runtime payload
was edited to manufacture recovery. The company produced and reviewed its
own artifact. No manual retry, reassignment or Debug restart was performed.
The diagnostic dump remains an ignored local artifact and was not uploaded.

## Failure chain

The earlier accepted-dependency fix restored the prerequisite at 03:14:11.
Marcus claimed the original specialist delivery at 03:14:55 and read both
prerequisite artifacts. Basalt `muse-glimmer-1.5` inference
`d6d52ac1-0e6a-4e01-9cc9-08e0292ef3d2`, queue job
`95695dab-71ef-4a21-b8bc-2e7f5e53034e`, began at 03:14:58. No model output
was visible at 03:38, although the lease and MCP session continued renewing.
The card correctly described unconfirmed task progress.

The heap's asynchronous stack showed
`HttpConnection.ConnectionCloseReadStream.ReadAsync` →
`SseParser.FillLineBufferAsync` / `EnumerateAsync`, with the OpenAI streaming
enumerator and `PlatformLlmCapabilityHandler.StreamAttemptAsync` pending.
The provider connection was waiting for stream data, rather than waiting
for provider capacity. This does not establish why the remote provider
stopped sending data.

`PlatformLlmJobOptions.GenerationTimeoutSeconds` defaults to zero;
`OpenAiCompatibleLlmProviderFactory` consequently permits an unlimited network
wait. `PlatformLlmJobService.AccountWaitAsync` excludes acknowledged inference
waiting from agent/runtime deadlines for up to the default 86,400-second
infrastructure allowance. Polling is evidence of a connected caller, not of
provider progress. Together, those choices allowed a silent response to hold
the work and provider capacity. The provider-start callback also remains
in-memory until the next diagnostic persistence; a null persisted
`ProviderStartedAt` alone does not prove absence of dispatch.

## Prevention and retained-work recovery

`ProviderStreamLiveness.ReadAsync`, invoked by
`PlatformLlmCapabilityHandler.DispatchUpdatesAsync`, now bounds each wait for
a provider update. `CSweet:Llm:Queue:ProviderSilenceTimeoutSeconds` defaults
to 300; zero explicitly disables it for providers requiring longer silent
generation. It is independent of total generation duration and excludes time
the consumer spends processing a frame. The original pending read must
observe cancellation and dispose before its provider permit is released.
An incomplete response is retained as failed evidence and reported as
retryable `llm.provider_unavailable`; it is never accepted as a finished answer.

`PlatformLlmJobService` separates infrastructure-allowance cancellation from
caller cancellation. Host shutdown and orphan cleanup use the durable
`Interrupted` status. An authenticated worker polling a lost in-memory job
can obtain a retryable interruption only from that retained queue record and
its exact still-live work lease, runtime, installation and grant. Permanent
failures and explicit cancellations do not acquire a new retry disposition.
The existing cooldown, work identity, retained payload/progress and attempt
budget remain authoritative. No new retry loop or budget was introduced.

Independent review found and corrected the initial overbroad terminal-row
fallback and the explicit-cancellation/shutdown precedence race. The final
implementation uses a status marker rather than matching diagnostic prose.

## Validation and limits

`AgentWorkInboxTests.Silent_inference_recovers_retained_work_once_after_restart`
is tagged `Category=AgentHarness`. Its three scripted cases cover silence
before output, silence after partial output, and an interrupted host. The
production handler/queue result reaches an agent's public event callback.
A fresh host and inbox retain the payload and checkpoint, claim attempt 2
with a new lease, fence the original lease on replay, accept exactly one
completion, and keep the maximum attempt count at three.

The affected suite passed 135 cases with two optional cases skipped. The final
queue/recovery rerun rebuilt the ownership-check refactor and passed all 33 cases. Local tests
used published dependencies with sibling project references disabled.

Handler/queue regressions also check disposal before queued work starts,
durable failure records, continuing streams beyond the silence interval,
consumer processing time, disabled limits, explicit cancellation, allowance
exhaustion, shutdown and authorization boundaries. Results are retained in
`artifacts/test-results/inference-silence/inference-silence.trx`.
No prompts or model judgments changed. Provider replies in these regressions
are scripted. The opt-in real-provider stream test requires isolated provider,
model and database configuration; the video framing fixture requires its
external media fixture. Both were skipped when those inputs were absent.
These checks cover a single owning AgentHost; they do not establish
distributed ownership or failover safety for its in-memory inference queue.

The fix is source-verified only until the user rebuilds and restarts Debug
from Visual Studio, as required by `AGENTS.md`. Ticket #32 is already complete;
do not requeue it to test this change. A later run can verify silence recovery
on the upgraded host without disturbing the accepted art specification.

## Next dispatch blocker, 04:02 UTC

Ticket #34, `68b25f64-793e-480c-b140-0fe9db80b882`, remains Ready with zero
specialist attempts. Its queue stage completed at 03:43:00, but specialist
dispatch records `prerequisite-unavailable`. All ten declared dependencies
show Completed. Two still point to replaced documents: #23 adjustable speed
assistance (`76973474-bb96-486f-950d-cc6440ebcbc5`) and #25 accessibility test
planning (`2589e2db-deb8-4384-a9e8-20855d857259`).

The cancelled accessibility plan's resolved finding identifies those inputs
as corrected, not retained unchanged. Its accepted corrective delivery
`6b40c994-19d2-4120-813e-9a1fab0b6190` contains completed #29
`cdc5e3b9-73ae-4720-8318-22b5eea154b7` and #30
`7e82363a-2b8b-465a-a07f-9f182b44fc1d`. The accepted release #28 already
references those repairs; #34 still lists the originals in both its planning
and delivery dependency contracts.

`RetainedDocumentAuthority.AcceptedAsync` deliberately refuses a document
named as a correction source. `WorkArtifactRepositoryInput` therefore rejects
#34 before lease creation with “The stopped delivery needs an accepted
correction retaining this exact dependency revision.” This is a dependency
handoff problem, independent of inference liveness or runtime capacity.
Workflow tickets #35, #36 and #37 wait on #34 and then on one another.

The recovery needs an authorized dependency revision that consumes #29/#30
and preserves the correction provenance. Prevention belongs in the handoff
that selects current accepted inputs when publishing dependent work, with
recovery for already-published consumers. Do not weaken retained-document
validation or force #34 into In Progress. No live dependency revision or
manager message was issued during this read-only diagnosis.

## Implemented prevention and recovery

The subsequent source change adds `AcceptedDocumentDependencies` and uses it
at draft activation and before pending author dispatch. For the retained #34
shape, the same task and stage can consume accepted #29/#30 in place of #23/#25,
with the original logical input contract and correction proof retained in a
durable activity. Its completed #32/#33 inputs and all accepted corrective
records remain unchanged. Binding and its notification are saved together.
It does not grant a verdict, create a replacement assembly task or reset an
attempt budget.

The corrective delivery has a Release workflow rather than a Story workflow.
Document reads now admit its exact replacements only through the verified
accepted correction lineage; an arbitrary release document still fails.
See [accepted corrective inputs](../features/work-management/accepted-corrective-inputs.md)
for guards, ownership, publication and replay behavior.

Final verification passed all 143 affected tests with zero failures/skips,
including seven `AgentHarness` cases covering publication, retained recovery,
chains, same-time sequential bindings, two replaced inputs, corrective Release
scope and direct corrective references. The final TRX finished at
04:46:01.5899686 UTC and is retained in
`artifacts/test-results/accepted-dependencies/accepted-dependencies-final.trx`.
No model prompt or judgment changed; these cases are deterministic and scripted.
Live pickup and the next accepted result on the original #34 require the user
to rebuild/relaunch Debug from Visual Studio. No live state has been patched
to apply this fix.

At the 04:44 UTC live recheck, #32/#33 remained Completed at assignment revision
1; #34 retained its original pending specialist stage with zero attempts and
the earlier prerequisite diagnostic. This was before deployment. The tested
source and independent review were complete before requesting the user's
Visual Studio rebuild/restart.

## User-reported recovery, 05:12 UTC

The user confirmed that ticket #34 was picked up and was progressing, then
requested committing and pushing the changes. This is user-observed recovery;
the report time is not the lease timestamp. No additional live API inspection
was performed for this commit, so an accepted assembly result, exact live
binding records and duplicate-effect counts remain unverified. The company
continues the original work; no stored-state intervention was made to create
progress.
