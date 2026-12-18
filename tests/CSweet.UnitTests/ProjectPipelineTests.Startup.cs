using CSweet.AgentHost.Broker;
using CSweet.AgentBroker;
using CSweet.Agent.SDK;
using CSweet.Application.SourceControl;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.Office.Contracts.Workloads;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;

namespace CSweet.UnitTests;

public sealed partial class ProjectPipelineTests
{
    private static async Task StartupRecoveryAsync(DbContextOptions<CSweetDbContext> options, Guid org,
        Guid project, Guid owner, bool revoke)
    {
        var host = new LockHost();
        async Task RestartAsync()
        {
            await using var services = new ServiceCollection()
                .AddScoped(_ => new CSweetDbContext(options))
                .AddSingleton<ITrustedSourceControlHostClient>(host)
                .AddScoped(s =>
                {
                    var context = s.GetRequiredService<CSweetDbContext>();
                    return new DeliveryEvidenceCapabilityHandler(context, TimeProvider.System,
                        new ExecutionWorkloadOrchestrator(context, TimeProvider.System),
                        new DeliveryBuildRecoveryTests.Images(false), null);
                }).BuildServiceProvider();
            await new ProjectPipelineWorker(services.GetRequiredService<IServiceScopeFactory>(),
                TimeProvider.System, NullLogger<ProjectPipelineWorker>.Instance).ReconcileAsync(default);
        }

        await using var db = new CSweetDbContext(options);
        var run = await db.Set<PipelineRun>().AsTracking().SingleAsync();
        var build = await db.DeliveryBuilds.AsTracking().SingleAsync();
        var office = await db.ExecutionNodeProviders.AsTracking().SingleAsync();
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), StageKey = "quality",
            AgentInstallationId = Guid.NewGuid(), Status = WorkStageExecutionStatus.Pending };
        db.AddRange(stage, new QualityReservation { Id = Guid.NewGuid(), StageId = stage.Id,
            InstallationId = stage.AgentInstallationId.Value, WorkstreamId = project, RunId = run.Id,
            Status = "Queued", Digest = run.CommitSha });
        var original = await db.ExecutionWorkloadAssignments.AsTracking().SingleAsync();
        original.Status = ExecutionAssignmentStatus.Cancelled;
        build.Status = run.Status = "Failed";
        build.FailureCode = "npm-approval-required";
        var user = (await db.CoreOrganizationUsers.SingleAsync(u => u.Id == owner)).ApplicationUserId!.Value;
        await db.SaveChangesAsync();
        var review = await PipelinePackageReview.ReviewAsync(db, host, org, project, user, null, default);
        Assert.Single(review!.Packages);
        await PipelinePackageReview.ReviewAsync(db, host, org, project, user, review.Digest, default);
        var policy = await db.ComputeProjectPackages.AsNoTracking().SingleAsync();
        Assert.Equal(1, run.Retry);

        // A queued run can outlive the Office connection without consuming a retry.
        office.IsAvailable = false;
        await db.SaveChangesAsync();
        await RestartAsync();
        await db.Entry(run).ReloadAsync();
        Assert.Equal("Queued", run.Status);
        Assert.Equal(PipelineAuthority.WaitingForOffice, run.Diagnostic);
        Assert.Single(await db.DeliveryBuilds.ToListAsync());
        office.IsAvailable = true;
        run.DueAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();
        await RestartAsync();
        await db.Entry(run).ReloadAsync();
        var second = await db.DeliveryBuilds.AsTracking().SingleAsync(b => b.Id == run.BuildId);
        Assert.True(await PipelineBuildDispatch.CanStartAsync(db, second, DateTimeOffset.UtcNow, default));

        // An already submitted build also survives a missing heartbeat.
        office.IsAvailable = false;
        run.DueAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();
        await RestartAsync();
        await db.Entry(run).ReloadAsync();
        Assert.Equal("Building", run.Status);
        Assert.Equal(second.Id, run.BuildId);
        Assert.Equal(1, run.Retry);
        Assert.Equal(0, run.Failures);
        Assert.False(await PipelineBuildDispatch.CanStartAsync(db, second, DateTimeOffset.UtcNow, default));

        // Reproduce the old durable state with a persisted approval followed by a
        // blocked pipeline and an independent, terminal 403 on the second build.
        office.IsAvailable = true;
        run.Status = "Blocked";
        run.Diagnostic = PipelineAuthority.LegacyCapacityGap;
        run.DueAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();
        Assert.False(await PipelineBuildDispatch.CanStartAsync(db, second, DateTimeOffset.UtcNow, default));
        second.Status = "Failed";
        second.Attempt = 1;
        second.FailureCode = "npm-approval-required";
        var prior = await db.ExecutionWorkloadAssignments.AsTracking().SingleAsync(a => a.DeliveryBuildId == second.Id);
        prior.Status = ExecutionAssignmentStatus.Cancelled;
        if (revoke) db.ComputeProjectPackages.Remove(await db.ComputeProjectPackages.SingleAsync());
        await db.SaveChangesAsync();

        await RestartAsync();
        await RestartAsync();
        await RestartAsync();
        await using var check = new CSweetDbContext(options);
        var current = await check.Set<PipelineRun>().SingleAsync();
        var reservation = await check.Set<QualityReservation>().SingleAsync();
        Assert.Equal(run.Id, current.Id);
        Assert.Equal(run.Id, reservation.RunId);
        Assert.Equal(stage.Id, reservation.StageId);
        Assert.Equal("Queued", reservation.Status);
        Assert.Equal("Failed", (await check.DeliveryBuilds.SingleAsync(b => b.Id == second.Id)).Status);
        if (revoke)
        {
            Assert.Equal("Failed", current.Status);
            Assert.Equal(second.Id, current.BuildId);
            Assert.Equal(1, current.Retry);
            Assert.Equal(2, await check.DeliveryBuilds.CountAsync());
            Assert.Empty(check.ComputeProjectPackages);
            Assert.Equal(second.Id, Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(check, org, owner, default)).PackageReviewBuildId);
            return;
        }

        Assert.Equal("Building", current.Status);
        Assert.Equal(2, current.Retry);
        Assert.Equal(3, await check.DeliveryBuilds.CountAsync());
        var grant = await check.ComputeProjectPackages.SingleAsync();
        Assert.Equal((policy.Revision, policy.ApprovedBy, policy.PinsJson), (grant.Revision, grant.ApprovedBy, grant.PinsJson));
        Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(check, org, owner, default));
        var replacement = await check.DeliveryBuilds.SingleAsync(b => b.Id == current.BuildId);
        Assert.Equal(run.CommitSha, replacement.SourceRevision);
        Assert.True(await PipelineBuildDispatch.CanStartAsync(check, replacement, DateTimeOffset.UtcNow, default));
        var work = await check.ExecutionWorkloadAssignments.SingleAsync(a => a.Status == ExecutionAssignmentStatus.Pending);
        Assert.Equal(replacement.Id, work.DeliveryBuildId);
        var runtime = await check.AgentRuntimeInstances.SingleAsync(r => r.Id == work.AgentRuntimeInstanceId);
        var now = DateTimeOffset.UtcNow;
        runtime.TransitionTo(AgentRuntimeStatus.Starting, now);
        runtime.TransitionTo(AgentRuntimeStatus.WaitingForMcpSession, now);
        runtime.TransitionTo(AgentRuntimeStatus.Running, now);
        work.Status = ExecutionAssignmentStatus.Running;
        work.ExecutionNodeId = office.ExecutionNodeId;
        work.LeaseExpiresAt = now.AddMinutes(5);
        await check.SaveChangesAsync();
        await ApproveRetainedBuildAsync(check, owner, replacement, work, review.Packages.Single());
        var capability = DeliveryEvidenceCapabilityNames.BuildClaimV1;
        var session = new AgentSession("test", "test.adapter", runtime.AgentInstallationId.ToString(), org.ToString(),
            runtime.Id.ToString(), runtime.TickId.ToString(), new AuthorizedAgentGrant(new HashSet<string>(),
                new HashSet<string>(), new HashSet<string> { capability }, 1));
        var handler = new DeliveryEvidenceCapabilityHandler(check, TimeProvider.System);
        var claim = new RequestCapability { RequestId = "claim", Capability = capability, Payload = JsonPayload.From(
            new ClaimBuildRequest(replacement.Id, replacement.Revision, TimeSpan.FromMinutes(5), "claim"), JsonSerializerOptions.Web) };
        var replies = new List<CapabilityResult>();
        current.Status = "Blocked";
        await check.SaveChangesAsync();
        await foreach (var reply in handler.HandleAsync(session, claim, default)) replies.Add(reply);
        Assert.False(Assert.Single(replies).Succeeded);
        Assert.Null(replacement.ClaimId);
        Assert.Equal(0, replacement.Attempt);
        current.Status = "Building";
        await check.SaveChangesAsync();
        replies.Clear();
        await foreach (var reply in handler.HandleAsync(session, claim, default)) replies.Add(reply);
        Assert.True(Assert.Single(replies).Succeeded, replies.Single().ToString());
        await using var after = new CSweetDbContext(options);
        var leased = await after.DeliveryBuilds.SingleAsync(b => b.Id == replacement.Id);
        Assert.NotNull(leased.ClaimId);
        Assert.Equal(1, leased.Attempt);
        Assert.True(await BuildPackageRestore.AuthorizedAsync(after, leased, runtime.Id, office.GuestImageDigest,
            review.Packages.Single(), default));

        // Exercise the actual wire responses, including a cache hit after the
        // assignment was interrupted. Neither refusal may return package bytes.
        var workload = JsonSerializer.Deserialize<ToolchainBuildWorkloadSpecification>(work.SpecificationJson)!;
        var source = PackageArchive();
        var manifest = BuildPackageRestore.ReadLock(source);
        var key = BuildPackageRestore.Key(leased.Id, manifest.LockfileSha256, manifest.Packages.Single());
        var broker = new ToolchainBuildBrokerOperationHandler(workload, null!, null!, _ => Task.CompletedTask,
            _ => Task.FromResult<ToolchainSourceArchive?>(new(source, new string('d', 64))), NullLogger.Instance,
            new BuildPackageRestore(leased.Id, (pin, ct) => BuildPackageRestore.AuthorizedAsync(after, leased,
                runtime.Id, office.GuestImageDigest, pin, ct), new((_, _) => Task.FromResult("package"u8.ToArray()))));
        Task<BrokerOperationResult> Fetch(string url) => broker.HandleAsync(new BrokerOperationContext(runtime.Id,
            runtime.AgentInstallationId, Guid.NewGuid().ToString(), "build.fetch", "POST", "/build/fetch",
            new Dictionary<string,string>(), JsonSerializer.SerializeToUtf8Bytes(new { url, offset = 0, maximumBytes = 4096 })), default);
        Assert.Equal(200, (await Fetch(ToolchainTrustedSource.GuestFetch(leased.Id, leased.SourceRevision))).StatusCode);
        Assert.Equal("package"u8.ToArray(), (await Fetch(key)).Body.ToArray());
        var live = await after.Set<PipelineRun>().AsTracking().SingleAsync();
        live.Status = "Blocked";
        await after.SaveChangesAsync();
        var interrupted = await Fetch(key);
        Assert.Equal(409, interrupted.StatusCode);
        Assert.False(interrupted.Headers.ContainsKey("X-CSweet-Package-Approval"));
        Assert.True(interrupted.Body.IsEmpty);
        live.Status = "Building";
        after.ComputeProjectPackages.Remove(await after.ComputeProjectPackages.SingleAsync());
        await after.SaveChangesAsync();
        var missing = await Fetch(key);
        Assert.Equal(403, missing.StatusCode);
        Assert.Equal("required", missing.Headers["X-CSweet-Package-Approval"]);
        Assert.True(missing.Body.IsEmpty);
    }
}
