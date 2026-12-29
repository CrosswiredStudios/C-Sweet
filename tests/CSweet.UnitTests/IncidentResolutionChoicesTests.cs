using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;
using CSweet.UI.Components;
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

public sealed class IncidentResolutionChoicesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChoiceAndCustomAnswerStayInlineAndKeepTheirRetryKey(bool custom)
    {
        await using var f = new Fixture();
        var root = await f.Render();
        await f.Renderer.Dispatcher.InvokeAsync(() => f.Capture.Options!.SelectedChanged.InvokeAsync(custom ? DecisionChoices.Other : "reconcile"));
        if (custom)
        {
            Assert.Contains("Your blocker resolution", await f.Renderer.Dispatcher.InvokeAsync(root.ToHtmlString));
            await f.Renderer.Dispatcher.InvokeAsync(() =>
            {
                typeof(IncidentResolutionChoices).GetField("_direction", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(f.Capture.Choices, "Collect the audio contract details first.");
                typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(f.Capture.Choices, null);
            });
        }
        var submit = Assert.Single(f.Capture.Buttons, b => b.Variant == Variant.Filled);
        async Task Submit() => await f.Renderer.Dispatcher.InvokeAsync(() => submit.OnClick.InvokeAsync(new MouseEventArgs()));
        f.Handler.Fail = true; await Submit();
        Assert.Contains("Try again", await f.Renderer.Dispatcher.InvokeAsync(root.ToHtmlString));
        f.Handler.Fail = false; await Submit(); await Submit();
        Assert.Equal(2, f.Handler.Requests.Count); Assert.Equal(f.Handler.Requests[0].IdempotencyKey, f.Handler.Requests[1].IdempotencyKey);
        Assert.Equal(custom ? null : "reconcile", f.Handler.Requests[1].OptionId);
        Assert.Equal(custom ? "Collect the audio contract details first." : null, f.Handler.Requests[1].SomethingElse);
        Assert.Equal(1, f.Answers);
        Assert.Contains("Fix requested", await f.Renderer.Dispatcher.InvokeAsync(root.ToHtmlString));
    }

    [Fact]
    public async Task IncidentCardUsesReporterIdentityAndFullReportWithoutDuplicatingTheQuestionCount()
    {
        await using var f = new Fixture(); var employee = Guid.NewGuid();
        var report = new ProjectIncidentAttentionResponse(f.Decision.IncidentId!.Value, Guid.NewGuid(), "Prism Break", "Same employee name",
            "Scope reconciliation is blocked", "Old facts", "Next step", "/report", DateTimeOffset.UtcNow)
            { ReporterOrganizationUserId = employee, OwnerReport = "The authority decisions are recorded. Update the accepted brief and collect the missing logistics facts.",
                ResolutionDecision = f.Decision, ReportConversationId = f.Chat };
        var root = await f.Renderer.Dispatcher.InvokeAsync(() => f.Renderer.RenderComponentAsync<ProjectIncidentAttentionCard>(ParameterView.FromDictionary(new Dictionary<string, object?>
            { ["OrganizationId"] = f.Org, ["Incident"] = report })));
        var html = await f.Renderer.Dispatcher.InvokeAsync(root.ToHtmlString);
        Assert.Contains(report.OwnerReport, html); Assert.DoesNotContain("Old facts", html);
        Assert.Equal(employee, Assert.Single(f.Capture.Avatars).EmployeeId);
        var questions = new[] { new PendingAgentQuestionResponse(f.Chat, employee, report.ReporterName, f.Decision) };
        Assert.Empty(OverviewAttentionItems.StandaloneQuestions(questions, [report]));
        Assert.Empty(OverviewAttentionItems.StandaloneQuestions(questions, []));
        Assert.Single(OverviewAttentionItems.StandaloneQuestions(questions, null));
        Assert.Single(OverviewAttentionItems.FallbackIssues([], questions, [report]).Items.SelectMany(x => x.Questions));
        Assert.Empty(OverviewAttentionItems.FallbackIssues([], questions, []).Items);
        var changed = report with { ResolutionDecision = f.Decision with { IncidentReportRevision = 2 } };
        Assert.Empty(OverviewAttentionItems.FallbackIssues([], questions, [changed]).Items.SelectMany(x => x.Questions));
        Assert.Empty(OverviewAttentionItems.FallbackIssues([], questions, [report with { IsStatusReport = true }]).Items.SelectMany(x => x.Questions));
    }

    [Theory]
    [InlineData("Outdated")]
    [InlineData("Superseded")]
    public async Task OutdatedChoicesDoNotRenderAnActionMenu(string status)
    {
        await using var f = new Fixture(); f.Decision = f.Decision with { Status = status };
        var root = await f.Render(); var html = await f.Renderer.Dispatcher.InvokeAsync(root.ToHtmlString);
        Assert.Contains("blocker changed", html); Assert.Null(f.Capture.Options); Assert.Empty(f.Handler.Requests);
    }

    [Fact]
    public async Task ClosedResolutionRequestNeedsNoResponse()
    {
        await using var f = new Fixture(); f.Decision = f.Decision with { Status = "Cancelled" };
        var root = await f.Render(); var html = await f.Renderer.Dispatcher.InvokeAsync(root.ToHtmlString);
        Assert.Contains("No response is needed", html); Assert.Null(f.Capture.Options); Assert.Empty(f.Handler.Requests);
    }

    [Fact]
    public async Task Stale_answer_disables_the_old_menu_and_prevents_a_second_submission()
    {
        await using var f = new Fixture();
        f.Handler.Stale = true;
        var root = await f.Render();
        await f.Renderer.Dispatcher.InvokeAsync(() => f.Capture.Options!.SelectedChanged.InvokeAsync("reconcile"));
        var button = Assert.Single(f.Capture.Buttons, b => b.Variant == Variant.Filled);
        for (var n = 0; n < 2; n++)
            await f.Renderer.Dispatcher.InvokeAsync(() => button.OnClick.InvokeAsync(new MouseEventArgs()));
        Assert.Single(f.Handler.Requests);
        Assert.Contains("blocker changed", await f.Renderer.Dispatcher.InvokeAsync(root.ToHtmlString));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider services;
        public Guid Org { get; } = Guid.NewGuid(); public Guid Chat { get; } = Guid.NewGuid();
        public ExecutiveDecisionCardResponse Decision { get; set; } = new(Guid.NewGuid(), "How should I help resolve this blocker?", "Pending",
            [new("reconcile", "Reconcile the accepted brief", "Coordinate its update", true), new("facts", "Collect facts", "Ask for missing logistics", false)],
            "reconcile", null, null, DateTimeOffset.UtcNow, null) { IncidentId = Guid.NewGuid(), IncidentReportRevision = 1 };
        public Capturing Capture { get; } = new(); public Handler Handler { get; } = new(); public HtmlRenderer Renderer { get; }
        public int Answers;
        public Fixture()
        {
            var collection = new ServiceCollection().AddLogging(); collection.AddMudServices(); collection.AddCSweetLocalization();
            collection.AddSingleton<IComponentActivator>(Capture); collection.AddSingleton<IJSRuntime, NoJs>(); collection.AddSingleton<NavigationManager, Navigation>();
            collection.AddSingleton(new HttpClient(Handler) { BaseAddress = new("http://localhost/") });
            collection.AddSingleton<AppRealtimeState>();
            services = collection.BuildServiceProvider(); Renderer = new(services, services.GetRequiredService<ILoggerFactory>());
        }
        public Task<Microsoft.AspNetCore.Components.Web.HtmlRendering.HtmlRootComponent> Render() => Renderer.Dispatcher.InvokeAsync(() =>
            Renderer.RenderComponentAsync<IncidentResolutionChoices>(ParameterView.FromDictionary(new Dictionary<string, object?> {
                ["OrganizationId"] = Org, ["ConversationId"] = Chat, ["Decision"] = Decision,
                ["Answered"] = EventCallback.Factory.Create(this, () => Answers++) })));
        public async ValueTask DisposeAsync() { await Renderer.DisposeAsync(); await services.DisposeAsync(); }
    }
    private sealed class Capturing : IComponentActivator
    {
        public IncidentResolutionChoices? Choices; public DecisionChoices? Options;
        public List<MudButton> Buttons { get; } = []; public List<PersonAvatarContent> Avatars { get; } = [];
        public IComponent CreateInstance(Type type)
        {
            var instance = (IComponent)Activator.CreateInstance(type)!;
            if (instance is IncidentResolutionChoices c) Choices = c;
            if (instance is DecisionChoices o) Options = o;
            if (instance is MudButton b) Buttons.Add(b);
            if (instance is PersonAvatarContent a) Avatars.Add(a);
            return instance;
        }
    }
    private sealed class Handler : HttpMessageHandler
    {
        public bool Stale;
        public bool Fail; public List<AnswerExecutiveDecisionRequest> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/wording"))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new DecisionWordingResponse("I would update the plan.", "You could review the changes.")) };
            if (request.RequestUri!.AbsolutePath.EndsWith("/explain"))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new DecisionExplanationResponse("The team will update its plan.")) };
            Requests.Add((await request.Content!.ReadFromJsonAsync<AnswerExecutiveDecisionRequest>(token))!);
            if (Stale) return new(HttpStatusCode.Conflict) {
                Content = JsonContent.Create(new AnswerExecutiveDecisionResponse(false, "decision_not_pending", "Refresh")) };
            return new(Fail ? HttpStatusCode.Conflict : HttpStatusCode.OK) { Content = JsonContent.Create(new AnswerExecutiveDecisionResponse(!Fail, null,
                Fail ? "Try again" : "Submitted")) };
        }
    }
    private sealed class Navigation : NavigationManager { public Navigation() => Initialize("http://localhost/", "http://localhost/"); protected override void NavigateToCore(string uri, bool forceLoad) => throw new InvalidOperationException("Resolution answers must remain inline."); }
    private sealed class NoJs : IJSRuntime { public ValueTask<T> InvokeAsync<T>(string id, object?[]? args) => ValueTask.FromResult(default(T)!); public ValueTask<T> InvokeAsync<T>(string id, CancellationToken token, object?[]? args) => ValueTask.FromResult(default(T)!); }
}
