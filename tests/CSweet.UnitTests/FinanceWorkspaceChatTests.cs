using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;
using CSweet.Contracts.GenAi;
using CSweet.UI.Components.Communications;
using CSweet.UI.Components.Finance;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Fact]
    public async Task FinanceWorkspaceSwitchingScopeClearsSelectionDraftAndCompanyFiles()
    {
        var org = Guid.NewGuid();
        var handler = new FinanceHandler(org, true);
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddCSweetApiClients();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, Navigation>();
        services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") });
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new ChatEvents(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var id = await renderer.OpenDesk(org);
            await renderer.Click(id, "Inspect large payments");
            var list = renderer.Child<FinanceActivity>(id);
            Assert.Equal("unusual", list.Instance.Query.Filter);
            await renderer.Click(list.Id, "LEAK");
            Assert.NotNull(list.Instance.Selected);
            var chat = renderer.Child<ContextualAgentChat>(id);
            var suggestion = chat.Instance.Suggestions.Single(s => s.Value.StartsWith("finance posting "));
            Assert.DoesNotContain("LEAK", suggestion.Value);
            await renderer.Click(chat.Id, suggestion.Key);
            await renderer.Click(id, "Personal");
            Assert.False(renderer.HasChild<FinanceActivity>(id));
            Assert.DoesNotContain(handler.Requests, request => request.Contains("communications"));
            Assert.Single(handler.Requests, request => request.EndsWith("/documents"));
            Assert.EndsWith("/personal/activity", handler.Requests.Last());
            await renderer.Click(id, "Reports");
            var reports = renderer.Child<FinanceReports>(id);
            Assert.True(reports.Instance.Personal);
            await renderer.Click(reports.Id, "Money out");
            Assert.Equal("out", renderer.Child<FinanceActivity>(id).Instance.Query.Filter);
            await renderer.Click(id, "Tax prep");
            var personal = renderer.Child<ContextualAgentChat>(id);
            Assert.NotEqual(chat.Id, personal.Id);
            Assert.StartsWith("[personal ", personal.Instance.Prefix);
            Assert.Equal("read w2", personal.Instance.AttachmentCommand);
            Assert.Equal("review w2s", personal.Instance.Suggestions["Review W-2 totals by state"]);
            Assert.Equal("check return", personal.Instance.Suggestions["Check return"]);
            Assert.Equal("filing options", personal.Instance.Suggestions["Explore filing options"]);
            if (personal.Instance.Prefix == "[personal 2026] ")
            {
                Assert.Equal("1040 worksheet", personal.Instance.Suggestions["Get wage worksheet"]);
                Assert.True(renderer.HasChild<FinanceWageDraft>(id));
            }
            Assert.DoesNotContain("confirm distinct w2", personal.Instance.Suggestions.Values);
            Assert.DoesNotContain(personal.Instance.Suggestions.Values, text => text.Contains("posting"));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FinanceWorkspaceChecksDirectParticipantsBeforeSendingAndRetriesWithTheSameKey(bool valid)
    {
        var handler = new DirectHandler(valid);
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddCSweetApiClients();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, Navigation>();
        services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") });
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new ChatEvents(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var id = await renderer.Mount(handler);
            await renderer.Click(id, "Review");
            Assert.Empty(handler.Deliveries);
            Assert.Equal(0, handler.Lookups);
            await renderer.Click(id, "Send to Reviewer");
            Assert.Equal(1, handler.Lookups);
            if (!valid)
            {
                Assert.Empty(handler.Deliveries);
                return;
            }
            await renderer.Click(id, "Send to Reviewer");
            Assert.Equal(2, handler.Deliveries.Count);
            Assert.All(handler.Deliveries, m =>
            {
                Assert.Equal("[personal 2026] review bank", m.Content);
                Assert.Empty(m.AttachmentMediaAssetIds!);
                Assert.False(string.IsNullOrEmpty(m.IdempotencyKey));
            });
            Assert.Equal(handler.Deliveries[0].IdempotencyKey, handler.Deliveries[1].IdempotencyKey);
            Assert.True(renderer.HasReply(id));
        });
    }

    [Fact]
    public async Task FinanceWorkspaceFileReviewOnlySendsOneCurrentChatFileWithTheFixedCommand()
    {
        var handler = new DirectHandler(true);
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddCSweetApiClients();
        services.AddSingleton<IJSRuntime, EmptyUploadModule>();
        services.AddSingleton<NavigationManager, Navigation>();
        services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") });
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new ChatEvents(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var id = await renderer.Mount(handler, "read w2");
            await renderer.Click(id, "Attach a file");
            var uploader = renderer.Child<ConversationMediaUploader>(id).Instance;
            var file = new MediaAssetResponse(Guid.NewGuid(), "redacted.pdf", "application/pdf", 40,
                new string('a', 64), null, null, null, DateTimeOffset.UtcNow);
            var other = file with { Id = Guid.NewGuid() };
            await uploader.Uploaded.InvokeAsync(new(handler.Org, Guid.NewGuid(), other));
            await uploader.Uploaded.InvokeAsync(new(Guid.NewGuid(), handler.Chat, other));
            Assert.Empty(uploader.Attachments);
            await uploader.Uploaded.InvokeAsync(new(handler.Org, handler.Chat, file));
            await uploader.Uploaded.InvokeAsync(new(handler.Org, handler.Chat, other));
            Assert.Equal(file, Assert.Single(uploader.Attachments));
            Assert.Empty(handler.Deliveries);
            await renderer.Click(id, "Send file for review");
            await renderer.Click(id, "Send file for review");
            Assert.Equal(2, handler.Deliveries.Count);
            Assert.Equal(handler.Deliveries[0].IdempotencyKey, handler.Deliveries[1].IdempotencyKey);
            Assert.All(handler.Deliveries, request =>
            {
                Assert.Equal("[personal 2026] read w2", request.Content);
                Assert.Equal(file.Id, Assert.Single(request.AttachmentMediaAssetIds!));
            });
            Assert.False(renderer.HasChild<ConversationMediaUploader>(id));
        });
    }

    private sealed class DirectHandler(bool valid) : HttpMessageHandler
    {
        public readonly Guid Org = Guid.NewGuid(), Agent = Guid.NewGuid(), Member = Guid.NewGuid(), Chat = Guid.NewGuid();
        public List<SendCommunicationMessageRequest> Deliveries { get; } = [];
        public int Lookups;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var hub = $"/api/organizations/{Org}/communications/hub/chats";
            Assert.Equal(HttpMethod.Post, request.Method);
            if (request.RequestUri!.AbsolutePath == hub)
            {
                Lookups++;
                var chat = new CommunicationChatResponse(Chat, "", null, true, true, false, false, DateTimeOffset.UtcNow,
                    [new(Member, "Owner", "Human", ""), new(valid ? Agent : Guid.NewGuid(), "Reviewer", "Agent", "")], null, null, 0);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(chat) };
            }
            Assert.Equal($"{hub}/{Chat}/messages", request.RequestUri.AbsolutePath);
            Deliveries.Add((await request.Content!.ReadFromJsonAsync<SendCommunicationMessageRequest>(ct))!);
            if (Deliveries.Count == 1) return new(HttpStatusCode.ServiceUnavailable);
            var turn = new ChatTurnResponse(Guid.NewGuid(), Org, Chat, Guid.NewGuid(), null, "Completed", 0,
                "Review the receipt", null, null, DateTimeOffset.UtcNow, null, null, null, DateTimeOffset.UtcNow, 1)
                { TargetAgentOrganizationUserId = Agent };
            var message = new CommunicationHubMessageResponse(turn.UserMessageId, 1, Chat, Member, "Owner", "Human",
                Deliveries.Last().Content, DateTimeOffset.UtcNow, turn.Id);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new CommunicationMessageSendResponse(message, turn)) };
        }
    }

#pragma warning disable BL0006
    private sealed class ChatEvents(IServiceProvider services, ILoggerFactory logs) : Renderer(services, logs)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        protected override Task UpdateDisplayAsync(in RenderBatch batch) => Task.CompletedTask;
        protected override void HandleException(Exception error) => throw new InvalidOperationException("Chat failed", error);
        public async Task<int> OpenDesk(Guid org)
        {
            int id = AssignRootComponentId(InstantiateComponent(typeof(FinanceDesk)));
            await RenderRootComponentAsync(id, ParameterView.FromDictionary(new Dictionary<string, object?>
                { ["OrganizationId"] = org }));
            return id;
        }
        public async Task<int> OpenProviders(BookView book, Action<BookView> updated, int? existing = null)
        {
            int id = existing ?? AssignRootComponentId(InstantiateComponent(typeof(FinanceProviderPanel)));
            await RenderRootComponentAsync(id, ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["Book"] = book, ["Endpoint"] = "/business/books/USD", ["Year"] = 2026,
                ["Updated"] = EventCallback.Factory.Create(this, updated)
            }));
            return id;
        }
        public async Task<int> OpenFiling(BookView book, int year, bool personal, Action<BookChange> save, int? existing = null)
        {
            int id = existing ?? AssignRootComponentId(InstantiateComponent(typeof(FinanceFilingPanel)));
            await RenderRootComponentAsync(id, ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["Book"] = book, ["Year"] = year, ["Personal"] = personal,
                ["Save"] = EventCallback.Factory.Create(this, save)
            }));
            return id;
        }
        public string[] Sites(int id)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            return frames.Array.Take(frames.Count)
                .Where(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == "href")
                .Select(f => (string)f.AttributeValue).ToArray();
        }
        public async Task<int> OpenWageDraft()
        {
            int id = AssignRootComponentId(InstantiateComponent(typeof(FinanceWageDraft)));
            await RenderRootComponentAsync(id, ParameterView.Empty);
            return id;
        }
        public Task Select(int id, int index, object value, string eventName = "onchange")
        {
            var frames = GetCurrentRenderTreeFrames(id);
            var handler = frames.Array.Take(frames.Count)
                .Where(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == eventName).ElementAt(index);
            return DispatchEventAsync(handler.AttributeEventHandlerId, null!, new ChangeEventArgs { Value = value });
        }
        public bool Shows(int id, string phrase)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            return frames.Array.Take(frames.Count).Any(f => f.FrameType == RenderTreeFrameType.Text && f.TextContent.Contains(phrase));
        }
        private IEnumerable<RenderTreeFrame> Children<T>(int id)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            return frames.Array.Take(frames.Count).Where(f => f.FrameType == RenderTreeFrameType.Component && f.Component is T);
        }
        public bool HasChild<T>(int id) => Children<T>(id).Any();
        public (int Id, T Instance) Child<T>(int id)
        {
            var frame = Assert.Single(Children<T>(id));
            return (frame.ComponentId, (T)frame.Component);
        }
        public async Task<int> Mount(DirectHandler handler, string? attachmentCommand = null)
        {
            int id = AssignRootComponentId(InstantiateComponent(typeof(ContextualAgentChat)));
            await RenderRootComponentAsync(id, ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["OrganizationId"] = handler.Org, ["MemberId"] = handler.Member, ["Recipient"] = handler.Agent,
                ["Name"] = "Reviewer", ["Prefix"] = "[personal 2026] ",
                ["AttachmentCommand"] = attachmentCommand,
                ["Suggestions"] = new Dictionary<string, string> { ["Review"] = "review bank" }
            }));
            return id;
        }
        public bool HasReply(int id)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            return frames.Array.Take(frames.Count).Any(f => f.FrameType == RenderTreeFrameType.Component &&
                f.Component is CSweet.UI.Components.ChatMarkdown { Content: "Review the receipt" });
        }
        public async Task Click(int id, string label)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            for (var i = 0; i < frames.Count; i++)
            {
                var frame = frames.Array[i];
                if (frame.FrameType != RenderTreeFrameType.Element || frame.ElementName != "button") continue;
                var children = frames.Array.Skip(i + 1).Take(frame.ElementSubtreeLength - 1).ToArray();
                if (!children.Any(f => (f.FrameType == RenderTreeFrameType.Text && f.TextContent.Trim() == label) ||
                    (f.FrameType == RenderTreeFrameType.Markup && f.MarkupContent.Contains(">" + label + "<")))) continue;
                Assert.DoesNotContain(children, f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == "disabled" && f.AttributeValue is true);
                var click = children.Single(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == "onclick");
                await DispatchEventAsync(click.AttributeEventHandlerId, null!, new MouseEventArgs());
                return;
            }
            Assert.Fail("Unable to find " + label);
        }
    }
#pragma warning restore BL0006
}
