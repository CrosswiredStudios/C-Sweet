using CSweet.Contracts.Core;
using CSweet.UI.Localization;
using System.Text.Json;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.UI.Components.Projects;

public sealed record ProjectRow(Guid Id, string Title, string? Subtitle, string? Status, string? Icon,
    string Tone = "", string? Initials = null, string? Group = null, string? Cost = null, decimal? Share = null);

// Per-project list settings survive a trip to a linked record in a different section.
public sealed class ProjectListSettings
{
    public string Search { get; set; } = "";
    public string Sort { get; set; } = "attention";
    public bool Reviews { get; set; }
    public string? Group { get; set; }
    public bool Failures { get; set; }
    public bool RoutineReads { get; set; }
    public string Actor { get; set; } = "";
    public string Resource { get; set; } = "";
    public string Correlation { get; set; } = "";
    public string Outcome { get; set; } = "";
}

public sealed record ProjectRecords(Guid OrganizationId, string Href, ProjectInspectionResponse Project,
    ProjectPortfolioItem? Portfolio, Guid? RequestedId)
{
    public ProjectListSettings Settings { get; init; } = new();
    public string Tab(string name) => $"{Href}?tab={name}";
    public string Link(string name, Guid id) => $"{Tab(name)}&record={id:D}";
    public string? Name(Guid? id) => id is null ? null :
        Project.ActorNames.GetValueOrDefault(id.Value) ?? Portfolio?.Members.FirstOrDefault(m => m.Id == id)?.Name ??
        (Portfolio?.AccountableManagerOrganizationUserId == id ? Portfolio.AccountableManagerName : null);

    public string? Source(Guid? id)
    {
        if (id is null) return null;
        if (id == Project.Project.Id) return Tab("overview");
        if (Project.Governance.Any(g => g.Id == id)) return Link("decisions", id.Value);
        if (Project.Documents.FirstOrDefault(d => d.Id == id) is { } doc)
            return doc.ResourceType == "DocumentReview" ? doc.DeepLink : Link("documents", id.Value);
        if (Project.Work.FirstOrDefault(w => w.Id == id && w.CanReadWorkItem) is { } work)
            return WorkLink(work);
        if (Project.Evidence.Any(e => e.Id == id)) return Tab("delivery");
        return Project.Communications.FirstOrDefault(c => c.Id == id)?.DeepLink;
    }

    public string WorkLink(ProjectInspectionResource work) =>
        Id(work, "BoardId") is Guid board ? $"{Tab("work")}&board={board:D}&item={work.Id:D}" : work.DeepLink;

    public static string Text(ProjectInspectionResource row, string key) => ProjectPresentation.Metadata(row, key, "");
    public static Guid? Id(ProjectInspectionResource row, string key) => Guid.TryParse(Text(row, key), out var id) ? id : null;
    public static DateTimeOffset? Date(ProjectInspectionResource row, string key) =>
        DateTimeOffset.TryParse(Text(row, key), out var date) ? date : null;

    public static IReadOnlyList<Wire.EvidenceReference> Evidence(ProjectInspectionResource item) =>
        Parse<Wire.EvidenceReference>(Text(item, "EvidenceJson"));
    public static IReadOnlyList<Wire.ReviewFinding> Findings(ProjectInspectionResource item) =>
        Parse<Wire.ReviewFinding>(Text(item, "FindingsJson"));
    private static IReadOnlyList<T> Parse<T>(string json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<T>>(json, JsonSerializerOptions.Web)?.OfType<T>().ToArray() ?? []; }
        catch (JsonException) { return []; }
    }

    public static string RevisionHref(ProjectInspectionResource doc, Guid revision) =>
        $"{doc.DeepLink}{(doc.DeepLink.Contains('?') ? '&' : '?')}revision={revision:D}";

    public static bool NeedsDecision(ProjectInspectionResource item) =>
        item.ResourceType != "Milestone" && item.Status is "Pending" or "Submitted" or "ChangesRequired" or "AwaitingApproval" or "InReview";
    public static bool NeedsReview(ProjectInspectionResource item) =>
        item.Status is "ChangesRequested" or "InReview" or "Submitted" or "Pending" or "ChangesRequired";
    public static bool Failed(string outcome) => outcome is "Failed" or "Denied" or "Cancelled" or "Blocked" or "Error";
    public static string Tone(string status) => status switch
    {
        "ChangesRequired" or "ChangesRequested" or "Rejected" => "danger",
        "Pending" or "AwaitingApproval" => "waiting",
        "Submitted" or "InReview" => "review",
        "Approved" or "Accepted" or "Succeeded" or "Completed" => "done",
        _ => Failed(status) ? "danger" : ""
    };
    public static string Label(IAppLocalizer l, string status) => status switch
    {
        "ChangesRequired" or "ChangesRequested" => l["Documents.ChangesRequested"],
        "Submitted" => l["Tabs.Submitted"],
        "AwaitingApproval" => l["ProjectReleases.Readiness.AwaitingReview"],
        "InReview" => l["Documents.InReview"],
        "Pending" => l["AgentQuestionCard.Pending"],
        "Approved" => l["Tabs.Approved"],
        "Draft" => l["Tabs.Draft"],
        "Rejected" => l["SecurityOutcome.Rejected"],
        "InProgress" => l["LinkedCommitments.InProgress"],
        _ => status
    };
}
