using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public async Task Older_workforce_wait_cannot_consume_a_timer_for_independent_planning()
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        var held = team.TrackWorkforceWait();
        await team.StartHostsAsync();
        await team.PlanAsync();
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        Assert.NotEqual(Guid.Empty, lease.WorkId);
        Assert.Equal(held, team.PlanningCard(held.Id));
        await team.RestartAndRedeliverAsync();
        Assert.Equal(held, team.PlanningCard(held.Id));
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
    }

    internal sealed partial class PlanningTeam
    {
        public PersonalTodoItem PlanningCard(Guid id) => queue.Get(id);

        public PersonalTodoItem TrackWorkforceWait()
        {
            var prior = queue.Add(new("Await a roster change", null, "High", null, "separate-work",
                CorrelationId: "producer-estimation:previous"));
            var held = prior with
            {
                Status = PersonalTodoStatuses.Running,
                Wait = new(DateTimeOffset.UtcNow.AddHours(-1), "Requires a workforce update")
                    { Dependency = new("com.csweet.workforce.changed.v1", platform.Team, "8") }
            };
            queue.Track(held);
            return held;
        }
    }
}
