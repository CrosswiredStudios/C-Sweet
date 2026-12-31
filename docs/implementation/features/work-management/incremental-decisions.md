# Incremental decisions and evidence

## Recovery from a returned plan

1. `ScopedWorkRefinement` passes the runtime context to `RefinementRecovery`. With a context and more than four findings, `PlanInPartsAsync` saves a proposed change under the current request, reviewed proposal, source, open work and completed identities. It previews each change against the normal rules. Smaller reviews and callers without durable context use the existing single response path.
2. `DecisionBatches.ResolveAsync` checks remaining findings in groups of up to five. It retains valid decisions and returns only outstanding items for correction within a shared allowance. Replaying a callback reads retained results. An updated plan or source invalidates the corresponding scope. The full merge still checks coverage, dependencies and ownership.
3. `EvidenceSections` selects bounded passages from authorized source text for each decision. The full source remains available for verification. This lookup uses word matches. It cannot prove that an omitted passage is irrelevant.
4. The Producer separates current author work from pending decisions. `WorkObligation` binds each pending criterion to its work item. `WorkDeliveryService` verifies the same link when determining review eligibility. Previously accepted evidence and pending prerequisites have different lifetimes. The Technical Director keeps an unresolved required decision visible even if a reviewer proposes dropping it as optional.
5. QA inspects setup evidence in the candidate archive. A retest after investigation uses the selected scope and advertised measurement capability. The Producer can re-evaluate an assessment made with the legacy capability while keeping the investigation and confirmed decision. A hold, missing authority, changed assignment or exhausted budget still prevents execution. Only a fresh independent observation can satisfy the check.
6. `PlatformLlmCapabilityHandler` records configured context, output allowance and request size on the provider attempt. The SDK reports provider usage and termination when supplied. Treat configured limits as configuration, not a measurement of available model memory. Correlate these records with rejected decisions, corrections and time to the next accepted effect.
7. Verify the result through `AgentTestHost` using the production callbacks. Assert exact artifact revisions, current leases, retained history and effect counts. Restart a fresh host over the same state and redeliver. Preserve negative cases such as a held checkout and an unrelated obligation. Include a different qualified worker.

## Comparing models

Use `Test-OrchestrationLive.ps1` with the same test binaries, six approved planning inputs, deployment target script and output budget. Freeze one snapshot per model, repeat it twice, then compare the candidate manifests after removing only the model field. Compare every test name, execution ID and outcome. The runner also checks the deployed target, rollback, correction and cleanup. Keep supplemental package, consumer, document input and QA setup cases separate from the 31-case trial.

The saved planning exercises must start Sprint 3, preserve all 24 existing records and 19 findings, and issue a first attempt on new work. A submitted plan or a successful model call alone is insufficient. Keep failed attempts and timeouts in the sample. Some scenarios ask a live model to make one decision while the harness supplies setup, tool responses, other agents or a final report. This measures the selected judgments under controlled conditions. A complete company pilot requires separate evidence.

## Adoption

Verify the versioned SDK and Testing packages, then the agents using those packages, then the matching platform. Release through the usual registries and Installed Agents flow. Leave outstanding work, receipts, accepted revisions and user decisions intact. Review the first redelivery for the original assignment identity and one accepted next effect. Existing installations continue to run their own version until upgraded.
