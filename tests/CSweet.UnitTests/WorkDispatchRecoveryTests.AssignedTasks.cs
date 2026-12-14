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
                ? Sdk.AgentWorkResult.Success(new { accepted = assignment.AttemptId })
                : Sdk.AgentWorkResult.Failure("Wrong employee or installation."));
        }
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task General_assigned_task_preflights_and_leases_once_without_a_repository()
    {
        await using var db = CreateDb();
        var org = Guid.NewGuid();
        var principal = Guid.NewGuid();
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org,
            IsActive = true, ApplicationUserId = principal, EmployeeType = EmployeeType.Human };
        var installation = new AgentInstallation { Id = Guid.NewGuid(), BusinessId = org.ToString(),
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
            TypeKey = Shared.WorkItemTypeKeys.GeneralTaskV1, Title = "Create a lighthouse image",
            Status = WorkTaskStatus.Ready, IsExecutable = true, AccountableOrganizationUserId = agent.Id,
            AssignmentRevision = 1, StageAssignments = [new() { Id = Guid.NewGuid(), StageKey = "execute",
                PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId = installation.Id }] };
        var clock = new McpAgentSessionServiceTests.MutableTimeProvider(DateTimeOffset.UtcNow);
        var process = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
            TickId = Guid.NewGuid(), QueuedAt = clock.GetUtcNow(), RuntimeDeadlineAt = clock.GetUtcNow().AddMinutes(10) };
        db.AddRange(manager, installation, agent, board, sprint, ticket, process);
        await db.SaveChangesAsync();
        var service = new WorkOrchestrationService(db, clock);
        var policy = await service.SavePolicyRevisionAsync(org, board.Id, principal,
            CSweet.Contracts.WorkManagement.AssignedTaskPolicy.Create(working, done, "assigned-policy"));
        await service.PublishPolicyRevisionAsync(org, board.Id, principal, new(policy.RevisionId, "publish-policy"));
        async Task<Shared.WorkSprintPreflightResult> Check() =>
            await service.PreflightAsync(org, board.Id, sprint.Id, principal);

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
        await db.SaveChangesAsync();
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
        Assert.Equal(assignment.AttemptId, result.Value!.Value.GetProperty("accepted").GetGuid());
        Assert.Null(await inbox.ClaimAsync(session, default));

        var execution = await db.WorkSprintExecutions.SingleAsync();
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
        Assert.Equal(assignment.AttemptId, result.Value!.Value.GetProperty("accepted").GetGuid());
    }
}
