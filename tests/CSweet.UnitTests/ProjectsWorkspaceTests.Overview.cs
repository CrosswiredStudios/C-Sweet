using System.Net;
using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.Contracts.WorkManagement;
using CSweet.UI.Components.Projects;

namespace CSweet.UnitTests;

public sealed partial class ProjectsWorkspaceTests
{
    [Fact]
    public async Task OverviewCombinesTheSelectedPortfolioCardWithItsReviewsAndDeliveryEvidence()
    {
        var api = new Api { CanRename = true };
        var now = DateTimeOffset.UtcNow;
        var board = Guid.NewGuid();
        var sprint = Guid.NewGuid();
        var build = new ProjectPlayableBuild(Guid.NewGuid(), "d780bbde1d", now, "Web", "Passed");
        var manager = new ProjectMember(api.ManagerId, "Gabriel Reyes", "Producer");
        var tickets = Enumerable.Range(1, 16).Select(i => new ProjectTicket(Guid.NewGuid(), $"NB-{i}",
            i switch { 11 => "Tune paddle acceleration", 12 => "Check level transitions", _ => $"Ticket {i}" },
            "Adjust the controls.", i <= 10 ? "Completed" : i == 11 ? "Running" : "Ready",
            i == 12 ? "Victor Lin" : "Adrian Silva", 3, null, null)).ToArray();
        tickets[11] = tickets[11] with { Column = new(Guid.NewGuid(), "Technical review", "InProgress") };
        api.Overview = new(api.ProjectId, "Neon Bash", "", "Active", "Development", null, null, manager.Id,
            null, null, null, 1, now, 1, 1, 16, 1, 1, "Succeeded")
        {
            AccountableManagerName = manager.Name, CanChangeIcon = true,
            Members = [manager, new(Guid.NewGuid(), "Adrian Silva", "Game engineer"), new(Guid.NewGuid(), "Victor Lin", "Technical director"),
                new(Guid.NewGuid(), "Sara Bell", "Artist"), new(Guid.NewGuid(), "Robin Li", "QA")],
            Usage = new(80, 3100000, 511368, 0, 0, 186.78m, 186.78m),
            LatestLeadUpdate = new(new(api.ProjectId, "The first three levels are playable. Playtesting starts after the controls review."),
                api.ManagerId, manager.Name, now),
            Sprints = [new(sprint, board, "Sprint 4 · Arcade controls", "Active", "Refine paddle movement and make level transitions seamless.",
                tickets, new WorkSprintForecastResponse(sprint, "Sprint 4", 13, 10, 2, false)
                { EarliestCompletionAt = now.AddDays(1), LatestCompletionAt = now.AddDays(2) }, new(31, 810000, 51398, 0, 0, 47.16m, 47.16m))]
        };
        var project = Resource() with { Id = api.ProjectId, Metadata = JsonSerializer.SerializeToElement(new
        {
            LifecycleStage = "Development", Outcome = "Build a neon arcade game where players angle the ball, chain hits, and chase high scores. Each level should feel faster while staying accessible to new players."
        }) };
        var gate = Resource() with { ResourceType = "Gate", Title = "Prototype acceptance", Status = "ChangesRequired",
            Metadata = JsonSerializer.SerializeToElement(new { DecisionRationale = "Verify keyboard controls before the next playtest.", DueAt = now.AddDays(3) }) };
        var doc = Resource() with { ResourceType = "Document", Title = "Playtest plan", Status = "InReview", DeepLink = "/documents?artifact=plan" };
        ProjectAuditEntry Event(int minutes, string text) => new(Guid.NewGuid(), minutes, now.AddMinutes(-minutes),
            "work.changed", "Work", "Completed", null, null, text, "Agent", null, "Victor Lin", null, null, null, null, null, "hash");
        api.Detail = new(project, new(16, 0, 1, 1, 1, 0, 0, false),
            [Resource() with { ResourceType = "Team", Title = "Video Game Team" }],
            [Resource() with { Id = board, ResourceType = "Board" }], [doc], [],
            [gate, Resource() with { ResourceType = "Decision", Title = "Choose launch platforms", Status = "Pending" }], [],
            [Event(1, "Completed work.flow-metrics.read.v1."), Event(2, "Completed work.item.comment."),
             Event(3, "Reviewed the new controls"), Event(5, "Approved the design brief")], now)
            { HasPlayableBuild = true, LatestBuild = build, CanRename = true };

        var rendered = await Render(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId });
        if (Environment.GetEnvironmentVariable("CSWEET_DETAIL_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, "overview-sprint.html"), rendered);
        var html = WebUtility.HtmlDecode(rendered);
        Assert.Equal($"?includePortfolio=true&projectId={api.ProjectId}", Assert.Single(api.PortfolioQueries));
        foreach (var value in new[] { "Change project icon", manager.Name, $"/employees/{manager.Id}", "Technical director",
            "10 of 16 done", "13 pts left", "62%", "Victor Lin (Queued)", "Tune paddle acceleration", "Refine paddle movement",
            $"board={board}&sprint={sprint}&item={tickets[10].Id}", $"popovertarget=\"ticket-{tickets[11].Id:N}\"",
            "3,611,368", "$186.78", "$47.16", "861,398", "The first three levels are playable", "Not ready",
            "Choose launch platforms", gate.Title, "Verify keyboard controls", $"?tab=decisions#resource-{gate.Id:N}", doc.DeepLink,
            $"/play/{build.BuildId}", "d780bbde", "QA Passed", "Comment added to a work item", "Approved the design brief" })
            Assert.Contains(value, html);
        Assert.DoesNotContain("No build", html);
        Assert.DoesNotContain("class=\"health\"", html);
        Assert.DoesNotContain("class=\"project-header-actions\"", html);
        Assert.Equal(2, html.Split($"/projects/{api.ProjectId}/members").Length);
        Assert.Contains("Manage members", html.Split("class=\"panel people\"")[1]);
        var work = html.Split("class=\"panel progress\"")[1].Split("</article>")[0];
        Assert.Contains("Open work", work);
        Assert.Contains("Blocked work", work);
        var reviews = html.Split("class=\"panel reviews\"")[1].Split("</article>")[0];
        Assert.Contains("Open decisions", reviews);
        Assert.Contains("Pending gates", reviews);
        Assert.Contains("Documents in review", reviews);
        Assert.DoesNotContain("flow-metrics", html);
        Assert.DoesNotContain("Read full brief", html);
        Assert.All(api.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task OverviewUsesOnlyMatchingActivityAndSeparatesNextSprintFromExecution()
    {
        var now = DateTimeOffset.UtcNow;
        var board = Guid.NewGuid();
        var activity = new ProjectBoardActivity(Guid.NewGuid(), board, "Validate candidate", "Running", "Alex", null, now);
        var api = new Api { Transition = new(new(Guid.NewGuid(), board, "Sprint one", now),
            new(Guid.NewGuid(), board, "Sprint two", 5), activity) };
        var item = new CurrentActivityItem("queue", activity.Id, activity.BoardId, null, null, 0, Guid.NewGuid(),
            "Alex", activity.Title, null, "Project", "Neon Bash", "Waiting", "Starting runtime",
            now, null, null, null, null, false, [], ProjectId: api.ProjectId) { WaitKind = ActivityWaitKind.AgentQueue };
        api.CurrentActivities.AddRange([item with { Key = "other", WorkItemId = Guid.NewGuid(), CurrentAction = "Other work" }, item]);
        var html = await Render(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId });
        foreach (var text in new[] { "Queued", "Starting runtime", activity.Title, "Sprint one", "Sprint two", "Planned", "5 tickets",
            $"board={board}&amp;item={activity.Id}", $"sprint={api.Transition.Next!.Id}" }) Assert.Contains(text, html);
        Assert.DoesNotContain("Other work", html);
        Assert.DoesNotContain("Project spend", html);
    }

    [Fact]
    public async Task OverviewIgnoresOtherProjectsInAnUnfilteredResponse()
    {
        var api = new Api();
        api.Overview = new(Guid.NewGuid(), "Other project", "", "Active", "Concept", null, null, api.ManagerId,
            null, null, null, 1, DateTimeOffset.UtcNow, 0, 0, 0, 0, 0, null)
        {
            AccountableManagerName = "Other manager", Usage = new(1, 12345, 67890, 0, 0, 89m, 89m),
            BetweenSprints = new(null, null, new(Guid.NewGuid(), Guid.NewGuid(), "Other work", "Running", null, null, DateTimeOffset.UtcNow))
        };
        var html = await Render(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId });
        Assert.Contains("Sprint information unavailable", html);
        Assert.DoesNotContain("Other manager", html);
        Assert.DoesNotContain("Other work", html);
        Assert.DoesNotContain("Project spend", html);
        Assert.DoesNotContain(api.Paths, p => p.EndsWith("/dashboard/activity"));
    }

    [Fact]
    public async Task RestrictedOverviewLinksApprovedDocumentAndOwnerReviewWithoutInferringMissingSprintOrSpend()
    {
        var api = new Api();
        var doc = Guid.NewGuid();
        api.Overview = new(api.ProjectId, "Neon Bash", "", "Active", "Concept", null, null, null, null, null, null,
            1, DateTimeOffset.UtcNow, 0, 1, 2, 0, 0, null)
        {
            HasRestrictedBoards = true, LatestDocumentId = doc, LatestDocumentTitle = "Approved outline",
            SoftwareReview = new(1, "Alex", true)
        };
        var html = await Render(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId });
        Assert.Contains("No visible sprint", html);
        Assert.Contains($"/documents?artifact={doc}", html);
        Assert.Contains("Approved outline", html);
        Assert.Contains("Compute blocked", html);
        Assert.Contains("?tab=delivery&amp;review=software", html);
        Assert.DoesNotContain("No tickets in progress", html);
        Assert.DoesNotContain("Not planned yet", html);
        Assert.DoesNotContain("Project spend", html);
        Assert.DoesNotContain("No build", html);
    }

    [Theory]
    [InlineData("overview", 1)]
    [InlineData("documents", 0)]
    public async Task MissingPortfolioDataDoesNotBreakInspectionOrLoadOtherTabs(string tab, int reads)
    {
        var api = new Api { Populated = true, PortfolioUnavailable = true };
        var html = await Render(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId, ["Tab"] = tab });
        Assert.Equal(reads, api.PortfolioQueries.Count);
        Assert.Contains(reads == 0 ? "Creative brief" : "Sprint information unavailable", html);
        Assert.DoesNotContain("Projects could not be loaded", html);
    }

    [Theory]
    [InlineData("work.flow-metrics.read.v1", "Completed", true)]
    [InlineData("work.flow-metrics.read.v1", "Failed", false)]
    [InlineData("work.flow-metrics.read.v1", "Denied", false)]
    [InlineData("work.item.read.v2.updated", "Completed", false)]
    public void OverviewOnlyHidesSuccessfulVersionedReads(string type, string outcome, bool hidden)
    {
        var entry = new ProjectAuditEntry(Guid.NewGuid(), 1, DateTimeOffset.UtcNow, type, "Work", outcome, null, null,
            "Activity", "Agent", null, null, null, null, null, null, null, "");
        Assert.Equal(hidden, ProjectPresentation.IsRoutineRead(entry));
    }
}
