using System.IO.Compression;
using CSweet.Application.SourceControl;
using CSweet.Contracts.SourceControl;
using CSweet.Agent.SDK;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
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
    [Fact]
    public void PipelineReviewMigrationPreservesExistingProposals()
    {
        using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseNpgsql("Host=localhost;Database=offline_script_only").Options);
        Assert.False(db.Database.HasPendingModelChanges());
        var migrations = db.GetService<IMigrationsAssembly>();
        var migration = migrations.CreateMigration(migrations.Migrations["20261219053500_ProjectPipelineReview"], db.Database.ProviderName!);
        var sql = string.Join("\n", db.GetService<IMigrationsSqlGenerator>().Generate(migration.UpOperations).Select(c => c.CommandText));
        foreach (var property in new[] { "AssessmentId", "ReviewedBy", "ReviewedAt", "ReviewNote" })
            Assert.Contains($"ALTER TABLE \"ProjectPipeline\" ADD \"{property}\"", sql);
        Assert.DoesNotContain("NOT NULL", sql);
        Assert.DoesNotContain("DROP", sql);
    }

    [Fact, Trait("Category", "AgentHarness")]
    public Task EmptyCatalogAssessmentWaitsForApprovalAndReplaysOneDeployment() =>
        ExerciseRepositoryAsync(() => new Builder(), null);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("delegated")]
    [InlineData("retained")]
    [InlineData("reserved")]
    [InlineData("expired")]
    [InlineData("certified-only")]
    [InlineData("discretionary")]
    [InlineData("changed-declaration")]
    [InlineData("reject")]
    [InlineData("request-changes")]
    public Task RepositoryAssessmentRespectsAuthorityAndOwnerReviewAcrossRestart(string scenario) =>
        ExerciseRepositoryAsync(() => new Builder(), null, scenario);

    internal static async Task ExerciseRepositoryAsync(Func<ICSweetAgent> builderFactory, string? guestScript,
        string scenario = "approve", Func<DbContextOptions<CSweetDbContext>, CSweetDbContext, ProjectPipeline, Guid, Task>? afterQueue = null)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        var org = Guid.NewGuid(); var project = Guid.NewGuid(); var repo = Guid.NewGuid();
        var actor = Guid.NewGuid(); var builder = Guid.NewGuid(); var team = Guid.NewGuid();
        var owner = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        var plan = new WorkDeliveryPlan { Id = Guid.NewGuid(), Status = "Active", WorkstreamId = project, OrganizationId = org,
            ManagerOrganizationUserId = actor, Revision = 1, ScopesJson = "[]",
            BranchesJson = JsonSerializer.Serialize(new[] { new WorkDeliveryBranchBinding(repo, "Release", null,
                "release", "main") { ReadinessMode = "compute-test" } }) };
        var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = builder, TickId = Guid.NewGuid() };
        AssessProjectPipeline request;
        var user = Guid.NewGuid();
        var protection = new EphemeralDataProtectionProvider();
        var worker = new McpAgentSession { Id = Guid.NewGuid(), RuntimeInstanceId = runtime.Id,
            TickId = runtime.TickId, OrganizationId = org.ToString(), AgentInstallationId = builder };
        ClaimedAgentWork? lease;
        var policy = new WorkstreamAuthorityEnvelopeRecord { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
            AgentAuthorizedActionKeysJson = scenario == "certified-only"
                ? """["build","validation","preview","routine-certified-toolchain-selection"]"""
                : """["build","validation","preview","pipeline-activation"]""",
            HumanRequiredActionKeysJson = scenario == "reserved" ? """["pipeline-activation"]""" : "[]",
            ExpiresAt = scenario == "expired" ? now.AddDays(-1) : now.AddDays(1) };
        await using (var db = new CSweetDbContext(options))
        {
            if (scenario is "delegated" or "expired" or "reserved" or "certified-only" or "discretionary") db.Add(policy);
            db.AddRange(plan, runtime,
                new Workstream { Id = project, OrganizationId = org, AccountableManagerOrganizationUserId = actor, Status = WorkstreamStatus.Active },
                new OrganizationUser { Id = actor, OrganizationId = org, AgentInstallationId = builder, EmployeeType = EmployeeType.Agent,
                    DisplayName = "Assigned builder" },
                new AgentInstallation { Id = builder, BusinessId = org.ToString(), IsEnabled = true, SetupState = PluginSetupState.Ready,
                    PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(), ManifestJson = JsonSerializer.Serialize(
                        new { provides = new[] { new { name = ProjectPipelineCapabilities.Assess } } }) },
                    Grant = new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = builder,
                        RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { ProjectPipelineCapabilities.Propose,
                            ProjectPipelineCapabilities.Read, ProjectPipelineCapabilities.Software, DeliveryEvidenceCapabilityNames.BuildRequestV2 }) } },
                new SourceControlRepository { Id = repo, OrganizationId = org, Status = SourceControlRepositoryStatus.Ready, IsPrivate = true, Name = "demo",
                    Connection = new SourceControlConnection { Id = Guid.NewGuid(), OrganizationId = org, Status = SourceControlConnectionStatus.Connected,
                        Provider = SourceControlProvider.InternalGit } },
                new OrganizationUser { Id = owner, OrganizationId = org, ApplicationUserId = user, EmployeeType = EmployeeType.Human,
                    IsActive = true, PermissionLevel = OrganizationPermissionLevel.Owner },
                new TeamRepositoryPolicy { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, RepositoryId = repo },
                new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, WorkstreamId = project });
            await db.SaveChangesAsync();
            var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
            await PipelineAssessment.ReconcileAsync(db, inbox, plan.Id, now, default);
            lease = await inbox.ClaimAsync(worker, default);
            Assert.NotNull(lease);
            Assert.Equal(ProjectPipelineCapabilities.Assess, lease.Name);
            request = lease.Payload.Deserialize<AssessProjectPipeline>(JsonSerializerOptions.Web)!;
            Assert.NotNull(request.Execution);
            Assert.Null(request.Selection);
        }
        var grant = new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), new HashSet<string>
        {
            ProjectPipelineCapabilities.Read, ProjectPipelineCapabilities.Propose, ProjectPipelineCapabilities.Software
        }, 1);
        var session = new AgentSession("session", builderFactory().AgentId, builder.ToString(), org.ToString(),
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
                .RegisterCapability<ProposeProjectPipeline, PipelineDefinition>(ProjectPipelineCapabilities.Propose,
                    (input, _) => Invoke<PipelineDefinition>(ProjectPipelineCapabilities.Propose,
                        scenario == "discretionary" ? input with { AssessmentId = null } : input));
            var host = new CSweet.Agent.Testing.AgentTestHost(builderFactory(), platform, businessId: org.ToString(), installationId: builder.ToString());
            var result = await host.ExecuteCapabilityAsync(ProjectPipelineCapabilities.Assess, request);
            Assert.True(result.Succeeded, result.Error);
            if (scenario == "retained" && replay == 0)
            {
                await using var old = new CSweetDbContext(options);
                var inbox = new AgentWorkInbox(old, protection, TimeProvider.System);
                await inbox.CompleteAsync(worker, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, result.Value, null), default);
                var original = await old.Set<ProjectPipeline>().AsTracking().SingleAsync();
                Assert.Equal("Proposed", original.Status);
                original.AssessmentId = null; // Upgrade fixture predates the proposal's assessment column.
                (await old.Set<ProjectEnvironments>().AsTracking().SingleAsync()).ReadinessAction =
                    "Review the repository declaration, guest and outputs. Software use is approved separately.";
                old.Add(policy);
                await old.SaveChangesAsync();
            }
            await using var restarted = new CSweetDbContext(options);
            await PipelineAssessment.ReconcileAsync(restarted, new(restarted, protection, TimeProvider.System), plan.Id, now, default);
        }
        await using var vm = guestScript == null ? null : new BuildVm(guestScript);
        var source = new RepositorySource(vm == null ? null : await vm.ReadInventoryAsync());
        Guid runId;
        await using (var db = new CSweetDbContext(options))
        {
            var binding = await db.Set<ProjectPipeline>().AsTracking().SingleAsync();
            Assert.Equal(ProjectPipelines.RepositoryEngine, binding.Engine);
            var attention = await OverviewIssueReader.PipelineAttentionAsync(db, org, owner, default);
            if (scenario is "delegated" or "retained")
            {
                Assert.Equal("Active", binding.Status);
                Assert.Equal(actor, binding.ApprovedBy);
                Assert.Equal(request.AssessmentId, binding.AssessmentId);
                Assert.Empty(attention);
                Assert.Equal(scenario == "retained" ? 1 : 0, await db.UserNotifications.CountAsync(n => n.Category == "PipelineReview"));
                Assert.Null(await PipelineAuthority.ActiveGapAsync(db, binding, now, default));
                Assert.NotNull(await PipelineAuthority.ActiveGapAsync(db, binding, now.AddDays(2), default));
            }
            else
            {
                Assert.Equal("Proposed", binding.Status);
                Assert.Equal(1L, Assert.Single(attention).PipelineReviewRevision);
                Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(db, org, actor, default));
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                    PipelineReviews.ReviewAsync(db, source, org, project, 1, Guid.NewGuid(), null, default));
                var review = await PipelineReviews.ReviewAsync(db, source, org, project, 1, user, null, default);
                Assert.NotNull(review);
                Assert.Equal("Assigned builder", review.Proposer);
                Assert.Equal("demo", review.Repository);
                Assert.Null(review.ApprovalHold);
                Assert.Equal(".csweet/pipeline.json", review.Definition.Execution!.Path);
                Assert.NotNull(review.Declaration);
                Assert.Equal(vm == null ? "public" : "hello", Assert.Single(review.Declaration.Outputs).Path);
                Assert.Null(await PipelineReviews.ReviewAsync(db, source, org, project, 1, user, new("approve", "stale", null), default));
                await Assert.ThrowsAsync<ArgumentException>(() => PipelineReviews.ReviewAsync(db, source, org, project,
                    1, user, new("request-changes", review.Digest, "  "), default));
                Assert.Null(binding.ApprovedBy);
                if (scenario is "reserved" or "expired" or "certified-only" or "discretionary") return;
                if (scenario == "changed-declaration")
                {
                    source.Changed = true;
                    Assert.Null(await PipelineReviews.ReviewAsync(db, source, org, project, 1, user,
                        new("approve", review.Digest, null), default));
                    Assert.Equal("Proposed", binding.Status);
                    Assert.Null(binding.ApprovedBy);
                    Assert.Null(binding.ReviewedBy);
                    return;
                }
                var decision = new CSweet.Contracts.Core.PipelineReviewDecision(scenario, review.Digest, "Use the reviewed site root.");
                Assert.NotNull(await PipelineReviews.ReviewAsync(db, source, org, project, 1, user, decision, default));
                await using var replay = new CSweetDbContext(options);
                Assert.Null(await PipelineReviews.ReviewAsync(replay, source, org, project, 1, user, decision, default));
                var saved = await replay.Set<ProjectPipeline>().SingleAsync();
                Assert.Equal(owner, saved.ReviewedBy);
                Assert.Equal(decision.Note, saved.ReviewNote);
                Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(replay, org, owner, default));
                Assert.Single(replay.AgentPlatformEventOutbox.Where(x => x.IdempotencyKey == $"pipeline-review:{saved.Id:N}" &&
                    x.TargetInstallationId == builder && x.EventType == ProjectPipelineCapabilities.Changed));
                if (scenario != "approve")
                {
                    var snapshot = await Invoke<ProjectPipelineSnapshot>(ProjectPipelineCapabilities.Read, new ReadProjectPipeline(project));
                    Assert.Equal(scenario == "reject" ? "Rejected" : "ChangesRequested", Assert.Single(snapshot.Definitions).Status);
                    Assert.Equal(decision.Note, snapshot.Readiness!.Action);
                    Assert.Null(saved.ApprovedBy);
                    await ProjectPipelines.QueueMergeAsync(replay, plan, repo, new string('a', 40), Guid.NewGuid(), "Task", true, now, default);
                    Assert.Empty(replay.Set<PipelineRun>().Local);
                    var revised = await Invoke<PipelineDefinition>(ProjectPipelineCapabilities.Propose,
                        new ProposeProjectPipeline(project, repo, null, "public", 1) { Execution = new() });
                    Assert.Equal(2, revised.Revision);
                    Assert.Equal("Proposed", revised.Status);
                    Assert.Equal(2L, Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(replay, org, owner, default)).PipelineReviewRevision);
                    return;
                }
                Assert.Equal(owner, saved.ApprovedBy);
            }
            if (scenario == "approve" && vm == null)
            {
                var planning = new WorkItemPlanningSpecification(["Serve site"], ["Display the site"], [])
                    { Verifications = [new(WorkItemVerificationKinds.BrowserSmoke)] };
                Task<GitValidationResult?> Check(RepositorySource candidate, WorkItemPlanningSpecification spec) =>
                    RepositoryPipelineReview.CheckAsync(db, candidate, org, project, repo, Guid.NewGuid(),
                        new string('a', 40), JsonSerializer.Serialize(spec, JsonSerializerOptions.Web), default);
                Assert.True((await Check(source, planning))!.Succeeded);
                var invalid = new RepositorySource(null) { UndeclaredTool = true };
                var rejected = await Check(invalid, planning);
                Assert.Equal(RepositoryPipelinePreflight.Receipt, rejected!.Command);
                Assert.False(rejected.Succeeded);
                Assert.Contains("Declare node", rejected.DiagnosticExcerpt);
                Assert.Null(await Check(invalid, planning with { Verifications = [] }));
                Assert.Empty(db.Set<PipelineRun>());
            }
            var receipt = Guid.NewGuid();
            for (int n = 0; n < 2; ++n)
                await ProjectPipelines.QueueMergeAsync(db, plan, repo, new string('a', 40), receipt, "Task", true, now, default);
            await db.SaveChangesAsync();
            runId = (await db.Set<PipelineRun>().SingleAsync()).Id;
            if (afterQueue != null)
            {
                await afterQueue(options, db, binding, owner);
                return;
            }
            await new DeliveryEvidenceCapabilityHandler(db, TimeProvider.System).AdvancePipelineAsync(runId, default, source);
        }
        await using (var db = new CSweetDbContext(options))
        {
            var run = await db.Set<PipelineRun>().SingleAsync();
            Assert.Equal("WaitingApproval", run.Status);
            Assert.Empty(db.Set<PipelineSite>());
            Assert.Equal(0, run.Failures);
            var softwareCard = Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(db, org, owner, default));
            Assert.StartsWith("Can ", softwareCard.Title);
            var review = Assert.IsType<CSweet.Contracts.Core.OverviewSoftwareReview>(softwareCard.SoftwareReview);
            var reviews = new SoftwareReviews(db, org, project, DateTimeOffset.UtcNow);
            if (vm != null)
            {
                await vm.BuildAsync(db, reviews, org, project, builder, owner, runId, source);
                return;
            }
            var item = Assert.Single((await reviews.ReadAsync(null, default)).Reviews.Items);
            Assert.Null(item.Reviewer);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reviews.SetPolicyAsync(actor,
                new(0, builder, true, true, true, now.AddDays(1)), default));
            var displayed = Assert.Single(review.Requests);
            Assert.Equal(item.Item, displayed.Item);
            Assert.Equal(item.OperationId, displayed.OperationId);
            var choice = new SoftwareDecision([displayed.Choice], "Once", "Test exact candidate");
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reviews.DecideAsync(actor, builder, choice, default));
            await reviews.DecideAsync(owner, null, choice, default);
            Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(db, org, owner, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => reviews.DecideAsync(owner, null, choice, default));
        }
        for (int replay = 0; replay < 2; replay++)
        {
            await using var db = new CSweetDbContext(options);
            await new DeliveryEvidenceCapabilityHandler(db, TimeProvider.System).AdvancePipelineAsync(runId, default, source);
            var snapshot = await ProjectPipelines.ReadAsync(db, org, project, default);
            Assert.Equal("Succeeded", Assert.Single(snapshot.Runs).Status);
            Assert.Equal(1, snapshot.Development!.Generation);
            Assert.Equal(Assert.Single(db.Set<ProjectBuildAttempt>()).Id, snapshot.Development.BuildId);
            Assert.Single(db.Set<PipelineSite>());
            var playable = Assert.Single(await CSweet.Api.Core.ProjectBuildCatalog.ReadAsync(db, org, project, default));
            Assert.Equal(snapshot.Development.BuildId, playable.BuildId);
            Assert.Equal("Web", playable.Kind);
            Assert.Single(db.Set<ProjectSoftware>());
            Assert.Empty(db.DeliveryBuilds);
        }

        // A different operation on the very same commit needs a fresh decision.
        var execution = Guid.NewGuid();
        await using (var db = new CSweetDbContext(options))
        {
            await ProjectPipelines.QueueMergeAsync(db, plan, repo, new string('a', 40), execution, "Release",
                false, now, default);
            await db.SaveChangesAsync();
            runId = await db.Set<PipelineRun>().Where(r => r.TriggerId == execution).Select(r => r.Id).SingleAsync();
            await new DeliveryEvidenceCapabilityHandler(db, TimeProvider.System).AdvancePipelineAsync(runId, default, source);
            Assert.Null(await RepositoryBuild.ReleaseAsync(db, org, project, execution, default));
            var reviews = new SoftwareReviews(db, org, project, DateTimeOffset.UtcNow);
            var pending = Assert.Single((await reviews.ReadAsync(null, default)).Reviews.Items, x => x.State == "Pending");
            await reviews.DecideAsync(owner, null, new([new(pending.Id, pending.Revision)], "Once", "Release"), default);
        }
        await using (var db = new CSweetDbContext(options))
        {
            await new DeliveryEvidenceCapabilityHandler(db, TimeProvider.System).AdvancePipelineAsync(runId, default, source);
            var release = await RepositoryBuild.ReleaseAsync(db, org, project, execution, default);
            Assert.NotNull(release);
            Assert.Equal(new string('a', 40), release.Commit);
            Assert.Single(release.OutputDigests);
            Assert.Null(await RepositoryBuild.ReleaseAsync(db, org, project, Guid.NewGuid(), default));
            var reviews = new SoftwareReviews(db, org, project, DateTimeOffset.UtcNow);
            var once = Assert.Single((await reviews.ReadAsync(null, default)).Reviews.Items, x => x.OperationId == release.BuildId);
            await reviews.DecideAsync(owner, null, new([new(once.Id, once.Revision)], "Revoked", "Recall release"), default);
            Assert.Null(await RepositoryBuild.ReleaseAsync(db, org, project, execution, default));
            Assert.False(await RepositoryBuild.CanAccessAsync(db, org, project, release.BuildId, default));
            var development = (await ProjectPipelines.ReadAsync(db, org, project, default)).Development!;
            Assert.Equal(1, development.Generation);
            Assert.True(await RepositoryBuild.CanAccessAsync(db, org, project, development.BuildId, default));
        }
    }

    private sealed class RepositorySource(SoftwareItem[]? inventory) : ITrustedSourceControlHostClient
    {
        public string? OfficeTemplate { get; init; }
        public int Snapshots { get; private set; }
        public bool Changed { get; set; }
        public bool UndeclaredTool { get; init; }
        public async Task<InternalGitRepositoryInspection> ExecuteInternalAsync(InternalGitRepositoryRequest request,
            CancellationToken cancellationToken = default)
        {
            Assert.Equal("inspect", request.Operation);
            var sha = new string(Changed ? 'b' : 'a', 40);
            Assert.Equal(request.Path == null ? "refs/heads/main" : sha, request.Ref);
            var snapshot = await PrepareInternalWorkspaceAsync(new(request.OrganizationId, request.RepositoryId,
                Guid.NewGuid(), "main", "main", sha, "preview"), cancellationToken);
            var files = RepositoryBuild.Files(snapshot.Archive);
            return new("main", [], [new(sha, "team", "demo")], files.Keys.ToArray(),
                request.Path == null ? null : System.Text.Encoding.UTF8.GetString(files[request.Path].Content)
                    .Replace("public", Changed ? "other" : "public", StringComparison.Ordinal));
        }

        public Task<TrustedWorkspaceSnapshot> PrepareInternalWorkspaceAsync(InternalGitWorkspaceRequest request, CancellationToken cancellationToken = default)
        {
            Snapshots++;
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            {
                void Add(string path, string content)
                {
                    using var stream = zip.CreateEntry(path).Open();
                    stream.Write(System.Text.Encoding.UTF8.GetBytes(content));
                }
                if (OfficeTemplate != null)
                {
                    var pin = ComputeNodeDependencyTests.Dependencies().Packages.Single();
                    Add(".csweet/pipeline.json", JsonSerializer.Serialize(new ProjectDeclaration(1, [], [new("site", "static-site", "dist")])
                    {
                        Environment = new("linux", "x64", new(2, 2048, 20480)) { TemplateId = OfficeTemplate },
                        ManagedBuild = RepositoryPipelineRules.OfficeNodeStatic
                    }, JsonSerializerOptions.Web));
                    Add("package.json", """{"scripts":{"build":"node build.mjs"}}""");
                    Add("package-lock.json", JsonSerializer.Serialize(new { lockfileVersion = 3,
                        packages = new Dictionary<string, object> { ["node_modules/phaser"] =
                            new { version = "3.90.0", resolved = pin.Url, integrity = pin.Integrity } } }));
                }
                else if (UndeclaredTool)
                {
                    Add(".csweet/pipeline.json", """{"version":1,"steps":[{"id":"build","argv":["node","build.mjs"]}],"outputs":[{"id":"site","kind":"static-site","path":"public"}]}""");
                    Add("public/index.html", "demo");
                }
                else if (inventory != null)
                {
                    Add(".csweet/pipeline.json", JsonSerializer.Serialize(new ProjectDeclaration(1,
                        [new("assemble", ["as", "hello.s", "-o", "hello.o"]), new("link", ["ld", "hello.o", "-o", "hello"])],
                        [new("demo", "file", "hello")]) { Software = inventory,
                            Environment = new("linux", "x64", new(1,512,512)) { TemplateId = "test-linux" } }, JsonSerializerOptions.Web));
                    Add("hello.s", """
                        .globl _start
                        _start:
                            mov $1, %rax
                            mov $1, %rdi
                            lea greeting(%rip), %rsi
                            mov $13, %rdx
                            syscall
                            mov $60, %rax
                            xor %rdi, %rdi
                            syscall
                        greeting: .ascii "Hello C-Sweet"

                        """);
                }
                else
                {
                    Add(".csweet/pipeline.json", JsonSerializer.Serialize(new ProjectDeclaration(1, [], [new("site", "static-site", "public")])
                        { Software = [new("library", "test", "1", "repo:public/index.html", Convert.ToHexStringLower(
                            System.Security.Cryptography.SHA256.HashData("demo"u8)), "Site")] }, JsonSerializerOptions.Web));
                    Add("public/index.html", "demo");
                }
            }
            var bytes = buffer.ToArray();
            return Task.FromResult(new TrustedWorkspaceSnapshot("build", new string('a', 40), false, bytes,
                RepositoryBuild.Manifest(RepositoryBuild.Files(bytes)), OfficeTemplate == null ? 2 : 3, bytes.Length));
        }
        public Task<TrustedWorkspaceSnapshot> PrepareWorkspaceAsync(TrustedWorkspaceSnapshotRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TrustedInstallationDescriptor> DescribeInstallationAsync(long installationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<TrustedRepositoryDescriptor>> ListRepositoriesAsync(long installationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TrustedMergeResult> MergeAsync(TrustedMergeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
