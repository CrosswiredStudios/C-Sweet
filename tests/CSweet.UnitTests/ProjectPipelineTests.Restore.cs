using System.Text.Json;
using CSweet.AgentHost.Broker;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class ProjectPipelineTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("expired")]
    [InlineData("changed")]
    [InlineData("revoked")]
    [InlineData("dispatched")]
    [InlineData("once")]
    [InlineData("exhausted")]
    public Task Blocked_QA_restore_reuses_only_exact_owner_approvals_across_restart(string state) =>
        ExerciseRepositoryAsync(() => new Builder(), null, afterQueue: (options, db, pipeline, owner) =>
            ExerciseRestoreAsync(options, db, pipeline, owner, state));

    private static async Task ExerciseRestoreAsync(DbContextOptions<CSweetDbContext> options, CSweetDbContext db,
        ProjectPipeline pipeline, Guid owner, string state)
    {
        var run = await db.Set<PipelineRun>().AsTracking().SingleAsync();
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        run.BuildId = id;
        run.Status = "Blocked";
        run.Diagnostic = ProjectPackageAccess.ApprovalRequired;
        run.Retry = state == "exhausted" ? 3 : 0;
        var org = pipeline.OrganizationId;
        var project = pipeline.WorkstreamId;
        var env = new ComputeEnvironment { Id = Guid.NewGuid(), InstallationId = pipeline.InstallationId,
            ProviderNodeId = Guid.NewGuid(), ProviderId = OfficeComputePlacement.ProviderId,
            OrganizationId = org, WorkstreamId = project, DesiredEnvironmentKey = RepositoryGuest.Prefix + id.ToString("N"),
            State = ComputeLifecycleState.Destroyed, DesiredState = ComputeDesiredState.Destroyed, TeardownConfirmedAt = now };
        var dependencies = ComputeNodeDependencyTests.Dependencies();
        var item = ComputeSoftware.Package(dependencies.Packages.Single()) with { DependencyPath = "package-lock.json / node_modules/phaser" };
        var workload = new ComputeWorkload(Command: new(Guid.NewGuid(), "/bin/sh", "/tmp", ["-c", "npm ci --offline"], 30, 8192),
            NodeDependencies: state == "changed" ? ComputeNodeDependencyTests.Dependencies([9]) : dependencies);
        var op = new ComputeOperation { Id = Guid.NewGuid(), EnvironmentId = env.Id, InstallationId = pipeline.InstallationId,
            OrganizationId = org, IdempotencyKey = env.DesiredEnvironmentKey + ":6", Generation = 8, Action = InfrastructureActions.Execute,
            WorkloadJson = JsonSerializer.Serialize(workload, ComputeProtocol.Json), Attempts = state == "dispatched" ? 1 : 0,
            Status = "Superseded", CompletedAt = now, FailureCode = "dispatch-authority-denied" };
        var attempt = new ProjectBuildAttempt { Id = id, RunId = run.Id, Retry = run.Retry, Status = "Building",
            Declaration = JsonSerializer.Serialize(new ProjectDeclaration(1, [], [new("site", "static-site", "dist")])
                { Software = [item], ManagedBuild = RepositoryPipelineRules.OfficeNodeStatic }, JsonSerializerOptions.Web),
            Receipts = JsonSerializer.Serialize(new OfficeNodeBuild.Reservation(env.Id, 6, op.Generation, ComputeBroker.Digest(op.WorkloadJson))) };
        var reservation = new QualityReservation { Id = Guid.NewGuid(), RunId = run.Id, WorkstreamId = project,
            StageId = Guid.NewGuid(), Digest = run.CommitSha, Status = "Queued", InstallationId = Guid.NewGuid() };
        db.AddRange(env, op, attempt, reservation, new ProjectSoftware { Id = Guid.NewGuid(), OrganizationId = org,
            WorkstreamId = project, State = state == "once" ? "Once" : "Approved", DecidedBy = owner, OperationId = id,
            ItemJson = JsonSerializer.Serialize(item), Identity = SoftwareReviews.Identity(item), Requester = pipeline.InstallationId });
        if (state == "revoked") db.ComputeProjectPackages.Add(new() { WorkstreamId = project, OrganizationId = org,
            ApprovedBy = owner, Revision = 2, PinsJson = "[]" });
        await db.SaveChangesAsync();
        var card = Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(db, org, owner, default));
        Assert.Equal("QA is waiting for package access", card.Title);
        await using (var restart = new CSweetDbContext(options))
        {
            await new DeliveryEvidenceCapabilityHandler(restart, TimeProvider.System).AdvancePipelineAsync(run.Id, default);
        }
        await using var replay = new CSweetDbContext(options);
        var saved = await replay.Set<PipelineRun>().AsTracking().SingleAsync();
        Assert.Equal(reservation.Id, (await replay.Set<QualityReservation>().SingleAsync()).Id);
        Assert.Equal(run.CommitSha, saved.CommitSha);
        Assert.Equal(op.Id, (await replay.ComputeOperations.SingleAsync()).Id);
        if (state != "expired")
        {
            Assert.Equal(("Blocked", id, run.Retry), (saved.Status, saved.BuildId, saved.Retry));
            Assert.False(await replay.ComputeProjectPackages.AnyAsync(p => p.PinsJson != "[]"));
            return;
        }
        Assert.True(saved.Status == "Queued", saved.Diagnostic);
        await RepositoryBuild.RecoverRestoreAsync(replay, pipeline, saved, now, default);
        Assert.Equal(1, saved.Retry);
        Assert.Null(saved.BuildId);
        Assert.NotNull((await replay.Set<ProjectBuildAttempt>().SingleAsync()).CompletedAt);
        var grant = await replay.ComputeProjectPackages.SingleAsync();
        Assert.Equal((owner, 1L), (grant.ApprovedBy, grant.Revision));
        Assert.Equal(dependencies.Packages, JsonSerializer.Deserialize<ComputeNodePackage[]>(grant.PinsJson, ComputeProtocol.Json));
        Assert.Single(await PipelineBuildDispatch.Due(replay, DateTimeOffset.UtcNow).ToListAsync());
        Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(replay, org, owner, default));
    }
}
