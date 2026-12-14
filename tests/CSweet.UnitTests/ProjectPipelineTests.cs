using System.IO.Compression;
using CSweet.AgentHost.Broker;
using CSweet.Domain.Core;
using System.Text.Json;
using CSweet.Domain.WorkManagement;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.UnitTests;

public sealed class ProjectPipelineTests
{
    [Fact]
    public void DeploysOnlyDeclaredSiteWithStableBytes()
    {
        var bundle = new WebPreviewBundle(new Dictionary<string, WebPreviewFile>
        {
            ["dist/index.html"] = new("hello"u8.ToArray(), "text/html"),
            ["captures/screen.png"] = new([1, 2], "image/png"),
            ["package.zip"] = new([3], "application/zip"),
            ["dist/assets/game.js"] = new([4], "application/javascript")
        });
        var bytes = ProjectPipelines.Package(bundle, "dist");
        Assert.Equal(bytes, ProjectPipelines.Package(bundle, "dist"));
        using var zip = new ZipArchive(new MemoryStream(bytes));
        Assert.Equal(["assets/game.js", "index.html"], zip.Entries.Select(e => e.FullName));
        Assert.Throws<InvalidDataException>(() => ProjectPipelines.Package(bundle, "."));
        Assert.Throws<InvalidDataException>(() => ProjectPipelines.Package(bundle, "../dist"));
    }

    [Fact]
    public async Task OutOfOrderSuccessAndNewerFailureKeepLastHealthyDeployment()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var org = Guid.NewGuid(); var project = Guid.NewGuid(); var repo = Guid.NewGuid(); var team = Guid.NewGuid();
        var actor = Guid.NewGuid(); var caller = Guid.NewGuid(); var pipeline = Guid.NewGuid();
        var spec = new WorkDeliveryBuildSpecification(Guid.NewGuid(), Guid.NewGuid(), "ci", "web", JsonSerializer.SerializeToElement(new { }));
        var now = DateTimeOffset.UtcNow.AddMinutes(-10);
        await using var db = new CSweetDbContext(options);
        db.AddRange(new Workstream { Id = project, OrganizationId = org, AccountableManagerOrganizationUserId = actor, Status = WorkstreamStatus.Active },
            new OrganizationUser { Id = actor, OrganizationId = org, AgentInstallationId = caller },
            new AgentInstallation { Id = caller, BusinessId = org.ToString(), IsEnabled = true, SetupState = PluginSetupState.Ready,
                Grant = new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = caller, RequiredCapabilitiesJson =
                    JsonSerializer.Serialize(new[] { ProjectPipelineCapabilities.Propose, DeliveryEvidenceCapabilityNames.BuildRequestV2 }) } },
            new TeamRepositoryPolicy { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, RepositoryId = repo },
            new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, WorkstreamId = project },
            new ProjectPipeline { Id = pipeline, OrganizationId = org, WorkstreamId = project, RepositoryId = repo, InstallationId = caller,
                ActorId = actor, WebRoot = "dist", ApprovedBy = Guid.NewGuid(), Status = "Active", Revision = 1, Specification = JsonSerializer.Serialize(spec) },
            new ProjectEnvironments { WorkstreamId = project, OrganizationId = org });
        await db.SaveChangesAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var commit = new string((char)('a' + i), 40);
            await ProjectPipelines.QueueMergeAsync(db, org, project, repo, commit, Guid.NewGuid(), "GovernedMerge", true, now.AddMinutes(i), default);
            var build = new DeliveryBuildRecord { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
                RepositoryId = repo, ToolchainDefinitionId = spec.ToolchainDefinitionId, ProviderInstallationId = spec.ProviderInstallationId,
                RequestedByInstallationId = caller, RequestedByOrganizationUserId = actor, RecipeKey = "ci", TargetKey = "web",
                MaximumAttempts = 3, IdempotencyKey = $"pipeline:{pipeline:N}:{commit}:0", SourceRevision = commit,
                Status = i == 2 ? "Failed" : "Succeeded", ProvenanceJson = JsonSerializer.Serialize(new { sourceRevision = commit }) };
            db.Add(build);
            if (i != 2) db.Add(new PipelineSite { BuildId = build.Id, Content = [1], Sha256 = "digest" });
            await db.SaveChangesAsync();
            ids.Add(await db.Set<PipelineRun>().Where(r => r.CommitSha == commit).Select(r => r.Id).SingleAsync());
        }
        foreach (var i in new[] { 1, 0, 2, 1 })
        {
            await using var restarted = new CSweetDbContext(options);
            await new DeliveryEvidenceCapabilityHandler(restarted, TimeProvider.System).AdvancePipelineAsync(ids[i], default);
        }
        var snapshot = await ProjectPipelines.ReadAsync(db, org, project, default);
        Assert.Equal(["Failed", "Succeeded", "Succeeded"], snapshot.Runs.Select(r => r.Status));
        Assert.Equal(new string('b', 40), snapshot.Development!.CommitSha);
        Assert.Equal(1, snapshot.Development.Generation);
        Assert.Equal(3, await db.DeliveryBuilds.CountAsync());
        Assert.Equal(3, await db.AgentPlatformEventOutbox.CountAsync());
    }

    [Fact]
    public async Task MergeReplayPinsOneBuildAcrossRestartAndQueuesSecondReviewer()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var org = Guid.NewGuid(); var project = Guid.NewGuid(); var repo = Guid.NewGuid(); var receipt = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var plan = new WorkDeliveryPlan { OrganizationId = org, WorkstreamId = project };
        var reviewer = Guid.NewGuid(); var first = new WorkStageExecution { Id = Guid.NewGuid() };
        var second = new WorkStageExecution { Id = Guid.NewGuid() };
        var sha = new string('a', 40);
        var build = Guid.NewGuid();
        await using (var db = new CSweetDbContext(options))
        {
            db.Add(new AgentInstallation { Id = reviewer, BusinessId = org.ToString(), IsEnabled = true, SetupState = PluginSetupState.Ready,
                Grant = new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = reviewer,
                    RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { ProjectPipelineCapabilities.QaArtifact }) } });
            db.Add(new ProjectPipeline { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, RepositoryId = repo,
                WebRoot = "dist", Status = "Active", Revision = 1, Specification = JsonSerializer.Serialize(
                    new WorkDeliveryBuildSpecification(Guid.NewGuid(), Guid.NewGuid(), "ci", "web", JsonSerializer.SerializeToElement(new { }))) });
            db.Add(new ProjectEnvironments { WorkstreamId = project, OrganizationId = org });
            await db.SaveChangesAsync();
            await ProjectPipelines.QueueMergeAsync(db, plan, repo, sha, receipt, "Task", false, now, default);
            await db.SaveChangesAsync();
            Assert.NotNull((await ProjectPipelines.ReserveAsync(db, org, project, repo, sha, sha, first, reviewer, now, default)).Wait);
            await db.SaveChangesAsync();
        }
        await using (var db = new CSweetDbContext(options))
        {
            await ProjectPipelines.QueueMergeAsync(db, plan, repo, sha, receipt, "Task", false, now, default);
            await db.SaveChangesAsync();
            var run = await db.Set<PipelineRun>().AsTracking().SingleAsync();
            Assert.False(run.DeployDevelopment);
            run.BuildId = build;
            run.Status = "Succeeded";
            db.Add(new PipelineSite { BuildId = build, Content = [1, 2], Sha256 = "digest" });
            await db.SaveChangesAsync();
            var held = await ProjectPipelines.ReserveAsync(db, org, project, repo, sha, sha, first, reviewer, now, default);
            Assert.Equal(build, held.Deployment!.Deployment.BuildId);
            await db.SaveChangesAsync();
            Assert.NotNull((await ProjectPipelines.ReserveAsync(db, org, project, repo, sha, sha, second, reviewer, now.AddMinutes(1), default)).Wait);
            await db.SaveChangesAsync();
        }
        await using var resumed = new CSweetDbContext(options);
        var prior = await ProjectPipelines.ReserveAsync(resumed, org, project, repo, sha, sha, first, reviewer, now, default);
        Assert.Equal(1, prior.Deployment!.Deployment.Generation);
        Assert.NotNull((await ProjectPipelines.ReserveAsync(resumed, org, project, repo, sha, sha, second, reviewer, now, default)).Wait);
        Assert.False(await ProjectPipelines.ValidReceiptAsync(resumed, first.Id, Guid.NewGuid(), sha, default));
        var snapshot = await ProjectPipelines.ReadAsync(resumed, org, project, default);
        Assert.Equal(build, snapshot.Quality!.BuildId);
        Assert.Null(snapshot.Development);
        Assert.Equal(1, snapshot.QueueLength);

        first.Status = WorkStageExecutionStatus.Completed;
        second.Status = WorkStageExecutionStatus.Pending;
        first.AgentInstallationId = second.AgentInstallationId = reviewer;
        resumed.AddRange(first, second);
        await resumed.SaveChangesAsync();
        await using var services = new ServiceCollection()
            .AddScoped(_ => new CSweetDbContext(options)).BuildServiceProvider();
        var worker = new ProjectPipelineWorker(services.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System, NullLogger<ProjectPipelineWorker>.Instance);
        await worker.ReconcileAsync(default);
        await worker.ReconcileAsync(default);
        await using var next = new CSweetDbContext(options);
        var handedOff = await ProjectPipelines.ReserveAsync(next, org, project, repo, sha, sha, second, reviewer, now, default);
        Assert.Equal(2, handedOff.Deployment!.Deployment.Generation);
        Assert.Equal(build, handedOff.Deployment.Deployment.BuildId);
        Assert.NotEqual(prior.Deployment.ReservationId, handedOff.Deployment.ReservationId);
        await next.SaveChangesAsync();
        var current = await ProjectPipelines.ReadAsync(next, org, project, default);
        Assert.Equal(second.Id, current.ReviewingStageId);
        Assert.Equal(0, current.QueueLength);
        Assert.Single(await next.Set<PipelineRun>().ToListAsync());
    }
}
