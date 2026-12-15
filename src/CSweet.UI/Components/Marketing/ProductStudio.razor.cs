using System.Net.Http.Json;
using CSweet.Contracts.Communications;
using CSweet.Contracts.GenAi;
using CSweet.Contracts.Marketing;
using CSweet.Contracts.Realtime;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;

namespace CSweet.UI.Components.Marketing;

public partial class ProductStudio : IDisposable
{
    [Inject] private AgentConversationService Conversations { get; set; } = default!;
    [Inject] private IAppRealtimeConnection Realtime { get; set; } = default!;
    [Inject] private IGenAiProviderApiClient MediaApi { get; set; } = default!;
    [Inject] private HttpClient Http { get; set; } = default!;
    [Parameter, EditorRequired] public Guid OrganizationId { get; set; }
    [Parameter, EditorRequired] public MarketingSnapshot State { get; set; } = default!;
    [Parameter] public Guid CampaignId { get; set; }
    [Parameter] public Guid PostId { get; set; }
    [Parameter, EditorRequired] public BrandKit Brand { get; set; } = default!;
    [Parameter] public EventCallback<MediaAssetResponse> Apply { get; set; }

    private sealed class Layout(string name,int width,int height,bool selected=false)
    {
        public string Name => name;
        public int Width => width;
        public int Height => height;
        public bool Selected { get; set; } = selected;
        public string Fit { get; set; } = "contain";
        public int X { get; set; } = 50;
        public int Y { get; set; } = 50;
        public string Headline { get; set; } = "";
        public string Action { get; set; } = "";
        public string Color { get; set; } = "#302347";
        public bool Top { get; set; }
        public bool HasCopy => !string.IsNullOrWhiteSpace(Headline+Action);
        public string Ink
        {
            get
            {
                var c = Convert.FromHexString(Color[1..]);
                return c[0]*299+c[1]*587+c[2]*114 >= 145000 ? "#151426" : "white";
            }
        }
        public ProductPlacement Export() => new(width,height,Fit,X,Y,Headline.Trim(),Action.Trim(),Color[1..],Top);
        public string TextSize(string text,int max) =>
            FormattableString.Invariant($"{Math.Min(max,width*88/(100*Math.Max(1,text.Trim().Length)))*100d/width:0.###}cqw");
    }
    private readonly Layout[] layouts = [new("Feed",1080,1350,true), new("Square",1080,1080),
        new("Story",1080,1920), new("Landscape",1920,1080)];
    private Layout active = null!;
    private IEnumerable<Layout> Selected => layouts.Where(x => x.Selected);
    private IEnumerable<MarketingAgent> Artists => State.Agents.Where(a => a.Skills.Contains(ProductPhotoBrief.Capability));
    private MarketingAgent? Artist => Artists.FirstOrDefault(a => a.Id == recipient);
    private Guid recipient;
    private AgentConversation? conversation;
    private readonly CancellationTokenSource life = new();
    private int revision;
    private bool busy, uploading, styled, guide=true, original, repeat;
    private string scene="", preserve="", style="";
    private string? error, notice;
    private sealed record Photo(Guid Id,string Name);
    private sealed record Review(Photo Source,ProductPhotoBrief Brief,string Wire,Guid Artist);
    private Review? review;
    private Photo? source;
    private Photo[] photos=[];
    private sealed record Attempt(Guid Id,string Wire,ProductPhotoBrief Brief,Photo Input,string? Reply,
        LibraryRequest? Job,MediaAssetResponse[] Outputs);
    private Attempt[] attempts=[];
    private bool Duplicate => review != null && attempts.Any(a=>a.Input.Id==review.Source.Id && a.Wire==review.Wire);
    private string Url(Guid id) => MediaApi.MediaContentUrl(id,OrganizationId,true);
    private static bool Image(string type) => type is "image/png" or "image/jpeg" or "image/webp";

    protected override void OnInitialized()
    {
        active=layouts[0];
        Realtime.EventReceived += Hint;
        Realtime.Reconnected += Reconnect;
    }
    protected override void OnParametersSet()
    {
        if (Artist == null) Choose(Artists.FirstOrDefault()?.Id ?? Guid.Empty);
    }
    private void Choose(Guid id)
    {
        revision++;
        recipient=id;
        conversation=null;
        source=null; photos=[]; attempts=[]; review=null;
        error=notice=null; busy=uploading=false;
    }
    private async Task Open()
    {
        if (busy || Artist == null) return;
        busy=true;
        var chat=conversation=Conversations.Create(OrganizationId,State.MemberId,recipient);
        try
        {
            await chat.OpenAsync(life.Token);
            if (chat==conversation) await Refresh();
        }
        catch (Exception) { if (chat==conversation) error="Could not open the private conversation. Check the artist's access and try again."; }
        finally { if (chat==conversation) busy=false; }
    }

    private void Hint(AppRealtimeEventEnvelope e)
    {
        if (e.OrganizationId==OrganizationId && conversation?.ChatId is Guid room &&
            (e.Subject==CommunicationEvents.Subject(OrganizationId,room) || e.EventType.Contains("media.",StringComparison.Ordinal)
                || e.EventType is AppRealtimeEvents.NotificationCreated or AppRealtimeEvents.NotificationUpdated))
            Reconnect();
    }
    private void Reconnect()
    {
        if (life.IsCancellationRequested || conversation?.ChatId==null) return;
        _=InvokeAsync(async () => { await Refresh(); if (!life.IsCancellationRequested) StateHasChanged(); });
    }

    private async Task Refresh()
    {
        if (conversation?.ChatId is not Guid room) return;
        var stamp=++revision;
        try
        {
            var messages=await conversation.ReadRecentAsync(60,life.Token);
            var library=await Http.GetFromJsonAsync<MediaLibraryPage>(
                $"api/media-assets/library?organizationId={OrganizationId}&conversationId={room}&requests=true",life.Token);
            if (stamp!=revision || library==null) return;
            photos=messages.SelectMany(x=>x.Attachments).Where(a=>a.MediaAssetId.HasValue && Image(a.ContentType))
                .Select(a=>new Photo(a.MediaAssetId!.Value,a.FileName)).DistinctBy(a=>a.Id).ToArray();
            var recent=new List<Attempt>();
            foreach (var message in messages.Where(m=>m.SenderOrganizationUserId==State.MemberId &&
                         m.Content.StartsWith(ProductPhotoBrief.Prefix,StringComparison.Ordinal)))
            {
                ProductPhotoBrief brief;
                try { brief=ProductPhotoBrief.Parse(message.Content); }
                catch (ArgumentException) { continue; }
                if (brief.CampaignId!=CampaignId || (brief.PostId.HasValue && brief.PostId!=PostId) ||
                    message.Attachments.Count!=1 || message.Attachments[0].MediaAssetId is not Guid id ||
                    !Image(message.Attachments[0].ContentType)) continue;
                var job=library.Requests.FirstOrDefault(j=>j.MessageId==message.Id);
                var reply=message.ChatTurnId is Guid turn ? messages.FirstOrDefault(x=>x.ChatTurnId==turn &&
                    x.SenderOrganizationUserId==recipient)?.Content : null;
                var files=job?.Status=="Succeeded" ? library.Items.Where(x=>x.ConversationId==room &&
                    x.JobId==job.JobId && x.Asset.ContentType=="image/png" &&
                    brief.Layouts.Any(l=>l.Width==x.Asset.Width && l.Height==x.Asset.Height))
                    .Select(x=>x.Asset).DistinctBy(x=>x.Id).ToArray() : [];
                recent.Add(new(message.Id,message.Content,brief,new(id,message.Attachments[0].FileName),reply,job,files));
            }
            attempts=recent.ToArray();
            error=null;
        }
        catch (Exception)
        {
            if (stamp!=revision) return;
            attempts=[]; photos=[];
            error="Could not verify recent requests. Refresh before sending or choosing media.";
        }
    }
    private void Uploaded(ConversationMediaUploaded e)
    {
        if (e.OrganizationId!=OrganizationId || e.ConversationId!=conversation?.ChatId) return;
        if (!Image(e.Asset.ContentType)) { error="Choose a PNG, JPEG or WebP product photo."; return; }
        Select(new(e.Asset.Id,e.Asset.FileName));
    }
    private void UploadState(ConversationUploadState e)
    {
        if (e.OrganizationId==OrganizationId && e.ConversationId==conversation?.ChatId) uploading=e.Pending;
    }
    private void Select(Photo photo)
    {
        source=photo; original=false; review=null; error=notice=null;
    }
    private void Edit(Layout layout)
    {
        active=layout;
        layout.Selected=true;
        original=false;
    }
    private void Toggle(Layout layout)
    {
        if (!layout.Selected) Edit(layout);
        else if (Selected.Count()>1)
        {
            layout.Selected=false;
            if (active==layout) Edit(Selected.First());
        }
    }
    private void Revise(MediaAssetResponse asset)
    {
        Select(new(asset.Id,asset.FileName));
        styled=false;
        foreach (var item in layouts) item.Headline=item.Action="";
        notice="Reference selected. Existing text in a finished image stays in the picture.";
    }
    private void Copy()
    {
        foreach (var item in Selected)
            (item.Headline,item.Action,item.Color,item.Top)=(active.Headline,active.Action,active.Color,active.Top);
    }
    private void Prepare()
    {
        if (source==null || uploading || Artist==null || busy) return;
        var brief=new ProductPhotoBrief(styled?"styled":"original",Selected.Select(l=>l.Export()).ToArray(),
            styled?scene.Trim():"",styled?preserve.Trim():"",styled?style.Trim():"",CampaignId,PostId==default?null:PostId);
        error=notice=null;
        repeat=false;
        try { review=new(source,brief,brief.ToMessage(),recipient); }
        catch (ArgumentException e) { error=e.Message; }
    }
    private async Task Send()
    {
        if (review is not { } request || request.Artist!=Artist?.Id || request.Source!=source ||
            busy || uploading || conversation?.ChatId==null || (Duplicate && !repeat)) return;
        var chat=conversation;
        busy=true;
        try
        {
            await Refresh();
            if (chat!=conversation || review!=request || error!=null || (Duplicate && !repeat)) return;
            await chat.SendAsync(request.Wire,[request.Source.Id],life.Token);
            if (chat!=conversation) return;
            review=null;
            notice="Request sent. You can keep editing while the artist works. Results also appear in the private conversation.";
            await Refresh();
        }
        catch (Exception)
        {
            if (chat==conversation) error="Send unconfirmed. Check the private conversation before retrying this request.";
        }
        finally { if (chat==conversation) busy=false; }
    }
    public void Dispose()
    {
        revision++;
        conversation=null;
        Realtime.EventReceived-=Hint;
        Realtime.Reconnected-=Reconnect;
        life.Cancel();
        life.Dispose();
    }
}
