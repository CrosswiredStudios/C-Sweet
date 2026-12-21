using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.Core;
using CSweet.UI.Components.Projects;
using CSweet.UI.Localization;
using CSweet.UI.Services;
using CSweet.WorkManagement.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed partial class ProjectsWorkspaceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delivery_switch_preserves_run_identity_release_access_and_authorized_actions(bool owner)
    {
        var api = new DeliveryHandler(owner);
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddCSweetLocalization();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton(new HttpClient(api) { BaseAddress = new("http://localhost/") });
        services.AddScoped<AppRealtimeState>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new ProjectRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.Mount<ProjectReleases>(new()
                { ["OrganizationId"] = api.Org, ["ProjectId"] = api.Project, ["ProjectIconId"] = api.IconId });
            var overview = renderer.Html();
            Assert.Contains("Release overview", overview);
            Assert.Contains("Build inspector", overview);
            Assert.Contains("<table", overview);
            Assert.DoesNotContain("class=\"run-list\"", overview);
            Assert.Contains("1 of 2 completed", overview);
            Assert.Contains($"/documents/{api.IconId}/image", overview);
            Assert.Contains("First playable", overview);
            Assert.True(overview.IndexOf("First playable", StringComparison.Ordinal) < overview.IndexOf("Previous release", StringComparison.Ordinal));
            Assert.Contains("Previous release", overview);
            Assert.Contains("Awaiting first deployment", overview);
            Assert.Contains("Generation 3", overview);
            Assert.Contains("/qa/demo", overview);
            Assert.Contains($"/demos/{api.BuildId}/package?outputs=true", overview);
            Assert.Equal(owner, overview.Contains("Tools and libraries"));
            Assert.Equal(owner, overview.Contains("Retry build"));
            Assert.DoesNotContain("Missing runtime", overview);
            Assert.Contains("Show more", overview);
            Assert.Contains("Delivery evidence", overview);
            SaveDeliveryPreview("overview", owner, overview);

            var initialReads = api.PipelineReads;
            await renderer.Click("aria-label", "Inspect build aa59e247e705");
            Assert.Contains("Missing runtime", renderer.Html());
            Assert.Contains("Newer successful runs", renderer.Html());
            await renderer.Click("aria-pressed", "false");
            var inspector = renderer.Html();
            Assert.Contains("class=\"run-list\"", inspector);
            Assert.Contains("Missing runtime", inspector);
            Assert.Contains(api.FailedRunId.ToString(), inspector);
            Assert.Equal(owner, inspector.Contains("Retry build"));
            Assert.Equal(initialReads, api.PipelineReads);
            Assert.Empty(api.Retries);
            SaveDeliveryPreview("inspector", owner, inspector);

            await renderer.Click("class", "refresh");
            Assert.Contains("Missing runtime", renderer.Html());
            if (owner)
            {
                Assert.Contains("1 pending on this page", renderer.Html());
                Assert.Contains("data-attention=\"true\"", renderer.Html());
                await renderer.Click("aria-label", "Retry build");
                Assert.Equal([$"/api/core/organizations/{api.Org}/workstreams/{api.Project}/pipeline/7/retry?run={api.FailedRunId}"], api.Retries);
                await renderer.Click("class", "software-summary");
                Assert.Contains("Back to delivery", renderer.Html());
                Assert.Contains("Decision note", renderer.Html());
                Assert.Contains("Approve once", renderer.Html());
                await renderer.Click("class", "back");
            }
            await renderer.Click("aria-pressed", "false");
            Assert.Contains("Missing runtime", renderer.Html());
            await renderer.Click("class", "more");
            Assert.Contains("oldestcommit", renderer.Html());
            await renderer.Click("aria-controls", "release-plans");
            Assert.DoesNotContain("id=\"release-plans\" hidden", renderer.Html());
            Assert.Contains("Release scope and settings", renderer.Html());
            await renderer.Click("class", "panel shortcut evidence");
            Assert.Contains("Back to delivery", renderer.Html());
            Assert.Contains("Evaluations", renderer.Html());
            await renderer.Click("class", "back");
            await renderer.Click("class", "shortcut");
            Assert.Contains(".csweet/pipeline.json", renderer.Html());
            Assert.Equal(owner, renderer.Html().Contains("Pause pipeline"));
            Assert.Equal(owner ? 1 : 0, api.Retries.Count);
        });
    }

    private static void SaveDeliveryPreview(string name, bool owner, string html)
    {
        if (Environment.GetEnvironmentVariable("CSWEET_DETAIL_PREVIEWS") is string path)
            File.WriteAllText(Path.Combine(path, $"delivery-{name}-{owner}.html"), html);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Package_review_replaces_retry_in_both_build_views(bool inspector)
    {
        var api = new DeliveryHandler(true);
        var html = await Render<ProjectBuildRuns>(api, new()
        {
            ["Snapshot"] = api.Snapshot with { Runs = [api.Snapshot.Runs[3]] },
            ["Inspector"] = inspector, ["Owner"] = true,
            ["Packages"] = new PipelinePackageRequest("digest", [], [], null, null, false, null) { RunIds = [api.FailedRunId] }
        });
        Assert.DoesNotContain("Retry build", html);
        if (inspector) Assert.Contains("Build dependencies", html);
    }

    private sealed class DeliveryHandler(bool owner) : HttpMessageHandler
    {
        private readonly Api _project = new();
        public Guid Project => _project.ProjectId;
        public Guid Org => _project.OrganizationId;
        public Guid IconId { get; } = Guid.NewGuid();
        public Guid BuildId { get; } = Guid.NewGuid();
        public Guid FailedRunId { get; } = Guid.NewGuid();
        private readonly Guid _repository = Guid.NewGuid();
        public int PipelineReads { get; private set; }
        public List<string> Retries { get; } = [];

        public ProjectPipelineSnapshot Snapshot
        {
            get
            {
                var commits = new[] { "3db32f9e3b2e", "2cf5a85179f1", "55f56e1aec8e", "aa59e247e705", "4e231e443ec9", "81ae6656a348", "oldestcommit" };
                var runs = commits.Select((sha, i) => new PipelineRunSummary(i == 3 ? FailedRunId : Guid.NewGuid(),
                    _repository, sha.PadRight(40, 'a'), "Task", i < 3 ? "Succeeded" : "Failed", i == 0 ? BuildId : Guid.NewGuid(),
                    i == 3 ? "Missing runtime" : null, DateTimeOffset.UtcNow.AddMinutes(-20 * i))).ToArray();
                return new(Project, [new PipelineDefinition(_repository, 7, "Active", null, "dist") { Execution = new() }], runs,
                    null, new(_repository, BuildId, runs[0].CommitSha, "digest", 3, "/qa/demo"), null, 0)
                { Readiness = new(_repository, "Ready", "Baseline build succeeded.", null, null) };
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            object result;
            if (uri.AbsolutePath.EndsWith("/work/delivery/read"))
                result = new[]
                {
                    DeliveryPlan(_project, "Completed", []) with { Name = "Previous release" },
                    DeliveryPlan(_project, "Active", [DeliveryExecution("Completed", "quality"), DeliveryExecution("WaitingForHuman", "quality")])
                        with { Name = "First playable" }
                };
            else if (uri.AbsolutePath.EndsWith("/project-setup/options"))
                result = new ProjectSetupOptions(_project.ManagerId, false, [new(_project.ManagerId, "Jordan Lee", "Human", null, true)], [], [])
                { IsOrganizationOwner = owner };
            else if (uri.AbsolutePath.EndsWith("/pipeline")) { PipelineReads++; result = Snapshot; }
            else if (uri.AbsolutePath.EndsWith("/software"))
            {
                Assert.True(owner);
                SoftwareReview[] reviews = PipelineReads < 2 ? [] :
                    [new(Guid.NewGuid(), new("Tool", "Compiler", "1.0", "registry", "digest", "Build"), "Pending", 1,
                        Guid.NewGuid(), null, null, null, DateTimeOffset.UtcNow, Guid.NewGuid(), 1)];
                result = new SoftwareQueue(new(1, null, false, false, false, null), [], new(reviews, null));
            }
            else if (uri.AbsolutePath.EndsWith("/packages"))
            {
                Assert.True(owner);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            else if (uri.AbsolutePath.EndsWith("/retry"))
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Retries.Add(uri.PathAndQuery);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            else throw new InvalidOperationException(uri.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result, result.GetType()) });
        }
    }

#pragma warning disable BL0006 // Exercise real Blazor callbacks with the rendered component tree.
    private sealed class ProjectRenderer(IServiceProvider services, ILoggerFactory logs) : StaticHtmlRenderer(services, logs)
    {
        private int _root;
        public Task Mount<T>(Dictionary<string, object?> parameters) where T : IComponent
        {
            _root = AssignRootComponentId(InstantiateComponent(typeof(T)));
            return RenderRootComponentAsync(_root, ParameterView.FromDictionary(parameters));
        }

        public string Html()
        {
            using var output = new StringWriter();
            WriteComponentHtml(_root, output);
            return output.ToString();
        }

        public Task Click(string name, string value) => Send("button", name, value, "onclick", new MouseEventArgs());

        public Task Send(string element, string name, string value, string eventName, EventArgs args)
        {
            ulong? Find(int component)
            {
                var frames = GetCurrentRenderTreeFrames(component);
                for (var i = 0; i < frames.Count; i++)
                {
                    var frame = frames.Array[i];
                    if (frame.FrameType == RenderTreeFrameType.Component && Find(frame.ComponentId) is ulong id) return id;
                    if (frame.FrameType != RenderTreeFrameType.Element || frame.ElementName != element) continue;
                    var attrs = frames.Array.Skip(i + 1).TakeWhile(f => f.FrameType == RenderTreeFrameType.Attribute).ToArray();
                    if (attrs.Any(f => f.AttributeName == name && f.AttributeValue?.ToString() == value))
                        return attrs.Single(f => f.AttributeName == eventName).AttributeEventHandlerId;
                }
                return null;
            }
            var handler = Find(_root);
            Assert.True(handler.HasValue, $"No {element} with {name}={value}");
            return DispatchEventAsync(handler.Value, null, args);
        }
    }
#pragma warning restore BL0006
}
