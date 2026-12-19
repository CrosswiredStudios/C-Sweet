using CSweet.Application.Setup;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using FleetExecutionNode = CSweet.Domain.Setup.ExecutionNode;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class ExecutionWorkloadOrchestratorTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 10, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SchedulerUsesDeterministicDominantResourcePlacement()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(Now);
        var pool = Pool();
        var busier = Node(pool, Guid.Parse("10000000-0000-0000-0000-000000000000"));
        var quieter = Node(pool, Guid.Parse("20000000-0000-0000-0000-000000000000"));
        db.AddRange(pool, busier, quieter);
        db.ExecutionWorkloadAssignments.Add(Assignment(pool.Id, busier.Id, 3, 3072));
        var buildId = Guid.NewGuid();
        db.AgentBuildJobs.Add(new AgentBuildJob { Id = buildId, PackageVersionId = Guid.NewGuid() });
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, clock);
        var queued = await scheduler.SubmitAsync(Request(buildId, pool.Id));

        Assert.Equal(1, await scheduler.AssignPendingAsync());

        var assignment = await db.ExecutionWorkloadAssignments.SingleAsync(x => x.Id == queued.AssignmentId);
        Assert.Equal(quieter.Id, assignment.ExecutionNodeId);
        Assert.Equal(ExecutionAssignmentStatus.Assigned, assignment.Status);
    }

    [Fact]
    public async Task CapacityProbeHonorsTheOfficeConcurrentWorkloadLimit()
    {
        await using var db = CreateDb();
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        node.MaximumConcurrentWorkloads = 1;
        db.AddRange(pool, node, Assignment(pool.Id, node.Id, 1, 512));
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, new MutableTimeProvider(Now));
        var request = Request(Guid.NewGuid(), pool.Id);

        Assert.False(await scheduler.HasCapacityAsync(request));

        node.MaximumConcurrentWorkloads = 2;
        await db.SaveChangesAsync();

        Assert.True(await scheduler.HasCapacityAsync(request));
        Assert.Single(db.ExecutionWorkloadAssignments);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelled_idle_assignment_holds_its_slot_until_runtime_shutdown_is_confirmed(bool poolLimit)
    {
        await using var db = CreateDb();
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        if (poolLimit) pool.MaximumActiveWorkloads = 1;
        else node.MaximumConcurrentWorkloads = 1;
        var donor = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = Guid.NewGuid(), TickId = Guid.NewGuid() };
        donor.TransitionTo(AgentRuntimeStatus.Stopping, Now, AgentRuntimeManager.OnDemandCapacityReleaseReason);
        var assignment = Assignment(pool.Id, node.Id, 1, 512);
        assignment.AgentBuildJobId = null;
        assignment.WorkloadKind = ExecutionWorkloadKind.Runtime;
        assignment.AgentRuntimeInstanceId = donor.Id;
        db.AddRange(pool, node, donor, assignment);
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, new MutableTimeProvider(Now));
        var request = Request(Guid.NewGuid(), pool.Id);
        Assert.True(await scheduler.CancelAsync(assignment.Id, "stop requested"));
        Assert.False(await scheduler.HasCapacityAsync(request));
        donor.TransitionTo(AgentRuntimeStatus.Cancelled, Now.AddSeconds(1));
        await db.SaveChangesAsync();
        Assert.True(await scheduler.HasCapacityAsync(request));
    }

    [Fact]
    public async Task DevelopmentPostureRequiresTwoSidedOptInAndCertifiedProvider()
    {
        await using var db = CreateDb();
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        node.LabelsJson = """
            {"csweet.security.profile":"development","csweet.security.development-assignments":"true"}
            """;
        var firstBuild = Guid.NewGuid();
        var secondBuild = Guid.NewGuid();
        db.AddRange(pool, node,
            new AgentBuildJob { Id = firstBuild, PackageVersionId = Guid.NewGuid() },
            new AgentBuildJob { Id = secondBuild, PackageVersionId = Guid.NewGuid() });
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, new MutableTimeProvider(Now));

        await scheduler.SubmitAsync(Request(firstBuild, pool.Id));
        Assert.Equal(0, await scheduler.AssignPendingAsync());

        await scheduler.SubmitAsync(Request(secondBuild, pool.Id) with { AllowDevelopmentSecurityPosture = true });
        Assert.Equal(1, await scheduler.AssignPendingAsync());
        var assigned = await db.ExecutionWorkloadAssignments.SingleAsync(x => x.AgentBuildJobId == secondBuild);
        Assert.Equal(node.Id, assigned.ExecutionNodeId);
        Assert.Contains("\"allowDevelopmentSecurityPosture\":true", assigned.SpecificationJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SubmissionUsesTheSharedCanonicalAssignmentDigest()
    {
        await using var db = CreateDb();
        var pool = Pool();
        var buildId = Guid.NewGuid();
        db.AddRange(pool, new AgentBuildJob { Id = buildId, PackageVersionId = Guid.NewGuid() });
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, new MutableTimeProvider(Now));

        var reference = await scheduler.SubmitAsync(Request(buildId, pool.Id));

        var assignment = await db.ExecutionWorkloadAssignments.SingleAsync(x => x.Id == reference.AssignmentId);
        Assert.Equal(
            CSweet.Office.Contracts.Security.AssignmentEnvelope.Digest(assignment.SpecificationJson),
            assignment.SpecificationDigest);
    }

    [Fact]
    public async Task DispatchHashesTheExactPersistedJsonRepresentationSentToTheNode()
    {
        await using var db = CreateDb();
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        var specification = "{\"kind\":\"builder\"}";
        var canonical = CSweet.Office.Contracts.Security.AssignmentEnvelope.Digest(specification);
        var assignment = Assignment(pool.Id, node.Id, 1, 512);
        assignment.SpecificationJson = specification;
        assignment.SpecificationDigest = canonical;
        db.AddRange(pool, node, assignment);
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, new MutableTimeProvider(Now));

        var lease = Assert.Single(await scheduler.GetNodeAssignmentsAsync(node.Id, node.SessionEpoch));

        Assert.Equal(canonical, lease.SpecificationDigest);
        Assert.Equal(canonical, assignment.SpecificationDigest);
        assignment.SpecificationJson = "{ \"kind\": \"builder\" }";
        await db.SaveChangesAsync();
        var currentLease = Assert.Single(await scheduler.GetNodeAssignmentsAsync(node.Id, node.SessionEpoch));
        Assert.Equal(
            CSweet.Office.Contracts.Security.AssignmentEnvelope.Digest(assignment.SpecificationJson),
            currentLease.SpecificationDigest);
        Assert.NotEqual(canonical, currentLease.SpecificationDigest);
    }

    [Fact]
    public void BuildProgressExposesDispatchAndRetryState()
    {
        var assignment = new ExecutionWorkloadAssignment
        {
            Id = Guid.NewGuid(),
            Status = ExecutionAssignmentStatus.Pending,
            Attempt = 2,
            FailureCode = "assignment-lease-expired",
            SanitizedFailure = "The Office did not renew its lease."
        };

        var pending = FleetAgentBuildExecutor.ProgressState(assignment);

        Assert.Contains("Waiting for Office capacity or connection", pending.Detail, StringComparison.Ordinal);
        Assert.Contains("start automatically", pending.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("No eligible", pending.Detail, StringComparison.Ordinal);
        Assert.Contains("Retry attempt 2", pending.Detail, StringComparison.Ordinal);
        Assert.Contains("did not renew", pending.Detail, StringComparison.Ordinal);
        assignment.Status = ExecutionAssignmentStatus.Assigned;
        assignment.ExecutionNodeId = Guid.NewGuid();
        assignment.ProviderId = "hyperv-gen2";
        assignment.ExecutionNode = new FleetExecutionNode
        {
            Id = assignment.ExecutionNodeId.Value,
            MachineName = "satellite-1",
            NodeVersion = "1.0.2"
        };

        var dispatched = FleetAgentBuildExecutor.ProgressState(assignment);

        Assert.Contains("satellite-1 (version 1.0.2)", dispatched.Detail, StringComparison.Ordinal);
        Assert.Contains("accept the signed assignment", dispatched.Detail, StringComparison.Ordinal);

        assignment.Status = ExecutionAssignmentStatus.Running;
        var running = FleetAgentBuildExecutor.ProgressState(assignment);

        Assert.False(running.Succeeded);
        Assert.Contains("builder VM started", running.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("waiting for its authenticated guest channel", running.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExpiredLeaseIncrementsEpochAndRejectsLateResult()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(Now);
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        var buildId = Guid.NewGuid();
        db.AddRange(pool, node, new AgentBuildJob { Id = buildId, PackageVersionId = Guid.NewGuid() });
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, clock);
        var reference = await scheduler.SubmitAsync(Request(buildId, pool.Id));
        await scheduler.AssignPendingAsync();
        var assigned = await db.ExecutionWorkloadAssignments.SingleAsync(x => x.Id == reference.AssignmentId);
        var oldEpoch = assigned.FencingEpoch;
        clock.Advance(TimeSpan.FromSeconds(61));

        Assert.Equal(1, await scheduler.FenceExpiredAsync());
        Assert.False(await scheduler.ReportStatusAsync(node.Id, assigned.Id, oldEpoch,
            ExecutionAssignmentStatus.Completed, null, null, null));
        Assert.Equal(oldEpoch + 1, assigned.FencingEpoch);
        Assert.Equal(ExecutionAssignmentStatus.Pending, assigned.Status);
    }

    [Fact]
    public async Task ThirdUnacknowledgedDeliveryFailsWithActionableNodeDiagnostic()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(Now);
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        var assignment = Assignment(pool.Id, node.Id, 1, 512);
        assignment.Status = ExecutionAssignmentStatus.Assigned;
        assignment.Attempt = 3;
        assignment.LeaseExpiresAt = Now.AddSeconds(30);
        db.AddRange(pool, node, assignment);
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, clock);
        clock.Advance(TimeSpan.FromSeconds(31));

        Assert.Equal(1, await scheduler.FenceExpiredAsync());

        Assert.Equal(ExecutionAssignmentStatus.Failed, assignment.Status);
        Assert.Equal("assignment-not-acknowledged", assignment.FailureCode);
        Assert.Contains(assignment.Id.ToString("D"), assignment.SanitizedFailure, StringComparison.Ordinal);
        Assert.Contains(node.Id.ToString("D"), assignment.SanitizedFailure, StringComparison.Ordinal);
        Assert.Contains("CSweet.Office.Node", assignment.SanitizedFailure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NodeStatusCannotOverwriteControlPlaneArtifactResult()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(Now);
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        var buildId = Guid.NewGuid();
        db.AddRange(pool, node, new AgentBuildJob { Id = buildId, PackageVersionId = Guid.NewGuid() });
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, clock);
        var reference = await scheduler.SubmitAsync(Request(buildId, pool.Id));
        await scheduler.AssignPendingAsync();
        var assignment = await db.ExecutionWorkloadAssignments.SingleAsync(x => x.Id == reference.AssignmentId);
        assignment.ResultArtifactDigest = Digest;
        assignment.ResultArtifactLocator = "control-plane-locator";
        await db.SaveChangesAsync();

        Assert.True(await scheduler.ReportStatusAsync(node.Id, assignment.Id, assignment.FencingEpoch,
            ExecutionAssignmentStatus.Starting, null, null, null));
        Assert.True(await scheduler.ReportStatusAsync(node.Id, assignment.Id, assignment.FencingEpoch,
            ExecutionAssignmentStatus.Running, null, null,
            new ExecutionWorkloadResult("provider-instance", "bounded log")));
        Assert.True(await scheduler.ReportStatusAsync(node.Id, assignment.Id, assignment.FencingEpoch,
            ExecutionAssignmentStatus.Failed, "guest-exited", "The guest exited.",
            new ExecutionWorkloadResult("provider-instance", string.Empty)));

        Assert.Equal(Digest, assignment.ResultArtifactDigest);
        Assert.Equal("control-plane-locator", assignment.ResultArtifactLocator);
        Assert.Equal("provider-instance", assignment.ProviderInstanceId);
        Assert.Equal("bounded log", assignment.ResultLogExcerpt);
    }

    [Fact]
    public async Task StatusReportReloadsAfterArtifactGrantConcurrencyChange()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var controlDb = new CSweetDbContext(options);
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        var assignment = Assignment(pool.Id, node.Id, 1, 512);
        assignment.Status = ExecutionAssignmentStatus.Assigned;
        assignment.ArtifactDigest = Evidence;
        assignment.LeaseExpiresAt = Now.AddMinutes(1);
        controlDb.AddRange(pool, node, assignment,
            new AgentBuildJob { Id = assignment.AgentBuildJobId!.Value, PackageVersionId = Guid.NewGuid() });
        await controlDb.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(controlDb, new MutableTimeProvider(Now));

        Assert.NotNull(await scheduler.IssueArtifactReadGrantAsync(
            node.Id, assignment.Id, assignment.FencingEpoch));
        await using (var artifactTransferDb = new CSweetDbContext(options))
        {
            var transferred = await artifactTransferDb.ExecutionWorkloadAssignments.SingleAsync();
            transferred.AssignmentTokenHash = new string('d', 64);
            transferred.ArtifactGrantTransferHash = new string('e', 64);
            await artifactTransferDb.SaveChangesAsync();
        }

        Assert.True(await scheduler.ReportStatusAsync(
            node.Id, assignment.Id, assignment.FencingEpoch,
            ExecutionAssignmentStatus.Failed, "artifact-cache-failed", "The artifact cache failed.", null));

        await using var verificationDb = new CSweetDbContext(options);
        var updated = await verificationDb.ExecutionWorkloadAssignments.SingleAsync();
        Assert.Equal(ExecutionAssignmentStatus.Failed, updated.Status);
        Assert.Equal("artifact-cache-failed", updated.FailureCode);
    }

    [Fact]
    public async Task CancellationFencesTheNodeAndRejectsLateCompletion()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(Now);
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        var buildId = Guid.NewGuid();
        db.AddRange(pool, node, new AgentBuildJob { Id = buildId, PackageVersionId = Guid.NewGuid() });
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, clock);
        var reference = await scheduler.SubmitAsync(Request(buildId, pool.Id));
        await scheduler.AssignPendingAsync();
        var assignment = await db.ExecutionWorkloadAssignments.SingleAsync(x => x.Id == reference.AssignmentId);
        var nodeEpoch = assignment.FencingEpoch;

        Assert.True(await scheduler.CancelAsync(assignment.Id, "administrator cancellation"));
        Assert.False(await scheduler.ReportStatusAsync(node.Id, assignment.Id, nodeEpoch,
            ExecutionAssignmentStatus.Completed, null, null, null));
        Assert.Equal(nodeEpoch + 1, assignment.FencingEpoch);
        Assert.Equal(ExecutionAssignmentStatus.Cancelled, assignment.Status);
        Assert.Equal("control-plane-cancelled", assignment.FailureCode);
    }

    [Fact]
    public async Task ArtifactReadGrantIsHashedAndExpiresWithAssignmentLease()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(Now);
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        var buildId = Guid.NewGuid();
        db.AddRange(pool, node, new AgentBuildJob { Id = buildId, PackageVersionId = Guid.NewGuid() });
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, clock);
        var request = Request(buildId, pool.Id) with { ArtifactDigest = Evidence };
        var reference = await scheduler.SubmitAsync(request);
        await scheduler.AssignPendingAsync();
        var assignment = await db.ExecutionWorkloadAssignments.SingleAsync(x => x.Id == reference.AssignmentId);

        var grant = await scheduler.IssueArtifactReadGrantAsync(
            node.Id, assignment.Id, assignment.FencingEpoch);

        Assert.NotNull(grant);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(grant))), assignment.AssignmentTokenHash);
        var replacement = await scheduler.IssueArtifactReadGrantAsync(
            node.Id, assignment.Id, assignment.FencingEpoch);
        Assert.NotNull(replacement);
        Assert.NotEqual(grant, replacement);
        Assert.NotEqual(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(grant))), assignment.AssignmentTokenHash);
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Null(await scheduler.IssueArtifactReadGrantAsync(
            node.Id, assignment.Id, assignment.FencingEpoch));
    }

    [Fact]
    public async Task PoolBusinessAllowlistAndRequiredLabelsAreHardPlacementFilters()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(Now);
        var pool = Pool();
        pool.RequiredLabelsJson = "{\"region\":\"west\"}";
        pool.AllowedBusinessIdsJson = "[\"business-a\"]";
        var node = Node(pool, Guid.NewGuid());
        node.LabelsJson = "{\"region\":\"east\"}";
        var allowedBuild = Guid.NewGuid();
        var deniedBuild = Guid.NewGuid();
        db.AddRange(pool, node,
            new AgentBuildJob { Id = allowedBuild, PackageVersionId = Guid.NewGuid() },
            new AgentBuildJob { Id = deniedBuild, PackageVersionId = Guid.NewGuid() });
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, clock);
        var allowed = await scheduler.SubmitAsync(Request(allowedBuild, pool.Id) with { BusinessId = "business-a" });

        Assert.Equal(0, await scheduler.AssignPendingAsync());
        node.LabelsJson = "{\"region\":\"west\"}";
        await db.SaveChangesAsync();
        Assert.Equal(1, await scheduler.AssignPendingAsync());

        var denied = await scheduler.SubmitAsync(Request(deniedBuild, pool.Id) with { BusinessId = "business-b" });
        Assert.Equal(0, await scheduler.AssignPendingAsync());
        Assert.Equal(ExecutionAssignmentStatus.Assigned,
            (await db.ExecutionWorkloadAssignments.SingleAsync(x => x.Id == allowed.AssignmentId)).Status);
        Assert.Equal(ExecutionAssignmentStatus.Pending,
            (await db.ExecutionWorkloadAssignments.SingleAsync(x => x.Id == denied.AssignmentId)).Status);
    }

    [Fact]
    public async Task SchedulerAcceptsCurrentDevelopmentOfficeVersion()
    {
        await using var db = CreateDb();
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        node.NodeVersion = "0.1.0";
        var buildId = Guid.NewGuid();
        db.AddRange(pool, node, new AgentBuildJob { Id = buildId, PackageVersionId = Guid.NewGuid() });
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, new MutableTimeProvider(Now));
        var reference = await scheduler.SubmitAsync(Request(buildId, pool.Id));

        Assert.Equal(1, await scheduler.AssignPendingAsync());
        Assert.Equal(ExecutionAssignmentStatus.Assigned,
            (await db.ExecutionWorkloadAssignments.SingleAsync(x => x.Id == reference.AssignmentId)).Status);
    }

    [Fact]
    public async Task SchedulerRejectsOfficeBelowCurrentDevelopmentVersion()
    {
        await using var db = CreateDb();
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        node.NodeVersion = "0.0.9";
        var buildId = Guid.NewGuid();
        db.AddRange(pool, node, new AgentBuildJob { Id = buildId, PackageVersionId = Guid.NewGuid() });
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, new MutableTimeProvider(Now));
        var reference = await scheduler.SubmitAsync(Request(buildId, pool.Id));

        Assert.Equal(0, await scheduler.AssignPendingAsync());
        Assert.Equal(ExecutionAssignmentStatus.Pending,
            (await db.ExecutionWorkloadAssignments.SingleAsync(x => x.Id == reference.AssignmentId)).Status);
    }

    [Fact]
    public async Task ToolchainBuildRequiresDedicatedCapacityAndDeduplicatesExactBuild()
    {
        await using var db = CreateDb();
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        node.Providers.Single().SupportsToolchainBuildWorkloads = false;
        var runtimeId = Guid.NewGuid();
        var deliveryBuildId = Guid.NewGuid();
        await SeedSoftwareAsync(db, deliveryBuildId);
        db.AddRange(pool, node, new AgentRuntimeInstance
        {
            Id = runtimeId,
            TickId = Guid.NewGuid(),
            AgentInstallationId = Guid.NewGuid(),
            QueuedAt = Now,
            RuntimeDeadlineAt = Now.AddMinutes(30)
        });
        await db.SaveChangesAsync();
        var scheduler = new ExecutionWorkloadOrchestrator(db, new MutableTimeProvider(Now));
        var request = new ExecutionWorkloadRequest(
            ExecutionWorkloadKind.ToolchainBuild, null, runtimeId, pool.Id, "business-a", null,
            Digest, Evidence, 2, 2048, 4096, "{\"kind\":\"toolchainBuild\"}",
            DeliveryBuildId: deliveryBuildId);

        var first = await scheduler.SubmitAsync(request);
        var duplicate = await scheduler.SubmitAsync(request);
        Assert.Equal(first, duplicate);
        Assert.Equal(0, await scheduler.AssignPendingAsync());

        node.Providers.Single().SupportsToolchainBuildWorkloads = true;
        await db.SaveChangesAsync();
        Assert.Equal(1, await scheduler.AssignPendingAsync());
        var assignment = await db.ExecutionWorkloadAssignments.SingleAsync();
        Assert.Equal(runtimeId, assignment.AgentRuntimeInstanceId);
        Assert.Equal(deliveryBuildId, assignment.DeliveryBuildId);
        Assert.Equal(node.Id, assignment.ExecutionNodeId);
        Assert.Single(await scheduler.GetNodeAssignmentsAsync(node.Id, node.SessionEpoch));
        Assert.True(await scheduler.RenewLeaseAsync(node.Id, assignment.Id, assignment.FencingEpoch));
        var grant = await scheduler.IssueArtifactReadGrantAsync(node.Id, assignment.Id, assignment.FencingEpoch);
        Assert.NotNull(grant);
        (await db.Set<CSweet.Domain.WorkManagement.ProjectSoftware>().FirstAsync()).State = "Revoked";
        await db.SaveChangesAsync();
        Assert.Empty(await scheduler.GetNodeAssignmentsAsync(node.Id, node.SessionEpoch));
        Assert.False(await scheduler.RenewLeaseAsync(node.Id, assignment.Id, assignment.FencingEpoch));
        Assert.Null(await scheduler.IssueArtifactReadGrantAsync(node.Id, assignment.Id, assignment.FencingEpoch));
        Assert.False(await new ExecutionArtifactGrantLeaseService(db, new MutableTimeProvider(Now))
            .ClaimAsync(node.Id, assignment.Id, assignment.FencingEpoch, Evidence, assignment.AssignmentTokenHash,
                new string('d', 64), default));
    }

    [Fact]
    public async Task BlockedPipelineCannotTakeAnOfficeSlotFromAnEligibleBuild()
    {
        await using var db = CreateDb();
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        node.MaximumConcurrentWorkloads = 1;
        db.AddRange(pool, node);
        var scheduler = new ExecutionWorkloadOrchestrator(db, new MutableTimeProvider(Now));
        var blocked = Guid.NewGuid();
        var eligible = Guid.NewGuid();
        foreach (var id in new[] { blocked, eligible })
        {
            if (id == eligible) await SeedSoftwareAsync(db, id);
            else db.Add(new DeliveryBuildRecord { Id = id, IdempotencyKey = "pipeline:old" });
            if (id == blocked) db.Add(new CSweet.Domain.WorkManagement.PipelineRun
                { Id = Guid.NewGuid(), BuildId = blocked, Status = "Blocked" });
            await db.SaveChangesAsync();
            await scheduler.SubmitAsync(new ExecutionWorkloadRequest(
                ExecutionWorkloadKind.ToolchainBuild, null, Guid.NewGuid(), pool.Id, "business-a", null,
                Digest, Evidence, 2, 2048, 4096, "{\"kind\":\"toolchainBuild\"}", DeliveryBuildId: id));
        }
        Assert.Equal(1, await scheduler.AssignPendingAsync());
        Assert.Equal(eligible, (await db.ExecutionWorkloadAssignments.SingleAsync(a =>
            a.Status == ExecutionAssignmentStatus.Assigned)).DeliveryBuildId);
        Assert.Equal(blocked, (await db.ExecutionWorkloadAssignments.SingleAsync(a =>
            a.Status == ExecutionAssignmentStatus.Pending)).DeliveryBuildId);
    }

    [Fact]
    public async Task ExpiredToolchainExecutionRequeuesBuildAndInvalidatesClaim()
    {
        await using var db = CreateDb();
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        var build = DeliveryBuild(W.DeliveryBuildStatuses.Running, attempt: 1, maximumAttempts: 3);
        var assignment = ToolchainAssignment(pool.Id, node.Id, build.Id, attempt: 1);
        assignment.SpecificationJson = System.Text.Json.JsonSerializer.Serialize(new { DeliveryBuildId = build.Id,
            ExpectedBuildRevision = build.Revision, SourceRevision = build.SourceRevision });
        db.AddRange(pool, node, build, assignment);
        await db.SaveChangesAsync();

        var scheduler = new ExecutionWorkloadOrchestrator(db, new MutableTimeProvider(Now));
        Assert.Equal(1, await scheduler.FenceExpiredAsync());

        Assert.Equal(ExecutionAssignmentStatus.Pending, assignment.Status);
        Assert.Equal(2, assignment.Attempt);
        Assert.Null(assignment.ExecutionNodeId);
        Assert.Equal(W.DeliveryBuildStatuses.Queued, build.Status);
        Assert.Null(build.ClaimId);
        Assert.Null(build.LeaseExpiresAt);
        Assert.Equal(8, build.Revision);
        using var specification = System.Text.Json.JsonDocument.Parse(assignment.SpecificationJson);
        Assert.Equal(build.Revision, specification.RootElement.GetProperty("ExpectedBuildRevision").GetInt64());
        Assert.Equal(build.SourceRevision, specification.RootElement.GetProperty("SourceRevision").GetString());
        Assert.Equal(CSweet.Office.Contracts.Security.AssignmentEnvelope.Digest(assignment.SpecificationJson), assignment.SpecificationDigest);
    }

    [Fact]
    public async Task ExpiredToolchainExecutionExhaustsBuildAtItsAttemptLimit()
    {
        await using var db = CreateDb();
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        var build = DeliveryBuild(W.DeliveryBuildStatuses.Running, attempt: 3, maximumAttempts: 3);
        var assignment = ToolchainAssignment(pool.Id, node.Id, build.Id, attempt: 3);
        db.AddRange(pool, node, build, assignment);
        await db.SaveChangesAsync();

        var scheduler = new ExecutionWorkloadOrchestrator(db, new MutableTimeProvider(Now));
        Assert.Equal(1, await scheduler.FenceExpiredAsync());

        Assert.Equal(ExecutionAssignmentStatus.Failed, assignment.Status);
        Assert.Equal("assignment-recovery-exhausted", assignment.FailureCode);
        Assert.Equal(W.DeliveryBuildStatuses.Exhausted, build.Status);
        Assert.Null(build.LeaseExpiresAt);
        Assert.Equal(8, build.Revision);
    }

    private static ExecutionPool Pool() => new()
    {
        Id = Guid.NewGuid(), Name = "Default", IsDefaultBuildPool = true,
        IsDefaultRuntimePool = true, IsEnabled = true, MaximumActiveWorkloads = 100,
        CreatedAt = Now, UpdatedAt = Now
    };

    private static FleetExecutionNode Node(ExecutionPool pool, Guid id)
    {
        var node = new FleetExecutionNode
        {
            Id = id, ExecutionPoolId = pool.Id, ExecutionPool = pool, Name = id.ToString("N"),
            MachineName = "machine", OperatingSystem = "linux", Architecture = "x64",
            NodeVersion = "0.1.0", ProtocolVersion = "1.0", Status = ExecutionNodeStatus.Ready,
            CertificateThumbprint = id.ToString("N"), CertificateExpiresAt = Now.AddDays(1),
            AllocatableCpuCount = 4, AllocatableMemoryMb = 4096, AllocatableDiskMb = 32768,
            MaximumConcurrentWorkloads = 4, SessionEpoch = 7, LastHeartbeatAt = Now,
            ApprovedAt = Now, CreatedAt = Now, UpdatedAt = Now
        };
        node.Providers.Add(new ExecutionNodeProvider
        {
            Id = Guid.NewGuid(), ExecutionNodeId = id, ProviderId = "firecracker-kvm",
            ProviderVersion = "1.0.0", BrokerProtocolVersion = "1.0", GuestImageDigest = Digest,
            CertificationSuiteVersion = "production-v1", CertificationEvidenceDigest = Evidence,
            CertifiedAt = Now.AddDays(-1), SupportsBuilderWorkloads = true,
            SupportsRuntimeWorkloads = true, SupportsToolchainBuildWorkloads = true,
            IsAvailable = true, UpdatedAt = Now
        });
        return node;
    }

    private static ExecutionWorkloadAssignment Assignment(Guid poolId, Guid nodeId, int cpu, int memory) => new()
    {
        Id = Guid.NewGuid(), ExecutionPoolId = poolId, ExecutionNodeId = nodeId,
        AgentBuildJobId = Guid.NewGuid(), WorkloadKind = ExecutionWorkloadKind.Builder,
        Status = ExecutionAssignmentStatus.Running, ProviderId = "firecracker-kvm",
        GuestImageDigest = Digest, SpecificationJson = "{}", SpecificationDigest = Evidence,
        AssignmentTokenHash = new string('c', 64), FencingEpoch = 1, Attempt = 1,
        ReservedCpuCount = cpu, ReservedMemoryMb = memory, ReservedDiskMb = 1024,
        LeaseExpiresAt = Now.AddSeconds(30), QueuedAt = Now, AssignedAt = Now
    };

    private static DeliveryBuildRecord DeliveryBuild(string status, int attempt, int maximumAttempts) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), WorkstreamId = Guid.NewGuid(),
        ToolchainDefinitionId = Guid.NewGuid(), ProviderInstallationId = Guid.NewGuid(),
        RepositoryId = Guid.NewGuid(), SourceRevision = new string('a', 40), RecipeKey = "test.v1",
        TargetKey = "linux-x64", DefinitionDigest = Digest, Status = status,
        Attempt = attempt, MaximumAttempts = maximumAttempts, ClaimId = Guid.NewGuid(),
        ExecutionNodeId = Guid.NewGuid(), LeaseExpiresAt = Now.AddSeconds(-1),
        IdempotencyKey = Guid.NewGuid().ToString("N"), RequestedByOrganizationUserId = Guid.NewGuid(),
        Revision = 7, CreatedAt = Now.AddMinutes(-5), UpdatedAt = Now.AddMinutes(-1)
    };

    private static ExecutionWorkloadAssignment ToolchainAssignment(
        Guid poolId, Guid nodeId, Guid deliveryBuildId, int attempt) => new()
    {
        Id = Guid.NewGuid(), ExecutionPoolId = poolId, ExecutionNodeId = nodeId,
        AgentRuntimeInstanceId = Guid.NewGuid(), DeliveryBuildId = deliveryBuildId,
        WorkloadKind = ExecutionWorkloadKind.ToolchainBuild, Status = ExecutionAssignmentStatus.Running,
        ProviderId = "firecracker-kvm", GuestImageDigest = Digest,
        SpecificationJson = "{}", SpecificationDigest = Evidence,
        AssignmentTokenHash = new string('c', 64), FencingEpoch = 1, Attempt = attempt,
        ReservedCpuCount = 1, ReservedMemoryMb = 512, ReservedDiskMb = 1024,
        LeaseExpiresAt = Now.AddSeconds(-1), QueuedAt = Now.AddMinutes(-5), AssignedAt = Now.AddMinutes(-4)
    };

    private static ExecutionWorkloadRequest Request(Guid buildId, Guid poolId) => new(
        ExecutionWorkloadKind.Builder, buildId, null, poolId, null, null, Digest, null,
        1, 512, 1024, "{\"kind\":\"builder\"}");

    private static async Task SeedSoftwareAsync(CSweetDbContext db, Guid id)
    {
        var build = new DeliveryBuildRecord { Id = id, OrganizationId = Guid.NewGuid(), WorkstreamId = Guid.NewGuid(),
            ProviderInstallationId = Guid.NewGuid(), RecipeKey = "build", IdempotencyKey = "standalone" };
        var tool = new W.SoftwareItem("tool", "compiler", "1", "guest:/bin/cc", new string('c', 64), "Compile");
        db.AddRange(build, new CSweet.Domain.Compute.ComputeImageInventory { OrganizationId = build.OrganizationId,
            ImageDigest = Digest, ItemsJson = System.Text.Json.JsonSerializer.Serialize(new[] { tool }, CSweet.Compute.Contracts.ComputeProtocol.Json) });
        await db.SaveChangesAsync();
        await Infrastructure.Compute.ComputeSoftware.LegacyAsync(db, build, Digest, Evidence, Now, true, default);
        foreach (var entry in db.Set<CSweet.Domain.WorkManagement.ProjectSoftware>().Local) entry.State = "Approved";
        await db.SaveChangesAsync();
    }

    private const string Digest = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Evidence = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private static CSweetDbContext CreateDb() => new(new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan amount) => now += amount;
    }
}
