namespace CSweet.UnitTests;

public sealed class GenericStudioArchitectureTests
{
    [Fact]
    public void CoreImplementationContainsNoVideoGameOrEngineBranches()
    {
        var root = RepositoryRoot();
        var sourceRoots = new[]
        {
            "CSweet.Api", "CSweet.Application", "CSweet.Domain", "CSweet.Infrastructure",
            "CSweet.AgentHost", "CSweet.Contracts"
        };
        var forbidden = new[] { "phaser", "babylon", "godot", "video-game-" };
        // The API's local catalog contains independently built agent checkouts. Only
        // exclude it when the project explicitly excludes Plugins from its inputs.
        var api = Path.Combine(root, "src", "CSweet.Api");
        var project = System.Xml.Linq.XDocument.Load(Path.Combine(api, "CSweet.Api.csproj"));
        var excluded = project.Descendants("DefaultItemExcludes")
            .SelectMany(element => element.Value.Split(';')).Contains("Plugins/**", StringComparer.Ordinal);
        var catalog = Path.Combine(api, "Plugins", "Agents") + Path.DirectorySeparatorChar;
        var violations = sourceRoots
            .SelectMany(name => Directory.EnumerateFiles(Path.Combine(root, "src", name), "*.cs",
                SearchOption.AllDirectories))
            .Where(file => !excluded || !file.StartsWith(catalog, StringComparison.Ordinal))
            .Select(file => new { File = file, Text = File.ReadAllText(file) })
            .Where(file => forbidden.Any(value => file.Text.Contains(value, StringComparison.OrdinalIgnoreCase)))
            .Select(file => Path.GetRelativePath(root, file.File))
            .ToList();

        Assert.True(violations.Count == 0,
            $"Vertical branches belong in profiles, contracts, agents, or adapters: {string.Join(", ", violations)}");
    }

    [Fact]
    public void ProjectInspectionUiExposesRequiredRoutesFiltersDeepLinksAndLiveRefresh()
    {
        var root = RepositoryRoot();
        var page = File.ReadAllText(Path.Combine(root, "src", "CSweet.UI", "Pages", "Projects.razor"));
        var endpoints = File.ReadAllText(Path.Combine(root, "src", "CSweet.Api", "Core",
            "WorkstreamInspectionEndpoints.cs"));
        var navigation = File.ReadAllText(Path.Combine(root, "src", "CSweet.UI", "Layout", "NavMenu.razor"));

        Assert.Contains("/organizations/{OrganizationId:guid}/projects", page, StringComparison.Ordinal);
        Assert.Contains("/organizations/{OrganizationId:guid}/projects/{WorkstreamId:guid}", page, StringComparison.Ordinal);
        Assert.All(new[] { "Profile", "Phase", "Manager", "Health", "Team", "Release readiness" },
            label => LocalizedSource.AssertContains(label, page));
        var audit = File.ReadAllText(Path.Combine(root, "src", "CSweet.UI", "Components", "Projects", "ProjectAudit.razor"));
        Assert.All(new[] { "Actor", "Resource or event", "Correlation or causation", "Outcome" },
            label => LocalizedSource.AssertContains(label, audit));
        Assert.Contains("Realtime.EventReceived += OnRealtimeEvent", page, StringComparison.Ordinal);
        var inspectionPanels = string.Join("\n", Directory.EnumerateFiles(Path.Combine(root, "src", "CSweet.UI", "Components", "Projects"), "*.razor").Select(File.ReadAllText));
        Assert.Contains(".DeepLink", page + inspectionPanels, StringComparison.Ordinal);
        Assert.Contains("Projects", navigation, StringComparison.Ordinal);
        Assert.All(new[] { "/work/boards/", "/documents?artifact=", "/communications/", "?tab=governance", "?tab=evidence" },
            link => Assert.Contains(link, endpoints, StringComparison.Ordinal));
        Assert.Contains("TeamMemberships", endpoints, StringComparison.Ordinal);
        Assert.Contains("WorkstreamSupervisionAssignments", endpoints, StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "CSweet.Api")) &&
                Directory.Exists(Path.Combine(directory.FullName, "tests", "CSweet.UnitTests")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate the C-Sweet repository root.");
    }
}
