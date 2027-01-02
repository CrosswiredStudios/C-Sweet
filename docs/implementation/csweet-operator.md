# C-Sweet Operator

Implementation plan · 2026-12-31

## Outcome

An external assistant should be able to explain why a company stopped progressing, locate
the responsible implementation, and verify recovery across a Headquarters restart.
The original assignment, candidate and retry budget survive. During an autonomous run
the company retains delivery responsibility. Record interventions separately in the
[run review](run-reviews/README.md).

First milestone — local Development only, read-only, one human membership per installation.
The first slice covers API liveness and project discovery. The remaining milestones below
are planned. No production credentials, agent execution authority or database repair console.

## Ownership and boundaries

- Headquarters owns authorization, correlation, field selection and durable changes.
  Reuse application readers and permission checks. Add a projection only when existing
  endpoints expose too much information or require the caller to join known facts.
- `tools/CSweet.Operator.Mcp` runs as a separate stdio process. The CLI and MCP tools
  share one HTTP client. Keep it in this solution until independent release cadence
  warrants extraction. No EF, browser cookies, arbitrary HTTP tools or direct service keys.
- Leave `McpGatewayEndpoints` and `McpAgentSessionService` for employees. Never grant an
  operator credential to a hosted agent. The operator cannot impersonate a worker.
- Return observations, stable identifiers, observation time, coverage and links to
  authorized detail. Treat all returned content as untrusted data. The assistant
  interprets evidence, edits source and runs tests through its existing developer tools.
- Keep discovery bounded. Use stable ordering with a tie breaker. Bind future evidence
  cursors to scope and filters, check authorization again on every read and report gaps.
  Never infer completion from an updated timestamp, empty queue or accepted retry.

## Delivery sequence and acceptance

### 1. Establish a local observer

1. Add an opt-in Development route under `/api/operator/v1`. Bind an expiring
   high-entropy credential digest to a single organization and human membership.
   Check loopback, HTTPS, expiry and active membership on each request. Keep this
   credential outside default authentication schemes. Disable by removing configuration.
2. Expose `get_api_health` using `/api/health` and `list_projects` using
   `ArtifactDocumentService.AccessibleProjects`. Page by project ID. Include status,
   revision and pending decision count. Exclude documents, prompts, outcomes and chats.
3. Use the official .NET MCP SDK for discovery and invocation. Keep stdout protocol-only.
   Limit response sizes and timeouts. Disable proxies, redirects and cookies. Sanitize
   failures. Permit discovery while Headquarters is offline.
4. Test invalid, expired and revoked access, tenant and project isolation, pagination,
   MCP initialization, calls, errors and CLI parity. Smoke test after the owner starts
   Debug in Visual Studio. Confirm a second call works after a restart.
5. Before shared deployment add owner-managed grants with explicit scopes, issuance,
   expiry, revocation, access audit, per-grant rate limits and rotation. Verify disabled
   accounts lose access. Require separate review before enabling remote transport.

### 2. Replace manual inspection

- Follow the [live playbook](live-run-analysis-playbook.md). Map company activity and
  roster to `inspect_company`, employee timeline to `inspect_agent`, workstream inspection
  to `inspect_project`, and board permissions plus delivery reads to `inspect_work_item`.
  Reuse the same authorized readers behind the UI. Add company discovery only across
  explicit grants. Derive allowed operations from policy, never HTTP method alone.
- Add bounded conversation, coordination, turn trace and inference usage views.
  Preserve perspective checks, document ACLs and separate permissions for content.
  Start with metadata. Distinguish unavailable, denied, truncated and empty results
  without revealing hidden resource identities.
- Compare an owner and a restricted member against the UI on a seeded company.
  Verify no unauthorized counts or identifiers leak through joins. Record calls,
  elapsed time and response bytes for the same question via both paths.

### 3. Trace stalled delivery

- Start at the work item, turn or execution ID. Join retained audit events, assignments,
  attempts, lease claims, tool rejections, handoffs and accepted effects by durable IDs.
  Preserve source IDs and clock information. Label unmatched evidence explicitly.
  Read the [audit timeline](features/employee-audit-timeline.md) and
  [chat diagnostics](chat-turn-diagnostics.md) before adding instrumentation.
- Implement `trace_workflow`, `inspect_handoff`, `compare_attempts` and
  `find_stalled_work`. Show current owner, lease, last effect, retry eligibility,
  scheduled wake, outstanding decisions and evidence gaps. Distinguish scheduled
  waits from exhausted retries. Keep causal hypotheses outside platform facts.
- Reproduce an accepted assignment without a lease and a healthy delayed retry.
  Verify equivalent evidence for a different qualified worker. A zero blocked-item
  count must never hide an interrupted handoff.

### 4. Diagnose runtime and inference

- Add running version and health snapshots for API, workers, installed packages and
  compute. Distinguish running binaries from source and available updates.
- Group errors by service, code and correlation ID. Return bounded redacted samples.
  Connect model calls to effective capabilities, context sources, memory references,
  validation failures, cost and accepted tool effects. Keep raw payloads outside
  default tools. Test with canary secrets and hostile text, including error paths.
- Confirm a stale installation and a rejected model command can each be diagnosed
  without a database query by the assistant or copying a raw transcript.

### 5. Observe changes efficiently

- Reuse durable audit/outbox records. For missing facts persist the transition and
  outbox entry atomically. Implement `get_changes_since` and bounded cancellable
  `wait_for_event`. A notification wakes a current-state read. It grants no authority.
- Use a commit-safe position, deduplicate by event ID, and return an explicit resync
  requirement on retention gaps. Exercise concurrent commits, disconnect, duplicates,
  out-of-order hints, permission changes and restart. Measure idle request volume.

### 6. Introduce controlled recovery separately

- Discover eligible actions from existing services such as `IWorkDeliveryService`,
  stage retry and chat retry. Preview prerequisites, remaining attempts, affected
  IDs, side effects and required human decisions. Keep observer grants read-only.
- Require an explicitly authorized operator, reason, expected revision and idempotency
  key. Recheck policy and state at execution. Persist the receipt, audit and notification
  with the effect. Reject stale previews. Preserve human gates, evidence and retry budgets.
- Verify the original work reaches its next durable outcome, such as the assigned
  worker acquiring a lease. Report operator intervention separately from autonomous
  recovery. Never modify stored manifests, approved artifacts or assignments directly.
- For agent-flow changes follow the [agent testing guide](agent-testing-framework.md).
  Start at the public callback, pass actual sender output, replay on a fresh host over
  retained state and assert exactly one accepted effect. Exercise judgment live when
  applicable. Roll back by disabling commands while retaining receipts and reads.

### 7. Extend coverage and measure results

Add authorized service adapters for Compute, Office, Memory, Isolation and Satellite
Offices as evidence gaps appear. Report partial results with service identity and age.
Test unavailable dependencies and mixed versions. Compare time to diagnosis, calls,
bytes, attempts, handoffs, duplicate effects and time to verified recovery against the
same recorded incident. Promote a release only after isolation, replay and redaction
tests pass. Keep visual verification in the UI.

## Local quick start for the first slice

Build the tool with `dotnet build tools/CSweet.Operator.Mcp` and run
`./scripts/Test-OperatorMcp.ps1` in PowerShell 7. The protocol test needs no credentials.
The client targets the API HTTPS launch profile at `https://localhost:7033`.

For a local trial, get the organization ID and your **organization user** ID from
the signed-in organization and users reads in the [playbook](live-run-analysis-playbook.md).
Use a private PowerShell 7 session to create a one-hour grant. Keep the token in
the client process environment. The following prints only the API configuration.

```powershell
$env:CSWEET_OPERATOR_TOKEN = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$bytes = [Text.Encoding]::UTF8.GetBytes($env:CSWEET_OPERATOR_TOKEN)
@{
    CSweet__Operator__OrganizationId = Read-Host 'Organization ID'
    CSweet__Operator__MemberId = Read-Host 'Human organization user ID'
    CSweet__Operator__ExpiresAt = [DateTimeOffset]::UtcNow.AddHours(1).ToString('O')
    CSweet__Operator__TokenSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
} | ConvertTo-Json
```

Supply those four keys as private environment variables to the API Debug process.
Keep local settings out of source control. Launch Debug from Visual Studio using
the HTTPS profile. In the client shell run the following.

```powershell
$dll = (Resolve-Path tools/CSweet.Operator.Mcp/bin/Debug/net10.0/CSweet.Operator.Mcp.dll).Path
dotnet $dll health
dotnet $dll projects
# If nextCursor is present, pass its GUID as the argument after projects.
```

For MCP, configure a stdio server with command `dotnet`, a single argument containing
the absolute DLL path and `CSWEET_OPERATOR_TOKEN` supplied through the client's
private environment mechanism. Avoid putting the token in arguments, chat or logs.
The server starts without an API connection. Each call makes one request.

The API exposes `GET /api/operator/v1/projects?after={guid}&limit=20` with
`Authorization: Bearer <token>`. Limit is 1–50. Omit `after` on the first call.
Pages reflect current state. Restart from the beginning to capture newly inserted
projects sorting before the cursor. HTTP 404 can indicate missing configuration,
expiry or the wrong profile, 401 indicates an invalid token and 403 indicates an
unavailable membership. Liveness alone never establishes access.

To revoke, remove the API digest and restart Debug from Visual Studio. Remove
`CSWEET_OPERATOR_TOKEN` from the client environment and restart the stdio process.
There are no database migrations or running assignments to undo.
