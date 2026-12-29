using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.Core;
using CSweet.Contracts.Compute;
using CSweet.UI.Services;
using CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class AttentionNotificationCardTests
{
    [Fact]
    public void Library_decision_replaces_only_the_matching_download_prompt()
    {
        var operation = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var request = new ComputeResourceStatus(Guid.NewGuid(), "Reviewer", "Project", "Busy", "Running",
            "linux", 2, 2048, 20480, now, now.AddHours(1), null)
        {
            RecoverableLockfileSha256 = new string('a', 64),
            LatestOperation = new(operation, "restore", "Blocked", 0, now, "dispatch-authority-denied")
        };
        var item = CSweet.Infrastructure.Compute.ComputeSoftware.Package(ComputeNodeDependencyTests.Dependencies().Packages.Single());
        var software = new OverviewSoftwareRequest(new(Guid.NewGuid(), 1), item, "Reviewer", operation, "Restore", null, null, false);
        var issue = Group() with { SoftwareReview = new(1, [software]) };
        var other = request with { Id = Guid.NewGuid(), LatestOperation = request.LatestOperation with { Id = Guid.NewGuid() } };
        var cards = AttentionQueue.Build([issue], [], 0, null, [request, other], [], [], []);
        Assert.Single(cards.OfType<AttentionEntry.Issue>());
        Assert.Equal(other, Assert.Single(cards.OfType<AttentionEntry.Compute>()).Item);
        Assert.Single(AttentionQueue.Build([], [], 0, null, [request], [], [], []));
    }

    [Theory]
    [InlineData("Approved", false)]
    [InlineData("Once", false)]
    [InlineData("Declined", false)]
    [InlineData("Alternatives", false)]
    [InlineData("Approved", true)]
    public async Task SoftwareOverview_uses_displayed_identity_and_revision_once(string action, bool stale)
    {
        var project = Guid.NewGuid();
        var handler = new SoftwareHandler(project, stale);
        var hash = new string('a', 64);
        var image = new SoftwareItem("tool", "office-linux-" + hash[..48], "sha256:" + hash,
            "image:sha256:" + hash, hash, "Run project software on this image");
        var item = new OverviewSoftwareRequest(new(Guid.NewGuid(), 7), image, "Victor Lin", Guid.NewGuid(),
            "Create a project environment", null, false, true, ForTesting: true);
        await using var fixture = new Fixture(handler);
        var html = await fixture.RenderAsync(Group() with { Key = $"pipeline:{project:N}", IssueId = null,
            WorkstreamId = project, ProjectName = "Neon Breakout", Title = "Can Victor Lin use a C-Sweet computer to test Neon Breakout?",
            SoftwareReview = new(1, [item]) });
        foreach (var expected in new[] { "Victor Lin", image.Purpose, image.Source, image.Name, "Create a project environment",
            "Allow once", "Allow for this project", "Decline", "Ask for another option", "Add a note",
            "The team needs a computer to check that the project works", "C-Sweet checks this computer automatically", "Technical details" })
            Assert.Contains(expected, html);
        Assert.DoesNotContain("An administrator", html);
        var main = html[..html.IndexOf("<details", StringComparison.Ordinal)];
        Assert.DoesNotContain("Linux", main);
        Assert.DoesNotContain(image.Name, main);
        Assert.DoesNotContain("sha256", main);
        Assert.DoesNotContain("inventory", main);
        Assert.DoesNotContain("Select all", html);
        Assert.Empty(handler.Posts);
        if (Environment.GetEnvironmentVariable("CSWEET_UI_PREVIEW_DIRECTORY") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "software-fragment.html"), html);
        }
        var result = await fixture.DecideSoftwareAsync(action);
        var decision = Assert.Single(handler.Posts);
        Assert.Equal(item.Choice, Assert.Single(decision.Items));
        Assert.Equal(action, decision.Action);
        Assert.False(string.IsNullOrWhiteSpace(decision.Reason));
        Assert.Equal(1, fixture.Refreshes);
        Assert.Contains(stale ? "The request changed" : "Your choice was saved", result);
        Assert.DoesNotContain("data-software=", result);
    }

    [Fact]
    public async Task SoftwareOverview_only_offers_once_for_an_operation_and_never_preselects_a_batch()
    {
        var project = Guid.NewGuid();
        var handler = new SoftwareHandler(project, false);
        var library = new SoftwareItem("library", "example", "2.4.0", "https://example.org/package.tgz",
            new string('a', 64), "Compile the project", "node_modules/example");
        var item = new OverviewSoftwareRequest(new(Guid.NewGuid(), 1), library, "Build engineer", null,
            null, "Please review the requested dependency", null, false);
        await using var fixture = new Fixture(handler);
        var html = await fixture.RenderAsync(Group() with { WorkstreamId = project, IssueId = null,
            SoftwareReview = new(2, [item, item with { Choice = new(Guid.NewGuid(), 2) }]) });
        foreach (var expected in new[] { "example", "2.4.0", library.Source, library.Integrity, library.DependencyPath!,
            item.ReviewNote!, "0 selected", "Select all", "Allow for this project" })
            Assert.Contains(expected, html);
        Assert.DoesNotContain("Allow once", html);
        Assert.DoesNotContain("Image inventory", html);
        Assert.Empty(handler.Posts);
    }

    [Fact]
    public async Task Select_all_submits_the_entire_visible_restore_once_and_no_other_requests()
    {
        var project = Guid.NewGuid();
        var handler = new SoftwareHandler(project, false);
        var operation = Guid.NewGuid();
        var items = Enumerable.Range(1, 64).Select(i => new OverviewSoftwareRequest(new(Guid.NewGuid(), i),
            new("library", $"lib-{i}", "1.0.0", $"https://example.org/{i}.tgz", new string('a', 64), "Project build"),
            "Reviewer", operation, "Restore", null, null, false, ForTesting: true)).ToArray();
        await using var fixture = new Fixture(handler);
        var html = await fixture.RenderAsync(Group() with { WorkstreamId = project, IssueId = null,
            SoftwareReview = new(66, items) });
        Assert.Contains("Select all 64 shown", html);
        Assert.Contains("0 selected", html);
        Assert.Contains("lib-64", html);
        Assert.Contains("Download access", html);
        Assert.Empty(handler.Posts);
        await fixture.SelectAllSoftwareAsync();
        await fixture.DecideSoftwareAsync("Approved");
        var post = Assert.Single(handler.Posts);
        Assert.Equal(64, post.Items.Length);
        Assert.True(items.Select(i => i.Choice).ToHashSet().SetEquals(post.Items));
        Assert.Equal(1, fixture.Refreshes);
    }

    private sealed class SoftwareHandler(Guid project, bool stale) : HttpMessageHandler
    {
        public List<SoftwareDecision> Posts { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal($"/api/core/organizations/{Organization}/workstreams/{project}/pipeline/software/decide", request.RequestUri!.AbsolutePath);
            Posts.Add((await request.Content!.ReadFromJsonAsync<SoftwareDecision>(token))!);
            return new(stale ? HttpStatusCode.Conflict : HttpStatusCode.NoContent);
        }
    }
}
