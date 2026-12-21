using System.Net;
using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.UI.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CSweet.UnitTests;

public sealed partial class ProjectsWorkspaceTests
{
    private static Api PeopleProject()
    {
        var api = new Api { Populated = true };
        var design = Resource() with { ResourceType = "Team", Title = "Design" };
        var production = Resource() with { ResourceType = "Team", Title = "Production" };
        ProjectMember Member(string name, string role, string portrait, params Guid[] teams)
        {
            var id = role == "Producer" ? api.ManagerId : Guid.NewGuid();
            var installation = Guid.NewGuid();
            api.Users.Add(new(id, api.OrganizationId, null, null, null, name, null, 1, 0, DateTimeOffset.UtcNow)
                { AgentInstallationId = installation });
            api.Installations.Add(JsonSerializer.SerializeToElement(new { id = installation, agentId = portrait,
                imageUrl = $"_content/CSweet.UI/images/agents/video-game-{portrait}-v1.jpg" }));
            return new(id, name, role) { TeamIds = teams };
        }
        var manager = Member("Gabriel Reyes", "Producer", "producer", production.Id);
        var lead = Member("Naomi Chen", "Creative Director", "creative-director", design.Id);
        var engineer = Member("Adrian Park", "Engineer", "engineer", production.Id, design.Id);
        var artist = Member("Maya Santos", "Artist", "artist", design.Id);
        var tester = Member("Jordan Lee", "Quality Assurance", "qa", production.Id);
        var audio = Member("Eli Rivera", "Audio Designer", "audio-designer", production.Id);
        api.Detail = api.Inspection() with
        {
            Teams = [design with { ActorOrganizationUserId = lead.Id }, production with { ActorOrganizationUserId = manager.Id }],
            Work = [Resource() with { ResourceType = "WorkItem", Title = "Restore keyboard focus", Status = "InProgress",
                ActorOrganizationUserId = engineer.Id, CanReadWorkItem = true,
                Metadata = JsonSerializer.SerializeToElement(new { identifier = "NB-18", boardId = Guid.NewGuid() }) }]
        };
        api.Overview = new(api.ProjectId, "Neon Bash", "", "Active", "Development", null, null, api.ManagerId, null, null, null,
            1, DateTimeOffset.UtcNow, 1, 1, 1, 1, 0, null)
        {
            AccountableManagerName = manager.Name, Members = [manager, lead, engineer, artist, tester, audio]
        };
        return api;
    }

    [Fact]
    public async Task PeopleGraphUsesActualTeamsAndPortraitsWithoutDuplicateManagerOrDirectoryRequests()
    {
        var api = PeopleProject();
        var html = await Render(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId, ["Tab"] = "people" });
        if (Environment.GetEnvironmentVariable("CSWEET_DETAIL_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, "people-graph.html"), html);
        var graph = html.Split("class=\"team-graph\"")[1].Split("<details")[0];
        Assert.Contains("Project manager", graph);
        Assert.Matches(@"class=""position""[^>]*>Team lead</span>\s*<strong[^>]*>Naomi Chen</strong>", graph);
        Assert.Matches(@">Production</strong>\s*<span class=""count""[^>]*>4</span>", graph);
        Assert.Equal(1, graph.Split("Team lead").Length - 1);
        Assert.Equal(1, graph.Split("Gabriel Reyes").Length - 1);
        Assert.Equal(2, graph.Split("Adrian Park").Length - 1);
        Assert.Contains("video-game-producer-v1.jpg", graph);
        Assert.Contains("video-game-engineer-v1.jpg", graph);
        Assert.Contains("video-game-creative-director-v1.jpg", graph);
        Assert.DoesNotContain(">GR<", html);
        Assert.Single(api.Paths, p => p.EndsWith("/users"));
        Assert.Single(api.Paths, p => p.EndsWith("/installations"));
        Assert.All(api.Methods, m => Assert.Equal(HttpMethod.Get, m));
    }

    [Fact]
    public async Task PeopleGraphCollapsesTeamsAndSwitchesToTheSameSearchableDirectory()
    {
        var api = PeopleProject();
        await using var provider = ProjectServices(api);
        await using var renderer = new ProjectRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.Mount<Projects>(new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId, ["Tab"] = "people" });
            await renderer.Click("aria-label", "Design");
            Assert.DoesNotContain("Maya Santos", renderer.Html());
            Assert.Contains("Adrian Park", renderer.Html());
            await renderer.Send("input", "type", "search", "oninput", new ChangeEventArgs { Value = "artist" });
            Assert.Contains("Maya Santos", renderer.Html());
            Assert.DoesNotContain("Adrian Park", renderer.Html());
            Assert.DoesNotContain("Team lead", renderer.Html().Split("class=\"team-graph\"")[1].Split("<details")[0]);
            await renderer.Click("class", "view-directory");
            Assert.DoesNotContain("class=\"team-graph\"", renderer.Html());
            Assert.Contains("video-game-artist-v1.jpg", renderer.Html());
            Assert.DoesNotContain("Adrian Park", renderer.Html());
            await renderer.Send("input", "type", "search", "oninput", new ChangeEventArgs { Value = "" });
            Assert.Equal(6, renderer.Html().Split("class=\"entry\"").Length - 1);
            if (Environment.GetEnvironmentVariable("CSWEET_DETAIL_PREVIEWS") is string path)
                await File.WriteAllTextAsync(Path.Combine(path, "people-directory.html"), renderer.Html());
            await renderer.Click("class", "view-graph");
            Assert.Contains("Maya Santos", renderer.Html());
            Assert.Single(api.Paths, p => p.EndsWith("/installations"));
        });
    }

    [Fact]
    public async Task PeopleGraphUsesEmployeeIdsForPortraitsAndKeepsPeopleWithoutPicturesOrTeamsReachable()
    {
        var api = PeopleProject();
        var employee = api.Overview!.Members.First(m => m.Role == "Engineer");
        var human = new ProjectMember(Guid.NewGuid(), employee.Name, "Reviewer");
        api.Overview = api.Overview with { Members = [.. api.Overview.Members, human] };
        api.Users.Add(new(human.Id, api.OrganizationId, null, null, null, human.Name, null, 0, 0, DateTimeOffset.UtcNow));
        var html = await Render(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId,
            ["Tab"] = "people", ["RecordId"] = human.Id });
        Assert.Contains($"?tab=people&record={human.Id}", WebUtility.HtmlDecode(html));
        var inspector = html.Split("class=\"sheet inspector\"")[1];
        Assert.Contains("Reviewer", inspector);
        Assert.DoesNotContain("video-game-engineer-v1.jpg", inspector);
        Assert.DoesNotContain(">AP<", inspector);
        var detail = await Render(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId,
            ["Tab"] = "people", ["RecordId"] = employee.Id });
        Assert.Contains("video-game-engineer-v1.jpg", detail.Split("class=\"sheet inspector\"")[1]);
        if (Environment.GetEnvironmentVariable("CSWEET_DETAIL_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, "people-selected.html"), detail);
    }
}
