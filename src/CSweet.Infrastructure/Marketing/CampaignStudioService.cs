using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Contracts.Marketing;
using CSweet.Domain.Core;
using CSweet.Domain.Communications;
using CSweet.Domain.Notifications;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CSweet.Infrastructure.Marketing;

public sealed partial class CampaignStudioService(CSweetDbContext db, TimeProvider clock, IOptions<PluginConnectionOptions> options,
    Microsoft.AspNetCore.DataProtection.IDataProtectionProvider protection)
{
    private DateTimeOffset Now => clock.GetUtcNow();
    private static readonly JsonSerializerOptions Web = JsonSerializerOptions.Web;
    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Web)!;
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, Web);
    private static string Required(string? value, int limit, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > limit)
            throw new ArgumentException($"Enter {label} using up to {limit} characters.");
        return value.Trim();
    }
    private static string Short(string? value, int limit) =>
        value?.Length > limit ? throw new ArgumentException($"Shorten the text to {limit} characters.") : value?.Trim() ?? "";
    private static decimal Amount(decimal n) => n >= 0 && n <= 1_000_000_000 && Math.Round(n,2) == n ? n :
        throw new ArgumentException("Use a nonnegative amount with at most two decimal places.");
    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    public string? PublicOrigin => Uri.TryCreate(options.Value.PublicBaseUrl,UriKind.Absolute,out var url) &&
        url.Scheme == "https" && url.IsDefaultPort && !url.IsLoopback && url.HostNameType == UriHostNameType.Dns &&
        url.UserInfo == "" && url.Query == "" && url.Fragment == "" ? url.AbsoluteUri.TrimEnd('/') : null;

    private IQueryable<OrganizationUser> Owners(Guid org) => db.CoreOrganizationUsers.AsNoTracking().Where(x =>
        x.OrganizationId == org && x.IsActive && x.ArchivedAt == null && x.EmployeeType == EmployeeType.Human &&
        x.ApplicationUserId != null && (x.PermissionLevel == OrganizationPermissionLevel.Owner ||
            x.Role != null && x.Role.OrganizationId == org && x.Role.Name == "CEO"));
    private async Task<Guid> Authorize(Guid org, Guid user, CancellationToken ct) =>
        await Owners(org).Where(x => x.ApplicationUserId == user).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct)
        ?? throw new UnauthorizedAccessException();

    private async Task<string> Zone(Guid org, CancellationToken ct) =>
        await db.Set<BusinessCalendar>().Where(x => x.OrganizationId == org).Select(x => x.TimeZoneId).SingleOrDefaultAsync(ct)
        ?? await db.BusinessProfiles.Where(x => x.OrganizationId == org).Select(x => x.TimeZone).SingleOrDefaultAsync(ct) ?? "UTC";

    private async Task<MarketingAgent[]> Agents(Guid org,CancellationToken ct)
    {
        var people = await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == org &&
            x.IsActive && x.ArchivedAt == null && x.EmployeeType == EmployeeType.Agent && x.AgentInstallation != null &&
            x.AgentInstallation.IsEnabled && x.AgentInstallation.BusinessId == org.ToString() &&
            x.AgentInstallation.RevisionStatus == PluginRevisionStatus.Active && x.AgentInstallation.Grant != null &&
            x.AgentInstallation.SetupState == PluginSetupState.Ready)
            .Select(x => new { x.Id, x.DisplayName, Role = x.Role!.Name, Installation = x.AgentInstallation!.Id,
                x.AgentInstallation.Grant!.ProvidedCapabilitiesJson,x.AgentInstallation.Grant.RequiredCapabilitiesJson,
                x.AgentInstallation.Grant.EventSubscriptionsJson })
            .OrderBy(x => x.DisplayName).Take(500).ToListAsync(ct);
        var ids = people.Select(x => x.Installation).ToArray();
        var connections = await db.PluginConnections.AsNoTracking().Where(x => ids.Contains(x.AgentInstallationId))
            .Select(x => new { x.AgentInstallationId, x.DeclarationId, x.Status }).ToArrayAsync(ct);
        return people.Select(x =>
        {
            var skills = Read<string[]>(x.ProvidedCapabilitiesJson);
            var publisher = Read<string[]>(x.RequiredCapabilitiesJson).Contains(PublicationQueue.Capability) &&
                Read<string[]>(x.EventSubscriptionsJson).Contains(PublicationQueue.Wake);
            var list = connections.Where(c => publisher && c.AgentInstallationId == x.Installation);
            return new MarketingAgent(x.Id,x.Installation,x.DisplayName,x.Role ?? "Agent",skills,publisher,
                list.Where(c => c.Status == PluginConnectionStatus.Connected).Select(c => c.DeclarationId).ToArray(),
                list.Where(c => c.Status == PluginConnectionStatus.ReauthorizationRequired).Select(c => c.DeclarationId).ToArray());
        }).ToArray();
    }

    private async Task<(CampaignWorkspace Row,MarketingBoard Board)> Open(Guid org,Guid user,bool write,CancellationToken ct)
    {
        var owner = await Authorize(org,user,ct);
        var query = db.Set<CampaignWorkspace>().AsQueryable();
        var row = await (write ? query : query.AsNoTracking()).SingleOrDefaultAsync(x => x.OrganizationId == org,ct);
        if (row != null)
        {
            if (row.OwnerId != owner) throw new UnauthorizedAccessException();
            return (row,Read<MarketingBoard>(row.Content));
        }
        var profile = await db.BusinessProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org,ct);
        var currency = await db.Set<FinancialOperatingProfile>().Where(x => x.OrganizationId == org)
            .Select(x => x.BaseCurrency).SingleOrDefaultAsync(ct) ?? "USD";
        static string Parse(string? value)
        {
            try { return string.Join(", ",Read<string[]>(value ?? "[]") ?? []).Trim(); }
            catch (JsonException) { return ""; }
        }
        row = new() { OrganizationId = org, OwnerId = owner };
        if (write) db.Add(row);
        return (row,new() { Brand = new() { Audience = Parse(profile?.TargetCustomersJson),
            Offer = Parse(profile?.OfferingsJson), Voice = profile?.OperatingStyle ?? "" }, Policy = new() { Currency = currency } });
    }

    public async Task<MarketingSnapshot> GetAsync(Guid org, Guid user, CancellationToken ct)
    {
        var (row,board) = await Open(org,user,false,ct);
        var agents = await Agents(org,ct);
        var progress = new List<CommercialProgress>();
        foreach (var commercial in board.Commercials.Where(c=>c.Pending!=null))
            progress.Add(await Progress(row,commercial,agents,ct));
        var reports = await Reports(row,ct);
        var ideas = new List<string>();
        if (string.IsNullOrWhiteSpace(board.Brand.Audience)) ideas.Add("Define the audience before choosing a channel.");
        if (!board.Campaigns.Any(c => c.Status != "Complete")) ideas.Add("Ask for a first campaign using existing assets and no ad spend.");
        foreach (var c in board.Campaigns.Where(x => x.Status != "Complete"))
        {
            var posts = board.Posts.Where(p => p.CampaignId == c.Id).ToArray();
            var links = reports.Where(x => x.CampaignId == c.Id).ToArray();
            if (!links.Any(x => x.Active)) ideas.Add($"{c.Name} · Add a tracking link or promo code before launch.");
            if (links.Sum(x => x.Visits) >= 20 && links.Sum(x => x.Customers) == 0)
                ideas.Add($"{c.Name} · Visits without recorded sales. Verify tracking, then test a different offer.");
            if (posts.Any(p => p.Stage is "Held" or "Unconfirmed" or "Declined"))
                ideas.Add($"{c.Name} · Check delivery before planning another post.");
            if (c.Ends <= DateOnly.FromDateTime(Now.UtcDateTime.AddDays(7)))
                ideas.Add($"{c.Name} · Review costs and customer results with your team.");
        }
        return new(row.Revision,await Zone(org,ct),PublicOrigin,
            await db.CoreOrganizations.Where(x => x.Id == org).Select(x => x.Name).SingleAsync(ct),
            board,agents,reports,ideas.Take(12).ToArray()) { MemberId = row.OwnerId, CommercialProgress = progress.ToArray() };
    }

    public async Task<MarketingSummary> Overview(Guid org, Guid user, CancellationToken ct)
    {
        var (row,b) = await Open(org,user,false,ct);
        var totals = await db.Set<CampaignSignal>().AsNoTracking().Where(s=>s.OrganizationId==org)
            .GroupBy(s=>s.OrganizationId).Select(g=>new { Customers=g.Count(s=>s.NewCustomer),
                Leads=g.Count(s=>s.Kind=="lead"), Revenue=g.Sum(s=>s.Revenue) }).SingleOrDefaultAsync(ct);
        var next = b.Posts.Where(x=>x.Waiting).MinBy(x=>x.Due);
        var review = b.Posts.Where(x=>x.Stage=="Review").ToArray();
        return new(b.Campaigns.Count>0 || (await Agents(org,ct)).Any(a=>a.Publisher),
            b.Policy.Paused,b.Policy.Currency,totals?.Customers ?? 0,totals?.Leads ?? 0,totals?.Revenue ?? 0,
            review.Length,review.FirstOrDefault()?.CampaignId,next?.CampaignId,next?.Channel,next?.Due);
    }

    private void Wake(Guid org, Guid installation, DateTimeOffset due)
    {
        var id = Guid.NewGuid();
        db.AgentPlatformEventOutbox.Add(new() { Id = id, OrganizationId = org, TargetInstallationId = installation,
            EventType = PublicationQueue.Wake, DataJson = "{}", IdempotencyKey = $"publication:{id:N}",
            OccurredAt = Now, NextAttemptAt = due.ToUniversalTime() });
    }

    private void Notify(CampaignWorkspace row,string title,string body)
    {
        db.UserNotifications.Add(new() { Id = Guid.NewGuid(), OrganizationId = row.OrganizationId,
            RecipientOrganizationUserId = row.OwnerId, Title = title, Body = body, CreatedAt = Now,
            Category = "Marketing", ActionUri = $"/organizations/{row.OrganizationId}/marketing" });
    }

    private async Task Commit(CampaignWorkspace row,MarketingBoard board,CancellationToken ct)
    {
        board.NextWeeklyReview ??= Now.AddDays(7);
        row.Revision++;
        row.Content = Json(board);
        if (row.Content.Length > 4_000_000) throw new ArgumentException("The campaign archive is full.");
        row.UpdatedAt = Now;
        var next = board.Posts.Select(x => x.Stage switch
        {
            "Reminder" => (DateTimeOffset?)x.Due,
            "Scheduled" or "Processing" or "Sending" => x.Due.AddMinutes(31),
            _ => null
        }).Min();
        var check = board.NextWeeklyReview.Value;
        if (!board.Policy.Paused)
        {
            var active = board.Campaigns.Where(x=>!x.Paused).Select(x=>x.Id).ToHashSet();
            var reminder = board.Entries.Where(e=>!e.Closed && active.Contains(e.CampaignId)).Min(e=>e.Reminder);
            if (reminder < check) check=reminder.Value;
        }
        row.NextReview = next != null && next < check ? next : check;
        db.ApplicationRealtimeOutbox.Add(new() { Id = Guid.NewGuid(), OrganizationId = row.OrganizationId,
            RecipientOrganizationUserId = row.OwnerId, OccurredAt = Now, NextAttemptAt = Now,
            EventType = PublicationQueue.Changed, Subject = $"organizations/{row.OrganizationId}/campaigns",
            DataJson = Json(new { row.Revision }) });
        await db.SaveChangesAsync(ct);
    }

    private static Campaign Find(MarketingBoard board, Guid id) =>
        board.Campaigns.SingleOrDefault(c => c.Id == id) ?? throw new ArgumentException("Choose a campaign first.");
    private static void Halt(MarketingBoard board, Guid? campaignId = null)
    {
        foreach (var p in board.Posts.Where(p => p.Waiting && (campaignId == null || p.CampaignId == campaignId)))
        {
            p.Stage = "Held"; p.Decision = null; p.Note = "Paused. Review before scheduling again.";
        }
    }

    public async Task ChangeAsync(Guid org,Guid user,MarketingAction a,CancellationToken ct)
    {
        var (row,b) = await Open(org,user,true,ct);
        if (a.Revision != row.Revision) throw new DbUpdateConcurrencyException();
        var id = a.CampaignId;
        var details = a.Action;
        switch (a.Action)
        {
            case "commercial" when a.Commercial is { } edit && a.CampaignId is Guid commercialCampaign:
                details=await Commercial(row,b,commercialCampaign,edit,ct);
                break;
            case "brand" when a.Brand is { } brand:
                if (brand.Logo is Guid logo) await Media(row,logo,ct);
                b.Brand = new() { Audience = (brand.Audience?.Trim() ?? ""), Offer = (brand.Offer?.Trim() ?? ""), Voice = (brand.Voice?.Trim() ?? ""),
                    Limits = (brand.Limits?.Trim() ?? ""), Style = (brand.Style?.Trim() ?? ""), Approved = (brand.Approved?.Trim() ?? ""),
                    Goals = (brand.Goals?.Trim() ?? ""),Logo = brand.Logo };
                break;
            case "policy" when a.Policy is { } policy:
                if (policy.Mode is not ("Advisory" or "Draft" or "Reviewed" or "Managed" or "Budget") ||
                    policy.DailyLimit is < 1 or > 50 || policy.Currency is not {Length:3} ||
                    !policy.Currency.All(char.IsAsciiLetterUpper) || b.Campaigns.Count > 0 && policy.Currency != b.Policy.Currency)
                    throw new ArgumentException("Check the policy, currency and posting limit. Currency locks after the first campaign.");
                if (policy.Mode is "Managed" or "Budget" && (policy.Until == null || policy.Until <= Now ||
                    policy.Until > Now.AddDays(90) || string.IsNullOrWhiteSpace(policy.Networks)))
                    throw new ArgumentException("Select allowed networks and a policy expiry within 90 days.");
                Halt(b);
                b.PolicyConfigured = true;
                b.Policy = policy with { Paused=b.Policy.Paused, Networks = Short(policy.Networks,500), SpendLimit = Amount(policy.SpendLimit) };
                details = $"Policy · {policy.Mode} · {policy.Currency} {policy.SpendLimit} · prior schedules held";
                break;
            case "pause":
                Halt(b); b.Policy.Paused = true;
                break;
            case "resume": b.Policy.Paused = false; break;
            case "campaign" when a.Campaign is { } input:
                var c = input.Id == Guid.Empty ? new Campaign { Id = Guid.NewGuid() } : Find(b,input.Id);
                if (input.Lead != null && !(await Agents(org,ct)).Any(x => x.Id == input.Lead))
                    throw new ArgumentException("Select an active colleague.");
                if (input.Customers is < 1 or > 100000000 || input.Ends == default)
                    throw new ArgumentException("Set a target of at least one customer and an end date.");
                if (c.Name.Length == 0)
                {
                    if (b.Campaigns.Count >= 200) throw new ArgumentException("Campaign limit reached.");
                    b.Campaigns.Insert(0,c);
                }
                else
                {
                    c.History = c.History.Prepend(new(Now,c.Name,c.Goal,c.Brief,c.Budget)).Take(15).ToList();
                    Halt(b,c.Id);
                }
                id = c.Id;
                c.Name = CSweet.Application.Common.AuthoredText.Required(input.Name, "a campaign name"); c.Goal = CSweet.Application.Common.AuthoredText.Required(input.Goal, "a goal");
                c.Budget = Amount(input.Budget); c.Brief = (input.Brief?.Trim() ?? ""); c.Customers = input.Customers;
                c.Ends = input.Ends; c.Lead = input.Lead;
                details = $"Campaign saved · {c.Name} · {b.Policy.Currency} {c.Budget}";
                break;
            case "complete" or "pauseCampaign" or "resumeCampaign":
                var selected = Find(b,a.Id); id = selected.Id;
                selected.Paused = a.Action != "resumeCampaign";
                selected.Status = a.Action == "complete" ? "Complete" : selected.Paused ? "Paused" : "Active";
                Halt(b,selected.Id);
                break;
            case "discover":
                if (!(await Agents(org,ct)).Any(x => x.Publisher && x.Installation == a.Id))
                    throw new ArgumentException("Select an enabled publishing connection.");
                b.Directories.RemoveAll(x => x.Installation == a.Id);
                b.Directories.Add(new(a.Id,Guid.NewGuid(),Now,null,[]));
                Wake(org,a.Id,Now);
                break;
            case "post" or "schedule" or "remind" or "stop" or "managed" or "verify" or "inbox":
                (id,details) = await EditPost(row,b,a,ct);
                break;
            case "entry" when a.Entry is { } e:
                id = Find(b,e.CampaignId).Id;
                if (e.Kind is not ("Opportunity" or "Competitor" or "Experiment" or "Inbox" or "Spend" or "Reservation" or "Task" or "Idea"))
                    throw new ArgumentException("Choose a supported activity.");
                var amount = Amount(e.Amount);
                if (e.Kind == "Reservation")
                {
                    var campaign = Find(b,e.CampaignId);
                    var total = b.Entries.Where(x => x.Kind == "Spend" || x.Kind == "Reservation" && !x.Closed);
                    if (b.Policy.Mode != "Budget" || b.Policy.Paused || campaign.Paused || b.Policy.Until is null ||
                        b.Policy.Until <= Now || amount == 0 || total.Sum(x => x.Amount) + amount > b.Policy.SpendLimit ||
                        total.Where(x => x.CampaignId == id).Sum(x => x.Amount) + amount > campaign.Budget)
                        throw new ArgumentException("Reservation exceeds a limit or needs an active budget policy. No purchase was made.");
                }
                if (e.Agent != null && !(await Agents(org,ct)).Any(x => x.Id == e.Agent)) throw new ArgumentException("Choose a current employee.");
                DateTimeOffset? due=null;
                if(e.Due is DateOnly date)
                {
                    var zone=TimeZoneInfo.FindSystemTimeZoneById(await Zone(org,ct));
                    var local=date.ToDateTime(new TimeOnly(9,0));
                    if (zone.IsInvalidTime(local)) throw new ArgumentException("Choose another review date.");
                    due=TimeZoneInfo.ConvertTimeToUtc(local,zone);
                }
                b.Entries.Insert(0,new() { Id = Guid.NewGuid(),CampaignId = e.CampaignId,Kind=e.Kind,Title=CSweet.Application.Common.AuthoredText.Required(e.Title, "a title"),
                    Detail=(e.Detail?.Trim() ?? ""),Amount=amount,Due=e.Due,Reminder=due,Agent=e.Agent,Source=(e.Source?.Trim() ?? ""),Created=Now });
                details = $"{e.Kind} · {e.Title} · {amount}";
                break;
            case "close":
                var entry = b.Entries.SingleOrDefault(x => x.Id == a.Id && x.Kind != "Spend" && !x.Closed)
                    ?? throw new ArgumentException("That item is already closed or cannot be removed.");
                entry.Closed = true; id = entry.CampaignId;
                break;
            case "page" or "disableLink" or "sale" or "forget":
                id = await Track(row,b,a,ct);
                break;
            default: throw new ArgumentException("This action is unavailable.");
        }
        b.Decisions = b.Decisions.Prepend(new(Now,row.OwnerId,id,details)).Take(200).ToList();
        await Commit(row,b,ct);
    }
}
