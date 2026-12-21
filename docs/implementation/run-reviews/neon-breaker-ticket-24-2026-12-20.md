# Neon Breaker ticket 24 memory investigation, December 20, 2026

**Live sequence, December 20 Pacific.** The Office control connection and multiple workload connections dropped at 21:39:26 as the Debug stack stopped. PostgreSQL and search containers both stopped and were recreated. Adrian's first assignment expired and Victor's #22 review was interrupted. There is no evidence identifying who or what initiated that restart.

On the second attempt, the Debug processes stayed up. The last saved source was `e57ca270d765` at 21:54:24. The agent started `node scripts/verify-game-over-reload.mjs` at 21:54:33. At 21:56:15 the agent program exited with code 134 and the last words of its output were “Out of memory.” The supervisor recorded 1,261,826,048 bytes peak usage (1,203 MiB), 4,096 MiB allocated, 512 processes and threads allowed, and no confirmed memory kill. The replacement found the old program gone at 21:58:10, before the work lease was due to expire at 21:59:15. `AgentWorkInbox.ClaimCoreAsync` uses the same internal expiry code for both cases. The original comment also showed claim 1 on both attempts because each dispatch had a separate inbox ID.

**Evidence for the likely cause.** At the saved revision, `scripts/verify-game-over-reload.mjs` calls `process.exit(1)` from the browser callback on assertion failure. That skips the `finally` in `scripts/browser-record.mjs` that closes Chromium and removes its profile. Operations 68, 70, 71, 73 and 74 followed a failure, pass, two intentional negative checks and the interrupted normal check. Both negative checks matched the recorded command digest for the same script with `--broken-fixture`. Each exited 1 after about 41 seconds. The guest lacked a count of refused thread starts, so the exact reason the live program aborted remains unproven.

**Controlled reproduction.** A disposable offline container ran .NET 10.0.10, Node 24.21.0 and Chromium 156.0.8078.4 against a synthetic local page. No project code, agent packages or company data ran there. The same five checks used isolated profiles and a 512-task limit. The failure path either exited immediately or set a nonzero exit status and let cleanup run. The .NET probe tried to start one thread at the limit. The memory limits approximate the workload share of 4 and 8 GiB guests.

| Failure handling | Workload memory | Peak processes and threads | Refused starts | Kernel memory kills | Last normal check |
| --- | ---: | ---: | ---: | ---: | --- |
| Exit immediately | 3 GiB | 512 | 72 | 0 | Failed |
| Exit immediately | 6 GiB | 512 | 74 | 0 | Failed |
| Close browser first | 3 GiB | 214 | 0 | 0 | Passed |

Both immediate-exit runs raised `System.OutOfMemoryException` at `Thread.Start`. Only 17 tasks remained after cleanup in the control. The probe demonstrates a mechanism, not a measurement of the original guest's process count. Local probe and output are retained in `artifacts/ticket24-browser-limits/`.

**Recommendation.** Keep the current limits. Let browser tests throw or return a failure, close the browser in a guaranteed cleanup path, then report the failure. Confirm cleanup through repeated failing checks. Adrian and Daniel already expose `request_workload_memory` through `AssignedDevelopmentService` and `WorkspaceResourceSizing.Tool`. The active policy supports 8 or 16 GiB with a verified checkpoint and up to two replacements. A kernel-confirmed memory kill has its own bounded recovery. Neither the program's words nor a process denial justify allocating more memory.

**Autonomous recovery.** Attempt 3 claimed at 22:01:16, saved the same revision at 22:02:11, and passed the previously interrupted command at 22:03:12. It completed at 22:04:21 on 4 GiB. There was one implementation completion and one technical review lease, at 22:09:55. A separate restart of the local stack occurred between implementation and review. At 22:16:28 the reviewer recorded a blocked review after three unsuccessful response corrections. No review decision was accepted. The failed-assertion cleanup pattern remained in the submitted revision.

**Intervention and verification.** Read-only inspection of the company's records and source, isolated tests and local platform changes only. No ticket or agent work was edited, retried or reassigned by the investigator. No new guest was installed. The two scripted `Lost_computer_then_program_abort_explains_each_interruption_and_leases_one_retry` cases passed for Adrian and Daniel. Each verified the original ticket, one active replacement, two separate failure explanations and two recovery notices after agent restart and redelivery. The two renewal and five timeout cases also passed. These classifications use deterministic evidence and need no model judgment.

## Follow-up intervention for ticket 24

Local developer package builds 4.12.1 (Adrian) and 2.11.1 (Daniel) add per-command
cleanup, an emergency browser close handler and guidance for repairing checks.
No package was installed. The running company, delivered source, VM sizes and
assignment history were left alone. The company's third attempt predates this fix.

An isolated Linux fixture used the actual command supervisor and shell framework
with synthetic blank pages under a 512-task limit and 3 GiB of memory. Six abrupt
exits each returned to 18 tasks. There were zero process-limit denials. An unrelated
process remained alive. A detached child that ignored graceful shutdown was removed
on timeout. A separate test of the browser helper turned a premature successful
exit into a failed check. The next clean check succeeded.

Both developer harnesses replayed the failed check and recorded one publication
after a clean rerun. The local model selected script repair in each role. The test
supplied a reviewed repair fixture. The platform workflow used scripted failures
and model responses to check restart and redelivery. A separate live inference
check exercised the production explanation prompt with synthetic service evidence.
These tests establish prevention and recovery behavior in isolation. The original
guest did not capture a process-limit counter.
