using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CSweet.Agent.Testing;
using Sdk = CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class WorkDispatchRecoveryTests
{
    private sealed class AssignedWorker(Guid expected) : Sdk.CSweetAgentBase
    {
        public override string AgentId => "com.example.worker";
        public override string Version => "1.0.0";

        protected override Task<Sdk.AgentWorkResult> ExecuteCapabilityCoreAsync(Sdk.AgentCapabilityRequest request,
            Sdk.AgentRuntimeContext context, CancellationToken token)
        {
            var assignment = request.Arguments.Deserialize<Shared.WorkExecutionAssignment>(JsonOptions)!;
            return Task.FromResult(assignment.OrganizationUserId == expected &&
                assignment.AgentInstallationId.ToString() == context.InstallationId
                ? Sdk.AgentWorkResult.Success(new Shared.WorkExecutionOutcomeV1(assignment.StageExecutionId,
                    // This probe verifies pickup only. It cannot attest to execution or select a successful exit.
                    assignment.AttemptId, "Blocked", "blocked", "Lease received by the assigned worker.",
                    JsonSerializer.SerializeToElement(new { }), [], []))
                : Sdk.AgentWorkResult.Failure("Wrong employee or installation."));
        }
    }

    [Fact, Trait("Category", "AgentHarness")]
    public Task General_assigned_task_preflights_and_leases_once_without_a_repository() =>
        RunAssignedTaskAsync(false);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Queue_policy_rejects_unrunnable_exits_before_dispatch_and_leases_the_repaired_task_once() =>
        RunAssignedTaskAsync(true);

    private static async Task RunAssignedTaskAsync(bool queued)
    {
        await using var db = CreateDb();
        var org = Guid.NewGuid();
        var principal = Guid.NewGuid();
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org,
            IsActive = true, ApplicationUserId = principal, EmployeeType = EmployeeType.Human };
        var installation = new AgentInstallation { Id = Guid.NewGuid(), Grant = ExecutionGrant(), BusinessId = org.ToString(),
            PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(),
                ManifestJson = """{"provides":[{"name":"work.execution.run"}]}""" } };
        var agent = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
            EmployeeType = EmployeeType.Agent, AgentInstallationId = installation.Id };
        var working = Guid.NewGuid();
        var done = Guid.NewGuid();
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, ManagerOrganizationUserId = manager.Id,
            ProfileKey = Shared.WorkBoardProfileKeys.GeneralWorkV1, Columns =
                [new() { Id = working, Name = "Doing" }, new() { Id = done, Name = "Done", Position = 1 }] };
        var sprint = new WorkSprint { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id };
        var ticket = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            SprintId = sprint.Id, Identifier = "STUDIO-4", Kind = WorkItemKind.Task,
            TypeKey = Shared.WorkItemTypeKeys.GeneralTaskV1,
            Title = queued ? "Check the score survives game over" : "Create a lighthouse image",
            Status = WorkTaskStatus.Ready, IsExecutable = true, AccountableOrganizationUserId = agent.Id,
            AssignmentRevision = 1, StageAssignments = [new() { Id = Guid.NewGuid(), StageKey = "execute",
                PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId = installation.Id }] };
        var clock = new McpAgentSessionServiceTests.MutableTimeProvider(DateTimeOffset.UtcNow);
        var process = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
            TickId = Guid.NewGuid(), QueuedAt = clock.GetUtcNow(), RuntimeDeadlineAt = clock.GetUtcNow().AddMinutes(10) };
        db.AddRange(manager, installation, agent, board, sprint, ticket, process);
        await db.SaveChangesAsync();
        var service = new WorkOrchestrationService(db, clock);
        var definition = CSweet.Contracts.WorkManagement.AssignedTaskPolicy.Create(working, done, "assigned-policy");
        if (queued)
        {
            definition = definition with
            {
                InitialStageKey = "queued",
                Stages = [new("queued", "Queued", Shared.WorkOrchestrationStageTypes.Queue, working,
                    "", "{}", "{}", 60, null, new()), .. definition.Stages],
                Transitions = [new("queued", "ready", "execute"), .. definition.Transitions]
            };
            var invalid = definition with { Transitions = [new("queued", "other", "execute"), .. definition.Transitions.Skip(1)] };
            var preview = await service.PreviewPolicyAsync(org, board.Id, principal, invalid);
            var valid = await service.PreviewPolicyAsync(org, board.Id, principal, definition);
            Assert.True(valid.IsValid);
            Assert.Null(preview.Definition);
            Assert.Equal(Shared.WorkSchema.Version, valid.Definition!.SchemaVersion);
            Assert.Equal(["ready"], valid.Definition.Stages.Single(s => s.StageKey == "queued").Outcomes);
            Assert.Equal(Shared.WorkManagementCapabilityNames.ExecutionRun, valid.Definition.Stages.Single(s => s.StageKey == "execute").RequiredAgentCapability);
            var reversed = definition with { Stages = definition.Stages.Reverse().ToArray() };
            Assert.Equal(valid.Definition.DefinitionSha256, (await service.PreviewPolicyAsync(org, board.Id, principal, reversed)).Definition!.DefinitionSha256);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                service.PreviewPolicyAsync(org, board.Id, installation.Id, definition));
            var error = await Assert.ThrowsAsync<WorkOrchestrationValidationException>(() =>
                service.SavePolicyRevisionAsync(org, board.Id, principal, invalid));
            Assert.Equal(preview.Errors, error.Errors);
            Assert.Contains(error.Errors, e => e.Code == "transition.missing_outcome" && e.StageKey == "queued");
            Assert.Empty(await db.WorkOrchestrationPolicyRevisions.ToArrayAsync());
            Assert.Empty(await db.WorkOrchestrationEvents.ToArrayAsync());
        }
        var policy = await service.SavePolicyRevisionAsync(org, board.Id, principal, definition);
        await service.PublishPolicyRevisionAsync(org, board.Id, principal, new(policy.RevisionId, "publish-policy"));
        async Task<Shared.WorkSprintPreflightResult> Check() =>
            await service.PreflightAsync(org, board.Id, sprint.Id, principal);

        if (queued)
        {
            // Simulate an existing pin produced by an older host in this isolated store.
            var pin = await db.WorkOrchestrationPolicyRevisions.Include(x => x.Transitions).SingleAsync();
            pin.Transitions.Single(t => t.FromStageKey == "queued").OutcomeCode = "other";
            await db.SaveChangesAsync();
            var audit = await service.AuditPolicyAsync(org, board.Id, principal);
            Assert.Equal(pin.Id, audit.PublishedRevisionId);
            Assert.Empty(audit.Pins);
            Assert.Contains(Assert.Single(audit.Revisions).Errors, e => e.Code == "transition.missing_outcome");
            var error = await Assert.ThrowsAsync<WorkOrchestrationValidationException>(() =>
                service.PublishPolicyRevisionAsync(org, board.Id, principal, new(pin.Id, "republish")));
            Assert.Contains(error.Errors, e => e.Code == "transition.missing_outcome");
            Assert.Contains((await Check()).Errors, e => e.Code == "transition.missing_outcome");
            await Assert.ThrowsAsync<WorkOrchestrationValidationException>(() =>
                service.StartAsync(org, board.Id, sprint.Id, principal, new(sprint.Revision, "invalid-start")));
            Assert.Empty(await db.WorkSprintExecutions.ToArrayAsync());
            Assert.Empty(await db.AgentWorkItems.ToArrayAsync());
            Assert.Empty(await db.WorkExecutionAttempts.ToArrayAsync());

            var repaired = await service.SavePolicyRevisionAsync(org, board.Id, principal,
                definition with { IdempotencyKey = "corrected-policy" });
            await service.PublishPolicyRevisionAsync(org, board.Id, principal, new(repaired.RevisionId, "publish-corrected"));
            Assert.NotEqual(pin.Id, repaired.RevisionId);
            Assert.Equal("other", pin.Transitions.Single(t => t.FromStageKey == "queued").OutcomeCode);
        }

        var capacity = sprint.CapacityPoints;
        var estimate = ticket.EstimatePoints;
        sprint.CapacityPoints = 2;
        ticket.EstimatePoints = 3;
        await db.SaveChangesAsync();
        Assert.Contains((await Check()).Errors, e => e.Code == "sprint.capacity");
        sprint.CapacityPoints = capacity;
        ticket.EstimatePoints = estimate;
        ticket.PlanningSpecificationJson = JsonSerializer.Serialize(new Shared.WorkItemPlanningSpecification(["Input"], ["Verified"])
            { DependencyItemIds = [Guid.NewGuid()] }, JsonOptions);
        await db.SaveChangesAsync();
        Assert.Contains((await Check()).Errors, e => e.Code == "item.dependency_binding" && e.ItemId == ticket.Id);
        ticket.PlanningSpecificationJson = "{}";
        await db.SaveChangesAsync();
        Assert.Contains((await Check()).Errors, e => e.Code == "item.delivery_not_finalized");
        ticket.PlanningSpecificationJson = null;
        board.ProfileKey = Shared.WorkBoardProfileKeys.SoftwareDeliveryV1;
        await db.SaveChangesAsync();
        Assert.Contains((await Check()).Errors, e => e.Code == "item.delivery_not_finalized");
        board.ProfileKey = Shared.WorkBoardProfileKeys.GeneralWorkV1;
        // The brief-only shortcut is reserved for the two-stage assigned-task policy.
        if (queued)
            ticket.DeliverySpecificationJson = JsonSerializer.Serialize(new Shared.WorkItemDeliverySpecification(
                Guid.NewGuid(), [], ["The final score remains visible."]) { BaseBranch = "main" }, JsonOptions);
        await db.SaveChangesAsync();
        if (queued)
        {
            installation.Grant!.ProvidedCapabilitiesJson = "[]";
            await db.SaveChangesAsync();
            var denied = await Check();
            Assert.Contains(denied.Errors, e => e.Code == "assignment.agent" && e.StageKey == "execute");
            Assert.Empty(await db.WorkExecutionAttempts.ToArrayAsync());
            installation.Grant.ProvidedCapabilitiesJson = ExecutionOffers;
            await db.SaveChangesAsync();
        }
        var preflight = await Check();
        Assert.True(preflight.IsValid, string.Join(", ", preflight.Errors));
        var revision = sprint.Revision;
        await service.StartAsync(org, board.Id, sprint.Id, principal, new(revision, "start-once"));
        await service.StartAsync(org, board.Id, sprint.Id, principal, new(revision, "start-once"));

        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var worker = new WorkOrchestrator(db, inbox, new AgentAttentionInvalidationService(db, clock),
            new Runtime(db), [], clock, NullLogger<WorkOrchestrator>.Instance);
        await worker.PulseAsync();
        var session = new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = org.ToString(),
            AgentInstallationId = installation.Id, RuntimeInstanceId = process.Id, TickId = process.TickId };
        var claim = await inbox.ClaimAsync(session, default);
        Assert.NotNull(claim);
        Assert.Equal(Shared.WorkManagementCapabilityNames.ExecutionRun, claim.Name);
        var assignment = claim.Payload.Deserialize<Shared.WorkExecutionAssignment>(JsonOptions)!;
        Assert.Equal(ticket.Id, assignment.ItemId);
        var host = new AgentTestHost(new AssignedWorker(agent.Id), new Sdk.AgentTestRuntime(),
            businessId: org.ToString(), installationId: installation.Id.ToString());
        var result = await host.ExecuteCapabilityAsync(claim.Name, claim.Payload);
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(assignment.AttemptId, result.Value!.Value.GetProperty("attemptId").GetGuid());
        Assert.Null(await inbox.ClaimAsync(session, default));

        var execution = await db.WorkSprintExecutions.SingleAsync();
        if (queued)
        {
            var audit = await service.AuditPolicyAsync(org, board.Id, principal);
            Assert.Equal(execution.PolicyRevisionId, Assert.Single(audit.Pins).PolicyRevisionId);
            Assert.Empty(Assert.Single(audit.Revisions).Errors);
            var current = await service.PreviewPolicyAsync(org, board.Id, principal, definition);
            Assert.Equal(current.Definition!.DefinitionSha256, Assert.Single(audit.Revisions).Definition!.DefinitionSha256);
            Assert.Single(await db.WorkExecutionAttempts.ToListAsync());
        }
        var cancel = new CSweet.Contracts.WorkManagement.WorkOrchestrationControlRequest(execution.Revision, "cancel-once", "Replan");
        await service.ControlAsync(org, board.Id, sprint.Id, principal, "cancel", cancel);
        db.ChangeTracker.Clear();
        var replay = await service.ControlAsync(org, board.Id, sprint.Id, principal, "cancel", cancel);
        Assert.Equal("Cancelled", replay!.Status);
        Assert.Single(db.WorkOrchestrationEvents.Where(e => e.EventType == "sprint.execution.cancel"));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            service.ControlAsync(org, board.Id, sprint.Id, principal, "cancel", cancel with { Reason = "Different" }));
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Assigned_task_binds_the_employee_of_the_exact_leased_installation()
    {
        await using var db = CreateDb();
        var state = await Seed(db, 1, "execute");
        var clock = new McpAgentSessionServiceTests.MutableTimeProvider(DateTimeOffset.UtcNow);
        var definition = Assert.Single(state.Policy.Stages);
        definition.MaximumAttempts = 2;
        definition.InitialRetryDelaySeconds = 30;
        definition.MaximumRetryDelaySeconds = 60;
        var installation = state.Installation;
        installation.PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(), ManifestJson = """{"provides":[{"name":"work.execution.run"}]}""" };
        var org = state.Execution.OrganizationId;
        var reviewer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
            EmployeeType = EmployeeType.Agent, AgentInstallationId = installation.Id };
        Assert.Null(state.Stage.OrganizationUserId);
        var process = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
            TickId = Guid.NewGuid(), QueuedAt = clock.GetUtcNow(), RuntimeDeadlineAt = clock.GetUtcNow().AddMinutes(10) };
        db.AddRange(installation.PackageVersion, reviewer, process);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        WorkOrchestrator Restart() => new(db, inbox, new AgentAttentionInvalidationService(db, clock),
            new Runtime(db), [], clock, NullLogger<WorkOrchestrator>.Instance);
        var session = new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = org.ToString(), AgentInstallationId = installation.Id,
            RuntimeInstanceId = process.Id, TickId = process.TickId };
        var worker = Restart();
        await worker.PulseAsync();
        var claim = await inbox.ClaimAsync(session, default);
        Assert.NotNull(claim);
        var assignment = claim.Payload.Deserialize<Shared.WorkExecutionAssignment>(JsonOptions)!;
        Assert.Equal(reviewer.Id, assignment.OrganizationUserId);
        Assert.Equal(installation.Id, assignment.AgentInstallationId);
        var host = new AgentTestHost(new AssignedWorker(reviewer.Id), new Sdk.AgentTestRuntime(),
            businessId: org.ToString(), installationId: installation.Id.ToString());
        var result = await host.ExecuteCapabilityAsync(claim.Name, claim.Payload);
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(assignment.AttemptId, result.Value!.Value.GetProperty("attemptId").GetGuid());
    }

    private sealed class PrerequisiteWorker(bool blocked) : Sdk.CSweetAgentBase
    {
        public override string AgentId => "com.example.worker";
        public override string Version => "1.0.0";
        protected override Task<Sdk.AgentWorkResult> ExecuteCapabilityCoreAsync(Sdk.AgentCapabilityRequest request,
            Sdk.AgentRuntimeContext context, CancellationToken token)
        {
            var work = request.Arguments.Deserialize<Shared.WorkExecutionAssignment>(JsonOptions)!;
            var outcome = new Shared.WorkExecutionOutcomeV1(work.StageExecutionId, work.AttemptId,
                blocked ? "Blocked" : "Completed", blocked ? "blocked" : "completed",
                blocked ? "Missing prerequisite." : "Input delivered.", JsonSerializer.SerializeToElement(new { }), [], []);
            return Task.FromResult(Sdk.AgentWorkResult.Success(outcome));
        }
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Active_replan_leases_the_new_input_then_resumes_the_original_attempt_chain_once(bool agentManager)
    {
        await using var db = CreateDb();
        var installation = new AgentInstallation { Id = Guid.NewGuid(), Grant = ExecutionGrant(),
            PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(),
                ManifestJson = """{"provides":[{"name":"work.execution.run"}]}""" } };
        var org = Guid.NewGuid();
        installation.BusinessId = org.ToString();
        var principal = Guid.NewGuid();
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
            EmployeeType = agentManager ? EmployeeType.Agent : EmployeeType.Human,
            ApplicationUserId = agentManager ? null : principal, AgentInstallationId = agentManager ? principal : null };
        var agent = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
            EmployeeType = EmployeeType.Agent, AgentInstallationId = installation.Id };
        var working = Guid.NewGuid();
        var done = Guid.NewGuid();
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, ManagerOrganizationUserId = manager.Id,
            ProfileKey = Shared.WorkBoardProfileKeys.GeneralWorkV1, Columns =
                [new() { Id = working, Name = "Doing" }, new() { Id = done, Name = "Done", Position = 1 }] };
        var sprint = new WorkSprint { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id, CapacityPoints = 5 };
        WorkTask Ticket(string name, Guid? sprintId) => new() { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            SprintId = sprintId, Identifier = name, Kind = WorkItemKind.Task, EstimatePoints = 5,
            TypeKey = Shared.WorkItemTypeKeys.GeneralTaskV1, Title = "Deliver " + name,
            Status = WorkTaskStatus.Ready, IsExecutable = true, AccountableOrganizationUserId = agent.Id,
            AssignmentRevision = 1, StageAssignments = [new() { Id = Guid.NewGuid(), StageKey = "execute",
                PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId = installation.Id }] };
        var consumer = Ticket("STUDIO-14", sprint.Id);
        var clock = new McpAgentSessionServiceTests.MutableTimeProvider(DateTimeOffset.UtcNow);
        var process = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
            TickId = Guid.NewGuid(), QueuedAt = clock.GetUtcNow(), RuntimeDeadlineAt = clock.GetUtcNow().AddMinutes(10) };
        db.AddRange(manager, installation, agent, board, sprint, consumer, process);
        await db.SaveChangesAsync();
        var service = new WorkOrchestrationService(db, clock);
        var policy = await service.SavePolicyRevisionAsync(org, board.Id, principal,
            CSweet.Contracts.WorkManagement.AssignedTaskPolicy.Create(working, done, "assigned-policy"));
        await service.PublishPolicyRevisionAsync(org, board.Id, principal, new(policy.RevisionId, "publish-policy"));
        await service.StartAsync(org, board.Id, sprint.Id, principal, new(sprint.Revision, "start-once"));
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        WorkOrchestrator Restart() => new(db, inbox, new AgentAttentionInvalidationService(db, clock),
            new Runtime(db), [], clock, NullLogger<WorkOrchestrator>.Instance);
        var session = new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = org.ToString(),
            AgentInstallationId = installation.Id, RuntimeInstanceId = process.Id, TickId = process.TickId };
        async Task<Shared.WorkExecutionAssignment> Deliver(Guid id, bool blocked)
        {
            var claim = await inbox.ClaimAsync(session, default);
            Assert.NotNull(claim);
            var assignment = claim.Payload.Deserialize<Shared.WorkExecutionAssignment>(JsonOptions)!;
            Assert.Equal(id, assignment.ItemId);
            Assert.Equal(installation.Id, assignment.AgentInstallationId);
            var host = new AgentTestHost(new PrerequisiteWorker(blocked), new Sdk.AgentTestRuntime(),
                businessId: org.ToString(), installationId: installation.Id.ToString());
            var result = await host.ExecuteCapabilityAsync(claim.Name, claim.Payload);
            Assert.True(result.Succeeded, result.Error);
            Assert.Null(await inbox.ClaimAsync(session, default));
            await inbox.CompleteAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, new(true, result.Value, null), default);
            await Restart().PulseAsync();
            return assignment;
        }
        await Restart().PulseAsync();
        var first = await Deliver(consumer.Id, true);
        consumer = await db.CoreWorkTasks.SingleAsync(t => t.Id == consumer.Id);
        Assert.Equal(WorkTaskStatus.Blocked, consumer.Status);
        Assert.Equal("Missing prerequisite.", consumer.BlockReason);
        sprint = await db.WorkSprints.SingleAsync(s => s.Id == sprint.Id);
        var source = Ticket("STUDIO-23", null);
        db.Add(source);
        var second = Ticket("STUDIO-24", null);
        if (agentManager)
        {
            second.Kind = WorkItemKind.Bug;
            db.Add(second);
            db.WorkSprintMutationReceipts.Add(new()
            {
                Id = Guid.NewGuid(), OrganizationId = org, ResourceId = sprint.Id,
                ActorKind = CSweet.Domain.Security.GrantSubjectKind.AgentInstallation,
                ActorSubjectId = principal, Action = CSweet.Contracts.WorkManagement.WorkSprintActions.ManageCapacity,
                IdempotencyKey = "recorded-planning-total",
                ResultJson = JsonSerializer.Serialize(new Shared.WorkSprint(sprint.Id, board.Id, "Production", "", "Planned",
                    null, null, null, null, 5, 1, 0, 5, 0, sprint.Revision - 1), JsonOptions)
            });
        }
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SprintAcceptance.RequireScopeChangeAsync(db, source, sprint.Id, default));
        var run = await db.WorkSprintExecutions.SingleAsync();
        var input = new Shared.SprintInput(consumer.Id, consumer.Revision, source.Id, source.Revision);
        var request = new Shared.ReplanWorkSprintRequest(board.Id, sprint.Id, run.Id, run.Revision, sprint.Revision,
            consumer.Id, first.AttemptId, [input], "input-replan", 10);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReplanAsync(org, installation.Id, request));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ReplanAsync(org, principal,
            request with { ExpectedExecutionRevision = run.Revision + 1 }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReplanAsync(org, principal,
            request with { Inputs = [input, new(source.Id, source.Revision, consumer.Id, consumer.Revision)] }));
        var excess = await Assert.ThrowsAsync<WorkOrchestrationValidationException>(() =>
            service.ReplanAsync(org, principal, request with { RevisedCapacityPoints = null }));
        Assert.Contains(excess.Errors, e => e.Code == "sprint.capacity");
        Assert.Null(source.SprintId);
        Assert.Empty(db.WorkItemDependencies);
        if (agentManager)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReplanAsync(org, principal, request));
            request = request with { PreviousCapacityKey = "recorded-planning-total", RevisedCapacityPoints = 15,
                Inputs = [input, new(consumer.Id, consumer.Revision, second.Id, second.Revision),
                    new(second.Id, second.Revision, source.Id, source.Revision)] };
        }
        await service.ReplanAsync(org, principal, request);
        db.ChangeTracker.Clear();
        var replay = await new WorkOrchestrationService(db, clock).ReplanAsync(org, principal, request);
        Assert.Equal(run.Id, replay.Id);
        Assert.Equal(agentManager ? 3 : 2, replay.Items.Count);
        Assert.Equal("Active", replay.Status);
        var waiting = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == consumer.Id);
        Assert.Equal(WorkTaskStatus.Ready, waiting.Status);
        Assert.Equal(working, waiting.BoardColumnId);
        Assert.Null(waiting.BlockReason);
        Assert.Contains(source.Identifier!, waiting.WaitingReason);
        Assert.Equal(agentManager ? 3 : 1, db.WorkItemDependencies.Count());
        Assert.Single(db.WorkOrchestrationEvents, e => e.EventType == "sprint.execution.replanned");
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ReplanAsync(org, principal,
            request with { BlockedItemId = source.Id }));
        await Restart().PulseAsync();
        await Deliver(source.Id, false);
        await Restart().PulseAsync();
        if (agentManager)
        {
            waiting = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == consumer.Id);
            Assert.Null(waiting.BlockReason);
            Assert.Equal("Waiting for " + second.Identifier, waiting.WaitingReason);
            await Deliver(second.Id, false);
        }
        var resumed = await Deliver(consumer.Id, false);
        var completed = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == consumer.Id);
        Assert.Null(completed.WaitingReason);
        Assert.Null(completed.BlockReason);
        Assert.Equal(first.StageExecutionId, resumed.StageExecutionId);
        Assert.NotEqual(first.AttemptId, resumed.AttemptId);
        Assert.Equal(agentManager ? 4 : 3, db.WorkExecutionAttempts.Count(a => a.AgentWorkItemId != null));
        Assert.Equal(WorkSprintStatus.Completed, (await db.WorkSprints.SingleAsync()).Status);
    }
}
