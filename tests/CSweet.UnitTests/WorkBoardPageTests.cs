using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using CSweet.Contracts.Realtime;
using CSweet.Contracts.WorkManagement;
using CSweet.UI.Pages;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;
using Wire = CSweet.WorkManagement.Contracts;
using CSweet.UI.Localization;

namespace CSweet.UnitTests;

public sealed class WorkBoardPageTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BlockedTicketExplainsRetryOnlyWithPermissionAndRefreshesAfterRecovery(bool canRetry)
    {
        var reason = "The shared test environment is unavailable.";
        var api = new BoardApi(false, true) { BlockReason = reason, CanRetry = canRetry };
        await using var page = new RecoveryPage(api);
        await page.RenderAsync(BoardApi.ItemId);
        Assert.Contains("No active sprint", page.Html);
        Assert.Contains(reason, page.Html);
        Assert.Contains("Check the discussion for updates", page.Html);
        Assert.DoesNotContain("waiting for a decision", page.Html);
        Assert.Equal(canRetry, page.Html.Contains("Retry requests another attempt"));
        api.BlockReason = null;
        await page.PublishAsync();
        await page.WaitForAsync(() => !page.Html.Contains(reason));
        Assert.DoesNotContain("Retry requests another attempt", page.Html);
        Assert.DoesNotContain("Blocked work (1)", page.Html);
        Assert.Contains("Deep-linked ticket description", page.Html);
    }

    [Theory]
    [InlineData(AppRealtimeEvents.WorkBoardChanged)]
    [InlineData(AppRealtimeEvents.WorkDeliveryChanged)]
    public async Task OpenTicketShowsReviewCommentCountAndActivityOnEventAndRecoversMissedDeletion(string eventType)
    {
        var api = new BoardApi(false, true);
        await using var page = new RecoveryPage(api);
        await page.RenderAsync(BoardApi.ItemId);
        Assert.Contains("Discussion (0)", page.Html);
        await page.SelectTicketTab(1);
        Assert.Contains("No comments yet", page.Html);

        var now = DateTimeOffset.UtcNow;
        var reviewer = Guid.NewGuid();
        api.Collaboration = new(
            [new(Guid.NewGuid(), BoardApi.ItemId, "AgentInstallation", reviewer, "Victor Lin", "Reject empty entry files.", 1, now, null)],
            [new(Guid.NewGuid(), BoardApi.BoardId, BoardApi.ItemId, "comment.created", "comment", "AgentInstallation", reviewer, "Victor Lin", "{}", now)],
            true, null);
        await page.PublishAsync(eventType);
        await page.WaitForAsync(() => page.Html.Contains("Reject empty entry files."));
        Assert.Contains("Discussion (1)", page.Html);
        Assert.DoesNotContain(">Refresh<", page.Html);

        api.Collaboration = api.Collaboration with
        {
            Comments = [api.Collaboration.Comments.Single() with { Body = "Also cover an empty scenario file.", Revision = 2 }]
        };
        await page.PublishAsync(eventType);
        await page.WaitForAsync(() => page.Html.Contains("Also cover an empty scenario file."));
        Assert.DoesNotContain("Reject empty entry files.", page.Html);
        Assert.Contains("Discussion (1)", page.Html);
        await page.SelectTicketTab(2);
        Assert.Contains("Added a comment", page.Html);

        api.Collaboration = api.Collaboration with { Comments = [], Activity = [] };
        await page.ReconnectAsync();
        await page.WaitForAsync(() => page.Html.Contains("Discussion (0)"));
        Assert.DoesNotContain("Added a comment", page.Html);
        await page.SelectTicketTab(1);
        Assert.DoesNotContain("Also cover an empty scenario file.", page.Html);
    }

    [Theory]
    [InlineData("board")]
    [InlineData("sprints")]
    [InlineData("policy")]
    public async Task InitialTimeoutRecoversWithoutAnotherEventOrManualRetry(string endpoint)
    {
        var api = new BoardApi(false, true) { TimeoutEndpoint = endpoint, TimeoutsRemaining = 1 };
        await using var page = new RecoveryPage(api);
        await page.RenderAsync();

        Assert.Contains("No active sprint", page.Html);
        Assert.DoesNotContain("request timed out", page.Html);
        Assert.Equal(2, api.TimeoutEndpointRequests);
    }

    [Theory]
    [InlineData("board")]
    [InlineData("sprints")]
    public async Task BackgroundTimeoutRecoversAutomaticallyAndKeepsLastBoardVisible(string endpoint)
    {
        var api = new BoardApi(false, true);
        await using var page = new RecoveryPage(api);
        await page.RenderAsync();
        api.TimeoutEndpoint = endpoint;
        api.TimeoutsRemaining = 1;
        api.Sprints = [ActiveSprint()];

        await page.PublishAsync();
        Assert.Contains("No active sprint", page.Html);
        Assert.DoesNotContain("request timed out", page.Html);
        await page.WaitForAsync(() => page.Html.Contains("Recovered sprint"));
        Assert.Equal(2, api.TimeoutEndpointRequests);
        Assert.DoesNotContain("request timed out", page.Html);
    }

    [Theory]
    [InlineData(true, "reconnect")]
    [InlineData(true, AppRealtimeEvents.WorkBoardChanged)]
    [InlineData(true, Wire.WorkstreamEventNames.SprintChangedV1)]
    [InlineData(false, "reconnect")]
    [InlineData(false, AppRealtimeEvents.WorkBoardChanged)]
    [InlineData(false, Wire.WorkstreamEventNames.SprintChangedV1)]
    public async Task ExhaustedTimeoutRecoversOnReconnectOrScopedEvent(bool initialLoad, string wake)
    {
        var api = new BoardApi(false, true);
        await using var page = new RecoveryPage(api);
        if (!initialLoad) await page.RenderAsync();
        api.TimeoutEndpoint = "board";
        api.TimeoutsRemaining = 4;
        if (initialLoad) await page.RenderAsync();
        else await page.PublishAsync();
        await page.WaitForAsync(() => page.Html.Contains("The board request timed out"));
        Assert.Equal(4, api.TimeoutEndpointRequests);
        // No state was ever loaded in the initial-load case. Wakes must use the route board ID.
        api.Sprints = [ActiveSprint()];
        if (wake == "reconnect") await page.ReconnectAsync();
        else await page.PublishAsync(wake);
        await page.WaitForAsync(() => page.Html.Contains("Recovered sprint"));
        Assert.DoesNotContain("request timed out", page.Html);
        Assert.Equal(5, api.TimeoutEndpointRequests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "permission")]
    [InlineData(HttpStatusCode.NotFound, "no longer exists")]
    public async Task PermanentBoardFailureIsNotRetried(HttpStatusCode status, string expected)
    {
        var api = new BoardApi(false, true) { BoardFailure = status };
        await using var page = new RecoveryPage(api);
        await page.RenderAsync();
        Assert.Contains(expected, page.Html);
        Assert.Equal(1, api.BoardRequests);
    }

    [Fact]
    public async Task DisposingDuringRetryCancelsRecoveryAndIgnoresFurtherWakes()
    {
        var api = new BoardApi(false, true);
        await using var page = new RecoveryPage(api);
        await page.RenderAsync();
        api.TimeoutEndpoint = "board";
        api.TimeoutsRemaining = 4;
        await page.PublishAsync();
        Assert.Equal(1, api.TimeoutEndpointRequests);
        await page.DisposeBoardAsync();
        await page.ReconnectAsync();
        await page.PublishAsync();
        // Wait beyond the first retry deadline to prove disposal cancelled the scheduled read.
        await Task.Delay(1200);
        Assert.Equal(1, api.TimeoutEndpointRequests);
        Assert.DoesNotContain("request timed out", page.Html);
    }

    [Fact]
    public async Task SwitchingBoardsDuringRetryCancelsTheOldRecovery()
    {
        var api = new BoardApi(false, true);
        await using var page = new RecoveryPage(api);
        await page.RenderAsync();
        api.TimeoutEndpoint = "board";
        api.TimeoutsRemaining = 4;
        await page.PublishAsync();
        Assert.Equal(1, api.TimeoutEndpointRequests);

        await page.SwitchBoardAsync(BoardApi.OtherBoardId);
        Assert.Contains("Other sprint", page.Html);
        await Task.Delay(1200);
        Assert.Equal(1, api.TimeoutEndpointRequests);
        Assert.Contains("Other sprint", page.Html);
        Assert.DoesNotContain("request timed out", page.Html);
    }

    private static WorkSprintResponse ActiveSprint()
    {
        var now = DateTimeOffset.UtcNow;
        return new(BoardApi.SprintId, BoardApi.BoardId, "Recovered sprint", "", "Active",
            null, null, null, null, null, 0, 0, 0, 0, 1, now, now);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OpenProjectBoardShowsSuccessorSprintAndItsTicketsAcrossTheEmptyInterval(bool startHintDelivered)
    {
        var previous = ActiveSprint() with { Name = "Sprint 2" };
        var successor = previous with { Id = Guid.NewGuid(), Name = "Sprint 3" };
        var api = new BoardApi(false, true) { Sprints = [previous], TicketSprintId = previous.Id };
        await using var page = new RecoveryPage(api);
        await page.RenderAsync();
        Assert.Contains("title=\"Sprint 2 · Active\"", page.Html);
        Assert.Contains("Requested ticket", page.Html);

        api.Sprints = [previous with { Status = "Completed" }];
        await page.PublishAsync(changeType: "sprint.completed");
        await page.WaitForAsync(() => page.Html.Contains("No active sprint"));
        Assert.DoesNotContain("Requested ticket", page.Html);
        var boardReads = api.BoardRequests;
        await page.CheckForActiveSprintAsync();
        Assert.Equal(boardReads, api.BoardRequests);

        api.Sprints = [api.Sprints.Single(), successor];
        api.TicketSprintId = successor.Id;
        api.TicketTitle = "Implement third sprint feature";
        api.HoldDirectoryRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (startHintDelivered) await page.PublishAsync(changeType: "sprint.started");
            else await page.CheckForActiveSprintAsync();
            await page.WaitForAsync(() => page.Html.Contains("title=\"Sprint 3 · Active\"") &&
                page.Html.Contains(api.TicketTitle));
        }
        finally { api.HoldDirectoryRead.SetResult(); }
        Assert.DoesNotContain("No active sprint", page.Html);
        var sprintReads = api.SprintRequests;
        await page.CheckForActiveSprintAsync();
        Assert.Equal(sprintReads, api.SprintRequests);
    }

    private sealed class RecoveryPage : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly HtmlRenderer _renderer;
        private readonly BoardActivator _activator = new();
        private Microsoft.AspNetCore.Components.Web.HtmlRendering.HtmlRootComponent _rendered;

        public RecoveryPage(BoardApi api)
        {
            var services = new ServiceCollection().AddLogging();
            services.AddMudServices(); services.AddCSweetLocalization();
            services.AddSingleton<IJSRuntime, NoJavaScript>();
            services.AddSingleton<NavigationManager, TestNavigation>();
            services.AddSingleton(new HttpClient(api) { BaseAddress = new Uri("http://localhost/") });
            services.AddScoped<IAgentApiClient, AgentApiClient>();
            services.AddScoped<AppRealtimeState>();
            services.AddSingleton<IComponentActivator>(_activator);
            _provider = services.BuildServiceProvider();
            _renderer = new(_provider, _provider.GetRequiredService<ILoggerFactory>());
        }

        public string Html => _renderer.Dispatcher.InvokeAsync(() => WebUtility.HtmlDecode(_rendered.ToHtmlString())).GetAwaiter().GetResult();

        public Task RenderAsync(Guid? itemId = null) => _renderer.Dispatcher.InvokeAsync(async () =>
            _rendered = await _renderer.RenderComponentAsync<WorkBoards>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(WorkBoards.OrganizationId)] = BoardApi.OrganizationId,
                [nameof(WorkBoards.BoardId)] = BoardApi.BoardId,
                [nameof(WorkBoards.RequestedItemId)] = itemId,
                [nameof(WorkBoards.Embedded)] = true
            })));

        public Task SelectTicketTab(int index) => _renderer.Dispatcher.InvokeAsync(() => _activator.Tabs!.ActivePanelIndexChanged.InvokeAsync(index));

        public Task CheckForActiveSprintAsync() => _renderer.Dispatcher.InvokeAsync(() =>
            (Task)typeof(WorkBoards).GetMethod("CheckForActiveSprintAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(_activator.Board, [CancellationToken.None])!);

        public Task PublishAsync(string eventType = AppRealtimeEvents.WorkBoardChanged, string changeType = "comment.created") => _renderer.Dispatcher.InvokeAsync(() =>
        {
            object data = eventType switch
            {
                AppRealtimeEvents.WorkBoardChanged when changeType.StartsWith("sprint.") =>
                    new { boardId = BoardApi.BoardId, changeType },
                AppRealtimeEvents.WorkBoardChanged => new { boardId = BoardApi.BoardId, itemId = BoardApi.ItemId, changeType },
                AppRealtimeEvents.WorkDeliveryChanged => new { projectId = BoardApi.ProjectId },
                _ => new { context = new { boardId = BoardApi.BoardId } }
            };
            typeof(AppRealtimeState).GetMethod("Receive", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(_provider.GetRequiredService<AppRealtimeState>(), [new AppRealtimeEventEnvelope(Guid.NewGuid(), 1,
                    eventType, BoardApi.OrganizationId, "board", DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(data))]);
        });

        public Task ReconnectAsync() => _renderer.Dispatcher.InvokeAsync(() =>
            typeof(WorkBoards).GetMethod("QueueRealtimeRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_activator.Board, null));

        public async Task WaitForAsync(Func<bool> condition)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!condition()) await Task.Delay(10, timeout.Token);
        }

        public Task DisposeBoardAsync() => _renderer.Dispatcher.InvokeAsync(async () => await _activator.Board!.DisposeAsync());

        public Task SwitchBoardAsync(Guid boardId) => _renderer.Dispatcher.InvokeAsync(() =>
            _activator.Board!.SetParametersAsync(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(WorkBoards.BoardId)] = boardId
            })));

        public async ValueTask DisposeAsync()
        {
            await _renderer.DisposeAsync();
            await _provider.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(AppRealtimeEvents.WorkBoardChanged)]
    [InlineData(Wire.WorkstreamEventNames.SprintChangedV1)]
    public async Task EmbeddedWorkRefreshesSprintsOnScopedEventsAndReconnect(string eventType)
    {
        var api = new BoardApi(false, true);
        var services = new ServiceCollection().AddLogging(); services.AddMudServices(); services.AddCSweetLocalization();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton(new HttpClient(api) { BaseAddress = new Uri("http://localhost/") });
        services.AddScoped<IAgentApiClient, AgentApiClient>();
        services.AddScoped<AppRealtimeState>();
        var activator = new BoardActivator();
        services.AddSingleton<IComponentActivator>(activator);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var rendered = await renderer.RenderComponentAsync<WorkBoards>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(WorkBoards.OrganizationId)] = BoardApi.OrganizationId,
                [nameof(WorkBoards.BoardId)] = BoardApi.BoardId,
                [nameof(WorkBoards.Embedded)] = true
            }));
            Assert.Contains("No active sprint", rendered.ToHtmlString());
            var requests = api.SprintRequests;
            var now = DateTimeOffset.UtcNow;
            var first = new WorkSprintResponse(BoardApi.SprintId, BoardApi.BoardId, "First sprint", "", "Active",
                null, null, null, null, null, 0, 0, 0, 0, 1, now, now);
            api.Sprints = [first];
            Publish(Guid.NewGuid(), BoardApi.BoardId);
            Publish(BoardApi.OrganizationId, Guid.NewGuid());
            Publish(BoardApi.OrganizationId, BoardApi.BoardId, malformed: true);
            Assert.Equal(requests, api.SprintRequests);
            Publish(BoardApi.OrganizationId, BoardApi.BoardId);
            await WaitForHtmlAsync("First sprint · Active");
            Assert.True(api.SprintRequests > requests);
            Assert.DoesNotContain("No active sprint", rendered.ToHtmlString());

            var next = first with { Id = Guid.NewGuid(), Name = "Next sprint" };
            api.Sprints = [first with { Status = "Completed" }, next];
            Publish(BoardApi.OrganizationId, BoardApi.BoardId);
            await WaitForHtmlAsync("title=\"Next sprint · Active\"");
            api.Sprints = [first with { Status = "Completed" }, next with { Status = "Completed" }];
            Publish(BoardApi.OrganizationId, BoardApi.BoardId);
            await WaitForHtmlAsync("No active sprint");

            // A missed notification is recovered by re-reading when the connection returns.
            api.Sprints = [next];
            typeof(WorkBoards).GetMethod("QueueRealtimeRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(activator.Board, null);
            await WaitForHtmlAsync("title=\"Next sprint · Active\"");
            await activator.Board!.DisposeAsync();
            requests = api.SprintRequests;
            Publish(BoardApi.OrganizationId, BoardApi.BoardId);
            Assert.Equal(requests, api.SprintRequests);

            async Task WaitForHtmlAsync(string expected)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (!WebUtility.HtmlDecode(rendered.ToHtmlString()).Contains(expected, StringComparison.Ordinal))
                    await Task.Delay(10, timeout.Token);
            }
        });

        void Publish(Guid organizationId, Guid boardId, bool malformed = false)
        {
            object data = malformed ? new { boardId = 42 } : eventType == AppRealtimeEvents.WorkBoardChanged
                ? new { boardId } : new { context = new { boardId } };
            typeof(AppRealtimeState).GetMethod("Receive", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(provider.GetRequiredService<AppRealtimeState>(), [new AppRealtimeEventEnvelope(Guid.NewGuid(), 1,
                    eventType, organizationId, "board", DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(data))]);
        }
    }

    private sealed class BoardActivator : IComponentActivator
    {
        public WorkBoards? Board { get; private set; }
        public MudBlazor.MudTabs? Tabs { get; private set; }
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)Activator.CreateInstance(type)!;
            if (component is WorkBoards board) Board = board;
            if (component is MudBlazor.MudTabs tabs) Tabs = tabs;
            return component;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProjectBoardRedirectsLegacyPageButOpensRequestedTicketWhenEmbedded(bool embedded)
    {
        var api = new BoardApi(false, projectBoard: true);
        var navigation = new TestNavigation();
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices(); services.AddCSweetLocalization();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager>(navigation);
        services.AddSingleton(new HttpClient(api) { BaseAddress = new Uri("http://localhost/") });
        services.AddScoped<IAgentApiClient, AgentApiClient>();
        services.AddScoped<AppRealtimeState>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<WorkBoards>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(WorkBoards.OrganizationId)] = BoardApi.OrganizationId,
                [nameof(WorkBoards.BoardId)] = BoardApi.BoardId,
                [nameof(WorkBoards.Embedded)] = embedded,
                [nameof(WorkBoards.RequestedItemId)] = BoardApi.ItemId,
                [nameof(WorkBoards.RequestedSprintId)] = BoardApi.SprintId
            }));
            return component.ToHtmlString();
        });
        if (embedded)
        {
            Assert.Null(navigation.Destination);
            Assert.Contains("Deep-linked ticket description", html);
            Assert.Contains("mud-drawer--open", html);
        }
        else
        {
            Assert.Equal($"/organizations/{BoardApi.OrganizationId}/projects/{BoardApi.ProjectId}?tab=work&board={BoardApi.BoardId}&item={BoardApi.ItemId}&sprint={BoardApi.SprintId}", navigation.Destination);
            Assert.True(navigation.ReplaceHistory);
        }
    }

    [Fact]
    public async Task BoardDirectoryShowsPersonalBoardLoadFailure()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices(); services.AddCSweetLocalization();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton(new HttpClient(new PersonalBoardFailureApi()) { BaseAddress = new Uri("http://localhost/") });
        services.AddScoped<AppRealtimeState>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<WorkBoards>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(WorkBoards.OrganizationId)] = BoardApi.OrganizationId
            }));
            return component.ToHtmlString();
        });

        Assert.Contains("Personal boards", html);
        Assert.Contains("Personal boards could not be loaded", html);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoardPagePassesActualErrorsToWorkspace(bool sprintRequestFails)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices(); services.AddCSweetLocalization();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton(new HttpClient(new BoardApi(sprintRequestFails)) { BaseAddress = new Uri("http://localhost/") });
        services.AddScoped<IAgentApiClient, AgentApiClient>();
        services.AddScoped<AppRealtimeState>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<WorkBoards>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(WorkBoards.OrganizationId)] = BoardApi.OrganizationId,
                [nameof(WorkBoards.BoardId)] = BoardApi.BoardId
            }));
            return component.ToHtmlString();
        });

        Assert.Contains("BLAST GRID", html);
        Assert.DoesNotContain("_moveError", html);
        Assert.DoesNotContain("_sprintError", html);
        if (sprintRequestFails)
        {
            Assert.Contains("Sprint information could not be loaded", html);
            Assert.DoesNotContain("No active sprint", html);
        }
        else
        {
            Assert.Contains("No active sprint", html);
            Assert.DoesNotContain("Sprint information could not be loaded", html);
            Assert.DoesNotContain("Sprint information unavailable", html);
        }
    }

    [Fact]
    public async Task BoardDirectoryLinksPersonalBoardsToTheEmployeePersonalBoardTab()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices(); services.AddCSweetLocalization();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton(new HttpClient(new PersonalBoardApi()) { BaseAddress = new Uri("http://localhost/") });
        services.AddScoped<AppRealtimeState>();
        services.AddScoped<IAgentApiClient, AgentApiClient>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<WorkBoards>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(WorkBoards.OrganizationId)] = PersonalBoardApi.OrganizationId
            }));
            return component.ToHtmlString();
        });

        Assert.Contains(
            $"/organizations/{PersonalBoardApi.OrganizationId:D}/employees/{PersonalBoardApi.OwnerOrganizationUserId:D}?tab=personal-board",
            html);
    }

    private sealed class BoardApi(bool sprintRequestFails, bool projectBoard = false) : HttpMessageHandler
    {
        public WorkItemCollaborationResponse Collaboration { get; set; } = new([], [], true, null);
        public string? TimeoutEndpoint { get; set; }
        public int TimeoutsRemaining { get; set; }
        public int TimeoutEndpointRequests { get; private set; }
        public int BoardRequests { get; private set; }
        public TaskCompletionSource? HoldDirectoryRead { get; set; }
        public HttpStatusCode? BoardFailure { get; set; }
        public IReadOnlyList<WorkSprintResponse> Sprints { get; set; } = [];
        public Guid? TicketSprintId { get; set; }
        public string TicketTitle { get; set; } = "Requested ticket";
        public string? BlockReason { get; set; }
        public bool CanRetry { get; init; }
        private readonly Guid _columnId = Guid.NewGuid();
        public int SprintRequests { get; private set; }
        public static readonly Guid OrganizationId = Guid.NewGuid(), BoardId = Guid.NewGuid(), OtherBoardId = Guid.NewGuid();
        public static readonly Guid ProjectId = Guid.NewGuid(), ItemId = Guid.NewGuid(), SprintId = Guid.NewGuid();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var now = DateTimeOffset.UtcNow;
            var summary = new WorkBoardSummaryResponse(BoardId, OrganizationId, projectBoard ? ProjectId : null, "BLAST GRID", "Game delivery", false, false, false,
                null, 0, 0, 1, now, now, [WorkSprintActions.Read]) { Key = "GAME" };
            if (CanRetry) summary = summary with { AllowedActions = [WorkSprintActions.Read, WorkItemActions.Move] };
            var path = request.RequestUri!.AbsolutePath;
            var otherBoard = path.Contains(OtherBoardId.ToString());
            if (otherBoard) summary = summary with { Id = OtherBoardId, Name = "Other board" };
            var endpoint = path.EndsWith(BoardId.ToString()) || path.EndsWith(OtherBoardId.ToString()) ? "board" : path.Split('/').Last();
            if (endpoint == "board") BoardRequests++;
            if (!otherBoard && endpoint == TimeoutEndpoint)
            {
                TimeoutEndpointRequests++;
                if (TimeoutsRemaining-- > 0) throw new TaskCanceledException("net_http_request_timedout, 100");
            }
            if (endpoint == "board" && BoardFailure is { } failure)
                return new HttpResponseMessage(failure);
            object result;
            if (path.EndsWith("/boards"))
            {
                if (HoldDirectoryRead is { } hold) await hold.Task.WaitAsync(cancellationToken);
                result = new WorkBoardDirectoryResponse([summary], true);
            }
            else if (endpoint == "collaboration") result = Collaboration;
            else if (endpoint == "board")
                result = new WorkBoardDetailResponse(summary, [new(_columnId, "Ready", "ToDo", 0, "None", null)], projectBoard
                    ? [new(ItemId, BoardId, _columnId, null, TicketSprintId, "Task", TicketTitle, "Deep-linked ticket description",
                        BlockReason is null ? "Ready" : "Blocked", "Medium", null, 1, 1, null, now, now) { BlockReason = BlockReason }] : []);
            else if (path.EndsWith("/sprints"))
            {
                SprintRequests++;
                if (sprintRequestFails)
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                result = otherBoard ? new[] { ActiveSprint() with { BoardId = OtherBoardId, Name = "Other sprint" } } : Sprints;
            }
            else
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result, result.GetType()) };
        }
    }

    private sealed class PersonalBoardFailureApi : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/work/boards"))
            {
                var directory = new WorkBoardDirectoryResponse([], true);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(directory)
                });
            }

            if (path.EndsWith("/work/personal-todos"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        }
    }

    private sealed class PersonalBoardApi : HttpMessageHandler
    {
        public static readonly Guid OrganizationId = Guid.NewGuid();
        public static readonly Guid OwnerOrganizationUserId = Guid.NewGuid();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            object result;
            if (path.EndsWith("/work/boards"))
                result = new WorkBoardDirectoryResponse([], true);
            else if (path.EndsWith("/work/personal-todos"))
                result = new Wire.PersonalTodoDirectory([new Wire.PersonalTodoBoard(Guid.NewGuid(), OwnerOrganizationUserId,
                    "Evelyn Brooks", null, null, 1, [])]);
            else if (path.EndsWith("/users"))
                result = Array.Empty<object>();
            else
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result, result.GetType()) });
        }
    }

    private sealed class TestNavigation : NavigationManager
    {
        public string? Destination { get; private set; }
        public bool ReplaceHistory { get; private set; }
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
        protected override void NavigateToCore(string uri, NavigationOptions options) { Destination = uri; ReplaceHistory = options.ReplaceHistoryEntry; }
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => ValueTask.FromResult(default(T)!);
    }
}
