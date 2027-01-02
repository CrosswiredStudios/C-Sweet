using System.Text.Json;
using CSweet.Application.SourceControl;
using CSweet.Contracts.SourceControl;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class WorkDispatchRecoveryTests
{
    internal const string VerificationCriterion = "In Chromium, let the ball pass below the paddle; PASS if lives decrease by exactly one and the updated lives value is visible, and FAIL if lives stay unchanged or change by a different amount.";
    internal const string VerificationSource = "97a2f82be5495bfa4aaf1a2a6f2d9390b003e66f";
    internal const string VerificationTarget = "9b2d5a3995882612b65f7bca9436dd0581c598e9";

    internal static readonly string IntegratedSha = new('c', 40);
    private sealed class VerificationGit(string candidate, string source, string target) : ITrustedSourceControlHostClient
    {
        public int Promotions { get; private set; }
        public Task<DeliveryBranchResult> DeliveryBranchAsync(DeliveryBranchOperation request, CancellationToken ct = default)
        {
            Assert.Equal(source, request.ExpectedSourceSha);
            if (request.Operation == "preflight")
                return Task.FromResult(new DeliveryBranchResult(source, target, null) { Mergeable = true });
            Assert.Equal(target, request.ExpectedTargetSha);
            if (request.Operation == "promote")
            {
                Assert.Equal(candidate, request.CandidateCommitSha);
                Promotions++;
            }
            return Task.FromResult(new DeliveryBranchResult(source, target,
                request.Operation is "candidate" or "promote" ? candidate : null, request.Operation == "promote"));
        }
        public Task<TrustedWorkspaceSnapshot> PrepareWorkspaceAsync(TrustedWorkspaceSnapshotRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TrustedInstallationDescriptor> DescribeInstallationAsync(long installationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<TrustedRepositoryDescriptor>> ListRepositoriesAsync(long installationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TrustedMergeResult> MergeAsync(TrustedMergeRequest request, CancellationToken ct = default) => throw new NotSupportedException();
    }

    internal static async Task ExerciseVerification(string scenario,
        Func<Shared.WorkExecutionAssignment, Shared.WorkItem, Guid, Task<Shared.WorkExecutionOutcomeV1>> respond,
        Shared.WorkItemPlanningSpecification? journey = null, string? candidate = null,
        Guid? repository = null, string source = VerificationSource, string? target = null,
        JsonElement? retainedMeasurement = null,
        Func<Guid, Guid, Shared.WorkSprintExecutionResponse, Task>? onProcessingHold = null)
    {
        await using var db = CreateDb();
        var state = await Seed(db, 2, "technical-review");
        var json = JsonSerializerOptions.Web;
        var interrupted = scenario.StartsWith("lease-", StringComparison.Ordinal);
        var run = state.Execution;
        var org = run.OrganizationId;
        var board = await db.WorkBoards.SingleAsync();
        var project = Guid.NewGuid();
        var team = Guid.NewGuid();
        var repo = repository ?? Guid.NewGuid();
        board.WorkstreamId = project;
        board.TeamId = team;
        var item = state.Stage.ItemExecution!;
        var ticket = item.WorkItem!;
        item.Traversal = state.Stage.Traversal = 1;
        ticket.SprintId = run.SprintId;
        ticket.PlanningRevision = 2;
        item.ItemIdentifier = ticket.Identifier = "TEST-17";
        ticket.Title = journey == null ? "Lose a life when ball passes paddle" : "One action restores the pristine session";
        var now = DateTimeOffset.UtcNow;
        // A failed QA attempt on the previous traversal is context only. It cannot satisfy
        // either this source measurement or the eventual verdict on the integrated commit.
        var previous = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = item.Id,
            StageKey = "quality", StageType = WorkOrchestrationStageType.AgentExecution, Traversal = 0,
            Status = WorkStageExecutionStatus.Completed, LastOutcomeCode = "failed", CompletedAt = now };
        var previousAttempt = Guid.NewGuid();
        previous.Attempts.Add(new() { Id = previousAttempt, StageExecutionId = previous.Id,
            Attempt = 1, Status = WorkExecutionAttemptStatus.Completed, CompletedAt = now,
            ResultJson = JsonSerializer.Serialize(new Shared.WorkExecutionOutcomeV1(previous.Id, previousAttempt,
                "Completed", "failed", "Rendered lives changed, but the earlier observation record is stale.",
                JsonSerializer.SerializeToElement(new { observed = "20 recorded, 27 current" }),
                [new("commit", "Prior integration", VerificationTarget)], []), json) });
        db.Add(previous);
        var digest = new string('a', 64);
        var protection = new EphemeralDataProtectionProvider();
        var clock = new McpAgentSessionServiceTests.MutableTimeProvider(now);
        TimeProvider time = interrupted ? clock : TimeProvider.System;
        var inbox = new AgentWorkInbox(db, protection, time);
        candidate ??= IntegratedSha;
        var git = new VerificationGit(candidate, source, target ?? new string('d', 40));
        WorkOrchestrator Restart() => new(db, new AgentWorkInbox(db, protection, time),
            null!, new Runtime(db), [new TaskIntegrationWorkActionExecutor(db, git, time)], time, NullLogger<WorkOrchestrator>.Instance);
        async Task Pulse()
        {
            if (interrupted) clock.Advance(TimeSpan.FromMilliseconds(10));
            db.ChangeTracker.Clear();
            await (Task)typeof(WorkOrchestrator).GetMethod("ReconcileExecutionAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(Restart(), [run.Id, CancellationToken.None])!;
        }
        static string Manifest(params string[] skills) => JsonSerializer.Serialize(new {
            provides = new[] { new { name = Shared.WorkManagementCapabilityNames.ExecutionRun } },
            rolePolicy = new { specializationKeys = skills } });
        WorkItemStageAssignment Assign(string stage, string role, AgentInstallation installation)
        {
            var employee = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
                EmployeeType = EmployeeType.Agent, AgentInstallationId = installation.Id };
            installation.BusinessId = org.ToString();
            installation.IsEnabled = true;
            installation.SetupState = PluginSetupState.Ready;
            installation.ConfigurationSyncStatus = AgentConfigurationSyncStatus.Current;
            installation.RevisionStatus = PluginRevisionStatus.Active;
            var skill = stage == "technical-review" ? Shared.ReviewVerification.ReviewerSkill : Shared.ReviewVerification.VerifierSkill;
            installation.Grant ??= ExecutionGrant();
            installation.PackageVersion = new() { Id = Guid.NewGuid(),
                ManifestJson = scenario == "fresh" ? Manifest(skill) : Manifest() };
            db.Add(installation.PackageVersion);
            if (installation != state.Installation) db.Add(installation);
            db.AddRange(employee, new TeamMembership { Id = Guid.NewGuid(), TeamId = team, OrganizationId = org, OrganizationUserId = employee.Id });
            return new() { Id = Guid.NewGuid(), StageKey = stage, WorkItemId = ticket.Id, BoardId = board.Id,
                OrganizationId = org, OrganizationUserId = employee.Id, AgentInstallationId = installation.Id,
                PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation,
                RequirementsJson = JsonSerializer.Serialize(new Shared.WorkAssignmentRequirements(role, [], [], ["work.execution.run"]), json),
                SelectionEvidenceJson = JsonSerializer.Serialize(new Shared.WorkAssignmentSelectionEvidence(installation.Id, 1, digest, [], digest, now), json) };
        }
        var reviewer = Assign("technical-review", "game-technical-director", state.Installation);
        var verifier = Assign("quality", "game-quality-assurance", new() { Id = Guid.NewGuid() });
        if (journey != null)
            db.Set<AgentInstallationGrant>().Local.Single(g => g.AgentInstallationId == verifier.AgentInstallationId).RequiredCapabilitiesJson =
                JsonSerializer.Serialize(new[] { CSweet.Agent.SDK.GitWorkspaceCapabilities.Prepare, CSweet.Agent.SDK.GitWorkspaceCapabilities.Inspect });
        var author = Assign("specialist-execution", "game-engineer", new() { Id = Guid.NewGuid() });
        var assignments = new[] { reviewer, verifier, author };
        state.Stage.OrganizationUserId = reviewer.OrganizationUserId;
        db.AddRange(assignments);
        run.AssignmentSnapshotJson = JsonSerializer.Serialize(assignments.Select(a => new { a.WorkItemId, a.StageKey,
            a.PrincipalKind, a.AgentInstallationId, a.OrganizationUserId, a.RequirementsJson, a.SelectionEvidenceJson }), json);
        state.Policy.Stages.Single().MaximumAttempts = 3;
        foreach (var stage in new[] { "quality", "specialist-execution", "task-integration", "done" })
        {
            var definition = new WorkOrchestrationStage { Id = Guid.NewGuid(), Key = stage, Name = stage, TimeoutSeconds = 300,
                MaximumAttempts = stage == "quality" && scenario == "lease-exhausted" ? 1 : 3, Type = stage switch
                {
                    "task-integration" => WorkOrchestrationStageType.TrustedPlatformAction,
                    "done" => WorkOrchestrationStageType.Terminal,
                    _ => WorkOrchestrationStageType.AgentExecution
                }, IsSuccessfulTerminal = stage == "done",
                PlatformAction = stage == "task-integration" ? TaskIntegrationWorkActionExecutor.ActionName : null, PolicyRevisionId = state.Policy.Id };
            db.Add(definition);
        }
        foreach (var (code, to) in new[] { ("approved", "task-integration"), ("rejected", "specialist-execution") })
            db.Add(new WorkOrchestrationTransition { Id = Guid.NewGuid(), FromStageKey = "technical-review",
                OutcomeCode = code, ToStageKey = to, PolicyRevisionId = state.Policy.Id });
        db.AddRange(new WorkOrchestrationTransition { Id = Guid.NewGuid(), FromStageKey = "task-integration",
            OutcomeCode = "merged", ToStageKey = "quality", PolicyRevisionId = state.Policy.Id },
            new WorkOrchestrationTransition { Id = Guid.NewGuid(), FromStageKey = "quality",
            OutcomeCode = "passed", ToStageKey = "done", PolicyRevisionId = state.Policy.Id });
        var artifact = new Artifact { Id = Guid.NewGuid(), OrganizationId = org, DocumentType = "brief" };
        var revision = new ArtifactRevision { Id = Guid.NewGuid(), OrganizationId = org, ArtifactId = artifact.Id,
            ContentSha256 = digest, Status = ArtifactRevisionStatus.Accepted };
        var package = new ArtifactPackage { Id = Guid.NewGuid(), OrganizationId = org, Status = ArtifactDocumentStatus.Approved,
            AcceptedAt = now, Members = [new() { Id = Guid.NewGuid(), ArtifactId = artifact.Id, AcceptedRevisionId = revision.Id }] };
        Shared.ArtifactPackageMemberDigest[] members = [new(artifact.Id, revision.Id, "brief", digest)];
        var planning = new Shared.WorkItemPlanningSpecification(["Implement a single life decrement on a miss."], [VerificationCriterion], [])
        {
            Verifications = [new(Shared.WorkItemVerificationKinds.BrowserSmoke) { RequireCanvas = true },
                new(Shared.WorkItemVerificationKinds.BrowserInteraction) { CriterionIndexes = [0] }],
            ArtifactPackageDigest = new(package.Id, 1, Shared.ArtifactPackageDigestCalculator.Calculate(package.Id, 1, members), now, members)
        };
        if (journey != null) planning = journey with { ArtifactPackageDigest = planning.ArtifactPackageDigest };
        ticket.PlanningSpecificationJson = JsonSerializer.Serialize(planning, json);
        var plan = new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, ScopeRevision = 1,
            Status = "Active", BranchesJson = JsonSerializer.Serialize(new[] { new Shared.WorkDeliveryBranchBinding(repo, "Story", null, "story", "main") }) };
        var delivery = new Shared.WorkItemDeliverySpecification(repo, journey?.Requirements ?? ["Build"], planning.AcceptanceCriteria)
            { DeliveryPlanId = plan.Id, BaseBranch = "story", DeliveryKind = "Code" };
        ticket.DeliverySpecificationJson = JsonSerializer.Serialize(delivery, json);
        plan.ScopesJson = JsonSerializer.Serialize(new[] { new Shared.WorkDeliveryScopeSnapshot("Story", null, board.Id,
            1, [ticket.Id], null!, []) { ChildPlanningRevisions = new Dictionary<Guid,long> { [ticket.Id] = ticket.PlanningRevision },
                ChildDeliveryDigests = new Dictionary<Guid,string> { [ticket.Id] = WorkDeliveryService.TaskDeliveryDigest(ticket, assignments) } } });
        var workspace = new SourceControlWorkspace { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, RepositoryId = repo,
            WorkItemId = ticket.Id, AssignmentRevision = 2, AgentInstallationId = author.AgentInstallationId!.Value };
        var publication = new SourceControlPublication { Id = Guid.NewGuid(), OrganizationId = org, RepositoryId = repo, WorkspaceId = workspace.Id,
            Status = SourceControlPublicationStatus.AwaitingValidation, CommitSha = source, TargetBranch = "story", TicketBranch = "task" };
        db.AddRange(artifact, revision, package, plan, workspace, publication,
            new SourceControlRepository { Id = repo, OrganizationId = org, Status = SourceControlRepositoryStatus.Ready,
                Connection = new() { Id = Guid.NewGuid(), OrganizationId = org, Provider = SourceControlProvider.InternalGit,
                    Status = SourceControlConnectionStatus.Connected } },
            new ProjectEnvironments { WorkstreamId = project, OrganizationId = org,
                AssessmentRepositoryId = repo, ReadinessStatus = "SourceOnly" },
            new WorkSprint { Id = run.SprintId, BoardId = board.Id, OrganizationId = org, Status = WorkSprintStatus.Active },
            new TeamRepositoryPolicy { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, RepositoryId = repo },
            new Workstream { Id = project, OrganizationId = org, Status = WorkstreamStatus.Active },
            new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, TeamId = team });
        await db.SaveChangesAsync();
        var current = JsonSerializer.Deserialize<Shared.WorkItem>("{}")! with
        {
            Id = ticket.Id, Title = ticket.Title, PlanningRevision = 2, Planning = planning, Delivery = delivery,
            StageAssignments = assignments.Select(a => new Shared.WorkStageAssignment(a.StageKey, "AgentInstallation",
                AgentInstallationId: a.AgentInstallationId)).ToArray()
        };
        async Task<Shared.WorkExecutionOutcomeV1> Deliver(WorkItemStageAssignment actor, string stage)
        {
            var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = actor.AgentInstallationId!.Value,
                TickId = Guid.NewGuid(), QueuedAt = time.GetUtcNow(), RuntimeDeadlineAt = time.GetUtcNow().AddMinutes(10) };
            db.Add(runtime);
            await db.SaveChangesAsync();
            var session = new McpAgentSession { Id = Guid.NewGuid(), AgentInstallationId = runtime.AgentInstallationId,
                RuntimeInstanceId = runtime.Id, TickId = runtime.TickId, OrganizationId = org.ToString() };
            var claim = await inbox.ClaimAsync(session, default);
            Assert.NotNull(claim);
            Assert.Equal(Shared.WorkManagementCapabilityNames.ExecutionRun, claim.Name);
            var assignment = claim.Payload.Deserialize<Shared.WorkExecutionAssignment>(json)!;
            Assert.Equal(stage, assignment.StageKey);
            Assert.Equal(runtime.AgentInstallationId, assignment.AgentInstallationId);
            Assert.Equal(WorkExecutionAttemptStatus.Running, (await db.WorkExecutionAttempts.SingleAsync(a => a.Id == assignment.AttemptId)).Status);
            if (stage == Shared.ReviewVerification.Stage)
            {
                var grants = await db.ScopedActionGrants.Where(g => g.SubjectId == runtime.AgentInstallationId && g.RevokedAt == null)
                    .Select(g => g.Action).ToListAsync();
                Assert.Contains(CSweet.Agent.SDK.GitWorkspaceCapabilities.Prepare, grants);
                Assert.DoesNotContain(CSweet.Agent.SDK.GitWorkspaceCapabilities.Publish, grants);
                Assert.DoesNotContain(CSweet.Agent.SDK.GitMergeCapabilities.Authorize, grants);
            }
            var pending = respond(assignment, current, publication.Id);
            if (scenario == "retained-live")
            {
                // Match the runtime's lease renewal while Chromium and inference run.
                using var tick = new PeriodicTimer(AgentWorkInbox.LeaseDuration / 2);
                while (!pending.IsCompleted && await Task.WhenAny(pending, tick.WaitForNextTickAsync().AsTask()) != pending)
                    await inbox.RenewAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, default);
            }
            var outcome = await pending;
            if (stage == "technical-review" && (scenario == "decision" || scenario == "legacy-schema-decision" && assignment.Attempt == 2))
                outcome = outcome with { Diagnostics = [Shared.WorkExecutionDiagnostics.DecisionRequired] };
            if (stage == Shared.ReviewVerification.Stage && scenario == "foreign-measurement")
                outcome = outcome with { Evidence = [new("commit", "Stale workspace", VerificationTarget)] };
            await inbox.CompleteAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken,
                new(true, JsonSerializer.SerializeToElement(outcome, json), null), default);
            return outcome;
        }
        await Dispatch(Restart(), state);
        if (journey != null)
        {
            var approved = await Deliver(reviewer, "technical-review");
            Assert.Equal("approved", approved.OutcomeCode);
            await Pulse();
            await Pulse();
            Assert.Equal("quality", (await db.WorkItemExecutions.SingleAsync()).CurrentStageKey);
            Assert.Equal(candidate, (await db.WorkTaskIntegrationReceipts.SingleAsync()).CandidateCommitSha);
            var stopped = await Deliver(verifier, "quality");
            Assert.True(stopped.OutcomeCode == "blocked", stopped.Summary);
            if (scenario == "changed-candidate")
                (await db.CoreWorkTasks.SingleAsync()).MergeCommitSha = VerificationTarget;
            if (scenario == "revoked")
                (await db.Set<AgentInstallationGrant>().SingleAsync(g => g.AgentInstallationId == verifier.AgentInstallationId))
                    .RequiredCapabilitiesJson = "[]";
            if (scenario == "exhausted")
                (await db.WorkOrchestrationStages.SingleAsync(s => s.Key == "quality")).MaximumAttempts = 1;
            await db.SaveChangesAsync();
            await Pulse();
            await Pulse();
            await Pulse();
            if (scenario is not ("fresh" or "repeat") && retainedMeasurement == null)
            {
                Assert.Equal(WorkTaskStatus.Blocked, (await db.CoreWorkTasks.SingleAsync()).Status);
                Assert.Equal(1, await db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId == stopped.StageExecutionId));
                Assert.Empty(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.qa-journey.recovered").ToListAsync());
                return;
            }
            var recovered = await db.WorkOrchestrationEvents.SingleAsync(e => e.EventType == "stage.qa-journey.recovered");
            Assert.Equal(stopped.AttemptId, recovered.AttemptId);
            Assert.Equal(stopped.StageExecutionId, recovered.StageExecutionId);
            Assert.Empty(await db.SourceControlValidations.ToListAsync());
            if (retainedMeasurement is { } record)
            {
                var second = await Deliver(verifier, "quality");
                Assert.Equal("Blocked", second.Disposition);
                var identity = record.GetProperty("payload").GetProperty("Identity").GetString();
                db.PluginOperationalStates.Add(new PluginOperationalState { Id = Guid.NewGuid(), OrganizationId = org,
                    AgentInstallationId = verifier.AgentInstallationId!.Value, Kind = "agent-operating-state",
                    ExternalKey = $"qa-checks:{second.StageExecutionId:N}:{identity}:local", PayloadJson = record.GetRawText() });
                if (scenario == "measurement-exhausted")
                    (await db.WorkOrchestrationStages.SingleAsync(s => s.Key == "quality")).MaximumAttempts = 2;
                await db.SaveChangesAsync();
                await Pulse();
                await Pulse();
                var corrections = await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.qa-measurement.recovered").ToListAsync();
                if (scenario is not ("retained-live" or "measurement"))
                {
                    Assert.Empty(corrections);
                    Assert.Equal(WorkTaskStatus.Blocked, (await db.CoreWorkTasks.SingleAsync()).Status);
                    Assert.Equal(2, await db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId == stopped.StageExecutionId));
                    return;
                }
                Assert.Equal(second.AttemptId, Assert.Single(corrections).AttemptId);
                Assert.Equal(stopped.StageExecutionId, corrections.Single().StageExecutionId);
            }
            var passed = await Deliver(verifier, "quality");
            Assert.Equal(stopped.StageExecutionId, passed.StageExecutionId);
            await Pulse();
            await Pulse();
            var completed = await db.CoreWorkTasks.SingleAsync();
            Assert.Equal(1, git.Promotions);
            var expectedAttempts = retainedMeasurement != null ? 3 : 2;
            Assert.Equal(expectedAttempts, await db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId == stopped.StageExecutionId));
            Assert.Equal(expectedAttempts + 2, await db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId != previous.Id));
            Assert.Single(await db.SourceControlPublications.ToListAsync());
            Assert.Single(await db.WorkTaskIntegrationReceipts.ToListAsync());
            Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.qa-journey.recovered").ToListAsync());
            if (scenario == "repeat")
            {
                Assert.Equal(WorkTaskStatus.Blocked, completed.Status);
                Assert.Empty(await db.SourceControlValidations.ToListAsync());
                return;
            }
            Assert.True(passed.OutcomeCode == "passed", passed.Summary);
            Assert.True(completed.Status == WorkTaskStatus.Completed, completed.Status + " " + completed.BlockReason);
            var receipt = await db.SourceControlValidations.SingleAsync();
            Assert.Equal(candidate, receipt.CommitSha);
            Assert.Equal(SourceControlValidationStatus.Passed, receipt.Status);
            return;
        }
        var blocked = await Deliver(reviewer, "technical-review");
        Assert.Equal(scenario != "decision", WorkOrchestrator.IsVerificationRequest(blocked, 1));
        await Pulse();
        if (scenario != "fresh")
        {
            Assert.Equal(WorkTaskStatus.Blocked, (await db.CoreWorkTasks.SingleAsync()).Status);
            Assert.Single(await db.WorkExecutionAttempts.Where(a => a.StageExecutionId != previous.Id).ToListAsync());
        }
        foreach (var actor in await db.AgentInstallations.Include(i => i.PackageVersion).ToListAsync())
        {
            var skill = actor.Id == reviewer.AgentInstallationId ? Shared.ReviewVerification.ReviewerSkill :
                actor.Id == verifier.AgentInstallationId && scenario != "old-qa" ? Shared.ReviewVerification.VerifierSkill : "";
            actor.PackageVersion!.ManifestJson = Manifest(skill);
        }
        if (scenario == "paused") (await db.WorkSprints.SingleAsync()).Status = WorkSprintStatus.Paused;
        if (scenario == "superseded") (await db.SourceControlPublications.SingleAsync()).Status = SourceControlPublicationStatus.Superseded;
        await db.SaveChangesAsync();
        await Pulse();
        await Pulse();
        if (scenario is "old-qa" or "paused" or "superseded" or "decision")
        {
            Assert.Single(await db.WorkExecutionAttempts.Where(a => a.StageExecutionId != previous.Id).ToListAsync());
            return;
        }
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "review.verification.requested").ToListAsync());
        if (interrupted)
        {
            var actor = verifier.AgentInstallationId!.Value;
            var lost = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = actor,
                TickId = Guid.NewGuid(), QueuedAt = now, RuntimeDeadlineAt = now.AddMinutes(10) };
            db.Add(lost);
            await db.SaveChangesAsync();
            var session = new McpAgentSession { Id = Guid.NewGuid(), AgentInstallationId = actor,
                RuntimeInstanceId = lost.Id, TickId = lost.TickId, OrganizationId = org.ToString() };
            var claim = await inbox.ClaimAsync(session, default);
            Assert.NotNull(claim);
            var assignment = claim.Payload.Deserialize<Shared.WorkExecutionAssignment>(json)!;
            Assert.Equal(Shared.ReviewVerification.Stage, assignment.StageKey);
            Assert.Equal(actor, assignment.AgentInstallationId);
            await Pulse();
            var work = await db.AgentWorkItems.SingleAsync(w => w.Id == claim.WorkId);
            clock.Advance(work.DeadlineAt - clock.GetUtcNow() + TimeSpan.FromSeconds(1));
            var check = await db.WorkStageExecutions.Include(s => s.ItemExecution)!.ThenInclude(i => i!.WorkItem)
                .SingleAsync(s => s.Id == assignment.StageExecutionId);
            Assert.Equal(WorkStageExecutionStatus.Running, check.Status);
            var priorFault = scenario is "lease-faulted" or "lease-reassigned";
            if (priorFault)
            {
                // Retained pre-upgrade state after the missing synthetic policy key faulted acceptance.
                var stopped = check.ItemExecution!;
                var card = stopped.WorkItem!;
                check.Status = WorkStageExecutionStatus.Blocked;
                stopped.Status = WorkItemExecutionStatus.Blocked;
                card.Status = WorkTaskStatus.Blocked;
                check.LastError = stopped.BlockedReason = card.BlockReason = "Workflow fault";
                check.LastOutcomeCode = WorkOrchestrator.Faulted;
                check.UpdatedAt = clock.GetUtcNow();
                db.WorkOrchestrationEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = org,
                    BoardId = board.Id, SprintExecutionId = run.Id, ItemExecutionId = stopped.Id,
                    StageExecutionId = check.Id, AttemptId = assignment.AttemptId, EventType = "stage.faulted",
                    IdempotencyKey = $"fault:{check.Id:N}:{run.PolicyRevisionId:N}:{card.Revision}:Accept.InvalidOperationException",
                    OccurredAt = check.UpdatedAt, DataJson = JsonSerializer.Serialize(new { card.AssignmentRevision }, json) });
                card.Revision++;
                if (scenario == "lease-reassigned") card.AssignmentRevision++;
            }
            await db.SaveChangesAsync();
            await Pulse();
            await Pulse();
            var rest = await db.WorkStageExecutions.Include(s => s.Attempts).SingleAsync(s => s.Id == check.Id);
            if (scenario == "lease-reassigned")
            {
                Assert.Equal(WorkOrchestrator.Faulted, rest.LastOutcomeCode);
                Assert.Single(rest.Attempts);
                Assert.Empty(await db.WorkOrchestrationEvents.Where(e => e.EventType == "review.verification.expiry-reconciled").ToListAsync());
                return;
            }
            Assert.Equal(AgentWorkStatus.DeadLetter, (await db.AgentWorkItems.SingleAsync(w => w.Id == claim.WorkId)).Status);
            Assert.Equal("lease_expired", (await db.AgentWorkAttempts.SingleAsync(a => a.AgentWorkItemId == claim.WorkId)).Error);
            Assert.Equal(priorFault ? 1 : 0, await db.WorkOrchestrationEvents.CountAsync(e => e.EventType == "review.verification.expiry-reconciled"));
            if (scenario == "lease-exhausted")
            {
                Assert.Equal(WorkStageExecutionStatus.Failed, rest.Status);
                Assert.Single(rest.Attempts);
                return;
            }
            Assert.Equal(WorkStageExecutionStatus.Backoff, rest.Status);
            clock.Advance(rest.RetryAt!.Value - clock.GetUtcNow());
            var retained = scenario.StartsWith("lease-retained-", StringComparison.Ordinal);
            if (retained || scenario == "lease-refreshing")
            {
                (await db.AgentInstallations.SingleAsync(i => i.Id == actor)).ConfigurationSyncStatus =
                    AgentConfigurationSyncStatus.Refreshing;
                if (retained)
                {
                    var stopped = await db.WorkItemExecutions.Include(i => i.WorkItem).SingleAsync(i => i.Id == rest.ItemExecutionId);
                    var card = stopped.WorkItem!;
                    rest.Status = WorkStageExecutionStatus.Blocked;
                    stopped.Status = WorkItemExecutionStatus.Blocked;
                    card.Status = WorkTaskStatus.Blocked;
                    rest.LastError = stopped.BlockedReason = card.BlockReason =
                        "The verification assignment, publication or authority changed. Reconcile the current review.";
                    if (scenario == "lease-retained-reassigned") card.AssignmentRevision++;
                    if (scenario == "lease-retained-superseded")
                        (await db.SourceControlPublications.SingleAsync()).Status = SourceControlPublicationStatus.Superseded;
                    if (scenario == "lease-retained-hold") card.BlockReason = "Awaiting a separate decision.";
                }
                await db.SaveChangesAsync();
                await Pulse();
                await Pulse();
                var waiting = await db.WorkStageExecutions.Include(s => s.Attempts).SingleAsync(s => s.Id == check.Id);
                Assert.Single(waiting.Attempts);
                Assert.Equal(retained ? WorkStageExecutionStatus.Blocked : WorkStageExecutionStatus.Pending, waiting.Status);
                if (!retained)
                    Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.StageExecutionId == check.Id &&
                        e.EventType == "stage.prerequisite.missing").ToListAsync());
                (await db.AgentInstallations.SingleAsync(i => i.Id == actor)).ConfigurationSyncStatus =
                    AgentConfigurationSyncStatus.Current;
                await db.SaveChangesAsync();
            }
            await Pulse();
            await Pulse();
            var attempts = await db.WorkExecutionAttempts.Where(a => a.StageExecutionId == check.Id).ToListAsync();
            Assert.Equal(scenario == "lease-retained-refresh" ? 1 : 0, await db.WorkOrchestrationEvents
                .CountAsync(e => e.EventType == "review.verification.authority-revalidated"));
            if (retained && scenario != "lease-retained-refresh")
            {
                Assert.Single(attempts);
                Assert.Equal(WorkStageExecutionStatus.Blocked, (await db.WorkStageExecutions.SingleAsync(s => s.Id == check.Id)).Status);
                return;
            }
            Assert.Equal(2, attempts.Count);
            Assert.Single(attempts, a => a.AgentWorkItemId != claim.WorkId && a.Status == WorkExecutionAttemptStatus.Pending);
            Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "review.verification.requested").ToListAsync());
        }
        var measured = await Deliver(verifier, Shared.ReviewVerification.Stage);
        Assert.Equal(Shared.ReviewVerification.Measured, measured.OutcomeCode);
        await Pulse();
        await Pulse();
        if (scenario == "foreign-measurement")
        {
            Assert.Empty(await db.WorkOrchestrationEvents.Where(e => e.EventType == "review.verification.measured").ToListAsync());
            Assert.Empty(await db.WorkTaskIntegrationReceipts.ToListAsync());
            Assert.Single(await db.WorkExecutionAttempts.Where(a => a.StageExecutionId == state.Stage.Id).ToListAsync());
            return;
        }
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "review.verification.measured").ToListAsync());
        Assert.Empty(await db.SourceControlValidations.ToListAsync());
        var schemaFailure = scenario.StartsWith("legacy-schema", StringComparison.Ordinal);
        if (schemaFailure)
        {
            var denied = await Deliver(reviewer, "technical-review");
            Assert.Equal("blocked", denied.OutcomeCode);
            Assert.Equal("Technical review could not invoke git.merge.review.v2 (ValidationFailed): JSON Schema validation failed: $.includeSourceContext is not allowed.",
                denied.Output.GetProperty("reviewProcessingError").GetString());
            if (scenario == "legacy-schema-superseded")
                (await db.SourceControlPublications.SingleAsync()).Status = SourceControlPublicationStatus.Superseded;
            if (scenario == "legacy-schema-exhausted")
                (await db.WorkOrchestrationStages.SingleAsync(s => s.Key == "technical-review")).MaximumAttempts = 2;
            await db.SaveChangesAsync();
            await Pulse();
            await Pulse();
            await Pulse();
            Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "review.verification.requested").ToListAsync());
            Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "review.verification.measured").ToListAsync());
            Assert.Single(await db.WorkExecutionAttempts.Where(a => a.StageExecutionId == measured.StageExecutionId).ToListAsync());
            Assert.Empty(await db.SourceControlValidations.ToListAsync());
            if (scenario != "legacy-schema")
            {
                Assert.Equal(WorkTaskStatus.Blocked, (await db.CoreWorkTasks.SingleAsync()).Status);
                Assert.Equal(2, await db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId == state.Stage.Id));
                Assert.Empty(await db.WorkOrchestrationEvents.Where(e => e.EventType == "review.source-schema.recovered").ToListAsync());
                return;
            }
            Assert.Equal(denied.AttemptId, (await db.WorkOrchestrationEvents.SingleAsync(e => e.EventType == "review.source-schema.recovered")).AttemptId);
        }
        var verdict = await Deliver(reviewer, "technical-review");
        Assert.Equal("approved", verdict.OutcomeCode);
        await Pulse();
        await Pulse();
        Assert.Equal("quality", (await db.WorkItemExecutions.SingleAsync()).CurrentStageKey);
        Assert.Single(await db.SourceControlPublications.ToListAsync());
        Assert.Empty(await db.SourceControlValidations.ToListAsync());
        Assert.Equal(IntegratedSha, (await db.WorkTaskIntegrationReceipts.SingleAsync()).CandidateCommitSha);
        var final = await Deliver(verifier, "quality");
        if (onProcessingHold != null)
        {
            Assert.Equal("blocked", final.OutcomeCode);
            await Pulse();
            await Pulse();
            var retained = await new WorkOrchestrationService(db, time)
                .GetExecutionAsync(org, board.Id, run.SprintId, verifier.AgentInstallationId!.Value);
            var stage = Assert.Single(Assert.Single(retained!.Items).Stages, s => s.Id == final.StageExecutionId);
            Assert.Equal("Blocked", stage.Status);
            Assert.Equal(final.AttemptId, stage.LatestOutcome!.AttemptId);
            Assert.Equal(final.Output.GetRawText(), stage.LatestOutcome.Output.GetRawText());
            Assert.Single(await db.WorkExecutionAttempts.Where(a => a.StageExecutionId == stage.Id).ToListAsync());
            Assert.Equal(WorkTaskStatus.Blocked, (await db.CoreWorkTasks.SingleAsync()).Status);
            Assert.Empty(await db.SourceControlValidations.ToListAsync());
            await onProcessingHold(org, project, retained);
            return;
        }
        Assert.Equal("passed", final.OutcomeCode);
        await Pulse();
        await Pulse();
        Assert.Equal(1, git.Promotions);
        Assert.Equal(schemaFailure || interrupted ? 6 : 5, await db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId != previous.Id));
        Assert.Equal(WorkTaskStatus.Completed, (await db.CoreWorkTasks.SingleAsync()).Status);
        var validation = Assert.Single(await db.SourceControlValidations.ToListAsync());
        Assert.Equal(IntegratedSha, validation.CommitSha);
        Assert.Equal(SourceControlValidationStatus.Passed, validation.Status);
    }
}
