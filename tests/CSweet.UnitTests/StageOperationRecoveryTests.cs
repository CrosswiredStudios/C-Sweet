using System.Text.Json;
using CSweet.Application.WorkManagement;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;
using ComputeDomain = CSweet.Domain.Compute;

namespace CSweet.UnitTests;

public sealed partial class PersonalTodoServiceTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("Running", "InFlight")]
    [InlineData("Reconciling", "Uncertain")]
    [InlineData("Completed", "Confirmed")]
    [InlineData("Failed", "Failed")]
    [InlineData("Unknown", "Uncertain")]
    [InlineData("old-generation", "Uncertain")]
    [InlineData("other-candidate", "Uncertain")]
    [InlineData("other-organization", "Uncertain")]
    [InlineData("execution-revoked", "Stopped")]
    public async Task P4_stage_facts_bind_exact_candidate_and_current_authority(string scenario, string expected)
    {
        await using var db = CreateDb();
        var seed = Seed(db);
        var org = seed.Organization.Id;
        var worker = seed.Agent.AgentInstallationId!.Value;
        var project = Guid.NewGuid();
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, TeamId = Guid.NewGuid(),
            WorkstreamId = project, ManagerOrganizationUserId = seed.FirstManager.Id };
        var grant = new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = org,
            SubjectKind = GrantSubjectKind.OrganizationUser, SubjectId = seed.FirstManager.Id,
            Action = WorkBoardActions.Read, ScopeKind = GrantScopeKind.Board, ScopeId = board.Id };
        var installation = new AgentInstallation { Id = worker, BusinessId = org.ToString(), IsEnabled = true,
            Grant = new() { Id = Guid.NewGuid(), AgentInstallationId = worker,
                ProvidedCapabilitiesJson = scenario == "execution-revoked" ? "[]" : """["work.execution.run"]""" },
            PackageVersion = new() { Id = Guid.NewGuid(), ManifestJson = """{"provides":[{"name":"work.execution.run"}]}""" } };
        var plan = new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
            ManagerOrganizationUserId = seed.FirstManager.Id, ScopeRevision = 3, Status = "Active" };
        var run = new WorkDeliveryExecution { Id = Guid.NewGuid(), BoardId = board.Id, PlanId = plan.Id, ScopeRevision = 3,
            Status = "WaitingForEvidence", CurrentStageKey = "playtest",
            CandidateJson = JsonSerializer.Serialize(new W.WorkDeliveryCandidate("tip", 3, [], []), JsonSerializerOptions.Web) };
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), DeliveryExecutionId = run.Id,
            OrganizationUserId = seed.Agent.Id, AgentInstallationId = worker, StageKey = run.CurrentStageKey,
            Status = WorkStageExecutionStatus.Completed, LastOutcomeCode = "awaiting-compute" };
        var env = new ComputeDomain.ComputeEnvironment { Id = Guid.NewGuid(),
            OrganizationId = scenario == "other-organization" ? Guid.NewGuid() : org, WorkstreamId = project,
            ProviderId = "fixture", ProviderNodeId = Guid.NewGuid(),
            InstallationId = worker, Generation = 4 };
        var operation = new ComputeDomain.ComputeOperation { Id = Guid.NewGuid(), EnvironmentId = env.Id,
            OrganizationId = env.OrganizationId, InstallationId = worker,
            Generation = scenario == "old-generation" ? 3 : 4, Status = "Running" };
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecutionId = stage.Id, Attempt = 1,
            Status = WorkExecutionAttemptStatus.Completed };
        var pending = new W.WorkDeliveryComputePending(scenario == "other-candidate" ? "old" : "tip",
            [operation.Id], DateTimeOffset.UtcNow.AddMinutes(-10));
        attempt.ResultJson = JsonSerializer.Serialize(new W.WorkExecutionOutcomeV1(stage.Id, attempt.Id, "Completed",
            "awaiting-compute", "checking the paddle response", JsonSerializer.SerializeToElement(pending, JsonSerializerOptions.Web),
            [], []), JsonSerializerOptions.Web);
        db.AddRange(board, grant, installation, plan, run, stage, env, operation, attempt);
        await db.SaveChangesAsync();
        var actor = new PersonalTodoActor(seed.FirstManager.Id, null);
        var request = new W.ReadWorkRecoveryRequest(run.Id) { StageExecutionId = stage.Id };
        Task<W.WorkRecoveryFacts> Read(W.ReadWorkRecoveryRequest input)
        {
            db.ChangeTracker.Clear();
            var auth = new ScopedActionAuthorizationService(db);
            return new WorkRecoveryService(db, new PersonalTodoService(db, TimeProvider.System), auth,
                new WorkIssueService(db, auth, TimeProvider.System)).ReadAsync(org, actor, input, default);
        }
        var initial = (await Read(request)).Operation!;
        if (!scenario.Contains('-'))
        {
            Assert.Equal("InFlight", initial.State);
            (await db.ComputeOperations.AsTracking().SingleAsync()).Status = scenario;
            await db.SaveChangesAsync();
        }
        var result = await Read(request);
        Assert.False(result.CanResume);
        Assert.Equal(expected, result.Operation!.State);
        Assert.Equal(initial.OperationKey, result.Operation.OperationKey);
        Assert.Equal(initial.AttemptsUsed, result.Operation.AttemptsUsed);
        Assert.Equal(expected == "Confirmed" ? operation.Id : (Guid?)null, result.Operation.ReceiptId);
        Assert.Equal(result, await Read(request));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(request with { ItemId = Guid.NewGuid() }));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(request with { StageExecutionId = Guid.NewGuid() }));
        (await db.ScopedActionGrants.AsTracking().SingleAsync()).RevokedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(request));
        Assert.Equal(1, await db.ComputeOperations.CountAsync());
        Assert.Equal(1, await db.WorkExecutionAttempts.CountAsync());
    }
}
