using System.Reflection;
using CSweet.Contracts.Agents;
using CSweet.Contracts.Core;
using CSweet.Contracts.Plugins;
using CSweet.UI.Localization;
using CSweet.UI.Pages;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed class PluginSettingsTests
{
    [Theory]
    [InlineData("general", false)]
    [InlineData("custom", true)]
    public async Task Conditional_configuration_is_required_only_when_shown(string profile, bool visible)
    {
        var api = new Api();
        var preview = await api.PreviewAsync(new("https://github.com/example/plugin"));
        var html = await Render(api, page =>
        {
            Call(page, "ChangeTab", 2);
            Set(page, "_preview", preview with
            {
                ConfigurationFields =
                [
                    new() { Key = "profile", Label = "Profile choice", Required = true },
                    new() { Key = "detail", Label = "Custom profile detail", Required = true,
                        VisibleWhenFieldKey = "profile", VisibleWhenValue = "custom" }
                ]
            });
            Call(page, "SetConfigurationValue", "profile", profile);
            Set(page, "_approve", true);
            Assert.Equal(!visible, (bool)Call(page, "get_CanInstall")!);
            return Task.CompletedTask;
        });
        Assert.Contains("Profile choice", html);
        Assert.Equal(visible, html.Contains("Custom profile detail", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ManagedDeploymentNeverAsksForLocalProviderSecretsButExplicitCustomerOwnedProfilesDo()
    {
        var connector = Api.Installation("Connector") with { ConnectionDeclarations = [new() { Id = "account", ProviderProfile = "example.profile", Provider = new()
            { DisplayName = "Example Provider", AuthorizationEndpoint = "https://identity.example.com/authorize", TokenEndpoint = "https://identity.example.com/token", RevocationEndpoint = "https://identity.example.com/revoke" } }] };
        var status = new ManagedConnectionStatus(true, true, "https://connections.example.com", "https://host.example/settings/plugins/managed-return");
        var managed = await Render(new Api { Installations = [connector], ManagedStatus = status });
        Assert.Contains("managed connection service", managed);
        Assert.DoesNotContain("OAuth provider profiles", managed);
        Assert.DoesNotContain("Configure declared provider", managed);
        var local = await Render(new Api { Installations = [connector], ManagedStatus = status with { CustomerOwnedProfiles = ["example.profile"] } });
        Assert.Contains("OAuth provider profiles", local);
        Assert.Contains("Example Provider", local);
    }
    [Fact]
    public async Task UnavailableServerPolicyCannotInstallOrSendUsersToAgentRuntimeSettings()
    {
        var api = new Api { ImportsEnabled = false };
        var html = await Render(api, async page =>
        {
            Set(page, "_repositoryUrl", "https://github.com/example/plugin");
            await Invoke(page, "PreviewAsync"); Set(page, "_approve", true);
            await Invoke(page, "InstallAsync");
        });
        Assert.Null(api.InstalledRequest);
        Assert.Contains("Plugin installation is unavailable from this server", html);
        Assert.DoesNotContain("/settings/agents/runtime", html);
    }
    [Fact]
    public async Task InstalledTabExcludesAgentsAndShowsNonAgentVersionsAndManagement()
    {
        var html = await Render(new Api(), previewName: "plugins-installed");
        Assert.Contains("Service example", html);
        Assert.Contains("Connector example", html);
        Assert.Contains("1.2.3", html);
        Assert.DoesNotContain("v@", html);
        Assert.Contains("Manage", html);
        Assert.Contains("2 installed", html);
        Assert.DoesNotContain("Hidden agent", html);
        Assert.DoesNotContain("Import from GitHub", html);
        Assert.DoesNotContain("Plugin repository URL", html);
    }

    [Fact]
    public async Task RetiredPluginDoesNotAppearOrContributeProviderSettingsEvenFromAnOlderServer()
    {
        var retired=Api.Installation("Connector") with { AgentName="Removed connector",IsEnabled=false,RevisionStatus="Retired",
            ConnectionDeclarations=[new() { Id="account",ProviderProfile="example.retired.profile",Provider=new()
            { DisplayName="Retired provider",AuthorizationEndpoint="https://identity.example.com/authorize",
                TokenEndpoint="https://identity.example.com/token",RevocationEndpoint="https://identity.example.com/revoke" } }] };
        var html=await Render(new Api { Installations=[retired] });
        Assert.Contains("0 installed",html);
        Assert.DoesNotContain("Removed connector",html);
        Assert.DoesNotContain("OAuth provider profiles",html);
        Assert.DoesNotContain("example.retired.profile",html);
    }

    [Fact]
    public async Task PendingRemovalIsVisibleAndDistinctFromDisabledWhileCleanupIsOutstanding()
    {
        var removing=Api.Installation("Connector") with { IsEnabled=false,RemovalPending=true };
        var html=await Render(new Api { Installations=[removing] });
        Assert.Contains("1 installed",html);
        Assert.Contains("Removal in progress",html);
        Assert.Contains("Account access has stopped.",html);
        Assert.DoesNotContain(">Disabled<",html);
        Assert.Contains("Manage",html);
    }

    [Fact]
    public async Task PausedPluginStillShowsDisabledWithoutImplyingRemoval()
    {
        var html=await Render(new Api { Installations=[Api.Installation("Connector") with { IsEnabled=false }] });
        Assert.Contains(">Disabled<",html);
        Assert.DoesNotContain("Removal in progress",html);
    }

    [Theory]
    [InlineData(1, "Find your next capability", "Plugin repository URL")]
    [InlineData(2, "Plugin repository URL", "Find your next capability")]
    public async Task TabsRenderTheirOwnFlows(int tab, string visible, string absent)
    {
        var html = await Render(new Api(), page => { Call(page, "ChangeTab", tab); return Task.CompletedTask; }, $"plugins-tab-{tab}");
        Assert.Contains(visible, html);
        Assert.DoesNotContain(absent, html);
        Assert.DoesNotContain("Hidden agent", html);
    }

    [Fact]
    public async Task DiscoverySearchAndCategoryFilterRealCatalogEntries()
    {
        var html = await Render(new Api(), page =>
        {
            Call(page, "ChangeTab", 1); Set(page, "_catalogSearch", "Godot"); Set(page, "_catalogCategory", "Development");
            return Task.CompletedTask;
        });
        Assert.Contains("Godot Toolchain", html);
        Assert.DoesNotContain("YouTube Connection", html);
        Assert.DoesNotContain("Web Previews", html);
    }

    [Fact]
    public async Task FindUsesBundledYouTubeBrandArtwork()
    {
        var html=await Render(new Api(),page=>
        {
            Call(page,"ChangeTab",1);Set(page,"_catalogSearch","YouTube");return Task.CompletedTask;
        });
        Assert.Contains("src=\"_content/CSweet.UI/images/brands/youtube.svg\"",html);
        Assert.Contains("alt=\"YouTube Connection\"",html);
        Assert.Contains("has-logo",html);
        Assert.DoesNotContain("Godot Toolchain",html);
    }

    [Fact]
    public async Task YouTubeCatalogReviewUsesCurrentRepositoryAndNeverAutoApprovesInstallation()
    {
        var entry=Assert.Single(PluginCatalog.Entries,e=>e.Id=="com.csweet.connector.youtube");
        Assert.Equal("https://github.com/CrosswiredStudios/CSweet.Plugins.Platform.YouTube",entry.RepositoryUrl);
        Assert.NotNull(typeof(PluginCatalog).Assembly.GetManifestResourceInfo("CSweet.PluginCatalog"));
        Assert.Equal(PluginCatalog.Entries.Count,PluginCatalog.Entries.Select(e=>e.Id).Distinct().Count());
        var api=new Api{PreviewKind="Connector"};
        await Render(api,async page=>
        {
            await (Task)Call(page,"ReviewCatalogAsync",entry)!;
            Assert.Equal(entry.RepositoryUrl,api.PreviewRequest!.RepositoryUrl);
            await Invoke(page,"InstallAsync");Assert.Null(api.InstalledRequest);
        });
    }

    [Theory]
    [InlineData(false, "Ready", null)]
    [InlineData(false, "ConfigurationRequired", "settings")]
    [InlineData(true, "Ready", null)]
    public async Task OtherSetupArchetypesKeepTheirOwnManagementWithoutOAuthSteps(bool apiKey, string state, string? flow)
    {
        var installation = Api.Installation("Connector") with { HasNativeApiKeyAccounts = apiKey, SetupState = state, SetupFlowId = flow };
        var html = await Render(new Api { Installations = [installation] }, page =>
        {
            Call(page, "Manage", installation);
            Assert.Equal(installation.Id, typeof(Plugins).GetField("_managedId", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page));
            return Task.CompletedTask;
        });
        Assert.DoesNotContain("Continue to secure sign-in", html);
        Assert.DoesNotContain("Setup progress", html);
        if (apiKey) Assert.Contains($"/businesses/{installation.BusinessId}/plugins/{installation.Id}/api-key-accounts", html);
    }

    [Fact]
    public async Task BundleMethodShowsCspbInputAndPreviewRequiresAFile()
    {
        var html = await Render(new Api(), page =>
        {
            Call(page, "ChangeTab", 2); Call(page, "SetSource", true); return Task.CompletedTask;
        }, "plugins-bundle");
        Assert.Contains("accept=\".cspb,.csdt\"", html);
        Assert.Contains("32 KiB", html);
        Assert.Contains("512 MB", html);
        Assert.Contains("Preview bundle", html);
        Assert.DoesNotContain("Plugin repository URL", html);
    }

    [Theory]
    [InlineData("Service", "System", "enterprise")]
    [InlineData("Connector", "Organization", "11111111-1111-1111-1111-111111111111")]
    public async Task RepositoryReviewRequiresApprovalAndUsesTheSelectedScope(string kind, string scope, string business)
    {
        var api = new Api { PreviewKind = kind };
        await Render(api, async page =>
        {
            Set(page, "_repositoryUrl", "https://github.com/example/plugin");
            await Invoke(page, "PreviewAsync");
            Assert.Null(api.PreviewRequest!.Ref); // Repo URL alone resolves the default branch.
            await Invoke(page, "InstallAsync");
            Assert.Null(api.InstalledRequest);
            Set(page, "_approve", true);
            await Invoke(page, "InstallAsync");
        });
        Assert.Equal(scope, api.InstalledRequest!.PluginScope);
        Assert.Equal(business, api.InstalledRequest.BusinessId);
        Assert.Equal(kind == "Service" ? "AlwaysOn" : string.Empty, api.InstalledRequest.ActivationMode);
        if(kind=="Connector")
        {
            Assert.Equal(0,api.InstalledRequest.MemoryMb);Assert.Equal(0,api.InstalledRequest.CpuPercent);
            Assert.Equal(0,api.InstalledRequest.TickFrequencySeconds);Assert.Equal(0,api.InstalledRequest.MaxRuntimeSeconds);
        }
    }

    [Fact]
    public async Task DocumentToolReviewBindsSelectedBusinessAndReviewedDigestWithoutRuntime()
    {
        var api = new Api();
        var preview = await api.PreviewAsync(new("https://github.com/example/plugin"));
        var tool = preview with
        {
            PackageSourceMode = "DocumentTool", BundleDigest = "reviewed", RuntimeType = PluginDocumentTools.Runtime,
            DocumentTools = new() { Provides = [new("test.cards.v1", "brief", "Cards", "cards", "Step", 2)] }
        };
        var html = await Render(api, page =>
        {
            Call(page, "ChangeTab", 2); Set(page, "_preview", tool); return Task.CompletedTask;
        });
        Assert.Contains("test.cards.v1", html);
        Assert.Contains("runs no code", html);
        await Render(api, async page =>
        {
            Set(page, "_preview", tool); Set(page, "_businessId", null); Set(page, "_approve", true);
            await Invoke(page, "InstallAsync"); Assert.Null(api.InstalledRequest);
            Set(page, "_businessId", (Guid?)Business.Id); await Invoke(page, "InstallAsync");
        });
        Assert.Equal(Business.Id.ToString("D"), api.InstalledRequest!.BusinessId);
        Assert.Equal("Organization", api.InstalledRequest.PluginScope);
        Assert.Equal("reviewed", api.InstalledRequest.ExpectedPackageDigest);
        Assert.Equal(0, api.InstalledRequest.MaxRuntimeSeconds);
        Assert.Equal(0, api.InstalledRequest.MemoryMb);
    }

    [Fact]
    public async Task AgentRepositoryIsRejectedBeforeReviewOrInstall()
    {
        var api = new Api { PreviewKind = "Agent" };
        var html = await Render(api, async page =>
        {
            Call(page, "ChangeTab", 2); Set(page, "_repositoryUrl", "https://github.com/example/agent");
            await Invoke(page, "PreviewAsync"); Set(page, "_approve", true); await Invoke(page, "InstallAsync");
        });
        Assert.Contains("Agent packages belong in Installed Agents", html);
        Assert.Null(api.InstalledRequest);
    }

    [Fact]
    public async Task MissingBusinessOrAllPublicAcknowledgementCannotInstall()
    {
        var api = new Api { PreviewKind = "Connector", AllPublic = true };
        await Render(api, async page =>
        {
            Set(page, "_repositoryUrl", "https://github.com/example/plugin"); await Invoke(page, "PreviewAsync");
            Set(page, "_approve", true); await Invoke(page, "InstallAsync"); Assert.Null(api.InstalledRequest);
            Set(page, "_acknowledgeAllPublic", true); Set(page, "_businessId", null); await Invoke(page, "InstallAsync"); Assert.Null(api.InstalledRequest);
            Set(page, "_businessId", (Guid?)Business.Id); await Invoke(page, "InstallAsync");
        });
        Assert.True(api.InstalledRequest!.AllPublicWebAccessAcknowledged);
    }

    [Theory]
    [InlineData("Service", "com.csweet", 1024)]
    [InlineData("Service", "example", 512)]
    [InlineData("Connector", "com.csweet", 0)]
    [InlineData("Connector", "example", 0)]
    public async Task InstallRequestHonorsFirstPartyRuntimeMinimumAndKeepsConnectorsBrokerOnly(string kind, string publisher, int expectedMemory)
    {
        var api = new Api { PreviewKind = kind, PreviewPublisherId = publisher };
        await Render(api, async page =>
        {
            Set(page, "_repositoryUrl", "https://github.com/example/plugin");
            await Invoke(page, "PreviewAsync");
            Set(page, "_approve", true);
            await Invoke(page, "InstallAsync");
        });
        Assert.NotNull(api.InstalledRequest);
        Assert.Equal(expectedMemory, api.InstalledRequest.MemoryMb);
        Assert.Equal(kind == "Connector" ? 0 : 50, api.InstalledRequest.CpuPercent);
    }

    [Theory]
    [InlineData("reviewed", 1)] [InlineData("resume", 1)] [InlineData("unapproved", 0)] [InlineData("failed", 0)]
    public async Task RepositoryToolchainReviewsAndResumesOnlyTheVerifiedRelease(string scenario, int approvals)
    {
        var installed = Api.Installation("Service") with { InstallationScope = "Organization" };
        var preview = await new Api().PreviewAsync(new("https://github.com/example/plugin"));
        preview = preview with { PluginKind = "Service", AgentId = installed.AgentId, AgentVersion = "1.2.4",
            PackageSourceMode = "PrebuiltRelease", ReleaseTag = "v1.2.4",
            ToolchainAdapters = new() { Provides = [new() { Key = "node", Version = 1, DefinitionResource = "toolchains/node.json" }] } };
        var staged = installed with { Id = Guid.NewGuid(), InstallationKey = installed.Id, PackageVersionId = preview.ImportId,
            RevisionStatus = "Staged", Build = new(Guid.NewGuid(), scenario == "failed" ? "Failed" : "Succeeded", 1,
                DateTimeOffset.UtcNow, null, null, false, null) };
        var api = new Api { Release = staged, Installations = scenario == "resume" ? [installed, staged] : [installed] };
        await Render(api, async page =>
        {
            Call(page, "ReviewToolchainRelease", installed, new AgentUpdateAvailabilityResponse(installed.Id,
                installed.AgentId, installed.AgentName, installed.BusinessId, installed.AgentVersion, installed.CommitSha,
                true, preview.ImportId, preview.AgentVersion, preview.CommitSha, DateTimeOffset.UtcNow) { ToolchainRelease = preview });
            Set(page, "_approve", scenario != "unapproved");
            await Invoke(page, "InstallAsync");
        });
        Assert.Equal(scenario is "unapproved" or "resume" ? 0 : 1, api.Stages);
        Assert.Equal(approvals == 1 ? staged.Id : Guid.Empty, api.ApprovedId);
        Assert.Null(api.InstalledRequest);
    }

    [Theory]
    [InlineData("reviewed", 1)] [InlineData("unapproved", 0)] [InlineData("other-package", 0)]
    [InlineData("other-business", 0)] [InlineData("source-build", 0)]
    public async Task PublishedServiceUpdateUsesTheExistingRevisionFlowAndExactReviewedScope(string scenario, int expected)
    {
        var installed = Api.Installation("Service") with { InstallationScope = "Organization" };
        var api = new Api { PreviewPublisherId = "com.csweet", Installations = [installed] };
        await Render(api, async page =>
        {
            Call(page, "ReviewPublishedUpdate", installed);
            var preview = await api.PreviewAsync(new("https://github.com/example/plugin"));
            Set(page, "_preview", preview with { AgentId = scenario == "other-package" ? "different" : installed.AgentId,
                AgentVersion = "1.2.4", BundleDigest = new string('b',64), PackageSourceMode = scenario == "source-build" ? "SourceBuild" : "PluginBundle",
                ToolchainAdapters = new() { Provides = [new() { Key = "node", Version = 1, DefinitionResource = "toolchains/node.json" }] } });
            if (scenario == "other-business") Set(page, "_businessId", (Guid?)Guid.NewGuid());
            Set(page, "_approve", scenario != "unapproved");
            await Invoke(page, "InstallAsync");
        });
        Assert.Null(api.InstalledRequest); Assert.Equal(expected, api.Stages);
        if (expected == 0) { Assert.Null(api.UpdateRequest); return; }
        Assert.Equal(installed.Id, api.UpdateTarget); Assert.Equal(api.StagedId, api.ApprovedId);
        Assert.Equal(installed.BusinessId, api.UpdateRequest!.BusinessId); Assert.Equal("Organization", api.UpdateRequest.PluginScope);
        Assert.Equal("OnDemand", api.UpdateRequest.ActivationMode); Assert.Equal(1024, api.UpdateRequest.MemoryMb);
        Assert.Equal(new string('b',64), api.UpdateRequest.ExpectedPackageDigest);
    }

    private static readonly OrganizationResponse Business = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "QFN Games", null, null, null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
    private static void Set(Plugins page, string name, object? value) => typeof(Plugins).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(page, value);
    private static object? Call(Plugins page, string name, params object?[] args) => typeof(Plugins).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, args);
    private static Task Invoke(Plugins page, string method) => (Task)Call(page, method)!;

    private static async Task<string> Render(Api api, Func<Plugins, Task>? interact = null, string? previewName = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices(); services.AddCSweetLocalization(); services.AddSingleton<IPluginApiClient>(api);
        services.AddSingleton<IAgentApiClient>(CreateAgentClient());
        services.AddSingleton<IBusinessContext, StubBusinessContext>(); services.AddSingleton<NavigationManager, Navigation>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        var activator = new Activator(); services.AddSingleton<IComponentActivator>(activator);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var theme = await renderer.RenderComponentAsync<MudThemeProvider>();
            var output = await renderer.RenderComponentAsync<Plugins>();
            if (interact is not null)
            {
                await interact(activator.Page!);
                typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(activator.Page, null);
                await Task.Yield();
            }
            var html = theme.ToHtmlString() + output.ToHtmlString();
            if (previewName is not null && Environment.GetEnvironmentVariable("CSWEET_SETTINGS_PREVIEWS") is string path)
                await File.WriteAllTextAsync(Path.Combine(path, previewName + ".html"), html);
            return html;
        });
    }

    private sealed class Activator : IComponentActivator
    {
        public Plugins? Page { get; private set; }
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)System.Activator.CreateInstance(type)!;
            if (component is Plugins page) Page = page;
            return component;
        }
    }
    private sealed class Api : IPluginApiClient
    {
        public ManagedConnectionStatus ManagedStatus { get; init; } = new(false, false, "", "");
        public Task<ManagedConnectionStatus> GetManagedConnectionStatusAsync(CancellationToken token = default) => Task.FromResult(ManagedStatus);
        public IReadOnlyList<AgentInstallationResponse>? Installations { get; init; }
        public bool ImportsEnabled { get; init; } = true;
        public Task<PluginInstallationPolicyResponse> GetInstallationPolicyAsync(CancellationToken token = default) => Task.FromResult(new PluginInstallationPolicyResponse(ImportsEnabled));
        public string PreviewKind { get; init; } = "Service";
        public string PreviewPublisherId { get; init; } = "example";
        public bool AllPublic { get; init; }
        public PreviewAgentImportRequest? PreviewRequest { get; private set; }
        public InstallAgentRequest? InstalledRequest { get; private set; }
        public AgentInstallationResponse? Release;
        public int Stages; public Guid UpdateTarget, ApprovedId; public readonly Guid StagedId = Guid.NewGuid();
        public InstallAgentRequest? UpdateRequest;
        public Task<AgentInstallationResponse> StageUpdateAsync(Guid id, Guid packageId, CancellationToken ct=default)
        { Stages++; UpdateTarget=id; return Task.FromResult(Release ?? Installation("Service") with { Id=StagedId, RevisionStatus="Staged", IsEnabled=false }); }
        public Task<AgentInstallationResponse> ApproveUpdateAsync(Guid id, InstallAgentRequest request, CancellationToken ct=default)
        { ApprovedId=id; UpdateRequest=request; return Task.FromResult(Installation("Service") with { Id=id }); }

        public Task<IReadOnlyList<AgentInstallationResponse>> ListAsync(CancellationToken token = default) => Task.FromResult<IReadOnlyList<AgentInstallationResponse>>(Installations ?? [Installation("Service"), Installation("Connector"), Installation("Agent")]);
        public static AgentInstallationResponse Installation(string kind) => new(Guid.NewGuid(), Guid.NewGuid(), Business.Id.ToString("D"), "example." + kind,
            kind == "Agent" ? "Hidden agent" : kind + " example", "1.2.3", "Example", new string('a', 40), true, [], [], [], [], [], 512, 50, null!, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow) { PluginKind = kind, InstallationScope = kind == "Service" ? "System" : "Organization" };
        public Task<AgentImportPreviewResponse> PreviewAsync(PreviewAgentImportRequest request, CancellationToken token = default)
        {
            PreviewRequest = request;
            return Task.FromResult(new AgentImportPreviewResponse(Guid.NewGuid(), request.RepositoryUrl, new string('a', 40), new string('b', 64), "example", "Example", "1.0.0", PreviewPublisherId, "Example", "dotnet-project", "Example.csproj", "net10.0", "OnDemand", [], [], [], [], AllPublic ? ["all-public"] : [], [], "Previewed")
            { PluginKind = PreviewKind, WebAccess = new() { Mode = AllPublic ? PluginWebAccessMode.AllPublic : PluginWebAccessMode.None } });
        }
        public Task<AgentInstallationResponse> InstallAsync(Guid id, InstallAgentRequest request, CancellationToken token = default) { InstalledRequest = request; return Task.FromResult(Installation(PreviewKind)); }
        public Task<AgentImportPreviewResponse> PreviewBundleAsync(Stream bundle, string fileName, CancellationToken token = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PluginProviderProfileResponse>> ListProviderProfilesAsync(CancellationToken token = default) => Task.FromResult<IReadOnlyList<PluginProviderProfileResponse>>([]);
        public Task SaveConfigurationAsync(Guid id, IReadOnlyDictionary<string, string> settings, CancellationToken token = default) => throw new NotSupportedException();
        public Task SetSecretAsync(Guid id, string key, string value, CancellationToken token = default) => throw new NotSupportedException();
        public Task<AgentInstallationResponse> SetEnabledAsync(Guid id, bool enabled, CancellationToken token = default) => throw new NotSupportedException();
        public Task<RemoveAgentInstallationResponse> RemoveAsync(Guid id, CancellationToken token = default) => throw new NotSupportedException();
        public Task<PluginProviderProfileResponse> SaveProviderProfileAsync(string id, UpsertPluginProviderProfileRequest request, CancellationToken token = default) => throw new NotSupportedException();
        public Task DeleteProviderProfileAsync(string id, CancellationToken token = default) => throw new NotSupportedException();
    }
    private sealed class StubBusinessContext : IBusinessContext
    {
        public IReadOnlyList<OrganizationResponse> Businesses => [Business];
        public OrganizationResponse? SelectedBusiness => Business;
        public bool IsLoading => false;
        public string? ErrorMessage => null;
        public event Action? Changed { add { } remove { } }
        public Task InitializeAsync(CancellationToken token = default) => Task.CompletedTask;
        public Task RefreshAsync(CancellationToken token = default) => Task.CompletedTask;
        public Task SelectAsync(Guid id, bool navigate = true, CancellationToken token = default) => Task.CompletedTask;
        public Task RemoveDeletedBusinessAsync(Guid id, CancellationToken token = default) => Task.CompletedTask;
    }
    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("https://host.example/", "https://host.example/settings/plugins");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }
    // Fail closed: setup tests cannot install, hire, update, or message agents.
    public static IAgentApiClient CreateAgentClient() => DispatchProxy.Create<IAgentApiClient, SetupAgentClient>();
    public class SetupAgentClient : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? target, object?[]? args) => target?.Name == nameof(IAgentApiClient.CheckUpdatesAsync)
            ? Task.FromResult<IReadOnlyList<AgentUpdateAvailabilityResponse>>([])
            : throw new NotSupportedException("Agent operations are outside the setup fixture.");
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string name, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string name, CancellationToken token, object?[]? args) => ValueTask.FromResult(default(T)!);
    }
}
