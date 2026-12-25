# Retained correction replay

`Retained_correction_reaches_independent_QA_once_after_restart` runs ten
deterministic AgentHarness cases with this small sample archive, scripted
judgments and a scripted browser report. The archive contains only a
synthetic package manifest, lockfile, setup text and HTML. Its dependency
entry exercises inventory matching. The sample mirrors the recorded
candidate identifiers for routing and is unsuitable for a live checkout.
`auditGap` preserves the earlier rejection of a split-directory test.

`Live_retained_correction_reaches_independent_QA` requires explicit opt-in.
Use the same model settings as `CheckpointModelEndpoint.OpenAsync` with
`CSWEET_NEON_CHECKPOINT_MODE=live`, `CSWEET_NEON_CHECKPOINT_URL`,
`CSWEET_NEON_CHECKPOINT_MODEL` and `CSWEET_NEON_CHECKPOINT_OUTPUT_TOKENS`.
Set `CSWEET_RETAINED_CASE` to an authorized local capture directory outside
these fixtures. The December replay used the following inputs.

* `input26.json` contains the real candidate, archive, specifications and
  three ordered, completed Compute records for upload, assembly and restore.
* `incident.json` contains the stopped outcome, decision options, chosen
  direction and personal reminder text.
* `record.json` contains the read-only verifier's `report` and `inventory`.
  The test reconstitutes the per-package approval references, then checks
  that Headquarters reproduces both fields before starting the agents.
* `cache26/_cacache` supplies the pinned dependencies and the Vite generator.
  The local Docker image `csweet/ticket-replay-qa:local` supplies the QA
  toolchain, Chromium and Playwright. The runner mounts inputs read-only and
  disables the container network.

Run the workflow suite in Release with the normal sibling repository
overrides and filter by one of the method names above. The live test
runs the agents' production prompts. It uses the existing decision as
input, an isolated in-memory company, test source control and the
coordination adapter in `PlanningTeam`. The real worker lease carries
the project's inference attribution. Keep the capture, model traces and
npm cache out of source control.
