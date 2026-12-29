using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Contracts.Agents;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;
using CSweet.UI.Components;
using CSweet.UI.Components.Projects;
using CSweet.WorkManagement.Contracts;
using CSweet.UI.Localization;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed partial class AttentionNotificationCardTests
{
    private static readonly Guid Agent = Guid.NewGuid(), Installation = Guid.NewGuid(), Organization = Guid.NewGuid();
    private static PendingAgentQuestionResponse Question(string prompt, bool freeText = false) => new(Guid.NewGuid(), Agent, "Evelyn Brooks",
        new(Guid.NewGuid(), prompt, "Pending", freeText ? [] : [new("review", "Review each hire", "Choose candidates before hiring", true)],
            freeText ? "" : "review", null, null, DateTimeOffset.UtcNow, null));
    private static OverviewIssueCard Group(params PendingAgentQuestionResponse[] questions) => new("case:scope", Guid.NewGuid(), Guid.NewGuid(),
        "Prism Break", "Confirm the next step", "The team needs your direction before continuing this work.", "Evelyn Brooks",
        "Your response returns to the accountable agent.", true, false, [], questions, [], "Complete supporting evidence stays available.") { OwnerOrganizationUserId = Agent };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActionableQuestionRetainsMarkdownPortraitAndPromptBesideItsControls(bool grouped)
    {
        await using var fixture = new Fixture();
        var question = Question("**How should hiring approvals work?**\n\nChoose how involved you would like to be.");
        var item = grouped ? Group(question) : Group(question) with { IssueId = null };
        var html = await fixture.RenderAsync(item);
        Assert.Contains("<strong>How should hiring approvals work?</strong>", html);
        Assert.Contains("_content/CSweet.UI/images/agents/chief-of-staff-v1.jpg", html);
        Assert.Contains("Chief of Staff", html);
        Assert.Contains("decision-preview-text", html);
        Assert.Contains("Confirm choice", html);
        Assert.DoesNotContain("rows=\"3\"", html);
        if (grouped) Assert.True(html.IndexOf("decision-preview-text", StringComparison.Ordinal) < html.IndexOf("<details class=\"issue-details\"", StringComparison.Ordinal));
        else Assert.DoesNotContain("Confirm the next step", html);
    }

    [Fact]
    public async Task GroupKeepsEachQuestionVisibleAndDoesNotRepeatAnIncidentDecision()
    {
        await using var fixture = new Fixture();
        var first = Question("How should hiring approvals work?");
        var second = Question("What would you like the game to feel like?", true);
        var incident = new ProjectIncidentAttentionResponse(Guid.NewGuid(), Guid.NewGuid(), "Prism Break", "Evelyn Brooks", "A direction is needed",
            "A retained question owns the next step.", "Choose a response", "/report", DateTimeOffset.UtcNow) {
            ReporterOrganizationUserId = Agent, ResolutionDecision = first.Decision, ReportConversationId = first.ConversationId };
        var item = Group(first, second, first) with { Incidents = [incident] };
        var html = await fixture.RenderAsync(item);
        var visible = html[..html.IndexOf("<details class=\"issue-details\"", StringComparison.Ordinal)];
        Assert.Contains(first.Decision.Prompt, visible); Assert.Contains(second.Decision.Prompt, visible);
        Assert.Equal(1, visible.Split("Confirm choice").Length - 1);
        Assert.Equal(1, visible.Split("Send response").Length - 1);
        Assert.Contains("rows=\"4\"", visible);
        Assert.DoesNotContain("class=\"incident-resolution\"", visible);
        Assert.Contains("embedded-request", visible);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryUsesItsOwnPresentationAndStatusNeverAddsRetryAuthority(bool actionable)
    {
        await using var fixture = new Fixture();
        var work = new BlockedWorkAttentionResponse(Guid.NewGuid(), Agent, "Evelyn Brooks", "Manager", "Resume the retained request", "Current access needs review", 3, true, "/work") { RetryKey = "overview-retry:verified" };
        var item = Group() with { IssueId = null, Work = [work], RequiresUserAction = actionable };
        var html = await fixture.RenderAsync(item);
        Assert.Equal(actionable, html.Contains(">Retry<", StringComparison.Ordinal));
        Assert.Contains("View affected work", html);
        Assert.DoesNotContain(">" + work.Title + "<", html[..html.IndexOf("<details class=\"issue-details\"", StringComparison.Ordinal)]);
        Assert.Contains("_content/CSweet.UI/images/agents/chief-of-staff-v1.jpg", html);
        if (!actionable) Assert.Contains("No action needed from you.", html);
    }

    [Fact]
    public async Task UnknownTypeHasAnInformationalFallbackWithoutRenderingArbitraryPayloadOrActions()
    {
        await using var fixture = new Fixture();
        var html = await fixture.RenderAsync(new { Kind = "Approve", Payload = "private-provider-payload" });
        Assert.Contains("Review this notification", html);
        Assert.DoesNotContain("private-provider-payload", html);
        Assert.DoesNotContain("Confirm choice", html);
    }

    [Fact]
    public async Task ANewQuestionInTheSameMountedNotificationDoesNotInheritThePreviousDraft()
    {
        await using var fixture = new Fixture();
        await fixture.RenderAsync(Question("What is the initial direction?", true));
        await fixture.ReplaceQuestionAsync(Question("What should happen next?", true));
    }

    [Fact]
    public async Task OptionalVisualPreviewUsesTheActualTypedComponents()
    {
        await using var fixture = new Fixture();
        var choice = Question("How involved would you like to be in hiring?");
        var direction = Question("What kind of game would you like to make?\n\nShare the player experience, target platform and any constraints.", true);
        var status = Group() with { Key = "team", Title = "The team is preparing your project", Summary = "Your approved direction is recorded. The producer is checking the current roster.", NextAction = "The producer owns the next step.", RequiresUserAction = false };
        var items = new object[] { Group(choice) with { IssueId = null }, direction, Group(Question("Should we proceed with the proposed approach?")), status };
        var rendered = new List<string>();
        foreach (var item in items) rendered.Add(await fixture.RenderAsync(item));
        Assert.All(rendered, html => Assert.Contains("attention-request", html));
        if (Environment.GetEnvironmentVariable("CSWEET_UI_PREVIEW_DIRECTORY") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "cards-fragment.html"), string.Join("\n", rendered));
        }
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("changed")]
    [InlineData("approved")]
    [InlineData("hold")]
    [InlineData("gone")]
    public async Task OverviewReviewsExactBuildPackagesAndPostsOnlyTheDisplayedDigest(string scenario)
    {
        var project = Guid.NewGuid();
        var handler = new Packages(project, scenario);
        await using var fixture = new Fixture(handler);
        var item = Group() with { Key = $"pipeline:{project:N}", IssueId = null, WorkstreamId = project,
            Title = "Review build dependencies", PackageReviewBuildId = Guid.NewGuid() };
        var html = await fixture.RenderAsync(item);
        Assert.Contains($"/organizations/{Organization}/projects/{project}?tab=delivery", html);
        Assert.Equal(0, handler.Posts);
        if (scenario == "gone")
        {
            Assert.Contains("no pending package request", html);
            Assert.DoesNotContain("Approve and resume", html);
            return;
        }
        Assert.Contains("e4c83a97085c", html);
        if (scenario == "approved")
        {
            Assert.Contains("Retry build", html);
            Assert.DoesNotContain("Approve and resume", html);
        }
        else
        {
            Assert.Contains("https://registry.npmjs.org/vite/-/vite-8.4.4.tgz", html);
            Assert.Contains("sha512-abc", html);
            Assert.Contains("Compute workspaces", html);
            if (scenario == "hold")
            {
                Assert.Contains("Certify the provider", html);
                Assert.DoesNotContain("Approve and resume", html);
                return;
            }
            Assert.Contains("Approve and resume builds", html);
        }
        var after = await fixture.SubmitTwiceAsync();
        Assert.Equal(1, handler.Posts);
        Assert.Equal(scenario == "changed" ? 0 : 1, fixture.Refreshes);
        Assert.Contains(scenario == "changed" ? "The request changed" : "Builds requeued", after);
    }

    [Fact]
    public async Task BlockedDeliveryShowsPackageReviewInsteadOfDuplicateRetryOrEmptyDeploymentLink()
    {
        var project = Guid.NewGuid();
        await using var fixture = new Fixture(new Packages(project, "approve"));
        var html = await fixture.DeliveryAsync(project);
        Assert.Contains("Tools and libraries", html);
        Assert.Contains("Ask me", html);
        Assert.Contains("Approve and resume builds", html);
        Assert.Contains("Awaiting first deployment", html);
        Assert.Contains("1 waiting", html);
        Assert.DoesNotContain("Retry build", html);
        Assert.DoesNotContain("Latest healthy build", html);
        if (Environment.GetEnvironmentVariable("CSWEET_UI_PREVIEW_DIRECTORY") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            var card = await fixture.RenderAsync(Group() with { WorkstreamId = project, Title = "Review build dependencies",
                PackageReviewBuildId = Guid.NewGuid() });
            await File.WriteAllTextAsync(Path.Combine(folder, "pipeline-fragment.html"), html + "\n" + card);
        }
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    [InlineData("request-changes")]
    [InlineData("conflict")]
    [InlineData("missing")]
    [InlineData("hold")]
    [InlineData("mismatch")]
    public async Task PipelineCardReviewsAndSubmitsOnlyTheDisplayedRevision(string scenario)
    {
        var project = Guid.NewGuid();
        var handler = new Proposal(project, scenario);
        await using var fixture = new Fixture(handler);
        var html = await fixture.RenderAsync(Group() with { Key = $"pipeline:{project:N}", IssueId = null,
            WorkstreamId = project, Title = "Review build pipeline revision 3", PipelineReviewRevision = 3 });
        if (Environment.GetEnvironmentVariable("CSWEET_UI_PREVIEW_DIRECTORY") is { Length: > 0 } folder)
            await File.WriteAllTextAsync(Path.Combine(folder, $"pipeline-review-{scenario}.html"), html);
        var start = html.IndexOf("<details class=\"inspection\"", StringComparison.Ordinal);
        Assert.True(start > 0);
        var end = html.LastIndexOf("</details>", StringComparison.Ordinal);
        var details = html[start..end];
        var summary = html[..start];
        Assert.DoesNotContain(" open", details[..details.IndexOf('>')]);
        Assert.Contains("Allow automatic builds?", summary);
        Assert.Contains("Assigned builder", summary);
        Assert.Contains("publish a release", summary);
        foreach (var text in new[] { "Build details", "Pipeline revision 3", "Owner review required.", "games/demo",
            ".csweet/pipeline.json", "Software and compute permissions stay separate", "Technical details", "Refresh review", "View delivery" })
        {
            Assert.Contains(text, details);
            Assert.DoesNotContain(text, summary);
        }
        foreach (var action in new[] { "Approve", "Request changes", "Reject" })
            Assert.Contains(action, html[end..]);
        Assert.Empty(handler.Posts);
        if (scenario == "hold")
        {
            Assert.Contains("Restore access", summary);
            Assert.True(fixture.ApprovalDisabled);
            return;
        }
        Assert.False(fixture.ApprovalDisabled);
        if (scenario == "missing")
        {
            Assert.Contains("available to review", summary);
            Assert.Contains("steps the team adds or changes later", summary);
            Assert.Contains("No declaration", details);
            Assert.DoesNotContain("No build commands declared", html);
            return;
        }
        Assert.Contains("can change without another approval", summary);
        Assert.Contains("npm run build", details);
        Assert.Contains("QA site", details);
        Assert.Contains("2048 MiB RAM", details);
        Assert.Contains("dist", details);
        if (scenario == "mismatch")
        {
            Assert.Contains("Site output mismatch", summary);
            return;
        }
        var after = await fixture.DecidePipelineAsync(scenario);
        var sent = Assert.Single(handler.Posts);
        Assert.Equal("displayed", sent.Digest);
        Assert.Equal(scenario == "conflict" ? "approve" : scenario, sent.Action);
        if (scenario == "request-changes") Assert.Equal("Update the build steps", sent.Note);
        Assert.Equal(scenario == "conflict" ? 0 : 1, fixture.Refreshes);
        Assert.Contains(scenario == "conflict" ? "Refresh the review" : "Decision saved", after);
    }

    [Theory]
    [InlineData("Proposed")]
    [InlineData("ChangesRequested")]
    [InlineData("Rejected")]
    public async Task DeliveryOffersTheSameReviewOnlyWhileProposed(string status)
    {
        var project = Guid.NewGuid();
        var handler = new Proposal(project, status);
        await using var fixture = new Fixture(handler);
        var html = await fixture.DeliveryAsync(project);
        Assert.DoesNotContain("Activate pipeline", html);
        Assert.DoesNotContain("Use independent source QA", html);
        if (status == "Proposed")
        {
            Assert.Contains("Allow automatic builds?", html);
            Assert.Contains("Pipeline revision 3", html);
            Assert.Contains("npm run build", html);
            Assert.Contains("Approve", html);
            Assert.Contains("Request changes", html);
            Assert.Contains("Reject", html);
        }
        else
        {
            Assert.DoesNotContain("Request changes", html);
            Assert.Contains("Owner feedback", html);
        }
        Assert.Empty(handler.Posts);
    }

    private sealed class Proposal(Guid project, string scenario) : HttpMessageHandler
    {
        private readonly Guid repo = Guid.NewGuid();
        public List<PipelineReviewDecision> Posts { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var api = $"/api/core/organizations/{Organization}/workstreams/{project}/pipeline";
            if (request.RequestUri!.AbsolutePath == api)
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new ProjectPipelineSnapshot(project,
                    [new(repo, 3, scenario, null, ".") { Execution = new() }], [], null, null, null, 0)
                    { Readiness = scenario == "Proposed" ? null : new(repo, scenario, "Owner feedback", null, null) }) };
            if (request.RequestUri.AbsolutePath == $"{api}/software")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(
                    new SoftwareQueue(new(0, null, false, false, false, null), [], new([], null))) };
            Assert.Equal($"{api}/3/review", request.RequestUri.AbsolutePath);
            if (request.Method == HttpMethod.Post)
            {
                Posts.Add((await request.Content!.ReadFromJsonAsync<PipelineReviewDecision>(token))!);
                return new(scenario == "conflict" ? HttpStatusCode.Conflict : HttpStatusCode.NoContent);
            }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PipelineReview("displayed",
                new(repo, 3, "Proposed", null, ".") { Execution = new() },
                "Assigned builder", "games/demo", "main", "Owner review required.",
                scenario == "hold" ? "Restore access before approving." : null, new string('a', 40),
                scenario is "missing" or "hold" ? null : new ProjectDeclaration(1, [new("build", ["npm","run","build"])],
                    [new("web", "static-site", "dist")]) { Environment = new("linux", "x64", new(2,2048,512)) },
                scenario switch { "missing" => "No declaration", "mismatch" => "Site output mismatch", _ => null })) };
        }
    }

    private sealed class Packages(Guid project, string scenario) : HttpMessageHandler
    {
        private readonly Guid run = Guid.NewGuid();
        private readonly string digest = new('a', 64);
        public int Posts;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var api = $"/api/core/organizations/{Organization}/workstreams/{project}/pipeline";
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal($"{api}/packages?digest={digest}", request.RequestUri!.PathAndQuery);
                Assert.Null(request.Content);
                Posts++;
                return Task.FromResult(new HttpResponseMessage(scenario == "changed" ? HttpStatusCode.Conflict : HttpStatusCode.NoContent));
            }
            const string sha = "e4c83a97085c1234";
            if (request.RequestUri!.AbsolutePath == api)
            {
                var repo = Guid.NewGuid();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(
                    new ProjectPipelineSnapshot(project, [new(repo, 1, "Active", new(Guid.NewGuid(), Guid.NewGuid(),
                        "phaser.web-2d.v1", "web", JsonSerializer.SerializeToElement(new { })), ".")],
                        [new(run, repo, sha, "Task", "Blocked", Guid.NewGuid(), "Provider unavailable", DateTimeOffset.UtcNow)],
                        null, null, null, 1)) });
            }
            if (request.RequestUri.AbsolutePath == $"{api}/software")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(
                    new SoftwareQueue(new(0, null, false, false, false, null), [], new([], null))) });
            Assert.Equal($"{api}/packages", request.RequestUri.AbsolutePath);
            if (scenario == "gone") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(
                new PipelinePackageRequest(digest, [sha], scenario == "approved" ? [] :
                    [new("https://registry.npmjs.org/vite/-/vite-8.4.4.tgz", "sha512-abc")],
                    "1.2.0", Guid.NewGuid(), false, scenario == "hold" ? "Certify the provider" : null)
                    { LockedPackageCount = 84, RunIds = [run] }) });
        }
    }

    private sealed record Unknown() : AttentionEntry("unknown", AttentionGroup.Reviews);
    private static AttentionEntry Entry(object item) => item switch
    {
        OverviewIssueCard issue => new AttentionEntry.Issue(issue),
        PendingAgentQuestionResponse question => new AttentionEntry.Issue(Group(question) with { IssueId = null }),
        _ => new Unknown()
    };

    private sealed class NoCopy : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider services;
        private readonly HtmlRenderer renderer;
        private readonly Capture components = new();
        private readonly EmployeePortraits portraits = EmployeePortraits.Build(
            [new(Agent, Organization, null, null, null, "Evelyn Brooks", null, 1, 0, DateTimeOffset.UtcNow) { AgentInstallationId = Installation }],
            [JsonSerializer.Deserialize<AgentInstallationResponse>($$"""{"Id":"{{Installation}}","AgentId":"external.chief","ImageUrl":"_content/CSweet.UI/images/agents/chief-of-staff-v1.jpg","RoleName":"Chief of Staff"}""")!], []);
        public int Refreshes;
        public bool ApprovalDisabled => components.Buttons[0].Disabled;
        private HtmlRootComponent root;
        public Fixture(HttpMessageHandler? handler = null)
        {
            var collection = new ServiceCollection().AddLogging(); collection.AddMudServices(); collection.AddCSweetLocalization();
            collection.AddSingleton<IJSRuntime, NoJavaScript>(); collection.AddSingleton<NavigationManager, TestNavigation>();
            collection.AddSingleton<AppRealtimeState>();
            collection.AddSingleton(new HttpClient(handler ?? new NoCopy()) { BaseAddress = new("http://localhost/") });
            collection.AddSingleton<IComponentActivator>(components);
            services = collection.BuildServiceProvider(); renderer = new(services, services.GetRequiredService<ILoggerFactory>());
        }
        public Task<string> RenderAsync(object item) => renderer.Dispatcher.InvokeAsync(async () => {
            RenderFragment content = builder => { builder.OpenComponent<AttentionNotificationCard>(0); builder.AddAttribute(1, "OrganizationId", Organization);
                builder.AddAttribute(2, "Notification", Entry(item));
                builder.AddAttribute(3, "RefreshRequested", EventCallback.Factory.Create(this, () => { Refreshes++; }));
                builder.CloseComponent(); };
            root = await renderer.RenderComponentAsync<CascadingValue<EmployeePortraits>>(ParameterView.FromDictionary(new Dictionary<string, object?> {
                ["Value"] = portraits, ["ChildContent"] = content }));
            return root.ToHtmlString();
        });
        public Task<string> DeliveryAsync(Guid project) => renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<ProjectPipelinesPanel>(ParameterView.FromDictionary(new Dictionary<string, object?> {
                ["OrganizationId"] = Organization, ["ProjectId"] = project, ["Owner"] = true }))).ToHtmlString());
        public Task SelectAllSoftwareAsync() => renderer.Dispatcher.InvokeAsync(() =>
            Assert.Single(components.Buttons, b => b.UserAttributes?.GetValueOrDefault("data-select-software")?.ToString() == "all")
                .OnClick.InvokeAsync(new MouseEventArgs()));

        public Task<string> DecideSoftwareAsync(string action) => renderer.Dispatcher.InvokeAsync(async () =>
        {
            var button = Assert.Single(components.Buttons, b =>
                b.UserAttributes?.GetValueOrDefault("data-software")?.ToString() == action);
            Assert.False(button.Disabled);
            var submit = button.OnClick;
            await submit.InvokeAsync(new MouseEventArgs());
            await submit.InvokeAsync(new MouseEventArgs());
            return root.ToHtmlString();
        });

        public Task<string> DecidePipelineAsync(string scenario) => renderer.Dispatcher.InvokeAsync(async () =>
        {
            Assert.Equal(3, components.Buttons.Count);
            var submit = components.Buttons[0].OnClick;
            if (scenario is "reject" or "request-changes")
            {
                await components.Buttons[scenario == "reject" ? 2 : 1].OnClick.InvokeAsync(new MouseEventArgs());
                var confirm = components.Buttons[^2];
                if (scenario == "request-changes")
                {
                    Assert.True(confirm.Disabled);
                    typeof(PipelineReviewDecisionCard).GetField("_note", System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.NonPublic)!.SetValue(components.Pipeline, "Update the build steps");
                }
                submit = confirm.OnClick;
            }
            await submit.InvokeAsync(new MouseEventArgs());
            await submit.InvokeAsync(new MouseEventArgs());
            return root.ToHtmlString();
        });
        public Task<string> SubmitTwiceAsync() => renderer.Dispatcher.InvokeAsync(async () =>
        {
            var submit = Assert.Single(components.Buttons).OnClick;
            await submit.InvokeAsync(new MouseEventArgs());
            await submit.InvokeAsync(new MouseEventArgs());
            return root.ToHtmlString();
        });
        public async Task ReplaceQuestionAsync(PendingAgentQuestionResponse next)
        {
            var prior = components.Question!;
            await renderer.Dispatcher.InvokeAsync(async () => {
                typeof(AgentQuestionCard).GetField("_direction", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(prior, "Previous question's private draft");
                await components.Router!.SetParametersAsync(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Notification"] = Entry(next) }));
            });
            Assert.NotSame(prior, components.Question);
            Assert.Equal(next.Decision.Id, components.Question!.Question.Decision.Id);
        }
        public async ValueTask DisposeAsync() { await renderer.DisposeAsync(); await services.DisposeAsync(); }
    }
    private sealed class Capture : IComponentActivator
    {
        public AttentionNotificationCard? Router;
        public AgentQuestionCard? Question;
        public PipelineReviewDecisionCard? Pipeline;
        public List<MudBlazor.MudButton> Buttons { get; } = [];
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)Activator.CreateInstance(type)!;
            if (component is AttentionNotificationCard router) Router ??= router;
            if (component is AgentQuestionCard question) Question = question;
            if (component is PipelineReviewDecisionCard pipeline) Pipeline = pipeline;
            if (component is MudBlazor.MudButton button) Buttons.Add(button);
            return component;
        }
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string id, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string id, CancellationToken ct, object?[]? args) => ValueTask.FromResult(default(T)!);
    }
    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }
}
