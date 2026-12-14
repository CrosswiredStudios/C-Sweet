using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.Marketing;
using CSweet.UI.Pages;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CSweet.UnitTests;

public sealed class MarketingStudioRenderingTests
{
    [Theory]
    [InlineData("Overview","New customers")]
    [InlineData("Campaigns","Open plan")]
    [InlineData("Campaign","Campaign lead")]
    [InlineData("Content","Send to review")]
    [InlineData("Review","Review for publishing")]
    [InlineData("Calendar","All campaigns")]
    [InlineData("Media","Creative library")]
    [InlineData("Research","Research and experiments")]
    [InlineData("Inbox","Community inbox")]
    [InlineData("Results","Customer results")]
    [InlineData("Brand","Brand kit")]
    [InlineData("Controls","Studio permissions")]
    public async Task StudioOpensWithoutCreatingChatOrTakingPublicAction(string view,string expected)
    {
        var org=Guid.NewGuid();
        var campaign=new Campaign { Id=Guid.NewGuid(),Name="Opening <special>",Goal="First bookings",Customers=12 };
        var agent=new MarketingAgent(Guid.NewGuid(),Guid.NewGuid(),"Robin","Campaign partner",["marketing"],false,[],[]);
        var content=new CampaignPost { Id=Guid.NewGuid(),CampaignId=campaign.Id,Stage="Review",Due=DateTimeOffset.UtcNow,
            Caption="Opening <script> tomorrow",Account=new("account","v1","mastodon","123","Café") };
        var snap=new MarketingSnapshot(1,"UTC",null,"Local café",new() { Campaigns=[campaign],Posts=[content] },[agent],[],[]) { MemberId = Guid.NewGuid() };
        var transport=new ReadOnlyStudio(org,snap);
        var html=await Render(org,view,transport);
        Assert.Contains("Opening &lt;special&gt;",html);
        Assert.Contains("Open private chat",html);
        Assert.Contains("context-chat",html);
        Assert.Contains("person-portrait",html);
        Assert.Contains("Campaign partner",html);
        Assert.Contains("aurora-page business-workspace studio",html);
        Assert.Contains("class=\"studio-nav\"",html);
        Assert.Contains("aria-controls=\"marketing-chat\"",html);
        if (view == "Overview") Assert.DoesNotContain("Working campaign",html);
        if (view == "Controls") Assert.Contains("Pause all campaigns",html);
        if (view == "Media") Assert.Contains("workspace chat-open",html);
        else Assert.Contains("id=\"marketing-chat\" hidden",html);
        if (view is "Content" or "Review" or "Media")
        {
            Assert.Contains("Content tools",html);
            Assert.Contains("Shorten caption",html);
        }
        if (view == "Overview")
        {
            Assert.Contains("Needs review",html);
            Assert.Contains("marketing-coast.webp",html);
        }
        Assert.Contains(expected,html);
        Assert.DoesNotContain("<script>",html);
        Assert.Equal(1,transport.Reads);
        Assert.Equal(2,transport.PortraitReads);
        Assert.Empty(transport.Unexpected);
    }

    [Fact]
    public async Task FirstVisitShowsGoalPlannerWithoutInventingAMarketingTeammate()
    {
        var org=Guid.NewGuid();
        var unrelated = new MarketingAgent(Guid.NewGuid(), Guid.NewGuid(), "Robin","Game engineer",["build"],false,[],[]);
        var snap=new MarketingSnapshot(1,"UTC",null,"Local café",new(),[unrelated],[],[]) { MemberId=Guid.NewGuid() };
        var transport=new ReadOnlyStudio(org,snap);
        var html=await Render(org,"Overview",transport);
        Assert.Contains("Your first campaign",html);
        Assert.Contains("marketing-flight.webp",html);
        Assert.Contains("Create draft",html);
        Assert.Contains("Find a specialist",html);
        Assert.Contains("Choose a teammate",html);
        Assert.DoesNotContain("Send to Robin",html);
        Assert.DoesNotContain("Working campaign",html);
        Assert.DoesNotContain("class=\"metrics\"",html);
        Assert.Empty(transport.Unexpected);
    }

    private static async Task<string> Render(Guid org, string view, ReadOnlyStudio transport)
    {
        var services=new ServiceCollection().AddLogging();
        services.AddSingleton<NavigationManager>(new Navigation(org,view));
        services.AddSupplyValueFromQueryProvider();
        services.AddSingleton(new HttpClient(transport) { BaseAddress=new Uri("https://localhost/") });
        services.AddCSweetApiClients();
        await using var root=services.BuildServiceProvider();
        await using var renderer=new HtmlRenderer(root,root.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async()=>
        {
            var page=await renderer.RenderComponentAsync<MarketingStudio>(ParameterView.FromDictionary(
                new Dictionary<string,object?> { [nameof(MarketingStudio.OrganizationId)]=org }));
            return page.ToHtmlString();
        });
    }

    private sealed class Navigation:NavigationManager
    {
        public Navigation(Guid org,string view)=>Initialize("https://localhost/",$"https://localhost/organizations/{org}/marketing?view={view}");
    }

    private sealed class ReadOnlyStudio(Guid org,MarketingSnapshot snapshot):HttpMessageHandler
    {
        public int Reads { get; private set; }
        public int PortraitReads { get; private set; }
        public List<string> Unexpected { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && (path == $"/api/core/organizations/{org}/users" || path == "/api/agents/installations"))
            {
                PortraitReads++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<object>()) });
            }
            if (request.Method != HttpMethod.Get || path != $"/api/core/organizations/{org}/marketing")
                Unexpected.Add($"{request.Method} {path}");
            Assert.Equal(HttpMethod.Get,request.Method);
            Assert.Equal($"/api/core/organizations/{org}/marketing",request.RequestUri!.AbsolutePath);
            Reads++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content=JsonContent.Create(snapshot)});
        }
    }
}
