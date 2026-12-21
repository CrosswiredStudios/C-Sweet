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
            await File.WriteAllTextAsync(Path.Combine(path, $"project-{tab}.html"), html);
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

    [Fact]
    public async Task ProjectCostListRanksDirectCostsAndExcludesOtherProjects()
    {
        var api = new Api { HasProjectUsage = true };
        EfficiencyUsage Cost(decimal price) => new(4, 1400, 310, 0, 0, 4, 3, 0, 0, 0, 500)
            { Cost = new(price, price, 3, 1), FullyReportedCalls = 3, ActiveAgentTimeMs = 126000 };
        var parent = new WorkEfficiencyRow(Guid.NewGuid(), null, api.ProjectId, "Story", "Parent ticket", "Ready",
            Cost(2), Cost(12), new(null, null, null, null, null, 4000, 0, true));
        var child = parent with { Id = Guid.NewGuid(), ParentId = parent.Id, Title = "Restore keyboard focus", Direct = Cost(10), Total = Cost(10) };
        api.Costs = [parent, child, child with { WorkstreamId = Guid.NewGuid(), Title = "Unrelated business item" }];
        var html = await TabPage(api,"efficiency");
        Assert.DoesNotContain("Unrelated business item",html);
        Assert.True(html.IndexOf(child.Title, StringComparison.Ordinal) < html.IndexOf(parent.Title, StringComparison.Ordinal));
        Assert.Contains("$10.00",html);
        Assert.DoesNotContain("$12.00",html);
        Assert.Contains("1 unpriced",html);
    }
}
