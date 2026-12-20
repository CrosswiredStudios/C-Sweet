using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using CSweet.Api.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class ProjectBuildCatalogTests
{
    private readonly Guid org = Guid.NewGuid(), project = Guid.NewGuid(), repository = Guid.NewGuid();
    private readonly DateTimeOffset now = DateTimeOffset.UtcNow;

    private CSweetDbContext Context()
    {
        var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var team = Guid.NewGuid();
        db.AddRange(
            new TeamRepositoryPolicy { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, RepositoryId = repository },
            new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, WorkstreamId = project },
            new ProjectPipeline { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, RepositoryId = repository,
                Engine = ProjectPipelines.RepositoryEngine, Status = "Active", ApprovedBy = Guid.NewGuid() });
        return db;
    }

    private PipelineRun TaskBuild(CSweetDbContext db, int minute, string? file = null, bool missing = false)
    {
        var time = now.AddMinutes(minute);
        var run = new PipelineRun { Id = Guid.NewGuid(), PipelineId = db.Set<ProjectPipeline>().Local.Single().Id,
            RepositoryId = repository, WorkstreamId = project, CommitSha = Guid.NewGuid().ToString("N"),
            Trigger = "Task", TriggerId = Guid.NewGuid(), CreatedAt = time, Status = "Succeeded", BuildId = Guid.NewGuid() };
        var key = file == null ? run.BuildId!.Value : Guid.NewGuid();
        var hash = Convert.ToHexStringLower(SHA256.HashData(new byte[] { 42 }));
        var output = new ProjectOutput("app", file == null ? "static-site" : "file", file ?? ".");
        var attempt = new ProjectBuildAttempt { Id = run.BuildId!.Value, RunId = run.Id, Status = "Succeeded", CompletedAt = time,
            Declaration = JsonSerializer.Serialize(new ProjectDeclaration(1, [], [output]), JsonSerializerOptions.Web),
            Receipts = JsonSerializer.Serialize(new { downloads = new[] { new { id = "app", key, sha = hash, length = 1 } } }) };
        db.AddRange(run, attempt);
        if (!missing) db.Add(new PipelineSite { BuildId = key, Content = [42], Sha256 = hash });
        return run;
    }

    [Fact]
    public async Task Newest_successful_task_is_playable_before_QA_without_changing_environments()
    {
        await using var db = Context();
        var older = TaskBuild(db, -5);
        var latest = TaskBuild(db, -4);
        TaskBuild(db, -3).Status = "Failed";
        TaskBuild(db, -2).WorkstreamId = Guid.NewGuid();
        TaskBuild(db, -1, missing: true);
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), Status = WorkStageExecutionStatus.Completed, LastOutcomeCode = "passed" };
        var reviewing = new WorkStageExecution { Id = Guid.NewGuid(), Status = WorkStageExecutionStatus.Running };
        db.AddRange(stage, reviewing,
            new QualityReservation { Id = Guid.NewGuid(), RunId = older.Id, WorkstreamId = project, Digest = older.CommitSha,
                StageId = stage.Id, Status = "Released" },
            new QualityReservation { Id = Guid.NewGuid(), RunId = latest.Id, WorkstreamId = project, Digest = latest.CommitSha,
                StageId = reviewing.Id, Status = "Reviewing" });
        await db.SaveChangesAsync();
        var builds = await ProjectBuildCatalog.ReadAsync(db, org, project, default);
        Assert.Collection(builds, first => { Assert.Equal(latest.BuildId, first.BuildId); Assert.Equal("Reviewing", first.QaStatus); },
            second => { Assert.Equal(older.BuildId, second.BuildId); Assert.Equal("Passed", second.QaStatus); });
        Assert.Empty(db.Set<ProjectEnvironments>());
        Assert.False(db.ChangeTracker.HasChanges());
        Assert.Empty(await ProjectBuildCatalog.ReadAsync(db, Guid.NewGuid(), project, default));
        db.TeamRepositoryPolicies.Single().DisabledAt = now;
        await db.SaveChangesAsync();
        Assert.Empty(await ProjectBuildCatalog.ReadAsync(db, org, project, default, availabilityOnly: true));
    }

    [Theory]
    [InlineData("out/client.exe", false, true)]
    [InlineData("out/game.apk", false, true)]
    [InlineData("out/client.exe", true, false)]
    [InlineData("out/report.pdf", false, false)]
    [InlineData("out/assets.zip", false, false)]
    [InlineData("out/log.txt", false, false)]
    public async Task Only_downloadable_software_files_are_offered(string path, bool missing, bool visible)
    {
        await using var db = Context();
        var run = TaskBuild(db, 0, path, missing);
        await db.SaveChangesAsync();
        var builds = await ProjectBuildCatalog.ReadAsync(db, org, project, default);
        if (!visible) { Assert.Empty(builds); return; }
        var build = Assert.Single(builds);
        Assert.Equal(run.BuildId, build.BuildId);
        Assert.Equal("Binary", build.Kind);
        Assert.Equal(path, build.FileName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PortfolioIncludesOnlyTheLiveInstanceOfTheExactWebBuild(bool repositoryPipeline)
    {
        await using var db = Context();
        var build = repositoryPipeline ? TaskBuild(db, 0).BuildId!.Value : Guid.NewGuid();
        if (!repositoryPipeline)
        {
            db.DeliveryBuilds.Add(new() { Id = build, OrganizationId = org, WorkstreamId = project,
                RepositoryId = repository, Status = "Succeeded", UpdatedAt = now });
            db.Add(new PipelineSite { BuildId = build, Content = [42], Sha256 = "digest" });
        }
        db.PreviewSessions.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
            BuildId = build, Status = "Ready", AccessReference = "https://example.org/current", ExpiresAt = now.AddMinutes(5) });
        db.PreviewSessions.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
            BuildId = Guid.NewGuid(), Status = "Ready", AccessReference = "https://example.org/other", ExpiresAt = now.AddMinutes(5) });
        await db.SaveChangesAsync();
        var current = Assert.Single(await ProjectBuildCatalog.ReadAsync(db, org, project, default, latestOnly: true));
        Assert.Equal("Web", current.Kind);
        Assert.Equal("https://example.org/current", current.Url);
        db.PreviewSessions.Single(s => s.BuildId == build).ExpiresAt = now.AddMinutes(-1);
        await db.SaveChangesAsync();
        var fallback = Assert.Single(await ProjectBuildCatalog.ReadAsync(db, org, project, default, latestOnly: true));
        Assert.Equal(build, fallback.BuildId);
        Assert.Null(fallback.Url);
    }

    [Theory]
    [InlineData("https://example.org/demo", 2, "Succeeded", true)]
    [InlineData("https://example.org/demo", -2, "Succeeded", false)]
    [InlineData("https://example.org/demo", 2, "Failed", false)]
    [InlineData("javascript:alert(1)", 2, "Succeeded", false)]
    [InlineData("https://name@example.org", 2, "Succeeded", false)]
    public async Task Only_live_build_URLs_are_offered(string url, int minutes, string status, bool playable)
    {
        await using var db = Context();
        var id = Guid.NewGuid();
        db.DeliveryBuilds.Add(new() { Id = id, OrganizationId = org, WorkstreamId = project, Status = status, UpdatedAt = now });
        db.PreviewSessions.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, BuildId = id,
            Status = "Ready", AccessReference = url, ExpiresAt = now.AddMinutes(minutes) });
        await db.SaveChangesAsync();
        var builds = await ProjectBuildCatalog.ReadAsync(db, org, project, default);
        if (!playable) { Assert.Empty(builds); return; }
        Assert.Equal(url, Assert.Single(builds).Url);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Binary_download_preserves_the_verified_path_and_does_not_execute_it(bool repositoryPipeline)
    {
        await using var db = Context();
        const string path = "dist/client.exe";
        var user = Guid.NewGuid();
        db.CoreOrganizationUsers.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, ApplicationUserId = user,
            IsActive = true, PermissionLevel = OrganizationPermissionLevel.Owner });
        db.Workstreams.Add(new() { Id = project, OrganizationId = org, Name = "Example", Status = WorkstreamStatus.Active });
        using var archive = new MemoryStream();
        if (repositoryPipeline) TaskBuild(db, 0, path);
        else
        {
            using var writer = new TarWriter(archive, leaveOpen: true);
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "payload/output/" + path) { DataStream = new MemoryStream([42]) });
            var id = Guid.NewGuid();
            var hash = Convert.ToHexStringLower(SHA256.HashData(new byte[] { 42 }));
            db.DeliveryBuilds.Add(new() { Id = id, OrganizationId = org, WorkstreamId = project, RepositoryId = repository,
                Status = "Succeeded", UpdatedAt = now, OutputsJson = JsonSerializer.Serialize(new[]
                    { new BuildOutputManifestEntry(path, hash, 1, "application/octet-stream", "package") }) });
            db.ExecutionWorkloadAssignments.Add(new() { Id = Guid.NewGuid(), DeliveryBuildId = id,
                WorkloadKind = ExecutionWorkloadKind.ToolchainBuild, ResultArtifactDigest = "test-archive" });
        }
        await db.SaveChangesAsync();
        var build = Assert.Single(await ProjectBuildCatalog.ReadAsync(db, org, project, default));
        Assert.Equal("Binary", build.Kind);
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services, User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test")) };
        http.Request.Method = "GET";
        http.Request.QueryString = new("?outputs=true&paths=true");
        var result = await GameDemoPackage.DownloadAsync(org, project, build.BuildId, http, db,
            new LocalWebPreviewWorkerTests.Store(archive.ToArray()), default);
        using var buffer = new MemoryStream();
        http.Response.Body = buffer;
        await result.ExecuteAsync(http);
        buffer.Position = 0;
        using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);
        var entry = Assert.Single(zip.Entries);
        Assert.Equal(path, entry.FullName);
        using var stream = entry.Open();
        Assert.Equal(42, stream.ReadByte());
    }

    [Fact]
    public async Task Catalog_rechecks_active_access_when_opened()
    {
        await using var db = Context();
        var user = Guid.NewGuid();
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test")) };
        var actor = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, ApplicationUserId = user,
            IsActive = true, PermissionLevel = OrganizationPermissionLevel.Owner };
        db.CoreOrganizationUsers.Add(actor);
        db.Workstreams.Add(new() { Id = project, OrganizationId = org, Name = "Example", Status = WorkstreamStatus.Active });
        TaskBuild(db, 0);
        await db.SaveChangesAsync();
        var result = await GameDemoPackage.ListAsync(org, project, http, db, default);
        Assert.Single(Assert.IsAssignableFrom<IValueHttpResult<IReadOnlyList<CSweet.Contracts.Core.ProjectPlayableBuild>>>(result).Value!);
        actor.IsActive = false;
        await db.SaveChangesAsync();
        Assert.IsType<ForbidHttpResult>(await GameDemoPackage.ListAsync(org, project, http, db, default));
    }
}
