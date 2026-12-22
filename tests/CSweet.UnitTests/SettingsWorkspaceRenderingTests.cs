using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using CSweet.Contracts.Core;
using CSweet.Contracts.Setup;
using CSweet.Contracts.Realtime;
using System.Text.Json;
using CSweet.UI.Components;
using CSweet.UI.Localization;
using CSweet.UI.Layout;
using CSweet.UI.Pages;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed class SettingsWorkspaceRenderingTests
{
    [Theory]
    [InlineData(typeof(Settings), "overview", "Make it yours")]
    [InlineData(typeof(Appearance), "appearance", "appearance-options")]
    [InlineData(typeof(LlmProviders), "llm", "Saved providers")]
    [InlineData(typeof(GenAiProviders), "genai", "Connected providers")]
    [InlineData(typeof(Agents), "agents", "Installed agents")]
    [InlineData(typeof(AgentRuntimeSettings), "runtime", "Save runtime settings")]
    [InlineData(typeof(ExecutionFleet), "offices", "Studio Office")]
    [InlineData(typeof(StorageSettings), "storage", "Use the registered Office drive")]
    [InlineData(typeof(SourceControlSettings), "source-control", "Internal Git storage")]
    [InlineData(typeof(Plugins), "plugins", "Find plugins")]
    [InlineData(typeof(ToolchainSetup), "toolchains", "No enabled, built provider is installed for this business")]
    [InlineData(typeof(CommunicationSettings), "communications", "Set up Discord")]
    [InlineData(typeof(CommunicationProviderSetup), "discord", "Provisioning preview")]
    [InlineData(typeof(AccountSecurity), "security", "Regenerate recovery codes")]
    public async Task EverySettingsPageUsesSharedNavigationAndKeepsItsControls(Type page, string name, string expected)
    {
        var api = new SettingsApi();
        var html = await RenderAsync(page, api);
        Assert.Contains("aurora-page settings-workspace", html);
        Assert.Contains("settings-mobile-navigation", html);
        Assert.Contains(expected, WebUtility.HtmlDecode(html));
        if (page == typeof(AccountSecurity)) Assert.DoesNotContain("Coming soon", html);
        Assert.Contains($"/organizations/{Business.Id}/command-center", html);
        Assert.DoesNotContain(api.Methods, method => method != HttpMethod.Get); // Rendering must never mutate configuration.
        if (Environment.GetEnvironmentVariable("CSWEET_SETTINGS_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, $"settings-{name}.html"), html);
    }

    [Theory]
    [InlineData(0, "Technical details")]
    [InlineData(1, "Recent work")]
    [InlineData(2, "Office settings")]
    public async Task OfficeDetailTabsRetainTheirManagementSections(int tab, string expected)
    {
        var html = await RenderAsync(typeof(ExecutionFleet), new SettingsApi(), officeTab: tab);
        Assert.Contains(expected, html);
        if (Environment.GetEnvironmentVariable("CSWEET_SETTINGS_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, $"settings-office-{tab}.html"), html);
    }

    [Fact]
    public async Task OfflineOfficeShowsConnectionHelpAndNoResumeUntilConnected()
    {
        var api = new SettingsApi("review", paused: true) { Offline = true };
        var html = await RenderAsync(typeof(ExecutionFleet), api, officeTab: 0, openMethod: "OpenCareAsync");
        Assert.Contains("office-limits", html);
        Assert.Contains("CPU limit", html);
        Assert.Contains("Connection help", html);
        Assert.Contains("Office is offline", html);
        Assert.Contains("Review repair", html);
        Assert.DoesNotContain("Resume work", html);
        Assert.DoesNotContain(api.Methods, x => x != HttpMethod.Get);
        if (Environment.GetEnvironmentVariable("CSWEET_SETTINGS_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, "office-connection.html"), html);
    }

    [Theory]
    [InlineData(typeof(LlmProviders), "StartNewProvider", "llm-editor", "Provider")]
    [InlineData(typeof(Agents), "OpenImportDialog", "agent-import", "Import agent")]
    public async Task ConfigurationDialogsRemainAvailable(Type page, string method, string name, string expected)
    {
        var html = await RenderAsync(page, new SettingsApi(), openMethod: method);
        Assert.Contains("mud-dialog", html);
        Assert.Contains(expected, html);
        if (Environment.GetEnvironmentVariable("CSWEET_SETTINGS_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, $"settings-{name}.html"), html);
    }

    [Fact]
    public async Task SavedProviderHasDirectDeleteAndFocusedConfirmationWithoutEditorActions()
    {
        var api = new SettingsApi
        {
            ProviderProfiles = """[{"id":"30000000-0000-0000-0000-000000000001","name":"Offline server","baseUrl":"http://offline.test/v1","defaultChatModel":"chat","isEnabled":true}]"""
        };
        var html = WebUtility.HtmlDecode(await RenderAsync(typeof(LlmProviders), api, openMethod: "RequestDeleteSelectedProvider"));

        Assert.Contains("aria-label=\"Delete Offline server\"", html);
        Assert.Contains("Delete Offline server?", html);
        Assert.Contains("http://offline.test/v1", html);
        Assert.Contains("Confirm Delete", html);
        Assert.DoesNotContain("Save Changes", html);
        Assert.DoesNotContain("Validate Connection", html);
        Assert.DoesNotContain(api.Methods, method => method != HttpMethod.Get);
    }

    [Fact]
    public async Task SettingsOverviewLinksEverySectionAndSearchFiltersTheCatalog()
    {
        var html = await RenderAsync(typeof(Settings), new SettingsApi());
        foreach (var section in SettingsSections.All) Assert.Contains($"href=\"{section.Url}\"", html);
        Assert.Contains("href=\"/settings/connections\"", html);
        Assert.DoesNotContain("Marketplace", html);
        Assert.DoesNotContain("/settings/agents/marketplace", html);
        var page = TestLocalization.Inject(new Settings());
        typeof(Settings).GetProperty("L", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(page,
            new AppLocalizer(new LocalizationResources(), new AppCulture(null, new AuthSessionStore())));
        typeof(Settings).GetField("_search", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(page, "image");
        var matches = (IEnumerable<SettingsSection>)typeof(Settings).GetProperty("MatchingSections", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;
        Assert.Equal(new[] { "/settings/genai-providers", "/settings/toolchains" }, matches.Select(x => x.Url).ToArray());
    }

    [Fact]
    public async Task AppearanceShowsOneSelectedThemeAndUpdatesTheSelection()
    {
        var html = await RenderAsync(typeof(Appearance), new SettingsApi(), "gold");
        Assert.Contains("aria-pressed=\"true\"", html);
        Assert.Contains("appearance-option selected", html);
        Assert.Contains("Black &amp; Gold", html);
    }

    [Fact]
    public async Task AddOfficeOpensTheDevicePickerOverTheExistingFleetWithoutIssuingACode()
    {
        var api = new SettingsApi();
        var html = await RenderAsync(typeof(ExecutionFleet), api, openMethod: "OpenSetup");
        Assert.Contains("fleet-list", html);
        Assert.Contains("Studio Office", html);
        Assert.Contains("Where will Office run?", html);
        Assert.Contains("This computer", html);
        Assert.Contains("Another computer", html);
        Assert.DoesNotContain("Office added", html);
        Assert.DoesNotContain(api.Methods, method => method != HttpMethod.Get);
        if (Environment.GetEnvironmentVariable("CSWEET_SETTINGS_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, "add-fleet.html"), html);
    }

    [Theory]
    [InlineData("review", "Start update")]
    [InlineData("previous-release", "Start update")]
    [InlineData("preparing", "Step 1 of 5")]
    [InlineData("resuming", "Step 5 of 5")]
    [InlineData("cancelling", "Cancelling the update")]
    [InlineData("cancelled", "Update cancelled")]
    [InlineData("stopping", "Stopping 3 jobs")]
    [InlineData("installing", "Installing the update")]
    [InlineData("reconnecting", "Reconnecting your Office")]
    [InlineData("ready", "Office updated")]
    [InlineData("failed", "Update needs attention")]
    public async Task FocusedUpdateDialogShowsTheAuthoritativeStepWithoutExtraInstallOrResumeClicks(string scenario, string expected)
    {
        var api = new SettingsApi(scenario);
        var html = await RenderAsync(typeof(ExecutionFleet), api, officeTab: 0, openMethod: "OpenUpdateAsync");
        Assert.Contains("mud-dialog", html);
        Assert.Contains(expected, WebUtility.HtmlDecode(html));
        var dialog = WebUtility.HtmlDecode(html[html.IndexOf("update-dialog-identity", StringComparison.Ordinal)..]);
        var expectedStep = scenario switch { "preparing" => 1, "stopping" => 2, "installing" => 3, "reconnecting" => 4, "resuming" => 5, _ => 0 };
        if (expectedStep > 0)
        {
            Assert.Contains($"Step {expectedStep} of 5", dialog);
            Assert.Contains("aria-current=\"step\"", dialog);
            Assert.Equal(expectedStep - 1, dialog.Split("class=\"complete\"").Length - 1);
        }
        else Assert.DoesNotContain("update-timeline", dialog);
        Assert.Equal(scenario is "preparing" or "stopping", dialog.Contains("Cancel update"));
        if (scenario == "stopping") Assert.Contains("2 of 3 stopped", dialog);
        if (scenario is "review" or "previous-release")
        {
            Assert.Contains("Update to 0.20.7?", dialog);
            Assert.Contains("No running jobs", dialog);
            Assert.Contains("Published development bundle", dialog);
            Assert.Contains("Resume automatically", dialog);
        }
        if (scenario == "failed")
        {
            Assert.Contains("Review retry", dialog);
            Assert.Contains("Connection help", dialog);
        }
        Assert.DoesNotContain("Install update</", html);
        Assert.DoesNotContain("Resume work</", html);
        Assert.DoesNotContain(api.Methods, x => x != HttpMethod.Get);
        if (Environment.GetEnvironmentVariable("CSWEET_SETTINGS_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, $"office-update-{scenario}.html"), html);
    }

    [Theory]
    [InlineData("review", "Review update")]
    [InlineData("installing", "Step 3 of 5")]
    [InlineData("failed", "View issue")]
    [InlineData("ready", "View result")]
    public async Task FleetListShowsTheRelevantUpdateAction(string scenario, string expected)
    {
        var api = new SettingsApi(scenario);
        var html = await RenderAsync(typeof(ExecutionFleet), api);
        Assert.Contains("fleet-list", html);
        Assert.Contains("4</strong> workspaces free", html);
        Assert.Contains("Default", html);
        Assert.Contains("studio-desktop", html);
        Assert.Contains(expected, WebUtility.HtmlDecode(html));
        Assert.Contains("Published development bundle", html[html.IndexOf("fleet-footer", StringComparison.Ordinal)..]);
        if (scenario == "installing")
        {
            Assert.Contains("View progress", html);
            Assert.DoesNotContain("Review update", html);
        }
        Assert.DoesNotContain(api.Methods, method => method != HttpMethod.Get);
        if (Environment.GetEnvironmentVariable("CSWEET_SETTINGS_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, $"office-list-{scenario}.html"), html);
    }

    [Theory]
    [InlineData("review", "Keep work paused")]
    [InlineData("resuming", "Keeping work paused")]
    public async Task UpdatePreservesExplicitPauseInReviewAndProgress(string scenario, string expected)
    {
        var api = new SettingsApi(scenario, paused: true);
        var html = await RenderAsync(typeof(ExecutionFleet), api, officeTab: 0, openMethod: "OpenUpdateAsync");
        var dialog = html[html.IndexOf("update-dialog-identity", StringComparison.Ordinal)..];
        Assert.Contains(expected, dialog);
        Assert.DoesNotContain("Resume automatically", dialog);
        Assert.DoesNotContain(api.Methods, method => method != HttpMethod.Get);
    }

    [Fact]
    public async Task PausedOfficeHasAProminentResumeWorkAction()
    {
        var api = new SettingsApi("review", paused: true);
        var html = await RenderAsync(typeof(ExecutionFleet), api);
        Assert.Contains("Work is paused", html);
        Assert.Matches("(?s)<button\\b[^>]*class=\"[^\"]*mud-button-filled-primary[^\"]*\"[^>]*>(?:(?!</button>).)*Resume work(?:(?!</button>).)*</button>", html);
        Assert.DoesNotContain(api.Methods, x => x != HttpMethod.Get);
        if (Environment.GetEnvironmentVariable("CSWEET_SETTINGS_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, "office-paused.html"), html);
    }

    private static readonly OrganizationResponse Business = new(Guid.Parse("ab2184e9-9ac3-441d-9194-3cd65fe60052"), "Super Awesome Games", null, null, null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private static async Task<string> RenderAsync(Type page, SettingsApi api, string theme = "aurora", int? officeTab = null, string? openMethod = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddCSweetLocalization();
        var activator = new TrackingActivator();
        services.AddSingleton<IComponentActivator>(activator);
        services.AddCSweetApiClients();
        services.AddSingleton<IAppRealtimeConnection, QuietRealtime>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager>(new TestNavigation(page));
        services.AddSingleton(new HttpClient(api) { BaseAddress = new Uri("http://localhost/") });
        services.AddSingleton<IBusinessContext, TestBusinessContext>();
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<AppearanceState>().SetThemeAsync(theme);
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var themeComponent = await renderer.RenderComponentAsync<MudThemeProvider>();
            var dialogs = await renderer.RenderComponentAsync<MudDialogProvider>();
            ComponentBase? pageInstance = null;
            RenderFragment body = builder =>
            {
                builder.OpenComponent(0, page);
                if (page == typeof(CommunicationProviderSetup)) builder.AddAttribute(1, "OrganizationId", Business.Id);
                if (officeTab.HasValue) builder.AddAttribute(2, "OfficeId", SettingsApi.OfficeId);
                builder.AddComponentReferenceCapture(3, instance => pageInstance = (ComponentBase)instance);
                builder.CloseComponent();
            };
            var component = await renderer.RenderComponentAsync<SettingsLayout>(ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(SettingsLayout.Body)] = body }));
            if (officeTab.HasValue) page.GetField("_activeTab", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(pageInstance, officeTab.Value);
            if (openMethod is not null) page.GetMethod(openMethod, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(pageInstance, null);
            if (officeTab.HasValue || openMethod is not null)
            {
                typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(pageInstance, null);
                await Task.Yield();
            }
            if (openMethod is not null)
            {
                // Static HTML rendering skips OnAfterRender; inline MudDialog opens its portal there.
                foreach (var dialog in activator.Dialogs.Where(x => x.GetState(component => component.Visible)).ToArray())
                    await (Task)typeof(MudDialog).GetMethod("OnAfterRenderAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(dialog, [true])!;
                await Task.Yield();
            }
            return themeComponent.ToHtmlString() + component.ToHtmlString() + dialogs.ToHtmlString();
        });
    }

    private sealed class SettingsApi(string? updateScenario = null, bool paused = false) : HttpMessageHandler
    {
        public bool Offline { get; init; }
        public static readonly Guid OfficeId = Guid.Parse("10000000-0000-0000-0000-000000000001");
        public List<HttpMethod> Methods { get; } = [];
        public string ProviderProfiles { get; init; } = "[]";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Methods.Add(request.Method);
            var path = request.RequestUri!.AbsolutePath.TrimEnd('/');
            string? json = path switch
            {
                "/api/setup/status" => "{}",
                "/api/setup/execution-capacity" => "{\"isReady\":true}",
                "/api/agent-runtime/settings" => """{"enableImportedAgents":true,"defaultActivationMode":"OnDemand","defaultOverlapPolicy":"Skip","defaultRestartPolicy":"OnFailure","defaultNetworkPolicy":"McpOnly","allowedPackageFeedHosts":"nuget.org","blockedNetworkCidrs":"","defaultTickFrequencySeconds":60,"minimumTickFrequencySeconds":10,"defaultMaxRuntimeSeconds":300,"defaultWorkloadMemoryMb":512,"maximumWorkloadMemoryMb":4096,"globalMaxActiveWorkloads":8} """,
                "/api/llm-provider-profiles/usage/summary" => """{"last24Hours":{"totalTokens":12500,"requestCount":12},"last7Days":{"totalTokens":148000,"requestCount":145},"last30Days":{"totalTokens":610000,"requestCount":580},"providers":[],"agents":[],"recentChatTurns":[]} """,
                "/api/agents/available" => "{\"agents\":[],\"sources\":[]}",
                "/api/admin/toolchain-certifications/setup" => "{\"providers\":[],\"images\":[]}",
                "/api/admin/toolchain-certifications" => "[]",
                "/api/execution-fleet" => """{"pools":[],"nodes":[{"id":"10000000-0000-0000-0000-000000000001","name":"Studio Office","machineName":"studio-desktop","operatingSystem":"linux","architecture":"x64","nodeVersion":"1.2.0","status":"ready","providers":[],"labels":{},"allocatableCpuCount":8,"allocatableMemoryMb":16000,"maximumConcurrentWorkloads":4}],"recentAssignments":[],"installationOverrides":[]} """,
                "/api/source-control/storage" => """{"ready":true,"repositoryRoot":"/data/repositories","temporaryRoot":"/data/tmp","lfsProvider":"FileSystem","lfsLocation":"/data/lfs","backupProvider":"FileSystem","backupLocation":"/data/backups"} """,
                "/api/source-control/platform-setup" => "{\"readiness\":{\"existingGitHubAvailable\":false,\"guidedSetupAvailable\":true}}",
                "/api/llm-provider-profiles" => ProviderProfiles,
                "/api/genai-provider-profiles" or "/api/agents/definitions" or "/api/plugins/installations" or "/api/plugins/provider-profiles" or "/api/setup/email-delivery/profiles" => "[]",
                "/api/setup/storage" => """{"windows":true,"computeVolumeId":null,"officeVolumeId":"office-volume","volumes":[{"id":"office-volume","mountPath":"D:\\","isEligible":true}],"locations":[{"name":"Office VM disks","path":"D:\\CSweet\\Office\\data","bytes":null,"status":"Not measured","control":"Office setup"}]}""",
                _ => null
            };
            if (path.EndsWith("/activity")) json = "{\"activeAssignmentCount\":0,\"recentAssignments\":[]}";
            if (path == "/api/setup/execution-capacity/local-sessions/active")
            {
                LocalOfficeSetupSessionResponse? session = updateScenario is null or "review" ? null : new(Guid.Parse("20000000-0000-0000-0000-000000000001"),
                    updateScenario switch { "cancelled" => "revoked", "previous-release" => "ready", _ => updateScenario },
                    updateScenario is "ready" or "previous-release" ? "complete" : updateScenario,
                    updateScenario switch
                    {
                        "preparing" => "Preparing the update", "stopping" => "Stopping 3 jobs", "installing" => "Installing the update",
                        "reconnecting" => "Reconnecting your Office", "resuming" => paused ? "Keeping work paused" : "Resuming work", "ready" => "Office updated",
                        "cancelling" => "Cancelling the update", "cancelled" => "Update cancelled", _ => "Update needs attention"
                    },
                    updateScenario switch
                    {
                        "installing" => "Running jobs are stopped. We’re replacing Office software and restarting its services.",
                        "cancelled" => "The current Office installation was kept and the previous work setting restored.",
                        "failed" => "The update could not be prepared. Current work was not interrupted.",
                        "ready" => "The new version and connection are verified. Your Office is ready for work.",
                        _ => "Restoring your previous work setting."
                    }, 0, DateTimeOffset.UtcNow.AddHours(2),
                    4, 8192, 20480, 4, null, null, ErrorCode: updateScenario == "failed" ? "package_preparation_failed" : null,
                    RecoveryAction: "upgrade", UpgradeOfficeId: OfficeId, AutomaticUpdate: true,
                    TargetVersion: updateScenario == "previous-release" ? "0.20.6" : "0.20.7", ResumeAfterUpdate: !paused,
                    StopStartedAt: DateTimeOffset.UtcNow.AddMinutes(-3), UpdateJobs: [new(Guid.NewGuid(), "Daniel Kim", "Runtime", "Stopped"),
                        new(Guid.NewGuid(), "Adrian", "Runtime", "Stopped"), new(Guid.NewGuid(), "Browser validation", "Builder", "Stopping")],
                    CanCancelUpdate: updateScenario is "stopping" or "preparing");
                json = JsonSerializer.Serialize(new { succeeded = true, session });
            }
            if (updateScenario is not null && path == "/api/execution-fleet") json = $$"""
                {"pools":[{"id":"00000000-0000-0000-0000-000000000000","name":"Default","isEnabled":true,"requiredLabels":{},"allowedBusinessIds":[]}],
                 "standardWorkspacesAvailableByOffice":{"{{OfficeId}}":4},"activeAssignmentsByOffice":{"{{OfficeId}}":1},
                 "nodes":[{"id":"{{OfficeId}}","name":"Studio Office","machineName":"studio-desktop","operatingSystem":"windows","architecture":"x64","nodeVersion":"{{(updateScenario == "ready" ? "0.20.7" : "0.20.6")}}","status":"{{(paused ? "draining" : "ready")}}","workPauseReason":{{(paused ? "\"user\"" : "null")}},"certificateExpiresAt":"{{DateTimeOffset.UtcNow.AddDays(1):O}}","lastHeartbeatAt":"{{DateTimeOffset.UtcNow.AddMinutes(Offline ? -15 : 0):O}}","providers":[],"labels":{},"allocatableCpuCount":8,"allocatableMemoryMb":16000,"maximumConcurrentWorkloads":4}],"recentAssignments":[],"installationOverrides":[]}
                """;
            if (updateScenario is not null && path == "/api/execution-fleet/updates") json = $$"""
                {"latestVersion":"0.20.7","warning":"Published development bundle","checkedAt":"{{DateTimeOffset.UtcNow:O}}","packages":[{"officeId":"{{OfficeId}}","version":"0.20.7","source":"github"}]}
                """;
            return Task.FromResult(json is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
    private sealed class TrackingActivator : IComponentActivator
    {
        public List<MudDialog> Dialogs { get; } = [];
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)Activator.CreateInstance(type)!;
            if (component is MudDialog dialog) Dialogs.Add(dialog);
            return component;
        }
    }
    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation(Type page) => Initialize("http://localhost/", "http://localhost" + (SettingsSections.All.FirstOrDefault(x => page.Name.Equals(x.TitleKey.Split('.')[2], StringComparison.OrdinalIgnoreCase))?.Url ?? "/settings"));
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => ValueTask.FromResult(default(T)!);
    }
    private sealed class QuietRealtime : IAppRealtimeConnection
    {
        public event Action<AppRealtimeEventEnvelope>? EventReceived { add { } remove { } }
        public event Action? Reconnected { add { } remove { } }
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
    private sealed class TestBusinessContext : IBusinessContext
    {
        public IReadOnlyList<OrganizationResponse> Businesses => [Business];
        public OrganizationResponse? SelectedBusiness => Business;
        public bool IsLoading => false;
        public string? ErrorMessage => null;
        public event Action? Changed { add { } remove { } }
        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SelectAsync(Guid businessId, bool navigate = true, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveDeletedBusinessAsync(Guid businessId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
