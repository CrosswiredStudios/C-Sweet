using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.Core;
using CSweet.UI.Components.Finance;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    private sealed class BooksHandler : HttpMessageHandler
    {
        public readonly List<string> Reads=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get,request.Method);
            var path=request.RequestUri!.AbsolutePath;
            Reads.Add(path);
            var book=new BookView(Guid.NewGuid(),"USD",new(2026,12,12),new());
            book.Data.Postings.Add(new("r",book.Today,"Cash",-42,"Walk-in purchase",null,false,false,"CSV"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content=path.EndsWith("/USD")?JsonContent.Create(book):JsonContent.Create(Array.Empty<string>())});
        }
    }

    [Fact]
    public async Task FinanceBooksShowReviewTasksWithoutSendingOrPosting()
    {
        var handler=new BooksHandler();
        var registrations=new ServiceCollection().AddLogging();
        registrations.AddSingleton<IJSRuntime,NoJavaScript>();
        registrations.AddSingleton(new HttpClient(handler){BaseAddress=new Uri("https://localhost/")});
        await using var services=registrations.BuildServiceProvider();
        await using var renderer=new HtmlRenderer(services,services.GetRequiredService<ILoggerFactory>());
        var html=await renderer.Dispatcher.InvokeAsync(async ()=>
            (await renderer.RenderComponentAsync<FinanceBooksPanel>(ParameterView.FromDictionary(
                new Dictionary<string,object?>{{"Scope","personal"},{"Root","api/finance"},{"Directory",new FinanceDirectory(Guid.NewGuid(),false,[])}}))).ToHtmlString());
        Assert.Contains("Walk-in purchase",html);
        Assert.Contains("Tax center",html);
        Assert.Contains("Stage CSV",html);
        Assert.Equal(3,handler.Reads.Count);
        Assert.Contains("/api/finance/personal/books/USD",handler.Reads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FinanceWorkspaceOpensWithOnlyAuthorizedSourcesAndNeverSendsAMessageOnLoad(bool business)
    {
        var org = Guid.NewGuid();
        var handler = new FinanceHandler(org, business);
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddMudServices();
        registrations.AddCSweetApiClients();
        registrations.AddSingleton<IJSRuntime, NoJavaScript>();
        registrations.AddSingleton<NavigationManager, Navigation>();
        registrations.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") });
        await using var services = registrations.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        string html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<FinanceDesk>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(FinanceDesk.OrganizationId)] = org }));
            return component.ToHtmlString();
        });
        Assert.Contains("Needs your attention", html);
        Assert.Contains("Transactions", html);
        Assert.Contains("Monthly", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("USD", html);
        Assert.Contains("Cash briefing", html);
        Assert.Contains("Send to", html);
        Assert.DoesNotContain("LEAK", html);
        Assert.Contains(business ? "Recent reports" : "Personal", html);
        Assert.Equal(business, html.Contains("Company records"));
        Assert.Equal(business ? 3 : 2, handler.Requests.Count);
        Assert.DoesNotContain(handler.Requests, path => path.Contains("communications"));
        Assert.Equal(business, handler.Requests.Any(path => path.EndsWith("/documents")));
        Assert.Contains(handler.Requests, path => path.EndsWith(business ? "/business/activity" : "/personal/activity"));
    }

    private sealed class FinanceHandler(Guid org, bool business) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        private readonly Guid agent = Guid.NewGuid();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string path = request.RequestUri!.AbsolutePath;
            Requests.Add(path);
            Assert.StartsWith($"/api/organizations/{org}/", path);
            object body;
            if (path.EndsWith("/directory"))
                body = new FinanceDirectory(Guid.NewGuid(), business,
                    [new(agent, business ? "Priya" : "Reviewer A", business ? "CFO" : "Tax preparation", Guid.NewGuid()),
                    new(Guid.NewGuid(), "Reviewer B", "Tax preparation", Guid.NewGuid())]);
            else if (path.EndsWith("/activity"))
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                var end = new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
                body = new FinanceWorkspace(Guid.NewGuid(), "Connected", end.AddDays(-89), end, false, business ? null : 2026,
                    business ? agent : null, business ? null : agent, [new("key", "Checking", "USD", 18520, end, true, false)],
                    "USD", "2026-12", ["2026-12"], true, [],
                    new(18, 8932, 7652, 0, 0, 8700, 1500, 3, 1, 2, 4, 18520, 9000, 20500, null, null, [], []),
                    18, [new(new string('A', 64), "key", "LEAK", end, -15, "LEAK", false, false, new("Other", false, "LEAK"), null, null)]);
            }
            else if (path.EndsWith("/documents")) body = Array.Empty<ArtifactDocumentSummary>();
            else throw new InvalidOperationException("Unexpected request");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
        }
    }
}
