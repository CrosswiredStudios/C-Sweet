using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using CSweet.Contracts.Core;
using CSweet.UI.Pages;

namespace CSweet.UnitTests;

public sealed partial class ProjectsWorkspaceTests
{
    [Theory]
    [InlineData("overview", true, true)]
    [InlineData("work", true, false)]
    [InlineData("overview", false, false)]
    [InlineData("work", false, false)]
    [InlineData("documents", true, false)]
    [InlineData("delivery", true, false)]
    public async Task Play_fallback_is_only_offered_in_overview_delivery_for_runnable_projects(string tab, bool playable, bool shown)
    {
        var api = new Api { HasPlayableBuild = playable };
        var html = await Render(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId, ["Tab"] = tab });
        Assert.Equal(shown, html.Contains("Play Latest Build"));
        Assert.DoesNotContain("/play", html.Split("</header>")[0]);
        if (shown) Assert.Contains($"class=\"deliverable\" href=\"/organizations/{api.OrganizationId}/projects/{api.ProjectId}/play\"", html);
        Assert.Equal(shown, html.Contains($"/organizations/{api.OrganizationId}/projects/{api.ProjectId}/play"));
        Assert.DoesNotContain(api.Paths, path => path.Contains("/demos"));
    }

    [Theory]
    [InlineData("Web", "valid", "Isolated build preview")]
    [InlineData("Web", "missing", "could not be verified")]
    [InlineData("Web", "mismatch", "could not be verified")]
    [InlineData("Web", "revoked", "need current project access")]
    [InlineData("Binary", "valid", "package?outputs=true")]
    [InlineData("Url", "valid", "Open running build")]
    public async Task Player_loads_only_the_selected_package_and_requires_an_exact_digest(string kind, string digest, string expected)
    {
        var api = new BuildApi(kind, digest);
        var html = await Render<GameDemo>(api, new() { ["OrganizationId"] = Guid.NewGuid(), ["ProjectId"] = Guid.NewGuid() });
        Assert.Contains(expected, html);
        Assert.Contains("QA in progress", html);
        Assert.Contains("older-commit", html);
        Assert.Equal(kind == "Web" ? 1 : 0, api.Requests);
        if (kind != "Web" || digest != "valid")
        {
            Assert.DoesNotContain("<iframe", html);
            return;
        }
        Assert.Contains("sandbox=\"allow-scripts\"", html);
        Assert.DoesNotContain("allow-same-origin", html);
        Assert.Contains("Fullscreen", html);
        if (Environment.GetEnvironmentVariable("CSWEET_DEMO_TEST_BROWSER") is { Length: > 0 } browser)
            await VerifyInBrowserAsync(browser, html);
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("mismatch")]
    [InlineData("revoked")]
    public async Task PortfolioPlayerStartsThePinnedBuildWithoutAnIntermediateScreen(string digest)
    {
        var api = new BuildApi("Web", digest);
        var org = Guid.NewGuid();
        var project = Guid.NewGuid();
        var html = await Render<ProjectBuildPlayer>(api, new()
        {
            ["OrganizationId"] = org, ["ProjectId"] = project, ["BuildId"] = api.LatestId
        });
        Assert.Equal(1, api.Requests);
        Assert.Equal(0, api.CatalogRequests);
        Assert.DoesNotContain("Open browser preview", html);
        Assert.DoesNotContain("Download", html);
        Assert.DoesNotContain("<select", html);
        if (digest != "valid")
        {
            Assert.DoesNotContain("<iframe", html);
            Assert.Contains($"href=\"/organizations/{org}/projects/{project}?tab=delivery\"", html);
            return;
        }
        Assert.Contains("sandbox=\"allow-scripts\"", html);
        Assert.DoesNotContain("allow-same-origin", html);
        Assert.Contains("srcdoc=", html);
        if (Environment.GetEnvironmentVariable("CSWEET_DEMO_TEST_BROWSER") is { Length: > 0 } browser)
            await VerifyInBrowserAsync(browser, html);
    }

    private sealed class BuildApi(string kind, string digest) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public int CatalogRequests { get; private set; }
        public Guid LatestId { get; } = Guid.NewGuid();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.RequestUri!.AbsolutePath.EndsWith("/demos"))
            {
                CatalogRequests++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new[]
                {
                    new ProjectPlayableBuild(LatestId, "new-commit", DateTimeOffset.UtcNow, kind, "Reviewing",
                        kind == "Url" ? "https://example.org/demo" : null, kind == "Binary" ? "game.exe" : null),
                    new ProjectPlayableBuild(Guid.NewGuid(), "older-commit", DateTimeOffset.UtcNow.AddDays(-1), "Web", "Passed")
                }) });
            }
            Assert.EndsWith($"/demos/{LatestId}/package?preview=1", request.RequestUri.PathAndQuery);
            Requests++;
            if (digest == "revoked") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var page = new StreamWriter(zip.CreateEntry("index.html").Open()))
                    page.Write("""<link rel="stylesheet" href="styles.css"><script type="module" src="main.js"></script><canvas></canvas>""");
                using (var css = new StreamWriter(zip.CreateEntry("styles.css").Open()))
                    css.Write("canvas { width: 317px; }");
                using (var module = new StreamWriter(zip.CreateEntry("main.js").Open()))
                    module.Write("""
                        const canvas = document.querySelector('canvas');
                        if (canvas.getContext('2d') && getComputedStyle(canvas).width === '317px')
                            parent.postMessage('booted', '*');
                        """);
            }
            var bytes = buffer.ToArray();
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            var hash = digest == "valid" ? Convert.ToHexStringLower(SHA256.HashData(bytes)) : new string('0', 64);
            if (digest != "missing") response.Headers.ETag = new($"\"{hash}\"");
            return Task.FromResult(response);
        }
    }

    private static async Task VerifyInBrowserAsync(string browser, string html)
    {
        var profile = Directory.CreateTempSubdirectory("csweet-player-test-");
        try
        {
            var file = Path.Combine(profile.FullName, "index.html");
            await File.WriteAllTextAsync(file, """
                <!doctype html><body><script>
                addEventListener('message', e => {
                  if (e.origin === 'null' && e.data === 'booted') document.body.dataset.ready = 'yes';
                });
                </script>
                """ + html);
            var start = new ProcessStartInfo(browser) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            foreach (var arg in new[] { "--headless", "--disable-gpu", "--no-first-run", "--user-data-dir=" + profile.FullName,
                "--virtual-time-budget=3000", "--dump-dom", new Uri(file).AbsoluteUri }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            try
            {
                var dom = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                Assert.Contains("data-ready=\"yes\"", dom);
            }
            finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        }
        finally { try { profile.Delete(recursive: true); } catch (IOException) { } }
    }
}
