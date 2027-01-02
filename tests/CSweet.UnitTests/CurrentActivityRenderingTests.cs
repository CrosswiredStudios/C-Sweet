using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.AspNetCore.Components.RenderTree;
using CSweet.Contracts.Realtime;
using CSweet.Contracts.Core;
using CSweet.UI.Components;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;
using CSweet.UI.Localization;

namespace CSweet.UnitTests;

public sealed class CurrentActivityRenderingTests
{
    // Feed the actual service snapshots through the HTTP client, reconnect subscription
    // and renderer. There is no activity-change event or user refresh on this device.
    internal static async Task VerifyReconnectAsync(Guid organization, CurrentActivityItem waiting,
        IReadOnlyList<CurrentActivityItem> resumed, IReadOnlyList<CurrentActivityItem> finished)
    {
        await using var f = new Fixture(organization: organization);
        f.Handler.Items = [waiting];
        Assert.Contains(waiting.CurrentAction, await f.RenderAsync());
        foreach (var snapshot in new[] { resumed, finished, finished })
        {
            await f.DisconnectAsync();
            f.Handler.Items = snapshot;
            var reads = f.Handler.ListOffsets.Count;
            await f.ReconnectAsync();
            var html = await f.HtmlAsync();
            Assert.Equal(reads + 1, f.Handler.ListOffsets.Count);
            Assert.DoesNotContain(waiting.CurrentAction, html);
            Assert.Equal(snapshot.Count, html.Split("data-activity-kind=").Length - 1);
        }
    }

    [Fact]
    public async Task PipelineApprovalReplacesOnlyTheMatchingWaitEvenWhenAttentionLoadsLast()
    {
        await using var f = new Fixture();
        var project = Guid.NewGuid();
        var waiting = f.Handler.Item with { State = "Waiting", Title = "Tracking setup", CurrentAction = "Check later",
            WaitKind = ActivityWaitKind.Dependency, WaitDependency = new(
                CSweet.WorkManagement.Contracts.ProjectPipelineCapabilities.Changed, project, "1:Proposed") };
        f.Handler.Items = [waiting,
            waiting with { Key = "other", Title = "Other project", WaitDependency = waiting.WaitDependency with { ResourceId = Guid.NewGuid() } },
            waiting with { Key = "old", Title = "Different revision", WaitDependency = waiting.WaitDependency with { ObservedVersion = "2:Proposed" } },
            waiting with { Key = "check", State = "Needs attention", Title = "Failed browser check", WaitDependency = null }];
        Assert.Contains("Tracking setup", await f.RenderAsync());
        var issue = new OverviewIssueCard("proposal", null, project, "Demo", "Allow builds?", "", "Owner", "",
            true, false, [], [], [], "") { PipelineReviewRevision = 1 };
        var queue = AttentionQueue.Build(new OverviewIssueDirectory([issue]).UserActions, [], 0, null, [], [], [], []);
        Assert.IsType<AttentionEntry.Issue>(Assert.Single(queue));
        var html = await f.SetAttentionAsync(queue);
        Assert.DoesNotContain("Tracking setup", html);
        Assert.Contains("Other project", html);
        Assert.Contains("Different revision", html);
        Assert.Contains("Failed browser check", html);
        Assert.Contains("3 of 3", html);
        Assert.Contains("Tracking setup", await f.SetAttentionAsync([]));
        Assert.Single(f.Handler.ListOffsets);
    }

    [Fact]
    public async Task DecisionHidesOnlyLinkedWaitAndKeepsRunningWorkAndTeamReviews()
    {
        await using var f = new Fixture();
        var row = f.Handler.Item with { State = "Waiting", Title = "Awaiting direction", WaitKind = ActivityWaitKind.Approval };
        f.Handler.Items = [row, row with { Key = "review", Title = "Team review", WorkItemId = Guid.NewGuid() },
            f.Handler.Item with { Key = "active", Title = "Working on the same ticket" }];
        await f.RenderAsync();
        var issue = new OverviewIssueCard("decision", null, null, "Demo", "Choose", "", "Owner", "",
            true, false, [], [], [], "") { AffectedWork = [new(row.WorkItemId!.Value, row.Title, "/work")] };
        var html = await f.SetAttentionAsync([new AttentionEntry.Issue(issue)]);
        Assert.DoesNotContain("Awaiting direction", html);
        Assert.Contains("Team review", html);
        Assert.Contains("Working on the same ticket", html);
        Assert.Contains("2 of 2", html);
    }

    [Fact]
    public async Task ResourceWaitFollowsTheViewersDecisionPermission()
    {
        await using var f = new Fixture();
        var request = new ApprovalDashboardItemResponse(Guid.NewGuid(), ApprovalDashboardKinds.ResourceChange,
            "Staffing", "Add a role", "Pending", "Lead", "Manager", Now, null, "/approvals", false);
        f.Handler.Item = f.Handler.Item with { State = "Waiting", WaitKind = ActivityWaitKind.Dependency,
            WaitDependency = new(CSweet.WorkManagement.Contracts.PersonalTodoDependencyKinds.ResourceChange, request.Id, "Pending") };
        await f.RenderAsync();
        Task<string> Show(ApprovalDashboardItemResponse item) =>
            f.SetAttentionAsync(AttentionQueue.Build([], [item], 0, null, [], [], [], []));
        Assert.Contains("Keyboard navigation", await Show(request));
        Assert.DoesNotContain("Keyboard navigation", await Show(request with { CanDecide = true }));
        Assert.Contains("Keyboard navigation", await Show(request with { CanDecide = true, Status = "Approved" }));
    }

    [Fact]
    public async Task SpendingReviewRemovesTheLastWaitFromTheCountAndShowsEmptyState()
    {
        await using var f = new Fixture();
        f.Handler.Item = f.Handler.Item with { State = "Waiting for budget" };
        Assert.Contains("Keyboard navigation", await f.RenderAsync());
        var html = await f.SetAttentionAsync([new AttentionEntry.Spending(1)]);
        Assert.DoesNotContain("Keyboard navigation", html);
        Assert.Contains("0 of 0", html);
        Assert.Contains("No active agent work", html);
    }

    [Theory]
    [InlineData("Work", "Work")]
    [InlineData("Collaboration", "Collaboration")]
    [InlineData("Chat", "Chat")]
    [InlineData("Discussion", "Discussion")]
    [InlineData("Review", "Review")]
    [InlineData("Build", "Build")]
    [InlineData("Testing", "Testing")]
    [InlineData("Update", "Update")]
    [InlineData("Model", "Inference")]
    [InlineData("Background", "Background")]
    [InlineData("Unrecognized", "Background")]
    public async Task WorkKindStaysVisibleWhenTheSameActivityStopsExecuting(string kind, string label)
    {
        await using var f = new Fixture();
        f.Handler.Item = f.Handler.Item with { ActivityKind = kind };
        var working = await f.RenderAsync();
        Assert.Contains("activity-wave", working);
        f.Handler.Item = f.Handler.Item with { State = "Waiting", CurrentAction = "Waiting for capacity" };
        await f.ClickAsync("activity-refresh");
        var waiting = await f.HtmlAsync();
        Assert.DoesNotContain("activity-wave", waiting);
        Assert.Contains("Waiting for capacity", waiting);
        foreach (var html in new[] { working, waiting })
        {
            Assert.Contains($"data-activity-kind=\"{kind}\"", html);
            Assert.Contains($"{label}</span>", html);
            Assert.Contains("Activity details", html);
        }
        Assert.Equal(0, f.Handler.FeedRequests);
    }

    [Fact]
    public async Task StreamStatusIsScopedToTheOpenRunAndIndependentOfWorkState()
    {
        await using var f = new Fixture();
        var runId = Guid.NewGuid();
        f.Handler.Item = f.Handler.Item with { InspectionRunId = runId };
        var collapsed = await f.RenderAsync();
        Assert.DoesNotContain("stream-state", collapsed);
        Assert.Equal(0, f.Handler.StreamRequests);

        await f.ClickAsync("activity-stream-toggle");
        var inspected = await f.HtmlAsync();
        Assert.Contains("activity-card-status working", inspected);
        Assert.Contains("stream-state", inspected);
        Assert.Contains("Partial</span>", inspected);
        Assert.Equal(1, f.Handler.StreamRequests);

        f.Handler.Item = f.Handler.Item with { CanInspect = false, InspectionRunId = null };
        await f.ClickAsync("activity-refresh");
        var denied = await f.HtmlAsync();
        Assert.Contains("Restricted</span>", denied);
        Assert.DoesNotContain("Partial</span>", denied);
        Assert.DoesNotContain("model-inspection", denied);
        Assert.Equal(1, f.Handler.StreamRequests);
    }

    [Fact]
    public async Task RelatedWorkKeepsItsOwnDestinationWithoutOpeningTheProviderStream()
    {
        await using var f = new Fixture();
        var owner = Guid.NewGuid();
        var work = Guid.NewGuid();
        f.Handler.Item = f.Handler.Item with
        {
            RelatedWork = [new("tracking", "Track <result>", "Waiting", owner, "Casey", Guid.NewGuid(), work, owner)]
        };
        Assert.DoesNotContain("Related work (1)", await f.RenderAsync());
        await f.ClickAsync("activity-expand");
        var html = await f.HtmlAsync();
        Assert.Contains("Related work (1)", html);
        Assert.Contains($"/employees/{owner}?tab=personal-board&amp;item={work}", html);
        Assert.Contains("Track &lt;result&gt;", html);
        Assert.DoesNotContain("data-activity-stream", html);
        Assert.Equal(0, f.Handler.FeedRequests);
    }

    [Theory]
    [InlineData(false, "42.3 tok/s", "Generation speed: 42.3 tokens per second")]
    [InlineData(true, "~42.3 tok/s", "Estimated generation speed: 42.3 tokens per second")]
    public async Task SpeedIsInTheStreamButtonWithoutASecondActionRowOrSubscription(bool estimated, string display, string label)
    {
        await using var f = new Fixture();
        f.Handler.Item = f.Handler.Item with { CurrentAction = "Generating a response",
            Generation = new(Guid.NewGuid(), 42.3, estimated, Now) };
        await f.RenderAsync();
        var html = await f.HtmlAsync();
        var start = html.IndexOf("activity-stream-toggle", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var button = html[start..html.IndexOf("</button>", start, StringComparison.Ordinal)];
        Assert.Contains(display, button);
        Assert.Contains(label, button);
        Assert.Contains("activity-generation-speed", button);
        Assert.DoesNotContain("stream-live", button);
        Assert.DoesNotContain("activity-card-summary", html);
        Assert.DoesNotContain("Generating a response", html);
        Assert.Equal(0, f.Handler.StreamRequests);
        Assert.Equal(0, f.Handler.FeedRequests);
        Assert.DoesNotContain("data-activity-stream", html);
        await f.DisconnectAsync();
        Assert.DoesNotContain("activity-generation-speed", await f.HtmlAsync());
        Assert.Contains("Generating a response", await f.HtmlAsync());
    }

    [Theory]
    [InlineData("stale")]
    [InlineData("waiting")]
    [InlineData("recovering")]
    [InlineData("unconfirmed")]
    [InlineData("no-access")]
    [InlineData("next-action")]
    public async Task SpeedIsHiddenWhenTheActionIsNoLongerGenerating(string reason)
    {
        await using var f = new Fixture();
        var row = f.Handler.Item with { Generation = new(Guid.NewGuid(), 42.3, true, Now) };
        row = reason switch
        {
            "stale" => row with { Generation = row.Generation! with { ObservedAt = Now.AddSeconds(-15) } },
            "waiting" => row with { State = "Waiting" },
            "recovering" => row with { LeaseExpiresAt = Now },
            "unconfirmed" => row with { LastProgressAt = Now.AddMinutes(-6) },
            "no-access" => row with { CanInspect = false },
            _ => row with { Generation = null, CurrentAction = "Running tests" }
        };
        f.Handler.Item = row;
        await f.RenderAsync();
        Assert.DoesNotContain("activity-generation-speed", await f.HtmlAsync());
    }

    [Fact]
    public async Task SpeedNumbersFollowTheSelectedCulture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        var previousUi = System.Globalization.CultureInfo.CurrentUICulture;
        var defaultCulture = System.Globalization.CultureInfo.DefaultThreadCurrentCulture;
        var defaultUi = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture;
        try
        {
            await using var f = new Fixture();
            await f.SetLanguageAsync("de");
            f.Handler.Item = f.Handler.Item with { Generation = new(Guid.NewGuid(), 42.3, true, Now) };
            await f.RenderAsync();
            Assert.Contains("42,3", await f.HtmlAsync());
            Assert.Contains("In Arbeit", await f.HtmlAsync());
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
            System.Globalization.CultureInfo.CurrentUICulture = previousUi;
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = defaultCulture;
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = defaultUi;
        }
    }

    [Fact]
    public async Task ComputeWaitShowsConfirmedProgressWithoutAnimatingTheWaitingAgent()
    {
        await using var fixture = new Fixture();
        fixture.Handler.Item = fixture.Handler.Item with { State = "Waiting", CurrentAction = "Compute is running; the agent is waiting for its result",
            AttemptId = null, LeaseExpiresAt = null, Compute = new("Browser testing", "Dispatching", 26,
                Now.AddMinutes(-1), Now.AddMinutes(4), new('a', 40)) };
        Assert.DoesNotContain("Compute progress", await fixture.RenderAsync());
        await fixture.ClickAsync("activity-expand");
        var html = await fixture.HtmlAsync();
        Assert.Contains("Compute progress", html);
        Assert.Contains("Compute and activity details", html);
        Assert.Contains("26 recent compute operations completed", html);
        Assert.Contains("not a QA verdict", html);
        Assert.Contains("Automatic resume eligible from", html);
        Assert.Contains("Last confirmed update", html);
        Assert.Contains("aaaaaaaa", html);
        Assert.DoesNotContain("activity-agent-avatar active", html);
        Assert.DoesNotContain("role=\"progressbar\"", html);
        Assert.Equal(0, fixture.Handler.FeedRequests);
    }

    [Theory]
    [InlineData("Waiting", "Waiting for an agent claim")]
    [InlineData("Executing", "Comparing proposed roles")]
    public async Task AgentAndStatusLeadTheCardWithLinkedTitleAndCurrentStepButNoDescription(string state, string action)
    {
        await using var f = new Fixture();
        f.Handler.Item = f.Handler.Item with { Title = "Review staffing <plan>",
            Description = "Compare engineering and QA coverage. <script>alert(1)</script>",
            ActivityKind = "Review", ActivityLabel = "Reviewing work", State = state, CurrentAction = action };
        var html = await f.RenderAsync();
        Assert.Contains("activity-title-link", html);
        Assert.Contains("Review staffing &lt;plan&gt;", html);
        Assert.DoesNotContain("Compare engineering and QA coverage.", html);
        Assert.DoesNotContain("activity-ticket-description", html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<strong>Reviewing work</strong>", html);
        Assert.Contains(action, html);
        var agent = html.IndexOf("activity-card-agents", StringComparison.Ordinal);
        var status = html.IndexOf("activity-card-status", StringComparison.Ordinal);
        var title = html.IndexOf("activity-title-link", StringComparison.Ordinal);
        var step = html.IndexOf("activity-card-summary", StringComparison.Ordinal);
        Assert.True(agent >= 0 && agent < status && status < title && title < step);
        Assert.DoesNotContain("title=\"Review staffing &lt;plan&gt;\"", html);
        Assert.Contains("class=\"title-tooltip\" popover=\"manual\" role=\"tooltip\"", html);
        Assert.Contains("activity-title-text", html);
        Assert.Contains($"/projects/boards/{f.Handler.Item.BoardId}?item={f.Handler.Item.WorkItemId}", html);
        Assert.Equal(1, html.Split(">Customer portal<").Length - 1);
        Assert.DoesNotContain("ENG-142", html);
        Assert.DoesNotContain("activity-roadmap-caption", html);
        Assert.Equal(0, f.Handler.FeedRequests);
        Assert.Equal(state == "Executing", html.Contains("activity-agent-avatar active", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(null)]
    public async Task ProjectCardUsesRoadmapCaptionsAndFriendlyLinks(int? story)
    {
        await using var f = new Fixture();
        var project = Guid.NewGuid();
        f.Handler.Item = f.Handler.Item with { ProjectId = project, Context = "Prism Breaker", Identifier = "VG6595B78E3B-10",
            Title = "Produce technical feasibility report", RoadmapEpicNumber = 1, RoadmapStoryNumber = story };
        var html = await f.RenderAsync();

        Assert.Contains(">Prism Breaker</a>", html);
        Assert.Contains(">Produce technical feasibility report</span>", html);
        Assert.Contains(">Epic 1</span>", html);
        Assert.Equal(story.HasValue, html.Contains(">Story 3</span>", StringComparison.Ordinal));
        Assert.DoesNotContain("VG6595B78E3B-10", html);
        Assert.Contains($"/projects/{project}?tab=work&amp;board={f.Handler.Item.BoardId}&amp;item={f.Handler.Item.WorkItemId}", html);
    }

    [Fact]
    public async Task Workspace_history_is_visible_without_opening_stream_and_is_html_encoded()
    {
        await using var f = new Fixture();
        f.Handler.Items = [f.Handler.Item with { PreviousSteps = [
            new("tool-1", "Workspace", "Tests failed (exit 1) <script>alert(1)</script>", Now),
            new("model-1", "Model", "Model call completed", Now)] }];
        Assert.DoesNotContain("Recent workspace operations", await f.RenderAsync());
        await f.ClickAsync("activity-expand");
        var html = await f.HtmlAsync();
        Assert.Contains("Recent workspace operations", html);
        Assert.Contains("Tests failed (exit 1)", html);
        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Equal(0, f.Handler.FeedRequests);
    }

    [Fact]
    public async Task FullListKeepsLiveExecutionAheadOfExpiredAndWaitingRows()
    {
        await using var f = new Fixture();
        var row = f.Handler.Item;
        f.Handler.Items = [
            row with { Key = "expired", Title = "Expired work", LeaseExpiresAt = Now.AddMinutes(-1) },
            row with { Key = "waiting", Title = "Waiting work", State = "Waiting" },
            row with { Key = "stale", Title = "Stale work", StartedAt = Now.AddHours(-1), LastProgressAt = null },
            row with { Key = "running", Title = "Live execution" }];
        var html = await f.RenderAsync();
        Assert.True(html.IndexOf("Live execution", StringComparison.Ordinal) < html.IndexOf("Expired work", StringComparison.Ordinal));
        Assert.Contains("Waiting work", html);
        Assert.Contains("Stale work", html);
        Assert.Equal(4, html.Split("data-activity-kind=").Length - 1);
        Assert.DoesNotContain("Show all", html);
        Assert.DoesNotContain("Show fewer", html);
        Assert.DoesNotContain("Load more work", html);
    }

    [Fact]
    public async Task FullListAutomaticallyReadsEveryPageAndDeduplicatesRows()
    {
        await using var f = new Fixture();
        var items = Enumerable.Range(0, 121).Select(i => f.Handler.Item with { Key = $"task:{i}", Title = $"Activity {i}" }).ToList();
        items.Insert(50, items[0]); // A row replayed across a page boundary.
        f.Handler.Items = items;
        var html = await f.RenderAsync();
        Assert.Equal(new[] { 0, 50, 100 }, f.Handler.ListOffsets);
        Assert.Equal(121, html.Split("data-activity-kind=").Length - 1);
        Assert.Contains("Activity 120", html);
        Assert.Equal(0, f.Handler.FeedRequests);
        Assert.DoesNotContain("Show all", html);
        Assert.DoesNotContain("Load more work", html);
    }

    [Fact]
    public async Task RefreshReplacesFullListWhenItShrinksAndGrowsAndClosesRemovedStream()
    {
        await using var f = new Fixture();
        var items = Enumerable.Range(0, 75).Select(i => f.Handler.Item with { Key = $"task:{i}", Title = $"Activity {i}" }).ToArray();
        f.Handler.Items = items;
        await f.RenderAsync();
        await f.ClickAsync(items[^1].Key, "data-current-activity-open");
        Assert.Contains("data-activity-stream", await f.HtmlAsync());
        f.Handler.Items = items.Take(2).ToArray();
        await f.ClickAsync("activity-refresh");
        var html = await f.HtmlAsync();
        Assert.Equal(2, html.Split("data-activity-kind=").Length - 1);
        Assert.DoesNotContain("data-activity-stream", html);
        f.Handler.Items = items;
        await f.ClickAsync("activity-refresh");
        Assert.Equal(75, (await f.HtmlAsync()).Split("data-activity-kind=").Length - 1);
        f.Handler.Items = [];
        await f.ClickAsync("activity-refresh");
        html = await f.HtmlAsync();
        Assert.Contains("No active agent work", html);
        Assert.Contains("activity-footer", html);
    }

    [Fact]
    public async Task RapidReturnPreservesExpandedActivityAndPauseSkipsPendingExits()
    {
        await using var f = new Fixture(interactive: true);
        await f.RenderAsync();
        await f.ClickAsync("activity-expand");
        await f.OnRendererAsync(async () =>
        {
            f.Handler.Items = [];
            await f.ClickAsync("activity-refresh");
            var during = await f.HtmlAsync();
            Assert.Contains("inert", during);
            Assert.Matches("<strong[^>]*>1</strong>", during);
            Assert.DoesNotContain("No active agent work", during);
            f.Handler.Items = [f.Handler.Item with { State = "Waiting" }];
            await f.ClickAsync("activity-refresh");
            var returned = await f.HtmlAsync();
            Assert.DoesNotContain("inert", returned);
            Assert.Contains("activity-details", returned);
            Assert.Contains("activity-card-status waiting", returned);
            Assert.Equal(1, returned.Split("data-activity-kind=").Length - 1);

            f.Handler.Items = [];
            await f.ClickAsync("activity-refresh");
            await f.ClickAsync("activity-motion-toggle");
            var paused = await f.HtmlAsync();
            Assert.Contains("motion-paused", paused);
            Assert.Matches("<strong[^>]*>0</strong>", paused);
            Assert.Contains("No active agent work", paused);
            Assert.DoesNotContain("data-activity-kind=", paused);
        });
    }

    [Fact]
    public async Task AccessLossDropsTheOpenCardAndStreamWithoutAnExitTransition()
    {
        await using var f = new Fixture(interactive: true);
        await f.RenderAsync();
        await f.ClickAsync(f.Handler.Item.Key, "data-current-activity-open");
        Assert.Contains("data-activity-stream", await f.HtmlAsync());
        f.Handler.ListForbidden = true;
        await f.ClickAsync("activity-refresh");
        var html = await f.HtmlAsync();
        Assert.DoesNotContain("data-activity-stream", html);
        Assert.DoesNotContain("data-activity-kind=", html);
        Assert.DoesNotContain("Keyboard navigation", html);
        Assert.DoesNotContain("No active agent work", html);
    }

    [Fact]
    public async Task ChangingFilterCancelsRemainingPagesWithoutDisplayingOldScope()
    {
        await using var f = new Fixture();
        f.Handler.Items = Enumerable.Range(0, 75).Select(i => f.Handler.Item with { Key = $"task:{i}", Title = $"Old scope {i}" }).ToArray();
        f.Handler.ProjectsItems = [f.Handler.Item with { Key = "project:1", Title = "Project scope" }];
        f.Handler.BlockedOffset = 50;
        var rendering = f.RenderAsync();
        await f.Handler.BlockedRead.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await f.ClickAsync("false", "aria-pressed");
        await rendering;
        var html = await f.HtmlAsync();
        Assert.Contains("Project scope", html);
        Assert.DoesNotContain("Old scope", html);
        Assert.Equal(1, html.Split("data-activity-kind=").Length - 1);
    }

    [Fact]
    public async Task PersonalTaskLinksUseBoardOwnerForCardAndPopover()
    {
        await using var f = new Fixture();
        var owner = Guid.NewGuid();
        f.Handler.Item = f.Handler.Item with { PersonalBoardOwnerId = owner, ProjectId = Guid.NewGuid(), Category = "Project" };
        var html = await f.RenderAsync();
        var path = $"/employees/{owner}?tab=personal-board&amp;item={f.Handler.Item.WorkItemId}";
        Assert.Contains(path, html);
        Assert.DoesNotContain($"/work/boards/{f.Handler.Item.BoardId}", html);
        await f.ClickAsync("activity-stream-toggle");
        html = await f.HtmlAsync();
        Assert.Equal(2, html.Split(path).Length - 1);
    }

    [Fact]
    public async Task TaskWithoutProjectRetainsStandaloneBoardLink()
    {
        await using var f = new Fixture();
        f.Handler.Item = f.Handler.Item with { ProjectId = null };
        var html = await f.RenderAsync();
        Assert.Contains($"/projects/boards/{f.Handler.Item.BoardId}?item={f.Handler.Item.WorkItemId}", html);
    }

    [Fact]
    public async Task CollaborationCardShowsBothAgentsActiveSpeakerAndLinkedTask()
    {
        await using var f = new Fixture();
        var partnerId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        f.Handler.Item = f.Handler.Item with { ActivityKind = "Collaboration", EmployeeRole = "Engineer", ProjectId = projectId, CollaborationName = "First playable <plan>",
            Collaborator = new(partnerId, "Casey <script>", "Architect"), TechnicalName = "com.csweet.agent.coordination.turn-requested.v1" };
        var html = await f.RenderAsync();
        Assert.Contains("Collaboration: First playable &lt;plan&gt;", html);
        Assert.Contains($"/projects/{projectId}", html);
        Assert.Contains("Responding now", html);
        Assert.Contains("bridge sending", html);
        Assert.Contains("Morgan is replying", html);
        Assert.Equal(1, html.Split("activity-agent-avatar active").Length - 1);
        Assert.Contains("Casey &lt;script&gt;", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("Architect", html);
        Assert.Contains($"/employees/{partnerId}", html);
        var taskPath = $"/projects/{projectId}?tab=work&amp;board={f.Handler.Item.BoardId}&amp;item={f.Handler.Item.WorkItemId}";
        Assert.Contains(taskPath, html);
        Assert.DoesNotContain("Technical details", html);
        Assert.DoesNotContain("Recent progress", html);
        Assert.DoesNotContain("com.csweet.agent.coordination.turn-requested.v1</code>", html);
        Assert.Contains("Peek at provider stream", html);
        Assert.Equal(2, html.Split($"/employees/{partnerId}").Length - 1); // Portrait and name.
        Assert.Equal(0, f.Handler.FeedRequests);
        await f.ClickAsync("activity-stream-toggle");
        Assert.Equal(2, (await f.HtmlAsync()).Split(taskPath).Length - 1);
        if (Environment.GetEnvironmentVariable("CSWEET_ACTIVITY_CARD_PREVIEW") is string path) await File.WriteAllTextAsync(path, html);
    }

    [Fact]
    public async Task ExpiredCollaborationNeverMarksAgentActive()
    {
        await using var f = new Fixture();
        f.Handler.Item = f.Handler.Item with { ActivityKind = "Collaboration", LeaseExpiresAt = Now.AddMinutes(-1) };
        var html = await f.RenderAsync();
        Assert.Contains("Recovering", html);
        Assert.DoesNotContain("Responding now", html);
        Assert.DoesNotContain("bridge sending", html);
        Assert.DoesNotContain("is replying", html);
        Assert.DoesNotContain("activity-agent-avatar active", html);
    }

    [Fact]
    public async Task QueuedReviewHasSpecificLayoutWithoutInventingTaskLinkOrActiveAgent()
    {
        await using var f = new Fixture();
        f.Handler.Item = f.Handler.Item with { ActivityKind = "Review", State = "Waiting", WorkItemId = null, BoardId = null,
            WaitKind = ActivityWaitKind.AgentQueue, CurrentAction = "En attente de prise en charge" };
        var html = await f.RenderAsync();
        Assert.Contains("Review queued", html);
        Assert.Contains("What&#x27;s needed", html);
        Assert.DoesNotContain("activity-task-link", html);
        Assert.DoesNotContain("Working now", html);
    }

    [Fact]
    public async Task LongLinkedAndStandaloneHeadingsKeepTheirFullEncodedTextForOneTooltip()
    {
        await using var f = new Fixture();
        var title = new string('A', 185) + " <finish>";
        var label = new string('B', 185) + " <review>";
        f.Handler.Items = [f.Handler.Item with { Title = title },
            f.Handler.Item with { Key = "background", WorkItemId = null, BoardId = null, ActivityLabel = label }];
        var html = await f.RenderAsync();
        Assert.Contains(new string('A', 185) + " &lt;finish&gt;</span>", html);
        Assert.Contains(new string('B', 185) + " &lt;review&gt;</span>", html);
        Assert.Equal(1, html.Split("class=\"title-tooltip\"").Length - 1);
        Assert.Equal(0, f.Handler.StreamRequests);
    }

    [Fact]
    public async Task ReleaseReviewShowsActivityScopeAndRuntimeStatusWithoutOpeningStream()
    {
        await using var f = new Fixture();
        var projectId = Guid.NewGuid();
        f.Handler.Item = f.Handler.Item with { ActivityKind = "Review", ActivityLabel = "Technical review",
            Title = "Release: First playable <candidate>", EmployeeName = "Victor Lin", ProjectId = projectId,
            WorkItemId = null, CurrentAction = "Waiting for model response" };
        var html = await f.RenderAsync();
        Assert.Contains("Technical review", html);
        Assert.Contains("Reviewing now", html);
        Assert.Contains("Release: First playable &lt;candidate&gt;", html);
        Assert.Contains("Waiting for model response", html);
        Assert.Contains($"/projects/{projectId}", html);
        Assert.DoesNotContain("Background activity", html);
        Assert.DoesNotContain("activity-task-link", html);
        Assert.Equal(0, f.Handler.FeedRequests);
    }

    [Theory]
    [InlineData("Waiting", "Queued while this employee handles another request")]
    [InlineData("Recovering", "Execution lease expired; awaiting recovery")]
    [InlineData("Unconfirmed", "No task progress reported in the last five minutes")]
    [InlineData("Finalizing", "Agent finished; awaiting workflow result processing")]
    [InlineData("Needs attention", "Agent finished; workflow result processing is delayed")]
    public async Task SpecificActivityNeverImpliesExecutionWhenWaitingOrStale(string state, string action)
    {
        await using var f = new Fixture();
        f.Handler.Item = f.Handler.Item with { ActivityKind = "Review", ActivityLabel = "Technical review",
            WorkItemId = null, State = state, CurrentAction = action };
        var html = await f.RenderAsync();
        Assert.Contains("Technical review", html); Assert.Contains(action, html);
        Assert.DoesNotContain("Reviewing now", html);
        Assert.DoesNotContain("activity-agent-avatar active", html);
    }

    [Fact]
    public async Task CompactRowsShowExecutorWithoutOldDetailsAndLoadDiagnosticsOnlyWhenOpened()
    {
        await using var f = new Fixture();
        var html = await f.RenderAsync();
        Assert.Contains("Keyboard navigation", html); Assert.Contains("Morgan", html);
        Assert.DoesNotContain("Read criteria", html); Assert.DoesNotContain("Updated focus", html);
        Assert.DoesNotContain("data-activity-stream", html);
        Assert.Equal(0, f.Handler.FeedRequests);
        Assert.Contains("aria-pressed=\"true\"", html);
    }

    [Fact]
    public async Task PopoverOrdersFragmentsDeduplicatesReplayAndEncodesUntrustedText()
    {
        await using var f = new Fixture(); await f.RenderAsync();
        await f.ClickAsync("activity-stream-toggle");
        await f.ClickAsync("activity-feed-refresh");
        var html = await f.HtmlAsync();
        Assert.Contains("Provider stream", html);
        Assert.Contains("data-activity-stream", html);
        Assert.Contains("first second &lt;script&gt;", html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("first first", html);
        Assert.Contains("Follow latest", html);
        Assert.Contains("Open work item", html);
        if (Environment.GetEnvironmentVariable("CSWEET_ACTIVITY_PREVIEW") is string path) await File.WriteAllTextAsync(path, html);
    }

    [Fact]
    public async Task FeedAuthorizationRevocationClearsPreviouslyDisplayedEvidence()
    {
        await using var f = new Fixture(); await f.RenderAsync();
        await f.ClickAsync("activity-stream-toggle");
        f.Handler.Forbidden = true;
        await f.ClickAsync("activity-feed-refresh");
        var html = await f.HtmlAsync();
        Assert.DoesNotContain("first second", html);
        Assert.Contains("access has changed", html);
    }

    [Fact]
    public async Task StreamToggleClosesAndUnauthorizedCardsDoNotFetchEvidence()
    {
        await using var f = new Fixture(); await f.RenderAsync();
        await f.ClickAsync("activity-stream-toggle");
        Assert.Contains("first second", await f.HtmlAsync());
        await f.ClickAsync("activity-stream-toggle");
        Assert.DoesNotContain("data-activity-stream", await f.HtmlAsync());
        var reads = f.Handler.FeedRequests;
        f.Handler.Item = f.Handler.Item with { CanInspect = false };
        await f.ClickAsync("activity-refresh");
        await f.ClickAsync("activity-stream-toggle");
        Assert.Contains("do not have access", await f.HtmlAsync());
        Assert.Equal(reads, f.Handler.FeedRequests);
    }

    [Fact]
    public async Task RestoringAccessRestartsDiscoveryForTheSameAttemptWithoutDuplicatingSubscriptions()
    {
        await using var f = new Fixture();
        var original = f.Handler.Item;
        await f.RenderAsync();
        await f.ClickAsync("activity-stream-toggle");
        Assert.Equal(1, f.Handler.Discoveries);

        f.Handler.Item = original with { CanInspect = false };
        await f.ClickAsync("activity-refresh");
        Assert.DoesNotContain("first second", await f.HtmlAsync());
        Assert.Equal(1, f.Handler.FeedRequests);

        f.Handler.Item = original;
        f.Handler.DiscoveredRun = Guid.NewGuid();
        await f.ClickAsync("activity-refresh");
        await f.ClickAsync("activity-refresh");
        Assert.Equal(2, f.Handler.Discoveries);
        Assert.Equal(1, f.Handler.StreamRequests);
        var html = await f.HtmlAsync();
        Assert.Contains("model-inspection", html);
        Assert.Contains("first second", html);
    }

    [Fact]
    public async Task WaitingReasonIsIndependentOfActionWording()
    {
        await using var f = new Fixture();
        f.Handler.Item = f.Handler.Item with { WorkItemId = null, State = "Waiting",
            WaitKind = ActivityWaitKind.Approval, CurrentAction = "Queued behind a decision" };
        Assert.Contains("Awaiting approval", await f.RenderAsync());
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider services;
        private readonly ActivityRenderer renderer;
        private readonly TestConnection realtime = new();
        public Handler Handler { get; } = new();

        private readonly TestClock clock = new();
        public Fixture(bool interactive = false, Guid? organization = null)
        {
            var registrations = new ServiceCollection().AddLogging();
            registrations.AddMudServices();
            registrations.AddCSweetLocalization();
            registrations.AddSingleton<IJSRuntime, NoJavaScript>();
            registrations.AddSingleton<NavigationManager, Navigation>();
            registrations.AddSingleton(new HttpClient(Handler) { BaseAddress = new Uri("http://localhost") });
            registrations.AddScoped<IModelInspectionClient, ModelInspectionClient>();
            registrations.AddScoped<ICurrentActivityClient, CurrentActivityClient>();
            registrations.AddSingleton<IActivityRealtime>(realtime);
            registrations.AddSingleton<TimeProvider>(clock);
            services = registrations.BuildServiceProvider();
            renderer = new(services, services.GetRequiredService<ILoggerFactory>(), interactive, organization ?? Guid.NewGuid());
        }

        public Task<string> RenderAsync() => renderer.Dispatcher.InvokeAsync(renderer.RenderAsync);
        public Task<string> SetAttentionAsync(IReadOnlyList<AttentionEntry> entries) =>
            renderer.Dispatcher.InvokeAsync(() => renderer.SetAttentionAsync(entries));
        public Task OnRendererAsync(Func<Task> work) => renderer.Dispatcher.InvokeAsync(work);
        public Task ClickAsync(string value, string attribute = "class") =>
            renderer.Dispatcher.InvokeAsync(() => renderer.ClickAsync(attribute, value));
        public Task<string> HtmlAsync() => renderer.Dispatcher.InvokeAsync(renderer.Html);
        public Task DisconnectAsync() => renderer.Dispatcher.InvokeAsync(realtime.Disconnect);
        public Task ReconnectAsync() => renderer.Dispatcher.InvokeAsync(() =>
        {
            realtime.Reconnect();
            clock.FireRefresh();
        });
        public Task SetLanguageAsync(string code) => services.GetRequiredService<AppCulture>().SetLanguageAsync(code);
        public async ValueTask DisposeAsync() { await ((IAsyncDisposable)renderer).DisposeAsync(); await services.DisposeAsync(); }
    }

    private sealed class TestClock : TimeProvider
    {
        private Action? refresh;
        public override DateTimeOffset GetUtcNow() => Now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (period == Timeout.InfiniteTimeSpan) refresh = () => callback(state);
            return new Timer(callback, state, Timeout.Infinite, Timeout.Infinite);
        }
        public void FireRefresh()
        {
            var pending = Interlocked.Exchange(ref refresh, null);
            Assert.NotNull(pending);
            pending();
        }
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    private sealed class TestConnection : IActivityRealtime
    {
        public bool IsConnected { get; private set; } = true;
        public event Action<AppRealtimeEventEnvelope>? EventReceived { add { } remove { } }
        public event Action? Connected { add { } remove { } }
        public event Action? Reconnected;
        public void Reconnect() { IsConnected = true; Reconnected?.Invoke(); }
        public event Action? Disconnected;
        public void Disconnect() { IsConnected = false; Disconnected?.Invoke(); }
    }

#pragma warning disable BL0006 // Dispatch the actual button handlers in the rendered Blazor tree.
    private sealed class ActivityRenderer(IServiceProvider services, ILoggerFactory logs, bool interactive, Guid organization) : StaticHtmlRenderer(services, logs)
    {
        protected override RendererInfo RendererInfo { get; } = new("ActivityTest", interactive);
        private int _root;
        public async Task<string> SetAttentionAsync(IReadOnlyList<AttentionEntry> entries)
        {
            await RenderRootComponentAsync(_root, ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CurrentActivity.Attention)] = entries
            }));
            return Html();
        }

        public async Task<string> RenderAsync()
        {
            _root = AssignRootComponentId(InstantiateComponent(typeof(CurrentActivity)));
            await RenderRootComponentAsync(_root, ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CurrentActivity.OrganizationId)] = organization
            }));
            return Html();
        }

        public string Html()
        {
            using var output = new StringWriter();
            WriteComponentHtml(_root, output);
            return output.ToString();
        }

        public Task ClickAsync(string attribute, string value)
        {
            var handler = FindButton(_root, attribute, value);
            Assert.True(handler.HasValue, $"No button with {attribute}={value}");
            return DispatchEventAsync(handler.Value, null, new MouseEventArgs());
        }

        private ulong? FindButton(int component, string attribute, string value)
        {
            var frames = GetCurrentRenderTreeFrames(component);
            for (var i = 0; i < frames.Count; i++)
            {
                var frame = frames.Array[i];
                if (frame.FrameType == RenderTreeFrameType.Component &&
                    FindButton(frame.ComponentId, attribute, value) is ulong child) return child;
                if (frame.FrameType != RenderTreeFrameType.Element || frame.ElementName != "button") continue;
                var attributes = frames.Array.Skip(i + 1).TakeWhile(f => f.FrameType == RenderTreeFrameType.Attribute).ToArray();
                if (attributes.Any(f => f.AttributeName == attribute && f.AttributeValue?.ToString() == value))
                    return attributes.Single(f => f.AttributeName == "onclick").AttributeEventHandlerId;
            }
            return null;
        }
    }
#pragma warning restore BL0006

    private sealed class Handler : HttpMessageHandler
    {
        public IReadOnlyList<CurrentActivityItem>? Items { get; set; }
        public IReadOnlyList<CurrentActivityItem>? ProjectsItems { get; set; }
        public List<int> ListOffsets { get; } = [];
        public int? BlockedOffset { get; set; }
        public TaskCompletionSource BlockedRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int FeedRequests { get; private set; }
        public int Discoveries { get; private set; }
        public Guid? DiscoveredRun { get; set; }
        public int StreamRequests { get; private set; }
        public bool Forbidden { get; set; }
        public bool ListForbidden { get; set; }
        private readonly Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        public CurrentActivityItem Item { get; set; } = new("task:1", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
            Guid.NewGuid(), "Morgan", "Keyboard navigation", "ENG-142", "Project", "Customer portal", "Executing", "Running checks",
            Now, Now, Now.AddMinutes(3), "Test provider", "test-model", true,
            [new("a", "Progress", "Read criteria", Now.AddMinutes(-2)), new("b", "Progress", "Updated focus", Now.AddMinutes(-1))]);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            object result;
            if (request.RequestUri!.AbsolutePath.EndsWith("/model-inspection/runs"))
            {
                Discoveries++;
                result = DiscoveredRun is Guid run ? new[] { new ModelRunSummary(run, "test-model", "Running", Now, null) } : Array.Empty<ModelRunSummary>();
            }
            else if (request.RequestUri.AbsolutePath.EndsWith("/stream"))
            {
                StreamRequests++;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            else if (request.RequestUri.AbsolutePath.Contains("/model-inspection/") && (Item.InspectionRunId ?? DiscoveredRun) is Guid id)
            {
                result = new ModelRunEvidenceResponse(id, "Interrupted", "test-model", Guid.NewGuid(),
                    Item.StartedAt, Now, 200, null, null, null, null, "test", [], true);
            }
            else if (request.RequestUri.AbsolutePath.EndsWith("/feed"))
            {
                FeedRequests++;
                if (Forbidden) return new HttpResponseMessage(HttpStatusCode.Forbidden);
                result = new CurrentActivityFeedPage([
                    new(second, 1, "reasoning", "Reasoning", "Provider reasoning", "second <script>", Now, true, 2),
                    new(first, 2, "reasoning", "Reasoning", "Provider reasoning", "first ", Now, true, 1)], 2, false, false, false);
            }
            else
            {
                var offset = int.Parse(request.RequestUri.Query.TrimStart('?').Split('&').Single(x => x.StartsWith("offset=", StringComparison.Ordinal))["offset=".Length..]);
                if (ListForbidden) return new HttpResponseMessage(HttpStatusCode.Forbidden);
                ListOffsets.Add(offset);
                if (BlockedOffset == offset)
                {
                    BlockedRead.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                var items = request.RequestUri.Query.Contains("projectsOnly=true", StringComparison.Ordinal) ? ProjectsItems ?? Items ?? [Item] : Items ?? [Item];
                var page = items.Skip(offset).Take(50).ToArray();
                result = new CurrentActivityPage(Now, items.Count, page, offset + page.Length < items.Count ? offset + page.Length : null);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result, result.GetType()) };
        }
    }
    private sealed class Navigation : NavigationManager { public Navigation() => Initialize("http://localhost/", "http://localhost/"); protected override void NavigateToCore(string uri, bool forceLoad) { } }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => ValueTask.FromResult(default(T)!);
    }
}
