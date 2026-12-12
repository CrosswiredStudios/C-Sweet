using System.Text.Json;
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
