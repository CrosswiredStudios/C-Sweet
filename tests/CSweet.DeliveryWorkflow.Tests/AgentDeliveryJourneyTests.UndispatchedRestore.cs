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
    [InlineData("fetch-retry")]
    [InlineData("fetch-retained")]
    [InlineData("fetch-stale")]
    [InlineData("fetch-published")]
    [InlineData("fetch-denied")]
    [InlineData("fetch-dependent")]
    public async Task Owner_recovers_a_scoped_restore_after_verified_dispatch_history(string scenario)
    {
        var powerCycle = scenario is "power-cycle" or "unconfirmed-power-cycle";
        var fetch = scenario.StartsWith("fetch-", StringComparison.Ordinal);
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
        if (powerCycle || fetch)
        {
            op.Status = "Completed";
            op.Attempts = 1;
            op.CompletedAt = clock.Now;
            env.LastFailureCode = op.FailureCode = null;
            env.State = ComputeLifecycleState.Ready;
            op.ResultJson = JsonSerializer.Serialize(new ComputeWorkloadResult(ErrorCode: fetch ? "dependency-fetch-failed" : "outcome-unknown"), Json);
            // A retained rejection predates automatic recovery. Hold its environment until the handoff exists.
            if (fetch && scenario != "fetch-retry") env.State = ComputeLifecycleState.Busy;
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
        clock.Now = clock.Now.AddSeconds(1);
        await service.PulseAsync();
        var plan = await f.Read();
        var stopped = plan.Executions.Single(x => x.Id == assignment.ExecutionId);
        if (fetch)
        {
            if (scenario == "fetch-retry")
            {
                Assert.Empty(plan.Corrections);
                Assert.Empty(plan.Findings);
                Assert.Equal("Ready", stopped.Status);
            }
            else
            {
                Assert.Equal(DeliveryProcessingFailures.FailedManagedFetch, stopped.BlockedReason);
                env.State = ComputeLifecycleState.Ready;
                if (!await RecoverRetainedFetchAsync(f, service, plan, stopped, scenario)) return;
            }
            await inbox.CompleteAsync(session, second.WorkId, second.Attempt, second.LeaseToken, new(true, rejection, null), default);
            await service.PulseAsync();
            await service.PulseAsync();
            var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
            var fresh = lease.Payload.Deserialize<WorkExecutionAssignment>(Json)!;
            Assert.Equal((review.ExecutionId, installation.Id, candidate.Digest), (fresh.ExecutionId, fresh.AgentInstallationId, fresh.Candidate!.Digest));
            Assert.NotEqual(review.AttemptId, fresh.AttemptId);
            Assert.Equal(3, await f.Db.AgentWorkItems.CountAsync(w => w.SourceType == "WorkDeliveryStage"));
            Assert.Equal(("Completed", 1), (op.Status, op.Attempts));
            if (scenario == "fetch-retry")
            {
                // A fresh host and SDK epoch must not revive the old operation or enter a retry loop.
                var retryKey = $"compute-node2:{assignment.ExecutionId:N}:{Hash(candidate.Digest + ":" + review.StageExecutionId.ToString("N"))}";
                command = command with { RequestId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(retryKey + ":0")).AsSpan(0, 16)) };
                workload = new ComputeWorkload(command, NodeDependencies: deps);
                op = new ComputeOperation { Id = Guid.NewGuid(), OrganizationId = f.Org, InstallationId = installation.Id,
                    EnvironmentId = env.Id, Generation = ++env.Generation, Action = InfrastructureActions.Execute,
                    IdempotencyKey = retryKey + ":cmd:0", AuthorityJson = JsonSerializer.Serialize(authority, ComputeProtocol.Json),
                    WorkloadJson = JsonSerializer.Serialize(workload, ComputeProtocol.Json),
                    RequestDigest = ComputeProtocol.Digest(JsonSerializer.Serialize(new { EnvironmentId = env.Id, ExpectedGeneration = 2L, workload }, ComputeProtocol.Json)) };
                f.Db.Add(op);
                await f.Db.SaveChangesAsync();
                states.Seed(retryKey, new { environmentId = env.Id, generation = 2, mode = "node", networked = false, pendingStage = "restore",
                    pending = new { environmentId = env.Id, expectedGeneration = 2, idempotencyKey = op.IdempotencyKey, command, nodeDependencies = deps },
                    operationId = op.Id });
                var pending = await Run(fresh, "awaiting-compute");
                await inbox.CompleteAsync(session, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, pending, null), default);
                await service.PulseAsync();
                op.Status = "Completed";
                op.Attempts = 1;
                op.CompletedAt = clock.Now;
                op.ResultJson = JsonSerializer.Serialize(new ComputeWorkloadResult(ErrorCode: "dependency-fetch-failed"), Json);
                await f.Db.SaveChangesAsync();
                await service.PulseAsync();
                var final = await inbox.ClaimAsync(session, default);
                Assert.NotNull(final);
                var refusal = await Run(final.Payload.Deserialize<WorkExecutionAssignment>(Json)!, "changes_requested");
                await inbox.CompleteAsync(session, final.WorkId, final.Attempt, final.LeaseToken, new(true, refusal, null), default);
                await service.PulseAsync();
                await service.PulseAsync();
                var exhausted = await f.Read();
                Assert.Equal("Blocked", exhausted.Executions.Single(e => e.Id == fresh.ExecutionId).Status);
                Assert.Empty(exhausted.Corrections);
                Assert.Equal(4, await f.Db.AgentWorkItems.CountAsync(w => w.SourceType == "WorkDeliveryStage"));
                Assert.Null(await inbox.ClaimAsync(session, default));
            }
            return;
        }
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
