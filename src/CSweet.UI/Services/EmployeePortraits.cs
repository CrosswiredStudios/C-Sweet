using CSweet.Agent.SDK;
using CSweet.Contracts.Agents;
using CSweet.Contracts.Core;

namespace CSweet.UI.Services;

public sealed class EmployeePortraits
{
    private IReadOnlyDictionary<string, string> _roleNames = new Dictionary<string, string>();
    public string RoleTitle(string roleKey, string title) =>
        string.Equals(roleKey, title, StringComparison.Ordinal) && _roleNames.TryGetValue(roleKey, out var name) ? name : title;

    private readonly Dictionary<Guid, string> _images = new();
    private readonly Dictionary<Guid, string> _roles = new();
    private readonly Dictionary<Guid, string> _accents = new();
    private readonly Dictionary<string, Guid> _employeeNames = new(StringComparer.OrdinalIgnoreCase);
    public Guid? FindEmployee(string? name) => name is not null && _employeeNames.TryGetValue(name, out var id) ? id : null;
    public string? Find(Guid? employeeId) => employeeId is { } id && _images.TryGetValue(id, out var image) ? image : null;

    public string? FindRole(Guid? employeeId) => employeeId is { } id && _roles.TryGetValue(id, out var role) ? role : null;
    public string? FindAccent(Guid? employeeId) => employeeId is { } id && _accents.TryGetValue(id, out var accent) ? accent : null;

    public static EmployeePortraits Build(IReadOnlyList<OrganizationUserResponse> employees,
        IReadOnlyList<AgentInstallationResponse> installations, IReadOnlyList<AvailableAgent> agents)
    {
        var result = new EmployeePortraits();
        foreach (var group in employees.GroupBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() == 1 && group.Single().EmployeeType == 1) result._employeeNames[group.Key] = group.Single().Id;
        }
        result._roleNames = BuildRoleNames(installations, agents);
        var installed = installations.ToDictionary(x => x.Id);
        var images = agents.Where(x => !string.IsNullOrWhiteSpace(x.AgentId) && MarketplaceAgentPresentation.IsAgentImageUrl(x.ImageUrl))
            .GroupBy(x => x.AgentId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => MarketplaceAgentPresentation.PortraitUrl(x.First().ImageUrl), StringComparer.OrdinalIgnoreCase);
        var roles = agents.Where(x => !string.IsNullOrWhiteSpace(x.AgentId) && !string.IsNullOrWhiteSpace(x.RoleName))
            .GroupBy(x => x.AgentId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First().RoleName!, StringComparer.OrdinalIgnoreCase);
        var accents = agents.Where(x => !string.IsNullOrWhiteSpace(x.AgentId) && AgentCatalogBranding.IsAccentColor(x.AccentColor))
            .GroupBy(x => x.AgentId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First().AccentColor!, StringComparer.OrdinalIgnoreCase);
        foreach (var employee in employees.Where(x => x.EmployeeType == 1))
        {
            if (employee.AgentInstallationId is not { } installationId || !installed.TryGetValue(installationId, out var installation)) continue;
            if (MarketplaceAgentPresentation.IsAgentImageUrl(installation.ImageUrl))
                result._images[employee.Id] = MarketplaceAgentPresentation.PortraitUrl(installation.ImageUrl);
            else if (images.TryGetValue(installation.AgentId, out var image))
                result._images[employee.Id] = image;
            if (!string.IsNullOrWhiteSpace(installation.RoleName))
                result._roles[employee.Id] = installation.RoleName;
            else if (roles.TryGetValue(installation.AgentId, out var role))
                result._roles[employee.Id] = role;
            if (AgentCatalogBranding.IsAccentColor(installation.AccentColor))
                result._accents[employee.Id] = installation.AccentColor!;
            else if (accents.TryGetValue(installation.AgentId, out var accent))
                result._accents[employee.Id] = accent;
        }
        return result;
    }

    internal static IReadOnlyDictionary<string, string> BuildRoleNames(
        IReadOnlyList<AgentInstallationResponse> installations, IReadOnlyList<AvailableAgent> agents)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var roles = installations.Select(x => (x.RoleKey, x.RoleName))
            .Concat(agents.Select(x => (x.RoleKey, x.RoleName)));
        foreach (var group in roles.Where(x => !string.IsNullOrWhiteSpace(x.RoleKey) && !string.IsNullOrWhiteSpace(x.RoleName))
                     .GroupBy(x => x.RoleKey!, StringComparer.Ordinal))
        {
            var titles = group.Select(x => x.RoleName!).Distinct(StringComparer.Ordinal).ToArray();
            if (titles.Length == 1) names[group.Key] = titles[0];
        }
        return names;
    }
}
