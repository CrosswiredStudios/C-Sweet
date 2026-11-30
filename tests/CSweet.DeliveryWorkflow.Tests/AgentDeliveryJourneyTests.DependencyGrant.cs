using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Infrastructure.Compute;
using CSweet.UnitTests;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using AgentCompute = CSweet.Agent.SDK.Compute;
using TechnicalAgent = CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent;

namespace CSweet.DeliveryWorkflow.Tests;

public sealed partial class AgentDeliveryJourneyTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public async Task Victor_retries_a_pinned_restore_with_a_two_hour_grant_on_an_indefinite_workspace()
    {
        await using var f = new ComputeDispatchTests.Fixture();
        await f.InitializeAsync();
        var store = f.Broker;
        var db = store.Db;
        var environment = await db.ComputeEnvironments.SingleAsync();
        var spec = JsonSerializer.Deserialize<CSweet.Domain.Compute.ComputeSpecification>(environment.SpecificationJson, ComputeProtocol.Json)!;
        environment.SpecificationJson = JsonSerializer.Serialize(spec with { LifetimeSeconds = 0 }, ComputeProtocol.Json);
        environment.LeaseExpiresAt = DateTimeOffset.MaxValue;
        environment.ProviderResourceId = Guid.NewGuid().ToString("D");
        environment.State = ComputeLifecycleState.Ready;
        (await db.ComputeOperations.SingleAsync()).Status = "Completed";
        await db.SaveChangesAsync();
        foreach (var action in new[] { InfrastructureActions.Execute, InfrastructureActions.Outbound })
        {
            await ComputeWorkloadTests.GrantAsync(store, action);
            var grant = await db.ScopedActionGrants.SingleAsync(g => g.Action == action);
            var constraints = JsonSerializer.Deserialize<ComputeGrantConstraints>(grant.ConstraintsJson, ComputeProtocol.Json)!;
            var outbound = action == InfrastructureActions.Outbound;
            grant.ExpiresAt = outbound ? f.Time.Now.AddHours(2) : DateTimeOffset.MaxValue;
            grant.ConstraintsJson = JsonSerializer.Serialize(constraints with { EnvironmentId = environment.Id,
                MaximumLifetimeSeconds = 0, AllowOutbound = outbound, AllowedDependencyRegistries = outbound ? [ComputeNodeDependencies.Registry] : null }, ComputeProtocol.Json);
            await db.SaveChangesAsync();
        }

        var employee = Guid.NewGuid();
        var candidate = new WorkDeliveryCandidate(new string('a', 64), 1,
            [new(Guid.NewGuid(), "release", "main", new string('b', 40), new string('c', 40), new string('d', 40))], []);
        var stage = JsonSerializer.Deserialize<WorkStageExecutionResponse>("{}")! with { Id = Guid.NewGuid(),
            StageKey = "build-readiness", AgentInstallationId = store.Installation, OrganizationUserId = employee };
        var execution = JsonSerializer.Deserialize<WorkDeliveryExecutionResponse>("{}")! with { Id = Guid.NewGuid(),
            CurrentStageKey = stage.StageKey, Candidate = candidate, Stages = [stage] };
        var plan = JsonSerializer.Deserialize<WorkDeliveryPlanResponse>("{}")! with { Id = Guid.NewGuid(), WorkstreamId = store.Workstream,
            Status = "Active", ScopeRevision = 1, Executions = [execution],
            Branches = [new(candidate.Repositories[0].RepositoryId, "Release", null, "release", "main") { ReadinessMode = "compute-test" }],
            Scopes = [new("Release", null, Guid.NewGuid(), 1, [], new(["Run source"], ["HTTP works"]), [])] };
        var assignment = new WorkExecutionAssignment(execution.Id, stage.Id, Guid.NewGuid(), store.Organization, store.Workstream,
            Guid.NewGuid(), null, "Release", plan.Id, 1, null, null, 1, "Release", null, stage.StageKey, 0, 1,
            DateTimeOffset.UtcNow.AddHours(1), "Test", JsonSerializer.SerializeToElement(new {}), JsonSerializer.SerializeToElement(new {}),
            [], [], candidate) { OrganizationUserId = employee, AgentInstallationId = store.Installation };

        var runtime = new AgentTestRuntime();
        var states = new OperatingStateFixture(runtime);
        var epoch = Hash(candidate.Digest + ":initial");
        var key = $"compute-node2:{execution.Id:N}:{epoch}";
        var dependencies = ComputeNodeDependencyTests.Dependencies();
        var pinned = new AgentCompute.ComputeNodeDependencies(dependencies.LockfileSha256,
            dependencies.Packages.Select(p => new AgentCompute.ComputeNodePackage(p.Url, p.Integrity)).ToArray());
        var pending = new AgentCompute.ExecuteComputeCommandRequest(environment.Id, environment.Generation, key + ":restore",
            new(Guid.NewGuid(), "/bin/sh", "/tmp", ["-c", "npm ci --offline"]), pinned);
        states.Seed(key, new { environmentId = environment.Id, generation = environment.Generation, mode = "node",
            networked = false, pendingStage = "restore", pending });
        runtime.RegisterCapability<ReadWorkDeliveryPlansRequest, IReadOnlyList<WorkDeliveryPlanResponse>>(WorkDeliveryCapabilities.Read,
            (_, _) => Task.FromResult<IReadOnlyList<WorkDeliveryPlanResponse>>([plan]));
        runtime.RegisterCapability<JsonElement, JsonElement>(AgentCompute.ComputeCapabilities.Read, async (request, ct) =>
        {
            if (request.TryGetProperty("defaults", out _))
                return JsonSerializer.SerializeToElement(new AgentCompute.ComputeDefaults("Ready", store.Workstream, spec.TemplateId, null)
                    { Features = ["guest-execution", "python", "office-npm-restore-v1"], CachedImages = ["csweet/python:3.12"] }, Json);
            if (request.TryGetProperty("operationId", out var op))
                return JsonSerializer.SerializeToElement(await store.Broker.ReadOperationAsync(store.Organization, store.Installation, op.GetGuid(), ct), Json);
            var current = await db.ComputeEnvironments.AsNoTracking().SingleAsync(e => e.Id == environment.Id, ct);
            return JsonSerializer.SerializeToElement(new AgentCompute.ComputeEnvironment(current.Id, current.Revision, current.Generation,
                "running", current.State.ToString().ToLowerInvariant(), "ephemeral", current.CreatedAt, current.LeaseExpiresAt, null), Json);
        });
        runtime.RegisterCapability<RequestComputeWorkload, ComputeOperationView>(AgentCompute.ComputeCapabilities.Execute,
            (request, ct) => store.Broker.SubmitWorkloadAsync(store.Organization, store.Installation, request, ct));

        // Redeliver the actual callback on a fresh host over the saved operation receipt.
        for (var delivery = 0; delivery < 2; delivery++)
        {
            var host = new AgentTestHost(new TechnicalAgent(), runtime, installationId: store.Installation.ToString(), businessId: store.Organization.ToString());
            var reply = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            Assert.True(reply.Succeeded, reply.Error);
            var outcome = reply.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Json)!;
            Assert.True(outcome.OutcomeCode == "awaiting-compute", outcome.Summary);
            var id = Assert.Single(outcome.Output.Deserialize<WorkDeliveryComputePending>(Json)!.OperationIds);
            var operation = await db.ComputeOperations.SingleAsync(o => o.Action == InfrastructureActions.Execute);
            Assert.Equal((pending.IdempotencyKey, environment.Id, id), (operation.IdempotencyKey, operation.EnvironmentId, operation.Id));
        }
        var restore = await db.ComputeOperations.SingleAsync(o => o.Action == InfrastructureActions.Execute);
        var packet = await f.Authorizer().ClaimAsync(restore.Id, default);
        Assert.NotNull(packet);
        Assert.Equal(dependencies.LockfileSha256, packet.Workload!.NodeDependencies!.LockfileSha256);
        var dispatch = Assert.Single(f.Signing.Claims);
        var outboundExpiry = f.Time.Now.AddHours(2);
        Assert.Equal(outboundExpiry, dispatch.Grants.Single(g => g.Action == InfrastructureActions.Outbound).ExpiresAt);
        using var nodeKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var trust = new ComputeResultTests.Trust(new("node", store.Organization, dispatch.NodeId, dispatch.ProviderId,
            Convert.ToBase64String(nodeKey.ExportSubjectPublicKeyInfo())));
        var access = new ComputeDependencyAccess(db, new(trust, f.Time), store.Broker, f.Time);
        SignedComputeProviderWorkRequest Proof(int bytes, Guid dispatchId)
        {
            var request = new ComputeProviderWorkRequest(store.Organization, dispatch.NodeId, dispatch.ProviderId,
                Guid.NewGuid(), f.Time.Now, f.Time.Now.AddMinutes(1), OperationId: restore.Id, InputOffset: bytes, DispatchId: dispatchId);
            var json = JsonSerializer.Serialize(request, ComputeProtocol.Json);
            var signature = nodeKey.SignData(ComputeProtocol.WorkRequestPayload(json), HashAlgorithmName.SHA256);
            return new("node", json, Convert.ToBase64String(signature));
        }

        f.Time.Now = f.Time.Now.AddMinutes(5);
        Assert.True((await access.ReportProgressAsync(Proof(18000, dispatch.DispatchId), default)).Allowed);
        var renewed = restore.DispatchLeaseExpiresAt;
        Assert.Equal(f.Time.Now.AddMinutes(8), renewed);
        f.Time.Now = f.Time.Now.AddMinutes(5);
        Assert.True((await access.ReportProgressAsync(Proof(18000, dispatch.DispatchId), default)).Allowed);
        Assert.Equal(renewed, restore.DispatchLeaseExpiresAt);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => access.ReportProgressAsync(Proof(36000, Guid.NewGuid()), default));
        Assert.True((await access.ReportProgressAsync(Proof(36000, dispatch.DispatchId), default)).Allowed);
        Assert.Equal(f.Time.Now.AddMinutes(8), restore.DispatchLeaseExpiresAt);
        var outboundGrant = await db.ScopedActionGrants.SingleAsync(g => g.Action == InfrastructureActions.Outbound);
        Assert.Equal(outboundExpiry, outboundGrant.ExpiresAt);
        outboundGrant.RevokedAt = f.Time.Now;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => access.ReportProgressAsync(Proof(54000, dispatch.DispatchId), default));
        Assert.Equal(36000, restore.DependencyVerifiedBytes);
    }
}
