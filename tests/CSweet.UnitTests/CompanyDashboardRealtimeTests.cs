using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Compute;
using CSweet.Contracts.Realtime;
using CSweet.UI.Components.Hiring;
using CSweet.UI.Pages;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using CSweet.UI.Localization;

namespace CSweet.UnitTests;

public sealed class CompanyDashboardRealtimeTests
{
    [Fact]
    public async Task CancelledHireCannotStayActionableWhenItsRefreshFails()
    {
        var org = Guid.NewGuid();
        var handler = new Handler { ItemCount = 1, Issues = new([]) };
        await using var fixture = new Fixture(handler);
        var output = await fixture.RenderAsync(org);
        Assert.Contains("Suggestion 1", await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));
        handler.ItemCount = 0;
        handler.FailHiring = true;
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, AppRealtimeEvents.AgentHireOperationChanged));
        var failed = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.DoesNotContain("Suggestion 1", failed);
        Assert.Contains("This information could not be loaded", failed);
        Assert.DoesNotContain("Nothing needs your attention", failed);
        handler.FailHiring = false;
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org));
        Assert.Contains("Nothing needs your attention", await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));
    }

    [Fact]
    public async Task StaffingMatchAppearsOnHireAndClearsOnTeamChange()
    {
        var org = Guid.NewGuid();
        var handler = new Handler { ItemCount = 0, Issues = new([]) };
        await using var fixture = new Fixture(handler);
        var output = await fixture.RenderAsync(org);
        handler.Matches = [new(Guid.NewGuid(), Guid.NewGuid(), "engineer", "Engineer", Guid.NewGuid(),
            "Planning lead", Guid.NewGuid(), "Delivery", 4, null, null, Guid.NewGuid(), "Morgan", Guid.NewGuid())];
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, AppRealtimeEvents.HiringRecommendationsChanged));
        Assert.Contains("Add Morgan to Delivery?", await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));
        handler.Matches = [];
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, AppRealtimeEvents.EmployeeDirectoryChanged));
        Assert.DoesNotContain("Add Morgan", await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));
    }

    [Fact]
    public async Task NamedComputeBlockerRendersOnceAndClearsOnComputeChange()
    {
        var org = Guid.NewGuid();
        var computeUri = $"/organizations/{org:D}/compute";
        var card = new OverviewIssueCard("compute:qa", null, null, "Prism Breaker", "Waiting for a browser workspace",
            "I need a Linux workspace to run the browser tests.", "Rohan Desai", "", true, false, [], [], [], "")
        {
            IsComputeBlocker = true, OwnerOrganizationUserId = Guid.NewGuid(),
            Actions = [new(Guid.NewGuid(), "Open Compute", computeUri)]
        };
        var handler = new Handler { ItemCount = 0, Issues = new([]) };
        await using var fixture = new Fixture(handler);
        var output = await fixture.RenderAsync(org);
        Assert.Contains("Nothing needs your attention", await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));
        handler.Issues = new([card]);
        handler.Setup = new("Failed", "Checking the compute service", null, null, "compute_checks_build_failed");
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, AppRealtimeEvents.WorkBoardChanged));
        var html = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.Contains("Compute from Rohan Desai", html);
        Assert.Contains("I need a Linux workspace to run the browser tests.", html);
        Assert.Contains($"href=\"{computeUri}\"", html);
        Assert.Contains("1 pending", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "attention-request compute"));

        handler.Issues = new([]);
        handler.Setup = handler.Setup with { State = "Ready", FailureCode = null };
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, AppRealtimeEvents.ComputeChanged));
        var recovered = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.DoesNotContain("Compute from Rohan Desai", recovered);
        Assert.Contains("Nothing needs your attention", recovered);
    }

    [Theory]
    [InlineData("compute_checks_build_failed", "Stopped", "Linux compute preparation failed", "compile the checks")]
    [InlineData("administrator_approval_required", "NeedsPermission", "Linux compute needs administrator approval", "administrator permission")]
    [InlineData("unrecognized-private-diagnostic", "Stopped", "Linux compute preparation failed", "setup stopped")]
    public async Task FailedComputePreparationShowsOneOwnerCardUntilRecovery(string failureCode, string health, string title, string explanation)
    {
        var org = Guid.NewGuid();
        var handler = new Handler { ItemCount = 0, Issues = new([]) };
        await using var fixture = new Fixture(handler);
        var output = await fixture.RenderAsync(org);
        handler.Setup = new("Failed", "Checking the compute service", DateTimeOffset.UtcNow, null, failureCode) { Health = health };
        for (var refresh = 0; refresh < 2; refresh++)
        {
            await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, AppRealtimeEvents.ComputeChanged));
            var html = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
            Assert.Contains(title, html);
            Assert.Contains(explanation, html);
            Assert.Contains("browser QA", html);
            Assert.DoesNotContain(failureCode, html);
            Assert.Contains($"href=\"/organizations/{org:D}/compute\"", html);
            Assert.Contains("1 pending", html);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "attention-request compute"));
        }
        handler.Setup = handler.Setup with { State = "Ready", FailureCode = null };
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, AppRealtimeEvents.ComputeChanged));
        var recovered = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.DoesNotContain(title, recovered);
        Assert.Contains("Nothing needs your attention", recovered);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveredIncidentClearsThroughRealtimeOrAttentionRefresh(bool manual)
    {
        var org = Guid.NewGuid();
        var handler = new Handler { IncludeIncident = true, ItemCount = 0 };
        await using var fixture = new Fixture(handler);
        var output = await fixture.RenderAsync(org);
        Assert.Contains("Planning coordination stopped", await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));
        handler.IncludeIncident = false; handler.Issues = new([]);
        if (manual)
        {
            var refresh = fixture.Activator.IconButtons.Single(x =>
                x.UserAttributes?.GetValueOrDefault("aria-label")?.ToString() == "Refresh attention items");
            await fixture.Renderer.Dispatcher.InvokeAsync(() => refresh.OnClick.InvokeAsync(new MouseEventArgs()));
        }
        else
            await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, AppRealtimeEvents.ProjectIncidentChanged));
        var html = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.DoesNotContain("Planning coordination stopped", html);
        Assert.Contains("Nothing needs your attention", html);
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.NoContent, null)]
    [InlineData(System.Net.HttpStatusCode.Forbidden, "Only a current business owner")]
    [InlineData(System.Net.HttpStatusCode.Conflict, "instance or its permissions changed")]
    [InlineData(System.Net.HttpStatusCode.ServiceUnavailable, "Could not allow access")]
    public async Task OverviewAllowsAccessInPlaceAndDisplaysFailures(System.Net.HttpStatusCode status, string? error)
    {
        var org = Guid.NewGuid();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler { IncludeCompute = true, GrantStatus = status,
            OnGrant = async () => { entered.SetResult(); await release.Task; } };
        await using var fixture = new Fixture(handler);
        var output = await fixture.RenderAsync(org);
        var button = fixture.Activator.Buttons.Single(x => x.Href is null && !x.Disabled &&
            x.ChildContent is not null && x.OnClick.HasDelegate && x.Variant == MudBlazor.Variant.Outlined);
        var click = fixture.Renderer.Dispatcher.InvokeAsync(() => button.OnClick.InvokeAsync(new MouseEventArgs()));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Renderer.Dispatcher.InvokeAsync(() => button.OnClick.InvokeAsync(new MouseEventArgs()));
        Assert.Equal(1, handler.GrantWrites);
        release.SetResult(); await click;
        var html = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.Equal($"/api/organizations/{org}/compute/{handler.EnvironmentId}/local-link", handler.GrantPath);
        Assert.True(handler.Enabled);
        if (error is null) Assert.DoesNotContain("Allow a local test link", html);
        else { Assert.Contains(error, html); Assert.Contains("Allow access", html); }
    }

    [Fact]
    public async Task ComputeEventsDismissAllowedAccessAndRecoverRevocationOnReconnect()
    {
        var org = Guid.NewGuid();
        var handler = new Handler { IncludeCompute = true };
        await using var fixture = new Fixture(handler);
        var output = await fixture.RenderAsync(org);
        Assert.Contains("Allow a local test link", await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));
        handler.ComputeAllowed = true;
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(Guid.NewGuid(), AppRealtimeEvents.ComputeChanged));
        Assert.Equal(1, handler.ComputeReads);
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, AppRealtimeEvents.ComputeChanged));
        Assert.Equal(2, handler.ComputeReads);
        Assert.DoesNotContain("Allow a local test link", await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));
        handler.ComputeAllowed = false;
        await fixture.Renderer.Dispatcher.InvokeAsync(() =>
            ((Action?)typeof(AppRealtimeState).GetField("Reconnected", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(fixture.Realtime))?.Invoke());
        Assert.Equal(3, handler.ComputeReads);
        Assert.Contains("Allow a local test link", await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));
    }

    [Fact]
    public async Task EventsDuringLoadingAreCoalescedAndReconnectRecoversCurrentState()
    {
        var org = Guid.NewGuid();
        var handler = new Handler();
        await using var fixture = new Fixture(handler);
        handler.OnFirstHiringRead = () =>
        {
            fixture.Publish(org);
            fixture.Publish(org);
        };
        var output = await fixture.RenderAsync(org);
        Assert.Equal(2, handler.HiringReads);
        fixture.Publish(Guid.NewGuid());
        Assert.Equal(2, handler.HiringReads);
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org));
        Assert.Equal(3, handler.HiringReads);
        await fixture.Renderer.Dispatcher.InvokeAsync(() =>
            ((Action?)typeof(AppRealtimeState).GetField("Reconnected", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(fixture.Realtime))?.Invoke());
        Assert.Equal(4, handler.HiringReads);
        Assert.Contains("Suggestion 4", await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Activator.Page!.Dispose());
        fixture.Publish(org);
        Assert.Equal(4, handler.HiringReads);
    }

    [Fact]
    public async Task OrganizationSwitchCancelsOldReadsAndDoesNotApplyTheirResults()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler { FirstHiringRead = async () => { entered.SetResult(); await release.Task; } };
        await using var fixture = new Fixture(handler);
        var render = fixture.RenderAsync(first);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Activator.Page!.SetParametersAsync(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(CommandCenter.OrganizationId)] = second })));
        release.SetResult();
        var output = await render.WaitAsync(TimeSpan.FromSeconds(5));
        var html = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.Contains($"Company {second:D}", html);
        Assert.Contains("Suggestion 2", html);
        Assert.DoesNotContain("Suggestion 1", html);
        Assert.True(handler.FirstToken.IsCancellationRequested);
    }

    [Fact]
    public async Task ExpansionShowsAndCollapsesTheMixedQueue()
    {
        var handler = new Handler { ItemCount = 6 };
        await using var fixture = new Fixture(handler);
        var output = await fixture.RenderAsync(Guid.NewGuid());
        Assert.DoesNotContain(">Plan 5<", await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));
        var buttons = fixture.Activator.Buttons.Where(x => x.UserAttributes?.ContainsKey("aria-expanded") == true && x.Class != "requested-hires").ToArray();
        Assert.Single(buttons);
        await fixture.Renderer.Dispatcher.InvokeAsync(() => buttons[0].OnClick.InvokeAsync(new MouseEventArgs()));
        var html = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.Contains(">Plan 5<", html);
        Assert.Contains(">Suggestion 5<", html);
        await fixture.Renderer.Dispatcher.InvokeAsync(() => buttons[0].OnClick.InvokeAsync(new MouseEventArgs()));
        html = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.DoesNotContain(">Plan 5<", html);
        Assert.DoesNotContain(">Suggestion 5<", html);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewOwnerQuestionAppearsAndClearsInTheMountedGroupedOverview(bool openEnded)
    {
        var org = Guid.NewGuid();
        var handler = new Handler { ItemCount = 0, Issues = new([]) };
        await using var fixture = new Fixture(handler);
        var output = await fixture.RenderAsync(org);
        var page = fixture.Activator.Page;
        var question = OwnerQuestion(openEnded);
        handler.Questions = [question]; handler.Issues = QuestionIssues(question);
        var reads = handler.IssueReads;
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(Guid.NewGuid(), CommunicationEvents.DecisionUpdated));
        Assert.Equal(reads, handler.IssueReads);
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, CommunicationEvents.DecisionUpdated));
        var html = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.Contains("Evelyn Brooks", html); Assert.Contains(question.Decision.Prompt, html);
        Assert.Contains("decision-preview-text", html);
        Assert.Contains("person-portrait", html);
        Assert.DoesNotContain("Review a project decision", html);
        Assert.Contains(openEnded ? "Send response" : "Confirm choice", html);
        Assert.Same(page, fixture.Activator.Page); Assert.Equal(reads + 1, handler.IssueReads);
        handler.Questions = []; handler.Issues = new([]);
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, CommunicationEvents.DecisionUpdated));
        html = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.DoesNotContain(question.Decision.Prompt, html); Assert.Contains("Nothing needs your attention", html);
    }

    [Fact]
    public async Task QuestionArrivingDuringAnOverviewLoadRefreshesItsOlderIssueSnapshot()
    {
        var org = Guid.NewGuid(); var question = OwnerQuestion(true);
        var handler = new Handler { ItemCount = 0, Issues = new([]) };
        await using var fixture = new Fixture(handler);
        handler.OnFirstHiringRead = () => {
            handler.Questions = [question]; handler.Issues = QuestionIssues(question);
            fixture.Publish(org, CommunicationEvents.DecisionUpdated);
        };
        var output = await fixture.RenderAsync(org);
        Assert.Equal(2, handler.IssueReads);
        Assert.Contains(question.Decision.Prompt, await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedGroupedRefreshShowsCurrentQuestionsInsteadOfRetainingAnEmptySnapshot(bool openEnded)
    {
        var org = Guid.NewGuid();
        var handler = new Handler { ItemCount = 0, Issues = new([]) };
        await using var fixture = new Fixture(handler);
        var output = await fixture.RenderAsync(org);
        Assert.Contains("Nothing needs your attention", await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));

        var question = OwnerQuestion(openEnded);
        handler.Questions = [question]; handler.IssueStatus = System.Net.HttpStatusCode.InternalServerError;
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, CommunicationEvents.DecisionUpdated));
        var html = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.Contains("Evelyn Brooks", html); Assert.Contains(question.Decision.Prompt, html);
        Assert.Contains(openEnded ? "Send response" : "Confirm choice", html);
        Assert.Contains("Issue status could not be refreshed", html);
        var attention = html[html.IndexOf("aria-label=\"Pending attention items\"", StringComparison.Ordinal)..];
        Assert.Contains("Issue status could not be refreshed", attention[..attention.IndexOf("</section>", StringComparison.Ordinal)]);
        Assert.DoesNotContain("Nothing needs your attention", html);

        // Recovery replaces the source fallback with one grouped card, without navigating away.
        handler.IssueStatus = System.Net.HttpStatusCode.OK; handler.Issues = QuestionIssues(question);
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, CommunicationEvents.DecisionUpdated));
        html = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.Equal(1, html.Split("Confirm choice").Length - 1 + html.Split("Send response").Length - 1);
        Assert.DoesNotContain("Issue status could not be refreshed", html);
    }

    [Fact]
    public async Task FailedGroupedRefreshDoesNotKeepAnAnsweredCardOrClaimTheQueueIsClear()
    {
        var org = Guid.NewGuid(); var question = OwnerQuestion(true);
        var handler = new Handler { ItemCount = 0, Questions = [question], Issues = QuestionIssues(question) };
        await using var fixture = new Fixture(handler);
        var output = await fixture.RenderAsync(org);
        handler.Questions = []; handler.IssueStatus = System.Net.HttpStatusCode.InternalServerError;
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, CommunicationEvents.DecisionUpdated));
        var html = await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        Assert.DoesNotContain(question.Decision.Prompt, html);
        Assert.DoesNotContain("Nothing needs your attention", html);
        Assert.Contains("Issue status could not be refreshed", html);
        Assert.Contains("Status incomplete", html);

        handler.Issues = new([]); handler.IssueStatus = System.Net.HttpStatusCode.OK;
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Publish(org, CommunicationEvents.DecisionUpdated));
        Assert.Contains("Nothing needs your attention", await fixture.Renderer.Dispatcher.InvokeAsync(output.ToHtmlString));
    }

    private static PendingAgentQuestionResponse OwnerQuestion(bool openEnded) => new(Guid.NewGuid(), Guid.NewGuid(), "Evelyn Brooks",
        new(Guid.NewGuid(), "How would you like hiring approvals handled?", "Pending",
            openEnded ? [] : [new("review", "Review each hire", "Review candidates before hiring", true)], openEnded ? "" : "review",
            null, null, DateTimeOffset.UtcNow, null));
    private static OverviewIssueDirectory QuestionIssues(PendingAgentQuestionResponse question) => new([
        new("question:" + question.Decision.Id.ToString("N"), null, null, "Business direction", "Hiring preferences need your response",
            "Evelyn needs your direction.", question.AgentName, "Respond to the current question", true, false, [], [question], [], question.Decision.Prompt)]);

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        public CapturingActivator Activator { get; } = new();
        public AppRealtimeState Realtime { get; }
        public HtmlRenderer Renderer { get; }
        public Fixture(Handler handler)
        {
            var services = new ServiceCollection().AddLogging();
            services.AddMudServices(); services.AddCSweetLocalization();
            services.AddCSweetApiClients();
            services.AddSingleton<IJSRuntime, NoJavaScript>();
            services.AddSingleton<NavigationManager, TestNavigation>();
            services.AddSingleton<IComponentActivator>(Activator);
            services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("http://localhost") });
            services.AddScoped<AppRealtimeState>();
            services.AddScoped<IAgentApiClient, AgentApiClient>();
            _services = services.BuildServiceProvider();
            Realtime = _services.GetRequiredService<AppRealtimeState>();
            Renderer = new HtmlRenderer(_services, _services.GetRequiredService<ILoggerFactory>());
        }
        public Task<Microsoft.AspNetCore.Components.Web.HtmlRendering.HtmlRootComponent> RenderAsync(Guid org) =>
            Renderer.Dispatcher.InvokeAsync(() => Renderer.RenderComponentAsync<CommandCenter>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(CommandCenter.OrganizationId)] = org })));
        public void Publish(Guid org, string eventType = AppRealtimeEvents.HiringRecommendationsChanged) => typeof(AppRealtimeState).GetMethod("Receive", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(Realtime, [new AppRealtimeEventEnvelope(Guid.NewGuid(), 1, eventType,
                org, "hiring", DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(new { }))]);
        public async ValueTask DisposeAsync() { await Renderer.DisposeAsync(); await _services.DisposeAsync(); }
    }
    private sealed class CapturingActivator : IComponentActivator
    {
        public CommandCenter? Page { get; private set; }
        public List<MudButton> Buttons { get; } = [];
        public List<MudIconButton> IconButtons { get; } = [];
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)System.Activator.CreateInstance(type)!;
            if (component is CommandCenter page) Page = page;
            if (component is MudButton button) Buttons.Add(button);
            if (component is MudIconButton iconButton) IconButtons.Add(iconButton);
            return component;
        }
    }
    private sealed class Handler : HttpMessageHandler
    {
        public Action? OnFirstHiringRead { get; set; }
        public Func<Task>? FirstHiringRead { get; set; }
        public CancellationToken FirstToken { get; private set; }
        public int HiringReads { get; private set; }
        public bool FailHiring { get; set; }
        public int ItemCount { get; set; } = 1;
        public OverviewIssueDirectory? Issues { get; set; }
        public System.Net.HttpStatusCode IssueStatus { get; set; } = System.Net.HttpStatusCode.OK;
        public IReadOnlyList<PendingAgentQuestionResponse> Questions { get; set; } = [];
        public int IssueReads { get; private set; }
        public bool IncludeCompute { get; set; }
        public IReadOnlyList<StaffingMatch> Matches { get; set; } = [];
        public ComputeSetupStatus? Setup { get; set; }
        public bool IncludeIncident { get; set; }
        public bool ComputeAllowed { get; set; }
        public int ComputeReads { get; private set; }
        private readonly Guid _environmentId = Guid.NewGuid();
        public Guid EnvironmentId => _environmentId;
        public System.Net.HttpStatusCode GrantStatus { get; set; } = System.Net.HttpStatusCode.NoContent;
        public Func<Task>? OnGrant { get; set; }
        public int GrantWrites { get; private set; }
        public string? GrantPath { get; private set; }
        public bool Enabled { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Put && path.EndsWith("/local-link"))
            {
                GrantWrites++; GrantPath = path;
                Enabled = (await request.Content!.ReadFromJsonAsync<JsonElement>(token)).GetProperty("enabled").GetBoolean();
                if (OnGrant is not null) await OnGrant();
                if (GrantStatus == System.Net.HttpStatusCode.NoContent) ComputeAllowed = true;
                return new(GrantStatus);
            }
            object result;
            if (path.EndsWith("/personal-todos/issues"))
            {
                IssueReads++;
                if (IssueStatus != System.Net.HttpStatusCode.OK) return new(IssueStatus);
                if (Issues is null) return new(System.Net.HttpStatusCode.NotFound);
                result = Issues;
            }
            else if (path.EndsWith("/dashboard/hiring"))
            {
                var read = ++HiringReads;
                if (FailHiring) return new(System.Net.HttpStatusCode.ServiceUnavailable);
                if (read == 1)
                {
                    FirstToken = token;
                    OnFirstHiringRead?.Invoke();
                    if (FirstHiringRead is not null) await FirstHiringRead();
                }
                result = new HiringBacklogResponse(Enumerable.Range(0, ItemCount).Select(i =>
                    new HiringRecommendationResponse(Guid.NewGuid(), null, $"Suggestion {(ItemCount == 1 ? read : i)}", "Objective",
                        "Pending", null, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
                    { RemainingHeadcount = 1, HiringUrl = "/marketplace" }).ToArray()) { StaffingMatches = Matches };
            }
            else if (path.EndsWith("/inference-budgets/finance"))
                result = new BusinessFinance(DateTimeOffset.UtcNow, null, true, null, null, null, false, [], [], 0);
            else if (path.EndsWith("/personal-todos/attention")) result = Array.Empty<BlockedWorkAttentionResponse>();
            else if (path.EndsWith("/dashboard/layout")) result = new DashboardLayoutRequest(DashboardWidgets.DefaultOrder);
            else if (path.EndsWith("/compute"))
            {
                ComputeReads++;
                result = new ComputeDashboard(DateTimeOffset.UtcNow, Setup, IncludeCompute
                    ? [new(_environmentId, "Victor Lin", "Prismatic Break", "Ready", "Running", "linux", 2, 2048, 20480,
                        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1), null, ComputeAllowed) { LocalLinkRequested = true }] : [], false, true);
            }
            else if (path.EndsWith("/dashboard")) result = new CompanyDashboardResponse(new([], null), new([], null));
            else if (path.EndsWith("/dashboard/activity")) result = new CurrentActivityPage(DateTimeOffset.UtcNow, 0, [], null);
            else if (path.EndsWith("/users") || path.EndsWith("/installations")) result = Array.Empty<object>();
            else if (path.EndsWith("/inspection")) result = new ProjectPortfolioResponse(DateTimeOffset.UtcNow, 0, 0, []);
            else if (path.EndsWith("/questions/pending")) result = Questions;
            else if (path.EndsWith("/approvals")) result = new ApprovalDashboardResponse(Guid.NewGuid(), ItemCount,
                Enumerable.Range(0, ItemCount).Select(i => new ApprovalDashboardItemResponse(Guid.NewGuid(), ApprovalDashboardKinds.ResourceChange,
                    $"Plan {i}", "Summary", "Pending", "Producer", "Owner", DateTimeOffset.UtcNow, null, "/approvals", true)).ToArray())
                { ProjectIncidents = IncludeIncident ? [new(Guid.NewGuid(), Guid.NewGuid(), "Shatterbeat", "Naomi Chen",
                    "Planning coordination stopped", "Planning failed", "Investigate", "/report", DateTimeOffset.UtcNow)] : [] };
            else result = new { name = $"Company {path.Split('/').Last()}" };
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(result, result.GetType()) };
        }
    }
    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => ValueTask.FromResult(default(T)!);
    }
}
