using System.Text.Json;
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
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("repair")]
    [InlineData("retry")]
    [InlineData("reserved")]
    [InlineData("revoked")]
    [InlineData("removed")]
    [InlineData("disagree")]
    [InlineData("package")]
    public Task FailedBuildRequiresBothCurrentAssignments(string scenario) =>
        ExerciseBuildRecovery(scenario, (name, data, _) =>
        {
            var action = scenario == "retry" ? "retry" : "repair";
            if (name == Shared.ProjectPipelineCapabilities.Coordinate)
            {
                Assert.Equal(action, data.GetProperty("recommendation").GetProperty("action").GetString());
                if (scenario == "disagree") action = "retry";
            }
            return Task.FromResult(JsonSerializer.SerializeToElement(new { action }));
        });

    public static async Task ExerciseBuildRecovery(string scenario,
        Func<string, JsonElement, Shared.ProjectPipelineSnapshot, Task<JsonElement>> respond)
    {
        await using var db = CreateDb();
        var state = await Seed(db, 1, "quality");
        var org = state.Execution.OrganizationId;
        var project = Guid.NewGuid();
        var repo = Guid.NewGuid();
        var team = Guid.NewGuid();
        var board = await db.WorkBoards.AsTracking().SingleAsync();
        board.WorkstreamId = project;
        var protection = new EphemeralDataProtectionProvider();
        var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
        WorkOrchestrator Restart() => new(db, new AgentWorkInbox(db, protection, TimeProvider.System),
            null!, new Runtime(db), [], TimeProvider.System, NullLogger<WorkOrchestrator>.Instance);
        var now = DateTimeOffset.UtcNow;
        OrganizationUser Assign(string capability)
        {
            var id = Guid.NewGuid();
            var employee = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
                EmployeeType = EmployeeType.Agent, AgentInstallationId = id };
            db.AddRange(employee, new AgentInstallation { Id = id, BusinessId = org.ToString(),
                PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(), ManifestJson =
                    JsonSerializer.Serialize(new { provides = new[] { new { name = capability } } }) },
                Grant = new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = id,
                    RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { Shared.ProjectPipelineCapabilities.Propose,
                        Shared.ProjectPipelineCapabilities.Read, Shared.DeliveryEvidenceCapabilityNames.BuildRequestV2 }) } });
            return employee;
        }
        var builder = Assign(Shared.ProjectPipelineCapabilities.Diagnose);
        var manager = Assign(Shared.ProjectPipelineCapabilities.Coordinate);
        var author = Assign(Shared.WorkManagementCapabilityNames.ExecutionRun);
        board.ManagerOrganizationUserId = manager.Id;
        db.Add(new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = state.Installation.Id,
            RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { Shared.ProjectPipelineCapabilities.QaArtifact }) });
        var item = state.Stage.ItemExecution!;
        var ticket = item.WorkItem!;
        ticket.MergeCommitSha = new string('b', 40);
        ticket.SprintId = state.Execution.SprintId;
        item.ItemIdentifier = ticket.Identifier!;
        const string target = "specialist-execution";
        state.Policy.Stages.Add(new() { Id = Guid.NewGuid(), Key = target, Name = target, TimeoutSeconds = 300,
            Type = WorkOrchestrationStageType.AgentExecution, PolicyRevisionId = state.Policy.Id });
        state.Policy.Transitions.Add(new() { Id = Guid.NewGuid(), FromStageKey = "quality", OutcomeCode = "failed",
            ToStageKey = target, MaximumTraversals = 2, PolicyRevisionId = state.Policy.Id });
        db.Add(state.Policy.Stages.Single(s => s.Key == target));
        db.Add(state.Policy.Transitions.Single());
        state.Execution.AssignmentSnapshotJson = JsonSerializer.Serialize(new[]
        {
            new { workItemId = ticket.Id, stageKey = target, principalKind = 2, agentInstallationId = author.AgentInstallationId },
            new { workItemId = ticket.Id, stageKey = "quality", principalKind = 2, agentInstallationId = (Guid?)state.Installation.Id }
        });
        var plan = new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
            Status = "Active", ManagerOrganizationUserId = manager.Id, BranchesJson = JsonSerializer.Serialize(new[]
                { new Shared.WorkDeliveryBranchBinding(repo, "Story", null, "story", "main") }) };
        ticket.DeliverySpecificationJson = JsonSerializer.Serialize(new Shared.WorkItemDeliverySpecification(repo, [], [])
            { DeliveryPlanId = plan.Id, BaseBranch = "story" });
        plan.ScopesJson = JsonSerializer.Serialize(new[] { new Shared.WorkDeliveryScopeSnapshot("Story", null, board.Id,
            1, [ticket.Id], null!, []) { ChildPlanningRevisions = new Dictionary<Guid,long> { [ticket.Id] = ticket.PlanningRevision },
                ChildDeliveryDigests = new Dictionary<Guid,string> { [ticket.Id] = WorkDeliveryService.TaskDeliveryDigest(ticket, []) } } });
        var spec = new Shared.WorkDeliveryBuildSpecification(Guid.NewGuid(), Guid.NewGuid(), "team", "web", JsonSerializer.SerializeToElement(new {}));
        var pipeline = new ProjectPipeline { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, RepositoryId = repo,
            Status = "Active", ActorId = builder.Id, InstallationId = builder.AgentInstallationId!.Value, WebRoot = "dist",
            Specification = JsonSerializer.Serialize(spec), ApprovedBy = Guid.NewGuid() };
        var build = new DeliveryBuildRecord { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, RepositoryId = repo,
            ToolchainDefinitionId = spec.ToolchainDefinitionId, ProviderInstallationId = spec.ProviderInstallationId,
            RecipeKey = spec.RecipeKey, TargetKey = spec.TargetKey, SourceRevision = ticket.MergeCommitSha, Status = "Failed",
            FailureCode = scenario switch { "retry" => "assignment-lease-expired", "package" => "npm-approval-required", _ => "node-toolchain-failed" },
            FailureSummary = "npm exited 1: npm error Missing script: \"lint\"" };
        var run = new PipelineRun { Id = Guid.NewGuid(), PipelineId = pipeline.Id, WorkstreamId = project, RepositoryId = repo,
            CommitSha = build.SourceRevision, Status = "Failed", Trigger = "Candidate", BuildId = build.Id };
        var authority = new WorkstreamAuthorityEnvelopeRecord { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
            AgentAuthorizedActionKeysJson = """["build","validation","work-planning"]""",
            HumanRequiredActionKeysJson = scenario == "reserved" ? """["build"]""" : "[]", ExpiresAt = now.AddDays(1) };
        var membership = new TeamMembership { Id = Guid.NewGuid(), OrganizationId = org, OrganizationUserId = builder.Id, TeamId = team };
        db.AddRange(plan, pipeline, build, run, authority, membership,
            new WorkSprint { Id = state.Execution.SprintId, OrganizationId = org, BoardId = board.Id, Status = WorkSprintStatus.Active },
            new ProjectEnvironments { WorkstreamId = project, OrganizationId = org },
            new Workstream { Id = project, OrganizationId = org, AccountableManagerOrganizationUserId = manager.Id, Status = WorkstreamStatus.Active },
            new TeamRepositoryPolicy { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, RepositoryId = repo },
            new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, TeamId = team });
        await db.SaveChangesAsync();

        async Task<McpAgentSession> Session(OrganizationUser actor)
        {
            var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = actor.AgentInstallationId!.Value,
                TickId = Guid.NewGuid(), QueuedAt = now, RuntimeDeadlineAt = now.AddMinutes(10) };
            db.Add(runtime);
            await db.SaveChangesAsync();
            return new McpAgentSession { Id = Guid.NewGuid(), AgentInstallationId = runtime.AgentInstallationId,
                RuntimeInstanceId = runtime.Id, TickId = runtime.TickId, OrganizationId = org.ToString() };
        }
        async Task<ClaimedAgentWork> Claim(OrganizationUser actor, string name)
        {
            var session = await Session(actor);
            var claim = await inbox.ClaimAsync(session, default);
            Assert.NotNull(claim);
            Assert.Equal(name, claim.Name);
            if (name != Shared.WorkManagementCapabilityNames.ExecutionRun)
            {
                var value = await respond(name, claim.Payload, new(project, [ProjectPipelines.Definition(pipeline)],
                    [new(run.Id, repo, run.CommitSha, run.Trigger, run.Status, run.BuildId, null, now)], null, null, null, 1));
                await inbox.CompleteAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, new(true, value, null), default);
            }
            return claim;
        }
        await Dispatch(Restart(), state); // Reservation.
        await Dispatch(Restart(), state);
        await Dispatch(Restart(), state); // Replayed hold.
        if (scenario is "reserved" or "package")
        {
            Assert.Empty(await db.AgentWorkItems.ToListAsync());
            Assert.Equal("Failed", run.Status);
            return;
        }
        Assert.Single(await db.AgentWorkItems.ToListAsync());
        if (scenario == "removed")
        {
            membership.EndedAt = now;
            await db.SaveChangesAsync();
            Assert.Null(await inbox.ClaimAsync(await Session(builder), default));
            Assert.Equal(AgentWorkStatus.DeadLetter, (await db.AgentWorkItems.AsNoTracking().SingleAsync()).Status);
            Assert.Equal("Failed", run.Status);
            return;
        }
        await Claim(builder, Shared.ProjectPipelineCapabilities.Diagnose);
        await Dispatch(Restart(), state);
        await Dispatch(Restart(), state);
        await Claim(manager, Shared.ProjectPipelineCapabilities.Coordinate);
        if (scenario == "revoked") authority.ExpiresAt = now.AddMinutes(-1);
        await db.SaveChangesAsync();
        await Dispatch(Restart(), state);
        Assert.Equal(2, await db.AgentWorkItems.CountAsync());
        Assert.Empty(state.Stage.Attempts);
        if (scenario == "repair")
        {
            Assert.Equal("Released", (await db.Set<QualityReservation>().SingleAsync()).Status);
            Assert.Equal(WorkStageExecutionStatus.Cancelled, state.Stage.Status);
            Assert.Equal(2, ticket.AssignmentRevision);
            var next = Assert.Single(item.Stages, s => s.StageKey == target);
            Assert.Equal(author.AgentInstallationId, next.AgentInstallationId);
            await Dispatch(Restart(), state with { Stage = next });
            var lease = await Claim(author, Shared.WorkManagementCapabilityNames.ExecutionRun);
            Assert.Contains("Missing script", lease.Payload.GetRawText());
            Assert.Equal(1, await db.WorkExecutionAttempts.CountAsync());
        }
        else
        {
            await Dispatch(Restart(), state);
            Assert.Equal(scenario == "retry" ? 1 : 0, run.Retry);
            Assert.Equal(scenario == "retry" ? "Queued" : "Failed", run.Status);
            Assert.Single(item.Stages);
            Assert.Equal(2, await db.AgentWorkItems.CountAsync());
        }
    }
}
