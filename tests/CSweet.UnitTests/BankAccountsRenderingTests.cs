using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.Core;
using CSweet.UI.Components;
using CSweet.UI.Localization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PersonalSetupSeparatesStatementsAndCredentialsFromReviewerGrants(bool connected)
    {
        var org = Guid.NewGuid();
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddMudServices();
        registrations.AddCSweetLocalization();
        registrations.AddSingleton<IJSRuntime, NoJavaScript>();
        registrations.AddSingleton<NavigationManager, Navigation>();
        registrations.AddSingleton(new HttpClient(new PersonalHandler(org, connected)) { BaseAddress = new Uri("https://localhost") });
        await using var services = registrations.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<CSweet.UI.Pages.PersonalBankAccounts>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["BusinessId"] = org }));
            return component.ToHtmlString();
        });
        Assert.Contains("separate from company accounts", html);
        if (connected)
        {
            Assert.Contains("Checking", html);
            Assert.Contains("Reviewer A", html);
            Assert.Contains("Revoke all access", html);
            Assert.DoesNotContain("password", html);
            Assert.DoesNotContain("Import and replace", html);
        }
        else
        {
            Assert.Contains("type=\"password\"", html);
            Assert.Contains("Date,Account,Currency,Amount,Description,Reference", html);
            Assert.DoesNotContain("Save read-only access", html);
        }
    }

    private sealed class PersonalHandler(Guid org, bool connected) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"/api/core/organizations/{org}/inference-budgets/bank/personal", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new PersonalBankSettings(connected ? Guid.NewGuid() : Guid.Empty,
                    connected ? "Connected" : "Disconnected", null, 2026, [new("key", "Checking", "USD", false, null)],
                    [new(Guid.NewGuid(), "Reviewer A")], null, 0, connected))
            });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BankSetupSeparatesSecretEntryFromAccountGrants(bool connected)
    {
        var org = Guid.NewGuid();
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddMudServices();
        registrations.AddCSweetLocalization();
        registrations.AddSingleton<IJSRuntime, NoJavaScript>();
        registrations.AddSingleton<NavigationManager, Navigation>();
        registrations.AddSingleton(new HttpClient(new Handler(org, connected)) { BaseAddress = new Uri("https://localhost") });
        await using var services = registrations.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        string html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<BankAccountsPanel>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(BankAccountsPanel.OrganizationId)] = org }));
            return component.ToHtmlString();
        });
        if (connected)
        {
            Assert.Contains("Operating", html);
            Assert.Contains("Share selected with Priya", html);
            Assert.Contains("Alert below", html);
            Assert.Contains("CSV", html);
            Assert.Contains("Confirm disconnect", html);
            Assert.DoesNotContain("password", html);
        }
        else
        {
            Assert.Contains("type=\"password\"", html);
            Assert.Contains("Connect SimpleFIN", html);
            Assert.DoesNotContain("CSV", html);
        }
    }

    private sealed class Handler(Guid org, bool connected) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal($"/api/core/organizations/{org:D}/inference-budgets/bank", request.RequestUri!.AbsolutePath);
            var result = new BankSettings(connected ? Guid.NewGuid() : Guid.Empty, connected ? "Connected" : "Disconnected",
                null, null, Guid.NewGuid(), "Priya", connected ? [new("0123456789", "Operating", "USD", true, 50)] : []);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) });
        }
    }
    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("https://localhost/", "https://localhost/");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => ValueTask.FromResult(default(T)!);
    }
}
