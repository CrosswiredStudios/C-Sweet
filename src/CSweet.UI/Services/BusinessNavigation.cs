using CSweet.Contracts.Core;
using System.Web;

namespace CSweet.UI.Services;

public static class BusinessNavigation
{
    public static Guid? OrganizationIdFromPath(string? path)
    {
        var segments = PathSegments(path);
        if (segments.Length >= 2 &&
            (segments[0].Equals("organizations", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("businesses", StringComparison.OrdinalIgnoreCase)) &&
            Guid.TryParse(segments[1], out var id)) return id;

        if (segments.Length == 5 &&
            segments.Take(4).SequenceEqual(["settings", "communications", "providers", "discord"], StringComparer.OrdinalIgnoreCase) &&
            Guid.TryParse(segments[4], out id)) return id;

        if (segments.Length != 2 || !segments[0].Equals("settings", StringComparison.OrdinalIgnoreCase)) return null;
        var key = segments[1].ToLowerInvariant() switch
        {
            "agents" or "toolchains" => "businessId",
            "source-control" => "business",
            _ => null
        };
        var query = path?.Split('#', 2)[0].Split('?', 2);
        return key is not null && query is { Length: 2 } &&
            Guid.TryParse(HttpUtility.ParseQueryString(query[1])[key], out id) ? id : null;
    }

    public static string OverviewDestination(OrganizationResponse? business) =>
        business is null ? "/" : $"/organizations/{business.Id}/command-center";

    public static Guid? ResolveSelection(
        string? path,
        Guid? persistedId,
        IReadOnlyList<OrganizationResponse> businesses)
    {
        var routeId = OrganizationIdFromPath(path);
        if (routeId is not null && businesses.Any(x => x.Id == routeId))
        {
            return routeId;
        }

        if (persistedId is not null && businesses.Any(x => x.Id == persistedId))
        {
            return persistedId;
        }

        return businesses.FirstOrDefault()?.Id;
    }

    public static string SwitchDestination(string? currentPath, Guid businessId)
    {
        var segments = PathSegments(currentPath);
        if (segments.Length >= 3 &&
            string.Equals(segments[0], "organizations", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(segments[2], "projects", StringComparison.OrdinalIgnoreCase)) return $"/organizations/{businessId}/projects";
            if (string.Equals(segments[2], "work", StringComparison.OrdinalIgnoreCase)) return $"/organizations/{businessId}/projects?view=boards";
            if (string.Equals(segments[2], "compute", StringComparison.OrdinalIgnoreCase)) return $"/organizations/{businessId}/compute";
            if (string.Equals(segments[2], "finance", StringComparison.OrdinalIgnoreCase)) return $"/organizations/{businessId}/finance";
            if (string.Equals(segments[2], "business-affairs", StringComparison.OrdinalIgnoreCase)) return $"/organizations/{businessId}/business-affairs";
            if (string.Equals(segments[2], "calendar", StringComparison.OrdinalIgnoreCase))
            {
                var query = (currentPath ?? "").Split('?', 2);
                var view = query.Length > 1 ? query[1].Split('&').FirstOrDefault(x => x is "view=Month" or "view=Week" or "view=Agenda") : null;
                return $"/organizations/{businessId}/calendar" + (view is null ? "" : "?" + view);
            }
            if (string.Equals(segments[2], "employees", StringComparison.OrdinalIgnoreCase))
            {
                if (segments.Length >= 4 && string.Equals(segments[3], "marketplace", StringComparison.OrdinalIgnoreCase))
                    return $"/organizations/{businessId}/employees/marketplace";
                return $"/organizations/{businessId}/employees";
            }

            if (string.Equals(segments[2], "marketplace", StringComparison.OrdinalIgnoreCase))
                return $"/organizations/{businessId}/employees/marketplace";

            if (string.Equals(segments[2], "communications", StringComparison.OrdinalIgnoreCase))
            {
                return $"/organizations/{businessId}/communications";
            }

            if (string.Equals(segments[2], "approvals", StringComparison.OrdinalIgnoreCase))
            {
                return $"/organizations/{businessId}/approvals";
            }

            if (string.Equals(segments[2], "documents", StringComparison.OrdinalIgnoreCase))
            {
                return $"/organizations/{businessId}/documents";
            }

            if (string.Equals(segments[2], "command-center", StringComparison.OrdinalIgnoreCase))
            {
                return $"/organizations/{businessId}/command-center";
            }

            if (string.Equals(segments[2], "analytics", StringComparison.OrdinalIgnoreCase))
            {
                return $"/organizations/{businessId}/analytics";
            }
        }

        return $"/organizations/{businessId}/command-center";
    }

    public static bool IsEmployeePath(string? path)
    {
        var segments = PathSegments(path);
        return segments.Length >= 3 &&
               string.Equals(segments[0], "organizations", StringComparison.OrdinalIgnoreCase) &&
               (string.Equals(segments[2], "employees", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segments[2], "marketplace", StringComparison.OrdinalIgnoreCase));
    }

    private static string[] PathSegments(string? path) =>
        (path ?? string.Empty).Trim('/').Split('?', '#')[0]
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
}
