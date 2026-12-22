using System.Net;
using System.Net.Http.Json;
using CSweet.UI.Services;
using CSweet.UI.Setup;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed class AddOfficeDialogTests
{
    [Fact]
    public async Task SecondOfficeKeepsItsCodeAndWaitsForItsOwnApprovalAndReadiness()
    {
        var api = new SetupApi();
        await RunAsync(api, async view =>
        {
            await view.ShowAsync();
            Assert.Contains("Where will Office run?", view.Html("device"));
            await view.Click("Continue");
            Assert.Contains("Download installer", view.Html("install"));
            await view.Click("Office is open");
            Assert.Empty(api.Writes);
            Assert.Contains("Create code", view.Html("connect"));
            await view.Click("Create code");
            Assert.Equal(RequestId, view.Tracked);
            await view.Click("Check connection");
            Assert.Contains("TEST-ONE-USE", view.Html("code"));
            Assert.DoesNotContain("Office added", view.Html());

            api.State = "pendingapproval";
            await view.Click("Check connection");
            var approval = view.Html("approve");
            Assert.Contains("NEW-PC", approval);
            Assert.Contains("NEW-FINGERPRINT", approval);
            Assert.DoesNotContain("TEST-ONE-USE", approval);
            Assert.DoesNotContain("UNRELATED", approval);
            Assert.Single(api.Writes);

            await view.Click("Approve Office");
            Assert.Contains("Verifying Office", view.Html("verify"));
            Assert.DoesNotContain("Office added", view.Html());
            await view.Click("Run in background");
            Assert.False(view.Visible);
            await view.ShowAsync(false, RequestId);
            Assert.Contains("Verifying NEW-PC", view.Html());
            api.State = "qualified";
            await view.ShowAsync(true, RequestId);
            Assert.Contains("Office added", view.Html("ready"));
            await view.Click("View fleet");
            Assert.Equal(NodeId, view.Added);
            Assert.Null(view.Tracked);
            Assert.Equal(["POST enrollments", $"POST nodes/{NodeId:D}/approve"], api.Writes);
        });
    }

    [Fact]
    public async Task ClosingAndReopeningNeverReissuesOrRedisplaysTheCode()
    {
        var api = new SetupApi();
        await RunAsync(api, async view =>
        {
            await view.ShowAsync();
            await view.Click("Continue");
            await view.Click("Office is open");
            await view.Click("Create code");
            await view.Click("Close setup");
            Assert.Contains("Close setup?", view.Html());
            await view.Click("Close setup");
            Assert.False(view.Visible);
        });
        await RunAsync(api, async view =>
        {
            await view.ShowAsync(true, RequestId);
            Assert.Contains("Code already issued", view.Html());
            Assert.DoesNotContain("TEST-ONE-USE", view.Html());
            await view.Click("Revoke code");
            Assert.Single(api.Writes);
            await view.Click("Revoke code");
            Assert.Contains("Create code", view.Html());
            Assert.Null(view.Tracked);
            Assert.Equal(["POST enrollments", $"DELETE enrollments/{RequestId:D}"], api.Writes);
        });
    }

    [Fact]
    public async Task RejectNeedsConfirmationAndDoesNotTouchTheOtherPendingComputer()
    {
        var api = new SetupApi { State = "pendingapproval" };
        await RunAsync(api, async view =>
        {
            await view.ShowAsync(true, RequestId);
            await view.Click("Reject");
            Assert.Empty(api.Writes);
            await view.Click("Go back");
            Assert.Contains("Approve this computer?", view.Html());
            await view.Click("Reject");
            await view.Click("Reject computer");
            Assert.Equal([$"POST nodes/{NodeId:D}/reject"], api.Writes);
            Assert.Null(view.Tracked);
        });
    }

    [Theory]
    [InlineData("missing", "Connection request unavailable")]
    [InlineData("available", "Code already issued")]
    [InlineData("claimed", "Code accepted")]
    [InlineData("ready", "Verifying Office")]
    [InlineData("revoked", "Office access revoked")]
    public async Task ReloadChecksOnlyTheTrackedRequest(string state, string expected)
    {
        var api = new SetupApi { State = state };
        await RunAsync(api, async view =>
        {
            await view.ShowAsync(true, RequestId);
            Assert.Contains(expected, view.Html());
            Assert.DoesNotContain("Office added", view.Html());
            Assert.DoesNotContain("Approve Office", view.Html());
            Assert.Empty(api.Writes);
        });
    }

    private static readonly Guid RequestId = Guid.Parse("20000000-0000-0000-0000-000000000004");
    private static readonly Guid NodeId = Guid.Parse("10000000-0000-0000-0000-000000000004");

    private sealed class SetupApi : HttpMessageHandler
    {
        public string State { get; set; } = "missing";
        public List<string> Writes { get; } = [];
        private readonly DateTimeOffset _expires = DateTimeOffset.UtcNow.AddMinutes(15);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath["/api/setup/execution-capacity".Length..].TrimStart('/');
            var create = request.Method == HttpMethod.Post && path == "enrollments";
            if (request.Method != HttpMethod.Get)
            {
                Writes.Add($"{request.Method} {path}");
                State = create ? "available" : path.EndsWith("approve") ? "ready" : "missing";
            }
            var nodes = new List<object>
            {
                new { id = Guid.NewGuid(), machineName = "OLD-PC", status = "ready", isReadyForPlacement = true },
                new { id = Guid.NewGuid(), machineName = "UNRELATED", status = "pendingapproval", enrollmentId = Guid.NewGuid() }
            };
            if (State is "pendingapproval" or "qualified" or "ready" or "revoked")
                nodes.Add(new
                {
                    id = NodeId, enrollmentId = RequestId, machineName = "NEW-PC", operatingSystem = "windows",
                    architecture = "x64", nodeVersion = "0.20.7", certificateThumbprint = "NEW-FINGERPRINT",
                    status = State == "qualified" ? "ready" : State, isReadyForPlacement = State == "qualified",
                    providers = Array.Empty<object>()
                });
            var status = new
            {
                isReady = true, nodes, localOperatingSystem = "windows",
                activeEnrollment = State is "available" or "claimed" ? new { id = RequestId, status = State, expiresAt = _expires } : null,
                packages = new { controlPlaneUrl = "https://gateway.example.test:7443", windowsPackageOverrideUrl = "https://example.test/setup.exe" }
            };
            object body = request.Method == HttpMethod.Get ? status : new
            {
                succeeded = true, status,
                enrollment = create ? new { id = RequestId, status = "available", expiresAt = _expires, enrollmentToken = "TEST-ONE-USE" } : null
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
        }
    }

    private static async Task RunAsync(SetupApi api, Func<DialogRenderer, Task> test)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddSingleton<IJSRuntime, NoJs>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton<ISetupApiClient>(new SetupApiClient(new HttpClient(api, disposeHandler: false) { BaseAddress = new Uri("https://example.test") }));
        await using var provider = services.BuildServiceProvider();
        await using var view = new DialogRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await view.Dispatcher.InvokeAsync(async () =>
        {
            await view.MountAsync();
            await test(view);
        });
    }

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => ValueTask.FromResult(default(T)!);
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://example.test/", "https://example.test/settings/offices");
    }

#pragma warning disable BL0006 // Render the inline dialog portal and dispatch its actual button events.
    private sealed class DialogRenderer(IServiceProvider services, ILoggerFactory logs) : StaticHtmlRenderer(services, logs)
    {
        private int _theme, _portal, _root;
        public Guid? Tracked { get; private set; }
        public Guid? Added { get; private set; }
        public bool Visible { get; private set; }
        // Static rendering has no browser focus target. Run only the inline dialog's
        // portal callback after renders, leaving the browser focus trap to the client.
        private async Task SyncPortalAsync()
        {
            var frames = GetCurrentRenderTreeFrames(_root);
            var dialog = frames.Array.Take(frames.Count).Where(f => f.FrameType == RenderTreeFrameType.Component)
                .Select(f => f.Component).OfType<MudDialog>().Single();
            await ((IHandleAfterRender)dialog).OnAfterRenderAsync();
            await Task.Yield();
        }

        public async Task MountAsync()
        {
            _theme = AssignRootComponentId(InstantiateComponent(typeof(MudThemeProvider)));
            await RenderRootComponentAsync(_theme);
            _portal = AssignRootComponentId(InstantiateComponent(typeof(MudDialogProvider)));
            await RenderRootComponentAsync(_portal);
            _root = AssignRootComponentId(InstantiateComponent(typeof(AgentExecutionSetupStep)));
        }

        public async Task ShowAsync(bool visible = true, Guid? id = null)
        {
            Visible = visible;
            Tracked = id;
            await RenderRootComponentAsync(_root, ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["Visible"] = visible, ["TargetEnrollmentId"] = id,
                ["VisibleChanged"] = EventCallback.Factory.Create<bool>(this, value => Visible = value),
                ["EnrollmentChanged"] = EventCallback.Factory.Create<Guid?>(this, value => Tracked = value),
                ["Completed"] = EventCallback.Factory.Create<Guid>(this, value => Added = value)
            }));
            await SyncPortalAsync();
        }

        public string Html(string? name = null)
        {
            using var output = new StringWriter();
            WriteComponentHtml(_theme, output);
            WriteComponentHtml(_root, output);
            WriteComponentHtml(_portal, output);
            var html = output.ToString();
            if (name is not null && Environment.GetEnvironmentVariable("CSWEET_SETTINGS_PREVIEWS") is string path)
                File.WriteAllText(Path.Combine(path, $"add-{name}.html"), html);
            return WebUtility.HtmlDecode(html);
        }

        private ulong? Find(int id, string label)
        {
            var tree = GetCurrentRenderTreeFrames(id);
            for (var i = 0; i < tree.Count; i++)
            {
                var frame = tree.Array[i];
                if (frame.FrameType == RenderTreeFrameType.Component && Find(frame.ComponentId, label) is ulong handler) return handler;
                if (frame.FrameType != RenderTreeFrameType.Element || frame.ElementName != "button") continue;
                var button = tree.Array.Skip(i + 1).Take(frame.ElementSubtreeLength - 1).ToArray();
                var text = string.Concat(button.Where(f => f.FrameType == RenderTreeFrameType.Text).Select(f => f.TextContent)).Trim();
                var attrs = button.TakeWhile(f => f.FrameType == RenderTreeFrameType.Attribute).ToArray();
                if (text != label && !(label == "Check connection" && attrs.Any(f => f.AttributeName == "aria-label" && Equals(f.AttributeValue, label)))) continue;
                Assert.DoesNotContain(attrs, f => f.AttributeName == "disabled" && f.AttributeValue is true);
                return attrs.Single(f => f.AttributeName == "onclick").AttributeEventHandlerId;
            }
            return null;
        }

        public async Task Click(string label)
        {
            await DispatchEventAsync(Find(_portal, label) ?? throw new InvalidOperationException($"Missing button {label}"), null, new MouseEventArgs());
            await SyncPortalAsync();
        }
    }
#pragma warning restore BL0006
}
