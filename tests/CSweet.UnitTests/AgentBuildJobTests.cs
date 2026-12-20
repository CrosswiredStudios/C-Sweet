using CSweet.Application.Setup;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.UnitTests;

public sealed class AgentBuildJobTests
{
    [Fact]
    public void TransitionTo_RecordsValidLifecycleTimestamps()
    {
        var queuedAt = DateTimeOffset.UtcNow;
        var job = new AgentBuildJob { Id = Guid.NewGuid(), QueuedAt = queuedAt };

        job.TransitionTo(AgentBuildStatus.Cloning, queuedAt.AddSeconds(1));
        job.TransitionTo(AgentBuildStatus.Building, queuedAt.AddSeconds(2));
        job.TransitionTo(AgentBuildStatus.Succeeded, queuedAt.AddSeconds(3));

        Assert.Equal(AgentBuildStatus.Succeeded, job.Status);
        Assert.Equal(queuedAt.AddSeconds(1), job.StartedAt);
        Assert.Equal(queuedAt.AddSeconds(3), job.CompletedAt);
    }

    [Fact]
    public void TransitionTo_RejectsInvalidLifecycleTransition()
    {
        var job = new AgentBuildJob { Id = Guid.NewGuid(), QueuedAt = DateTimeOffset.UtcNow };

        var exception = Assert.Throws<InvalidOperationException>(() =>
            job.TransitionTo(AgentBuildStatus.Succeeded, DateTimeOffset.UtcNow));

        Assert.Contains("Queued to Succeeded", exception.Message);
    }

    [Fact]
    public async Task ProcessNextAsync_UsesJobScopedOfficeSourceOnlyForTheEmbeddedAssistant()
    {
        await using var db = CreateDbContext();
        var (package, job) = await SeedAsync(db);
        package.AgentId = CSweet.Contracts.PersonalAssistant.PersonalAssistantCapabilities.AgentId;
        var source = package.PackageSource!;
        source.SourceType = "SourceArchive";
        source.IsBundled = true;
        source.RepositoryUrl = $"upload://{new string('a', 64)}/csweet-personal-assistant.zip";
        await db.SaveChangesAsync();
        var executor = new FakeBuildExecutor();
        Assert.True(await CreateService(db, executor).ProcessNextAsync());
        Assert.Equal(ToolchainTrustedSource.GuestRepository(job.Id), executor.SourceUrl);
        Assert.StartsWith("upload://", source.RepositoryUrl);
    }

    [Fact]
    public async Task ProcessNextAsync_PersistsImmutablePackageAndSuccessfulTransitions()
    {
        await using var dbContext = CreateDbContext();
        var (package, job) = await SeedAsync(dbContext);
        var executor = new FakeBuildExecutor();
        var service = CreateService(dbContext, executor);

        var processed = await service.ProcessNextAsync();

        Assert.True(processed);
        Assert.Equal(package.PackageSource!.RepositoryUrl, executor.SourceUrl);
        Assert.Equal(AgentBuildStatus.Succeeded, job.Status);
        Assert.Equal(AgentPackageVersionStatus.Built, package.Status);
        Assert.Equal(FakeBuildExecutor.Digest, package.PackageDigest);
        Assert.Equal(FakeBuildExecutor.PackagePath, package.PackagePath);
        Assert.NotNull(package.BuiltAt);
        Assert.True(executor.CleanupCalled);
        var steps = AgentBuildStepStoreForTest.Read(job.StepsJson);
        Assert.Equal(6, steps.Count);
        Assert.All(steps, step => Assert.Equal(AgentBuildStepStatuses.Succeeded, step.Status));
    }

    [Fact]
    public async Task ProcessNextAsync_MarksFailedBuildAndRetainsConfiguredWorkspace()
    {
        await using var dbContext = CreateDbContext();
        var (package, job) = await SeedAsync(dbContext, keepFailedWorkspace: true);
        var executor = new FakeBuildExecutor { BuildFailure = new AgentBuildException("publish failed") };
        var service = CreateService(dbContext, executor);

        var processed = await service.ProcessNextAsync();

        Assert.True(processed);
        Assert.Equal(AgentBuildStatus.Failed, job.Status);
        Assert.Equal(AgentPackageVersionStatus.Failed, package.Status);
        Assert.Equal("publish failed", job.FailureMessage);
        Assert.False(executor.CleanupCalled);
        Assert.Contains(
            AgentBuildStepStoreForTest.Read(job.StepsJson),
            step => step.Key == AgentBuildStepKeys.Publish &&
                    step.Status == AgentBuildStepStatuses.Failed &&
                    step.Error == "publish failed");
    }

    [Fact]
    public async Task ProcessNextAsync_RetriesTransientSourceFailureAndEventuallyBuilds()
    {
        await using var dbContext = CreateDbContext();
        var (package, firstJob) = await SeedAsync(dbContext);
        var executor = new FakeBuildExecutor();
        executor.CloneFailures.Enqueue(new AgentBuildException(
            "Required command 'git' failed: Recv failure: Connection was reset"));
        var service = CreateService(dbContext, executor);

        Assert.True(await service.ProcessNextAsync());

        Assert.Equal(AgentBuildStatus.Failed, firstJob.Status);
        Assert.Equal(AgentPackageVersionStatus.Approved, package.Status);
        var retry = await dbContext.AgentBuildJobs.SingleAsync(x => x.Attempt == 2);
        Assert.Equal(AgentBuildStatus.Queued, retry.Status);
        retry.QueuedAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await dbContext.SaveChangesAsync();

        Assert.True(await service.ProcessNextAsync());

        Assert.Equal(AgentBuildStatus.Succeeded, retry.Status);
        Assert.Equal(AgentPackageVersionStatus.Built, package.Status);
        Assert.Equal(2, executor.CloneCalls);
    }

    [Fact]
    public async Task ProcessNextAsync_StopsAfterThreeTransientSourceFailures()
    {
        await using var dbContext = CreateDbContext();
        var (package, _) = await SeedAsync(dbContext);
        var executor = new FakeBuildExecutor();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            executor.CloneFailures.Enqueue(new AgentBuildException(
                "fatal: unable to access repository: Could not resolve host"));
        }
        var service = CreateService(dbContext, executor);

        Assert.True(await service.ProcessNextAsync());
        var retry = await dbContext.AgentBuildJobs.SingleAsync(x => x.Attempt == 2);
        retry.QueuedAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await dbContext.SaveChangesAsync();
        Assert.True(await service.ProcessNextAsync());
        retry = await dbContext.AgentBuildJobs.SingleAsync(x => x.Attempt == 3);
        retry.QueuedAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await dbContext.SaveChangesAsync();
        Assert.True(await service.ProcessNextAsync());

        Assert.Equal(AgentPackageVersionStatus.Failed, package.Status);
        var jobs = await dbContext.AgentBuildJobs.OrderBy(x => x.Attempt).ToListAsync();
        Assert.Equal(3, jobs.Count);
        Assert.All(jobs, job => Assert.Equal(AgentBuildStatus.Failed, job.Status));
    }

    [Fact]
    public async Task QueueAsync_IsIdempotentWhileBuildIsActiveAndCreatesRetryAfterFailure()
    {
        await using var dbContext = CreateDbContext();
        var (package, job) = await SeedAsync(dbContext);
        var service = CreateService(dbContext, new FakeBuildExecutor());

        var existingId = await service.QueueAsync(package.Id);
        job.TransitionTo(AgentBuildStatus.Failed, DateTimeOffset.UtcNow);
        package.Status = AgentPackageVersionStatus.Failed;
        await dbContext.SaveChangesAsync();
        var retryId = await service.QueueAsync(package.Id);

        Assert.Equal(job.Id, existingId);
        Assert.NotEqual(job.Id, retryId);
        Assert.Equal(2, await dbContext.AgentBuildJobs.CountAsync());
        Assert.Equal(2, (await dbContext.AgentBuildJobs.SingleAsync(x => x.Id == retryId)).Attempt);
    }

    [Fact]
    public async Task ProcessNextAsync_CancelsQueuedJobWhenPackageWasRevoked()
    {
        await using var dbContext = CreateDbContext();
        var (package, job) = await SeedAsync(dbContext);
        package.Status = AgentPackageVersionStatus.Revoked;
        await dbContext.SaveChangesAsync();
        var executor = new FakeBuildExecutor();
        var service = CreateService(dbContext, executor);

        var processed = await service.ProcessNextAsync();

        Assert.True(processed);
        Assert.Equal(AgentBuildStatus.Cancelled, job.Status);
        Assert.Equal(AgentPackageVersionStatus.Revoked, package.Status);
        Assert.False(executor.CloneCalled);
    }

    [Fact]
    public async Task RecoverInterruptedAsync_RequeuesStrandedSourceBuild()
    {
        await using var dbContext = CreateDbContext();
        var (package, job) = await SeedAsync(dbContext);
        job.StepsJson = AgentBuildStepStore.CreateInitialJson(job.QueuedAt);
        job.TransitionTo(AgentBuildStatus.Cloning, DateTimeOffset.UtcNow);
        await dbContext.SaveChangesAsync();
        var service = CreateService(dbContext, new FakeBuildExecutor());

        var reconciled = await service.RecoverInterruptedAsync();

        Assert.Equal(1, reconciled);
        Assert.Equal(AgentBuildStatus.Cancelled, job.Status);
        var retry = await dbContext.AgentBuildJobs.SingleAsync(x => x.Attempt == 2);
        Assert.Equal(AgentBuildStatus.Queued, retry.Status);
        Assert.False(AgentBuildStepStore.IsPrebuilt(retry));
        Assert.Equal(AgentPackageVersionStatus.Approved, package.Status);
    }

    [Fact]
    public async Task RecoverInterruptedAsync_ResumesStrandedPrebuiltInstallInline()
    {
        await using var dbContext = CreateDbContext();
        var (package, job) = await SeedAsync(dbContext);
        package.ReleaseTag = "v1.11.3";
        package.ReleaseAssetName = "agent-1.11.3-linux-x64.csab";
        package.ReleaseAssetUrl = "https://github.com/example/agent/releases/download/v1.11.3/agent.csab";
        package.ReleaseBundleDigest = "sha256:" + PrebuiltBundleInstallServiceTests.BundleDigest;
        job.StepsJson = AgentBuildStepStore.CreatePrebuiltInitialJson(job.QueuedAt);
        job.TransitionTo(AgentBuildStatus.Cloning, DateTimeOffset.UtcNow);
        job.TransitionTo(AgentBuildStatus.Building, DateTimeOffset.UtcNow);
        await dbContext.SaveChangesAsync();
        dbContext.ChangeTracker.Clear();
        var prebuilt = PrebuiltBundleInstallServiceTests.CreateServiceForRecovery(
            dbContext,
            new PrebuiltBundleInstallServiceTests.BundleHandlerForRecovery(
                PrebuiltBundleInstallServiceTests.BundleBytes,
                Sidecar: null));
        var service = CreateService(dbContext, new FakeBuildExecutor(), prebuilt);

        var reconciled = await service.RecoverInterruptedAsync();

        Assert.Equal(1, reconciled);
        var jobs = await dbContext.AgentBuildJobs.OrderBy(x => x.Attempt).ToListAsync();
        Assert.Equal(2, jobs.Count);
        Assert.Equal(AgentBuildStatus.Cancelled, jobs[0].Status);
        Assert.Equal(AgentBuildStatus.Succeeded, jobs[1].Status);
        Assert.Equal(AgentPackageVersionStatus.Built, (await dbContext.AgentPackageVersions.SingleAsync()).Status);
    }

    [Fact]
    public async Task RecoverInterruptedAsync_FallsBackToSourceBuildWhenPrebuiltResumeFails()
    {
        await using var dbContext = CreateDbContext();
        var (package, job) = await SeedAsync(dbContext);
        package.ReleaseTag = "v1.11.3";
        package.ReleaseAssetName = "agent-1.11.3-linux-x64.csab";
        package.ReleaseAssetUrl = "https://github.com/example/agent/releases/download/v1.11.3/agent.csab";
        job.StepsJson = AgentBuildStepStore.CreatePrebuiltInitialJson(job.QueuedAt);
        job.TransitionTo(AgentBuildStatus.Cloning, DateTimeOffset.UtcNow);
        await dbContext.SaveChangesAsync();
        dbContext.ChangeTracker.Clear();
        // No checksum sidecar and no stored digest: the resume fails closed,
        // so recovery must queue a source build instead of leaving the update stuck.
        var prebuilt = PrebuiltBundleInstallServiceTests.CreateServiceForRecovery(
            dbContext,
            new PrebuiltBundleInstallServiceTests.BundleHandlerForRecovery(
                PrebuiltBundleInstallServiceTests.BundleBytes,
                Sidecar: null));
        var service = CreateService(dbContext, new FakeBuildExecutor(), prebuilt);

        var reconciled = await service.RecoverInterruptedAsync();

        Assert.Equal(1, reconciled);
        var jobs = await dbContext.AgentBuildJobs.OrderBy(x => x.Attempt).ToListAsync();
        Assert.Equal(3, jobs.Count);
        Assert.Equal(AgentBuildStatus.Cancelled, jobs[0].Status);
        Assert.Equal(AgentBuildStatus.Failed, jobs[1].Status);
        Assert.Equal(AgentBuildStatus.Queued, jobs[2].Status);
        Assert.False(AgentBuildStepStore.IsPrebuilt(jobs[2]));
    }

    [Fact]
    public async Task RecoverInterruptedAsync_SkipsPackagesThatAlreadyBuilt()
    {
        await using var dbContext = CreateDbContext();
        var (package, job) = await SeedAsync(dbContext);
        package.Status = AgentPackageVersionStatus.Built;
        package.PackageDigest = "sha256:" + new string('b', 64);
        package.ArtifactSignature = "signature";
        job.StepsJson = AgentBuildStepStore.CreateInitialJson(job.QueuedAt);
        job.TransitionTo(AgentBuildStatus.Cloning, DateTimeOffset.UtcNow);
        job.TransitionTo(AgentBuildStatus.Building, DateTimeOffset.UtcNow);
        await dbContext.SaveChangesAsync();
        var service = CreateService(dbContext, new FakeBuildExecutor());

        var reconciled = await service.RecoverInterruptedAsync();

        Assert.Equal(1, reconciled);
        Assert.Equal(AgentBuildStatus.Cancelled, job.Status);
        Assert.Single(await dbContext.AgentBuildJobs.ToListAsync());
    }

    [Fact]
    public async Task QueueAsync_AcceptsPreviewedPackageForPrebuiltFallback()
    {
        await using var dbContext = CreateDbContext();
        var (package, previous) = await SeedAsync(dbContext);
        previous.TransitionTo(AgentBuildStatus.Failed, DateTimeOffset.UtcNow);
        package.Status = AgentPackageVersionStatus.Previewed;
        await dbContext.SaveChangesAsync();
        dbContext.ChangeTracker.Clear();
        var service = CreateService(dbContext, new FakeBuildExecutor());

        var jobId = await service.QueueAsync(package.Id);

        var job = await dbContext.AgentBuildJobs.SingleAsync(x => x.Id == jobId);
        Assert.Equal(AgentBuildStatus.Queued, job.Status);
        Assert.Equal(AgentPackageVersionStatus.Approved, (await dbContext.AgentPackageVersions.SingleAsync()).Status);
    }

    [Fact]
    public async Task RecoverInterruptedAsync_BuiltPackageKeepsApprovedStatus()
    {
        // Regression test: recovery must not flip a Built package back to
        // Approved while cancelling its stranded duplicate job row.
        await using var dbContext = CreateDbContext();
        var (package, job) = await SeedAsync(dbContext);
        package.Status = AgentPackageVersionStatus.Built;
        package.PackageDigest = "sha256:" + new string('b', 64);
        package.ArtifactSignature = "signature";
        job.StepsJson = AgentBuildStepStore.CreateInitialJson(job.QueuedAt);
        job.TransitionTo(AgentBuildStatus.Cloning, DateTimeOffset.UtcNow);
        job.TransitionTo(AgentBuildStatus.Building, DateTimeOffset.UtcNow);
        await dbContext.SaveChangesAsync();
        var service = CreateService(dbContext, new FakeBuildExecutor());

        await service.RecoverInterruptedAsync();

        Assert.Equal(AgentPackageVersionStatus.Built, package.Status);
        Assert.Equal(AgentBuildStatus.Cancelled, job.Status);
    }

    [Fact]
    public async Task RecoverInterruptedAsync_IgnoresTerminalJobs()
    {
        await using var dbContext = CreateDbContext();
        var (_, job) = await SeedAsync(dbContext);
        var service = CreateService(dbContext, new FakeBuildExecutor());

        Assert.Equal(0, await service.RecoverInterruptedAsync());
        Assert.Equal(AgentBuildStatus.Queued, job.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessNextAsync_CompletedBuildUsesLocalConfigurationReadiness(bool validSettings)
    {
        await using var db = CreateDbContext();
        var (package, job) = await SeedAsync(db);
        package.ManifestJson = """
            {"configuration":[{"key":"limit","type":"number","label":"Limit","required":true,"maximum":10}]}
            """;
        var definition = new AgentDefinition
        {
            Id = Guid.NewGuid(), PackageSourceId = package.PackageSourceId, AgentId = package.AgentId,
            PackageVersionId = package.Id, Status = AgentDefinitionStatus.Building,
            Configuration = new AgentDefinitionConfiguration
            {
                Id = Guid.NewGuid(), SchemaVersion = "1", Revision = 1,
                SettingsJson = validSettings ? "{\"limit\":5}" : "{\"limit\":50}"
            }
        };
        db.Add(definition);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        Assert.True(await CreateService(db, new FakeBuildExecutor { ArtifactSignature = "verified-signature" }).ProcessNextAsync());

        var saved = await db.AgentDefinitions.SingleAsync();
        Assert.Equal(validSettings ? AgentDefinitionStatus.Available : AgentDefinitionStatus.NeedsConfiguration, saved.Status);
        Assert.Equal(validSettings, saved.IsAvailableForHire);
        Assert.Equal(AgentBuildStatus.Succeeded, (await db.AgentBuildJobs.SingleAsync(x => x.Id == job.Id)).Status);
    }

    private static AgentBuildService CreateService(
        CSweetDbContext dbContext,
        IAgentBuildExecutor executor,
        PrebuiltBundleInstallService? prebuilt = null) =>
        new(dbContext, executor, new TestAuditEventWriter(), NullLogger<AgentBuildService>.Instance,
            prebuiltInstallService: prebuilt);

    private static async Task<(AgentPackageVersion Package, AgentBuildJob Job)> SeedAsync(
        CSweetDbContext dbContext,
        bool keepFailedWorkspace = false)
    {
        var source = new AgentPackageSource
        {
            Id = Guid.NewGuid(),
            RepositoryUrl = "https://github.com/example/agent",
            RepositoryOwner = "example",
            RepositoryName = "agent",
            DefaultBranch = "main",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        var package = new AgentPackageVersion
        {
            Id = Guid.NewGuid(),
            PackageSourceId = source.Id,
            PackageSource = source,
            CommitSha = "0123456789abcdef0123456789abcdef01234567",
            ManifestDigest = new string('a', 64),
            ManifestJson = "{}",
            AgentId = "com.example.agent",
            AgentName = "Example Agent",
            Version = "1.0.0",
            PublisherId = "com.example",
            PublisherName = "Example",
            RuntimeType = "dotnet-project",
            ProjectPath = "src/Agent/Agent.csproj",
            TargetFramework = "net10.0",
            Status = AgentPackageVersionStatus.Approved,
            ImportedAt = DateTimeOffset.UtcNow
        };
        var job = new AgentBuildJob
        {
            Id = Guid.NewGuid(),
            PackageVersionId = package.Id,
            PackageVersion = package,
            Attempt = 1,
            QueuedAt = DateTimeOffset.UtcNow
        };
        dbContext.AgentRuntimeGlobalSettings.Add(new AgentRuntimeGlobalSettings
        {
            Id = Guid.NewGuid(),
            BuildTimeoutSeconds = 60,
            BuildMemoryMb = 1024,
            BuildCpuPercent = 100,
            DefaultWorkloadProcessLimit = 100,
            MaximumRepositorySizeMb = 10,
            MaximumBuildLogMb = 1,
            KeepFailedBuildWorkspaces = keepFailedWorkspace,
            RemoveWorkspacesAfterCompletion = true,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        dbContext.AgentPackageSources.Add(source);
        dbContext.AgentPackageVersions.Add(package);
        dbContext.AgentBuildJobs.Add(job);
        await dbContext.SaveChangesAsync();
        return (package, job);
    }

    private static CSweetDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new CSweetDbContext(options);
    }

    private sealed class FakeBuildExecutor : IAgentBuildExecutor
    {
        public const string Digest = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        public const string PackagePath = "/packages/version/digest";
        public Exception? BuildFailure { get; init; }
        public string? ArtifactSignature { get; init; }
        public Queue<Exception> CloneFailures { get; } = new();
        public bool CleanupCalled { get; private set; }
        public bool CloneCalled { get; private set; }
        public int CloneCalls { get; private set; }
        public string? SourceUrl { get; private set; }

        public Task<AgentBuildWorkspace> CloneAsync(
            AgentBuildExecutionRequest request,
            IAgentBuildProgressReporter progress,
            CancellationToken cancellationToken = default)
        {
            CloneCalled = true;
            SourceUrl = request.RepositoryUrl;
            CloneCalls++;
            if (CloneFailures.TryDequeue(out var failure))
            {
                throw failure;
            }
            return Task.FromResult(new AgentBuildWorkspace("/sources/job", "/packages/.staging/job", "/logs/job.log"));
        }

        public async Task<AgentBuildExecutionResult> BuildAsync(
            AgentBuildExecutionRequest request,
            AgentBuildWorkspace workspace,
            IAgentBuildProgressReporter progress,
            CancellationToken cancellationToken = default)
        {
            await progress.ReportAsync(
                new AgentBuildProgressUpdate(
                    AgentBuildStepKeys.Restore,
                    AgentBuildStepStatuses.InProgress),
                cancellationToken);
            await progress.ReportAsync(
                new AgentBuildProgressUpdate(
                    AgentBuildStepKeys.Restore,
                    AgentBuildStepStatuses.Succeeded),
                cancellationToken);
            await progress.ReportAsync(
                new AgentBuildProgressUpdate(
                    AgentBuildStepKeys.Publish,
                    AgentBuildStepStatuses.InProgress),
                cancellationToken);
            if (BuildFailure is not null)
            {
                throw BuildFailure;
            }
            await progress.ReportAsync(
                new AgentBuildProgressUpdate(
                    AgentBuildStepKeys.Publish,
                    AgentBuildStepStatuses.Succeeded),
                cancellationToken);
            return new AgentBuildExecutionResult(PackagePath, Digest, workspace.LogPath, ArtifactSignature);
        }

        public Task CleanupWorkspaceAsync(
            AgentBuildWorkspace workspace,
            CancellationToken cancellationToken = default)
        {
            CleanupCalled = true;
            return Task.CompletedTask;
        }
    }

    private static class AgentBuildStepStoreForTest
    {
        public static IReadOnlyList<CSweet.Contracts.Agents.AgentBuildStepResponse> Read(string json) =>
            System.Text.Json.JsonSerializer.Deserialize<IReadOnlyList<CSweet.Contracts.Agents.AgentBuildStepResponse>>(
                json,
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) ?? [];
    }
}
