using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Contracts.Core;
using CSweet.Contracts.Realtime;
using CSweet.UI.Pages;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CSweet.UnitTests;

public sealed partial class ProjectsWorkspaceTests
{
    private static ProjectMember AddMember(Api api, string name, string role, string portrait, Guid? reportsTo, params Guid[] teams)
    {
        var id = portrait == "producer" ? api.ManagerId : Guid.NewGuid();
        var installation = Guid.NewGuid();
        api.Users.Add(new(id, api.OrganizationId, reportsTo, null, null, name, null, 1, 0, DateTimeOffset.UtcNow)
            { AgentInstallationId = installation });
        api.Installations.Add(JsonSerializer.SerializeToElement(new { id = installation, agentId = portrait,
            imageUrl = $"_content/CSweet.UI/images/agents/video-game-{portrait}-v1.{(portrait == "director" ? "png" : "jpg")}" }));
        return new(id, name, role) { TeamIds = teams };
    }

    private static Api PeopleProject()
    {
        var api = new Api { Populated = true };
        var design = Resource() with { ResourceType = "Team", Title = "Design" };
        var production = Resource() with { ResourceType = "Team", Title = "Production" };
        ProjectMember Member(string name, string role, string portrait, params Guid[] teams) =>
            AddMember(api, name, role, portrait, null, teams);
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
    public async Task PeopleGraphFollowsEmployeeReportingLinesAndKeepsProjectRoles()
    {
        var api = new Api { Populated = true };
        var team = Resource() with { ResourceType = "Team", Title = "Video Game Team" };
        ProjectMember Member(string name, string role, string portrait, Guid reportsTo) =>
            AddMember(api, name, role, portrait, reportsTo, team.Id);
        var ceo = Guid.NewGuid();
        api.Users.Add(new(ceo, api.OrganizationId, null, null, null, "Owner", null, 0, 0, DateTimeOffset.UtcNow));
        var director = Member("Marcus Vale", "Video Game Director", "director", ceo);
        var producer = Member("Gabriel Reyes", "Video Game Producer", "producer", director.Id);
        var creative = Member("Naomi Chen", "Video Game Creative Director", "creative-director", director.Id);
        var technical = Member("Victor Lin", "Video Game Technical Director", "technical-director", director.Id);
        var engineer = Member("Adrian Silva", "Video Game Engineer", "engineer", producer.Id);
        var tester = Member("Rohan Desai", "Video Game QA", "qa", producer.Id);
        api.Detail = api.Inspection() with { Teams = [team with { ActorOrganizationUserId = director.Id }] };
        api.Overview = new(api.ProjectId, "Neon Breaker", "", "Active", "Development", null, null, api.ManagerId, null, null, null,
            1, DateTimeOffset.UtcNow, 1, 1, 1, 1, 0, null)
        {
            AccountableManagerName = producer.Name, Members = [producer, engineer, creative, tester, technical, director]
        };
        var html = await Render(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId, ["Tab"] = "people" });
        if (Environment.GetEnvironmentVariable("CSWEET_DETAIL_PREVIEWS") is string path)
            await File.WriteAllTextAsync(Path.Combine(path, "people-reporting.html"), html);
        var graph = html.Split("class=\"team-graph\"")[1].Split("<details")[0];
        Assert.DoesNotContain("Owner", graph);
        Assert.Matches(@">Video Game Team</strong>\s*<span class=""count""[^>]*>6</span>", graph);
        Assert.Matches(@">Team lead</span>\s*<strong[^>]*>Marcus Vale</strong>", graph);
        Assert.Matches(@">Project manager</span>\s*<strong[^>]*>Gabriel Reyes</strong>", graph);
        Assert.Single(Regex.Matches(graph, "Project manager"));
        Assert.Equal(new[]
        {
            (director.Name, (string?)null), (producer.Name, director.Name), (engineer.Name, producer.Name),
            (tester.Name, producer.Name), (creative.Name, director.Name), (technical.Name, director.Name)
        }, ReportingLines(graph));
        Assert.Single(api.Paths, p => p.EndsWith("/users"));
        Assert.Single(api.Paths, p => p.EndsWith("/installations"));
    }

    // Read the actual nested lists so a badge or a sort order cannot stand in for a reporting line.
    private static List<(string Name, string? Manager)> ReportingLines(string graph)
    {
        var result = new List<(string, string?)>();
        var path = new Stack<string>();
        foreach (Match tag in Regex.Matches(graph, @"<li\b[^>]*>\s*<a\b[^>]*>.*?<strong[^>]*>(?<name>[^<]+)</strong>|</li>", RegexOptions.Singleline))
        {
            if (tag.Value == "</li>") { path.Pop(); continue; }
            var name = tag.Groups["name"].Value;
            result.Add((name, path.TryPeek(out var parent) ? parent : null));
            path.Push(name);
        }
        return result;
    }

    private static void SetManager(Api api, string employee, string manager)
    {
        var index = api.Users.FindIndex(u => u.DisplayName == employee);
        api.Users[index] = api.Users[index] with { ReportsToOrganizationUserId = api.Users.Single(u => u.DisplayName == manager).Id };
    }

    [Fact]
    public async Task PeopleGraphRefreshesReportingLinesOnDirectoryChangeAndReconnectWithoutPortraits()
    {
        var api = PeopleProject();
        api.Installations.Add(JsonSerializer.SerializeToElement("invalid installation"));
        SetManager(api, "Adrian Park", "Gabriel Reyes");
        await Render<Projects>(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId, ["Tab"] = "people" },
            (realtime, read) =>
            {
                string? Manager() => ReportingLines(read().Split("class=\"team-graph\"")[1].Split("<details")[0])
                    .Single(x => x.Name == "Adrian Park").Manager;
                Assert.Equal("Gabriel Reyes", Manager());
                SetManager(api, "Adrian Park", "Naomi Chen");
                var change = new EmployeeDirectoryChangedEvent(api.OrganizationId, api.Users.Single(u => u.DisplayName == "Adrian Park").Id, "Updated");
                var hint = new AppRealtimeEventEnvelope(Guid.NewGuid(), 1, AppRealtimeEvents.EmployeeDirectoryChanged,
                    api.OrganizationId, "employee", DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(change));
                var receive = typeof(AppRealtimeState).GetMethod("Receive", BindingFlags.Instance | BindingFlags.NonPublic)!;
                receive.Invoke(realtime, [hint]);
                receive.Invoke(realtime, [hint]);
                Assert.Equal("Naomi Chen", Manager());
                Assert.Equal(2, api.Paths.Count(path => path.EndsWith("/users")));

                SetManager(api, "Adrian Park", "Gabriel Reyes");
                var reconnect = (Action)typeof(AppRealtimeState).GetField("Reconnected", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(realtime)!;
                reconnect();
                Assert.Equal("Gabriel Reyes", Manager());
                Assert.Equal(3, api.Paths.Count(path => path.EndsWith("/users")));
                return Task.CompletedTask;
            });
    }

    [Fact]
    public async Task PeopleGraphKeepsValidBranchesWhenReportingLinesAreCyclicOrMissing()
    {
        var api = PeopleProject();
        SetManager(api, "Gabriel Reyes", "Naomi Chen");
        SetManager(api, "Naomi Chen", "Gabriel Reyes");
        SetManager(api, "Adrian Park", "Naomi Chen");
        SetManager(api, "Maya Santos", "Maya Santos");
        SetManager(api, "Jordan Lee", "Eli Rivera");
        api.Users.RemoveAll(u => u.DisplayName == "Eli Rivera");

        var html = await Render(api, new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId, ["Tab"] = "people" });
        var lines = ReportingLines(html.Split("class=\"team-graph\"")[1].Split("<details")[0]).ToDictionary(x => x.Name, x => x.Manager);
        Assert.Equal(6, lines.Count);
        Assert.Equal("Naomi Chen", lines["Adrian Park"]);
        Assert.All(lines.Where(pair => pair.Key != "Adrian Park"), pair => Assert.Null(pair.Value));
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
        Assert.Single(Regex.Matches(graph, "Adrian Park"));
        Assert.Matches(@"Adrian Park</strong>\s*<small[^>]*>Engineer</small>\s*<small class=""membership""[^>]*>Design · Production</small>", WebUtility.HtmlDecode(graph));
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
        SetManager(api, "Gabriel Reyes", "Naomi Chen");
        SetManager(api, "Adrian Park", "Naomi Chen");
        SetManager(api, "Jordan Lee", "Gabriel Reyes");
        await using var provider = ProjectServices(api);
        await using var renderer = new ProjectRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.Mount<Projects>(new() { ["OrganizationId"] = api.OrganizationId, ["WorkstreamId"] = api.ProjectId, ["Tab"] = "people" });
            List<(string Name, string? Manager)> Lines() => ReportingLines(renderer.Html().Split("class=\"team-graph\"")[1].Split("<details")[0]);
            Assert.Contains(("Gabriel Reyes", "Naomi Chen"), Lines());
            Assert.Contains(("Adrian Park", "Naomi Chen"), Lines());
            await renderer.Click("aria-label", "Design");
            Assert.DoesNotContain("Maya Santos", renderer.Html());
            var remaining = Lines().ToDictionary(x => x.Name, x => x.Manager);
            Assert.Null(remaining["Gabriel Reyes"]);
            Assert.Null(remaining["Adrian Park"]);
            Assert.Equal("Gabriel Reyes", remaining["Jordan Lee"]);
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
