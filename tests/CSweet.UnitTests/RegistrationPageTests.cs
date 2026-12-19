using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using CSweet.Contracts.Auth;
using CSweet.HostedAccount;
using CSweet.UI.Layout;
using CSweet.UI.Pages;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;
using CSweet.UI.Localization;

namespace CSweet.UnitTests;

public sealed class RegistrationPageTests
{
    [Fact]
    public void DevelopmentRegistrationUsesPublicAccountServiceWithoutLocalRelay()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json")
            .AddJsonFile("appsettings.Development.json")
            .Build();
        var options = configuration.GetRequiredSection(HostedAccountOptions.SectionName).Get<HostedAccountOptions>()!;

        Assert.True(options.LinkingEnabled);
        Assert.Equal(new Uri("https://account.c-sweet.com/"), options.IssuerUri);
        Assert.False(options.AllowHttpIssuer);
        Assert.False(configuration.GetValue<bool>("MobileRelay:Enabled"));
    }

    [Theory]
    [InlineData("aurora")]
    [InlineData("gold")]
    public async Task QuietFocusUsesSavedAppearanceWithoutProgressNavigation(string theme)
    {
        await using var h = await Harness.Create(theme);
        var html = await h.Html();
        Assert.Contains($"data-appearance=\"{theme}\"", html);
        Assert.Contains("Create your administrator.", html);
        Assert.DoesNotContain("auth-brand-panel", html);
        Assert.DoesNotContain("<ol", html);
        Assert.Contains("autocomplete=\"new-password\"", html);
        await h.Preview("account", theme);
        await h.Call("RegisterAsync");
        await h.Preview("validation", theme);
        h.Fill();
        h.Set("_saving", true);
        await h.Refresh();
        await h.Preview("saving", theme);
        h.Set("_saving", false);
        await h.Call("RegisterAsync");
        await h.Preview("recovery", theme);
        h.Js.FailExport = true;
        await h.Call("CopyCodesAsync");
        await h.Preview("export-error", theme);
    }

    [Fact]
    public async Task InvalidFormDoesNotSubmitAndPasswordMismatchIsInline()
    {
        await using var h = await Harness.Create();
        await h.Call("RegisterAsync");
        Assert.Equal(0, h.Api.Registrations);
        Assert.Contains("Enter your name.", await h.Html());
        h.Fill();
        h.Model("ConfirmPassword", "different");
        await h.Call("RegisterAsync");
        Assert.Equal(0, h.Api.Registrations);
        Assert.Contains("passwords don", WebUtility.HtmlDecode(await h.Html()));
    }

    [Fact]
    public async Task CreatedAccountShowsTenCodesAndRequiresExplicitAcknowledgment()
    {
        await using var h = await Harness.Create();
        h.Fill();
        await h.Call("RegisterAsync");
        var html = await h.Html();
        Assert.Equal(10, System.Text.RegularExpressions.Regex.Matches(html, "<code").Count);
        Assert.DoesNotContain("register-password", html);
        Assert.Contains("Copy", html); Assert.Contains("Download", html); Assert.Contains("Print", html);
        await h.Call("ContinueToSetup");
        Assert.Null(h.Navigation.Destination);
        await h.Call("CopyCodesAsync");
        await h.Call("ContinueToSetup");
        Assert.Null(h.Navigation.Destination);
        h.Set("_codesSaved", true);
        await h.Call("ContinueToSetup");
        Assert.Equal("/setup", h.Navigation.Destination);
        await h.Call("RegisterAsync");
        Assert.Equal(1, h.Api.Registrations);
    }

    [Theory]
    [InlineData("CopyCodesAsync", "copyText")]
    [InlineData("DownloadCodesAsync", "downloadText")]
    [InlineData("PrintCodesAsync", "printText")]
    public async Task ExportFailuresKeepCodesVisibleAndAllowRetry(string method, string jsMethod)
    {
        await using var h = await Harness.Create();
        h.Fill(); await h.Call("RegisterAsync");
        h.Js.FailExport = true;
        await h.Call(method);
        Assert.Contains("registration-error", await h.Html());
        Assert.Contains("DEMO-0000-1234", await h.Html());
        h.Js.FailExport = false;
        await h.Call(method);
        Assert.Equal(jsMethod, h.Js.LastExport);
        Assert.Contains("DEMO-0000-1234", h.Js.LastArguments!.Last()!.ToString());
        Assert.DoesNotContain("registration-feedback registration-error", await h.Html());
    }

    [Fact]
    public async Task NetworkFailureUnlocksFormForRetry()
    {
        await using var h = await Harness.Create();
        h.Fill(); h.Api.Throw = true;
        await h.Call("RegisterAsync");
        Assert.Contains("Check your connection", await h.Html());
        await h.Preview("connection", "aurora");
        h.Api.Throw = false;
        await h.Call("RegisterAsync");
        Assert.Contains("Save your recovery codes.", await h.Html());
    }

    [Fact]
    public async Task ExistingAdministratorShowsSignInInsteadOfRetryingRegistration()
    {
        await using var h = await Harness.Create();
        h.Fill(); h.Api.Result = new(false, "registration_closed", "Closed");
        await h.Call("RegisterAsync");
        Assert.Contains("Already set up.", await h.Html());
        Assert.Contains("href=\"/login\"", await h.Html());
        await h.Call("RegisterAsync");
        Assert.Equal(1, h.Api.Registrations);
        await h.Preview("closed", "aurora");
    }

    [Fact]
    public async Task MissingCodesCanBeRecoveredWithoutCreatingAccountAgain()
    {
        await using var h = await Harness.Create();
        h.Fill(); h.Api.Result = new(true, null, "Created");
        await h.Call("RegisterAsync");
        Assert.Contains("Generate recovery codes", await h.Html());
        await h.Preview("missing-codes", "aurora");
        await h.Call("GenerateCodesAsync");
        Assert.Contains("DEMO-0000-1234", await h.Html());
        Assert.Equal(1, h.Api.Registrations);
        Assert.Equal(1, h.Api.Regenerations);
    }

    [Fact]
    public async Task HostedDisabledOpensPrivateFormDirectlyWithoutBack()
    {
        await using var h = await Harness.Create();
        var html = await h.Html();
        Assert.Contains("Create your administrator.", html);
        Assert.DoesNotContain("How would you like to sign in?", html);
        Assert.DoesNotContain("registration-comparison", html);
        Assert.DoesNotContain("Already have an account?", html);
        Assert.DoesNotContain("registration-back", html);
        Assert.Equal(new[] { "/api/auth/registration-options" }, h.Api.Requests);
    }

    [Fact]
    public async Task HostedEnabledShowsChoiceFirstAndRequiresExplicitSelection()
    {
        await using var h = await Harness.Create(configure: api => api.HostedAvailable = true);
        var html = await h.Html();
        Assert.Contains("How would you like to sign in?", html);
        Assert.Contains("<table", html);
        Assert.Contains("Select a column to continue", html);
        Assert.Equal(2, html.Split(">Free</label>").Length - 1);
        Assert.Contains("Headquarters runs on your machine", html);
        Assert.Contains("value=\"hosted\"", html);
        Assert.Contains("C-Sweet account</span>", html);
        Assert.Equal(2, html.Split("class=\"brand-name\"").Length - 1);
        Assert.Contains("images/icon.svg", html);
        Assert.Contains("images/icon_dark.svg", html);
        Assert.Contains("Third-party integrations", html);
        Assert.Contains("without registering a developer app", html);
        Assert.Contains("your own developer apps when self-hosting", html);
        Assert.DoesNotContain("Plugin sign-ins", html);
        Assert.Contains("Sign in to the mobile app and select your Headquarters", html);
        Assert.Contains("We host and maintain the service at no cost for personal use", html);
        Assert.DoesNotContain("Service hosting", html);
        Assert.Contains("value=\"private\"", html);
        Assert.Contains("Local account</span>", html);
        Assert.Contains("You run the service, manage updates and cover any hosting costs", html);
        Assert.Contains("Hosted connections are on by default with a C-Sweet account and off with a local account", html);
        Assert.Contains("Settings → Connections", WebUtility.HtmlDecode(html));
        Assert.Contains("Scan a QR code to pair your phone through your own relay", html);
        Assert.Contains("No C-Sweet account needed", html);
        Assert.DoesNotContain("Already have an account?", html);
        Assert.DoesNotContain("href=\"/login\"", html);
        foreach (var id in new[] { "hosted-choice", "private-choice" })
            Assert.Equal(6, html.Split($"for=\"{id}\"").Length - 1);
        Assert.DoesNotContain("register-name", html);
        await h.Preview("choice", "aurora");

        await h.Call("ContinueFromChoice");
        Assert.Contains("How would you like to sign in?", await h.Html());
        await h.Call("RegisterAsync");
        Assert.Equal(0, h.Api.Registrations);
    }

    [Fact]
    public async Task HostedStepOffersBothAccountActionsBeforeOptionalNamingWithoutContactingCSweet()
    {
        await using var h = await Harness.Create(configure: api => api.HostedAvailable = true);
        await h.Select("Hosted");
        await h.Call("ContinueFromChoice");
        var html = await h.Html();
        Assert.Contains("Connect your C-Sweet account", html);
        Assert.Contains("id=\"hosted-name\"", html);
        Assert.Contains("Create a C-Sweet account", html);
        Assert.Contains("My Headquarters", html);
        Assert.DoesNotContain("<details open", html);
        Assert.DoesNotMatch("<button[^>]*\\bdisabled\\b", html);
        Assert.Contains("Already have an account?", html);
        Assert.Contains(">Sign in</button>", html);
        Assert.True(html.IndexOf(">Sign in</button>", StringComparison.Ordinal) < html.IndexOf("id=\"hosted-name\"", StringComparison.Ordinal));
        await h.Preview("hosted", "aurora");

        await h.Call("RegisterAsync");
        Assert.Equal(0, h.Api.Registrations);

        await h.Call("BackToChoice");
        Assert.Contains("How would you like to sign in?", await h.Html());
        await h.Select("Hosted");
        await h.Call("ContinueFromChoice");
        await h.Call("UsePrivate");
        html = await h.Html();
        Assert.Contains("Create your administrator.", html);
        Assert.Contains("registration-back", html);
        Assert.DoesNotContain("Already have an account?", html);

        // Choosing and leaving Hosted made no request beyond the local options read.
        Assert.Equal(new[] { "/api/auth/registration-options" }, h.Api.Requests);
        Assert.Empty(h.Api.HostedRequests);
    }

    [Fact]
    public async Task ExistingAccountSignInUsesDeviceApprovalWithoutOpeningLocalLoginOrRegistration()
    {
        await using var h = await Harness.Create(configure: api => api.HostedAvailable = true);
        await h.Select("Hosted");
        await h.Call("ContinueFromChoice");
        await h.Call("SignInHostedAsync");
        Assert.Equal("My Headquarters", h.Api.StartedName);
        var html = await h.Html();
        Assert.Contains("My Headquarters", html);
        Assert.Contains("https://account.test/device?user_code=WDJB-MJHT", html);
        Assert.DoesNotContain("/Account/Register", html);
        Assert.DoesNotContain("href=\"/login\"", html);
        Assert.Equal(new[] { "/api/auth/hosted/start" }, h.Api.HostedRequests);
        Assert.Equal(0, h.Api.Registrations);
    }

    [Fact]
    public async Task CreateAccountUsesDefaultWithoutNamingAndPreservesEditsOnRetry()
    {
        await using var h = await Harness.Create(configure: api => api.HostedAvailable = true);
        await h.Select("Hosted");
        await h.Call("ContinueFromChoice");
        await h.Call("StartHostedAsync");
        Assert.Equal("My Headquarters", h.Api.StartedName);
        Assert.Contains("/Account/Register", await h.Html());
        await h.Call("CancelHostedAsync");
        h.Set("_installationName", "  Studio  ");
        await h.Call("SignInHostedAsync");
        Assert.Equal("Studio", h.Api.StartedName);
        await h.Call("CancelHostedAsync");
        Assert.Contains(">Studio</strong>", await h.Html());
        Assert.Equal(new[] { "/api/auth/hosted/start", "/api/auth/hosted/cancel", "/api/auth/hosted/start", "/api/auth/hosted/cancel" }, h.Api.HostedRequests);
    }

    [Fact]
    public async Task HostedSetupShowsTheCodeThenFinishesTheAdministratorAfterApproval()
    {
        await using var h = await Harness.Create(configure: api => api.HostedAvailable = true);
        await h.Select("Hosted");
        await h.Call("ContinueFromChoice");
        h.Set("_installationName", "  Studio Mac  ");
        await h.Call("StartHostedAsync");
        var html = await h.Html();
        Assert.Contains("WDJB-MJHT", html);
        Assert.Contains("href=\"https://account.test/device?user_code=WDJB-MJHT\"", html);
        Assert.Contains("target=\"_blank\"", html);
        Assert.Contains("Create a C-Sweet account first", html);
        Assert.Equal("Studio Mac", h.Api.StartedName);
        Assert.Contains("Studio Mac", html);
        await h.Preview("hosted-waiting", "aurora");

        await h.Call("PollHostedOnceAsync");
        Assert.Contains("WDJB-MJHT", await h.Html());

        h.Api.HostedPoll = new HostedSetupStatusResponse("approved", Email: "maya@example.com");
        await h.Call("PollHostedOnceAsync");
        html = await h.Html();
        Assert.Contains("Finish your administrator", html);
        Assert.Contains("maya@example.com", html);
        Assert.DoesNotContain("register-email", html);
        await h.Preview("hosted-approved", "aurora");

        h.Model("DisplayName", "Maya Chen"); h.Model("Password", "TestPass!42"); h.Model("ConfirmPassword", "TestPass!42");
        await h.Call("CompleteHostedAsync");
        Assert.Contains("Save your recovery codes.", await h.Html());
        Assert.Equal(0, h.Api.Registrations);
        Assert.Equal(new[] { "/api/auth/hosted/start", "/api/auth/hosted/poll", "/api/auth/hosted/poll", "/api/auth/hosted/complete" }, h.Api.HostedRequests);
    }

    [Theory]
    [InlineData("denied", "denied on C-Sweet")]
    [InlineData("expired", "code expired")]
    [InlineData("failed", "didn")]
    public async Task EndedHostedAttemptReturnsToTheAccountStepWithTheReason(string status, string expected)
    {
        await using var h = await Harness.Create(configure: api => api.HostedAvailable = true);
        await h.Select("Hosted");
        await h.Call("ContinueFromChoice");
        h.Set("_installationName", "Studio Mac");
        await h.Call("StartHostedAsync");
        h.Api.HostedPoll = new HostedSetupStatusResponse(status, Message: "registration_failed");
        await h.Call("PollHostedOnceAsync");
        var html = System.Net.WebUtility.HtmlDecode(await h.Html());
        Assert.Contains(expected, html);
        Assert.Contains("id=\"hosted-name\"", html);
    }

    [Fact]
    public async Task UnreachableCSweetKeepsTheAccountStepAndPrivateOpen()
    {
        await using var h = await Harness.Create(configure: api => { api.HostedAvailable = true; api.HostedStart = new HostedSetupStatusResponse("unavailable"); });
        await h.Select("Hosted");
        await h.Call("ContinueFromChoice");
        h.Set("_installationName", "Studio Mac");
        await h.Call("StartHostedAsync");
        var html = System.Net.WebUtility.HtmlDecode(await h.Html());
        Assert.Contains("can't be reached", html);
        Assert.Contains("Use a local account instead", html);
    }

    [Fact]
    public async Task CancellingWhileWaitingTellsTheServerAndReturnsToTheAccountStep()
    {
        await using var h = await Harness.Create(configure: api => api.HostedAvailable = true);
        await h.Select("Hosted");
        await h.Call("ContinueFromChoice");
        h.Set("_installationName", "Studio Mac");
        await h.Call("StartHostedAsync");
        await h.Call("CancelHostedAsync");
        Assert.Contains("id=\"hosted-name\"", await h.Html());
        Assert.Equal("/api/auth/hosted/cancel", h.Api.HostedRequests[^1]);
    }

    [Fact]
    public async Task ChoosingPrivateCompletesTheExistingAdministratorFlow()
    {
        await using var h = await Harness.Create(configure: api => api.HostedAvailable = true);
        await h.Select("Private");
        await h.Call("ContinueFromChoice");
        h.Fill();
        await h.Call("RegisterAsync");
        Assert.Equal(1, h.Api.Registrations);
        Assert.Contains("Save your recovery codes.", await h.Html());
    }

    [Fact]
    public async Task ClosedRegistrationFromOptionsShowsSignIn()
    {
        await using var h = await Harness.Create(configure: api => api.RegistrationOpen = false);
        var html = await h.Html();
        Assert.Contains("Already set up.", html);
        Assert.Contains("href=\"/login\"", html);
        Assert.Equal(0, h.Api.Registrations);
    }

    [Fact]
    public async Task UnreadableOptionsFallBackToPrivateSetup()
    {
        await using var h = await Harness.Create(configure: api => api.OptionsFail = true);
        var html = await h.Html();
        Assert.Contains("Create your administrator.", html);
        Assert.DoesNotContain("registration-back", html);
    }

    [Fact]
    public async Task ServerFieldValidationIsDisplayedBesideTheField()
    {
        await using var h = await Harness.Create();
        h.Fill(); h.Api.Result = new(false, "validation", "Review your password.", ValidationErrors:
            new Dictionary<string, string[]> { ["Password"] = ["Password must contain a symbol."] });
        await h.Call("RegisterAsync");
        Assert.Contains("Password must contain a symbol.", await h.Html());
    }

    private sealed class Api : HttpMessageHandler
    {
        public int Registrations, Regenerations;
        public bool Throw, HostedAvailable, OptionsFail, RegistrationOpen = true;
        public List<string> Requests = [];
        public List<string> HostedRequests = [];
        public string? StartedName;
        public HostedSetupStatusResponse HostedStart = new("waiting", "WDJB-MJHT", "https://account.test/device?user_code=WDJB-MJHT",
            "https://account.test/Account/Register?ReturnUrl=%2Fdevice%3Fuser_code%3DWDJB-MJHT", DateTimeOffset.UtcNow.AddMinutes(15), 5, "Studio Mac");
        public HostedSetupStatusResponse? HostedPoll;
        public static AuthActionResponse Success => new(true, null, "Created", RecoveryCodes: Enumerable.Range(0, 10).Select(i => $"DEMO-{i:0000}-1234").ToArray());
        public AuthActionResponse Result = Success;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath == "/api/auth/registration-options")
            {
                Requests.Add(request.RequestUri.AbsolutePath);
                if (OptionsFail) throw new HttpRequestException("Offline");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new RegistrationOptionsResponse(RegistrationOpen, RegistrationOpen && HostedAvailable)) });
            }
            if (request.RequestUri.AbsolutePath.StartsWith("/api/auth/hosted/", StringComparison.Ordinal))
            {
                HostedRequests.Add(request.RequestUri.AbsolutePath);
                if (request.RequestUri.AbsolutePath == "/api/auth/hosted/start")
                {
                    StartedName = System.Text.Json.JsonDocument.Parse(request.Content!.ReadAsStringAsync(token).Result).RootElement.GetProperty("installationName").GetString();
                    HostedStart = HostedStart with { InstallationName = StartedName };
                }
                object body = request.RequestUri.AbsolutePath switch
                {
                    "/api/auth/hosted/start" => HostedStart,
                    "/api/auth/hosted/poll" => HostedPoll ?? HostedStart,
                    "/api/auth/hosted/complete" => Success,
                    _ => new { }
                };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/register")) Registrations++;
            else if (request.RequestUri.AbsolutePath.EndsWith("/regenerate")) Regenerations++;
            else throw new InvalidOperationException("Unexpected request");
            if (Throw) throw new HttpRequestException("Offline");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Regenerations > 0 ? Success : Result) });
        }
    }

    private sealed class Harness : IAsyncDisposable
    {
        public Api Api = new();
        public BrowserJs Js = new();
        public TestNavigation Navigation = new();
        private Register _page = default!;
        private ServiceProvider _services = default!;
        private HtmlRenderer _renderer = default!;
        private Microsoft.AspNetCore.Components.Web.HtmlRendering.HtmlRootComponent _root;
        private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        public static async Task<Harness> Create(string theme = "aurora", Action<Api>? configure = null)
        {
            var h = new Harness();
            configure?.Invoke(h.Api);
            var services = new ServiceCollection().AddLogging();
            services.AddMudServices(); services.AddCSweetLocalization();
            services.AddSingleton<IJSRuntime>(h.Js);
            services.AddSingleton<NavigationManager>(h.Navigation);
            services.AddSingleton(new HttpClient(h.Api) { BaseAddress = new("http://localhost/") });
            services.AddScoped<AuthSessionStore>();
            services.AddScoped<AppearanceState>();
            services.AddScoped<IAuthenticationApiClient, AuthenticationApiClient>();
            h._services = services.BuildServiceProvider();
            await h._services.GetRequiredService<AppearanceState>().SetThemeAsync(theme);
            h._renderer = new(h._services, h._services.GetRequiredService<ILoggerFactory>());
            await h._renderer.Dispatcher.InvokeAsync(async () =>
            {
                RenderFragment body = b => { b.OpenComponent<Register>(0); b.AddComponentReferenceCapture(1, value => h._page = (Register)value); b.CloseComponent(); };
                h._root = await h._renderer.RenderComponentAsync<RegistrationLayout>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Body"] = body }));
            });
            return h;
        }
        public void Fill() { Model("DisplayName", "Avery Morgan"); Model("Email", "avery@example.com"); Model("Password", "TestPass!42"); Model("ConfirmPassword", "TestPass!42"); }
        public void Model(string property, string value) { var model = typeof(Register).GetField("_model", Private)!.GetValue(_page)!; model.GetType().GetProperty(property)!.SetValue(model, value); }
        public void Set(string field, object value) => typeof(Register).GetField(field, Private)!.SetValue(_page, value);
        public Task Refresh() => _renderer.Dispatcher.InvokeAsync(() => typeof(ComponentBase).GetMethod("StateHasChanged", Private)!.Invoke(_page, null));
        public Task Select(string selection) => _renderer.Dispatcher.InvokeAsync(() =>
        {
            var type = typeof(Register).GetNestedType("HostingSelection", BindingFlags.NonPublic)!;
            typeof(Register).GetMethod("Select", Private)!.Invoke(_page, [Enum.Parse(type, selection)]);
            typeof(ComponentBase).GetMethod("StateHasChanged", Private)!.Invoke(_page, null);
        });
        public Task<string> Html() => _renderer.Dispatcher.InvokeAsync(() => _root.ToHtmlString());
        public Task Call(string method) => _renderer.Dispatcher.InvokeAsync(async () =>
        {
            var result = typeof(Register).GetMethod(method, Private)!.Invoke(_page, null);
            if (result is Task task) await task;
            typeof(ComponentBase).GetMethod("StateHasChanged", Private)!.Invoke(_page, null);
        });
        public async Task Preview(string state, string theme)
        {
            if (Environment.GetEnvironmentVariable("CSWEET_REGISTRATION_PREVIEWS") is string directory)
                await File.WriteAllTextAsync(Path.Combine(directory, $"registration-implemented-{state}-{theme}.html"), await Html());
        }
        public async ValueTask DisposeAsync() { await _renderer.DisposeAsync(); await _services.DisposeAsync(); }
    }

    private sealed class TestNavigation : NavigationManager
    {
        public string? Destination;
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/register");
        protected override void NavigateToCore(string uri, bool forceLoad) => Destination = uri;
    }
    private sealed class BrowserJs : IJSRuntime, IJSObjectReference
    {
        public bool FailExport;
        public string? LastExport;
        public object?[]? LastArguments;
        public ValueTask<T> InvokeAsync<T>(string id, object?[]? args) => InvokeAsync<T>(id, CancellationToken.None, args);
        public ValueTask<T> InvokeAsync<T>(string id, CancellationToken token, object?[]? args)
        {
            if (id == "import") return ValueTask.FromResult((T)(object)this);
            if (id is "copyText" or "downloadText" or "printText")
            {
                LastExport = id; LastArguments = args;
                if (FailExport) throw new JSException("Blocked");
                if (id == "printText") return ValueTask.FromResult((T)(object)true);
            }
            return ValueTask.FromResult(default(T)!);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
