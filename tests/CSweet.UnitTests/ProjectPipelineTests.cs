using System.IO.Compression;
using CSweet.Application.SourceControl;
using CSweet.Contracts.SourceControl;
using CSweet.Agent.SDK;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.Compute;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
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

public sealed partial class ProjectPipelineTests
{
    private sealed class Builder : CSweetAgentBase
    {
        public override string AgentId => "test.pipeline.builder";
        public override string Version => "1.0.0";
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(".", true)]
    [InlineData("web/client", true)]
    [InlineData("../secrets", false)]
    public void DecisionBindsOneExactBuildAndSafeSite(string? root, bool valid)
    {
        var provider = Guid.NewGuid();
        var spec = new WorkDeliveryBuildSpecification(Guid.NewGuid(), provider, "custom", "target",
            JsonSerializer.SerializeToElement(new { output = "selected" }));
        var decision = new WorkstreamDecisionRecord { Status = "Decided", DecidedByOrganizationUserId = Guid.NewGuid(),
            SelectedOptionId = provider.ToString("N") };
        Assert.Null(PipelineAssessment.SelectedPipeline(decision));
        decision.TypeDataJson = "{";
        Assert.Null(PipelineAssessment.SelectedPipeline(decision));
        decision.TypeDataJson = JsonSerializer.Serialize(new PipelineSelectionOptions(new Dictionary<string, PipelineSelection>
        {
            [provider.ToString("N")] = new(spec, root)
        }), JsonSerializerOptions.Web);
        var selected = PipelineAssessment.SelectedPipeline(decision);
        Assert.Equal(valid, selected != null);
        if (selected == null) return;
        Assert.Equal(root, selected.WebRoot);
        Assert.True(PipelineAssessment.SameBuild(spec, selected.Build));
        Assert.False(PipelineAssessment.SameBuild(spec with { Configuration = JsonSerializer.SerializeToElement(new { }) }, selected.Build));
        decision.Status = "Pending";
        Assert.Null(PipelineAssessment.SelectedPipeline(decision));
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("Draft")]
    [InlineData("Active")]
    [InlineData("Active", "delegated")]
    [InlineData("Active", "delegated", "approved")]
    [InlineData("Active", "delegated", "revoked")]
    [InlineData("Active", "reserved")]
    [InlineData("Active", "owner-stack")]
    [InlineData("Active", "expired")]
    [InlineData("Active", "other-provider")]
    [InlineData("Active", "changed-recipe")]
    [InlineData("Active", "changed-root")]
    [InlineData("Active", "unapproved-project")]
    public async Task ComputePlanAdoptsOnceWithoutReplayingCompletedWork(string status, string policy = "none",
        string? startup = null)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        var now = DateTimeOffset.UtcNow;
        var org = Guid.NewGuid(); var project = Guid.NewGuid(); var repo = Guid.NewGuid();
        var actor = Guid.NewGuid(); var builder = Guid.NewGuid(); var team = Guid.NewGuid();
        var provider = Guid.NewGuid(); var definition = Guid.NewGuid(); var planId = Guid.NewGuid();
        var protection = new EphemeralDataProtectionProvider();
        var ownerId = Guid.NewGuid();
        var waitId = Guid.NewGuid();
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
                new AgentInstallation { Id = provider, BusinessId = org.ToString(), IsEnabled = true, SetupState = PluginSetupState.Ready, ExecutionPoolId = Guid.NewGuid(),
                    Scope = PluginInstallationScope.Organization,
                    PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(), AgentId = "test.adapter", Version = "1.0.0",
                        PluginKind = PluginKind.Service, Status = AgentPackageVersionStatus.Built,
                        ArtifactSignature = "test", PackageDigest = new string('a', 64), ProjectPath = "Toolchain.csproj" } },
                new SourceControlRepository { Id = repo, OrganizationId = org, Status = SourceControlRepositoryStatus.Ready,
                    Connection = new SourceControlConnection { Id = Guid.NewGuid(), OrganizationId = org, Status = SourceControlConnectionStatus.Connected,
                        Provider = SourceControlProvider.InternalGit } },
                new OrganizationUser { Id = ownerId, OrganizationId = org, ApplicationUserId = Guid.NewGuid(),
                    IsActive = true, PermissionLevel = OrganizationPermissionLevel.Owner },
                new TeamRepositoryPolicy { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, RepositoryId = repo },
                new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, WorkstreamId = project });
            if (policy != "none")
            {
                db.Add(new WorkstreamAuthorityEnvelopeRecord { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
                    AgentAuthorizedActionKeysJson = policy == "unapproved-project" ? "[]" :
                        """["build","validation","preview","routine-certified-toolchain-selection"]""",
                    HumanRequiredActionKeysJson = policy == "reserved" ? """["build"]""" :
                        policy == "owner-stack" ? """["routine-certified-toolchain-selection"]""" : "[]",
                    ExpiresAt = policy == "expired" ? now.AddDays(-1) : now.AddDays(1) });
            }
            db.Add(new WorkstreamDecisionRecord { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
                AuthorityRuleKey = "routine-certified-toolchain-selection", Status = "Decided", DecidedByOrganizationUserId = actor,
                SelectedOptionId = provider.ToString("N"),
                TypeDataJson = JsonSerializer.Serialize(new PipelineSelectionOptions(new Dictionary<string, PipelineSelection>
                {
                    [provider.ToString("N")] = new(new(definition, provider, "team.custom.v1", "web",
                        JsonSerializer.SerializeToElement(new { })), "public")
                }), JsonSerializerOptions.Web) });
            if (status == "Draft") await PipelineAssessment.PlanAsync(db, plan, default);
            await db.SaveChangesAsync();
            await PipelineAssessment.ReconcileAsync(db, new(db, protection, TimeProvider.System), planId, now, default);
            var gap = (await ProjectPipelines.ReadAsync(db, org, project, default)).Readiness!;
            Assert.Equal("NeedsOwner", gap.Status);
            Assert.True(Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(db, org, ownerId, default)).RequiresUserAction);
            Assert.Equal(actor, gap.ResolverId);
            Assert.Empty(db.AgentWorkItems);
            var digest = "sha256:" + new string('a', 64);
            db.AddRange(new ExecutionNodeProvider { Id = Guid.NewGuid(), IsAvailable = true, SupportsToolchainBuildWorkloads = true, GuestImageDigest = digest,
                    ExecutionNode = new ExecutionNode { Id = Guid.NewGuid(), LastHeartbeatAt = now, Status = ExecutionNodeStatus.Ready } },
                new ToolchainAdapterDefinitionRecord { Id = definition, ProviderPackageId = "test.adapter",
                    ProviderPackageVersion = "1.0.0", DefinitionJson = """
                    {"allowedDependencyRegistryHosts":["registry.npmjs.org"],"recipes":[{"key":"team.custom.v1","operations":["build"],"targetKeys":["web"],
                      "configurationSchema":{"type":"object","additionalProperties":false,"properties":{}},
                      "projectRequirements":["Include a site manifest."],
                      "requiredEnvironmentProfileKeys":[],"certificationFixtures":[]}],"requiredExecutableVersions":{},
                      "outputPolicy":{"maximumTotalBytes":1024},"supportedContentTypes":["text/html"],"previewModes":["live-web"]}
                    """ },
                new ToolchainInstallationEligibilityRecord { Id = Guid.NewGuid(), OrganizationId = org,
                    ProviderInstallationId = provider, ToolchainDefinitionId = definition, ExpiresAt = now.AddDays(1),
                    EnvironmentProfileKey = "linux-x64", EnvironmentImageDigest = digest });
            if (startup != null)
            {
                var adapter = db.ToolchainAdapterDefinitions.Local.Single();
                adapter.DefinitionJson = adapter.DefinitionJson.Insert(1, "\"dependencyRestore\":\"npm-pinned-v1\",");
            }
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
            Assert.Equal(definition, snapshot.PlannedBuild?.ToolchainDefinitionId);
            Assert.Equal(provider, snapshot.PlannedBuild?.ProviderInstallationId);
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
        Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(restarted, org, ownerId, default));
        var board = Guid.NewGuid();
        restarted.Add(new WorkBoard { Id = board, OrganizationId = org, Name = "Personal" });
        restarted.Add(new CSweet.Domain.WorkManagement.WorkBoardColumn { Id = Guid.NewGuid(), BoardId = board, Name = "Ready", Category = WorkBoardColumnCategory.ToDo });
        restarted.Add(new WorkTask { Id = waitId, BoardId = board, OrganizationId = org, AssignedEmployeeId = actor,
            AssignedAgentInstallationId = builder, Status = WorkTaskStatus.Running, NextReviewAt = now.AddMinutes(15),
            PersonalWorkContextJson = JsonSerializer.Serialize(new PersonalTodoWorkContext(WorkstreamId: project), JsonSerializerOptions.Web),
            WaitingDependencyJson = JsonSerializer.Serialize(new PersonalTodoDependency(ProjectPipelineCapabilities.Changed, project, "missing"), JsonSerializerOptions.Web) });
        var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = builder, TickId = Guid.NewGuid() };
        restarted.Add(runtime);
        await restarted.SaveChangesAsync();
        var lease = await inbox.ClaimAsync(new McpAgentSession { Id = Guid.NewGuid(), RuntimeInstanceId = runtime.Id, TickId = runtime.TickId,
            OrganizationId = org.ToString(), AgentInstallationId = builder }, default);
        Assert.NotNull(lease);
        Assert.Equal(ProjectPipelineCapabilities.Assess, lease.Name);
        var request = lease.Payload.Deserialize<AssessProjectPipeline>(JsonSerializerOptions.Web)!;
        Assert.Equal(repo, request.RepositoryId);
        Assert.Empty(request.BuildTerms);
        Assert.Equal("team.custom.v1", request.Selection!.Build.RecipeKey);
        Assert.Equal("public", request.Selection.WebRoot);
        if (policy is "other-provider" or "changed-recipe" or "changed-root")
        {
            var current = await restarted.WorkstreamDecisions.AsTracking().SingleAsync();
            if (policy == "other-provider") current.SelectedOptionId = Guid.NewGuid().ToString("N");
            else current.TypeDataJson = policy == "changed-recipe"
                ? current.TypeDataJson!.Replace("team.custom.v1", "other.v1")
                : current.TypeDataJson!.Replace("public", "elsewhere");
            current.Revision++;
            await restarted.SaveChangesAsync();
        }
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
        var eligible = await Invoke<IReadOnlyList<EligibleToolchainAdapter>>(DeliveryEvidenceCapabilityNames.ToolchainCatalogReadV2,
            new ReadToolchainCatalogV2Request(RecipeKey: "team.custom.v1"));
        Assert.Equal("Include a site manifest.", Assert.Single(Assert.Single(Assert.Single(eligible).Definition.Recipes).ProjectRequirements));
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
        Assert.Equal(policy == "delegated" ? "Active" : "Proposed", proposed.Status);
        var persisted = await restarted.Set<ProjectPipeline>().AsNoTracking().SingleAsync();
        Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(restarted, org, actor, default));
        var cards = await OverviewIssueReader.PipelineAttentionAsync(restarted, org, ownerId, default);
        if (policy == "delegated") Assert.Empty(cards);
        else
        {
            var approval = Assert.Single(cards);
            Assert.True(approval.RequiresUserAction);
            Assert.Equal($"/organizations/{org:D}/projects/{project:D}?tab=delivery", Assert.Single(approval.Actions).ActionUri);
            var manual = await restarted.Set<ProjectPipeline>().AsTracking().SingleAsync();
            manual.Status = "Active"; manual.ApprovedBy = ownerId;
            await restarted.SaveChangesAsync();
            Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(restarted, org, ownerId, default));
            manual.Status = "Proposed"; manual.ApprovedBy = null;
            await restarted.SaveChangesAsync();
        }
        Assert.Equal(WorkTaskStatus.Ready, (await restarted.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == waitId)).Status);
        Assert.Single(await restarted.AgentPlatformEventOutbox.Where(e => e.EventType == PersonalTodoEvents.Available).ToListAsync());
        Assert.Equal(policy == "delegated" ? actor : (Guid?)null, persisted.ApprovedBy);
        Assert.Equal(policy == "delegated" ? 0 : 1, await restarted.UserNotifications.CountAsync(n =>
            n.Category == "PipelineReview" && n.DeduplicationKey!.Contains("proposal:")));
        var wait = await PipelineAuthority.SprintGapAsync(restarted, org, project, repo, now, default);
        Assert.Equal(policy == "delegated", wait == null);
        if (policy == "delegated")
        {
            var commit = new string('b', 40);
            var receipt = Guid.NewGuid();
            for (var i = 0; i < 2; i++)
            {
                await using var dispatch = new CSweetDbContext(options);
                await ProjectPipelines.QueueMergeAsync(dispatch, plan, repo, commit, receipt, "Task", false, now, default);
                await dispatch.SaveChangesAsync();
                var runId = (await dispatch.Set<PipelineRun>().SingleAsync()).Id;
                await new DeliveryEvidenceCapabilityHandler(dispatch, TimeProvider.System,
                    new ExecutionWorkloadOrchestrator(dispatch, TimeProvider.System),
                    new DeliveryBuildRecoveryTests.Images(false), null).AdvancePipelineAsync(runId, default);
            }
            var assignment = await restarted.ExecutionWorkloadAssignments.AsNoTracking().SingleAsync();
            var workload = JsonSerializer.Deserialize<CSweet.Office.Contracts.Workloads.ToolchainBuildWorkloadSpecification>(assignment.SpecificationJson)!;
            Assert.Equal($"https://internal-git.csweet.invalid/{repo:N}.git", workload.SourceRepository.RepositoryUrl);
            Assert.Equal(commit, workload.SourceRepository.CommitSha);
            Assert.Equal((await restarted.DeliveryBuilds.SingleAsync()).Id, workload.DeliveryBuildId);
            if (startup != null)
            {
                await StartupRecoveryAsync(options, org, project, ownerId, startup == "revoked");
                return;
            }
            var envelope = await restarted.WorkstreamAuthorityEnvelopes.AsTracking().SingleAsync();
            envelope.HumanRequiredActionKeysJson = """["preview"]""";
            await restarted.SaveChangesAsync();
            Assert.NotNull(await PipelineAuthority.ActiveGapAsync(restarted, persisted, now, default));
        }
        Assert.Equal(repo, proposed.RepositoryId);
        Assert.Equal("team.custom.v1", proposed.Build.RecipeKey);
        Assert.Empty(final.Runs);
        // One missing-provider notice and one proposal notice, despite redelivery.
        Assert.Equal(2, await restarted.AgentPlatformEventOutbox.CountAsync(e =>
            e.EventType == WorkDeliveryCapabilities.Changed && e.TargetInstallationId == builder));
        Assert.Single(await restarted.AgentPlatformEventOutbox.Where(e => e.EventType == ProjectPipelineCapabilities.Changed).ToListAsync());
        if (policy == "delegated")
            await ReviewPinnedBuildAsync(options, ownerId, org, project, definition, provider);
    }

    private static async Task ApproveRetainedBuildAsync(CSweetDbContext db, Guid owner, DeliveryBuildRecord build,
        ExecutionWorkloadAssignment assignment, ComputeNodePackage pin)
    {
        var now = DateTimeOffset.UtcNow;
        var tool = new SoftwareItem("tool", "node", "22", "guest:/usr/bin/node", new string('d', 64), "Build");
        db.Add(new ComputeImageInventory { OrganizationId = build.OrganizationId, ImageDigest = assignment.GuestImageDigest,
            ItemsJson = JsonSerializer.Serialize(new[] { tool }, ComputeProtocol.Json) });
        await db.SaveChangesAsync();
        Assert.Equal(ComputeSoftware.Pending, await ComputeSoftware.LegacyAsync(db, build, assignment.GuestImageDigest,
            assignment.ArtifactDigest, now, true, default, [ComputeSoftware.Package(pin)]));
        await db.SaveChangesAsync();
        var reviews = new SoftwareReviews(db, build.OrganizationId, build.WorkstreamId, now);
        var items = (await reviews.ReadAsync(null, default)).Reviews.Items.Where(x => x.State == "Pending").ToArray();
        Assert.Equal(4, items.Length);
        await reviews.DecideAsync(owner, null, new(items.Select(x => new SoftwareChoice(x.Id, x.Revision)).ToArray(),
            "Approved", "Reviewed build tools and packages"), default);
    }

    private static async Task ReviewPinnedBuildAsync(DbContextOptions<CSweetDbContext> options, Guid ownerId, Guid org,
        Guid project, Guid definition, Guid provider)
    {
        var host = new LockHost();
        await using var db = new CSweetDbContext(options);
        var user = (await db.CoreOrganizationUsers.SingleAsync(u => u.Id == ownerId)).ApplicationUserId!.Value;
        var build = await db.DeliveryBuilds.AsTracking().SingleAsync();
        var run = await db.Set<PipelineRun>().AsTracking().SingleAsync();
        build.Status = run.Status = "Failed";
        build.FailureCode = "node-toolchain-failed";
        build.FailureSummary = "npm error code ENOTCACHED";
        var stage = Guid.NewGuid();
        db.Add(new QualityReservation { Id = Guid.NewGuid(), WorkstreamId = project, RunId = run.Id, StageId = stage, Status = "Queued" });
        await db.SaveChangesAsync();
        var card = Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(db, org, ownerId, default));
        Assert.Equal("Review packages", Assert.Single(card.Actions).Label);
        Assert.Equal(build.Id, card.PackageReviewBuildId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PipelinePackageReview.ReviewAsync(db, host, org, project, Guid.NewGuid(), null, default));
        var pending = await PipelinePackageReview.ReviewAsync(db, host, org, project, user, null, default);
        Assert.NotNull(pending!.Hold);
        var old = await db.ToolchainAdapterDefinitions.SingleAsync(d => d.Id == definition);
        var next = Guid.NewGuid();
        var installation = await db.AgentInstallations.AsTracking().Include(x => x.PackageVersion).SingleAsync(i => i.Id == provider);
        installation.PackageVersion!.Version = "1.2.0";
        db.Add(new ToolchainAdapterDefinitionRecord { Id = next, Key = old.Key, ProviderPackageId = old.ProviderPackageId,
            ProviderPackageVersion = "1.2.0", DefinitionJson = old.DefinitionJson.Insert(1, "\"dependencyRestore\":\"npm-pinned-v1\",") });
        db.Add(new ToolchainInstallationEligibilityRecord { Id = Guid.NewGuid(), OrganizationId = org,
            ProviderInstallationId = provider, ToolchainDefinitionId = next, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1),
            EnvironmentProfileKey = "linux-x64", EnvironmentImageDigest = "sha256:" + new string('a',64) });
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => PipelinePackageReview.ReviewAsync(db, host, org, project, user, pending.Digest, default));
        Assert.Empty(db.ComputeProjectPackages);
        var ready = await PipelinePackageReview.ReviewAsync(db, host, org, project, user, null, default);
        Assert.Null(ready!.Hold);
        Assert.True(ready.ChangeProvider);
        Assert.Single(ready.Packages);
        await PipelinePackageReview.ReviewAsync(db, host, org, project, user, ready.Digest, default);
        await using var replay = new CSweetDbContext(options);
        Assert.Null(await PipelinePackageReview.ReviewAsync(replay, host, org, project, user, ready.Digest, default));
        Assert.Single(replay.ComputeProjectPackages);
        Assert.Equal(stage, (await replay.Set<QualityReservation>().SingleAsync()).StageId);
        var queued = await replay.Set<PipelineRun>().SingleAsync(r => r.Status == "Queued");
        Assert.Equal(build.SourceRevision, queued.CommitSha);
        Assert.Equal(next, ProjectPipelines.Definition(await replay.Set<ProjectPipeline>().SingleAsync(p => p.Status == "Active")).Build.ToolchainDefinitionId);
        await new DeliveryEvidenceCapabilityHandler(replay, TimeProvider.System,
            new ExecutionWorkloadOrchestrator(replay, TimeProvider.System),
            new DeliveryBuildRecoveryTests.Images(false), null).AdvancePipelineAsync(queued.Id, default);
        var resumed = await replay.DeliveryBuilds.AsTracking().SingleAsync(b => b.ToolchainDefinitionId == next);
        var assignment = await replay.ExecutionWorkloadAssignments.AsTracking().SingleAsync(a => a.DeliveryBuildId == resumed.Id);
        var pin = ready.Packages.Single();
        var scheduler = new ExecutionWorkloadOrchestrator(replay, TimeProvider.System, host);
        Assert.Equal(0, await scheduler.AssignPendingAsync());
        Assert.Equal(ComputeSoftware.Pending, resumed.FailureCode);
        Assert.Equal(ExecutionAssignmentStatus.Pending, assignment.Status);
        Assert.Equal(0, resumed.Attempt);
        Assert.Equal(pin, Assert.Single(JsonSerializer.Deserialize<ComputeNodePackage[]>(resumed.SoftwareInventoryJson!, ComputeProtocol.Json)!));
        Task<bool> Allowed() => BuildPackageRestore.AuthorizedAsync(replay, resumed, assignment.AgentRuntimeInstanceId!.Value,
            "sha256:" + new string('a',64), pin, default);
        await Assert.ThrowsAsync<BuildPackageRestore.AuthorizationInterruptedException>(Allowed);
        await ApproveRetainedBuildAsync(replay, ownerId, resumed, assignment, pin);
        Assert.Null(resumed.FailureCode);
        var pool = new ExecutionPool { Id = assignment.ExecutionPoolId, IsEnabled = true, MaximumActiveWorkloads = 4 };
        replay.Add(pool);
        var providerNode = await replay.ExecutionNodeProviders.Include(x => x.ExecutionNode).AsTracking().SingleAsync();
        var node = providerNode.ExecutionNode!;
        node.ExecutionPool = pool;
        node.ExecutionPoolId = pool.Id;
        node.ApprovedAt = node.LastHeartbeatAt = DateTimeOffset.UtcNow;
        node.CertificateExpiresAt = DateTimeOffset.UtcNow.AddDays(1);
        node.ProtocolVersion = "1.0";
        node.NodeVersion = "0.1.0";
        node.AllocatableCpuCount = 8;
        node.AllocatableMemoryMb = 16384;
        node.AllocatableDiskMb = 65536;
        node.MaximumConcurrentWorkloads = 4;
        providerNode.ProviderId = "firecracker-kvm";
        providerNode.ProviderVersion = "1.0.0";
        providerNode.BrokerProtocolVersion = "1.0";
        providerNode.CertifiedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        providerNode.CertificationEvidenceDigest = "sha256:" + new string('b', 64);
        providerNode.CertificationSuiteVersion = "production-v1";
        await replay.SaveChangesAsync();
        Assert.Equal(1, await scheduler.AssignPendingAsync());
        var dispatched = JsonSerializer.Deserialize<CSweet.Office.Contracts.Workloads.ToolchainBuildWorkloadSpecification>(assignment.SpecificationJson)!;
        Assert.Equal(resumed.Revision, dispatched.ExpectedBuildRevision);
        assignment.Status = ExecutionAssignmentStatus.Running;
        resumed.Status = "Claimed";
        resumed.LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
        resumed.ClaimId = Guid.NewGuid();
        await replay.SaveChangesAsync();
        Assert.True(await Allowed());
        var archive = PackageArchive();
        var pins = BuildPackageRestore.ReadLock(archive);
        var key = BuildPackageRestore.Key(resumed.Id, pins.LockfileSha256, pin);
        var downloads = 0;
        var service = new CSweet.Infrastructure.Packages.VerifiedPackageService((_, _) =>
        {
            downloads++;
            return Task.FromResult("package"u8.ToArray());
        });
        // A different authorized workload warms the gateway. The resumed build
        // must present its own live grant even for the same verified bytes.
        Assert.NotNull(await service.FetchAsync(pins, pin, 100, _ => Task.FromResult(true), default));
        var restore = new BuildPackageRestore(resumed.Id, (_, _) => Allowed(), service);
        Assert.Equal("package"u8.ToArray(), await restore.GetAsync(key, archive, default));
        var grant = await replay.ComputeProjectPackages.SingleAsync();
        replay.ComputeProjectPackages.Remove(grant);
        await replay.SaveChangesAsync();
        Assert.False(await Allowed());
        Assert.Null(await restore.GetAsync(key, archive, default));
        Assert.Equal(1, downloads);
        replay.ComputeProjectPackages.Add(grant);
        await replay.SaveChangesAsync();
        Assert.True(await Allowed());

        // Office lost capacity mid-restore. Dispatch blocked before the build reported
        // the failed fetch. The original QA reservation now targets this revision.
        var reservation = await replay.Set<QualityReservation>().AsTracking().SingleAsync();
        reservation.RunId = queued.Id;
        queued.Status = "Blocked";
        queued.Diagnostic = "A certified provider and existing Office build capacity are required.";
        resumed.Status = "Failed";
        resumed.FailureCode = "npm-approval-required";
        var revision = (await replay.ComputeProjectPackages.SingleAsync()).Revision;
        await replay.SaveChangesAsync();
        await using (var fresh = new CSweetDbContext(options))
        {
            var retryCard = Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(fresh, org, ownerId, default));
            Assert.Equal(resumed.Id, retryCard.PackageReviewBuildId);
            var office = await fresh.ExecutionNodeProviders.AsTracking().SingleAsync(n => n.SupportsToolchainBuildWorkloads);
            office.IsAvailable = false;
            await fresh.SaveChangesAsync();
            var held = await PipelinePackageReview.ReviewAsync(fresh, host, org, project, user, null, default);
            Assert.Contains("Office build capacity", held!.Hold);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                PipelinePackageReview.ReviewAsync(fresh, host, org, project, user, held.Digest, default));
            office.IsAvailable = true;
            await fresh.SaveChangesAsync();
            var retry = await PipelinePackageReview.ReviewAsync(fresh, host, org, project, user, null, default);
            Assert.NotNull(retry);
            Assert.Null(retry.Hold);
            Assert.Empty(retry.Packages);
            Assert.Equal(1, retry.LockedPackageCount);
            Assert.Equal(queued.Id, Assert.Single(retry.RunIds));
            await PipelinePackageReview.ReviewAsync(fresh, host, org, project, user, retry.Digest, default);
            await using var redelivered = new CSweetDbContext(options);
            Assert.Null(await PipelinePackageReview.ReviewAsync(redelivered, host, org, project, user, retry.Digest, default));
            Assert.Equal(revision, (await redelivered.ComputeProjectPackages.SingleAsync()).Revision);
            var requeued = await redelivered.Set<PipelineRun>().SingleAsync(r => r.Status == "Queued");
            Assert.Equal(queued.Id, requeued.Id);
            Assert.Equal(1, requeued.Retry);
            Assert.Equal(requeued.Id, (await redelivered.Set<QualityReservation>().SingleAsync()).RunId);
            Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(redelivered, org, ownerId, default));
        }
    }

    private sealed class LockHost : ITrustedSourceControlHostClient
    {
        public Task<TrustedWorkspaceSnapshot> PrepareInternalWorkspaceAsync(InternalGitWorkspaceRequest request, CancellationToken cancellationToken = default)
        {
            var bytes = PackageArchive();
            return Task.FromResult(new TrustedWorkspaceSnapshot("build", request.ExpectedSha!, false, bytes, new string('d',64),1,bytes.Length));
        }
        public Task<TrustedWorkspaceSnapshot> PrepareWorkspaceAsync(TrustedWorkspaceSnapshotRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TrustedInstallationDescriptor> DescribeInstallationAsync(long installationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<TrustedRepositoryDescriptor>> ListRepositoriesAsync(long installationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TrustedMergeResult> MergeAsync(TrustedMergeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static byte[] PackageArchive(string registry = "registry.npmjs.org")
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        using (var stream = zip.CreateEntry("package-lock.json").Open())
            JsonSerializer.Serialize(stream, new { packages = new Dictionary<string,object> {
                ["node_modules/vite"] = new { resolved = $"https://{registry}/vite/-/vite-8.4.4.tgz",
                    integrity = "sha512-" + Convert.ToBase64String(System.Security.Cryptography.SHA512.HashData("package"u8)) } } });
        return buffer.ToArray();
    }

    [Fact]
    public async Task LockedRestoreRechecksAuthorityAndIntegrityEvenAfterCacheHits()
    {
        var source = PackageArchive();
        var manifest = BuildPackageRestore.ReadLock(source);
        var id = Guid.NewGuid();
        var key = BuildPackageRestore.Key(id, manifest.LockfileSha256, manifest.Packages.Single());
        var allowed = false;
        var calls = 0;
        var packages = new CSweet.Infrastructure.Packages.VerifiedPackageService((_,_) =>
            { calls++; return Task.FromResult("package"u8.ToArray()); });
        BuildPackageRestore NewBroker(Guid build) => new(build, (_,_) => Task.FromResult(allowed), packages);
        var broker = NewBroker(id);
        Assert.Throws<InvalidDataException>(() => BuildPackageRestore.ReadLock(PackageArchive("example.test")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => broker.GetAsync(key + "x", source, default));
        Assert.Null(await broker.GetAsync(key, source, default));
        Assert.Equal(0,calls);
        allowed = true;
        Assert.Equal("package"u8.ToArray(), await broker.GetAsync(key, source, default));
        Assert.NotNull(await broker.GetAsync(key, source, default));
        allowed = false;
        Assert.Null(await broker.GetAsync(key, source, default));
        Assert.Equal(1,calls);
        var second = Guid.NewGuid();
        var nextKey = BuildPackageRestore.Key(second, manifest.LockfileSha256, manifest.Packages.Single());
        Assert.Null(await NewBroker(second).GetAsync(nextKey, source, default));
        allowed = true;
        Assert.NotNull(await NewBroker(second).GetAsync(nextKey, source, default));
        Assert.Equal(1,calls);
        var invalid = new BuildPackageRestore(id, (_,_) => Task.FromResult(true), new((_,_) => Task.FromResult(new byte[]{1})));
        await Assert.ThrowsAsync<InvalidDataException>(() => invalid.GetAsync(key, source, default));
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

    [Theory]
    [InlineData("legacy", true)]
    [InlineData("task", true)]
    [InlineData("canonical", false)]
    [InlineData("other-build", false)]
    [InlineData("other-error", false)]
    [InlineData("already-retried", false)]
    [InlineData("office-empty-url", true)]
    [InlineData("office-started", false)]
    [InlineData("office-valid-url", false)]
    [InlineData("office-external", false)]
    [InlineData("office-repeated", false)]
    [InlineData("fetch-failed", true)]
    [InlineData("fetch-first", true)]
    [InlineData("fetch-previous", false)]
    [InlineData("fetch-claimed", false)]
    [InlineData("fetch-repeated", false)]
    [InlineData("fetch-other-log", false)]
    [InlineData("fetch-output", false)]
    [InlineData("fetch-other-repo", false)]
    public async Task OnlyLegacyGatewayRejectionRequeuesTheOriginalReservationOnce(string scenario, bool recover)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var org = Guid.NewGuid(); var project = Guid.NewGuid(); var repo = Guid.NewGuid();
        var reviewer = Guid.NewGuid(); var stage = new WorkStageExecution { Id = Guid.NewGuid() };
        var sha = new string('a', 40); var now = DateTimeOffset.UtcNow;
        var build = Guid.NewGuid(); var runtime = Guid.NewGuid();
        var failure = scenario == "other-error" ? "build-failed" : "invalid-workload-authorization";
        var retry = scenario == "already-retried" ? 1 : 0;
        var fetch = scenario.StartsWith("fetch-", StringComparison.Ordinal);
        var office = fetch || scenario.StartsWith("office-", StringComparison.Ordinal);
        if (office)
        {
            failure = "office-error";
            retry = scenario == "office-repeated" ? 2 : 1;
        }
        if (fetch)
        {
            failure = "headquarters-broker-rejected";
            retry = scenario switch { "fetch-first" => 0, "fetch-previous" => 1, "fetch-repeated" => 3, _ => 2 };
        }
        var owner = Guid.NewGuid();
        Guid runId;
        await using (var db = new CSweetDbContext(options))
        {
            db.Add(new Workstream { Id = project, OrganizationId = org, Status = WorkstreamStatus.Active });
            db.Add(new OrganizationUser { Id = owner, OrganizationId = org, ApplicationUserId = Guid.NewGuid(),
                IsActive = true, PermissionLevel = OrganizationPermissionLevel.Owner });
            db.Add(new AgentInstallation { Id = reviewer, BusinessId = org.ToString(), IsEnabled = true, SetupState = PluginSetupState.Ready,
                Grant = new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = reviewer,
                    RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { ProjectPipelineCapabilities.QaArtifact }) } });
            db.Add(new ProjectPipeline { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, RepositoryId = repo,
                WebRoot = "dist", Status = "Active", Revision = 1 });
            db.Add(new ProjectEnvironments { WorkstreamId = project, OrganizationId = org });
            await db.SaveChangesAsync();
            await ProjectPipelines.ReserveAsync(db, org, project, repo, sha, sha, stage, reviewer, now, default);
            await db.SaveChangesAsync();
            var run = await db.Set<PipelineRun>().AsTracking().SingleAsync();
            runId = run.Id;
            if (scenario == "task") run.Trigger = "Task";
            run.BuildId = build; run.Status = "Failed"; run.Retry = retry;
            if (scenario == "fetch-previous")
                db.Add(new DeliveryBuildRecord { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
                    RepositoryId = repo, SourceRevision = sha, Status = "Exhausted", FailureCode = failure,
                    IdempotencyKey = $"pipeline:{run.PipelineId:N}:{sha}:0" });
            if (office)
                db.Add(new SourceControlRepository { Id = repo, OrganizationId = org, IsPrivate = true,
                    Connection = new SourceControlConnection { Id = Guid.NewGuid(), OrganizationId = org,
                        Provider = scenario == "office-external" ? SourceControlProvider.GitHub : SourceControlProvider.InternalGit } });
            db.Add(new DeliveryBuildRecord { Id = build, OrganizationId = org, WorkstreamId = project,
                RepositoryId = repo, SourceRevision = sha, Status = "Exhausted", FailureCode = failure,
                Attempt = scenario == "fetch-claimed" ? 1 : 0 });
            db.Add(new ExecutionWorkloadAssignment { Id = Guid.NewGuid(), AgentRuntimeInstanceId = runtime,
                DeliveryBuildId = build, WorkloadKind = ExecutionWorkloadKind.ToolchainBuild, FailureCode = failure,
                Status = ExecutionAssignmentStatus.Failed, StartedAt = fetch || scenario == "office-started" ? now : null,
                ResultArtifactDigest = scenario == "fetch-output" ? new string('b', 64) : null,
                ResultLogExcerpt = fetch && scenario != "fetch-other-log"
                    ? """{"peakMemoryBytes":0,"log":"Response status code does not indicate success: 502 (Bad Gateway)."}""" : null,
                SpecificationJson = office ? JsonSerializer.Serialize(new { WorkloadId = runtime, DeliveryBuildId = build,
                    SourceRepository = new { RepositoryUrl = fetch
                        ? $"https://internal-git.csweet.invalid/{(scenario == "fetch-other-repo" ? Guid.NewGuid() : repo):N}.git"
                        : scenario == "office-valid-url" ? "https://example.test/repo.git" : "", CommitSha = sha } }) :
                    JsonSerializer.Serialize(new { WorkloadId = runtime,
                    DeliveryBuildId = scenario == "other-build" ? Guid.NewGuid() : build },
                    scenario == "canonical" ? JsonSerializerOptions.Default : JsonSerializerOptions.Web) });
            await db.SaveChangesAsync();
            var failed = Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(db, org, owner, default));
            Assert.Equal("Review builds", Assert.Single(failed.Actions).Label);
        }
        for (var i = 0; i < 2; i++)
        {
            await using var db = new CSweetDbContext(options);
            Assert.NotNull((await ProjectPipelines.ReserveAsync(db, org, project, repo, sha, sha, stage, reviewer, now, default)).Wait);
            await db.SaveChangesAsync();
            var run = await db.Set<PipelineRun>().SingleAsync();
            Assert.Equal(runId, run.Id);
            Assert.Equal(runId, (await db.Set<QualityReservation>().SingleAsync()).RunId);
            Assert.Equal(recover ? "Queued" : "Failed", run.Status);
            Assert.Equal(recover ? 0 : 1, (await OverviewIssueReader.PipelineAttentionAsync(db, org, owner, default)).Count);
            Assert.Equal(recover ? retry + 1 : retry, run.Retry);
            Assert.Equal(recover ? (Guid?)null : build, run.BuildId);
            Assert.Equal("Exhausted", (await db.DeliveryBuilds.SingleAsync(b => b.Id == build)).Status);
        }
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
