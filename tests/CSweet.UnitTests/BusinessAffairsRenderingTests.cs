using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.BusinessAffairs;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;
using CSweet.UI.Components.BusinessAffairs;
using CSweet.UI.Localization;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed class BusinessAffairsRenderingTests
{
    private readonly Guid org = Guid.NewGuid(), actor = Guid.NewGuid(), manager = Guid.NewGuid();
    private AffairsWorkspace Sample() => new(org, actor, 2, new AffairsCompany { Name = "Example", State = "CA", Structure = "llc" },
        "Issued", "6789", [new() { Topic = "formation", Title = "Owner label", Due = new DateOnly(2030, 12, 10), Notes = "private note" }],
        [], [], [new(manager, "Business partner", true)]);

    private static ServiceProvider Services(HttpMessageHandler handler)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddCSweetLocalization();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, Navigation>();
        services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://localhost/") });
        services.AddSingleton<AppRealtimeState>();
        services.AddSingleton<IChatTurnApiClient, ChatTurnApiClient>();
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("overview","Company overview")]
    [InlineData("company","Registered name")]
    [InlineData("ein","Employer identification number")]
    [InlineData("filings","Prepare formation packet")]
    [InlineData("ip","Add IP record")]
    [InlineData("dates","Set alert for")]
    [InlineData("documents","Store original")]
    public async Task AllPagesKeepHelpInContextWithoutSendingAnything(string section, string expected)
    {
        var handler = new Transport(Sample());
        await using var services = Services(handler);
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.RenderComponentAsync<CSweet.UI.Pages.BusinessAffairs>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["OrganizationId"] = org, ["Section"] = section }));
            return WebUtility.HtmlDecode(page.ToHtmlString());
        });
        Assert.Contains(expected, html);
        Assert.Contains("Ask a general question", html);
        Assert.Contains("Business partner", html);
        Assert.DoesNotContain("12-3456789", html);
        if (section is "ein" or "overview") Assert.Contains("••-•••6789", html);
        Assert.Empty(handler.Sends);
        Assert.Equal(0, handler.Created);
    }

    [Theory]
    [InlineData("documents", "Removal blocked", "Store original")]
    [InlineData("ein", "You can track status now", "Replace EIN")]
    [InlineData("filings", "Follow-up", "Prepare follow-up packet")]
    [InlineData("dates", "Confirm the date source", "Set alert for")]
    [InlineData("overview", "Review this document", "private.pdf")]
    public async Task RestrictedStorageAndUnverifiedEstimatesOnlyOfferSupportedActions(string section, string expected, string excluded)
    {
        var saved = Sample();
        var data = saved with
        {
            Records = [saved.Records[0] with { Topic = "follow-up", Source = "planning estimate" }],
            Documents = [new(Guid.NewGuid(), "private.pdf", "company", null, 16, DateTimeOffset.UtcNow, Keep: true)],
            Protection = new(false, false, false, false, 2),
            Alerts = [new("Review this document", "documents")]
        };
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.RenderComponentAsync<CSweet.UI.Pages.BusinessAffairs>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["OrganizationId"] = org, ["Section"] = section }));
            return WebUtility.HtmlDecode(page.ToHtmlString());
        });
        Assert.Contains(expected, html);
        Assert.DoesNotContain(excluded, html);
        Assert.Empty(handler.Sends);
        Assert.Equal(0, handler.Created);
    }

    [Fact]
    public async Task UnstaffedWorkspaceLinksToManagerWithoutOpeningAConversation()
    {
        var data = Sample() with { Assistants = [] };
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.RenderComponentAsync<AffairsAssistantPanel>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["Workspace"] = data }));
            return panel.ToHtmlString();
        });
        Assert.Contains($"/organizations/{org}/employees/marketplace?role=chief-business-affairs-officer", html);
        Assert.DoesNotContain("Ask a general question", html);
        Assert.Empty(handler.Sends);
        Assert.Equal(0, handler.Created);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PanelCreatesOrReusesPrivateChatAndRequiresExplicitReviewConfirmation(bool existing)
    {
        var data = Sample();
        var handler = new Transport(data) { Existing = existing };
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.Mount(data);
            await renderer.Click(panel, "Prepare formation packet");
            var sent = Assert.Single(handler.Sends);
            Assert.Equal(AffairsConversation.Prepare(data.Records[0], data.Company), sent.Content);
            Assert.DoesNotContain("Owner label", sent.Content);
            renderer.AssertReply(panel);
            await renderer.Click(panel, "Request specialist review");
            Assert.Single(handler.Sends);
            await renderer.Click(panel, "Confirm");
            Assert.Equal("share 0123456789ab", handler.Sends.Last().Content);
            Assert.Equal(2, handler.Sends.Select(x => x.IdempotencyKey).Distinct().Count());
            Assert.Equal(existing ? 0 : 1, handler.Created);
        });
    }

    [Fact]
    public async Task ConfirmEachStepFromReviewToDraftWithoutLeavingThePage()
    {
        var data = Sample();
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.Mount(data);
            await renderer.Click(panel, "Prepare formation packet");
            await renderer.Click(panel, "Request specialist review");
            await renderer.Click(panel, "Cancel");
            Assert.Single(handler.Sends);
            foreach (var (label, expected) in new[]
            {
                ("Request specialist review", "share 0123456789ab"),
                ("Check official source", "research 123456789abc"),
                ("Get filing steps", "guide 23456789abcd"),
                ("Create company draft", "document 3456789abcde")
            })
            {
                var sent = handler.Sends.Count;
                await renderer.Click(panel, label);
                Assert.Equal(sent, handler.Sends.Count);
                await renderer.Click(panel, "Confirm");
                Assert.Equal(sent + 1, handler.Sends.Count);
                Assert.Equal(expected, handler.Sends.Last().Content);
            }
            renderer.AssertHidden(panel, "Create company draft", "Confirm");
            renderer.AssertReply(panel, "Draft saved");
            Assert.Equal(1, handler.Created);
        });
    }

    [Theory]
    [InlineData("Accepted", "Share acceptance", "accepted", "Share return")]
    [InlineData("Returned", "Share return", "returned", "Share acceptance")]
    public async Task FilingStatusRequiresASavedOutcomeAndSeparateConfirmation(string stage, string label, string command, string excluded)
    {
        var data = Sample();
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.Mount(data);
            await renderer.Click(panel, "Prepare formation packet");
            foreach (var step in new[] { "Request specialist review", "Check official source", "Get filing steps" })
            {
                await renderer.Click(panel, step);
                await renderer.Click(panel, "Confirm");
            }
            renderer.AssertHidden(panel, "Share submission", label, excluded);
            var submitted = data.Records[0] with { Stage = "Submitted" };
            var view = data with { Revision = 3, Records = [submitted] };
            await renderer.Select(panel, view, submitted);
            await renderer.Click(panel, "Share submission");
            Assert.Equal(4, handler.Sends.Count);
            await renderer.Click(panel, "Confirm");
            Assert.Equal("sent 3456789abcde", handler.Sends.Last().Content);
            renderer.AssertHidden(panel, label, excluded);
            var outcome = submitted with { Stage = stage };
            var saved = view with { Revision = 4, Records = [outcome] };
            await renderer.Select(panel, saved, outcome);
            renderer.AssertHidden(panel, excluded);
            await renderer.Click(panel, label);
            await renderer.Select(panel, saved, null, "ein");
            renderer.AssertHidden(panel, "Confirm", label, excluded);
            Assert.Equal(5, handler.Sends.Count);
            await renderer.Select(panel, saved, outcome);
            await renderer.Click(panel, label);
            await renderer.Click(panel, "Confirm");
            Assert.Equal(6, handler.Sends.Count);
            Assert.Equal(command + " 456789abcdef", handler.Sends.Last().Content);
            renderer.AssertHidden(panel, label, excluded, "Confirm");
        });
    }

    [Theory]
    [InlineData("Prepare for the IRS", "ein prepare")]
    [InlineData("Find an existing EIN", "ein recover")]
    [InlineData("Other application options", "ein alternatives")]
    public async Task EinShortcutsSendOnlyTheChosenGuide(string label, string expected)
    {
        var data = Sample();
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.Mount(data, "ein");
            await renderer.Click(panel, label);
            Assert.Equal(expected, Assert.Single(handler.Sends).Content);
            renderer.AssertReply(panel, "IRS guide");
        });
    }

    [Fact]
    public async Task SwitchingRecordsDropsConfirmationAndHidesAnotherPacketsActions()
    {
        var data = Sample();
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.Mount(data);
            await renderer.Click(panel, "Prepare formation packet");
            await renderer.Click(panel, "Request specialist review");
            await renderer.Select(panel, data, data.Records[0] with { Id = Guid.NewGuid(), Title = "A second business filing" });
            renderer.AssertHidden(panel, "Confirm", "Request specialist review");
            await renderer.Click(panel, "Prepare formation packet");
            await renderer.Click(panel, "Request specialist review");
            Assert.Equal(2, handler.Sends.Count);
            Assert.NotEqual(handler.Sends[0].Content, handler.Sends[1].Content);
        });
    }

    [Fact]
    public async Task AmbiguousDeliveryRetriesTheSameKeyAndReadOnlyPerspectiveSendsNothing()
    {
        var data = Sample();
        var handler = new Transport(data) { Existing = true, LoseReply = true };
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.Mount(data);
            await renderer.Click(panel, "Prepare formation packet");
            await renderer.Click(panel, "Retry the same message");
            Assert.Equal(2, handler.Sends.Count);
            Assert.Single(handler.Sends.Select(x => x.IdempotencyKey).Distinct());
            handler.ReadOnly = true;
            await renderer.Click(panel, "Prepare formation packet");
            Assert.Equal(2, handler.Sends.Count);
        });
    }

    private sealed class Transport(AffairsWorkspace data) : HttpMessageHandler
    {
        private readonly Guid chat = Guid.NewGuid();
        public bool Existing, ReadOnly, LoseReply;
        public int Created;
        public List<SendCommunicationMessageRequest> Sends { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var org = data.OrganizationId;
            var path = request.RequestUri!.AbsolutePath;
            var root = $"/api/organizations/{org}/communications/hub";
            var assistant = data.Assistants.Single();
            var dm = new CommunicationChatResponse(chat, "Private", null, true, true, true, false, DateTimeOffset.UtcNow,
                [new(data.ActorId, "Owner", "Human", "CEO"), new(assistant.EmployeeId, assistant.Name, "Agent", "Manager")], null, null, 0);
            static HttpResponseMessage Ok(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
            if (path == $"/api/organizations/{org}/business-affairs") return Ok(data);
            if (path == root) return Ok(new CommunicationHubResponse(data.ActorId, data.ActorId, ReadOnly, true,
                Existing ? [dm] : [], [], []));
            if (path == root + "/chats" && request.Method == HttpMethod.Post)
            {
                var create = await request.Content!.ReadFromJsonAsync<CreateCommunicationChatRequest>(token);
                Assert.True(create!.IsDirect && create.IsPrivate);
                Assert.Equal(assistant.EmployeeId, Assert.Single(create.ParticipantOrganizationUserIds));
                Created++;
                Existing = true;
                return Ok(dm);
            }
            if (path == $"{root}/chats/{chat}/turns") return Ok(Array.Empty<ChatTurnResponse>());
            if (path != $"{root}/chats/{chat}/messages") throw new InvalidOperationException(path);
            if (request.Method == HttpMethod.Post)
            {
                Sends.Add((await request.Content!.ReadFromJsonAsync<SendCommunicationMessageRequest>(token))!);
                if (LoseReply && Sends.Count == 1) throw new HttpRequestException("Lost reply");
                return Ok(new { });
            }
            if (Sends.Count == 0) return Ok(Array.Empty<CommunicationHubMessageResponse>());
            var history = new List<CommunicationHubMessageResponse>();
            foreach (var sent in Sends)
            {
                var reply = sent.Content.Split(' ')[0] switch
                {
                    "share" => "Review saved. Send `research 123456789abc`.",
                    "research" => "Source checked. Send `guide 23456789abcd`.",
                    "guide" => "Steps prepared. Send `document 3456789abcde` or `sent 3456789abcde`.",
                    "sent" => "After checking, use `accepted 456789abcdef` or `returned 456789abcdef`.",
                    "accepted" or "returned" => "Progress recorded.",
                    "document" => "Draft saved.",
                    "ein" => "IRS guide.",
                    _ => "Review this packet. Send `share 0123456789ab` to request review."
                };
                history.Add(new(Guid.NewGuid(), history.Count + 1, chat, data.ActorId,
                    "Owner", "Human", sent.Content, DateTimeOffset.UtcNow));
                history.Add(new(Guid.NewGuid(), history.Count + 1, chat, assistant.EmployeeId,
                    assistant.Name, "Agent", reply, DateTimeOffset.UtcNow));
            }
            return Ok(history);
        }
    }

#pragma warning disable BL0006 // Dispatch native button events against the real Razor component.
    private sealed class Events(IServiceProvider services, ILoggerFactory logs) : Renderer(services, logs)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        protected override Task UpdateDisplayAsync(in RenderBatch batch) => Task.CompletedTask;
        protected override void HandleException(Exception ex) => throw new InvalidOperationException("Render failed", ex);
        public async Task<int> Mount(AffairsWorkspace view, string section = "filings")
        {
            var id = AssignRootComponentId(InstantiateComponent(typeof(AffairsAssistantPanel)));
            await Select(id, view, section == "filings" ? view.Records[0] : null, section);
            return id;
        }
        public Task Select(int id, AffairsWorkspace view, AffairsRecord? record, string section = "filings") =>
            RenderRootComponentAsync(id, ParameterView.FromDictionary(new Dictionary<string, object?>
            { ["Workspace"] = view, ["Section"] = section, ["Record"] = record }));
        public void AssertHidden(int id, params string[] labels)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            Assert.DoesNotContain(frames.Array.Take(frames.Count), f => f.FrameType == RenderTreeFrameType.Text &&
                labels.Contains(f.TextContent.Trim()));
        }
        public void AssertReply(int id, string expected = "Review this packet")
        {
            var frames = GetCurrentRenderTreeFrames(id);
            Assert.Contains(frames.Array.Take(frames.Count), f => f.FrameType == RenderTreeFrameType.Component &&
                f.Component is CSweet.UI.Components.ChatMarkdown markdown && markdown.Content!.Contains(expected));
        }
        public async Task Click(int id, string text)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            for (var i = 0; i < frames.Count; i++)
            {
                var element = frames.Array[i];
                if (element.FrameType != RenderTreeFrameType.Element || element.ElementName != "button") continue;
                var button = frames.Array.Skip(i + 1).Take(element.ElementSubtreeLength - 1).ToArray();
                var title = string.Concat(button.Where(x => x.FrameType == RenderTreeFrameType.Text).Select(x => x.TextContent));
                if (title.Trim() != text) continue;
                Assert.DoesNotContain(button, x => x.FrameType == RenderTreeFrameType.Attribute && x.AttributeName == "disabled" && x.AttributeValue is true);
                var click = Assert.Single(button, x => x.FrameType == RenderTreeFrameType.Attribute && x.AttributeName == "onclick");
                await DispatchEventAsync(click.AttributeEventHandlerId, null!, new MouseEventArgs());
                return;
            }
            Assert.Fail("Missing button " + text);
        }
    }
#pragma warning restore BL0006

    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("https://localhost/", "https://localhost/");
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string id, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string id, CancellationToken ct, object?[]? args) => ValueTask.FromResult(default(T)!);
    }
}
