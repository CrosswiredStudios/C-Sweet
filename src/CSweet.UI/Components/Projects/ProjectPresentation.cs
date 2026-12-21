using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Contracts.Core;
using CSweet.UI.Localization;

namespace CSweet.UI.Components.Projects;

public static partial class ProjectPresentation
{
    public static string BlockedWorkHref(string workHref, ProjectBoardActivity? blocker, int count) =>
        blocker is null ? workHref : $"{workHref}&board={blocker.BoardId:D}" +
            (count == 1 ? $"&item={blocker.Id:D}" : "");

    public static bool IsRoutineRead(ProjectAuditEntry entry) =>
        entry.Outcome is not ("Failed" or "Error" or "Denied" or "Cancelled" or "Blocked") &&
        (ReadSuffix().IsMatch(entry.EventType) ||
         entry.Summary.StartsWith("Completed ", StringComparison.OrdinalIgnoreCase) && ReadSuffix().IsMatch(entry.Summary));

    [GeneratedRegex(@"\.(read|listed)(\.v[0-9]+)?\.?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReadSuffix();

    public static string Metadata(ProjectInspectionResource resource, string key, string fallback = "Not set")
    {
        if (resource.Metadata.ValueKind != JsonValueKind.Object) return fallback;
        foreach (var property in resource.Metadata.EnumerateObject())
            if (property.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? fallback : property.Value.ToString();
        return fallback;
    }

    public static string Tab(string? tab) => tab?.ToLowerInvariant() switch
    {
        "efficiency" => "efficiency", "teams" or "people" => "people", "work" => "work",
        "documents" => "documents", "communications" => "communications",
        "governance" or "decisions" => "decisions", "evidence" or "delivery" => "delivery", "audit" => "audit",
        _ => "overview"
    };

    public static string Profile(string? key, IAppLocalizer localizer) => key switch
    {
        "software-prototype.v1" => localizer["Projects.Profile.SoftwarePrototype"],
        null or "" => localizer["Projects.Profile.None"], _ => key
    };

    /// <summary>English profile label for callers without a localizer. Prefer the localized overload in components.</summary>
    public static string Profile(string? key) => key switch
    {
        "software-prototype.v1" => "Software prototype",
        null or "" => "No profile", _ => key
    };

    public static bool Matches(ProjectPortfolioItem item, string search) => string.IsNullOrWhiteSpace(search) ||
        $"{item.Name} {item.Outcome} {item.ProfileKey} {item.AccountableManagerName}".Contains(search.Trim(), StringComparison.OrdinalIgnoreCase);
}
