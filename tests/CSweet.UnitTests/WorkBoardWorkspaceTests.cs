using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using CSweet.Contracts.WorkManagement;
using CSweet.UI.Components.WorkBoards;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;
using Wire = CSweet.WorkManagement.Contracts;
using CSweet.UI.Localization;

namespace CSweet.UnitTests;

public sealed class WorkBoardWorkspaceTests
{
    [Fact]
    public async Task AllWorkShowsCancelledStateEvenWhenAHistoricalColumnIsStale()
    {
        var cancelled=Item("Consolidated review") with {Status="Cancelled"};
        var detail=Detail([cancelled],[]);
        var (html,_)=await Render(detail with {Columns=[new(ColumnId,"Ready","ToDo",0,"HardLimit",12)]},[]);
        Assert.Contains("Consolidated review",html);
        Assert.Matches("class=\"ticket-context\" title=\"Cancelled\"[^>]*>Cancelled</span>",html);
    }
    [Fact]
    public async Task ProjectSprintShowsGoalAndBlockedWorkFirstOnMobile()
    {
        var sprint = Sprint("Active");
        var prerequisite = Item("Collect input trace", sprint.Id);
        var blocked = Item("Restore keyboard focus", sprint.Id) with
        {
            Status = "Blocked", BlockReason = "Waiting for QA", AssignedDisplayName = "Adrian Park",
            DependencyItemIds = [prerequisite.Id], Identifier = "GAME-2"
        };
        var detail = Detail([prerequisite, blocked], [WorkSprintActions.Read]);
        var (html, _) = await Render(detail, [sprint], embedded: true);
        Assert.Contains("Deliver the core loop", html);
        Assert.Contains("board-picker", html);
        var list = html.Split("class=\"mobile-work\"")[1].Split("class=\"workflow-columns\"")[0];
        Assert.True(list.IndexOf(blocked.Title, StringComparison.Ordinal) < list.IndexOf(prerequisite.Title, StringComparison.Ordinal));
        Assert.Contains("Waiting for QA", list);
        Assert.Contains("Adrian Park", list);
        Assert.Contains("class=\"ticket-title\"", list);
        Assert.Contains("class=\"ticket-context\"", list);
        Assert.DoesNotContain("dependency-link", list);
        Assert.DoesNotContain("ticket-drag", list);
        Assert.DoesNotContain("mobile-work", (await Render(detail, [sprint])).Html);
        if (Environment.GetEnvironmentVariable("CSWEET_DETAIL_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, "project-sprint.html"), html);
    }

    private static readonly Guid BoardId = Guid.NewGuid(), ColumnId = Guid.NewGuid();

    [Fact]
    public async Task SprintCountsAllFourCardsAndFiltersDependencyWaitsIndependentlyOfBlockers()
    {
        var sprint = Sprint("Active") with { ItemCount = 1, CompletedItemCount = 0, PlannedPoints = 2 };
        var prior = Item("Earlier task", Guid.NewGuid()) with { Status = "Completed" };
        var task = Item("Build candidate", sprint.Id) with
        {
            Status = "Running", EstimatePoints = 2, Identifier = "GAME-16", DependencyItemIds = [prior.Id]
        };
        WorkBoardItemResponse Review(int number, Guid predecessor) => Item($"Review {number}", sprint.Id) with
        {
            Identifier = $"GAME-{number}", Status = "Backlog", DependencyItemIds = [predecessor],
            TypeKey = Wire.WorkItemTypeKeys.WorkflowTicketV1, ExecutionMode = Wire.WorkItemExecutionModes.Container,
            Planning = new Wire.WorkItemPlanningSpecification([], []) { Workflow = new([]) },
            InputWaitReason = "Waiting for predecessor tickets", EstimatePoints = 99
        };
        var first = Review(17, task.Id);
        var second = Review(18, first.Id);
        var last = Review(19, second.Id);
        var cancelled = Review(20, task.Id) with { Status = "Cancelled" };
        async Task<string> Board(WorkTicketHold? filter = null) => WebUtility.HtmlDecode((await Render(
            Detail([prior, task, first, second, last, cancelled], [WorkSprintActions.Read, WorkItemActions.Read]),
            [sprint], embedded: true, filter: filter)).Html);

        var html = await Board();
        Assert.Contains("0 / 4 · Sprint completion", html);
        Assert.Contains("All · 4", html);
        Assert.Contains("Waiting on dependencies · 3", html);
        Assert.Contains("Blocked · 0", html);
        Assert.Contains("0 need attention", html);
        Assert.DoesNotContain("Waiting for input", html);
        Assert.DoesNotContain("99 pts", html);
        Assert.Contains("2 pts", html);
        Assert.DoesNotContain("Review 20", html);
        Assert.Equal(3, html.Split("class=\"workflow-columns\"")[1].Split("class=\"ticket-wait\"").Length - 1);

        first = first with { BlockReason = "Missing access" };
        var waiting = await Board(WorkTicketHold.Dependencies);
        Assert.Contains("Waiting on dependencies · 2", waiting);
        Assert.Contains("Blocked · 1", waiting);
        Assert.DoesNotContain("Review 17", waiting);
        Assert.Contains("Review 18", waiting);
        Assert.Contains("Review 19", waiting);
        var blocked = await Board(WorkTicketHold.Blocked);
        Assert.Contains("Missing access", blocked);
        Assert.DoesNotContain("Review 18", blocked);
        Assert.Contains("0 / 4 · Sprint completion", blocked);

        task = task with { Status = "Completed" };
        first = first with { BlockReason = null, Status = "Ready", InputWaitReason = null };
        var updated = await Board();
        Assert.Contains("1 / 4 · Sprint completion", updated);
        Assert.Contains("value=\"25\"", updated);
        Assert.Contains("Waiting on dependencies · 2", updated);
        Assert.Contains("Blocked · 0", updated);
    }

    [Fact]
    public async Task CompactSprintCardsKeepFullTitleForTooltipAndOmitPrerequisiteLinks()
    {
        var sprint = Sprint("Active") with { Name = "Production Sprint 4" };
        var reviewId = Guid.NewGuid();
        var inputs = Enumerable.Range(32, 4).Select(number => Item($"Correction {number}", sprint.Id) with
        {
            Identifier = $"GAME-{number}", Status = "Ready", AssignedDisplayName = "Adrian Silva"
        }).ToArray();
        inputs[0] = inputs[0] with
        {
            ColumnId = reviewId, Title = "Correct: Move paddle with mouse and arrow keys",
            EstimatePoints = 2, AssignedDisplayName = "Victor Lin", AssignedInstallationId = Guid.NewGuid()
        };
        inputs[1] = inputs[1] with { Title = "Correct: Score and build combos on brick breaks", EstimatePoints = 5 };
        inputs[2] = inputs[2] with { Title = "Correct: Proceed or restart from next-level state into serve" };
        inputs[3] = inputs[3] with { Title = "Correct: Fresh-run restart from game over and pause " + new string('x', 120) };
        var waiting = Item("Prepare corrective inputs", sprint.Id) with
        {
            Identifier = "GAME-36", Status = "Ready", AssignedDisplayName = "Gabriel Reyes", AssignedInstallationId = Guid.NewGuid(),
            DependencyItemIds = inputs.Select(x => x.Id).ToArray(), EstimatePoints = null
        };
        var board = Detail([waiting, .. inputs], [WorkSprintActions.Read, WorkItemActions.Move]) with
        {
            Columns = [new(ColumnId, "Ready", "ToDo", 0, "None", null), new(reviewId, "Technical Review", "InProgress", 1, "HardLimit", 8)]
        };
        var (html, _) = await Render(board, [sprint], embedded: true);
        var lanes = html.Split("class=\"workflow-columns\"")[1];
        var card = lanes.Split("</article>")[0];
        Assert.Contains("icon-only", card);
        Assert.Contains(">#36</span>", card);
        Assert.Contains("data-priority=\"High\"", card);
        Assert.Contains("draggable=\"true\"", card);
        Assert.Contains("Gabriel Reyes", card);
        Assert.Contains("person-portrait", card);
        Assert.DoesNotContain(" pts", card);
        Assert.DoesNotContain("ticket-context", card);
        Assert.DoesNotContain("ticket-column-status", lanes);
        Assert.DoesNotContain("ticket-evidence-footer", html);
        Assert.DoesNotContain("dependency-link", html);
        Assert.DoesNotContain("Waiting for Correct", html);
        Assert.Contains($"data-full-title=\"{inputs[3].Title}\"", lanes);
        Assert.Contains("2 pts", lanes);
        if (Environment.GetEnvironmentVariable("CSWEET_DETAIL_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, "compact-sprint.html"), html);
    }

    [Fact]
    public async Task LeadershipTabUsesSharedCardsAndKeepsCommitmentsOutOfDeliveryViews()
    {
        var sprint = Sprint("Active");
        var owner = Guid.NewGuid();
        var conversation = Guid.NewGuid();
        var longTitle = "Resolve project planning " + new string('x', 250);
        WorkBoardLinkedCommitmentResponse Commitment(string title, string status) => new(
            Guid.NewGuid(), owner, "Team Lead", title, status, null, null, null, null, null, DateTimeOffset.UtcNow);
        var board = Detail([Item("Delivery ticket", sprint.Id)], [WorkSprintActions.Read, WorkItemActions.Create, WorkItemActions.Move]) with
        {
            LinkedCommitments =
            [
                Commitment("Estimate scope", "Ready"),
                Commitment("Reconcile staffing", "Running") with
                {
                    CanStop = true, CoordinationRevision = 2, CoordinationSessionId = Guid.NewGuid(), ConversationId = conversation
                },
                Commitment("Confirm availability", "Ready") with { NextReviewAt = DateTimeOffset.UtcNow },
                Commitment(longTitle, "Failed") with
                {
                    BlockReason = "Awaiting evidence", CanRetry = true, CoordinationRevision = 3, CoordinationSessionId = Guid.NewGuid(), ConversationId = conversation
                },
                Commitment("Review completed", "Completed")
            ]
        };
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddCSweetLocalization();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton(new HttpClient { BaseAddress = new Uri("http://localhost/") });
        var activator = new WorkspaceActivator();
        services.AddSingleton<IComponentActivator>(activator);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var rendered = await renderer.RenderComponentAsync<WorkBoardWorkspace>(Parameters());
            var html = rendered.ToHtmlString();
            Assert.Contains("Leadership work</button>", html);
            Assert.Contains("Delivery ticket", html);
            Assert.DoesNotContain("Reconcile staffing", html);

            await SelectView(WorkBoardView.All);
            Assert.DoesNotContain("Reconcile staffing", rendered.ToHtmlString());

            await SelectView(WorkBoardView.Leadership);
            html = rendered.ToHtmlString();
            Assert.Matches("aria-current=\"page\"[^>]*>Leadership work</button>", html);
            Assert.DoesNotContain("Delivery ticket", html);
            Assert.DoesNotContain("New work item", html);
            Assert.DoesNotContain("ticket-drag", html);
            Assert.Contains("2 need attention", html);
            Assert.Contains("Estimate scope", Column("ToDo"));
            Assert.Contains("Reconcile staffing", Column("InProgress"));
            Assert.Contains("Confirm availability", Column("Waiting"));
            Assert.Contains("Awaiting evidence", Column("Blocked"));
            Assert.Contains("Review completed", Column("Done"));
            Assert.Contains("class=\"ticket-open\"", Column("Blocked"));
            Assert.Contains(WorkBoardWorkspacePresentation.CardText(longTitle, 120), WebUtility.HtmlDecode(Column("Blocked")));
            Assert.DoesNotContain($">{longTitle}<", Column("Blocked"));
            Assert.Contains(">Retry</button>", Column("Blocked"));
            Assert.Contains(">Stop</button>", Column("InProgress"));
            Assert.Contains($"/communications/{conversation:D}?perspective={owner:D}", Column("InProgress"));
            if (Environment.GetEnvironmentVariable("CSWEET_DETAIL_PREVIEWS") is string path)
                await File.WriteAllTextAsync(Path.Combine(path, "leadership-board-component.html"), html);

            board = board with { LinkedCommitments = [] };
            await activator.Workspace!.SetParametersAsync(Parameters());
            html = rendered.ToHtmlString();
            Assert.DoesNotContain("Leadership work", html);
            Assert.Contains("Delivery ticket", html);

            string Column(string status)
            {
                var start = html.IndexOf($"data-column=\"{status}\"", StringComparison.Ordinal);
                Assert.True(start >= 0, $"Missing column {status}");
                return html[start..html.IndexOf("</section>", start, StringComparison.Ordinal)];
            }
        });

        ParameterView Parameters() => ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(WorkBoardWorkspace.Detail)] = board,
            [nameof(WorkBoardWorkspace.Sprints)] = new[] { sprint }
        });

        async Task SelectView(WorkBoardView view)
        {
            await (Task)typeof(WorkBoardWorkspace).GetMethod("SelectViewAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(activator.Workspace, [view])!;
            await activator.Workspace!.SetParametersAsync(Parameters());
        }
    }

    [Fact]
    public async Task CardsKeepStructuredMentionsAndResolvePrerequisitesWithoutListingThemOnTheBoard()
    {
        var sprint = Sprint("Active");
        const string storyTitle = "Build the first playable level with a complete scoring and restart loop";
        const string rootTitle = "Scaffold the rendering pipeline and configure frame timing for all supported displays";
        const string childTitle = "Layout with @Adrian";
        const string storyKey = "roadmap-epic-1.story-1";
        const string rootKey = storyKey + ".task-1";
        const string childKey = storyKey + ".task-3";
        var story = Item($"[{storyKey}] {storyTitle}") with
        {
            Identifier = "GAME-10", Kind = "Story", Status = "Ready"
        };
        var root = Item($"[{rootKey}] {rootTitle}", sprint.Id) with
        {
            Identifier = "GAME-11", Status = "Blocked",
            ProposalProvenance = new(Guid.NewGuid(), "digest", rootKey)
        };
        var middle = Item("[QA] Scene graph", sprint.Id) with { Identifier = "GAME-14", Status = "Ready", DependencyItemIds = [root.Id] };
        var mentionId = Guid.NewGuid();
        var child = Item($"[{childKey}] {childTitle}", sprint.Id) with
        {
            Identifier = "GAME-15", ParentItemId = story.Id, Status = "Ready", DependencyItemIds = [middle.Id],
            ProposalProvenance = new(Guid.NewGuid(), "digest", childKey),
            Mentions = [new(mentionId, "Adrian", "Agent", Wire.WorkItemMentionFields.Title,
                childKey.Length + 3 + "Layout with ".Length, "@Adrian".Length, "@Adrian")]
        };
        var board = Detail([story, root, middle, child], [WorkSprintActions.Read]);
        var (html, _) = await Render(board with { Board = board.Board with { WorkstreamId = Guid.NewGuid() } }, [sprint]);
        html = WebUtility.HtmlDecode(html);
        var dependencyLabel = $"Waiting for {rootTitle} (Blocked)";
        Assert.Contains($"data-full-title=\"{childTitle}\"", html);
        Assert.Matches($"data-organization-user-id=\"{mentionId:D}\"[^>]*>@Adrian</span>", html);
        Assert.DoesNotContain(storyTitle, html);
        Assert.DoesNotContain(dependencyLabel, html);
        Assert.DoesNotContain("ticket-dependency-label", html);
        Assert.Equal(dependencyLabel, WorkBoardWorkspacePresentation.DependencyWait(child, [root, middle, child]));
        Assert.DoesNotContain(storyKey, html);
        Assert.Contains("[QA] Scene graph", html);
        Assert.DoesNotContain("Story GAME-10", html);
        Assert.DoesNotContain("Waiting for GAME-11", html);
        Assert.DoesNotContain("Waiting for prerequisites", html);
        Assert.Equal("Waiting for [QA] Scene graph (Ready)", WorkBoardWorkspacePresentation.DependencyWait(child, [root with { Status = "Completed" }, middle, child]));
        Assert.Null(WorkBoardWorkspacePresentation.DependencyWait(child, [root with { Status = "Completed" }, middle with { Status = "Completed" }, child]));
        Assert.Null(WorkBoardWorkspacePresentation.DependencyWait(child with { Status = "Completed" }, [root, middle, child]));
    }

    [Fact]
    public void UnknownCancelledAndCyclicPrerequisitesNeverLookRunnable()
    {
        var item = Item("Work") with { Status = "Ready", DependencyItemIds = [Guid.NewGuid()] };
        Assert.Contains("outside this view", WorkBoardWorkspacePresentation.DependencyWait(item, [item]));
        var cancelled = Item("Cancelled") with { Status = "Cancelled" };
        item = item with { DependencyItemIds = [cancelled.Id] };
        Assert.Contains("Cancelled", WorkBoardWorkspacePresentation.DependencyWait(item, [item, cancelled]));
        var cycle = cancelled with { Status = "Ready", DependencyItemIds = [item.Id] };
        Assert.Contains("cycle", WorkBoardWorkspacePresentation.DependencyWait(item, [item, cycle]));
    }

    [Fact]
    public void CardTextCapsIncludeEllipsisAndPreserveUnicodeTextElements()
    {
        Assert.Equal("Short title", WorkBoardWorkspacePresentation.CardText("Short title", 11));
        Assert.Equal("1234…", WorkBoardWorkspacePresentation.CardText("123456", 5));
        Assert.Equal("👩‍💻e\u0301…", WorkBoardWorkspacePresentation.CardText("👩‍💻e\u0301AB", 3));
        Assert.Equal("…", WorkBoardWorkspacePresentation.CardText("Long", 1));
        Assert.Equal(string.Empty, WorkBoardWorkspacePresentation.CardText(null));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkBoardWorkspacePresentation.CardText("Text", 0));
    }

    [Fact]
    public async Task CardsOmitRepetitiveExecutionStageMetadata()
    {
        var sprint = Sprint("Active");
        var item = Item("Pipeline validation", sprint.Id);
        var stageKey = new string('a', 250);
        var executionItem = ExecutionItem(item, "") with { CurrentStageKey = stageKey, Status = "Pending" };
        var execution = new Wire.WorkSprintExecutionResponse(Guid.NewGuid(), BoardId, sprint.Id, Guid.NewGuid(), Guid.NewGuid(), "Active", 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, [executionItem]);
        var (html, _) = await Render(Detail([item], [WorkSprintActions.Read, WorkOrchestrationActions.Read]), [sprint], HttpStatusCode.OK, execution);

        Assert.Contains("Pipeline validation", html);
        Assert.DoesNotContain("Next action", html);
        Assert.DoesNotContain(stageKey, html);
    }

    [Fact]
    public async Task FocusedCardShowsRevisionLinksOutsideTheOpenTicketButton()
    {
        var sprint = Sprint("Active") with { Name = "Production Sprint 2" };
        var item = Item("[prisma-feasibility] Pipeline & architecture validation", sprint.Id) with { AssignedDisplayName = "Victor Lin", EstimatePoints = 6 };
        var artifact = Guid.NewGuid(); var revision = Guid.NewGuid();
        var evidence = new Wire.WorkExecutionEvidence("artifact-revision", "video-game.technical-design.v1",
            System.Text.Json.JsonSerializer.Serialize(new { artifactId = artifact, revisionId = revision, sha256 = "hash-hidden-from-card" }));
        var outcome = new Wire.WorkExecutionOutcomeV1(Guid.NewGuid(), Guid.NewGuid(), "Completed", "accepted", "Reviewed", default, [evidence], []);
        var stage = new Wire.WorkStageExecutionResponse(Guid.NewGuid(), "review", "Agent", 1, "Completed", "Agent", null, null, null, 1, null, null, null, null, DateTimeOffset.UtcNow)
        { LatestOutcome = outcome with { Output = System.Text.Json.JsonSerializer.SerializeToElement(new { }) } };
        var executionItem = ExecutionItem(item, "") with { CurrentStageKey = "specialist-execution", Status = "Pending", Stages = [stage] };
        var execution = new Wire.WorkSprintExecutionResponse(Guid.NewGuid(), BoardId, sprint.Id, Guid.NewGuid(), Guid.NewGuid(), "Active", 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, [executionItem]);
        var (html, requests) = await Render(Detail([item], [WorkSprintActions.Read, WorkOrchestrationActions.Read, WorkSprintActions.ManageScope, WorkItemActions.Create]), [sprint], HttpStatusCode.OK, execution);
        Assert.Single(requests);
        Assert.Contains("1 document revision", html);
        Assert.Contains("class=\"evidence-count\"", html);
        Assert.Contains("aria-expanded=\"false\"", html);
        Assert.Contains("class=\"ticket-evidence\" hidden", html);
        Assert.Contains("6 pts", html);
        Assert.Contains($"revision={revision:D}", html);
        Assert.Contains("Technical Design", html);
        Assert.DoesNotContain("hash-hidden-from-card", html);
        var start = html.IndexOf("class=\"ticket-open\"", StringComparison.Ordinal);
        var end = html.IndexOf("</button>", start, StringComparison.Ordinal);
        Assert.DoesNotContain("<a ", html[start..end]);
        if (Environment.GetEnvironmentVariable("CSWEET_DETAIL_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, "focused-card-component.html"), html);
    }

    [Fact]
    public void SelectSprintPrefersActiveThenPausedAndPreservesExplicitPastSelection()
    {
        var active = Sprint("Active"); var paused = Sprint("Paused"); var past = Sprint("Completed"); var planned = Sprint("Planned");
        Assert.Equal(active.Id, WorkBoardWorkspacePresentation.SelectSprint([past, paused, planned, active], null));
        Assert.Equal(paused.Id, WorkBoardWorkspacePresentation.SelectSprint([planned, paused], null));
        Assert.Equal(past.Id, WorkBoardWorkspacePresentation.SelectSprint([active, past], past.Id));
        Assert.Equal(active.Id, WorkBoardWorkspacePresentation.SelectSprint([active], Guid.NewGuid()));
        Assert.Null(WorkBoardWorkspacePresentation.SelectSprint([planned, past], null));
    }

    [Theory]
    [InlineData("automatic")]
    [InlineData("deep-link")]
    [InlineData("dropdown")]
    [InlineData("history")]
    public async Task RefreshFollowsActiveSprintUnlessUserExplicitlySelectedOne(string selection)
    {
        var first = Sprint("Planned") with { Name = "First" };
        var next = Sprint("Planned") with { Name = "Next" };
        var board = Detail([Item("First sprint ticket", first.Id), Item("Next sprint ticket", next.Id)], [WorkSprintActions.Read]);
        var services = new ServiceCollection().AddLogging(); services.AddMudServices(); services.AddCSweetLocalization();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton(new HttpClient { BaseAddress = new Uri("http://localhost/") });
        var activator = new WorkspaceActivator();
        services.AddSingleton<IComponentActivator>(activator);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var rendered = await renderer.RenderComponentAsync<WorkBoardWorkspace>(Parameters([first, next]));
            if (selection == "deep-link") Assert.Contains("First sprint ticket", rendered.ToHtmlString());
            else Assert.Contains("No active sprint", rendered.ToHtmlString());
            first = first with { Status = "Active" };
            await activator.Workspace!.SetParametersAsync(Parameters([first, next]));
            Assert.Contains("First sprint ticket", rendered.ToHtmlString());
            if (selection == "dropdown")
                await InvokeAsync("SelectSprintAsync", new ChangeEventArgs { Value = first.Id.ToString() });
            if (selection == "history") await InvokeAsync("OpenSprintAsync", first.Id);

            first = first with { Status = "Completed" };
            next = next with { Status = "Active" };
            await activator.Workspace.SetParametersAsync(Parameters([first, next]));
            Assert.Contains(selection == "automatic" ? "Next sprint ticket" : "First sprint ticket", rendered.ToHtmlString());
            Assert.DoesNotContain(selection == "automatic" ? "First sprint ticket" : "Next sprint ticket", rendered.ToHtmlString());

            // The Active sprint tab explicitly resumes following, including after a deep link.
            await InvokeAsync("SelectViewAsync", WorkBoardView.Sprint);
            await activator.Workspace.SetParametersAsync(Parameters([first, next]));
            Assert.Contains("Next sprint ticket", rendered.ToHtmlString());
            next = next with { Status = "Paused" };
            await activator.Workspace.SetParametersAsync(Parameters([first, next]));
            Assert.Contains("Next sprint ticket", rendered.ToHtmlString());
            next = next with { Status = "Completed" };
            await activator.Workspace.SetParametersAsync(Parameters([first, next]));
            Assert.Contains("No active sprint", rendered.ToHtmlString());
            Assert.DoesNotContain("Next sprint ticket", rendered.ToHtmlString());
        });

        ParameterView Parameters(IReadOnlyList<WorkSprintResponse> sprints) => ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(WorkBoardWorkspace.Detail)] = board,
            [nameof(WorkBoardWorkspace.Sprints)] = sprints,
            [nameof(WorkBoardWorkspace.InitialSprintId)] = selection == "deep-link" ? first.Id : null
        });
        Task InvokeAsync(string method, object argument) => (Task)typeof(WorkBoardWorkspace)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(activator.Workspace, [argument])!;
    }

    private sealed class WorkspaceActivator : IComponentActivator
    {
        public WorkBoardWorkspace? Workspace { get; private set; }
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)Activator.CreateInstance(type)!;
            if (component is WorkBoardWorkspace workspace) Workspace = workspace;
            return component;
        }
    }

    [Fact]
    public async Task AwaitingAcceptanceShowsWorkflowAndComputeAccessAlongsideCompletedTasks()
    {
        var sprint = Sprint("AwaitingAcceptance") with { ItemCount = 1, CompletedItemCount = 1 };
        var task = Item("Finished task", sprint.Id) with { Status = "Completed" };
        var ticket = Item("Increment acceptance", sprint.Id) with
        {
            TypeKey = Wire.WorkItemTypeKeys.WorkflowTicketV1, ExecutionMode = Wire.WorkItemExecutionModes.Container,
            Planning = new Wire.WorkItemPlanningSpecification([], []) { Workflow = new([]) },
            Status = "WaitingForApproval", WaitingForCompute = true, InputWaitReason = "Restore needs permission."
        };
        var (html, _) = await Render(Detail([task, ticket], [WorkSprintActions.Read]), [sprint], HttpStatusCode.OK);
        Assert.Contains("Finished task", html);
        Assert.Contains("Increment acceptance", html);
        Assert.Contains("1 / 2 complete", html);
        Assert.Contains("Awaiting Acceptance", html);
        Assert.Contains($">{sprint.Name}</button>", html);
        Assert.DoesNotContain(">Active sprint</button>", html);
        Assert.Contains("Restore needs permission.", html);
        Assert.Contains("/compute?tab=instances", html);
        Assert.DoesNotContain("No active sprint", html);
        Assert.Empty(WorkBoardWorkspacePresentation.ScopeItems([ticket], WorkBoardView.Backlog, null));
    }

    [Fact]
    public void SprintAndBacklogScopesDoNotMixUnscheduledPlannedAndFinishedWork()
    {
        var sprint = Sprint("Active"); var planned = Sprint("Planned");
        var current = Item("Current", sprint.Id); var future = Item("Future", planned.Id);
        var backlog = Item("Backlog"); var done = Item("Unscheduled done") with { Status = "Completed" };
        var cancelled = Item("Cancelled") with { Status = "Cancelled" };
        WorkBoardItemResponse[] items = [current, future, backlog, done, cancelled];
        Assert.Equal([current], WorkBoardWorkspacePresentation.ScopeItems(items, WorkBoardView.Sprint, sprint.Id));
        Assert.Equal([backlog], WorkBoardWorkspacePresentation.ScopeItems(items, WorkBoardView.Backlog, null));
        Assert.Empty(WorkBoardWorkspacePresentation.ScopeItems(items, WorkBoardView.Sprint, null));
        Assert.Equal(5, WorkBoardWorkspacePresentation.ScopeItems(items, WorkBoardView.All, null).Count);
    }

    [Theory]
    [InlineData("video-game.research-spike.v1", "Research Spike")]
    [InlineData("video-game.milestone.v1", "Milestone")]
    [InlineData("software.task.v1", "Task")]
    [InlineData("", "Task")]
    public void CardTypesAreReadable(string key, string expected) =>
        Assert.Equal(expected, WorkBoardWorkspacePresentation.TypeLabel(Item("Title") with { TypeKey = key }));

    [Fact]
    public void IdentifierOnlyShortensItsOwnBoardPrefixAndSearchFindsOwners()
    {
        var item = Item("Title") with { Identifier = "GAME-123", AssignedDisplayName = "Technical Artist" };
        Assert.Equal("#123", WorkBoardWorkspacePresentation.ShortIdentifier(item, "GAME"));
        Assert.Equal("GAME-123", WorkBoardWorkspacePresentation.ShortIdentifier(item, "OTHER"));
        Assert.True(WorkBoardWorkspacePresentation.Matches(item, " artist "));
    }

    [Fact]
    public void AttentionUsesCurrentApprovalsAndExplicitExecutionFailures()
    {
        var item = Item("Movement") with { PlanningRevision = 2 };
        var approval = new Wire.WorkItemApproval(Guid.NewGuid(), "Review", "ChangesRequested", 1, null, null, "Technical", null, null, "Revise", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        Assert.Null(WorkBoardWorkspacePresentation.AttentionReason(item with { Approvals = [approval] }, null));
        Assert.Equal("Approval changes requested", WorkBoardWorkspacePresentation.AttentionReason(item with { Approvals = [approval with { PlanningRevision = 2 }] }, null));
        var execution = ExecutionItem(item, "Waiting for input decision");
        Assert.Equal("Waiting for input decision", WorkBoardWorkspacePresentation.AttentionReason(item, execution));
        Assert.Null(WorkBoardWorkspacePresentation.AttentionReason(item with { Status = "Completed" }, execution));
    }

    [Fact]
    public async Task ExistingGeneratedSprintShowsForecastInsteadOfDigestAndSyntheticFortnight()
    {
        var digest = new string('a', 64);
        var start = DateTimeOffset.UtcNow;
        var sprint = Sprint("Active") with { Goal = $"Deliver reconciled planning package {digest}.",
            StartsAt = start, EndsAt = start.AddDays(14) };
        var board = Detail([Item("Build", sprint.Id)], [WorkSprintActions.Read, WorkSprintActions.ReadReports]);
        var forecast = new WorkSprintForecastResponse(sprint.Id, sprint.Name, 3, 0, null, false)
        {
            EarliestCompletionAt = start.AddMinutes(15), LatestCompletionAt = start.AddMinutes(45),
            Basis = "Two matching tickets"
        };
        var (html, requests) = await Render(board, [sprint], embedded: true, forecast: forecast);
        Assert.EndsWith("/sprint-report", Assert.Single(requests));
        Assert.DoesNotContain(digest, html);
        Assert.DoesNotContain("Planning horizon", html);
        Assert.Contains("Est. finish", html);
        Assert.Contains("Two matching tickets", html);
        Assert.DoesNotContain("No estimate", html);

        var authored = sprint with { Goal = "Test the core loop" };
        var (manual, reads) = await Render(Detail([], [WorkSprintActions.Read]), [authored], embedded: true);
        Assert.Empty(reads);
        Assert.Contains(authored.Goal, manual);
        Assert.Contains("Planning horizon", manual);
        Assert.Null(WorkBoardWorkspacePresentation.SprintGoal($"Draft against accepted scope {digest}. Scope remains provisional until specialist estimates and readiness checks are recorded."));
    }

    [Fact]
    public async Task RenderedSprintKeepsOccupancyInTooltipAndHidesUnscheduledCards()
    {
        var sprint = Sprint("Active"); var item = Item("Visible sprint task", sprint.Id);
        var board = Detail([item, Item("Unscheduled task"), Item("Other sprint", Guid.NewGuid())], [WorkSprintActions.Read, WorkItemActions.Move]);
        var (html, requests) = await Render(board, [sprint]);
        Assert.Contains("Visible sprint task", html);
        Assert.DoesNotContain("Unscheduled task", html);
        Assert.DoesNotContain("Other sprint", html);
        Assert.DoesNotContain(" WIP", html);
        Assert.Contains("title=\"Board-wide occupancy", html);
        Assert.Contains("3 / 12", html);
        Assert.Contains("0 / 1 complete", html);
        Assert.Contains("value=\"0\"", html);
        Assert.Contains("<section class=\"workflow-column", html);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task BetweenSprintsShowsCurrentWorkAndUnresolvedTicketsWithoutImplyingAnOwnerDecision()
    {
        var previous = Sprint("Completed");
        var next = Sprint("Planned") with { ItemCount = 0 };
        var blocked = Item("Review the release", previous.Id) with
        {
            Status = "Blocked", AssignedDisplayName = "Rae", Identifier = "GAME-22",
            TypeKey = Wire.WorkItemTypeKeys.WorkflowTicketV1, ExecutionMode = Wire.WorkItemExecutionModes.Container,
            BlockReason = "Missing <approval> record", InputWaitReason = "build-readiness",
            Correction = new("Drew", "Draft", [new(Guid.NewGuid(), "GAME-23", "Ready", null)])
        };
        var pending = Item("Review the draft") with { Status = "Running", AssignedDisplayName = "Lee" };
        var items = new[] { pending, blocked, Item("Investigate access") with { Status = "Blocked" },
            Item("Old review") with { Status = "Completed", BlockReason = "Stale reason" },
            Item("Closed review") with { Status = "Cancelled", BlockReason = "Stale reason" } };
        var detail = Detail(items, [WorkSprintActions.Read, WorkItemActions.Read, WorkItemActions.Move]);
        var (html, requests) = await Render(detail, [previous, next]);

        foreach (var text in new[] { "No active sprint", "Agents can still plan", "Blocked work (2)", "Rae", "#22",
            "Review the release", "Missing &lt;approval&gt; record", "No reason was recorded.", "Open ticket",
            "Review the draft", "Lee", "No tickets yet", "GAME-23", "Drew", "Unassigned" }) Assert.Contains(text, html);
        foreach (var text in new[] { "Stale reason", "0 need attention", "waiting for a decision", "build-readiness",
            "Search sprint", "Retry", "Preflight" }) Assert.DoesNotContain(text, html);
        Assert.Empty(requests);
        var (active, _) = await Render(detail, [previous, next with { Status = "Active" }]);
        Assert.DoesNotContain("Missing &lt;approval&gt; record", active);
        Assert.DoesNotContain("No active sprint", active);
    }

    [Fact]
    public async Task NoSprintIsAnExplicitEmptyStateRatherThanTheWholeBacklog()
    {
        var (html, _) = await Render(Detail([Item("Unscheduled task")], [WorkSprintActions.Read]), [Sprint("Planned")]);
        Assert.Contains("No active sprint", html);
        Assert.Contains("View backlog", html);
        Assert.DoesNotContain("Unscheduled task", html);
        Assert.DoesNotContain("workflow-column-header", html);
    }

    [Fact]
    public async Task Cross_sprint_compute_review_is_distinct_from_an_input_request()
    {
        var review = Item("Increment review") with
        {
            TypeKey = Wire.WorkItemTypeKeys.WorkflowTicketV1, ExecutionMode = Wire.WorkItemExecutionModes.Container,
            Planning = new Wire.WorkItemPlanningSpecification([], []) { Workflow = new([]) },
            Status = "WaitingForApproval", WaitingForCompute = true, InputWaitReason = "Waiting for the test workspace."
        };
        var (html, _) = await Render(Detail([review], []), []);
        Assert.Contains("Delivery review outside sprints", html);
        Assert.Contains("Waiting for compute (1)", html);
        Assert.DoesNotContain("Waiting for input (1)", html);
        Assert.Contains("Waiting for the test workspace.", html);
        var transfer = review with { RestoringDependencies = true, InputWaitReason = "Restoring dependencies - 2048 bytes transferred, 2 KiB/s, last progress 15:00 UTC" };
        var (active, _) = await Render(Detail([transfer], []), []);
        Assert.Contains("Restoring dependencies (1)", active);
        Assert.Contains("2048 bytes transferred, 2 KiB/s, last progress 15:00 UTC", active);
        Assert.DoesNotContain("Review compute access", active);
        Assert.DoesNotContain("Waiting for compute (1)", active);
        Assert.Contains("/compute?tab=instances", html);
    }

    [Fact]
    public async Task WithoutSprintPermissionShowAllWorkWithoutSprintOrExecutionRequests()
    {
        var (html, requests) = await Render(Detail([Item("Visible all work")], []), []);
        Assert.Contains("All board work", html);
        Assert.Contains("Visible all work", html);
        Assert.DoesNotContain("Select sprint", html);
        Assert.DoesNotContain("New work item", html);
        Assert.DoesNotContain("ticket-drag", html);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task ArchivedBoardRemainsReadableWithoutCreateOrDrag()
    {
        var board = Detail([Item("Archived work")], [WorkItemActions.Create, WorkItemActions.Move]);
        var (html, _) = await Render(board with { Board = board.Board with { IsArchived = true } }, []);
        Assert.Contains("Archived work", html);
        Assert.Contains("read only", html);
        Assert.DoesNotContain("New work item", html);
        Assert.DoesNotContain("ticket-drag", html);
    }

    [Fact]
    public async Task ExecutionErrorsAreNotPresentedAsAHealthySprint()
    {
        var sprint = Sprint("Active");
        var (html, requests) = await Render(Detail([Item("Visible", sprint.Id)], [WorkSprintActions.Read, WorkOrchestrationActions.Read]), [sprint], HttpStatusCode.ServiceUnavailable);
        Assert.Single(requests);
        Assert.Contains("Attention counts may be incomplete", html);
        Assert.Contains("Visible", html);
    }

    [Fact]
    public async Task ExecutionBlockersAreVisibleAndEncoded()
    {
        var sprint = Sprint("Active"); var item = Item("Movement", sprint.Id);
        var execution = new Wire.WorkSprintExecutionResponse(Guid.NewGuid(), BoardId, sprint.Id, Guid.NewGuid(), Guid.NewGuid(), "Active", 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, [ExecutionItem(item, "Decision <script> required")]);
        var (html, _) = await Render(Detail([item], [WorkSprintActions.Read, WorkOrchestrationActions.Read]), [sprint], HttpStatusCode.OK, execution);
        Assert.Contains("1 need attention", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.DoesNotContain("<script>", html);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task PlannedSprintActionsRespectScopeStartAndArchivePermissions(bool granted, bool archived, bool visible)
    {
        var sprint = Sprint("Planned");
        var actions = granted ? new[] { WorkSprintActions.Read, WorkSprintActions.ManageScope, WorkOrchestrationActions.Start } : new[] { WorkSprintActions.Read };
        var board = Detail([], actions);
        var (html, requests) = await Render(board with { Board = board.Board with { IsArchived = archived } }, [sprint], initialSprintId: sprint.Id);
        Assert.Equal(visible, html.Contains("Add tickets"));
        Assert.Equal(visible, html.Contains("Preflight &amp; start"));
        Assert.Empty(requests);
    }

    [Fact]
    public async Task ExistingActiveSprintPreventsStartingAnotherSprint()
    {
        var planned = Sprint("Planned");
        var board = Detail([], [WorkSprintActions.Read, WorkSprintActions.ManageScope, WorkOrchestrationActions.Start]);
        var (html, _) = await Render(board, [planned, Sprint("Active")], initialSprintId: planned.Id);
        Assert.Contains("Add tickets", html);
        Assert.DoesNotContain("Preflight &amp; start", html);
    }

    [Fact]
    public async Task SprintScopeSeparatesCurrentAndEligibleBacklogTickets()
    {
        var sprint = Sprint("Planned");
        WorkBoardItemResponse[] items = [Item("Current commitment", sprint.Id), Item("Available backlog"),
            Item("Another sprint", Guid.NewGuid()), Item("Finished backlog") with { Status = "Completed" },
            Item("Cancelled backlog") with { Status = "Cancelled" }];
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices(); services.AddCSweetLocalization();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<SprintScopeEditor>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(SprintScopeEditor.Sprint)] = sprint,
                [nameof(SprintScopeEditor.Items)] = items
            }))).ToHtmlString());
        Assert.Contains("Current commitment", html);
        Assert.Contains("Return to backlog", html);
        Assert.Contains("Available backlog", html);
        Assert.Contains("Add to sprint", html);
        Assert.DoesNotContain("Another sprint", html);
        Assert.DoesNotContain("Finished backlog", html);
        Assert.DoesNotContain("Cancelled backlog", html);
    }

    [Fact]
    public async Task ShowsPendingQuestionsAndHistoryWithSourceTicket()
    {
        var pending = Item("Export") with { InputWaitReason = "Which format was approved?" };
        var closed = Item("Delivered") with { Status = "Completed", InputWaitReason = "Stale wait", Identifier = "GAME-2" };
        var board = Detail([pending, closed], [WorkItemActions.Read, WorkOrchestrationActions.Read]) with
        {
            History = [new("decision", Guid.NewGuid(), 2, DateTimeOffset.UtcNow, BoardId, null, null, "Export policy", "Use metric units"),
                new("recovery", Guid.NewGuid(), 1, DateTimeOffset.UtcNow, BoardId, closed.Id, "build", "Prior delivery", "Check conversions")]
        };
        var (html, _) = await Render(board, []);
        Assert.Contains("Which format was approved?", html);
        Assert.Contains("Use metric units", html);
        Assert.Contains("Check conversions", html);
        Assert.Contains("Open source ticket", html);
        Assert.DoesNotContain("Stale wait", html);
    }

    private static WorkSprintResponse Sprint(string status) => new(Guid.NewGuid(), BoardId, $"Sprint {status}", "Deliver the core loop", status,
        null, null, null, null, null, 8, 2, 20, 5, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
    private static WorkBoardItemResponse Item(string title, Guid? sprint = null) => new(Guid.NewGuid(), BoardId, ColumnId, null, sprint, "Task", title,
        "Details", "Active", "High", 3, 1, 1, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow) { Identifier = "GAME-1" };
    private static WorkBoardDetailResponse Detail(IReadOnlyList<WorkBoardItemResponse> items, IReadOnlyList<string> actions) => new(
        new(BoardId, Guid.NewGuid(), null, "BLAST GRID", "Game delivery", false, false, false, null, items.Count, 0, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, actions) { Key = "GAME" },
        [new(ColumnId, "In progress", "InProgress", 0, "HardLimit", 12)], items);
    private static Wire.WorkItemExecutionResponse ExecutionItem(WorkBoardItemResponse item, string reason) => new(Guid.NewGuid(), item.Id, item.Identifier!, "Build", 1, "Blocked", reason, [], DateTimeOffset.UtcNow);

    private static async Task<(string Html, List<string> Requests)> Render(WorkBoardDetailResponse board, IReadOnlyList<WorkSprintResponse> sprints,
        HttpStatusCode response = HttpStatusCode.NotFound, Wire.WorkSprintExecutionResponse? execution = null,
        Guid? initialSprintId = null, bool embedded = false, WorkTicketHold? filter = null, WorkSprintForecastResponse? forecast = null)
    {
        var requests = new List<string>();
        var services = new ServiceCollection().AddLogging(); services.AddMudServices(); services.AddCSweetLocalization();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton(new HttpClient(new Handler(requests, response, execution, forecast)) { BaseAddress = new Uri("http://localhost") });
        var activator = new WorkspaceActivator();
        if (filter.HasValue) services.AddSingleton<IComponentActivator>(activator);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<WorkBoardWorkspace>(ParameterView.FromDictionary(new Dictionary<string, object?>
            { [nameof(WorkBoardWorkspace.Detail)] = board, [nameof(WorkBoardWorkspace.Sprints)] = sprints, [nameof(WorkBoardWorkspace.InitialSprintId)] = initialSprintId, [nameof(WorkBoardWorkspace.Embedded)] = embedded }));
            if (filter.HasValue)
            {
                typeof(WorkBoardWorkspace).GetMethod("FilterByHold", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(activator.Workspace, [filter]);
                await activator.Workspace!.SetParametersAsync(ParameterView.Empty);
            }
            return component.ToHtmlString();
        });
        if (Environment.GetEnvironmentVariable("CSWEET_DETAIL_PREVIEWS") is string path) await File.WriteAllTextAsync(Path.Combine(path, "detail-board-component.html"), html);
        return (html, requests);
    }
    private sealed class Handler(List<string> requests, HttpStatusCode status, Wire.WorkSprintExecutionResponse? execution, WorkSprintForecastResponse? forecast) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            requests.Add(request.RequestUri!.AbsolutePath);
            if (request.RequestUri.Query == "?forecastOnly=true")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(forecast) });
            return Task.FromResult(new HttpResponseMessage(status) { Content = JsonContent.Create(execution) });
        }
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => ValueTask.FromResult(default(T)!);
    }
}
