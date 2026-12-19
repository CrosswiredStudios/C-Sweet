namespace CSweet.Contracts.Marketing;

public static class PublicationQueue
{
    public const string Capability = "platform.publication.queue.v1";
    public const string Wake = "com.csweet.publication.changed.v1";
    public const string Changed = "campaign.workspace.changed";
}

// Identity, target, consent, cost and dates are bound by the host. A wake carries no authority.
public sealed record PublicationAccount(string Connection, string Version, string Network, string Id, string Name,
    string? Parent = null, string? Board = null, string? BoardName = null)
{
    public string Label => $"{Network} · {Name} ({Id})" + (Board == null ? "" : $" · {BoardName} ({Board})");
}
public sealed record PublicationRequest(string Action, Guid? Id = null, Guid? Claim = null,
    PublicationAccount[]? Accounts = null, string? Outcome = null, string? Receipt = null,
    string? Container = null, SocialReply[]? Replies = null);
public sealed record SocialReply(string ExternalId, string Author, string Body);
public sealed record PublicationWork(Guid Id, Guid Claim, PublicationAccount Target, string Caption,
    string? MediaUrl, string? Container, DateTimeOffset Deadline, string? Receipt = null);
public sealed record PublicationResponse(bool Discover = false, Guid[]? Due = null, PublicationWork? Work = null,
    Guid? RequestId = null, bool AllowStandalone = false);
public sealed record MarketingAgent(Guid Id, Guid Installation, string Name, string Role, string[] Skills,
    bool Publisher, string[] Connections, string[] NeedsLogin);
public sealed record MarketingSnapshot(long Revision, string Zone, string? PublicOrigin, string Company,
    MarketingBoard Board, MarketingAgent[] Agents, LinkReport[] Reports, string[] Suggestions)
{
    public CommercialProgress[] CommercialProgress { get; init; } = [];
    public Guid MemberId { get; init; }
}
public sealed record MarketingSummary(bool Visible,bool Paused,string Currency,int Customers,int Leads,decimal Revenue,
    int Reviews,Guid? ReviewCampaign,Guid? NextCampaign,string? Channel,DateTimeOffset? Due);
public sealed record BrandKit
{
    public string Audience { get; set; } = "";
    public string Offer { get; set; } = "";
    public string Voice { get; set; } = "";
    public string Limits { get; set; } = "";
    public string Style { get; set; } = "";
    public string Approved { get; set; } = "";
    public string Goals { get; set; } = "";
    public Guid? Logo { get; set; }
}
public sealed record MarketingPolicy
{
    public string Mode { get; set; } = "Reviewed";
    public bool Paused { get; set; }
    public int DailyLimit { get; set; } = 3;
    public decimal SpendLimit { get; set; }
    public string Networks { get; set; } = "";
    public string Currency { get; set; } = "USD";
    public DateTimeOffset? Until { get; set; }
}
public sealed record MarketingBoard
{
    public List<CommercialBoard> Commercials { get; set; } = [];
    public DateTimeOffset? NextWeeklyReview { get; set; }
    public bool PolicyConfigured { get; set; }
    public BrandKit Brand { get; set; } = new();
    public MarketingPolicy Policy { get; set; } = new();
    public List<Campaign> Campaigns { get; set; } = [];
    public List<StudioEntry> Entries { get; set; } = [];
    public List<CampaignPost> Posts { get; set; } = [];
    public List<PublisherDirectory> Directories { get; set; } = [];
    public List<StudioDecision> Decisions { get; set; } = [];
}
public sealed record Campaign
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Goal { get; set; } = "";
    public string Brief { get; set; } = "";
    public int Customers { get; set; } = 1;
    public decimal Budget { get; set; }
    public DateOnly Ends { get; set; }
    public Guid? Lead { get; set; }
    public string Status { get; set; } = "Planning";
    public bool Paused { get; set; }
    public List<CampaignRevision> History { get; set; } = [];
}
public sealed record CampaignRevision(DateTimeOffset At, string Name, string Goal, string Brief, decimal Budget);
public sealed record StudioDecision(DateTimeOffset At, Guid Actor, Guid? CampaignId, string Summary);
public sealed record PublisherDirectory(Guid Installation, Guid RequestId, DateTimeOffset Requested,
    DateTimeOffset? Received, PublicationAccount[] Accounts);
public sealed record PostVersion(DateTimeOffset At, string Caption, Guid? MediaId, string Channel, string? MediaName)
{
    public string? Format { get; init; }
    public bool Generated { get; init; }
}
public sealed record CampaignPost
{
    public Guid Id { get; set; }
    public Guid CampaignId { get; set; }
    public string Caption { get; set; } = "";
    public string Channel { get; set; } = "";
    public string Creative { get; set; } = "";
    public Guid? MediaId { get; set; }
    public string? MediaName { get; set; }
    public string? MediaHash { get; set; }
    public string? Format { get; set; }
    public bool Generated { get; set; }
    public bool RightsConfirmed { get; set; }
    public Guid? Publisher { get; set; }
    public PublicationAccount? Account { get; set; }
    public DateTimeOffset Due { get; set; }
    public string? Zone { get; set; }
    public string Stage { get; set; } = "Draft";
    public Guid? Decision { get; set; }
    public Guid? Claim { get; set; }
    public string? Receipt { get; set; }
    public string? Container { get; set; }
    public int Checks { get; set; }
    public DateTimeOffset? CheckAt { get; set; }
    public string? Note { get; set; }
    public List<PostVersion> History { get; set; } = [];
    public bool Waiting => Stage is "Scheduled" or "Processing" or "Reminder";
    public bool Editable => Stage is "Draft" or "Review" or "Held" or "Declined" or "Reminded";
}
// Entries are private working notes. A commitment is an internal reservation, never a payment instruction.
public sealed record StudioEntry
{
    public DateTimeOffset? Reminder { get; set; }
    public Guid Id { get; set; }
    public Guid CampaignId { get; set; }
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string? Source { get; set; }
    public DateOnly? Due { get; set; }
    public decimal Amount { get; set; }
    public bool Closed { get; set; }
    public Guid? Agent { get; set; }
    public DateTimeOffset Created { get; set; }
}
public sealed record MarketingAction(long Revision, string Action, Guid Id = default, Guid? CampaignId = null,
    Campaign? Campaign = null, BrandKit? Brand = null, MarketingPolicy? Policy = null,
    CampaignPost? Post = null, StudioEntry? Entry = null, string? Text = null,
    TrackingPage? Page = null, Conversion? Order = null, DateTime? LocalTime = null, CommercialEdit? Commercial = null);
public sealed record TrackingPage(string Source, string Title, string Copy, string? Destination,
    string? Promo, bool CollectLeads, string? Variant = null);
public sealed record Conversion(string Order, decimal Revenue, bool NewCustomer, string Evidence);
public sealed record LeadContact(Guid Id, string Email, DateTimeOffset Received);
public sealed record LinkReport(Guid Id, Guid CampaignId, TrackingPage Page, bool Active, string Url,
    int Visits, int Clicks, int Leads, int Orders, int Customers, decimal Revenue,
    LeadContact[] Contacts, int Imported = 0);
public sealed record CampaignNumbers(decimal Reserved, decimal Spent, int Leads, int Customers, decimal Revenue)
{
    public decimal? CostPerCustomer => Customers == 0 ? null : Math.Round(Spent / Customers, 2);
    public decimal? ReturnOnSpend => Spent == 0 ? null : Math.Round(Revenue / Spent, 2);
    public static CampaignNumbers For(MarketingSnapshot state, Guid? id)
    {
        var items = state.Board.Entries.Where(x => id == null || x.CampaignId == id).ToList();
        var reports = state.Reports.Where(x => id == null || x.CampaignId == id).ToList();
        return new(items.Where(x => x.Kind == "Reservation" && !x.Closed).Sum(x => x.Amount),
            items.Where(x => x.Kind == "Spend").Sum(x => x.Amount), reports.Sum(x => x.Leads),
            reports.Sum(x => x.Customers), reports.Sum(x => x.Revenue));
    }
}
