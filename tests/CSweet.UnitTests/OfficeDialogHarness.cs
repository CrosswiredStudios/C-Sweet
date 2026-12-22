using CSweet.UI.Localization;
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

internal static class OfficeDialogHarness
{
    public static async Task RunAsync(HttpMessageHandler api, Func<DialogRenderer, Task> test, bool repair = false)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddCSweetLocalization();
        services.AddSingleton<IJSRuntime, NoJs>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton<ISetupApiClient>(new SetupApiClient(new HttpClient(api, disposeHandler: false) { BaseAddress = new Uri("https://example.test") }));
        await using var provider = services.BuildServiceProvider();
        await using var view = new DialogRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await view.Dispatcher.InvokeAsync(async () =>
        {
            await view.MountAsync(repair);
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
    internal sealed class DialogRenderer(IServiceProvider services, ILoggerFactory logs) : StaticHtmlRenderer(services, logs)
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

        private LocalOfficeUpgrade? _care;

        public async Task MountAsync(bool repair)
        {
            _theme = AssignRootComponentId(InstantiateComponent(typeof(MudThemeProvider)));
            await RenderRootComponentAsync(_theme);
            _portal = AssignRootComponentId(InstantiateComponent(typeof(MudDialogProvider)));
            await RenderRootComponentAsync(_portal);
            _root = AssignRootComponentId(repair
                ? _care = (LocalOfficeUpgrade)InstantiateComponent(typeof(LocalOfficeUpgrade))
                : InstantiateComponent(typeof(AgentExecutionSetupStep)));
        }

        public async Task ShowRepairAsync(CSweet.Contracts.Setup.ExecutionNodeSummaryResponse office, int? jobs, Action? resume = null)
        {
            await RenderRootComponentAsync(_root, ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["Office"] = office, ["ActiveWork"] = jobs,
                ["OnResume"] = EventCallback.Factory.Create(this, () => resume?.Invoke())
            }));
            await _care!.OpenAsync();
            await SyncPortalAsync();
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
                File.WriteAllText(Path.Combine(path, $"{(_care is null ? "add" : "repair")}-{name}.html"), html);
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
                var text = string.Concat(button.Where(f => f.FrameType is RenderTreeFrameType.Text or RenderTreeFrameType.Markup).Select(f => f.FrameType == RenderTreeFrameType.Text ? f.TextContent : f.MarkupContent)).Trim();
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
