using System.Text.Json;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public Task Browser_plan_reuses_the_runner_and_publishes_one_adapter() => PlanAdapterAsync(false);

    [NeonCascadeLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_browser_plan_reuses_the_runner_and_publishes_one_adapter() => PlanAdapterAsync(true);

    private async Task PlanAdapterAsync(bool live)
    {
        var model = new FirstSprintModel(false) { ScenarioAdapter = true,
            Outcome = "One input moves the tile one square, observed through a browser scenario in a generated run record.",
            SetupTitle = "Move a tile once and expose its observed movement to the browser scenario runner" };
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        await platform.SeedReviewedWebPipelineAsync();
        var team = new PlanningTeam(platform, model);
        string? brief = null;
        var admitted = false;
        foreach (var actor in new[] { platform.Victor, platform.Gabriel })
        {
            var endpoint = live ? await CheckpointModelEndpoint.OpenAsync(platform.Db, actor, platform.Organization,
                team.ProviderId, "CSWEET_NEON_CHECKPOINT") : null;
            team.SetModel(actor, endpoint?.Model ?? "ownership", async (request, ct) =>
            {
                var scripted = JsonSerializer.SerializeToElement(model.Answer(actor, request), JsonSerializerOptions.Web);
                var prompt = string.Join("\n", request.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("text").GetString()));
                if (actor == platform.Victor && scripted.TryGetProperty("items", out var items) &&
                    items.GetArrayLength() == 1 && items[0].TryGetProperty("description", out _))
                {
                    Assert.Contains("sole writer of the csweet:observed record", prompt);
                    Assert.DoesNotContain("engineer builds the shared browser scenario harness", prompt);
                    var answer = endpoint is null ? scripted.GetRawText() : await endpoint.GenerateTextAsync(request, ct);
                    using var json = JsonDocument.Parse(answer);
                    brief = json.RootElement.GetProperty("items")[0].GetProperty("description").GetString();
                    Assert.Contains("csweetScenarios", brief, StringComparison.OrdinalIgnoreCase);
                    return new { text = answer };
                }
                if (actor == platform.Gabriel && brief is not null && prompt.Contains("Return duplicate runners or writers") &&
                    prompt.Contains(model.SetupTitle))
                {
                    admitted = true;
                    if (endpoint is not null) return new { text = await endpoint.GenerateTextAsync(request, ct) };
                }
                return new { text = scripted.GetRawText() };
            });
        }
        await team.StartHostsAsync();
        await team.PlanAsync();
        Assert.True(admitted);
        var ticket = Assert.Single(await platform.Db.CoreWorkTasks.Where(t => t.SprintId != null && t.IsExecutable).ToListAsync());
        Assert.Contains(brief!, ticket.Description);
        var plan = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(ticket.PlanningSpecificationJson!, JsonSerializerOptions.Web);
        Assert.NotNull(WorkItemVerifications.BrowserInteraction(plan));
        var work = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        Assert.Equal(ticket.Id, work.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.TaskItemId);
    }
}
