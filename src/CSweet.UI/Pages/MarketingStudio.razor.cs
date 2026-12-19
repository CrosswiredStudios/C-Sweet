using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Contracts.Marketing;
using CSweet.Contracts.Realtime;
using CSweet.UI.Components.Marketing;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace CSweet.UI.Pages;

public partial class MarketingStudio : IDisposable
{
    [Parameter] public Guid OrganizationId { get; set; }
    [SupplyParameterFromQuery(Name="view")] public string? View { get; set; }
    [SupplyParameterFromQuery(Name="campaign")] public Guid? Requested { get; set; }
    private string Url => $"api/core/organizations/{OrganizationId}/marketing";
    private Guid org;
    private string tab = "Overview";
    private static readonly (string View, string Icon)[] Primary =
    [
        ("Overview", Icons.Material.Outlined.Dashboard),
        ("Campaigns", Icons.Material.Outlined.Flag),
        ("Content", Icons.Material.Outlined.Layers),
        ("Calendar", Icons.Material.Outlined.CalendarMonth),
        ("Results", Icons.Material.Outlined.Insights)
    ];
    private static readonly (string View, string Label, string Icon)[] More =
    [
        ("Inbox", "Inbox", Icons.Material.Outlined.Inbox),
        ("Research", "Research", Icons.Material.Outlined.Search),
        ("Brand", "Brand kit", Icons.Material.Outlined.Palette),
        ("Controls", "Publishing controls", Icons.Material.Outlined.Tune)
    ];
    private static readonly string[] Tabs = [..Primary.Select(x => x.View), ..More.Select(x => x.View), "Campaign", "Review", "Media"];
    private string Group => tab switch
    {
        "Review" or "Media" => "Content",
        "Campaign" => "Campaigns",
        _ => More.Any(x => x.View == tab) ? "More" : tab
    };
    private string PolicyLabel => Board.Policy.Paused ? "Paused" : Board.Policy.Mode switch
    {
        "Reviewed" => "Approval required", "Draft" => "Drafts only", "Advisory" => "Advice only",
        "Managed" => "Batch review", "Budget" => "Budget limits", _ => Board.Policy.Mode
    };
    private bool chatOpen, menuOpen;
    private Guid? reviewId;
    private Action? undo;
    private bool CanUndo => undo != null;
    private IEnumerable<CampaignPost> ReviewPosts => Posts.OrderByDescending(p => p.Id == reviewId)
        .ThenByDescending(p => p.Stage == "Review").ThenBy(p => p.Due);
    private CampaignPost ContextPost => tab == "Review" ? ReviewPosts.FirstOrDefault() ?? draft : draft;
    private void CloseMenu() => menuOpen = false;
    private void HandleKey(KeyboardEventArgs e)
    {
        if (e.Key == "Escape") CloseMenu();
    }
    private void ToggleChat() => chatOpen = !chatOpen;
    private async Task Pause()
    {
        CloseMenu();
        await Run(new(0,"pause"));
    }
    private void Ask(Guid? teammate = null)
    {
        chatOpen = true;
        if (teammate.HasValue) chat?.SelectTeammate(teammate.Value);
    }
    private void Prepare(string request)
    {
        Ask();
        chat?.Prepare(request);
    }
    private void NavigateHome(string next)
    {
        Go(next);
        if (next == "Review" && Posts.Any(p => p.Stage == "Review") && state!.Agents.Length > 0) Ask();
    }
    private void FollowUp(StudioEntry item) => OpenCampaign(item.CampaignId, item.Kind == "Inbox" ? "Inbox" : "Research");
    private void Inspect(CampaignPost post)
    {
        OpenCampaign(post.CampaignId,"Review");
        reviewId = post.Id;
    }
    private void Refine(CampaignPost post)
    {
        Edit(post);
        Ask();
    }
    private void Undo()
    {
        undo?.Invoke();
        undo = null;
        notice = "Previous draft restored.";
    }
    private string Original(string field) => field switch
    {
        "Campaign brief" => plan.Brief, "Creative brief" => ContextPost.Creative, "Caption" => ContextPost.Caption,
        "Brand voice" => brand.Voice, "Working note" => notes?.Detail ?? "", _ => ""
    };
    private MarketingSnapshot? state;
    private MarketingBoard Board => state!.Board;
    private Campaign? Current => Board.Campaigns.Find(c => c.Id == plan.Id);
    private Campaign plan = new();
    private CampaignPost draft = new();
    private BrandKit brand = new();
    private MarketingPolicy policy = new();
    private DateTime localTime;
    private DateOnly week;
    private DateOnly? until;
    private string? error, notice;
    private bool busy, conflict, changed, rights, batchRights;
    private string evidence = "";
    private Guid? checking;
    private string? lastView;
    private Guid? lastCampaign;
    private StudioChat? chat;
    private readonly CancellationTokenSource stop = new();
    private IEnumerable<CampaignPost> Posts => Board.Posts.Where(p => p.CampaignId == plan.Id);
    private IEnumerable<LinkReport> Links => state!.Reports.Where(p => p.CampaignId == plan.Id);
    private DateTime Local(DateTimeOffset utc) => TimeZoneInfo.TryFindSystemTimeZoneById(state?.Zone ?? "UTC",out var zone) ?
        TimeZoneInfo.ConvertTime(utc,zone).DateTime : utc.UtcDateTime;
    private DateOnly Today => DateOnly.FromDateTime(Local(DateTimeOffset.UtcNow));
    private string Money(decimal amount) => $"{Board.Policy.Currency} {amount:N2}";
    private static string Clip(string? text,int max = 80) => text?.Length > max ? text[..max]+"…" : text ?? "";
    private string Target => tab switch { "Content" or "Review" or "Media" => "Caption", "Brand" => "Brand voice",
        "Research" or "Inbox" => "Working note", _ => "Campaign brief" };
    private StudioNotebook? notes;
    private string Context => JsonSerializer.Serialize(new { company = state!.Company, brand,
        campaign = new { plan.Name, plan.Goal, plan.Customers, plan.Ends, plan.Budget, plan.Brief, Board.Policy.Currency },
        selected = Target, draft = new { ContextPost.Channel, ContextPost.Caption, ContextPost.Creative, ContextPost.MediaName },
        results = CampaignNumbers.For(state,plan.Id), reference = tab is "Research" or "Inbox" ? notes?.Reference : null });
    private void Go(string next)
    {
        CloseMenu();
        undo = null;
        reviewId = null;
        tab = next;
        if (tab == "Media") chatOpen = true;
        error = notice = null;
        checking = null; rights = batchRights = false;
    }
    private void Select(Guid id)
    {
        undo = null; notice = null; checking = reviewId = null; rights = batchRights = false;
        plan = Board.Campaigns.FirstOrDefault(x => x.Id == id) is { } selected ?
            selected with {} : new() { Ends = Today.AddDays(30), Goal = brand.Goals };
        week = Today;
        Edit(new(),false);
    }
    private void OpenCampaign(Guid id,string view)
    {
        if (id != plan.Id || id == default) Select(id);
        Go(view);
    }
    private void Edit(CampaignPost item,bool open = true)
    {
        commercials = products = false; undo = null;
        draft = item with {};
        localTime = item.Due == default ? Local(DateTimeOffset.UtcNow).Date.AddDays(1).AddHours(10) : Local(item.Due);
        if (open) Go("Content");
    }
    private void BeginPostEdit()
    {
        // Keep the selected review item as the source. Published work can only be reused as a fresh draft.
        if (tab == "Review" && ReviewPosts.FirstOrDefault() is { } post)
        {
            if (post.Editable) Edit(post);
            else Repurpose(post);
        }
        else Go("Content");
    }
    private void Repurpose(CampaignPost post) => Edit(new()
    {
        Caption=post.Caption, Creative=post.Creative, MediaId=post.MediaId,
        MediaName=post.MediaName, Format=post.Format, Generated=post.Generated
    });
    private void Apply((string Field,string Value) edit)
    {
        var original = Original(edit.Field);
        switch (edit.Field)
        {
            case "Working note" when notes != null && tab is "Research" or "Inbox":
                notes.Apply(edit.Value);
                undo = () => notes.Apply(original);
                break;
            case "Brand voice":
                Go("Brand");
                brand.Voice = edit.Value;
                undo = () => brand.Voice = original;
                break;
            case "Campaign brief":
                Go("Campaign");
                plan.Brief = edit.Value;
                undo = () => plan.Brief = original;
                break;
            case "Caption":
                BeginPostEdit();
                draft.Caption = edit.Value;
                undo = () => draft.Caption = original;
                break;
            case "Creative brief":
                BeginPostEdit();
                draft.Creative = edit.Value;
                undo = () => draft.Creative = original;
                break;
            default: return;
        }
        notice = "Added to the editor. Review and save when ready.";
    }
    private bool products,commercials;
    private Task ChangeCommercial(CommercialEdit change) =>
        Run(new(0,"commercial",CampaignId:plan.Id,Commercial:change));
    private async Task UseCommercial(Guid id)
    {
        var target=draft;
        if (await Lookup(id) is { ContentType:"video/mp4", Generated:true } file && ReferenceEquals(target,draft) &&
            Board.Commercials.Any(x=>x.CampaignId==plan.Id && x.CurrentCut==id && x.ApprovedCut==id))
        {
            commercials=false;
            SetMedia(id,file.FileName,file.ContentType,true);
        }
    }

    private void UseProduct(CSweet.Contracts.GenAi.MediaAssetResponse asset)
    {
        products = false;
        SetMedia(asset.Id,asset.FileName,asset.ContentType,true);
    }

    private void SetMedia(Guid id,string name,string format,bool generated)
    {
        BeginPostEdit();
        var previous = (draft.MediaId,draft.MediaName,draft.Format,draft.Generated);
        (draft.MediaId,draft.MediaName,draft.Format,draft.Generated) = (id,name,format,generated);
        undo = () => (draft.MediaId,draft.MediaName,draft.Format,draft.Generated) = previous;
        notice = generated ? "AI-generated media added. Verify product details and disclosure before saving."
            : "Media added to the editor. Check the file and any disclosure requirements before saving.";
    }

    private async Task<CSweet.Contracts.GenAi.MediaAssetResponse?> Lookup(Guid id)
    {
        try
        {
            var asset = await Http.GetFromJsonAsync<CSweet.Contracts.GenAi.MediaAssetResponse>(
                $"api/media-assets/{id}?organizationId={OrganizationId}",stop.Token);
            if (asset?.Id == id) return asset;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException) { }
        notice = "Could not verify access to that file. Refresh the media library.";
        return null;
    }

    private async Task RestoreVersion(PostVersion v)
    {
        var target = draft;
        var media = v.MediaId is Guid id ? await Lookup(id) : null;
        if (!ReferenceEquals(target,draft) || v.MediaId != media?.Id) return;
        var previous = (draft.Caption,draft.MediaId,draft.MediaName,draft.Format,draft.Generated);
        (draft.Caption,draft.MediaId,draft.MediaName,draft.Format,draft.Generated) =
            (v.Caption,v.MediaId,media?.FileName,media?.ContentType,media != null && (v.Generated || media.Generated));
        undo = () => (draft.Caption,draft.MediaId,draft.MediaName,draft.Format,draft.Generated) = previous;
        notice = "Restored the caption and media in the editor.";
    }

    private async Task UseAsset((Guid Id,string Name,string Format,bool Logo) asset)
    {
        if (asset.Logo)
        {
            Go("Brand");
            var previous = brand.Logo;
            brand.Logo = asset.Id;
            undo = () => brand.Logo = previous;
        }
        else
        {
            var target = (org,plan.Id,tab,reviewId);
            var post = draft;
            if (await Lookup(asset.Id) is { } file && target == (org,plan.Id,tab,reviewId) && ReferenceEquals(post,draft))
                SetMedia(file.Id,file.FileName,file.ContentType,file.Generated);
        }
    }
    private void Init()
    {
        brand = Board.Brand with {};
        policy = Board.Policy with {};
        until = policy.Until is {} expiry ? DateOnly.FromDateTime(expiry.UtcDateTime) : null;
        chatOpen = false;
        var pending = Board.Posts.Where(p => p.Stage == "Review").MinBy(p => p.Due);
        Select(Requested ?? pending?.CampaignId ?? Board.Campaigns.FirstOrDefault()?.Id ?? default);
        Go(Tabs.FirstOrDefault(t => t.Equals(View,StringComparison.OrdinalIgnoreCase)) ?? "Overview");
    }
    protected override void OnInitialized()
    {
        Realtime.EventReceived += Hint;
        Realtime.Reconnected += Refresh;
    }
    protected override async Task OnParametersSetAsync()
    {
        if (org != OrganizationId)
        {
            org = OrganizationId; state=null; error=null; changed=busy=conflict=false;
            await Load(true);
            if (RendererInfo.IsInteractive && !stop.IsCancellationRequested) await Realtime.StartAsync(stop.Token);
        }
        else if (state != null && (lastView != View || lastCampaign != Requested)) Init();
        lastView=View; lastCampaign=Requested;
    }
    private void Hint(AppRealtimeEventEnvelope e)
    {
        if (org == e.OrganizationId && e.EventType == PublicationQueue.Changed) Refresh();
    }
    private void Refresh() => _ = InvokeAsync(async () => { await Load(false); StateHasChanged(); });
    private async Task Load(bool reset)
    {
        if (busy) { changed = true; return; }
        var requestOrg = org;
        try
        {
            using var response = await Http.GetAsync(Url,stop.Token);
            if (requestOrg != org) return;
            if ((int)response.StatusCode == 403) { error="The business owner manages this workspace."; state=null; return; }
            response.EnsureSuccessStatusCode();
            var fresh = await response.Content.ReadFromJsonAsync<MarketingSnapshot>(stop.Token);
            if (requestOrg != org || fresh == null || fresh.Revision < state?.Revision) return;
            if (busy) { changed = true; return; }
            if (!reset && state != null && fresh.Revision != state.Revision)
            {
                // Only auto-merge delivery updates. Never silently rebase a draft over edits from another tab.
                var old = state.Board;
                if (old.Brand != fresh.Board.Brand || old.Policy != fresh.Board.Policy ||
                    JsonSerializer.Serialize(old.Campaigns) != JsonSerializer.Serialize(fresh.Board.Campaigns) ||
                    draft.Id != default && JsonSerializer.Serialize(old.Posts.Find(x=>x.Id==draft.Id)) !=
                    JsonSerializer.Serialize(fresh.Board.Posts.Find(x=>x.Id==draft.Id)))
                {
                    conflict=true; return;
                }
                rights=batchRights=false; checking=null;
            }
            state=fresh;
            if (reset) { conflict=false; Init(); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch { if (requestOrg == org) error="Unable to refresh marketing. Check your connection and reload."; }
    }
    private async Task<bool> Run(MarketingAction action)
    {
        if (busy || state == null || conflict) return false;
        var requestOrg = org;
        busy=true; notice=error=null; undo=null;
        try
        {
            using var response=await Http.PostAsJsonAsync(Url,action with { Revision=state.Revision },stop.Token);
            if (requestOrg != org) return false;
            if (!response.IsSuccessStatusCode)
            {
                conflict=(int)response.StatusCode==409;
                error=(int)response.StatusCode==400 ? Clip((await response.Content.ReadAsStringAsync(stop.Token)).Trim('"'),300)
                    : conflict ? "Another change was saved." : "Could not confirm that action. Reload to check its status.";
                return false;
            }
            var fresh=await response.Content.ReadFromJsonAsync<MarketingSnapshot>(stop.Token);
            if (requestOrg != org || fresh == null) return false;
            state=fresh;
            if (draft.Id!=default && Board.Posts.Find(p=>p.Id==draft.Id) is { Editable:false }) Edit(new(),false);
            rights=batchRights=false; checking=null;
            notice="Saved.";
            return true;
        }
        catch { if (org==requestOrg) { conflict=true; error="Could not confirm that action. Check its status before retrying."; } return false; }
        finally
        {
            if (org==requestOrg)
            {
                busy=false;
                if (changed) { changed=false; Refresh(); }
            }
        }
    }
    private async Task SaveCampaign()
    {
        if (await Run(new(0,"campaign",Campaign:plan))) Select(plan.Id == default ? Board.Campaigns.First().Id : plan.Id);
    }
    private async Task SavePolicy()
    {
        policy.Until = until is {} d ? new DateTimeOffset(d.ToDateTime(new(23,59)),TimeSpan.Zero) : null;
        policy.Paused=Board.Policy.Paused;
        if (await Run(new(0,"policy",Policy:policy))) policy=Board.Policy with {};
    }
    private async Task SavePost(string stage)
    {
        if (!await Run(new(0,"post",draft.Id,plan.Id,Post:draft with { Stage=stage },
            LocalTime:DateTime.SpecifyKind(localTime,DateTimeKind.Unspecified)))) return;
        Edit(draft.Id == default ? Posts.First() : Posts.First(x=>x.Id==draft.Id),false);
        if (stage=="Review") Inspect(draft);
    }
    private Task<bool> PostAction(CampaignPost p,string action) => Run(new(0,action,p.Id,p.CampaignId,
        Text:action=="verify" ? evidence : rights ? "rights" : null));
    private IEnumerable<(Guid Installation,PublicationAccount Account)> Choices => Board.Directories
        .SelectMany(d=>d.Accounts.Select(a=>(d.Installation,a)));
    private string AccountKey => Choices.Select((x,i)=>(x,i)).Where(t=>t.x.Account==draft.Account &&
        t.x.Installation==draft.Publisher).Select(t=>t.i.ToString()).FirstOrDefault() ?? "";
    private void Choose(ChangeEventArgs e)
    {
        if (int.TryParse(e.Value?.ToString(),out var i) && Choices.ElementAtOrDefault(i) is { Account: {} a } choice)
        {
            draft.Publisher=choice.Installation; draft.Account=a; draft.Channel=a.Network;
        }
        else { draft.Publisher=null; draft.Account=null; }
    }
    public void Dispose()
    {
        stop.Cancel(); stop.Dispose();
        Realtime.EventReceived -= Hint; Realtime.Reconnected -= Refresh;
    }
}
