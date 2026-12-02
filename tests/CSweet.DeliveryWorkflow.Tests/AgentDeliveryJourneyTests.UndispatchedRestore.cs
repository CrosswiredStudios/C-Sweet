using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Contracts.WorkManagement;
using CSweet.UnitTests;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using AgentCompute = CSweet.Agent.SDK.Compute;
using TechnicalAgent = CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent;

namespace CSweet.DeliveryWorkflow.Tests;

public sealed partial class AgentDeliveryJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("undispatched")]
    [InlineData("attempted")]
    [InlineData("lease")]
    [InlineData("result")]
    [InlineData("expired")]
    [InlineData("revised")]
    [InlineData("nonowner")]
    [InlineData("changed-digest")]
    [InlineData("power-cycle")]
    [InlineData("unconfirmed-power-cycle")]
    public async Task Owner_recovers_a_scoped_restore_after_verified_dispatch_history(string scenario)
    {
        var powerCycle = scenario is "power-cycle" or "unconfirmed-power-cycle";
        var options = new DbContextOptionsBuilder<CSweet.Infrastructure.Persistence.CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var f = new HierarchicalDeliveryServiceTests.Fixture(false, options);
        await f.Seed();
        var (installation, inbox, clock, service, session) = await SetUpVictorReviewAsync(f);
        var first = await inbox.ClaimAsync(session, default);
        Assert.NotNull(first);
        var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(Json)!;
        var candidate = assignment.Candidate!;
        var repository = Assert.Single(candidate.Repositories);
        var env = new ComputeEnvironment { Id = Guid.NewGuid(), OrganizationId = f.Org, InstallationId = installation.Id,
            WorkstreamId = f.Project, Generation = 2, State = ComputeLifecycleState.Busy, ProviderResourceId = "vm-1", ProviderNodeId = Guid.NewGuid(), ProviderId = "test-office",
            LeaseExpiresAt = DateTimeOffset.MaxValue };
        var spec = new ComputeSpecification("linux", "x64", "office-alpine", new(2, 2048, 20480), 0);
        env.SpecificationJson = JsonSerializer.Serialize(spec, ComputeProtocol.Json);
        var authority = new List<ComputeActionAuthorization>();
        foreach (var action in new[] { InfrastructureActions.Execute, InfrastructureActions.Outbound })
        {
            var outbound = action == InfrastructureActions.Outbound;
            var grant = new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = f.Org, SubjectId = installation.Id,
                SubjectKind = GrantSubjectKind.AgentInstallation, ScopeKind = GrantScopeKind.Workstream, ScopeId = f.Project,
                Action = action, GrantedAt = clock.Now.AddMinutes(-1), ExpiresAt = outbound ? clock.Now.AddHours(2) : DateTimeOffset.MaxValue,
                ConstraintsJson = JsonSerializer.Serialize(new ComputeGrantConstraints(1, spec.Resources, 1, 0, ["linux"], ["x64"],
                    [spec.TemplateId], AllowOutbound: outbound, EnvironmentId: env.Id,
                    AllowedDependencyRegistries: outbound ? [ComputeNodeDependencies.Registry] : null), ComputeProtocol.Json) };
            authority.Add(new(grant.Id, grant.Revision, action, grant.ExpiresAt.Value));
            if (outbound && scenario == "expired") grant.ExpiresAt = clock.Now;
            if (outbound && scenario == "revised") grant.Revision++;
            f.Db.Add(grant);
        }

        var key = $"compute-node2:{assignment.ExecutionId:N}:{Hash(candidate.Digest + ":initial")}";
        var deps = ComputeNodeDependencyTests.Dependencies();
        var root = $"/var/lib/csweet-compute/work/review-{repository.RepositoryId:N}-{candidate.Digest[..16]}";
        var command = new ComputeGuestCommand(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key + ":0")).AsSpan(0, 16)),
            "/bin/sh", "/var/lib/csweet-compute/work", ["-c", DeliveryComputeTest.RestoreScript(root, Hash("archive"), deps.LockfileSha256)], 30, 8192);
        var workload = new ComputeWorkload(command, NodeDependencies: deps);
        var op = new ComputeOperation { Id = Guid.NewGuid(), OrganizationId = f.Org, InstallationId = installation.Id, EnvironmentId = env.Id,
            Generation = 2, Action = InfrastructureActions.Execute, IdempotencyKey = key + ":cmd:0", AuthorityJson = JsonSerializer.Serialize(authority, ComputeProtocol.Json),
            WorkloadJson = JsonSerializer.Serialize(workload, ComputeProtocol.Json),
            RequestDigest = ComputeProtocol.Digest(JsonSerializer.Serialize(new { EnvironmentId = env.Id, ExpectedGeneration = 1L, workload }, ComputeProtocol.Json)) };
        f.Db.AddRange(op, env);
        f.Author.PermissionLevel = scenario == "nonowner" ? OrganizationPermissionLevel.Contributor : OrganizationPermissionLevel.Owner;
        await f.Db.SaveChangesAsync();
        var runtime = new AgentTestRuntime();
        var states = new OperatingStateFixture(runtime);
        states.Seed(key, new { environmentId = env.Id, generation = 1, mode = "node", networked = false, pendingStage = "restore",
            pending = new { environmentId = env.Id, expectedGeneration = 1, idempotencyKey = op.IdempotencyKey, command, nodeDependencies = deps },
            operationId = op.Id });
        runtime.RegisterCapability<ReadWorkDeliveryPlansRequest, IReadOnlyList<WorkDeliveryPlanResponse>>(WorkDeliveryCapabilities.Read,
            async (_, _) => [await f.Read()]);
        runtime.RegisterCapability<JsonElement, JsonElement>(AgentCompute.ComputeCapabilities.Read, (input, ct) =>
            Task.FromResult(input.TryGetProperty("defaults", out _) ? Element(new AgentCompute.ComputeDefaults("Ready", f.Project, spec.TemplateId, null)
                { Features = ["guest-execution", "python", "office-npm-restore-v1"], CachedImages = ["csweet/python:3.12"] })
                : input.TryGetProperty("operationId", out _) ? Element(new AgentCompute.ComputeOperation(op.Id, env.Id, op.Generation, op.Status, op.FailureCode,
                    op.ResultJson is null ? null : JsonSerializer.Deserialize<AgentCompute.ComputeWorkloadResult>(op.ResultJson, Json)))
                : Element(new AgentCompute.ComputeEnvironment(env.Id, env.Revision, env.Generation, "running", "busy", "ephemeral", clock.Now, env.LeaseExpiresAt, null))));
        async Task<JsonElement> Run(WorkExecutionAssignment work, string expected)
        {
            var host = new AgentTestHost(new TechnicalAgent(), runtime, installationId: installation.Id.ToString(), businessId: f.Org.ToString());
            var reply = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, work);
            Assert.True(reply.Succeeded, reply.Error);
            var outcome = reply.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Json)!;
            Assert.True(outcome.OutcomeCode == expected, outcome.Summary);
            return reply.Value.Value;
        }
        var waiting = await Run(assignment, "awaiting-compute");
        await inbox.CompleteAsync(session, first.WorkId, first.Attempt, first.LeaseToken, new(true, waiting, null), default);
        await service.PulseAsync();
        op.Status = "Blocked";
        env.LastFailureCode = op.FailureCode = "dispatch-authority-denied";
        if (powerCycle)
        {
            op.Status = "Completed";
            op.Attempts = 1;
            op.CompletedAt = clock.Now;
            env.LastFailureCode = op.FailureCode = null;
            env.State = ComputeLifecycleState.Ready;
            op.ResultJson = JsonSerializer.Serialize(new ComputeWorkloadResult(ErrorCode: "outcome-unknown"), Json);
        }
        if (scenario == "attempted") op.Attempts = 1;
        if (scenario == "lease") op.DispatchLeaseId = Guid.NewGuid();
        if (scenario == "result") op.LastResultSequence = 1;
        if (scenario == "changed-digest") op.RequestDigest = Hash("different request");
        await f.Db.SaveChangesAsync();
        await service.PulseAsync();
        var second = await inbox.ClaimAsync(session, default);
        Assert.NotNull(second);
        var review = second.Payload.Deserialize<WorkExecutionAssignment>(Json)!;
        var rejection = await Run(review, "changes_requested");
        await inbox.CompleteAsync(session, second.WorkId, second.Attempt, second.LeaseToken, new(true, rejection, null), default);
        await service.PulseAsync();
        var plan = await f.Read();
        var stopped = plan.Executions.Single(x => x.Id == assignment.ExecutionId);
        Assert.Equal(powerCycle ? DeliveryProcessingFailures.InterruptedManagedRestore : DeliveryProcessingFailures.UndispatchedManagedRestore, stopped.BlockedReason);
        if (powerCycle)
        {
            foreach (var action in new[] { InfrastructureActions.Stop, InfrastructureActions.Start })
            {
                f.Db.ComputeOperations.Add(new() { Id = Guid.NewGuid(), EnvironmentId = env.Id,
                    InstallationId = env.InstallationId, OrganizationId = env.OrganizationId, Generation = ++env.Generation,
                    Action = action, Status = "Completed", CompletedAt = clock.Now, LastResultSequence = 1,
                    LastResultDigest = scenario == "unconfirmed-power-cycle" ? null : Hash(action) });
            }
            await f.Db.SaveChangesAsync();
        }
        var recovery = new RecoverWorkDeliveryRequest(plan.Id, stopped.Id, stopped.Revision, "retry-restore", "Retry the pinned restore after verifying the workspace history.");
        if (scenario is not ("undispatched" or "power-cycle"))
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RecoverAsync(f.Org, f.Author.Id, recovery));
            Assert.Equal(powerCycle ? "Completed" : "Blocked", op.Status);
            Assert.Equal(powerCycle ? ComputeLifecycleState.Ready : ComputeLifecycleState.Busy, env.State);
            Assert.Contains((await f.Read()).Findings, x => x.Status == "Open");
            return;
        }
        await service.RecoverAsync(f.Org, f.Author.Id, recovery);
        await service.RecoverAsync(f.Org, f.Author.Id, recovery);
        await inbox.CompleteAsync(session, second.WorkId, second.Attempt, second.LeaseToken, new(true, rejection, null), default);
        await service.PulseAsync();
        await service.PulseAsync();
        var next = await inbox.ClaimAsync(session, default);
        Assert.NotNull(next);
        var retry = next.Payload.Deserialize<WorkExecutionAssignment>(Json)!;
        Assert.Equal((review.ExecutionId, installation.Id, candidate.Digest), (retry.ExecutionId, retry.AgentInstallationId, retry.Candidate!.Digest));
        Assert.NotEqual(review.AttemptId, retry.AttemptId);
        Assert.Equal(3, await f.Db.AgentWorkItems.CountAsync(w => w.SourceType == "WorkDeliveryStage"));
        Assert.Equal((powerCycle ? "Completed" : "Superseded", powerCycle ? 1 : 0, 2L), (op.Status, op.Attempts, op.Generation));
        Assert.Equal(ComputeLifecycleState.Ready, env.State);
        Assert.Equal(JsonSerializer.Serialize(authority, ComputeProtocol.Json), op.AuthorityJson);
    }
}
