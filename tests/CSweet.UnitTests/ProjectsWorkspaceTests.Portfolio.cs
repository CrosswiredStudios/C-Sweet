using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.Core;
using CSweet.Contracts.WorkManagement;
using CSweet.UI.Components;
using CSweet.UI.Components.Projects;
using CSweet.UI.Pages;

namespace CSweet.UnitTests;

public sealed partial class ProjectsWorkspaceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BetweenSprintsUsesOnlyMatchingProjectBoardAndTicketActivity(bool available)
    {
        var now = DateTimeOffset.UtcNow;
        var work = new ProjectBoardActivity(Guid.NewGuid(), Guid.NewGuid(), "Check the build", "Running", "Reviewer", null, now);
        var api = new Api { Transition = new(null, null, work) };
        if (available)
        {
            var match = new CurrentActivityItem("queue", work.Id, work.BoardId, null, null, 0, Guid.NewGuid(),
                "Reviewer", work.Title, null, "Project", "Neon Bash", "Waiting", "Starting runtime",
                now, null, null, null, null, false, [], ProjectId: api.ProjectId) { WaitKind = ActivityWaitKind.AgentQueue };
            var unrelated = match with { CurrentAction = "Unrelated activity" };
            api.CurrentActivities.AddRange([unrelated with { Key = "other-project", ProjectId = Guid.NewGuid() },
                unrelated with { Key = "other-board", BoardId = Guid.NewGuid() },
                unrelated with { Key = "other-ticket", WorkItemId = Guid.NewGuid() }, match]);
        }
        var html = await Render(api, new() { ["OrganizationId"] = api.OrganizationId });
        Assert.Single(api.Paths, p => p.EndsWith("/dashboard/activity"));
        Assert.Contains(work.Title, html);
        Assert.Contains(available ? "Queued" : "In progress", html);
        Assert.Equal(available, html.Contains("Starting runtime"));
        Assert.DoesNotContain("Unrelated activity", html);
        Assert.Contains("Not planned yet", html);
    }

    [Fact]
    public async Task BlockedTicketRemainsReachableAlongsideActivityAndAppearsOnlyOnceWhenIdle()
    {
        var api = new Api();
        var now = DateTimeOffset.UtcNow;
        var blocked = new ProjectBoardActivity(Guid.NewGuid(), Guid.NewGuid(), "Publish the release",
            "Blocked", "Robin", "Needs <review>", now) { Identifier = "WEB-31",
                Correction = new("Morgan", "Draft", [new(Guid.NewGuid(), "WEB-32", "Ready", null)]) };
        var running = new ProjectBoardActivity(Guid.NewGuid(), Guid.NewGuid(), "Review changes",
            "Running", "Chris", null, now);
        var href = $"/organizations/{api.OrganizationId}/projects/{api.ProjectId}";
        var ticketLink = $"{href}?tab=work&amp;board={blocked.BoardId}&amp;item={blocked.Id}";
        var project = new ProjectPortfolioItem(api.ProjectId, "Release", "", "Active", "Development",
            null, null, api.ManagerId, null, null, null, 1, now, 1, 2, 2, 0, 0, null)
        {
            BlockedItems = 1, Blocker = blocked, BetweenSprints = new(null, null, running)
        };
        Task<string> Card(ProjectPortfolioItem item) => Render<ProjectPortfolioCard>(api,
            new() { ["OrganizationId"] = api.OrganizationId, ["Project"] = item });
        var html = await Card(project);
        foreach (var text in new[] { "WEB-31", blocked.Title, "Robin", "Needs &lt;review&gt;", ticketLink,
            running.Title, "Chris", "Not planned yet", "Morgan", "WEB-32", "Unassigned",
            "activate the plan before work can start" }) Assert.Contains(text, html);
        Assert.Contains($"class=\"badge blocked\" href=\"{ticketLink}\"", html);
        var idle = await Card(project with { BetweenSprints = new(null, null, blocked) });
        Assert.Equal(2, idle.Split(blocked.Title).Length);
        Assert.Contains("No active sprint", idle);
        Assert.DoesNotContain("No tickets in progress", idle);
        var inspection = new ProjectInspectionResponse(Resource(), new(2, 1, 0, 0, 0, 0, 0, false),
            [], [], [], [], [], [], [], now) { Blocker = blocked };
        var overview = await Render<ProjectOverview>(api, new() { ["Project"] = inspection, ["ProjectHref"] = href });
        Assert.Contains(ticketLink, overview);
        Assert.Contains("Needs &lt;review&gt;", overview);
    }

    [Fact]
    public async Task BetweenSprintsSeparatesPlannedScopeFromTheCurrentWaitAndOwnerReview()
    {
        var api = new Api();
        var now = DateTimeOffset.UtcNow;
        var board = Guid.NewGuid();
        var last = new ProjectCompletedSprint(Guid.NewGuid(), board, "Production Sprint 2", now.AddMinutes(-15));
        var next = new ProjectPlannedSprint(Guid.NewGuid(), board, "Production Sprint 3", 0);
        var activity = new ProjectBoardActivity(Guid.NewGuid(), board,
            "Increment: Technical Feasibility and Vertical Slice Core Loop — acceptance",
            "WaitingForApproval", "Victor Lin", "Waiting for the project test workspace to start.", now);
        var project = new ProjectPortfolioItem(api.ProjectId, "Neon Breakout", "Ship a prototype.", "Active", "Concept",
            null, null, api.ManagerId, null, null, null, 1, now, 1, 1, 9, 10, 0, "Succeeded")
        {
            AccountableManagerName = "Gabriel Reyes", BlockedItems = 1,
            Usage = new(80, 62439935, 0, 1, 0, 0, 0),
            Members = [new(api.ManagerId, "Gabriel Reyes", "Producer"), new(Guid.NewGuid(), "Victor Lin", "Engineer")],
            LatestBuild = new(Guid.NewGuid(), "ca4a4ef7", now, "Web", "Unknown"),
            BetweenSprints = new(last, next, activity), SoftwareReview = new(1, "Victor Lin", true)
        };
        Task<string> Card(ProjectPortfolioItem item) => Render<ProjectPortfolioCard>(api,
            new() { ["OrganizationId"] = api.OrganizationId, ["Project"] = item });
        var html = await Card(project);
        foreach (var text in new[] { last.Name, next.Name, "Planned", "No tickets yet", "Waiting", "Victor Lin",
            activity.Reason!, "1 pending software approval", "Compute blocked", "10 pending gates", "9 open work",
            $"board={board}&amp;item={activity.Id}", $"sprint={next.Id}", $"sprint={last.Id}", "?tab=delivery&amp;review=software" })
            Assert.Contains(text, html);
        Assert.DoesNotContain("No active sprint", html);
        Assert.DoesNotContain("Sprint usage", html);
        if (Environment.GetEnvironmentVariable("CSWEET_TRANSITION_PREVIEW") is string path) await File.WriteAllTextAsync(path, html);

        var quiet = await Card(project with { BetweenSprints = new(last, next with { TicketCount = 3 }, null), SoftwareReview = null });
        Assert.Contains("No tickets in progress", quiet);
        Assert.Contains("3 tickets", quiet);
        Assert.DoesNotContain("Victor Lin ·", quiet);
        Assert.DoesNotContain("review=software", quiet);
        var restricted = await Card(project with { HasRestrictedBoards = true, BetweenSprints = null, SoftwareReview = null });
        Assert.Contains("No visible sprint", restricted);
        Assert.DoesNotContain(next.Name, restricted);
        Assert.DoesNotContain("No tickets in progress", restricted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PortfolioSoftwareLinkOpensReviewOnlyForOwner(bool owner)
    {
        var api = new DeliveryHandler(owner);
        var html = await Render<ProjectReleases>(api, new() { ["OrganizationId"] = api.Org, ["ProjectId"] = api.Project,
            ["ReviewSoftware"] = true });
        Assert.Equal(owner, html.Contains("Tools and libraries"));
        Assert.Equal(owner, html.Contains("Decision note"));
        Assert.Equal(owner, html.Contains("Back to delivery"));
        Assert.Empty(api.Retries);
    }

    [Theory]
    [InlineData("delivery", "Web", "package")]
    [InlineData("delivery", "Binary", "package?outputs=true&amp;paths=true")]
    [InlineData("delivery", "Url", null)]
    [InlineData("overview", "Web", null)]
    [InlineData("work", "Binary", null)]
    public async Task ProjectDownloadIsOnDeliveryOnlyForPackagedBuilds(string tab, string kind, string? expected)
    {
        var build = Guid.NewGuid();
        var api = new Api { HasPlayableBuild = true, LatestBuild = new(build, "abc123", DateTimeOffset.UtcNow, kind, "Passed") };
        var html = await Render(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId, ["Tab"] = tab });
        var path = $"/api/core/organizations/{api.OrganizationId}/workstreams/{api.ProjectId}/demos/{build}/";
        if (expected == null) Assert.DoesNotContain(path, html);
        else Assert.Contains(path + expected + "\"", html);
        Assert.DoesNotContain(api.Paths, request => request.Contains("/demos/"));
    }

    [Fact]
    public async Task UploadedIconAppearsInDocumentsAndOpensAsAnImage()
    {
        var org = Guid.NewGuid();
        var project = Guid.NewGuid();
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var revision = new ArtifactRevisionResponse(Guid.NewGuid(), id, 1, null, "image metadata", "sha",
            "Retained", "Owner", now, null, null);
        var icon = new ArtifactDocumentSummary(id, org, "Campaign - icon.png", ArtifactDocumentTypes.ProjectIcon,
            "Retained", null, null, revision.Id, null, null, 1, "Owner", false, null, now, now, null) { WorkstreamId = project };
        var api = new DocumentsApi(new(icon, revision, null, [revision], [], []));
        var list = await Render<Documents>(api, new() { ["OrganizationId"] = org });
        Assert.Contains("icon.png", list);
        Assert.Contains("Project icon", list);
        var detail = await Render<ArtifactWorkspace>(api, new() { ["OrganizationId"] = org, ["ArtifactId"] = id });
        Assert.Contains($"/documents/{id}/image", detail);
        Assert.Contains("?download=true", detail);
        Assert.Contains($"/projects/{project}?tab=overview", detail);
        Assert.DoesNotContain("image metadata", detail);
        Assert.DoesNotContain("Submit for review", detail);
    }

    private sealed class DocumentsApi(ArtifactDocumentDetail detail) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = path.EndsWith("/documents") ? JsonContent.Create(new[] { detail.Document })
                    : path.EndsWith($"/documents/{detail.Document.Id}") ? JsonContent.Create(detail)
                    : JsonContent.Create(Array.Empty<object>())
            });
        }
    }

    [Fact]
    public async Task PortfolioLinksOverviewAndDeliverableAndShowsTicketAndUsageDetails()
    {
        var api = new Api();
        var image = Guid.NewGuid();
        var build = Guid.NewGuid();
        var sprint = Guid.NewGuid();
        var board = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var cost = new ProjectUsage(31, 810000, 51398, 0, 0, 47.16m, 47.16m);
        var tickets = Enumerable.Range(1, 20).Select(i => new ProjectTicket(Guid.NewGuid(), $"NB-{i}",
            $"Ticket {i}", "Adjust the paddle response.", i <= 12 ? "Completed" : i <= 15 ? "Running" :
            i <= 17 ? "WaitingForApproval" : "Ready", "Gabriel Reyes", 3, null, null)).ToArray();
        var project = new ProjectPortfolioItem(api.ProjectId, "Neon Breakout", "A new arcade prototype.", "Active", "Production",
            null, null, api.ManagerId, null, null, null, 1, now, 1, 1, 8, 0, 0, "Succeeded")
        {
            AccountableManagerName = "Gabriel Reyes", IconArtifactId = image, CanChangeIcon = true,
            Usage = new(80, 3100000, 511368, 0, 0, 186.78m, 186.78m),
            Members = [new(api.ManagerId, "Gabriel Reyes", "Producer"), new(Guid.NewGuid(), "Alex Kim", "Engineer")],
            LatestBuild = new(build, "01bc36022", now, "Web", "Passed"),
            Sprints = [new(sprint, board, "Sprint 4", "Active", "Finish the prototype", tickets,
                new WorkSprintForecastResponse(sprint, "Sprint 4", 13, 10, 2, false)
                { EarliestCompletionAt = now.AddDays(1), LatestCompletionAt = now.AddDays(2) }, cost)]
        };
        var html = await Render<ProjectPortfolioCard>(api, new() { ["OrganizationId"] = api.OrganizationId, ["Project"] = project });
        var href = $"/organizations/{api.OrganizationId}/projects/{api.ProjectId}";
        Assert.Equal(2, html.Split(href + "?tab=overview").Length - 1);
        Assert.Contains($"{href}/play/{build}", html);
        Assert.DoesNotContain("/demos/", html);
        Assert.DoesNotContain("package?", html);
        Assert.Contains($"/documents/{image}/image", html);
        Assert.Contains("Change project icon", html);
        Assert.Contains("Alex Kim (Engineer)", html);
        Assert.Contains("12 of 20 done", html);
        Assert.Contains("$186.78", html);
        Assert.Contains("3,611,368", html);
        Assert.Contains("$47.16", html);
        Assert.Contains("861,398", html);
        Assert.Contains("13 pts left", html);
        Assert.Contains($"popovertarget=\"ticket-{tickets[0].Id:N}\"", html);
        Assert.Contains($"item={tickets[0].Id}", html);
        Assert.Contains("Adjust the paddle response.", html);
        if (Environment.GetEnvironmentVariable("CSWEET_PORTFOLIO_PREVIEW") is string path) await File.WriteAllTextAsync(path, html);
    }

    [Theory]
    [InlineData("Url", "https://example.org/running", "https://example.org/running")]
    [InlineData("Web", "https://example.org/running", "https://example.org/running")]
    [InlineData("Web", "javascript:alert(1)", "/play/")]
    [InlineData("Url", "https://owner@example.org/running", "?tab=delivery")]
    [InlineData("Binary", null, "?tab=delivery")]
    public async Task LatestDeliverablePrefersRunningInstanceAndLeavesDownloadsOnDelivery(string kind, string? url, string expected)
    {
        var api = new Api();
        var now = DateTimeOffset.UtcNow;
        var project = new ProjectPortfolioItem(api.ProjectId, "Test", "", "Active", "Production", null, null,
            api.ManagerId, null, null, null, 1, now, 1, 0, 0, 0, 0, "Succeeded")
        {
            LatestBuild = new(Guid.NewGuid(), "commit", now, kind, "Passed", url)
        };
        var html = await Render<ProjectPortfolioCard>(api, new() { ["OrganizationId"] = api.OrganizationId, ["Project"] = project });
        var link = html.Split("class=\"deliverable\"")[1].Split("</a>")[0];
        Assert.Contains(expected, link);
        Assert.Contains("Latest deliverable", link);
        Assert.Equal(expected != "?tab=delivery", link.Contains("target=\"_blank\""));
        Assert.DoesNotContain("/demos/", link);
        Assert.DoesNotContain("javascript:", link);
        Assert.DoesNotContain("owner@", link);
    }
}
