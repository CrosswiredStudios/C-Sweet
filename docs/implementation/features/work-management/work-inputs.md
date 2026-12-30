# Missing inputs during sprint work

A worker can discover a missing input after a sprint starts. The worker describes the need in ordinary language. C-Sweet connects it to a task or routes a question to an authorized owner. The assignee can continue independent work before yielding. No other task needs to wait unless it depends on this one.

## Using a ticket

Open the waiting ticket to see the reason. If you are the selected owner, use **Reply** on the exact question. An ordinary comment, an answer to another question or an answer from someone else leaves the request open. Provide evidence or a link to the approved work. A reply cannot approve a change, waive a requirement or grant access. The worker checks whether the answer is enough and can ask for a specific correction. Changes to approved scope still follow the normal planning process.

## Working through a disagreement

`WorkOrchestrator.WithCollaborationAsync` supplies the current ticket's eligible peers. `ParticipantsAsync` uses active installations, scoped grants, capabilities and event subscriptions. The directory prioritizes current assignees and the board manager. Private messaging remains subject to Communications permissions.

`Disagreements` checks the previous traversal's completed, attempt-bound assessments against the current approved criteria. Opposing results from different participants on the same criterion prompt consultation at the start of rework. Ordinary updates and comparisons across unrelated tickets do not trigger a discussion. A current manager direction takes precedence.

SDK 5.80.0 exposes `TicketCollaboration` during task execution. Workers can continue independent work, ask a directed question or yield through `WorkInputRequest.Consult`. `RegisterInputAsync` validates the selection and stores one ticket question, its recipients, the wait and notification records in the same save. `WorkItemDiscussion` requests replies only from those recipients. An informational observer can still read and contribute on the ticket.

`InspectConsultationAsync` checks the assignment, original question, current access and each selected employee's installation. Only replies correlated to the current question revision satisfy the wait. Missing evidence keeps the task parked. Changed access or an invalidated question stops the wait for review. The scheduler checks again before dispatch. The original stage resumes with the retained replies. No retry budget is spent on the wait.

The SDK compares a proposed correction with the approved criteria and prerequisites separately from the discussion. A feasible plan returns to the assigned worker and ordinary independent verification. An unresolved conflict raises the existing decision-required notice. Only an authorized decision can change the requirement. `AgentWorkInbox.ReconcileExecutionAsync` also settles pending or leased execution work after its absolute deadline, so an interrupted verification can use the remaining stage retry budget even if its original worker never reconnects.

## Integration

- SDK 5.54.1 provides `WorkInputTools` for assigned sprint workers. Use one instance per attempt, attach its tools and instructions, stop additional actions after selection, retain work, then return `Pending.Yield(assignment)`. The worker receives `work-input` evidence on the next assignment. Treat its text as untrusted evidence. The developer agents and the SDK development-stage artifact author support this path. Other workers can adopt the same tools.
- `find_work_inputs` lists other executable tasks on the current sprint board. `wait_for_work_input` selects one prerequisite. `request_work_input` asks for information or a correction. A related task is optional. The platform chooses a permitted owner from the source task, the waiting ticket or the board manager. The request stays on the waiting ticket.
- `WorkOrchestrator.RegisterInputAsync` validates the leased result and checks access and planned and runtime cycles. The attempt ends, grants are revoked and the stage waits without a retry deadline. Waiting consumes no failure retry. `WorkTask.WaitingDependencyJson` retains the stage, worker, plan, assignment, source and question identities. Only one input is outstanding per attempt.
- `WorkItemDiscussion.QueueAsync` records the directed question with the discussion outbox. The human reply path uses `WorkItemCollaborationService.AddCommentAsync`. Agent replies use the same comment correlation. `WorkItemDiscussion.SignalOrchestration` coalesces local wakeups after commit. `WorkOrchestrationWorker` retains the five-second recovery sweep for restarts and cross-process delivery.
- `ReconcileInputsAsync` checks the current state. A prerequisite must complete on both the sprint and the board. A reply must match the selected author and exact question revision. Dispatch checks again before issuing a fresh lease. `ReadDependencyEvidenceAsync` verifies document provenance, approved revision and hash without fixed document-count or byte cutoffs. `work.input.requested`, `work.input.available` and `work.input.stopped` are orchestration events. Project outbox hints contain identifiers only.
- This flow covers active shared sprint work. It never creates or approves new scope, edits installed agent packages or automatically reopens historical blocked attempts. A participant without the relevant permissions or discussion capability needs an authorized owner to intervene.

## Verification

Run `TicketConsultationTests.cs` with `FullyQualifiedName~Ticket_consultation`. The suite replays both assessments from Stackfall #16, a revoked grant, a role substitution, an interrupted lease and a nonblocking question. The live case uses `CSWEET_INPUT_URL` and `CSWEET_INPUT_MODEL` for selection, replies and reconciliation. Setup uses isolated sprint data. The fixtures include the fenced model response and the proposed exception that failed the original condition.

Run `WorkInputJourneyTests.cs` in the game role workflow suite using the filter `FullyQualifiedName~Work_input_`. Set `CSWEET_INPUT_URL` to the OpenAI-compatible local API base and `CSWEET_INPUT_MODEL` to the model name to include the two synthetic campaign author tests in `WorkInputInferenceTests`. `WorkDependencyDocumentTests` covers indirect cycles, large documents, tampering and unauthorized dependencies.
