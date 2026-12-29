extern alias DeveloperTests;
extern alias EngineerTests;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Verification_mutation_after_upgrade_leases_the_same_worker_once_and_returns_to_review(bool legacy)
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: !legacy);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var first = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Func<WorkExecutionAssignment, Xunit.Abstractions.ITestOutputHelper, Task<AgentWorkResult>> execute = legacy
            ? new EngineerTests::CSweet.Agent.Engineer.VideoGame.Tests.VerificationMutationIncident().ExecuteAsync
            : new DeveloperTests::CSweet.Agents.SoftwareDeveloper.Tests.VerificationMutationIncident().ExecuteAsync;
        var result = await execute(assignment, output);
        var blocked = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        if (legacy)
        {
            // The retained pre-upgrade result had no structured checkpoint or operation name.
            const string summary = "A required check failed, so I couldn't verify that this work is ready.  Please review the failing checks in the technical details and correct the cause. Then retry the ticket so I can run the checks again.  ### Technical details  - [application-validation-failed] node tests/regenerate-site-observations.mjs exited -1: This check rewrote source or evidence during final verification. Keep the generated output and use a read-only validation on it, or direct fresh captures to temporary storage.";
            result = AgentWorkResult.Success(blocked with { Summary = summary, Diagnostics = [summary],
                Output = JsonSerializer.SerializeToElement(new { }), Evidence = [] });
        }
        await platform.ReportExecutionAsync(first, result);
        var now = DateTimeOffset.UtcNow;
        var stop = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.StateChanged)
            { TriggerCategory = "work.stage-stopped", CorrelationId = assignment.StageExecutionId };
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(legacy
            ? new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.Startup)
            : stop);
        var resumed = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var next = resumed.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(assignment.TaskItemId, next.TaskItemId);
        Assert.Equal(assignment.StageExecutionId, next.StageExecutionId);
        Assert.Equal(assignment.AssignmentRevision, next.AssignmentRevision);
        var reason = Assert.Single(next.Evidence!, e => e.Kind == "manager-direction").Value;
        Assert.Contains("read-only", reason);
        if (!legacy) Assert.Contains(Assert.Single(blocked.Evidence).Value, reason);
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(stop);
        Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(x => x.EventType == "stage.retry.requested").ToListAsync());
        Assert.Single(await platform.Db.AgentWorkAttempts.Where(a => a.AgentWorkItemId == resumed.WorkId).ToListAsync());
        var correction = await execute(next, output);
        var published = correction.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        await platform.ReportExecutionAsync(resumed, correction);
        var review = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
        Assert.Contains(review.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.PriorOutcomes!,
            o => o.AttemptId == published.AttemptId && o.OutcomeCode == "code-published");
    }
}
