using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.WorkManagement;
using DomainWork = CSweet.Domain.WorkManagement;
using CSweet.UnitTests;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using AgentCompute = CSweet.Agent.SDK.Compute;
using TechnicalAgent = CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent;

namespace CSweet.DeliveryWorkflow.Tests;

public sealed partial class AgentDeliveryJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(true, true)]
    [InlineData(true, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, true, true)]
    [InlineData(true, true, false, true, true)]
    public async Task Victor_retries_a_pinned_restore_with_the_owners_grant_on_an_indefinite_workspace(bool untilRestored,
        bool project = false, bool changeIntegrity = false, bool needsSoftware = false, bool softwareOnly = false)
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
        if (needsSoftware)
            db.Remove(await db.Set<DomainWork.ProjectSoftware>().SingleAsync(x => x.ItemJson.Contains("phaser")));
        (await db.ComputeOperations.SingleAsync()).Status = "Completed";
        await db.SaveChangesAsync();
        var dependencies = ComputeNodeDependencyTests.Dependencies();
        foreach (var action in new[] { InfrastructureActions.Execute, InfrastructureActions.Outbound })
        {
            if (untilRestored && action == InfrastructureActions.Outbound)
            {
                var manifest = (await db.AgentInstallations.Include(i => i.Grant).SingleAsync()).Grant!;
                var capabilities = JsonSerializer.Deserialize<List<string>>(manifest.RequiredCapabilitiesJson)!;
                capabilities.Add(action);
                manifest.RequiredCapabilitiesJson = JsonSerializer.Serialize(capabilities);
                await db.SaveChangesAsync();
                continue;
            }
            await ComputeWorkloadTests.GrantAsync(store, action);
            var grant = await db.ScopedActionGrants.SingleAsync(g => g.Action == action);
            var constraints = JsonSerializer.Deserialize<ComputeGrantConstraints>(grant.ConstraintsJson, ComputeProtocol.Json)!;
            var outbound = action == InfrastructureActions.Outbound;
            grant.ExpiresAt = outbound ? f.Time.Now.AddHours(2) : DateTimeOffset.MaxValue;
            grant.ConstraintsJson = JsonSerializer.Serialize(constraints with { EnvironmentId = environment.Id,
                AllowedPublishedPorts = outbound ? null : constraints.AllowedPublishedPorts,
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
        var session = new AgentSession("session", "reviewer", store.Installation.ToString(), store.Organization.ToString(),
            "runtime", "tick", new(new HashSet<string>(), new HashSet<string>(),
                new HashSet<string> { InfrastructureActions.Execute, InfrastructureActions.Read, InfrastructureActions.Outbound }, 1));
        async Task<JsonElement> Invoke(string action, JsonElement request)
        {
            var response = await ComputeCapabilityTests.Invoke(new ComputeCapabilityHandler(store.Broker), session, action, request);
            if (!response.Succeeded)
            {
                Assert.Equal("compute_authority_denied", response.FailureCode);
                throw new PlatformCapabilityException(action, PlatformCapabilityErrorCode.Denied, response.Error!);
            }
            return JsonSerializer.Deserialize<JsonElement>(response.Payload.Span);
        }
        var states = new OperatingStateFixture(runtime);
        var epoch = Hash(candidate.Digest + ":initial");
        var key = $"compute-node2:{execution.Id:N}:{epoch}";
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
            if (request.TryGetProperty("operationId", out _))
                return await Invoke(InfrastructureActions.Read, request);
            var current = await db.ComputeEnvironments.AsNoTracking().SingleAsync(e => e.Id == environment.Id, ct);
            return JsonSerializer.SerializeToElement(new AgentCompute.ComputeEnvironment(current.Id, current.Revision, current.Generation,
                "running", current.State.ToString().ToLowerInvariant(), "ephemeral", current.CreatedAt, current.LeaseExpiresAt, null), Json);
        });
        runtime.RegisterCapability<JsonElement, JsonElement>(AgentCompute.ComputeCapabilities.Execute,
            (request, _) => Invoke(InfrastructureActions.Execute, request));

        Guid? approvalId = null;
        if (untilRestored)
        {
            for (var i = 0; i < 2; i++)
            {
                var host = new AgentTestHost(new TechnicalAgent(), runtime, installationId: store.Installation.ToString(), businessId: store.Organization.ToString());
                var reply = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
                Assert.True(reply.Succeeded, reply.Error);
                var wait = reply.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Json)!;
                Assert.Equal("awaiting-compute", wait.OutcomeCode);
                Assert.Empty(wait.Output.Deserialize<WorkDeliveryComputePending>(Json)!.OperationIds);
                var held = await db.ComputeOperations.SingleAsync(o => o.Action == InfrastructureActions.Execute);
                approvalId ??= held.Id;
                Assert.Equal(approvalId, held.Id);
                Assert.True(ComputeBroker.WasDeniedBeforeDispatch(held));
                Assert.Null(await f.Authorizer().ClaimAsync(held.Id, default));
                Assert.Empty(f.Signing.Claims);
            }
            // The actual callback above returned no operation IDs. An owner grant should wake
            // that review before its retry deadline, even across a host restart.
            var retained = new DomainWork.WorkDeliveryPlan { OrganizationId = store.Organization, WorkstreamId = store.Workstream };
            var review = new DomainWork.WorkStageExecution { AgentInstallationId = store.Installation, CreatedAt = f.Time.Now.AddSeconds(-1) };
            Task<bool> CanResume() => WorkDeliveryService.ComputeChangedSinceReviewAsync(db, retained, review, f.Time.Now, default);
            Assert.False(await CanResume());
            if (softwareOnly)
            {
                var owner = await ComputeSoftwareTests.AddOwnerAsync(store);
                var reviews = new SoftwareReviews(db, store.Organization, store.Workstream, f.Time.Now);
                var library = Assert.Single((await reviews.ReadAsync(null, default)).Reviews.Items, x => x.State == "Pending");
                Assert.Equal(approvalId, library.OperationId);
                await reviews.DecideAsync(owner, null, new([new(library.Id, library.Revision)], "Approved", "Allow for project"), default);
                Assert.Equal(owner, (await db.ComputeProjectPackages.SingleAsync()).ApprovedBy);
                Assert.Equal(approvalId, (await db.ScopedActionGrants.SingleAsync(g => g.Action == InfrastructureActions.Outbound)).Id);
            }
            else await ComputeExplicitNetworkGrantTests.ApprovePendingRestoreAsync(f, approvalId!.Value, project);
            Assert.Equal(project, await db.ComputeProjectPackages.AnyAsync());
            Assert.True(await CanResume());
            Assert.Empty(f.Signing.Claims);
        }

        // Redeliver the actual callback on a fresh host over the saved operation receipt.
        for (var delivery = 0; delivery < 2; delivery++)
        {
            var host = new AgentTestHost(new TechnicalAgent(), runtime, installationId: store.Installation.ToString(), businessId: store.Organization.ToString());
            var reply = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            Assert.True(reply.Succeeded, reply.Error);
            var outcome = reply.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Json)!;
            Assert.True(outcome.OutcomeCode == "awaiting-compute", outcome.Summary);
            var id = Assert.Single(outcome.Output.Deserialize<WorkDeliveryComputePending>(Json)!.OperationIds);
            if (approvalId.HasValue) Assert.Equal(approvalId.Value, id);
            var operation = await db.ComputeOperations.SingleAsync(o => o.Action == InfrastructureActions.Execute);
            Assert.Equal((pending.IdempotencyKey, environment.Id, id), (operation.IdempotencyKey, operation.EnvironmentId, operation.Id));
        }
        var restore = await db.ComputeOperations.SingleAsync(o => o.Action == InfrastructureActions.Execute);
        if (needsSoftware && !softwareOnly)
        {
            Assert.Equal(("Blocked", ComputeSoftware.Pending, 0), (restore.Status, restore.FailureCode, restore.Attempts));
            Assert.Null(await f.Authorizer().ClaimAsync(restore.Id, default));
            Assert.Empty(f.Signing.Claims);
            var owner = await ComputeSoftwareTests.AddOwnerAsync(store);
            var reviews = new SoftwareReviews(db, store.Organization, store.Workstream, f.Time.Now);
            var library = Assert.Single((await reviews.ReadAsync(null, default)).Reviews.Items, x => x.State == "Pending");
            Assert.Equal(restore.Id, library.OperationId);
            await reviews.DecideAsync(owner, null, new([new(library.Id, library.Revision)], "Approved", "Allow this version"), default);
            Assert.Equal("Pending", restore.Status);
        }
        var packet = await f.Authorizer().ClaimAsync(restore.Id, default);
        Assert.NotNull(packet);
        Assert.Equal(dependencies.LockfileSha256, packet.Workload!.NodeDependencies!.LockfileSha256);
        var dispatch = Assert.Single(f.Signing.Claims);
        var outboundExpiry = untilRestored ? DateTimeOffset.MaxValue : f.Time.Now.AddHours(2);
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
        var firstProgress = restore.DependencyProgressAt;
        Assert.Equal(f.Time.Now, firstProgress);
        var renewed = restore.DispatchLeaseExpiresAt;
        Assert.Equal(f.Time.Now.AddMinutes(8), renewed);
        f.Time.Now = f.Time.Now.AddMinutes(5);
        Assert.True((await access.ReportProgressAsync(Proof(18000, dispatch.DispatchId), default)).Allowed);
        Assert.Equal(renewed, restore.DispatchLeaseExpiresAt);
        Assert.Equal(firstProgress, restore.DependencyProgressAt);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => access.ReportProgressAsync(Proof(36000, Guid.NewGuid()), default));
        Assert.True((await access.ReportProgressAsync(Proof(36000, dispatch.DispatchId), default)).Allowed);
        Assert.Equal(f.Time.Now.AddMinutes(8), restore.DispatchLeaseExpiresAt);
        Assert.Equal(60L, restore.DependencyBytesPerSecond);
        Assert.Equal(f.Time.Now, restore.DependencyProgressAt);
        var outboundGrant = await db.ScopedActionGrants.SingleAsync(g => g.Action == InfrastructureActions.Outbound);
        Assert.Equal(outboundExpiry, outboundGrant.ExpiresAt);
        if (untilRestored)
        {
            var scope = JsonSerializer.Deserialize<ComputeGrantConstraints>(outboundGrant.ConstraintsJson, ComputeProtocol.Json)!;
            Assert.False(scope.AllowsRestore(packet.Workload with { NodeDependencies = dependencies with { Packages = [] } }));
            Assert.False(scope.AllowsRestore(packet.Workload with { NodeDependencies = dependencies with { LockfileSha256 = new string('c', 64) } }));
            var result = new ComputeProviderResult(restore.Id, environment.Id, store.Organization, store.Installation,
                dispatch.ProviderId, dispatch.NodeId, restore.Generation, restore.Action, dispatch.SpecificationDigest, 1,
                environment.ProviderResourceId, ComputeLifecycleState.Ready, false, f.Time.Now, f.Time.Now.AddMinutes(1),
                Workload: new(Command: new(1, Guid.NewGuid(), packet.Workload.Command!.RequestId, 0, false, [], [], false)));
            var json = JsonSerializer.Serialize(result, ComputeProtocol.Json);
            var envelope = new SignedComputeProviderResult("node", json, Convert.ToBase64String(nodeKey.SignData(
                ComputeProtocol.ResultPayload(json), HashAlgorithmName.SHA256)));
            var reconciler = new ComputeResultReconciler(db, new(trust, f.Time), f.Time, store.Ledger);
            Assert.True(await reconciler.ApplyAsync(envelope, default));
            var grantRevision = outboundGrant.Revision;
            Assert.Equal(f.Time.Now, outboundGrant.RevokedAt);
            Assert.False(await reconciler.ApplyAsync(envelope, default));
            Assert.Equal(grantRevision, outboundGrant.Revision);
            var receipt = await store.Broker.SubmitWorkloadAsync(store.Organization, store.Installation,
                new(environment.Id, restore.Generation - 1, pending.IdempotencyKey, packet.Workload), default);
            Assert.Equal(restore.Id, receipt.Id);
            Assert.Single(await db.ComputeOperations.Where(o => o.Action == InfrastructureActions.Execute).ToListAsync());
            if (project)
            {
                var next = packet.Workload with { Command = packet.Workload.Command! with { RequestId = Guid.NewGuid() } };
                if (changeIntegrity)
                {
                    var changed = next with { NodeDependencies = ComputeNodeDependencyTests.Dependencies([9, 8]) };
                    await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.Broker.SubmitWorkloadAsync(store.Organization, store.Installation,
                        new(environment.Id, restore.Generation, "changed-integrity", changed), default));
                    var held = await db.ComputeOperations.SingleAsync(o => o.IdempotencyKey == "changed-integrity");
                    Assert.True(ComputeBroker.WasDeniedBeforeDispatch(held));
                    Assert.False(await db.ScopedActionGrants.AnyAsync(g => g.Id == held.Id));
                    return;
                }
                var again = await store.Broker.SubmitWorkloadAsync(store.Organization, store.Installation,
                    new(environment.Id, restore.Generation, "next-approved-restore", next), default);
                Assert.NotEqual(restore.Id, again.Id);
                var derived = await db.ScopedActionGrants.SingleAsync(g => g.Id == again.Id);
                Assert.True(JsonSerializer.Deserialize<ComputeGrantConstraints>(derived.ConstraintsJson, ComputeProtocol.Json)!.FromProjectPackages);
                Assert.NotNull(await f.Authorizer().ClaimAsync(again.Id, default));
            }
            return;
        }
        outboundGrant.RevokedAt = f.Time.Now;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => access.ReportProgressAsync(Proof(54000, dispatch.DispatchId), default));
        Assert.Equal(36000, restore.DependencyVerifiedBytes);
    }
}
