using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;
using CSweet.Contracts.GenAi;
using CSweet.Contracts.Marketing;
using CSweet.Contracts.Realtime;
using CSweet.UI.Components.Communications;
using CSweet.UI.Components.Marketing;
using CSweet.UI.Services;
using CSweet.UI.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed class MarketingCollaborationTests
{
    private static ServiceProvider Services(Conversation api, Realtime? realtime = null)
    {
        var services=new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddSingleton<NavigationManager>(new Navigation(api.OrganizationId));
        services.AddSupplyValueFromQueryProvider();
        services.AddCSweetApiClients();
        if (realtime != null) services.AddSingleton<IAppRealtimeConnection>(realtime);
        services.AddSingleton<IJSRuntime,EmptyUploadModule>();
        services.AddSingleton(new HttpClient(api){BaseAddress=new Uri("https://localhost/")});
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task MarketingRejectsAnotherHumansPrivateConversationBeforeReadingOrSending()
    {
        var org = Guid.NewGuid();
        var agent = new MarketingAgent(Guid.NewGuid(), Guid.NewGuid(), "Robin", "Artist", [], false, [], []);
        var state = new MarketingSnapshot(1, "UTC", null, "Café", new(), [agent], [], []) { MemberId = Guid.NewGuid() };
        var api = new Conversation(org, agent.Id, Guid.NewGuid());
        await using var root = Services(api);
        await using var renderer = new Panel(root, root.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.Mount(new()
            {
                [nameof(StudioChat.OrganizationId)] = org, [nameof(StudioChat.State)] = state,
                [nameof(StudioChat.Context)] = (Func<string>)(() => "Unpublished details")
            });
            renderer.Component.Prepare("Draft a campaign");
            Assert.False(api.PrivateRoom);
            await renderer.Click("Send to Robin");
            Assert.True(api.PrivateRoom);
            Assert.Equal(0, api.HistoryReads);
            Assert.Empty(api.Requests);
            Assert.False(api.ReadStream);
        });
    }

    [Fact]
    public async Task ReconnectReadsTheOutstandingTurnWithoutResendingTheCampaign()
    {
        var org = Guid.NewGuid();
        var agent = new MarketingAgent(Guid.NewGuid(), Guid.NewGuid(), "Robin", "Artist", [], false, [], []);
        var state = new MarketingSnapshot(1, "UTC", null, "Café", new(), [agent], [], []) { MemberId = Guid.NewGuid() };
        var api = new Conversation(org, agent.Id, state.MemberId) { Pending = true };
        var realtime = new Realtime();
        await using var root = Services(api, realtime);
        await using var renderer = new Panel(root, root.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.Mount(new()
            {
                [nameof(StudioChat.OrganizationId)] = org, [nameof(StudioChat.State)] = state,
                [nameof(StudioChat.Context)] = (Func<string>)(() => "Local offers")
            });
            renderer.Component.Prepare("Draft a campaign");
            await renderer.Click("Send to Robin");
            Assert.Equal(1, api.TurnReads);
            api.Pending = false;
            realtime.Reconnect();
            Assert.Equal(2, api.TurnReads);
            realtime.Reconnect();
            Assert.Equal(2, api.TurnReads);
            Assert.Single(api.Requests);
        });
    }

    [Fact]
    public async Task PrivateConversationStreamsAndOnlySelectedCopyAndMediaEnterTheDraft()
    {
        var org=Guid.NewGuid();
        var agent=new MarketingAgent(Guid.NewGuid(),Guid.NewGuid(),"Robin","Artist",[],false,[],[]);
        var state=new MarketingSnapshot(1,"UTC",null,"Café",new(),[agent],[],[]) { MemberId = Guid.NewGuid() };
        var api=new Conversation(org,agent.Id,state.MemberId);
        await using var root=Services(api);
        await using var renderer=new Panel(root,root.GetRequiredService<ILoggerFactory>());
        var text="Original";
        Guid? selected=null;
        await renderer.Dispatcher.InvokeAsync(async()=>
        {
            await renderer.Mount(new()
            {
                [nameof(StudioChat.OrganizationId)]=org,[nameof(StudioChat.State)]=state,
                [nameof(StudioChat.Context)]=(Func<string>)(()=>"Local offers"),
                [nameof(StudioChat.Original)]=(Func<string,string>)(_=>text),
                [nameof(StudioChat.Field)]="Caption",
                [nameof(StudioChat.Apply)]=EventCallback.Factory.Create<(string Field,string Value)>(this,edit=>{text=edit.Value;}),
                [nameof(StudioChat.UseAsset)]=EventCallback.Factory.Create<(Guid Id,string Name,string Format,bool Logo)>(this,file=>{selected=file.Id;})
            });
            renderer.Component.Prepare("Make this warmer");
            await renderer.Click("Send to Robin");
            Assert.True(api.PrivateRoom);
            Assert.True(api.ReadStream);
            var request=Assert.Single(api.Requests);
            Assert.Contains("Local offers",request.Content);
            Assert.Contains("Make this warmer",request.Content);
            Assert.False(string.IsNullOrEmpty(request.IdempotencyKey));
            Assert.Equal("Original",text);
            Assert.Null(selected);
            await renderer.Click("Compare and use");
            Assert.Equal("Original",text);
            await renderer.Click("Use in editor");
            Assert.Equal("Welcome to the café.",text);
            await renderer.Click("Add to post");
            Assert.Equal(api.Asset,selected);
            await renderer.Click("Request revision");
            await renderer.Click("Send to Robin");
            Assert.Equal(2,api.Requests.Count);
            var followUp=api.Requests.Last();
            Assert.Equal(api.Asset,Assert.Single(followUp.AttachmentMediaAssetIds!));
            Assert.DoesNotContain("Local offers",followUp.Content);
            Assert.NotEqual(request.IdempotencyKey,followUp.IdempotencyKey);

            await renderer.Click("Request revision");
            await renderer.ChangeCampaign();
            Assert.Equal(2, api.Requests.Count);
            renderer.Component.Prepare("Research local events");
            await renderer.Click("Send to Robin");
            Assert.Equal(3, api.Requests.Count);
            Assert.Equal("Research local events", api.Requests.Last().Content);
            Assert.Empty(api.Requests.Last().AttachmentMediaAssetIds!);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectedMediaRevisionOnlyStagesFilesFromTheCurrentPrivateChat(bool sameRoom)
    {
        var org = Guid.NewGuid();
        var agent = new MarketingAgent(Guid.NewGuid(), Guid.NewGuid(), "Robin", "Campaign partner", ["marketing"], false, [], []);
        var state = new MarketingSnapshot(1, "UTC", null, "Café", new(), [agent], [], []) { MemberId = Guid.NewGuid() };
        var api = new Conversation(org, agent.Id, state.MemberId) { LibraryInCurrentRoom = sameRoom };
        await using var root = Services(api);
        await using var renderer = new Panel(root, root.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.Mount(new()
            {
                [nameof(StudioChat.OrganizationId)] = org, [nameof(StudioChat.State)] = state,
                [nameof(StudioChat.Context)] = (Func<string>)(() => "Local offers"),
                [nameof(StudioChat.Field)] = "Caption", [nameof(StudioChat.MediaId)] = api.Asset
            });
            await renderer.Click("Shorten caption");
            await renderer.Show(false);
            await renderer.Show(true);
            Assert.False(api.PrivateRoom);
            await renderer.Click("Send to Robin");
            var request = Assert.Single(api.Requests);
            Assert.Contains("Shorten the caption", request.Content);
            Assert.Contains("Local offers", request.Content);
            await renderer.Click("Revise selected media");
            Assert.Single(api.Requests);
            if (!sameRoom) renderer.Component.Prepare("Discuss this post");
            await renderer.Click("Send to Robin");
            Assert.Equal(2, api.Requests.Count);
            var followUp = api.Requests[1];
            if (sameRoom)
            {
                Assert.Equal(api.Asset, Assert.Single(followUp.AttachmentMediaAssetIds!));
                Assert.DoesNotContain("Local offers", followUp.Content);
            }
            else
            {
                Assert.Empty(followUp.AttachmentMediaAssetIds!);
                Assert.Contains("Discuss this post", followUp.Content);
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkspaceAppliesAndUndoesOnlyTheChosenPrivateEdit(bool firstVisit)
    {
        var org = Guid.NewGuid();
        var agent = new MarketingAgent(Guid.NewGuid(), Guid.NewGuid(), "Robin", "Campaign partner", ["marketing"], false, [], []);
        var member = Guid.NewGuid();
        var plan = new Campaign { Id = Guid.NewGuid(), Name = "Opening", Ends = new(2027, 1, 1) };
        var post = new CampaignPost { Id = Guid.NewGuid(), CampaignId = plan.Id, Stage = "Review",
            Caption = "Visit our café", Channel = "Social", Due = DateTimeOffset.UtcNow.AddDays(1) };
        var board = firstVisit ? new MarketingBoard() : new MarketingBoard { Campaigns = [plan], Posts = [post] };
        var api = new Conversation(org, agent.Id, member)
        {
            Snapshot = new MarketingSnapshot(1, "UTC", null, "Café", board, [agent], [], []) { MemberId = member }
        };
        await using var root = Services(api);
        await using var renderer = new Panel(root, root.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.MountWorkspace(org);
            if (firstVisit)
            {
                await renderer.Click("Launch a product");
                await renderer.Click("Use example");
                await renderer.Click("Create draft");
                await renderer.Click("Refine with team");
                await renderer.Click("Draft a plan");
            }
            else
            {
                await renderer.Click("Review 1 post");
                await renderer.Click("Shorten caption");
            }
            Assert.False(api.PrivateRoom);
            Assert.True(renderer.Chat.Open);
            await renderer.Click("Send to Robin");
            var message = Assert.Single(api.Requests);
            Assert.Contains(firstVisit ? "Invite our first 25" : "Visit our caf", message.Content);
            var field = firstVisit ? "Campaign brief" : "Caption";
            var before = firstVisit ? "" : post.Caption;
            await renderer.Click("Compare and use");
            Assert.Equal(before, renderer.Chat.Original(field));
            await renderer.Click("Use in editor");
            Assert.Equal("Welcome to the café.", renderer.Chat.Original(field));
            await renderer.Click("Undo change");
            Assert.Equal(before, renderer.Chat.Original(field));
            Assert.Single(api.Requests);
            Assert.Equal(0, api.WorkspaceWrites);
        });
    }

    [Fact]
    public async Task ProductPhotoRequiresReviewAndRecoversOnlyTheMatchingJob()
    {
        var org=Guid.NewGuid();
        var campaign=Guid.NewGuid();
        var artist=new MarketingAgent(Guid.NewGuid(),Guid.NewGuid(),"Robin","Artist",[ProductPhotoBrief.Capability],false,[],[]);
        var lead=artist with { Id=Guid.NewGuid(), Name="Alex", Skills=[] };
        var state=new MarketingSnapshot(1,"UTC",null,"Cafe",new(),[lead,artist],[],[]) { MemberId=Guid.NewGuid() };
        var api=new Conversation(org,artist.Id,state.MemberId) { Product=true };
        var realtime=new Realtime();
        await using var root=Services(api,realtime);
        await using var renderer=new Panel(root,root.GetRequiredService<ILoggerFactory>());
        MediaAssetResponse? selected=null;
        var parameters=new Dictionary<string,object?>
        {
            [nameof(ProductStudio.OrganizationId)]=org,[nameof(ProductStudio.State)]=state,
            [nameof(ProductStudio.Brand)]=new BrandKit { Style="Private style", Offer="Private offer" },
            [nameof(ProductStudio.CampaignId)]=campaign,
            [nameof(ProductStudio.Apply)]=EventCallback.Factory.Create<MediaAssetResponse>(this,x=>selected=x)
        };
        await renderer.Dispatcher.InvokeAsync(async()=>
        {
            await renderer.MountProduct(parameters);
            Assert.False(api.PrivateRoom);
            await renderer.Click("Open private workspace with Robin");
            Assert.True(api.PrivateRoom);
            await renderer.Click("product.png");
            await renderer.Click("Fill and crop");
            await renderer.Click("Square 1080 \u00d7 1080");
            await renderer.Click("Review request \u00b7 2 PNG");
            Assert.Empty(api.Requests);
            await renderer.Click("Send to Robin");
            var sent=Assert.Single(api.Requests);
            Assert.Equal(api.Asset,Assert.Single(sent.AttachmentMediaAssetIds!));
            Assert.DoesNotContain("Private",sent.Content);
            var brief=ProductPhotoBrief.Parse(sent.Content);
            Assert.Equal(campaign,brief.CampaignId);
            Assert.Equal("original",brief.Treatment);
            Assert.Equal(["cover","contain"],brief.Layouts.Select(l=>l.Fit));
            if (Environment.GetEnvironmentVariable("KAI_PHOTO_PROOF") is { Length:>0 } path)
                await File.WriteAllTextAsync(Path.Combine(path,"studio.txt"),sent.Content);
            await renderer.Click("Review request \u00b7 2 PNG");
            Assert.True(renderer.Disabled("Send to Robin"));
            await renderer.Click("Back to edit");
            api.Finished=true;
            realtime.Reconnect();
            await renderer.Click("Refresh results");
            Assert.Null(selected);
            await renderer.Click("Use in post");
            Assert.Equal(api.Result,selected!.Id);
            Assert.True(selected.Generated);
            Assert.Single(api.Requests);
            Assert.Equal(0,api.WorkspaceWrites);
        });
        await using var reopened=new Panel(root,root.GetRequiredService<ILoggerFactory>());
        await reopened.Dispatcher.InvokeAsync(async()=>
        {
            selected=null;
            await reopened.MountProduct(parameters);
            await reopened.Click("Open private workspace with Robin");
            Assert.Null(selected);
            await reopened.Click("Use in post");
            Assert.Equal(api.Result,selected!.Id);
            Assert.Single(api.Requests);
        });
    }

    [Fact]
    public async Task CommercialEditorStagesTheBoardAndResendsOnlyTheSameUnconfirmedRequest()
    {
        var org=Guid.NewGuid();
        var campaign=Guid.NewGuid();
        var artist=new MarketingAgent(Guid.NewGuid(),Guid.NewGuid(),"Robin","Artist",[CommercialBrief.Capability],false,[],[]);
        var state=new MarketingSnapshot(1,"UTC",null,"Cafe",new(),[artist],[],[]) { MemberId=Guid.NewGuid() };
        var api=new Conversation(org,artist.Id,state.MemberId) { Product=true };
        await using var root=Services(api,new Realtime());
        CommercialEdit? draft=null;
        var parameters=new Dictionary<string,object?>
        {
            [nameof(CommercialStudio.OrganizationId)]=org,[nameof(CommercialStudio.State)]=state,
            [nameof(CommercialStudio.CampaignId)]=campaign,
            [nameof(CommercialStudio.Change)]=EventCallback.Factory.Create<CommercialEdit>(this,edit=>draft=edit)
        };
        await using(var renderer=new Panel(root,root.GetRequiredService<ILoggerFactory>()))
        {
            await renderer.Dispatcher.InvokeAsync(async()=>
            {
                await renderer.MountCommercial(parameters);
                Assert.False(api.PrivateRoom);
                await renderer.Click("Open storyboard with Robin");
                Assert.True(renderer.Disabled("Save storyboard"));
                await renderer.Click("product.png");
                await renderer.Click("Save storyboard");
                Assert.Equal("save",draft!.Command);
                Assert.All(draft.Scenes!,scene=>Assert.Equal(api.Asset,scene.PhotoId));
                Assert.Equal(15,draft.Scenes!.Sum(x=>x.Seconds));
                Assert.Equal("still",draft.Scenes!.Last().Motion);
                Assert.Empty(api.Requests);
            });
        }
        var board=new CommercialBoard(draft!.BoardId,campaign,artist.Id,draft.ConversationId,1280,720,draft.Scenes!);
        var request=board.Request(board.Scenes[0].Id,Guid.NewGuid());
        state.Board.Commercials.Add(board with { Approved=true,Pending=request });
        parameters[nameof(CommercialStudio.State)]=state with { CommercialProgress=[new(request.RequestId,"Ready to send")] };
        foreach(var attempt in new[]{1,2})
        {
            await using var panel=new Panel(root,root.GetRequiredService<ILoggerFactory>());
            await panel.Dispatcher.InvokeAsync(async()=>
            {
                await panel.MountCommercial(parameters);
                await panel.Click("Open storyboard with Robin");
                Assert.Equal(attempt-1,api.Requests.Count);
                await panel.Click("Send to Robin");
                var sent=api.Requests.Last();
                Assert.Equal(request.RequestId.ToString("N"),sent.IdempotencyKey);
                Assert.Equal(api.Asset,Assert.Single(sent.AttachmentMediaAssetIds!));
                Assert.Equal(request.ToMessage(),sent.Content);
                if (Environment.GetEnvironmentVariable("KAI_COMMERCIAL_PROOF") is { Length:>0 } dir)
                    await File.WriteAllTextAsync(Path.Combine(dir,"studio.txt"),sent.Content);
            });
        }
        Assert.Single(api.Requests.DistinctBy(x=>x.IdempotencyKey));
        Assert.Equal(0,api.WorkspaceWrites);
    }

    private sealed class Navigation : NavigationManager
    {
        public Navigation(Guid org) => Initialize("https://localhost/", $"https://localhost/organizations/{org}/marketing");
    }

    private sealed class Realtime : IAppRealtimeConnection
    {
        public event Action<AppRealtimeEventEnvelope>? EventReceived { add { } remove { } }
        public event Action? Reconnected;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Reconnect() => Reconnected?.Invoke();
    }

    private sealed class Conversation(Guid org,Guid person,Guid member):HttpMessageHandler
    {
        public Guid OrganizationId => org;
        public MarketingSnapshot? Snapshot { get; init; }
        public int WorkspaceWrites;
        public readonly Guid Asset=Guid.NewGuid();
        public readonly List<SendCommunicationMessageRequest> Requests=[];
        public bool PrivateRoom,ReadStream;
        public bool Product,Finished;
        public readonly Guid Result=Guid.NewGuid();
        private readonly Guid job=Guid.NewGuid();
        public bool Pending, LibraryInCurrentRoom;
        public int HistoryReads, TurnReads;
        private readonly Guid room=Guid.NewGuid();
        private Guid turn;
        private ChatTurnResponse? current;
        private readonly List<CommunicationHubMessageResponse> history=[];
        private static HttpResponseMessage Ok(object body)=>new(HttpStatusCode.OK){Content=JsonContent.Create(body)};
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var path=request.RequestUri!.AbsolutePath;
            var root=$"/api/organizations/{org}/communications/hub/chats";
            var now=DateTimeOffset.UtcNow;
            if (path == $"/api/core/organizations/{org}/marketing")
            {
                if (request.Method != HttpMethod.Get) WorkspaceWrites++;
                return Ok(Snapshot!);
            }
            if (request.Method == HttpMethod.Get && (path == $"/api/core/organizations/{org}/users" || path == "/api/agents/installations"))
                return Ok(Array.Empty<object>());
            if (path == "/api/media-assets/library" && request.Method == HttpMethod.Get)
            {
                Assert.Contains($"conversationId={room}",request.RequestUri!.Query);
                if (Product)
                {
                    Assert.Contains("requests=true",request.RequestUri.Query);
                    var output=new MediaAssetResponse(Result,"feed.png","image/png",45,new string('b',64),1080,1350,null,now) { Generated=true };
                    var other=output with { Id=Guid.NewGuid(), FileName="wrong.png" };
                    return Ok(new MediaLibraryPage([new(other,Guid.NewGuid(),room,"edit","",null),
                        new(other,job,Guid.NewGuid(),"edit","",null),new(output,job,room,"edit","",null)],[],false)
                    {
                        Requests=Requests.Count==0 ? [] : [new(job,history.Last().Id,Finished?"Succeeded":"Running",null)]
                    });
                }
                var file = new MediaAssetResponse(Asset,"cover.jpg","image/jpeg",43,new string('a',64),null,null,null,now);
                return Ok(new MediaLibraryPage([new(file,Guid.NewGuid(),LibraryInCurrentRoom ? room : Guid.NewGuid(),
                    "edit","owner",null)],[],false));
            }
            if(path==root && request.Method==HttpMethod.Post)
            {
                var chat=(await request.Content!.ReadFromJsonAsync<CreateCommunicationChatRequest>(ct))!;
                PrivateRoom=chat.IsPrivate && chat.IsDirect && chat.ParticipantOrganizationUserIds.SequenceEqual([person]);
                if (Product && history.Count==0)
                    history.Add(new(Guid.NewGuid(),1,room,member,"Me","Human","Source photo",now)
                    {
                        Attachments=[new(Guid.NewGuid(),Guid.NewGuid(),"product.png","image/png",43,new string('a',64)){ MediaAssetId=Asset }]
                    });
                return Ok(new CommunicationChatResponse(room,"Robin",null,true,true,false,false,now,
                    [new(member,"Me","Human",""),new(person,"Robin","Agent","")],null,null,0));
            }
            if(path==$"{root}/{room}/turns/{turn}" && request.Method==HttpMethod.Get)
            {
                TurnReads++;
                return Ok(current! with { Status=Pending ? "Running" : "Completed" });
            }
            if(path.EndsWith($"/{turn}/events") && request.Method==HttpMethod.Get)
            {
                ReadStream=true;
                if(history.Count==1)
                {
                    history.Add(new(Guid.NewGuid(),2,room,person,"Robin","Agent","Welcome to the café.",now,turn)
                    {
                        Attachments=[new(Guid.NewGuid(),Guid.NewGuid(),"cover.jpg","image/jpeg",43,new string('a',64)){ MediaAssetId=Asset }]
                    });
                }
                var trace=new ChatTurnTraceEventResponse(Guid.NewGuid(),turn,1,"output","chat.text","running","Response",
                    null,JsonSerializer.SerializeToElement(new {output="Welcome"}),"Restricted",null,now);
                return new(HttpStatusCode.OK){Content=new StringContent("data: "+JsonSerializer.Serialize(trace)+"\n")};
            }
            if(path!=$"{root}/{room}/messages") throw new InvalidOperationException(path);
            if(request.Method==HttpMethod.Get) { HistoryReads++; return Ok(history); }
            var send=(await request.Content!.ReadFromJsonAsync<SendCommunicationMessageRequest>(ct))!;
            Requests.Add(send);
            turn=Guid.NewGuid();
            var message=new CommunicationHubMessageResponse(Guid.NewGuid(),history.Count+1,room,member,"Me","Human",send.Content,now,turn);
            if (Product) message=message with { Attachments=history.First().Attachments };
            history.Add(message);
            current=new(turn,org,room,message.Id,null,"Queued",1,"",null,null,now,null,null,null,null,0)
                { TargetAgentOrganizationUserId=person };
            return Ok(new CommunicationMessageSendResponse(message,current));
        }
    }

#pragma warning disable BL0006 // Exercise the component's native button events.
    private sealed class Panel(IServiceProvider services,ILoggerFactory logs):StaticHtmlRenderer(services,logs)
    {
        // Run after-render callbacks so the simulated upload module can report readiness.
        protected override Task UpdateDisplayAsync(in RenderBatch batch) => Task.CompletedTask;
        public StudioChat Component {get;private set;}=default!;
        private int id;
        public Task Mount(Dictionary<string,object?> parameters)
        {
            Component=(StudioChat)InstantiateComponent(typeof(StudioChat));
            id=AssignRootComponentId(Component);
            return RenderRootComponentAsync(id,ParameterView.FromDictionary(parameters));
        }
        public Task MountCommercial(Dictionary<string,object?> parameters)
        {
            id=AssignRootComponentId(InstantiateComponent(typeof(CommercialStudio)));
            return RenderRootComponentAsync(id,ParameterView.FromDictionary(parameters));
        }
        public Task MountProduct(Dictionary<string,object?> parameters)
        {
            id=AssignRootComponentId(InstantiateComponent(typeof(ProductStudio)));
            return RenderRootComponentAsync(id,ParameterView.FromDictionary(parameters));
        }
        public Task MountWorkspace(Guid org)
        {
            id = AssignRootComponentId(InstantiateComponent(typeof(MarketingStudio)));
            return RenderRootComponentAsync(id, ParameterView.FromDictionary(
                new Dictionary<string,object?> { [nameof(MarketingStudio.OrganizationId)] = org }));
        }
        private IEnumerable<int> Descendants(int root)
        {
            yield return root;
            var tree = GetCurrentRenderTreeFrames(root);
            foreach (var frame in tree.Array.Take(tree.Count).Where(f => f.FrameType == RenderTreeFrameType.Component))
                foreach (var child in Descendants(frame.ComponentId)) yield return child;
        }
        public StudioChat Chat => Descendants(id).SelectMany(node =>
        {
            var frames = GetCurrentRenderTreeFrames(node);
            return frames.Array.Take(frames.Count).Where(f => f.FrameType == RenderTreeFrameType.Component)
                .Select(f => f.Component).OfType<StudioChat>();
        }).Single();

        public Task Show(bool open) => RenderRootComponentAsync(id, ParameterView.FromDictionary(
            new Dictionary<string,object?> { [nameof(StudioChat.Open)] = open }));
        public Task ChangeCampaign() => RenderRootComponentAsync(id, ParameterView.FromDictionary(
            new Dictionary<string,object?> { [nameof(StudioChat.CampaignId)] = Guid.NewGuid() }));
        public bool Disabled(string label) => Button(label).Any(x=>x.FrameType==RenderTreeFrameType.Attribute && x.AttributeName=="disabled" && x.AttributeValue is true);
        private RenderTreeFrame[] Button(string label)
        {
            var seen=new List<string>();
            foreach (var node in Descendants(id))
            {
                var frames=GetCurrentRenderTreeFrames(node);
                for(var i=0;i<frames.Count;i++)
                {
                    var f=frames.Array[i];
                    if(f.FrameType!=RenderTreeFrameType.Element || f.ElementName!="button") continue;
                    var button=frames.Array.Skip(i+1).Take(f.ElementSubtreeLength-1).ToArray();
                    var text=string.Concat(button.Where(x=>x.FrameType is RenderTreeFrameType.Text or RenderTreeFrameType.Markup)
                        .Select(x=>x.FrameType==RenderTreeFrameType.Text ? x.TextContent : x.MarkupContent)).Trim();
                    seen.Add(text);
                    if(text==label || button.Any(x=>x.FrameType==RenderTreeFrameType.Attribute && x.AttributeName=="title" && Equals(x.AttributeValue,label))) return button;
                }
            }
            throw new InvalidOperationException($"Button missing {label} among {string.Join(" / ",seen)}");
        }
        public async Task Click(string label)
        {
            var button=Button(label);
            Assert.False(Disabled(label));
            var click=Assert.Single(button,x=>x.FrameType==RenderTreeFrameType.Attribute && x.AttributeName=="onclick");
            await DispatchEventAsync(click.AttributeEventHandlerId,null!,new MouseEventArgs());
        }
    }
#pragma warning restore BL0006
}
