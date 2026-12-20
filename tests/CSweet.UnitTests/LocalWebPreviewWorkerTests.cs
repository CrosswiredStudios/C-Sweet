using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Api.Core;
using CSweet.Application.Setup;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.Office.Contracts.Workloads;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Http;

namespace CSweet.UnitTests;

public sealed class LocalWebPreviewWorkerTests
{
    [Theory]
    [InlineData("available", 200)]
    [InlineData("old invitation", 200)]
    [InlineData("wrong project", 404)]
    [InlineData("membership revoked", 403)]
    [InlineData("corrupt package", 409)]
    public async Task Private_demo_download_verifies_the_exact_immutable_package(string scenario, int status)
    {
        const string game = """
            <button id="tile">Move tile</button><output id="position">0</output>
            <script>tile.onclick = () => position.textContent = Number(position.textContent) + 1;
            if (location.search === '?check') tile.click();</script>
            """;
        var bytes = Encoding.UTF8.GetBytes(game);
        using var archive = new MemoryStream();
        using (var tar = new TarWriter(archive, leaveOpen: true))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "payload/output/index.html") { DataStream = new MemoryStream(bytes) });
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "provenance.json") { DataStream = new MemoryStream([1]) });
        }
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid(); var project = Guid.NewGuid(); var user = Guid.NewGuid(); var build = Guid.NewGuid();
        db.CoreOrganizationUsers.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, ApplicationUserId = user,
            IsActive = scenario != "membership revoked", EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Owner });
        db.Workstreams.Add(new() { Id = project, OrganizationId = org, Name = "Tile game", Status = WorkstreamStatus.Active });
        var digest = scenario == "corrupt package" ? new string('f', 64) : Convert.ToHexStringLower(SHA256.HashData(bytes));
        db.DeliveryBuilds.Add(new() { Id = build, OrganizationId = org, WorkstreamId = project, Status = "Succeeded",
            OutputsJson = JsonSerializer.Serialize(new[] { new BuildOutputManifestEntry("index.html", digest, bytes.Length, "text/html", "web") }) });
        db.ExecutionWorkloadAssignments.Add(new() { Id = Guid.NewGuid(), DeliveryBuildId = build,
            WorkloadKind = ExecutionWorkloadKind.ToolchainBuild, ResultArtifactDigest = "game-archive" });
        if (scenario == "old invitation")
        {
            db.PreviewSessions.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, BuildId = build,
                Mode = "web-static", Status = "Expired", ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1) });
            db.DeliveryBuilds.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, Status = "Succeeded" });
        }
        await db.SaveChangesAsync();
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services, User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test")) };
        http.Request.Method = "GET";
        var result = await GameDemoPackage.DownloadAsync(org, scenario == "wrong project" ? Guid.NewGuid() : project, build,
            http, db, new Store(archive.ToArray()), default);
        if (status == 403) { Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.ForbidHttpResult>(result); return; }
        if (status != 200) { Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode); return; }
        using var output = new MemoryStream();
        http.Response.Body = output;
        await result.ExecuteAsync(http);
        Assert.Contains($"demo-{build:N}.zip", http.Response.Headers.ContentDisposition.ToString());
        output.Position = 0;
        using var zip = new ZipArchive(output);
        var entry = Assert.Single(zip.Entries);
        Assert.Equal("index.html", entry.FullName);
        using var reader = new StreamReader(entry.Open());
        var html = await reader.ReadToEndAsync();
        Assert.Equal(game, html);
        if (scenario != "available" || Environment.GetEnvironmentVariable("CSWEET_DEMO_TEST_BROWSER") is not { Length: > 0 } browser) return;
        await using var server = await LocalWebPreviewServer.StartAsync(new WebPreviewBundle(new Dictionary<string, WebPreviewFile> {
            [entry.FullName] = new(Encoding.UTF8.GetBytes(html), "text/html") }), DateTimeOffset.UtcNow.AddMinutes(2), TimeProvider.System, default);
        var profile = Directory.CreateTempSubdirectory("csweet-demo-browser-");
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(browser) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            foreach (var arg in new[] { "--headless", "--disable-gpu", "--no-first-run", "--user-data-dir=" + profile.FullName,
                "--dump-dom", server.AccessReference + "?check" }) start.ArgumentList.Add(arg);
            using var process = System.Diagnostics.Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            try
            {
                var dom = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                Assert.Contains("<output id=\"position\">1</output>", dom);
            }
            finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        }
        finally { try { profile.Delete(recursive: true); } catch (IOException) { } }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingPreviewBecomesARealHttpLinkOrFailsForUnverifiedOutput(bool corrupt)
    {
        var clock = new PreviewClock();
        var bytes = Encoding.UTF8.GetBytes("<html><canvas>Playable build</canvas></html>");
        using var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, leaveOpen: true))
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "payload/output/index.html") { DataStream = new MemoryStream(bytes) });
        var services = new ServiceCollection();
        var database = Guid.NewGuid().ToString("N");
        services.AddDbContext<CSweetDbContext>(options => options.UseInMemoryDatabase(database));
        services.AddSingleton<IAgentArtifactStore>(new Store(archive.ToArray()));
        using var provider = services.BuildServiceProvider();
        var organization = Guid.NewGuid();
        var stream = Guid.NewGuid();
        var build = Guid.NewGuid();
        var preview = Guid.NewGuid();
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            db.DeliveryBuilds.Add(new() { Id = build, OrganizationId = organization, WorkstreamId = stream, Status = "Succeeded",
                OutputsJson = JsonSerializer.Serialize(new[] { new BuildOutputManifestEntry("index.html",
                    corrupt ? new string('0',64) : Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length, "text/html", "web-file") }) });
            db.ExecutionWorkloadAssignments.Add(new() { Id = Guid.NewGuid(), DeliveryBuildId = build,
                WorkloadKind = ExecutionWorkloadKind.ToolchainBuild, ResultArtifactDigest = "bundle" });
            db.PreviewSessions.Add(new() { Id = preview, OrganizationId = organization, WorkstreamId = stream, BuildId = build,
                Mode = "web-static", Status = "Requested", ExpiresAt = clock.Now.AddMinutes(5) });
            await db.SaveChangesAsync();
        }
        using var worker = new LocalWebPreviewWorker(provider.GetRequiredService<IServiceScopeFactory>(), clock,
            NullLogger<LocalWebPreviewWorker>.Instance);
        try
        {
            await worker.ReconcileAsync(CancellationToken.None);
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            var record = await db.PreviewSessions.AsNoTracking().SingleAsync();
            Assert.Equal(corrupt ? "Failed" : "Ready", record.Status);
            if (corrupt) Assert.Null(record.AccessReference);
            else
            {
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
                Assert.Equal(bytes, await client.GetByteArrayAsync(record.AccessReference));
                await worker.ReconcileAsync(CancellationToken.None);
                Assert.Equal(record.AccessReference, (await db.PreviewSessions.AsNoTracking().SingleAsync()).AccessReference);
            }
        }
        finally
        {
            clock.Now = clock.Now.AddMinutes(6);
            await worker.ReconcileAsync(CancellationToken.None);
        }
        using var finalScope = provider.CreateScope();
        var final = await finalScope.ServiceProvider.GetRequiredService<CSweetDbContext>().PreviewSessions.SingleAsync();
        Assert.Null(final.AccessReference);
        Assert.Equal(corrupt ? "Failed" : "Expired", final.Status);
    }

    internal sealed class Store(byte[] bytes) : IAgentArtifactStore
    {
        public Task<bool> ExistsAsync(string digest, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<Stream> OpenReadAsync(string digest, CancellationToken cancellationToken = default) => Task.FromResult<Stream>(new MemoryStream(bytes));
        public Task<AgentArtifactReference> ImportAsync(Stream content, ArtifactImportDescriptor descriptor, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class PreviewClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
