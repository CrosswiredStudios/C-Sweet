using System.Net;
using System.Text.Json;
using CSweet.Contracts.Analytics;
using CSweet.Contracts.Core;
using CSweet.UI.Components.Projects;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CSweet.UnitTests;

public sealed partial class ProjectsWorkspaceTests
{
    private static async Task<string> TabPage(Api api, string tab, Guid? record = null, Guid? gate = null)
    {
        var html = await Render(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId,
            ["Tab"] = tab, ["RecordId"] = record, ["GateId"] = gate });
        if (Environment.GetEnvironmentVariable("CSWEET_DETAIL_PREVIEWS") is string path)
        {
            var suffix = tab == "efficiency" && record.HasValue ? "-detail" : "";
            await File.WriteAllTextAsync(Path.Combine(path, $"project-{tab}{suffix}.html"), html);
        }
        return WebUtility.HtmlDecode(html);
    }

    [Fact]
    public async Task ProjectConversationBookmarkRetainsThreadAccessWithoutATab()
    {
        var html = await TabPage(new Api { Populated = true }, "communications");
        Assert.Contains("Creative direction review", html);
        Assert.Contains("href=\"/linked-record\"", html);
        Assert.Contains("?tab=overview\" aria-current=\"page\"", html);
        Assert.DoesNotContain("?tab=communications", html);
        Assert.DoesNotContain("value=\"communications\"", html);
    }

    [Fact]
    public async Task MemberShowsActualTeamsAndOnlyReadableOpenAssignments()
    {
        var api = new Api { Populated = true };
        var project = api.Inspection();
        var engineer = Guid.NewGuid();
        var board = Guid.NewGuid();
        var ticket = Resource() with { ResourceType = "WorkItem", ActorOrganizationUserId = engineer, CanReadWorkItem = true,
            Title = "Restore keyboard focus", Status = "Blocked", Metadata = JsonSerializer.SerializeToElement(new { boardId = board, identifier = "NB-12" }) };
        api.Detail = project with { Work = [ticket, ticket with { Id = Guid.NewGuid(), Title = "Restricted", CanReadWorkItem = false },
            ticket with { Id = Guid.NewGuid(), Title = "Closed ticket", Status = "Completed" }] };
        api.Overview = new(api.ProjectId, "Neon Bash", "", "Active", "Development", null, null, api.ManagerId, null, null, null,
            1, DateTimeOffset.UtcNow, 1, 1, 1, 1, 0, null) { AccountableManagerName = "Gabriel Reyes",
            Members = [new(engineer, "Adrian Park", "Engineer") { TeamIds = [project.Teams[0].Id] }, new(api.ManagerId, "Gabriel Reyes", "Producer")] };
        var html = await TabPage(api, "people", engineer);
        Assert.Contains("Adrian Park", html);
        Assert.Contains("Video Game Team", html);
        Assert.Contains($"?tab=work&board={board}&item={ticket.Id}", html);
        Assert.DoesNotContain("Restricted", html);
        Assert.DoesNotContain("Closed ticket", html);
    }

    [Fact]
    public async Task NewerDraftDoesNotInheritAnOlderReview()
    {
        var api = new Api();
        var accepted = Guid.NewGuid();
        var latest = Guid.NewGuid();
        var doc = Resource() with { ResourceType = "Document", Title = "Arcade style guide", Status = "InReview",
            DeepLink = "/documents?artifact=style", Metadata = JsonSerializer.SerializeToElement(new { LatestRevisionId = latest, AcceptedRevisionId = accepted }) };
        var review = Resource() with { Title = $"Review {accepted}", ResourceType = "DocumentReview", Status = "Approved",
            DeepLink = $"/documents?artifact=style&revision={accepted}", DiscussionHref = "/communications/review",
            Metadata = JsonSerializer.SerializeToElement(new { artifactId = doc.Id, revisionId = accepted, comment = "Earlier palette accepted" }) };
        api.Detail = api.Inspection() with { Documents = [doc,review] };
        var html = await TabPage(api,"documents",doc.Id);
        Assert.DoesNotContain(review.Title, html);
        Assert.Contains($"artifact=style&revision={latest}",html);
        Assert.Contains($"artifact=style&revision={accepted}",html);
        Assert.Contains("Open approved revision",html);
        Assert.Contains("Open latest revision",html);
        Assert.Contains("/communications/review",html);
        Assert.Contains("Earlier palette accepted",html.Split("<details")[1]);
        Assert.Single(html.Split("class=\"entry\"").Skip(1));
    }

    [Theory]
    [InlineData("Submitted", true, true)]
    [InlineData("Submitted", false, false)]
    [InlineData("ChangesRequired", true, false)]
    [InlineData("Approved", true, false)]
    public async Task GateDeepLinkOpensExactEvidenceAndOnlyOffersAuthorizedReviews(string status, bool allowed, bool review)
    {
        var api = new Api { Populated = true };
        var project = api.Inspection();
        var doc = project.Documents[0] with { DeepLink = "/documents?artifact=brief" };
        var revision = Guid.NewGuid();
        var evidence = JsonSerializer.Serialize(new[] { new { kind = "artifact", resourceId = doc.Id, revisionId = revision, typeKey = "brief", status = "Accepted" } });
        var gate = Resource() with { ResourceType = "Gate", Title = "Prototype acceptance", CanDecide = allowed, Status = status,
            Metadata = JsonSerializer.SerializeToElement(new { EvidenceJson = evidence, SubmissionSummary = "Keyboard checks attached", FindingsJson = "invalid" }) };
        api.Detail = project with { Governance = [project.Governance[0], gate], Documents = [doc] };
        var html = await TabPage(api,"governance",gate:gate.Id);
        Assert.Contains("split-grid inspecting", html);
        Assert.Contains("Keyboard checks attached",html);
        Assert.Contains($"?artifact=brief&revision={revision}",html);
        Assert.Equal(review, html.Contains("value=\"changes-required\""));
        Assert.All(api.Methods, m => Assert.Equal(HttpMethod.Get, m));
    }

    [Fact]
    public async Task GateReviewRequiresExplicitChoiceAndReasonAndSendsRenderedRevision()
    {
        var api = new GateHandler();
        var gate = Resource() with { ResourceType = "Gate", Status = "Submitted", Revision = 45, CanDecide = true };
        await using var provider = ProjectServices(api);
        await using var renderer = new ProjectRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.Mount<ProjectGateReview>(new() { ["Gate"] = gate, ["OrganizationId"] = Guid.NewGuid(), ["ProjectId"] = Guid.NewGuid() });
            await renderer.Send("select", "aria-label", "Decision", "onchange", new ChangeEventArgs { Value = "changes-required" });
            await renderer.Click("class", "action");
            Assert.Empty(api.Submissions);
            await renderer.Send("textarea", "aria-label", "Rationale", "oninput", new ChangeEventArgs { Value = "  Check focus  " });
            await renderer.Click("class", "action");
            var request = Assert.Single(api.Submissions);
            Assert.Equal(45, request.GetProperty("expectedRevision").GetInt64());
            Assert.Equal("changes-required", request.GetProperty("decision").GetString());
            Assert.Equal("Check focus", request.GetProperty("rationale").GetString());
            Assert.NotEmpty(request.GetProperty("idempotencyKey").GetString()!);
        });
    }

    private sealed class GateHandler : HttpMessageHandler
    {
        public List<JsonElement> Submissions { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.EndsWith("/decide", request.RequestUri!.AbsolutePath);
            Submissions.Add(JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task AuditLinksRelatedEventsWithoutRestoringRoutineReads()
    {
        var api = new Api { Populated = true };
        var project = api.Inspection();
        var first = project.Audit[1] with { CorrelationId = "review-21", EntityId = project.Governance[0].Id };
        var failure = first with { Id = Guid.NewGuid(), Outcome = "Failed", Summary = "Could not attach evidence", Sequence = 5 };
        api.Detail = project with { Audit = [failure, first, project.Audit[0] with { CorrelationId = "review-21" }] };
        var html = await TabPage(api,"audit",failure.Id);
        Assert.Contains("Could not attach evidence",html);
        Assert.Contains($"?tab=audit&record={first.Id}",html);
        Assert.Contains($"?tab=decisions&record={first.EntityId}",html);
        Assert.DoesNotContain("Completed work.item.read.",html);
        Assert.Contains("500",html);
    }

    private static WorkEfficiencyRow Ticket(Guid project, string kind, string title, Guid? parent, int direct, int total)
    {
        EfficiencyUsage Usage(int value) => new(value, 1000 * value, 125 * value, 0, 0, value, value, 0, 0, 0, 500)
        {
            Cost = new(value, value, value, 0), FullyReportedCalls = value, ActiveAgentTimeMs = 60000 * value
        };
        return new(Guid.NewGuid(), parent, project, kind, title, "InProgress", Usage(direct), Usage(total),
            new(null, null, null, null, null, 4000, 0, true) { ElapsedTimeMs = 1260000, TimingState = "Completed" });
    }

    [Fact]
    public async Task EfficiencyNestsTicketsAndShowsReportedTotalsWithoutAddingChildTotalsAgain()
    {
        var api = new Api { HasProjectUsage = true };
        var epic = Ticket(api.ProjectId, "Epic", "Arcade controls", null, 1, 13);
        var story = Ticket(api.ProjectId, "Story", "Keyboard navigation", epic.Id, 2, 12);
        var task = Ticket(api.ProjectId, "Task", "Restore keyboard focus", story.Id, 10, 10);
        var other = Ticket(Guid.NewGuid(), "Task", "Unrelated business item", story.Id, 80, 80);
        var orphan = Ticket(api.ProjectId, "Bug", "Missing paddle on restart", other.Id, 1, 1);
        api.Costs = [task, other, story, orphan, epic];
        var html = await TabPage(api, "efficiency");
        Assert.DoesNotContain(other.Title, html);
        Assert.Contains("Project total", html);
        Assert.Contains("4 tickets", html);
        Assert.Contains("$14.00", html);
        Assert.Contains("1 unpriced", html);
        var rows = html.Split("data-depth=\"").Skip(1).ToArray();
        Assert.Equal(5, rows.Length);
        Assert.StartsWith("1\"", rows[1]);
        Assert.Contains(epic.Title, rows[1]);
        Assert.Contains("$13.00", rows[1]);
        Assert.Contains("14,625", rows[1]);
        Assert.Contains("13m 0s", rows[1]);
        Assert.StartsWith("2\"", rows[2]);
        Assert.Contains(story.Title, rows[2]);
        Assert.Contains("$12.00", rows[2]);
        Assert.Contains($"?tab=efficiency&record={story.Id}", rows[2]);
        Assert.StartsWith("3\"", rows[3]);
        Assert.Contains(task.Title, rows[3]);
        Assert.Contains($"aria-describedby=\"resource-{story.Id:N}\"", rows[3]);
        Assert.Contains("$10.00", rows[3]);
        Assert.StartsWith("1\"", rows[4]);
        Assert.Contains(orphan.Title, rows[4]);
    }

    [Fact]
    public async Task EfficiencyBranchesToggleIndependentlyWithoutChangingTotalsOrReloading()
    {
        var api = new Api { HasProjectUsage = true };
        var epic = Ticket(api.ProjectId, "Epic", "Arcade controls", null, 1, 13);
        var story = Ticket(api.ProjectId, "Story", "Keyboard navigation", epic.Id, 2, 12);
        var task = Ticket(api.ProjectId, "Task", "Restore keyboard focus", story.Id, 10, 10);
        api.Costs = [epic, story, task];
        await using var provider = ProjectServices(api);
        await using var renderer = new ProjectRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.Mount<CSweet.UI.Pages.Projects>(new() { ["OrganizationId"] = api.OrganizationId,
                ["WorkstreamId"] = api.ProjectId, ["Tab"] = "efficiency" });
            await renderer.Click("aria-label", "Collapse " + story.Title);
            Assert.DoesNotContain(task.Title, renderer.Html());
            Assert.Contains("Child tickets", renderer.Html());
            Assert.Contains("$12.00", renderer.Html());
            await renderer.Click("aria-label", "Collapse " + epic.Title);
            Assert.DoesNotContain(story.Title, renderer.Html());
            Assert.Contains("$13.00", renderer.Html());
            await renderer.Click("aria-label", "Expand " + epic.Title);
            Assert.Contains(story.Title, renderer.Html());
            Assert.DoesNotContain(task.Title, renderer.Html());
            await renderer.Click("class", "expand-all");
            Assert.Contains(task.Title, renderer.Html());
            await renderer.Click("class", "collapse-all");
            Assert.DoesNotContain(story.Title, renderer.Html());
            Assert.Contains(epic.Title, renderer.Html());
            Assert.Single(api.Paths, p => p.EndsWith("/analytics/efficiency"));
        });
    }

    [Fact]
    public async Task EfficiencyRecordShowsDirectUsageBesideTotalsAndOnlyLinksReadableTickets()
    {
        var api = new Api { HasProjectUsage = true };
        var epic = Ticket(api.ProjectId, "Epic", "Arcade controls", null, 1, 13);
        var story = Ticket(api.ProjectId, "Story", "Keyboard navigation", epic.Id, 2, 12);
        var task = Ticket(api.ProjectId, "Task", "Restore keyboard focus", story.Id, 10, 10);
        api.Costs = [epic, story, task];
        var board = Guid.NewGuid();
        var resource = Resource() with { Id = story.Id, ResourceType = "WorkItem", CanReadWorkItem = true,
            Metadata = JsonSerializer.SerializeToElement(new { boardId = board, identifier = "NB-12" }) };
        api.Detail = api.Inspection() with { Work = [resource, resource with { Id = task.Id, CanReadWorkItem = false,
            Metadata = JsonSerializer.SerializeToElement(new { boardId = board, identifier = "Restricted identifier" }) }] };
        var html = await TabPage(api, "efficiency", story.Id);
        Assert.Contains("NB-12", html);
        Assert.DoesNotContain("Restricted identifier", html);
        Assert.Contains($"?tab=work&board={board}&item={story.Id}", html);
        Assert.Contains("$12.00", html);
        Assert.Contains("Direct work only", html);
        Assert.Contains("$2.00", html);
        Assert.Contains("Model call history", html);
        var restricted = await Render(api, new() { ["OrganizationId"] = api.OrganizationId,
            ["WorkstreamId"] = api.ProjectId, ["Tab"] = "efficiency", ["RecordId"] = task.Id });
        Assert.DoesNotContain("Open ticket", restricted);
    }

    [Fact]
    public async Task EfficiencySharedTreeKeepsAnalyticsAndIndividualTicketScopes()
    {
        var api = new Api { HasProjectUsage = true };
        var epic = Ticket(api.ProjectId, "Epic", "Arcade controls", null, 1, 13);
        var story = Ticket(api.ProjectId, "Story", "Keyboard navigation", epic.Id, 2, 12);
        var task = Ticket(api.ProjectId, "Task", "Restore keyboard focus", story.Id, 10, 10);
        api.Costs = [task, story, epic];
        var analytics = await Render<CSweet.UI.Components.WorkEfficiencyPanel>(api, new() { ["OrganizationId"] = api.OrganizationId });
        Assert.Contains("Business overhead", analytics);
        Assert.Contains(epic.Title, analytics);
        Assert.Contains(task.Title, analytics);
        var detail = await Render<CSweet.UI.Components.WorkEfficiencyPanel>(api,
            new() { ["OrganizationId"] = api.OrganizationId, ["WorkItemId"] = story.Id });
        Assert.DoesNotContain("Business overhead", detail);
        Assert.DoesNotContain(epic.Title, detail);
        Assert.Contains(story.Title, detail);
        Assert.Contains(task.Title, detail);
    }

    [Fact]
    public async Task EfficiencyDeepLinksRevealTheRequestedBranchPastTheFirstPage()
    {
        var api = new Api { HasProjectUsage = true };
        var epic = Ticket(api.ProjectId, "Epic", "Gameplay", null, 1, 12);
        var stories = Enumerable.Range(1, 70)
            .Select(i => Ticket(api.ProjectId, "Story", $"Level {i:D2}", epic.Id, 0, 0)).ToArray();
        var task = Ticket(api.ProjectId, "Task", "Final level", stories[^1].Id, 0, 0);
        api.Costs = [epic, .. stories, task];
        var html = await Render(api, new() { ["OrganizationId"] = api.OrganizationId,
            ["WorkstreamId"] = api.ProjectId, ["Tab"] = "efficiency", ["RecordId"] = task.Id });
        Assert.Contains(stories[^1].Title, html);
        Assert.Contains(task.Title, html);
        Assert.Contains("Unknown", html);
        Assert.Contains("aria-current=\"true\"", html);
        Assert.Contains("Model call history", html);
    }
}
