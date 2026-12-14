using System.IO.Compression;
using CSweet.Agent.SDK;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
    private sealed class Builder : CSweetAgentBase
    {
        public override string AgentId => "test.pipeline.builder";
        public override string Version => "1.0.0";
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("Draft")]
    [InlineData("Active")]
    public async Task ComputePlanAdoptsOnceWithoutReplayingCompletedWork(string status)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        var now = DateTimeOffset.UtcNow;
        var org = Guid.NewGuid(); var project = Guid.NewGuid(); var repo = Guid.NewGuid();
        var actor = Guid.NewGuid(); var builder = Guid.NewGuid(); var team = Guid.NewGuid();
        var provider = Guid.NewGuid(); var definition = Guid.NewGuid(); var planId = Guid.NewGuid();
        var protection = new EphemeralDataProtectionProvider();
        var scope = JsonSerializer.Deserialize<WorkDeliveryScopeSnapshot>("{}")! with
            { Scope = "Release", ChildIds = [], Planning = JsonSerializer.Deserialize<WorkItemPlanningSpecification>("{}")!
                with { AcceptanceCriteria = ["Vite package opens"] } };
        var plan = new WorkDeliveryPlan { Id = planId, Status = status, WorkstreamId = project, OrganizationId = org,
            ManagerOrganizationUserId = actor, Revision = 9, ScopesJson = JsonSerializer.Serialize(new[] { scope }),
            BranchesJson = JsonSerializer.Serialize(new[] { new WorkDeliveryBranchBinding(repo, "Release", null,
                "release", "main") { ReadinessMode = "compute-test" } }) };
        await using (var db = new CSweetDbContext(options))
        {
            db.AddRange(plan,
                new WorkDeliveryExecution { Id = Guid.NewGuid(), PlanId = planId, Status = "Completed", Revision = 7 },
                new Workstream { Id = project, OrganizationId = org, AccountableManagerOrganizationUserId = actor, Status = WorkstreamStatus.Active },
                new OrganizationUser { Id = actor, OrganizationId = org, AgentInstallationId = builder, EmployeeType = EmployeeType.Agent },
                new AgentInstallation { Id = builder, BusinessId = org.ToString(), IsEnabled = true, SetupState = PluginSetupState.Ready,
                    PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(), ManifestJson = JsonSerializer.Serialize(
                        new { provides = new[] { new { name = ProjectPipelineCapabilities.Assess } } }) },
                    Grant = new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = builder,
                        RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { ProjectPipelineCapabilities.Propose,
                            ProjectPipelineCapabilities.Read, DeliveryEvidenceCapabilityNames.ToolchainCatalogReadV2,
                            DeliveryEvidenceCapabilityNames.BuildRequestV2 }) } },
                new AgentInstallation { Id = provider, BusinessId = org.ToString(), IsEnabled = true, SetupState = PluginSetupState.Ready },
                new TeamRepositoryPolicy { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, RepositoryId = repo },
                new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, WorkstreamId = project });
            if (status == "Draft") await PipelineAssessment.PlanAsync(db, plan, default);
            await db.SaveChangesAsync();
            await PipelineAssessment.ReconcileAsync(db, new(db, protection, TimeProvider.System), planId, now, default);
            var gap = (await ProjectPipelines.ReadAsync(db, org, project, default)).Readiness!;
            Assert.Equal("NeedsOwner", gap.Status);
            Assert.Equal(actor, gap.ResolverId);
            Assert.Empty(db.AgentWorkItems);
            db.AddRange(new ExecutionNodeProvider { Id = Guid.NewGuid(), IsAvailable = true, SupportsToolchainBuildWorkloads = true,
                    ExecutionNode = new ExecutionNode { Id = Guid.NewGuid(), LastHeartbeatAt = now, Status = ExecutionNodeStatus.Ready } },
                new ToolchainAdapterDefinitionRecord { Id = definition, DefinitionJson = """
                    {"recipes":[{"key":"vite.static.v1","operations":["build"],"targetKeys":["web"],
                      "configurationSchema":{"type":"object","additionalProperties":false,"properties":{}},
                      "requiredEnvironmentProfileKeys":[],"certificationFixtures":[]}],"requiredExecutableVersions":{},
                      "outputPolicy":{},"supportedContentTypes":["text/html"],"previewModes":["live-web"]}
                    """ },
                new ToolchainInstallationEligibilityRecord { Id = Guid.NewGuid(), OrganizationId = org,
                    ProviderInstallationId = provider, ToolchainDefinitionId = definition, ExpiresAt = now.AddDays(1) });
            await db.SaveChangesAsync();
        }
        for (var i = 0; i < 2; i++)
        {
            await using var db = new CSweetDbContext(options);
            await using var services = new ServiceCollection()
                .AddScoped(_ => new CSweetDbContext(options))
                .AddScoped(s => new AgentWorkInbox(s.GetRequiredService<CSweetDbContext>(), protection, TimeProvider.System))
                .BuildServiceProvider();
            var worker = new ProjectPipelineWorker(services.GetRequiredService<IServiceScopeFactory>(),
                TimeProvider.System, NullLogger<ProjectPipelineWorker>.Instance);
            await worker.ReconcileAsync(default);
            var snapshot = await ProjectPipelines.ReadAsync(db, org, project, default);
            Assert.Equal("Assessing", snapshot.Readiness?.Status);
            Assert.Empty(snapshot.Runs);
            Assert.Empty(snapshot.Definitions);
            Assert.Equal(9, (await db.WorkDeliveryPlans.SingleAsync()).Revision);
            var completed = await db.Set<WorkDeliveryExecution>().SingleAsync();
            Assert.Equal("Completed", completed.Status);
            Assert.Equal(7, completed.Revision);
            Assert.Equal(builder, (await db.AgentWorkItems.SingleAsync()).AgentInstallationId);
        }
        await using var restarted = new CSweetDbContext(options);
        var inbox = new AgentWorkInbox(restarted, protection, TimeProvider.System);
        var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = builder, TickId = Guid.NewGuid() };
        restarted.Add(runtime);
        await restarted.SaveChangesAsync();
        var lease = await inbox.ClaimAsync(new McpAgentSession { Id = Guid.NewGuid(), RuntimeInstanceId = runtime.Id, TickId = runtime.TickId,
            OrganizationId = org.ToString(), AgentInstallationId = builder }, default);
        Assert.NotNull(lease);
        Assert.Equal(ProjectPipelineCapabilities.Assess, lease.Name);
        var request = lease.Payload.Deserialize<AssessProjectPipeline>(JsonSerializerOptions.Web)!;
        Assert.Equal(repo, request.RepositoryId);
        Assert.Equal(["vite"], request.BuildTerms);
        Assert.Equal(request.AssessmentId, (await restarted.Set<ProjectEnvironments>().SingleAsync()).AssessmentId);
        var grant = new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), new HashSet<string>
        {
            ProjectPipelineCapabilities.Read, ProjectPipelineCapabilities.Propose, DeliveryEvidenceCapabilityNames.ToolchainCatalogReadV2
        }, 1);
        var session = new AgentSession("session", new Builder().AgentId, builder.ToString(), org.ToString(),
            runtime.Id.ToString(), runtime.TickId.ToString(), grant);
        async Task<T> Invoke<T>(string capability, object payload)
        {
            await using var scope = new CSweetDbContext(options);
            var handler = new DeliveryEvidenceCapabilityHandler(scope, TimeProvider.System);
            var call = new RequestCapability { RequestId = Guid.NewGuid().ToString(), Capability = capability,
                Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(payload, JsonSerializerOptions.Web)) };
            await foreach (var result in handler.HandleAsync(session, call, default))
            {
                Assert.True(result.Succeeded, result.ToString());
                return JsonSerializer.Deserialize<T>(result.Payload.Span, JsonSerializerOptions.Web)!;
            }
            throw new InvalidOperationException("Missing broker reply.");
        }
        for (var replay = 0; replay < 2; replay++)
        {
            var platform = new AgentTestRuntime()
                .RegisterCapability<ReadProjectPipeline, ProjectPipelineSnapshot>(ProjectPipelineCapabilities.Read,
                    (input, _) => Invoke<ProjectPipelineSnapshot>(ProjectPipelineCapabilities.Read, input))
                .RegisterCapability<ReadToolchainCatalogV2Request, IReadOnlyList<EligibleToolchainAdapter>>(
                    DeliveryEvidenceCapabilityNames.ToolchainCatalogReadV2, (input, _) =>
                        Invoke<IReadOnlyList<EligibleToolchainAdapter>>(DeliveryEvidenceCapabilityNames.ToolchainCatalogReadV2, input))
                .RegisterCapability<ProposeProjectPipeline, PipelineDefinition>(ProjectPipelineCapabilities.Propose,
                    (input, _) => Invoke<PipelineDefinition>(ProjectPipelineCapabilities.Propose, input));
            var host = new CSweet.Agent.Testing.AgentTestHost(new Builder(), platform, businessId: org.ToString(), installationId: builder.ToString());
            var result = await host.ExecuteCapabilityAsync(lease.Name, request);
            Assert.True(result.Succeeded, result.Error);
        }
        var final = await ProjectPipelines.ReadAsync(restarted, org, project, default);
        var proposed = Assert.Single(final.Definitions);
        Assert.Equal("Proposed", proposed.Status);
        Assert.Equal(repo, proposed.RepositoryId);
        Assert.Equal("vite.static.v1", proposed.Build.RecipeKey);
        Assert.Empty(final.Runs);
        // One missing-provider notice and one proposal notice, despite redelivery.
        Assert.Equal(2, await restarted.AgentPlatformEventOutbox.CountAsync(e =>
            e.EventType == WorkDeliveryCapabilities.Changed && e.TargetInstallationId == builder));
        Assert.Single(await restarted.AgentPlatformEventOutbox.Where(e => e.EventType == ProjectPipelineCapabilities.Changed).ToListAsync());
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("SourceOnly", false)]
    [InlineData("Paused", true)]
    [InlineData("Proposed", true)]
    [InlineData("Active", true)]
    public async Task RecoveryRespectsDecisionsAndMissingQualityGrants(string decision, bool hold)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var org = Guid.NewGuid(); var project = Guid.NewGuid(); var repo = Guid.NewGuid();
        var plan = new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
            Status = "Active", BranchesJson = JsonSerializer.Serialize(new[] { new WorkDeliveryBranchBinding(
                repo, "Release", null, "release", "main") { ReadinessMode = "compute-test" } }) };
        await using var db = new CSweetDbContext(options);
        db.AddRange(plan, new Workstream { Id = project, OrganizationId = org, Status = WorkstreamStatus.Active },
            new ProjectEnvironments { WorkstreamId = project, OrganizationId = org,
                AssessmentRepositoryId = repo, ReadinessStatus = decision });
        if (decision != "SourceOnly")
            db.Add(new ProjectPipeline { Id = Guid.NewGuid(), WorkstreamId = project, OrganizationId = org,
                RepositoryId = repo, Revision = 1, Status = decision, WebRoot = "dist" });
        await db.SaveChangesAsync();
        await PipelineAssessment.ReconcileAsync(db, new(db, new EphemeralDataProtectionProvider(), TimeProvider.System),
            plan.Id, DateTimeOffset.UtcNow, default);
        var result = await ProjectPipelines.ReserveAsync(db, org, project, repo, new string('a', 40), "digest",
            new WorkStageExecution { Id = Guid.NewGuid() }, Guid.NewGuid(), DateTimeOffset.UtcNow, default);
        Assert.Equal(hold, result.Wait != null);
        Assert.Null(result.Deployment);
        Assert.Empty(db.AgentWorkItems);
        Assert.Empty(db.Set<PipelineRun>());
        Assert.Empty(db.Set<QualityReservation>());
    }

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
