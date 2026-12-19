using CSweet.Contracts.Marketing;
using CSweet.Contracts.GenAi;
using CSweet.Contracts.Realtime;
using CSweet.Contracts.Communications;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;

namespace CSweet.UI.Components.Marketing;

public partial class CommercialStudio : IDisposable
{
    [Inject] private AgentConversationService Conversations { get; set; }=default!;
    [Inject] private IGenAiProviderApiClient MediaApi { get; set; }=default!;
    [Inject] private IAppRealtimeConnection Events { get; set; }=default!;
    [Parameter,EditorRequired] public Guid OrganizationId { get; set; }
    [Parameter,EditorRequired] public Guid CampaignId { get; set; }
    [Parameter,EditorRequired] public MarketingSnapshot State { get; set; }=default!;
    [Parameter] public EventCallback<CommercialEdit> Change { get; set; }
    [Parameter] public EventCallback Refresh { get; set; }
    [Parameter] public EventCallback<Guid> Apply { get; set; }
    private IEnumerable<MarketingAgent> Artists=>State.Agents.Where(x=>x.Skills.Contains(CommercialBrief.Capability));
    private MarketingAgent? Artist=>Artists.FirstOrDefault(a=>a.Id==recipient);
    private CommercialBoard? Board=>State.Board.Commercials.SingleOrDefault(b=>b.CampaignId==CampaignId && b.ArtistId==recipient);
    private CommercialProgress? Status=>State.CommercialProgress.FirstOrDefault(x=>x.RequestId==Board?.Pending?.RequestId);
    private readonly CancellationTokenSource life=new();
    private readonly List<(Guid Id,string Name)> photos=[];
    private AgentConversation? chat;
    private Guid recipient,boardId;
    private Guid? sent;
    private int width=1280,height=720,active,playhead;
    private CommercialScene[] scenes=[];
    private CommercialScene Scene=>scenes[active];
    private int Total=>scenes.Sum(s=>s.Seconds);
    private int Start(int index)=>scenes.Take(index).Sum(s=>s.Seconds);
    private bool Dirty=>Board==null || Board.Width!=width || Board.Height!=height || !Board.Scenes.SequenceEqual(scenes);
    private bool busy,uploading,playing;
    private bool Blocked=>busy || uploading;
    private string? error;
    private string Url(Guid id)=>MediaApi.MediaContentUrl(id,OrganizationId,true);
    private string Ratio=>$"aspect-ratio:{width}/{height};max-width:calc(390px * {width} / {height})";

    protected override void OnInitialized()
    {
        Events.EventReceived+=Hint;
        Events.Reconnected+=Reconnect;
    }
    protected override void OnParametersSet()
    {
        if (Artist==null) Choose(Artists.FirstOrDefault()?.Id??Guid.Empty);
        if (Board?.Pending==null) sent=null;
    }
    private void Choose(Guid artist)
    {
        recipient=artist;
        chat=null;
        photos.Clear();
        scenes=[];
        busy=uploading=playing=false;
        error=null;
        sent=null;
    }
    private void ResetBoard()
    {
        var b=Board;
        boardId=b?.Id??Guid.NewGuid();
        width=b?.Width??1280;
        height=b?.Height??720;
        scenes=b?.Scenes.ToArray()??[
            new(Guid.NewGuid(),"Opening",Guid.Empty,5,"subtle","Slow camera push towards the product."),
            new(Guid.NewGuid(),"Demonstration",Guid.Empty,5,"balanced","Reveal the key detail in use. Keep the product centered."),
            new(Guid.NewGuid(),"End card",Guid.Empty)];
        foreach(var s in scenes)
            if (s.PhotoId!=Guid.Empty && !photos.Any(p=>p.Id==s.PhotoId)) photos.Add((s.PhotoId,s.Name));
        Select(0);
    }
    private async Task Open()
    {
        if (Blocked || Artist==null) return;
        busy=true;
        var next=Conversations.Create(OrganizationId,State.MemberId,recipient);
        chat=next;
        try
        {
            var id=await next.OpenAsync(life.Token);
            if (next!=chat) return;
            if (Board!=null && Board.ConversationId!=id) throw new InvalidOperationException();
            var messages=await next.ReadRecentAsync(60,life.Token);
            if (next!=chat) return;
            photos.AddRange(messages.SelectMany(x=>x.Attachments).Where(a=>a.MediaAssetId.HasValue &&
                a.ContentType is "image/png" or "image/jpeg" or "image/webp")
                .DistinctBy(a=>a.MediaAssetId).Select(a=>(a.MediaAssetId!.Value,a.FileName)));
            ResetBoard();
            error=null;
        }
        catch (Exception)
        {
            if (next==chat) { error="Could not verify this artist's private conversation. Reopen it to continue."; busy=false; chat=null; }
        }
        finally { if (next==chat) busy=false; }
    }
    private void Hint(AppRealtimeEventEnvelope e)
    {
        if (e.OrganizationId==OrganizationId && chat?.ChatId is Guid id &&
            (e.Subject==CommunicationEvents.Subject(OrganizationId,id) || e.EventType.Contains("media.",StringComparison.Ordinal) ||
             e.EventType is AppRealtimeEvents.NotificationCreated or AppRealtimeEvents.NotificationUpdated)) Reconnect();
    }
    private void Reconnect()
    {
        if (!life.IsCancellationRequested && Board?.Pending!=null) _=InvokeAsync(()=>Refresh.InvokeAsync());
    }
    private void UploadState(ConversationUploadState e)
    {
        if (e.OrganizationId==OrganizationId && chat?.ChatId==e.ConversationId) uploading=e.Pending;
    }
    private void Uploaded(ConversationMediaUploaded e)
    {
        if (e.OrganizationId!=OrganizationId || e.ConversationId!=chat?.ChatId) return;
        var a=e.Asset;
        if (a.ContentType is not ("image/png" or "image/jpeg" or "image/webp"))
        { error="Choose an image for this shot."; return; }
        if (!photos.Any(p=>p.Id==a.Id)) photos.Insert(0,(a.Id,a.FileName));
        Photo(a.Id);
    }
    private void Photo(Guid id)
    {
        error=null;
        if (scenes.All(s=>s.PhotoId==Guid.Empty))
            scenes=scenes.Select(s=>s with { PhotoId=id }).ToArray();
        else scenes[active]=Scene with { PhotoId=id };
    }
    private void Select(int index)
    {
        playing=false;
        active=index;
        playhead=Start(index);
    }
    private void Move(int delta)
    {
        var to=active+delta;
        if (to<0 || to>=scenes.Length-1 || active==scenes.Length-1) return;
        (scenes[active],scenes[to])=(scenes[to],scenes[active]);
        Select(to);
    }
    private void Add()
    {
        scenes=[..scenes[..^1],new(Guid.NewGuid(),"Detail",Scene.PhotoId,5,"subtle","A close look at the product."),scenes[^1]];
        Select(scenes.Length-2);
    }
    private void Remove()
    {
        scenes=scenes.Where(x=>x.Id!=Scene.Id).ToArray();
        Select(0);
    }
    private void Scrub(int second)
    {
        playhead=Math.Clamp(second,0,Total);
        active=Enumerable.Range(0,scenes.Length).Last(i=>Start(i)<=playhead);
    }
    private int playback;
    private async Task Play()
    {
        if (playing) { playing=false; return; }
        var token=++playback;
        if (playhead>=Total) Scrub(0);
        playing=true;
        try
        {
            while (playing && playhead<Total)
            {
                await Task.Delay(1000,life.Token);
                if (!playing || token!=playback) return;
                Scrub(playhead+1);
                StateHasChanged();
            }
            playing=false;
        }
        catch (OperationCanceledException) { }
    }
    private void Update(CommercialScene scene)
    {
        scenes[active]=scene;
        Select(active);
    }
    private void Motion(string motion) => Update(Scene with { Motion=motion,
        Direction=motion=="still" ? "" : Scene.Direction=="" ? "Slow push toward the product." : Scene.Direction });
    private void Format(int w,int h) { width=w; height=h; }
    private async Task Commit(string command,Guid? shot=null)
    {
        if (Blocked || chat?.ChatId is not Guid room) return;
        busy=true;
        playing=false;
        error=null;
        try
        {
            await Change.InvokeAsync(new(command,boardId,recipient,room,width,height,
                command=="save"?scenes.ToArray():null,shot,Board?.Pending?.RequestId));
        }
        finally { busy=false; }
    }
    private async Task Send()
    {
        if (Blocked || Board?.Pending is not { } request || Board.ConversationId!=chat?.ChatId ||
            Status?.Status!="Ready to send" || sent==request.RequestId || Artist==null) return;
        busy=true;
        try
        {
            await chat!.SendAsync(request.ToMessage(),request.Parts.Select(p=>p.AssetId).ToArray(),life.Token,request.RequestId);
            sent=request.RequestId;
            error=null;
        }
        catch (Exception) { error="Send unconfirmed. Refresh first. Resending this brief uses the same request ID."; }
        finally { busy=false; }
        await Refresh.InvokeAsync();
    }
    public void Dispose()
    {
        Events.EventReceived-=Hint;
        Events.Reconnected-=Reconnect;
        chat=null;
        life.Cancel();
        life.Dispose();
    }
}
