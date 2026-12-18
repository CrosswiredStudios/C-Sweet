using System.IO.Compression;
using CSweet.Application.SourceControl;
using CSweet.Contracts.SourceControl;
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

public sealed partial class ProjectPipelineTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public Task EmptyCatalogAssessmentWaitsForApprovalAndReplaysOneDeployment() =>
        ExerciseRepositoryAsync(() => new Builder(), null);

    internal static async Task ExerciseRepositoryAsync(Func<ICSweetAgent> builderFactory, string? guestScript)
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
        await using (var db = new CSweetDbContext(options))
        {
            db.AddRange(plan, runtime,
                new Workstream { Id = project, OrganizationId = org, AccountableManagerOrganizationUserId = actor, Status = WorkstreamStatus.Active },
                new OrganizationUser { Id = actor, OrganizationId = org, AgentInstallationId = builder, EmployeeType = EmployeeType.Agent },
                new AgentInstallation { Id = builder, BusinessId = org.ToString(), IsEnabled = true, SetupState = PluginSetupState.Ready,
                    PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(), ManifestJson = JsonSerializer.Serialize(
                        new { provides = new[] { new { name = ProjectPipelineCapabilities.Assess } } }) },
                    Grant = new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = builder,
                        RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { ProjectPipelineCapabilities.Propose,
                            ProjectPipelineCapabilities.Read, ProjectPipelineCapabilities.Software, DeliveryEvidenceCapabilityNames.BuildRequestV2 }) } },
                new SourceControlRepository { Id = repo, OrganizationId = org, Status = SourceControlRepositoryStatus.Ready, IsPrivate = true,
                    Connection = new SourceControlConnection { Id = Guid.NewGuid(), OrganizationId = org, Status = SourceControlConnectionStatus.Connected,
                        Provider = SourceControlProvider.InternalGit } },
                new OrganizationUser { Id = owner, OrganizationId = org, ApplicationUserId = Guid.NewGuid(),
                    IsActive = true, PermissionLevel = OrganizationPermissionLevel.Owner },
                new TeamRepositoryPolicy { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, RepositoryId = repo },
                new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, WorkstreamId = project });
            await db.SaveChangesAsync();
            var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), TimeProvider.System);
            await PipelineAssessment.ReconcileAsync(db, inbox, plan.Id, now, default);
            var lease = await inbox.ClaimAsync(new McpAgentSession { Id = Guid.NewGuid(), RuntimeInstanceId = runtime.Id,
                TickId = runtime.TickId, OrganizationId = org.ToString(), AgentInstallationId = builder }, default);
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
                    (input, _) => Invoke<PipelineDefinition>(ProjectPipelineCapabilities.Propose, input));
            var host = new CSweet.Agent.Testing.AgentTestHost(builderFactory(), platform, businessId: org.ToString(), installationId: builder.ToString());
            var result = await host.ExecuteCapabilityAsync(ProjectPipelineCapabilities.Assess, request);
            Assert.True(result.Succeeded, result.Error);
        }
        await using var vm = guestScript == null ? null : new BuildVm(guestScript);
        var source = new RepositorySource(vm == null ? null : await vm.ReadInventoryAsync());
        Guid runId;
        await using (var db = new CSweetDbContext(options))
        {
            var binding = await db.Set<ProjectPipeline>().AsTracking().SingleAsync();
            Assert.Equal("Proposed", binding.Status);
            Assert.Equal(ProjectPipelines.RepositoryEngine, binding.Engine);
            binding.ApprovedBy = owner;
            binding.Status = "Active";
            await db.SaveChangesAsync();
            var receipt = Guid.NewGuid();
            for (int n = 0; n < 2; ++n)
                await ProjectPipelines.QueueMergeAsync(db, plan, repo, new string('a', 40), receipt, "Task", true, now, default);
            await db.SaveChangesAsync();
            runId = (await db.Set<PipelineRun>().SingleAsync()).Id;
            await new DeliveryEvidenceCapabilityHandler(db, TimeProvider.System).AdvancePipelineAsync(runId, default, source);
        }
        await using (var db = new CSweetDbContext(options))
        {
            var run = await db.Set<PipelineRun>().SingleAsync();
            Assert.Equal("WaitingApproval", run.Status);
            Assert.Empty(db.Set<PipelineSite>());
            Assert.Equal(0, run.Failures);
            Assert.Contains("libraries", Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(db, org, owner, default)).Title);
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
            var choice = new SoftwareDecision([new(item.Id, item.Revision)], "Once", "Test exact candidate");
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reviews.DecideAsync(actor, builder, choice, default));
            await reviews.DecideAsync(owner, null, choice, default);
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
        public Task<TrustedWorkspaceSnapshot> PrepareInternalWorkspaceAsync(InternalGitWorkspaceRequest request, CancellationToken cancellationToken = default)
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            {
                void Add(string path, string content)
                {
                    using var stream = zip.CreateEntry(path).Open();
                    stream.Write(System.Text.Encoding.UTF8.GetBytes(content));
                }
                if (inventory != null)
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
                RepositoryBuild.Manifest(RepositoryBuild.Files(bytes)), 2, bytes.Length));
        }
        public Task<TrustedWorkspaceSnapshot> PrepareWorkspaceAsync(TrustedWorkspaceSnapshotRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TrustedInstallationDescriptor> DescribeInstallationAsync(long installationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<TrustedRepositoryDescriptor>> ListRepositoriesAsync(long installationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TrustedMergeResult> MergeAsync(TrustedMergeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
