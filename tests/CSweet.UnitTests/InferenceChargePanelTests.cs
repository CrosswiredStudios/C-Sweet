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

public sealed class InferenceChargePanelTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FinanceSeesPhysicalAttemptAndFrozenRateWithRoleSpecificActions(bool ceo)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices(); services.AddCSweetLocalization(); services.AddSingleton<IJSRuntime, NoJavaScript>();
        var now = DateTimeOffset.UtcNow;
        var rate = Guid.NewGuid();
        var pending = new ChargeCorrectionView(Guid.NewGuid(), .2m, "Invoice <87>", "Pending", Guid.NewGuid(), now, null, null, null);
        var hold = new InferenceHold(Guid.NewGuid(), Guid.NewGuid(), 2, "DeepSeek", "flash", "Priya", "Atlas", "Produce report",
            Guid.NewGuid(), 1, null, now, "The provider’s final usage is missing.", true, null, null, rate, null, null,
            pending, 100000, 50000, null, null, new(1, 2, null, false, now), "{}");
        var api = new HoldsApi(new([hold, hold with { Id = Guid.NewGuid(), Pending = null }], false));
        services.AddSingleton(new HttpClient(api) { BaseAddress = new Uri("https://headquarters.test/") });
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<InferenceChargeReviewPanel>(
            ParameterView.FromDictionary(new Dictionary<string, object?> {
                [nameof(InferenceChargeReviewPanel.OrganizationId)] = Guid.NewGuid(), [nameof(InferenceChargeReviewPanel.CanPropose)] = !ceo,
                [nameof(InferenceChargeReviewPanel.CanDecide)] = ceo }))).ToHtmlString());
        Assert.Contains("DeepSeek", html); Assert.Contains("Produce report", html); Assert.Contains("Priya", html);
        Assert.Contains("Atlas", html); Assert.Contains(rate.ToString(), html); Assert.Contains("$2.00 output", html);
        Assert.Contains("Invoice &lt;87&gt;", html); Assert.Contains("100000 input tokens", html);
        Assert.Equal(ceo, html.Contains("Approve charge", StringComparison.Ordinal));
        Assert.Equal(!ceo, html.Contains("Propose a correction", StringComparison.Ordinal));
        Assert.Equal(1, api.Reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstSpendPanelUsesOnlyPresentQueryFilters(bool taskSelected)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices(); services.AddCSweetLocalization(); services.AddSingleton<IJSRuntime, NoJavaScript>();
        var org = Guid.NewGuid();
        Guid? task = taskSelected ? Guid.NewGuid() : null;
        services.AddSingleton(new HttpClient(new RequestsApi(org, task)) { BaseAddress = new Uri("https://headquarters.test/") });
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<InferenceFirstSpendPanel>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["OrganizationId"] = org, ["TaskId"] = task, ["CanDecide"] = true }))).ToHtmlString());
        Assert.Contains("Review one request", html);
        Assert.Contains("Launch brief", html);
    }

    private sealed class RequestsApi(Guid org, Guid? task) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal($"/api/core/organizations/{org}/inference-budgets/requests?offset=0" + (task.HasValue ? $"&task={task:D}" : ""), request.RequestUri!.PathAndQuery);
            var card = new SpendingRequest(Guid.NewGuid(), Guid.NewGuid(), task, "Launch brief", "Daniel", "Account", "Model", new("Studio",0,0,0,false),
                null, null, 2m, null, DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(20), "quote", []) { CanFundOnce = true };
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(new SpendingRequestPage([card], false)) });
        }
    }

    private sealed class HoldsApi(InferenceHoldPage page) : HttpMessageHandler
    {
        public int Reads { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.EndsWith("/holds", request.RequestUri!.AbsolutePath);
            Assert.Contains("allPeriods=True", request.RequestUri.Query);
            Reads++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(page) });
        }
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string name, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string name, CancellationToken ct, object?[]? args) => ValueTask.FromResult(default(T)!);
    }
}
