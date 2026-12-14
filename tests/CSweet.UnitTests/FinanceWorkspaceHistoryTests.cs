using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;
using CSweet.UI.Components.Finance;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    private sealed class HistoryHandler(Guid org, string first, string next) : DelegatingHandler(new FinanceHandler(org, true))
    {
        private readonly Guid _member = Guid.NewGuid(), _agent = Guid.NewGuid(), _chat = Guid.NewGuid();
        private readonly Guid _first = Guid.NewGuid(), _second = Guid.NewGuid();
        public bool Perspective, Group, Deny;
        public int Reads;
        public List<string> Visits { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/documents") && request.RequestUri.Query == "?includeArchived=true")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                var stamp = DateTimeOffset.UtcNow;
                ArtifactDocumentSummary report = new(Guid.NewGuid(), org, "Saved partnership ledger", "Report",
                    "Accepted", null, null, Guid.NewGuid(), null, Guid.NewGuid(), 3, "Finance", false, null, stamp, stamp, stamp);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new[] { report, report with { OrganizationId = Guid.NewGuid(), Title = "Other workspace" } })
                });
            }
            if (!path.EndsWith("/directory") && !path.Contains("/communications/") && !path.Contains("/books/"))
                return base.SendAsync(request, token);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.StartsWith($"/api/organizations/{org}/", path);
            Visits.Add(path);
            object body;
            if (path.EndsWith("/directory"))
                body = new FinanceDirectory(_member, true, [new(_agent, "Preparer", "Tax preparation", Guid.NewGuid())]);
            else if (path.EndsWith("/hub"))
                body = new CommunicationHubResponse(_member, Perspective ? Guid.NewGuid() : _member, Perspective, false,
                    [new(_chat, "Private", null, !Group, true, true, false, DateTimeOffset.UtcNow,
                        [new(_member,"Owner","Human","Member"), new(_agent,"Preparer","Agent","Member")], null, null, 0)], [], []);
            else if (path.EndsWith("/books/USD"))
                body = new BookView(Guid.NewGuid(), "USD", new(2026,12,12), new BookData { FilingHistory = [
                    new(Guid.NewGuid(), new(2026,3,1), new(2025,"US",FilingLog.Submitted)),
                    new(Guid.NewGuid(), new(2026,3,2), new(2025,"US",FilingLog.Rejected)),
                    new(Guid.NewGuid(), new(2026,3,3), new(2025,"CA",FilingLog.Accepted) { Entity = "north" }),
                    new(Guid.NewGuid(), new(2026,3,4), new(2024,"CA",FilingLog.Accepted))] });
            else
            {
                Assert.EndsWith($"/hub/chats/{_chat}/messages", path);
                Reads++;
                if (Deny) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                CommunicationHubMessageResponse Row(Guid id, long seq, string text) =>
                    new(id,seq,_chat,_agent,"Preparer","Agent",text,new(2026,4,2,10,(int)seq,0,TimeSpan.Zero));
                body = new[] {
                    Row(_first,1,first), Row(_second,2,next), Row(_second,2,next),
                    Row(Guid.NewGuid(),3,next) with { SenderOrganizationUserId = _member, SenderEmployeeType = "Human" },
                    Row(Guid.NewGuid(),4,next) with { ChatId = Guid.NewGuid() },
                    Row(Guid.NewGuid(),5,next) with { SenderOrganizationUserId = Guid.NewGuid() },
                    Row(Guid.NewGuid(),6,"# Filing review · business 2025 east\\nSeparate company"),
                    Row(Guid.NewGuid(),7,"## personal 2024 · preparation draft · USD\\nPrior year"),
                    Row(Guid.NewGuid(),8,"# Filing review · personal 2025 extra\\nWrong case"),
                    Row(Guid.NewGuid(),9,"# Tax interview · personal 2025\\nConfirm a wage proposal") };
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
        }
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public async Task FinanceWorkspaceReopensPrivateReturnHistoryAndSeparatesRecordedFilings()
    {
        var org = Guid.NewGuid();
        var latest = OfficialReply("qbi");
        var earlier = OfficialReply("household").Replace("2025 revision 6", "2025 revision 3");
        var handler = new HistoryHandler(org, earlier, latest);
        var download = new PacketDownload();
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddCSweetApiClients();
        services.AddSingleton<IJSRuntime>(download);
        services.AddSingleton<NavigationManager, Navigation>();
        services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") });
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new ChatEvents(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            int desk = await renderer.OpenDesk(org);
            await renderer.Click(desk, "Documents");
            var files = renderer.Child<FinanceFiles>(desk);
            Assert.Empty(files.Instance.Documents);
            await renderer.Click(files.Id, "Include archived");
            Assert.Equal("Accepted", Assert.Single(files.Instance.Documents).Status);
            Assert.True(renderer.Shows(files.Id, "Saved partnership ledger"));
            Assert.False(renderer.Shows(files.Id, "Other workspace"));
            await renderer.Click(files.Id, "Hide archived");
            Assert.Empty(files.Instance.Documents);
            await renderer.Click(desk, "Personal");
            Assert.False(renderer.HasChild<FinanceFiles>(desk));
            await renderer.Click(desk, "Tax prep");
            await renderer.Select(desk, 0, "2025");
            int panel = renderer.Child<FinanceTaxHistory>(desk).Id;
            Assert.DoesNotContain(handler.Visits, path => path.Contains("/communications/"));
            await renderer.Click(panel, "View history");
            Assert.True(renderer.Shows(panel, "Rejected"));
            Assert.False(renderer.Shows(panel, "Accepted"));
            Assert.True(renderer.Shows(panel, "Text only"));
            await renderer.Click(panel, "View copy");
            Assert.True(renderer.Shows(panel, latest));
            await renderer.Click(panel, "Download text");
            Assert.Equal(latest, Assert.Single(download.Downloads).Content);
            await renderer.Click(panel, "Recreate draft ZIP");
            Assert.Single(download.FormDownloads);
            Assert.Empty(download.OfficialDownloads);
            await renderer.Select(desk, 0, "2026");
            panel = renderer.Child<FinanceTaxHistory>(desk).Id;
            Assert.False(renderer.Shows(panel, latest));
            await renderer.Click(panel, "View history");
            Assert.False(renderer.Shows(panel, "Review draft"));
            await renderer.Select(desk, 0, "2025");
            panel = renderer.Child<FinanceTaxHistory>(desk).Id;
            await renderer.Click(panel, "View history");
            await renderer.Click(panel, "View copy");
            Assert.True(renderer.Shows(panel, latest));
            handler.Deny = true;
            await renderer.Click(panel, "Refresh history");
            Assert.False(renderer.Shows(panel, latest));
            Assert.False(renderer.Shows(panel, "Review draft"));
            Assert.Equal(4, handler.Reads);
        });
    }

    [Theory]
    [InlineData(false, false, 2)]
    [InlineData(false, true, 0)]
    [InlineData(true, false, 0)]
    [Trait("Category", "AgentHarness")]
    public async Task FinanceWorkspaceHistoryRequiresTheOwnersPrivateDirectChat(bool perspective, bool group, int expected)
    {
        var org = Guid.NewGuid();
        var reply = OfficialReply("north");
        var handler = new HistoryHandler(org, reply, reply) { Perspective = perspective, Group = group };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://localhost") };
        var directory = await http.GetFromJsonAsync<FinanceDirectory>($"api/organizations/{org}/finance/directory");
        var scope = new TaxCaseHistory(org, directory!.MemberId, directory.Agents.Single().Id, false, 2025, "north");
        if (perspective) await Assert.ThrowsAsync<InvalidDataException>(() => scope.ReadAsync(http, default));
        else
        {
            var history = await scope.ReadAsync(http, default);
            Assert.Equal(expected, history.Length);
            Assert.Equal(expected, history.Select(x => x.Id).Distinct().Count());
            if (!group)
            {
                Assert.Equal(new long[] { 2, 1 }, history.Select(x => x.Sequence));
                Assert.Empty(await (scope with { Alias = "south" }).ReadAsync(http, default));
                Assert.Equal(FilingLog.Accepted, Assert.Single(await scope.FilingsAsync(http, default)).Report.Outcome);
            }
        }
        if (expected == 0) Assert.Equal(0, handler.Reads);
    }
}
