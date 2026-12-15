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
    private sealed class PacketDownload : IJSRuntime, IJSObjectReference
    {
        public List<(string Name, string Content)> Downloads { get; } = [];
        public List<byte[]> FormDownloads { get; } = [];
        public List<byte[]> OfficialDownloads { get; } = [];
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            InvokeAsync<T>(identifier, default, args);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args)
        {
            if (identifier == "import") return ValueTask.FromResult((T)(object)this);
            if (identifier == "downloadText") Downloads.Add(((string)args![0]!, (string)args[1]!));
            if (identifier == "saveOfficialTransfer") OfficialDownloads.Add((byte[])args![0]!);
            if (identifier == "saveFormDrafts") FormDownloads.Add((byte[])args![0]!);
            return ValueTask.FromResult(default(T)!);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class CompletedAnswer(RenderFragment body) : ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder) => body(builder);
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public async Task FinanceWorkspaceStagesExpensesAndDownloadsTheMatchingPartnershipReturn()
    {
        var org = Guid.NewGuid();
        var handler = new FinanceHandler(org, true);
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddCSweetApiClients();
        var download = new PacketDownload();
        services.AddSingleton<IJSRuntime>(download);
        services.AddSingleton<NavigationManager, Navigation>();
        services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") });
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new ChatEvents(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            int id = await renderer.OpenDesk(org);
            await renderer.Click(id, "Tax prep");
            await renderer.Select(id, 0, "2025");
            await renderer.Select(id, 0, "North", "oninput");
            await renderer.Click(id, "Select business case");
            var chat = renderer.Child<ContextualAgentChat>(id);
            Assert.Equal("[business 2025 north] ", chat.Instance.Prefix);
            var business = renderer.Child<FinanceTaxOrganizer>(id);
            await renderer.Select(business.Id, 0, "deductions");
            Assert.True(renderer.Shows(business.Id, "Check line 21 on both statements"));
            foreach (var (index, amount) in new (int, string)[] {
                (1, "1000"), (3, "2000"), (4, "2500"), (10, "400"), (11, "200"), (12, "600"),
                (13, "300"), (14, "500"), (15, "900"), (16, "100"), (17, "800"), (18, "700") })
                await renderer.Select(business.Id, index, amount, "oninput");
            await renderer.Click(business.Id, "Review worksheet");
            Assert.True(renderer.HasInput(chat.Id, "deductions 11=1000 13=2000 14=2500 legal=400 bank=200 " +
                "professional=600 insurance=300 office=500 utilities=900 advertising=100 travel=800 software=700"));
            int other = await renderer.RenderTools(chat.Instance, OfficialReply("south"));
            Assert.False(renderer.Shows(other, "Download official forms kit (.zip)"));
            int tools = await renderer.RenderTools(chat.Instance, OperatingReply());
            Assert.Empty(download.OfficialDownloads);
            await renderer.Click(tools, "Download official forms kit (.zip)");
            using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(Assert.Single(download.OfficialDownloads)));
            using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
            Assert.Contains("\"B21\":10000", reader.ReadToEnd());
        });
    }

    [Fact]
    public async Task FinanceWorkspaceSeparatesEntityCasesAndStagesHouseholdCommandsWithoutSending()
    {
        var org = Guid.NewGuid();
        var handler = new FinanceHandler(org, true);
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddCSweetApiClients();
        var download = new PacketDownload();
        services.AddSingleton<IJSRuntime>(download);
        services.AddSingleton<NavigationManager, Navigation>();
        services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") });
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new ChatEvents(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            int id = await renderer.OpenDesk(org);
            await renderer.Click(id, "Tax prep");
            await renderer.Select(id, 0, "2026");
            await renderer.Select(id, 0, "North", "oninput");
            await renderer.Click(id, "Select business case");
            var chat = renderer.Child<ContextualAgentChat>(id);
            Assert.Equal("[business 2026 north] ", chat.Instance.Prefix);
            Assert.DoesNotContain("review bank", chat.Instance.Suggestions.Values);
            var business = renderer.Child<FinanceTaxOrganizer>(id);
            Assert.False(business.Instance.Personal);
            await renderer.Select(business.Id, 0, "member", "oninput");
            await renderer.Select(business.Id, 1, "5500", "oninput");
            await renderer.Select(business.Id, 2, "200", "oninput");
            await renderer.Click(business.Id, "Review allocation");
            Assert.True(renderer.HasInput(chat.Id, "partner member 5500 200"));
            await renderer.Select(business.Id, 0, "deductions");
            await renderer.Select(business.Id, 0, "5000", "oninput");
            await renderer.Select(business.Id, 3, "6000", "oninput");
            await renderer.Select(business.Id, 11, "500", "oninput");
            await renderer.Click(business.Id, "Review worksheet");
            Assert.True(renderer.HasInput(chat.Id, "deductions 9=5000 13=6000 bank=500"));
            await renderer.Select(business.Id, 0, "split");
            string[] split = ["Member", "12000", "300", "100"];
            for (int i = 0; i < split.Length; i++) await renderer.Select(business.Id, i, split[i], "oninput");
            await renderer.Click(business.Id, "Review worksheet");
            Assert.True(renderer.HasInput(chat.Id, "partner member 12000 300 100"));
            await renderer.Select(business.Id, 0, "capital");
            string[] capital = ["Member", "1189277", "0", "0", "-87834", "1650"];
            for (int i = 0; i < capital.Length; i++) await renderer.Select(business.Id, i, capital[i], "oninput");
            await renderer.Click(business.Id, "Review worksheet");
            Assert.True(renderer.HasInput(chat.Id, "partner member capital 1189277 0 0 -87834 1650"));
            await renderer.Select(business.Id, 0, "another", "oninput");
            Assert.False(renderer.HasInput(business.Id, "-87834"));
            await renderer.Select(business.Id, 0, "california");
            await renderer.Click(business.Id, "Review LLC classification");
            Assert.True(renderer.HasInput(chat.Id, "state CA activity llc"));
            await renderer.Select(business.Id, 0, "250000", "oninput");
            await renderer.Click(business.Id, "Review California income");
            Assert.True(renderer.HasInput(chat.Id, "state CA revenue 250000"));
            await renderer.Click(business.Id, "Review regular LLC tax and fee");
            Assert.True(renderer.HasInput(chat.Id, "llctax calculate"));
            await renderer.Select(id, 0, "South", "oninput");
            await renderer.Click(id, "Select business case");
            var second = renderer.Child<ContextualAgentChat>(id);
            Assert.NotEqual(chat.Id, second.Id);
            Assert.Equal("[business 2026 south] ", second.Instance.Prefix);
            Assert.False(renderer.HasInput(second.Id, "partner member 5500 200"));
            Assert.False(renderer.HasInput(second.Id, "state CA revenue 250000"));
            await renderer.Click(id, "Use original case");
            Assert.Equal("[business 2026] ", renderer.Child<ContextualAgentChat>(id).Instance.Prefix);
            await renderer.Click(id, "Personal");
            await renderer.Click(id, "Tax prep");
            await renderer.Select(id, 0, "2026");
            var personal = renderer.Child<ContextualAgentChat>(id);
            Assert.Equal("[personal 2026] ", personal.Instance.Prefix);
            Assert.Equal("filing packet", personal.Instance.Suggestions["Prepare filing review packet"]);
            int sheet = renderer.Child<FinanceTaxOrganizer>(id).Id;
            await renderer.Select(sheet, 0, "payments");
            string[] payment = ["10268", "0", "0", "1500"];
            for (int i = 0; i < payment.Length; i++) await renderer.Select(sheet, i, payment[i], "oninput");
            await renderer.Click(sheet, "Review worksheet");
            Assert.True(renderer.HasInput(personal.Id, "payments 10268 0 0 1500"));
            foreach (var command in new[] { "medicare 260000 4310 0 0", "niit -10000 100 200 0 0", "resident CA 5000 2000 12000 100 20" })
            {
                var parts = command.Split(' ');
                await renderer.Select(sheet, 0, parts[0]);
                for (int i = 1; i < parts.Length; i++) await renderer.Select(sheet, i - 1, parts[i], "oninput");
                await renderer.Click(sheet, "Review worksheet");
                Assert.True(renderer.HasInput(personal.Id, command));
            }
            await renderer.Select(sheet, 0, "NY", "oninput");
            Assert.False(renderer.HasInput(sheet, "12000"));
            await renderer.Select(sheet, 0, "family");
            Assert.False(renderer.HasInput(sheet, "10268"));
            await renderer.Select(sheet, 0, "2", "oninput");
            await renderer.Select(sheet, 1, "0", "oninput");
            await renderer.Click(sheet, "Review dependent counts");
            Assert.True(renderer.HasInput(personal.Id, "family 2 0"));
            await renderer.Select(sheet, 0, "k1");
            await renderer.Select(sheet, 1, "spouse");
            string[] row = ["North", "12000", "0", "500", "12500"];
            for (int i = 0; i < row.Length; i++) await renderer.Select(sheet, i, row[i], "oninput");
            await renderer.Click(sheet, "Review K-1 entry");
            Assert.True(renderer.HasInput(personal.Id, "k1 north spouse 1065 12000 0 500 12500"));
            await renderer.Select(sheet, 3, "nonpassive");
            await renderer.Select(sheet, 4, "passive");
            await renderer.Click(sheet, "Review Schedule E columns");
            Assert.True(renderer.HasInput(personal.Id, "k1 north spouse treatment nonpassive passive"));
            await renderer.Select(sheet, 0, "south", "oninput");
            Assert.False(renderer.HasInput(sheet, "12000"));
            await renderer.Select(sheet, 0, "rental");
            await renderer.Select(sheet, 0, "loft", "oninput");
            await renderer.Select(sheet, 1, "repairs");
            await renderer.Select(sheet, 1, "450", "oninput");
            await renderer.Click(sheet, "Review rental line");
            Assert.True(renderer.HasInput(personal.Id, "rental loft repairs 450"));
            string packet = "# Filing review · personal 2026\nSynthetic household";
            if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            {
                packet = await File.ReadAllTextAsync(Path.Combine(folder, "synthetic-household.txt"));
                Assert.Contains("line 19 4,400.00", packet);
                Assert.Contains("line 32 20,500.00", packet);
            }
            int wrong = await renderer.RenderTools(personal.Instance, "# Filing review · business 2026 north\nPrivate");
            Assert.False(renderer.Shows(wrong, "Download review packet"));
            int tools = await renderer.RenderTools(personal.Instance, packet);
            Assert.Empty(download.Downloads);
            await renderer.Click(tools, "Download review packet");
            Assert.Equal(("tax-review-personal-2026.txt", packet), Assert.Single(download.Downloads));
            Assert.Equal("form drafts", personal.Instance.Suggestions["Prepare federal PDF drafts"]);
            int foreign = await renderer.RenderTools(personal.Instance, PartnershipForms);
            Assert.False(renderer.Shows(foreign, "Download draft forms (.zip)"));
            int forms = await renderer.RenderTools(personal.Instance, FormReply("household", PersonalForms));
            Assert.Empty(download.FormDownloads);
            await renderer.Click(forms, "Download draft forms (.zip)");
            Assert.True(Assert.Single(download.FormDownloads).Length > 10000);
            await renderer.Select(id, 0, "2025");
            var prior = renderer.Child<ContextualAgentChat>(id);
            Assert.Equal("[personal 2025] ", prior.Instance.Prefix);
            Assert.Equal("read w2", prior.Instance.AttachmentCommand);
            Assert.Equal("form drafts", prior.Instance.Suggestions["Prepare federal PDF drafts"]);
            var priorOrganizer = renderer.Child<FinanceTaxOrganizer>(id);
            Assert.Equal(2025, priorOrganizer.Instance.Year);
            int priorForms = await renderer.RenderTools(prior.Instance, Reply2025("household25"));
            await renderer.Click(priorForms, "Download draft forms (.zip)");
            Assert.Equal(2, download.FormDownloads.Count);
            Assert.False(renderer.Shows(priorForms, "Download official forms kit (.zip)"));
            int eligible = await renderer.RenderTools(prior.Instance, Reply2025("family25"));
            await renderer.Click(eligible, "Download official forms kit (.zip)");
            Assert.True(Assert.Single(download.OfficialDownloads).Length > 100_000);
            int wrongYear = await renderer.RenderTools(prior.Instance, PersonalForms);
            Assert.False(renderer.Shows(wrongYear, "Download draft forms (.zip)"));
            await renderer.Click(id, "Show missing information");
            Assert.True(renderer.HasInput(prior.Id, "questions"));
            await renderer.Select(id, 0, "2024");
            Assert.False(renderer.HasChild<FinanceTaxOrganizer>(id));
            Assert.DoesNotContain(handler.Requests, p => p.Contains("communications"));
        });
    }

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
        public async Task<int> RenderTools(ContextualAgentChat chat, string answer)
        {
            int id = AssignRootComponentId(new CompletedAnswer(chat.CompletedAnswerTools!(answer)));
            await RenderRootComponentAsync(id, ParameterView.Empty);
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
        public bool HasInput(int id, string expected)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            return frames.Array.Take(frames.Count).Any(f => f.FrameType == RenderTreeFrameType.Attribute &&
                f.AttributeName == "value" && f.AttributeValue as string == expected);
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
        private RenderTreeFrame[] Button(int id, string label)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            for (var i = 0; i < frames.Count; i++)
            {
                var frame = frames.Array[i];
                if (frame.FrameType != RenderTreeFrameType.Element || frame.ElementName != "button") continue;
                var children = frames.Array.Skip(i + 1).Take(frame.ElementSubtreeLength - 1).ToArray();
                if (!children.Any(f => (f.FrameType == RenderTreeFrameType.Text && f.TextContent.Trim() == label) ||
                    (f.FrameType == RenderTreeFrameType.Markup && f.MarkupContent.Contains(">" + label + "<")))) continue;
                return children;
            }
            throw new InvalidOperationException("Unable to find " + label);
        }

        public bool Disabled(int id, string label) => Button(id, label).Any(f =>
            f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == "disabled" && f.AttributeValue is true);

        public async Task Click(int id, string label)
        {
            Assert.False(Disabled(id, label), "Disabled button " + label);
            var click = Button(id, label).Single(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == "onclick");
            await DispatchEventAsync(click.AttributeEventHandlerId, null!, new MouseEventArgs());
        }
    }
#pragma warning restore BL0006
}
