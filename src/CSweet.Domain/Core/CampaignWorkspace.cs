namespace CSweet.Domain.Core;

public sealed class CampaignWorkspace
{
    public Guid OrganizationId { get; set; }
    public Guid OwnerId { get; set; }
    public long Revision { get; set; }
    public string Content { get; set; } = "{}";
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? NextReview { get; set; }
}

public sealed class CampaignLink
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid OwnerId { get; set; }
    public Guid CampaignId { get; set; }
    public string Content { get; set; } = "{}";
    public bool Active { get; set; }
    public string? KeyHash { get; set; }
    public int Visits { get; set; }
    public int Clicks { get; set; }
}

public sealed class CampaignSignal
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid LinkId { get; set; }
    public string Kind { get; set; } = "";
    public string Key { get; set; } = "";
    public string Evidence { get; set; } = "";
    public decimal Revenue { get; set; }
    public bool NewCustomer { get; set; }
    public DateTimeOffset At { get; set; }
}
