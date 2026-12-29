using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;
using CSweet.Contracts.Realtime;
using CSweet.UI.Components.Projects;
using CSweet.UI.Pages;
using CSweet.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CSweet.UnitTests;

public sealed partial class ProjectsWorkspaceTests
{
    [Fact]
    public async Task ManagerUpdateRefreshRetainsPreviousSentenceThenLinksToCompletedReply()
    {
        var org = Guid.NewGuid();
        var manager = Guid.NewGuid();
        var chat = Guid.NewGuid();
        var message = Guid.NewGuid();
        var project = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var api = new StatusApi(org, new ProjectPortfolioItem(project, "Harbor", "", "Active", "Testing", null, null,
            manager, null, null, null, 1, now, 0, 0, 0, 0, 0, null)
        {
            AccountableManagerName = "Sam",
            StatusChat = new(null, null, false, false, null),
            LatestLeadUpdate = new(new(project, "Testing started. Extra detail stays on Overview."), manager, "Sam", now.AddDays(-1))
        });
        await using var provider = ProjectServices(api);
        await using var renderer = new ProjectRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.Mount<Projects>(new() { ["OrganizationId"] = org });
            Assert.Contains("Testing started.", renderer.Html());
            Assert.DoesNotContain("Extra detail", renderer.Html());
            await renderer.Click("aria-label", "Request a manager update · Harbor");
            Assert.Equal(1, api.Posts);
            Assert.Contains("Testing started.", renderer.Html());
            Assert.Contains("Getting an update", renderer.Html());
            Assert.Contains("disabled", renderer.Html());
            api.Project = api.Project with
            {
                StatusChat = new(chat, message, false, false, now.AddMinutes(1)),
                LatestLeadUpdate = new(new(project, "Testing passed."), manager, "Sam", now)
            };
            var realtime = provider.GetRequiredService<AppRealtimeState>();
            void Notify(Guid tenant) => typeof(AppRealtimeState).GetMethod("Receive", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(realtime, [new AppRealtimeEventEnvelope(Guid.NewGuid(), 1, CommunicationEvents.ProjectStatusUpdated,
                    tenant, "status", now, JsonSerializer.SerializeToElement(new { }))]);
            Notify(Guid.NewGuid());
            Assert.DoesNotContain("Testing passed.", renderer.Html());
            Notify(org);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!renderer.Html().Contains("Testing passed.")) await Task.Delay(10, timeout.Token);
            var html = WebUtility.HtmlDecode(renderer.Html());
            Assert.DoesNotContain("Getting an update", html);
            Assert.DoesNotContain("Testing started.", html);
            Assert.Contains($"communications/{chat}?message={message}", html);
            Assert.Contains(now.ToString("O"), html);
            Assert.Contains("Request another update after", html);
            Assert.Contains("disabled", html);
            Assert.Equal(1, api.Posts);
        });
    }

    private sealed class StatusApi(Guid org, ProjectPortfolioItem project) : HttpMessageHandler
    {
        public ProjectPortfolioItem Project { get; set; } = project;
        public int Posts { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var root = $"/api/core/organizations/{org}/workstreams";
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal($"{root}/{Project.Id}/status-requests", request.RequestUri!.AbsolutePath);
                var input = await request.Content!.ReadFromJsonAsync<RequestProjectStatus>(token);
                Assert.Equal(Project.AccountableManagerOrganizationUserId, input!.ManagerId);
                Assert.NotEqual(Guid.Empty, input.RequestId);
                Posts++;
                Project = Project with { StatusChat = new(Guid.NewGuid(), null, true, false, DateTimeOffset.UtcNow.AddMinutes(1)) };
                return new(HttpStatusCode.Accepted);
            }
            Assert.Equal($"{root}/inspection", request.RequestUri!.AbsolutePath);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new ProjectPortfolioResponse(DateTimeOffset.UtcNow, 1, 1, [Project])) };
        }
    }
}
