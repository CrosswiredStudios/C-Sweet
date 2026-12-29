using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Sdk = CSweet.Agent.SDK;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class WorkDispatchRecoveryTests
{
    private sealed class StoppedWorker(string source, bool wait, string? observation, string? routing = null) : Sdk.CSweetAgentBase
    {
        public override string AgentId => "com.example.assigned-worker";
        public override string Version => "1.0.0";
        protected override Task<Sdk.AgentWorkResult> ExecuteCapabilityCoreAsync(Sdk.AgentCapabilityRequest request,
            Sdk.AgentRuntimeContext context, CancellationToken token)
        {
            var a = request.Arguments.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
            var review = a.StageKey == "technical-review";
            var summary = review ? "Separate finding needs an owner" : observation ?? "Checkpoint did not complete";
            var target = new string('b', 40);
            if (routing == "advisory")
                return Task.FromResult(Sdk.AgentWorkResult.Success(new W.WorkExecutionOutcomeV1(a.StageExecutionId, a.AttemptId,
                    "Completed", "approved", "Satisfied", JsonSerializer.SerializeToElement(new { approved = true,
                        sourceCommitSha = source, targetCommitSha = target, findings = Array.Empty<string>(),
                        separateFindings = new[] { "Unrelated counters", "Unrelated counters", "Export is broken" } }),
                    [new("commit", "Candidate", source), new("target-commit", "Target", target)], [])));
            var output = review ? JsonSerializer.SerializeToElement(new { approved = false, sourceCommitSha = source,
                targetCommitSha = target, ownerFindings = new[] { "Separate finding" },
                findings = routing is null or "owner-only" ? new[] { "Separate finding" } : new[] { "Repair the fixture", "Separate finding" },
                criteria = new[] { new { criterionText = "Verify behavior", satisfied = !wait, evidence = observation } } }) : JsonSerializer.SerializeToElement(new { });
            return Task.FromResult(Sdk.AgentWorkResult.Success(new W.WorkExecutionOutcomeV1(a.StageExecutionId, a.AttemptId,
                "Blocked", "blocked", summary, output, review ? [new("commit", "Candidate", source), new("target-commit", "Target", target)] : [],
                review ? [W.WorkExecutionDiagnostics.DecisionRequired, summary] : [summary])));
        }
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("review")]
    [InlineData("mixed-review")]
    [InlineData("reworked")]
    [InlineData("reworked-superseded")]
    [InlineData("sequenced")]
    [InlineData("superseded")]
    [InlineData("unrelated")]
    [InlineData("no-follow-through")]
    [InlineData("linked-backlog")]
    [InlineData("wrong-creator")]
    [InlineData("unlinked-backlog")]
    [InlineData("unmet")]
    [InlineData("changed-publication")]
    [InlineData("busy")]
    [InlineData("alternate-author")]
    [InlineData("different-tip")]
    [InlineData("wrong-runtime")]
    [InlineData("permanent")]
    [InlineData("exhausted")]
    [InlineData("revoked")]
    public Task Stopped_assignment_recovers_only_the_bound_worker_once_after_replay(string scenario) =>
        RunStoppedAssignmentAsync(scenario);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("review", "advisory")]
    [InlineData("review", "specialist-execution")]
    [InlineData("review", "development")]
    [InlineData("review", "owner-only")]
    [InlineData("superseded", "invalid")]
    [InlineData("unrelated", "invalid")]
    [InlineData("changed-publication", "invalid")]
    [InlineData("review", "edited")]
    public Task Separate_findings_and_directed_corrections_survive_replay(string scenario, string routing) =>
        RunStoppedAssignmentAsync(scenario, routing: routing);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("review", "owner-only")]
    [InlineData("review", "edited")]
    [InlineData("superseded", "invalid")]
    [InlineData("unrelated", "invalid")]
    [InlineData("changed-publication", "invalid")]
    public Task Management_direction_requires_a_current_mixed_review(string scenario, string routing) =>
        RunStoppedAssignmentAsync(scenario, routing: routing, relayKind: "management-direction");

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("specialist-execution", "updated")]
    [InlineData("development", "updated")]
    [InlineData("specialist-execution", "unchanged")]
    [InlineData("specialist-execution", "manual-hold")]
    [InlineData("specialist-execution", "exhausted")]
    [InlineData("specialist-execution", "superseded")]
    public Task Updated_developer_resumes_retained_fixture_once(string route, string update) =>
        RunStoppedAssignmentAsync("review", routing: route, fixtureUpdate: update);

    private static async Task RunStoppedAssignmentAsync(string scenario, string? lockCase = null, string? cleanupCase = null,
        string? routing = null, string? fixtureUpdate = null, string? inspection = null, string relayKind = "decision-relay")
    {
        var reworked = scenario is "reworked" or "reworked-superseded";
        var backlog = scenario is "linked-backlog" or "wrong-creator" or "unlinked-backlog";
        var review = backlog || reworked || scenario is "review" or "mixed-review" or "sequenced" or "superseded" or "unrelated" or "no-follow-through" or "unmet" or "changed-publication";
        var stageKey = review ? "technical-review" : scenario == "alternate-author" ? "development" : "specialist-execution";
        await using var db = CreateDb();
        var state = await Seed(db, 2, stageKey);
        var stage = state.Stage;
        var item = stage.ItemExecution!;
        var ticket = item.WorkItem!;
        var run = state.Execution;
        var org = run.OrganizationId;
        var project = Guid.NewGuid();
        var repo = Guid.NewGuid();
        var team = Guid.NewGuid();
        var installation = state.Installation.Id;
        var board = await db.WorkBoards.AsTracking().SingleAsync();
        board.WorkstreamId = project;
        board.TeamId = team;
        var supervisor = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true, EmployeeType = EmployeeType.Agent };
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
            EmployeeType = EmployeeType.Agent, AgentInstallationId = Guid.NewGuid(), ReportsToOrganizationUserId = supervisor.Id };
        board.ManagerOrganizationUserId = manager.Id;
        var worker = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
            EmployeeType = EmployeeType.Agent, AgentInstallationId = installation };
        stage.OrganizationUserId = worker.Id;
        var assignment = new WorkItemStageAssignment { Id = Guid.NewGuid(), StageKey = stageKey, WorkItemId = ticket.Id,
            OrganizationId = org, BoardId = board.Id, PrincipalKind = stage.PrincipalKind, AgentInstallationId = installation,
            OrganizationUserId = worker.Id };
        state.Policy.Stages.Single().MaximumAttempts = scenario == "exhausted" || inspection == "exhausted" ? 1 : 3;
        var assignments = new List<WorkItemStageAssignment> { assignment };
        var reviewer = cleanupCase == null ? null : AddSuccessor(db, state.Policy, assignment, team, assignments, "technical-review", "code-published");
        var advisory = routing == "advisory";
        var successor = routing == null ? null : AddSuccessor(db, state.Policy, assignment, team, assignments,
            advisory ? "independent-check" : routing == "development" ? routing : "specialist-execution", advisory ? "approved" : "rejected");
        if (fixtureUpdate == "exhausted") state.Policy.Stages.Single(s => s.Key == routing).MaximumAttempts = 1;
        run.AssignmentSnapshotJson = JsonSerializer.Serialize(assignments.Select(a => new { a.WorkItemId, a.StageKey,
            a.PrincipalKind, a.AgentInstallationId, a.OrganizationUserId }), JsonOptions);
        if (lockCase != null || inspection != null)
        {
            state.Policy.Stages.Single().InitialRetryDelaySeconds = 30;
            state.Policy.Stages.Single().MaximumRetryDelaySeconds = 300;
        }
        var now = DateTimeOffset.UtcNow;
        var process = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = installation,
            TickId = Guid.NewGuid(), QueuedAt = now, RuntimeDeadlineAt = now.AddMinutes(10) };
        var session = new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = org.ToString(), AgentInstallationId = installation,
            RuntimeInstanceId = process.Id, TickId = process.TickId };
        state.Installation.PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(),
            ManifestJson = """{"provides":[{"name":"work.execution.run"}]}""" };
        string[] capabilities = review ? [Sdk.GitMergeCapabilities.Review, Sdk.GitWorkspaceCapabilities.History] :
            [Sdk.GitWorkspaceCapabilities.Prepare, Sdk.GitWorkspaceCapabilities.Publish, Sdk.GitWorkspaceCapabilities.Sync];
        if (inspection is not (null or "revoked")) capabilities = [.. capabilities, Sdk.GitWorkspaceCapabilities.Inspect];
        state.Installation.Grant!.RequiredCapabilitiesJson = scenario == "revoked" ? "[]" : JsonSerializer.Serialize(capabilities);
        db.AddRange(state.Installation.PackageVersion, supervisor, manager, worker, assignment, process,
            new TeamRepositoryPolicy { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, RepositoryId = repo },
            new TeamMembership { Id = Guid.NewGuid(), OrganizationId = org, OrganizationUserId = worker.Id, TeamId = team },
            new WorkSprint { Id = run.SprintId, OrganizationId = org, BoardId = board.Id, Status = WorkSprintStatus.Active });
        ticket.SprintId = run.SprintId;
        item.ItemIdentifier = ticket.Identifier!;
        var plan = new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
            Status = "Active", ScopeRevision = 1, BranchesJson = JsonSerializer.Serialize(new[]
                { new W.WorkDeliveryBranchBinding(repo, "Story", null, "story", "main") }) };
        ticket.PlanningSpecificationJson = JsonSerializer.Serialize(new W.WorkItemPlanningSpecification([], ["Verify behavior"], []), JsonOptions);
        ticket.DeliverySpecificationJson = JsonSerializer.Serialize(new W.WorkItemDeliverySpecification(repo, [], ["Verify behavior"])
            { DeliveryPlanId = plan.Id, BaseBranch = "story" }, JsonOptions);
        plan.ScopesJson = JsonSerializer.Serialize(new[] { new W.WorkDeliveryScopeSnapshot("Story", null, board.Id,
            1, [ticket.Id], null!, []) { ChildPlanningRevisions = new Dictionary<Guid,long> { [ticket.Id] = ticket.PlanningRevision },
                ChildDeliveryDigests = new Dictionary<Guid,string> { [ticket.Id] = WorkDeliveryService.TaskDeliveryDigest(ticket, assignments) } } });
        var sha = new string('a', 40);
        var workspace = new SourceControlWorkspace { Id = Guid.NewGuid(), OrganizationId = org, WorkItemId = ticket.Id,
            RepositoryId = repo, AssignmentRevision = ticket.AssignmentRevision, AgentInstallationId = review ? Guid.NewGuid() : installation,
            Status = review ? SourceControlWorkspaceStatus.Published : SourceControlWorkspaceStatus.Ready };
        db.AddRange(plan, workspace);
        if (review) db.Add(new SourceControlPublication { Id = Guid.NewGuid(), OrganizationId = org, WorkspaceId = workspace.Id,
            RepositoryId = repo, CommitSha = scenario == "changed-publication" ? new string('d', 40) : sha, TargetBranch = "story" });
        await db.SaveChangesAsync();
        var protection = new EphemeralDataProtectionProvider();
        AgentWorkInbox Inbox() => new(db, protection, TimeProvider.System);
        WorkOrchestrator Restart() => new(db, Inbox(), new AgentAttentionInvalidationService(db, TimeProvider.System),
            new Runtime(db), [], TimeProvider.System, NullLogger<WorkOrchestrator>.Instance);
        async Task Pulse()
        {
            db.ChangeTracker.Clear();
            await Restart().PulseAsync();
        }
        await Dispatch(Restart(), state);
        var claim = await Inbox().ClaimAsync(session, default);
        Assert.NotNull(claim);
        var original = claim.Payload.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
        if (inspection != null)
        {
            await VerifyInspectionRecoveryAsync(inspection, db, protection, session, claim, original, workspace, worker.Id);
            return;
        }
        var observation = scenario == "mixed-review" ? "The repository diff conflicts with the reported file endings." : null;
        if (cleanupCase != null)
            observation = await RecordCleanupAsync(db, workspace, original, process.Id, sha, cleanupCase);
        var host = new AgentTestHost(new StoppedWorker(sha, scenario is "unmet" or "sequenced" or "mixed-review", observation, routing), new Sdk.AgentTestRuntime(),
            businessId: org.ToString(), installationId: installation.ToString());
        var blocked = await host.ExecuteCapabilityAsync(claim.Name, claim.Payload);
        Assert.True(blocked.Succeeded, blocked.Error);
        if (!review && cleanupCase == null)
        {
            workspace.CheckpointDigest = scenario == "different-tip" ? new string('c', 40) : sha;
            workspace.CheckpointRuntimeId = process.Id;
            workspace.CheckpointAt = DateTimeOffset.UtcNow;
            db.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), OrganizationId = org, IdentityVerified = true,
                ActorInstallationId = installation, ActorRuntimeInstanceId = scenario == "wrong-runtime" ? Guid.NewGuid() : process.Id,
                OccurredAt = DateTimeOffset.UtcNow, EventType = "agent.capability.executed", Outcome = "Failed",
                ErrorMessage = scenario == "permanent" ? "workspace.changed_tip: conflict (HTTP 409)." : "workspace.repository_busy: locked (HTTP 409).",
                MetadataJson = JsonSerializer.Serialize(new { capability = Sdk.GitWorkspaceCapabilities.Sync }),
                PayloadPreview = JsonSerializer.Serialize(new { arguments = new { workspaceId = workspace.Id, ticket.AssignmentRevision,
                    direction = "checkpoint", pushedCommitSha = sha } }, JsonOptions) });
            await db.SaveChangesAsync();
        }
        await Inbox().CompleteAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, new(true, blocked.Value, null), default);
        await Restart().PulseAsync();
        Assert.Equal(advisory ? WorkStageExecutionStatus.Completed : WorkStageExecutionStatus.Blocked,
            (await db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == stage.Id)).Status);
        var decisionId = Guid.NewGuid();
        if (review && !advisory)
        {
            var outcome = blocked.Value!.Value.Deserialize<W.WorkExecutionOutcomeV1>(JsonOptions)!;
            if (scenario == "unrelated") outcome = outcome with { AttemptId = Guid.NewGuid() };
            var decision = new WorkstreamDecisionRecord { Id = decisionId, OrganizationId = org, WorkstreamId = project,
                Status = W.DecisionStatuses.Decided, RequestedByOrganizationUserId = manager.Id, RequestedByInstallationId = manager.AgentInstallationId,
                DecidedByOrganizationUserId = supervisor.Id, Revision = 2, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
                SupersededByDecisionId = scenario == "superseded" ? Guid.NewGuid() : null,
                OptionsJson = JsonSerializer.Serialize(new[] { new W.DecisionOption("route", routing == null ? "Assign separately" : "Correct the reviewed candidate", "Keep verification") }),
                SelectedOptionId = "route", Rationale = routing == null ? "The separate finding has its own owner." : "Repair the fixture and verify again.",
                TypeDataJson = JsonSerializer.Serialize(new { contract = Sdk.RequirementDecisions.Contract, facts = new {
                    boardId = board.Id, workItemId = ticket.Id, stageId = stage.Id, latestOutcome = outcome } }, JsonOptions) };
            var other = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, Identifier = "GAME-2", BoardId = board.Id,
                SprintId = run.SprintId, Status = WorkTaskStatus.Ready };
            WorkItemComment Note(Guid id, string? kind) => new() { Id = Guid.NewGuid(), WorkItemId = id, OrganizationId = org,
                AuthorKind = GrantSubjectKind.AgentInstallation, AuthorSubjectId = manager.AgentInstallationId!.Value, Kind = kind,
                Body = $"See {decisionId:D}", IdempotencyKey = $"requirement-action:v1:{Guid.NewGuid():N}", CreatedAt = DateTimeOffset.UtcNow };
            var relay = Note(ticket.Id, routing == null ? "manager-decision" : relayKind);
            if (backlog)
            {
                other.SprintId = null;
                other.CreatedAt = DateTimeOffset.UtcNow;
                other.AccountableOrganizationUserId = supervisor.Id;
                other.Description = $"Separate work for {ticket.Id:D} under {decisionId:D}";
                if (scenario != "unlinked-backlog") relay.Body += $" linked to {other.Id:D}";
                db.WorkItemActivities.Add(new WorkItemActivity { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
                    WorkItemId = other.Id, ActorKind = GrantSubjectKind.AgentInstallation, EventType = "item.created",
                    ActorSubjectId = scenario == "wrong-creator" ? Guid.NewGuid() : manager.AgentInstallationId!.Value,
                    OccurredAt = DateTimeOffset.UtcNow });
            }
            if (routing != null) relay.Body = $"Repair the fixture. See {decisionId:D}";
            if (routing == "edited") relay.Revision++;
            db.AddRange(decision, other, relay);
            if (!backlog && scenario != "no-follow-through" && routing == null) db.Add(Note(other.Id, scenario == "sequenced" ? "sequencing" : null));
            await db.SaveChangesAsync();
            if (scenario == "sequenced")
            {
                await Pulse();
                Assert.Null(await Inbox().ClaimAsync(session, default));
                var sibling = await db.CoreWorkTasks.AsTracking().SingleAsync(t => t.Id == other.Id);
                sibling.Status = WorkTaskStatus.Completed;
                sibling.MergeCommitSha = new string('e', 40);
                db.Add(new WorkTaskIntegrationReceipt { Id = Guid.NewGuid(), OrganizationId = org, WorkItemId = sibling.Id,
                    RepositoryId = repo, PlanId = plan.Id, Status = "Completed", CandidateCommitSha = sibling.MergeCommitSha });
                await db.SaveChangesAsync();
            }
        }
        await Pulse();
        var first = await db.WorkExecutionAttempts.AsNoTracking().SingleAsync(a => a.Id == original.AttemptId);
        var replay = await Inbox().EnqueueAssignmentAsync(original, first.IdempotencyKey, default);
        Assert.Equal(claim.WorkId, replay.Id);
        await Pulse();
        var next = await Inbox().ClaimAsync(session, default);
        if (successor != null)
        {
            Assert.Null(next);
            var lease = await Inbox().ClaimAsync(successor, default);
            var notes = await db.WorkItemComments.Where(c => c.Kind == "review.follow-up").ToListAsync();
            Assert.Equal(advisory ? 2 : 1, notes.Count);
            Assert.All(notes, note => Assert.Equal(original.AttemptId.ToString(), note.CausationId));
            if (routing is not ("specialist-execution" or "development" or "advisory"))
            {
                Assert.Null(lease);
                Assert.Single(await db.WorkExecutionAttempts.ToListAsync());
                Assert.Equal(WorkStageExecutionStatus.Blocked, (await db.WorkStageExecutions.SingleAsync()).Status);
                return;
            }
            Assert.NotNull(lease);
            var handed = lease.Payload.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
            Assert.Equal(assignments[1].StageKey, handed.StageKey);
            Assert.Equal(original.AssignmentRevision + (advisory ? 0 : 1), handed.AssignmentRevision);
            if (!advisory)
            {
                var direction = Assert.Single(handed.Evidence, e => e.Kind == "manager-direction");
                Assert.Contains(decisionId.ToString(), direction.Value);
                Assert.Contains("Repair the fixture", direction.Value);
                Assert.Equal("blocked", JsonSerializer.Deserialize<W.WorkExecutionOutcomeV1>(first.ResultJson!, JsonOptions)!.OutcomeCode);
            }
            var receiver = new AgentTestHost(new AssignedWorker(assignments[1].OrganizationUserId!.Value), new Sdk.AgentTestRuntime(),
                businessId: org.ToString(), installationId: successor.AgentInstallationId.ToString());
            var receipt = await receiver.ExecuteCapabilityAsync(lease.Name, lease.Payload);
            Assert.Equal(handed.AttemptId, receipt.Value!.Value.GetProperty("attemptId").GetGuid());
            await Pulse();
            Assert.Equal(advisory ? 0 : 1, await db.WorkOrchestrationEvents.CountAsync(e => e.EventType == "stage.review.correction-directed"));
            Assert.Equal(2, await db.WorkExecutionAttempts.CountAsync());
            Assert.Null(await Inbox().ClaimAsync(successor, default));
            if (fixtureUpdate != null)
            {
                const string error = "R1.1: supply one regressionCommand and literal fixtureArguments without a second command.";
                var oldAuthor = new AgentTestHost(new StoppedWorker(sha, false, error), new Sdk.AgentTestRuntime(),
                    businessId: org.ToString(), installationId: successor.AgentInstallationId.ToString());
                var result = await oldAuthor.ExecuteCapabilityAsync(lease.Name, lease.Payload);
                Assert.Equal(error, result.Value!.Value.GetProperty("summary").GetString());
                db.Add(new AgentRunLog { Id = Guid.NewGuid(), OrganizationId = org, AgentInstallationId = successor.AgentInstallationId,
                    AgentWorkItemId = lease.WorkId, AgentPackageVersion = "1.0.0", StartedAt = DateTimeOffset.UtcNow });
                await db.SaveChangesAsync();
                await Inbox().CompleteAsync(successor, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, result.Value, null), default);
                await Pulse();
                Assert.Equal(WorkItemExecutionStatus.Blocked, (await db.WorkItemExecutions.SingleAsync()).Status);
                var installed = await db.AgentInstallations.AsTracking().Include(a => a.PackageVersion)
                    .SingleAsync(a => a.Id == successor.AgentInstallationId);
                installed.IsEnabled = true;
                installed.SetupState = PluginSetupState.Ready;
                installed.RevisionStatus = PluginRevisionStatus.Active;
                installed.ConfigurationSyncStatus = AgentConfigurationSyncStatus.Current;
                installed.UpdatedAt = DateTimeOffset.UtcNow;
                installed.PackageVersion!.Version = fixtureUpdate == "unchanged" ? "1.0.0" : "1.0.1";
                if (fixtureUpdate == "manual-hold") (await db.CoreWorkTasks.AsTracking().SingleAsync(t => t.Id == ticket.Id)).BlockReason = "Manual hold";
                if (fixtureUpdate == "superseded") (await db.WorkstreamDecisions.AsTracking().SingleAsync()).SupersededByDecisionId = Guid.NewGuid();
                await db.SaveChangesAsync();
                await Pulse();
                await Pulse();
                var newLease = await Inbox().ClaimAsync(successor, default);
                if (fixtureUpdate != "updated")
                {
                    Assert.Null(newLease);
                    Assert.Equal(WorkItemExecutionStatus.Blocked, (await db.WorkItemExecutions.SingleAsync()).Status);
                    return;
                }
                Assert.NotNull(newLease);
                var resumedAuthor = newLease.Payload.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
                Assert.Equal(handed.StageExecutionId, resumedAuthor.StageExecutionId);
                Assert.Equal(handed.AssignmentRevision, resumedAuthor.AssignmentRevision);
                Assert.Equal(2, resumedAuthor.Attempt);
                Assert.Equal(handed.Evidence.Single(e => e.Kind == "manager-direction"), resumedAuthor.Evidence.Single(e => e.Kind == "manager-direction"));
                var updated = new AgentTestHost(new AssignedWorker(assignments[1].OrganizationUserId!.Value), new Sdk.AgentTestRuntime(),
                    businessId: org.ToString(), installationId: successor.AgentInstallationId.ToString());
                var acceptedWork = await updated.ExecuteCapabilityAsync(newLease.Name, newLease.Payload);
                Assert.Equal(resumedAuthor.AttemptId, acceptedWork.Value!.Value.GetProperty("attemptId").GetGuid());
                await Pulse();
                Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.executor-update.recovery").ToListAsync());
                Assert.Null(await Inbox().ClaimAsync(successor, default));
                Assert.Equal(3, await db.WorkExecutionAttempts.CountAsync());
                Assert.Single(await db.WorkItemComments.Where(c => c.Kind == "review.follow-up").ToListAsync());
            }
            return;
        }
        if (cleanupCase != null)
        {
            Assert.Null(next);
            var lease = await Inbox().ClaimAsync(reviewer!, default);
            if (cleanupCase != "published")
            {
                Assert.Null(lease);
                Assert.Single(await db.WorkExecutionAttempts.ToListAsync());
                Assert.Equal(WorkStageExecutionStatus.Blocked, (await db.WorkStageExecutions.SingleAsync()).Status);
                return;
            }
            Assert.NotNull(lease);
            var reviewAssignment = lease.Payload.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
            Assert.Equal("technical-review", reviewAssignment.StageKey);
            Assert.Equal(original.AssignmentRevision, reviewAssignment.AssignmentRevision);
            Assert.Equal(1, reviewAssignment.Attempt);
            var submission = Assert.Single(reviewAssignment.PriorOutcomes);
            Assert.Equal(original.AttemptId, submission.AttemptId);
            Assert.Equal("code-published", submission.OutcomeCode);
            Assert.Equal(sha, submission.Output.GetProperty("commitSha").GetString());
            Assert.Equal(sha, Assert.Single(submission.Evidence, e => e.Kind == "commit").Value);
            var receiver = new AgentTestHost(new AssignedWorker(assignments[1].OrganizationUserId!.Value), new Sdk.AgentTestRuntime(),
                businessId: org.ToString(), installationId: reviewer!.AgentInstallationId.ToString());
            var receipt = await receiver.ExecuteCapabilityAsync(lease.Name, lease.Payload);
            Assert.Equal(reviewAssignment.AttemptId, receipt.Value!.Value.GetProperty("attemptId").GetGuid());
            await Pulse();
            var recovered = await db.WorkOrchestrationEvents.SingleAsync(e => e.EventType == "stage.publication.recovered");
            Assert.Equal(original.AttemptId, recovered.AttemptId);
            Assert.Contains("workspace.repository_busy", recovered.DataJson);
            Assert.Equal(2, await db.WorkExecutionAttempts.CountAsync());
            Assert.Single(await db.SourceControlPublications.ToListAsync());
            Assert.Null(await Inbox().ClaimAsync(reviewer, default));
            return;
        }
        if (!reworked && scenario is not ("busy" or "alternate-author" or "review" or "sequenced" or "mixed-review" or "linked-backlog"))
        {
            Assert.Null(next);
            Assert.Single(await db.WorkExecutionAttempts.ToListAsync());
            Assert.Equal(WorkStageExecutionStatus.Blocked, (await db.WorkStageExecutions.SingleAsync()).Status);
            return;
        }
        Assert.NotNull(next);
        var resumed = next.Payload.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
        Assert.Equal(original.StageExecutionId, resumed.StageExecutionId);
        Assert.Equal(original.AssignmentRevision, resumed.AssignmentRevision);
        Assert.Equal(2, resumed.Attempt);
        Assert.NotEqual(original.AttemptId, resumed.AttemptId);
        if (review)
        {
            var direction = Assert.Single(resumed.Evidence, e => e.Kind == "manager-direction");
            Assert.Contains(decisionId.ToString(), direction.Value);
            if (backlog) Assert.Contains("GAME-2", direction.Value);
            if (observation != null)
            {
                using var document = JsonDocument.Parse(direction.Value);
                var check = document.RootElement.GetProperty("unresolved")[0];
                Assert.False(check.GetProperty("satisfied").GetBoolean());
                Assert.Equal(observation, check.GetProperty("evidence").GetString());
                Assert.Equal("technical-review", resumed.StageKey);
                Assert.Null((await db.CoreWorkTasks.SingleAsync(t => t.Id == ticket.Id)).MergeCommitSha);
            }
        }
        else Assert.Equal(sha, (await db.SourceControlWorkspaces.SingleAsync()).CheckpointDigest);
        if (lockCase != null)
        {
            await VerifyInterruptedReviewAsync(lockCase, db, protection, session, next, resumed);
            return;
        }
        var fresh = new AgentTestHost(new AssignedWorker(worker.Id), new Sdk.AgentTestRuntime(),
            businessId: org.ToString(), installationId: installation.ToString());
        var accepted = await fresh.ExecuteCapabilityAsync(next.Name, next.Payload);
        Assert.Equal(resumed.AttemptId, accepted.Value!.Value.GetProperty("attemptId").GetGuid());
        await Pulse();
        Assert.Equal(WorkStageExecutionStatus.Running, (await db.WorkStageExecutions.SingleAsync()).Status);
        Assert.Equal(2, await db.WorkExecutionAttempts.CountAsync());
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.review.direction-received" ||
            e.EventType == "stage.checkpoint.recovered").ToListAsync());
        Assert.Null(await Inbox().ClaimAsync(session, default));
        if (!reworked) return;

        // Retain the actual ownership decision and its event. Model a new publication
        // after rework, when a different stage needs context but no recovery grant.
        await Inbox().CompleteAsync(session, next.WorkId, next.Attempt, next.LeaseToken, new(true, accepted.Value, null), default);
        var previous = await db.WorkStageExecutions.AsTracking().Include(s => s.Attempts)
            .Include(s => s.ItemExecution).ThenInclude(i => i!.WorkItem).SingleAsync();
        previous.Status = WorkStageExecutionStatus.Completed;
        previous.Attempts.Single(a => a.Id == resumed.AttemptId).Status = WorkExecutionAttemptStatus.Completed;
        var reentry = previous.ItemExecution!;
        reentry.WorkItem!.AssignmentRevision++;
        var corrected = new SourceControlWorkspace { Id = Guid.NewGuid(), OrganizationId = org, WorkItemId = ticket.Id,
            RepositoryId = repo, AssignmentRevision = reentry.WorkItem.AssignmentRevision,
            AgentInstallationId = workspace.AgentInstallationId, Status = SourceControlWorkspaceStatus.Published };
        db.AddRange(corrected, new SourceControlPublication { Id = Guid.NewGuid(), OrganizationId = org,
            WorkspaceId = corrected.Id, RepositoryId = repo, CommitSha = new string('e', 40), TargetBranch = "story" });
        reentry.Status = WorkItemExecutionStatus.Pending;
        var replacement = new WorkStageExecution { Id = Guid.NewGuid(), StageKey = stageKey, ItemExecutionId = item.Id,
            Traversal = ++reentry.Traversal, StageType = previous.StageType, PrincipalKind = previous.PrincipalKind,
            AgentInstallationId = installation, OrganizationUserId = worker.Id, Status = WorkStageExecutionStatus.Pending };
        db.Add(replacement);
        if (scenario == "reworked-superseded")
            (await db.WorkstreamDecisions.AsTracking().SingleAsync()).SupersededByDecisionId = Guid.NewGuid();
        await db.SaveChangesAsync();
        await Pulse();
        var later = await Inbox().ClaimAsync(session, default);
        Assert.NotNull(later);
        var laterReview = later.Payload.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
        Assert.Equal(replacement.Id, laterReview.StageExecutionId);
        Assert.Equal(1, laterReview.Attempt);
        Assert.Equal(corrected.AssignmentRevision, laterReview.AssignmentRevision);
        var historical = laterReview.Evidence.SingleOrDefault(e => e.Kind == "manager-direction");
        if (scenario == "reworked-superseded") Assert.Null(historical);
        else
        {
            Assert.NotNull(historical);
            using var data = JsonDocument.Parse(historical.Value);
            Assert.True(data.RootElement.GetProperty("historyOnly").GetBoolean());
            Assert.Equal(decisionId, data.RootElement.GetProperty("id").GetGuid());
            Assert.Equal(sha, data.RootElement.GetProperty("sourceCommitSha").GetString());
        }
        var afterRepair = new AgentTestHost(new AssignedWorker(worker.Id), new Sdk.AgentTestRuntime(),
            businessId: org.ToString(), installationId: installation.ToString());
        var pickedUp = await afterRepair.ExecuteCapabilityAsync(later.Name, later.Payload);
        Assert.Equal(laterReview.AttemptId, pickedUp.Value!.Value.GetProperty("attemptId").GetGuid());
        await Pulse();
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.review.direction-received").ToListAsync());
        Assert.Null(await Inbox().ClaimAsync(session, default));
    }
}
