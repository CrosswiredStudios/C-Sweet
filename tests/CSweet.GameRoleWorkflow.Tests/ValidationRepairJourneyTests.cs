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
    [InlineData(false, "retained")]
    [InlineData(false, "legacy")]
    [InlineData(true, "unrelated")]
    [InlineData(true, "structured")]
    [InlineData(true, "unit")]
    [InlineData(false, "repeat")]
    [InlineData(false, "upgrade")]
    [InlineData(true, "upgrade")]
    public async Task Retained_validation_failure_returns_to_the_assigned_worker_once_after_restart(bool substitute, string scenario)
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: substitute);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var first = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        const string prefix = "A required check failed, so I couldn't verify that this work is ready.  Please review the failing checks in the technical details and correct the cause. Then retry the ticket so I can run the checks again.  ### Technical details  - [application-validation-failed] ";
        Func<WorkExecutionAssignment, Xunit.Abstractions.ITestOutputHelper, bool, bool, Task<AgentWorkResult>> execute = substitute
            ? new DeveloperTests::CSweet.Agents.SoftwareDeveloper.Tests.ValidationRepairIncident(browser: scenario != "unit", alias: scenario == "upgrade").ExecuteAsync
            : new EngineerTests::CSweet.Agent.Engineer.VideoGame.Tests.ValidationRepairIncident(alias: scenario == "upgrade").ExecuteAsync;
        AgentWorkResult result;
        if (scenario is "unrelated" or "retained")
        {
            var failure = scenario == "retained"
                ? prefix + "browser submission exited -1: Bind tests/browser-scenarios/canvas-boot.md to exactly one browser output. Retain its binding to site."
                : prefix.Replace("  ", "    ") +
                "python -m unittest exited 1: Expected the exported report to contain the saved totals.";
            result = AgentWorkResult.Success(new WorkExecutionOutcomeV1(assignment.StageExecutionId, assignment.AttemptId,
                WorkExecutionDispositions.Blocked, "blocked", failure, JsonSerializer.SerializeToElement(new { }), [], [failure]));
        }
        else
        {
            result = await execute(assignment, output, false, false);
            if (scenario == "legacy")
            {
                // Same pre-upgrade envelope and failure class as the retained ticket, with the fixture's record and target.
                var blocked = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
                var summary = prefix + "browser submission exited -1: Bind beta.md to exactly one browser output. Retain its binding to web.";
                result = AgentWorkResult.Success(blocked with { Summary = summary, Diagnostics = [summary],
                    Output = JsonSerializer.SerializeToElement(new { }), Evidence = [] });
            }
        }
        await platform.ReportExecutionAsync(first, result);
        var now = DateTimeOffset.UtcNow;
        var wake = scenario is "legacy" or "unrelated" or "retained"
            ? new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.Startup)
            : new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.StateChanged)
                { TriggerCategory = "work.stage-stopped", CorrelationId = assignment.StageExecutionId };
        await RestartAsync();
        var lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var retry = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(assignment.TaskItemId, retry.TaskItemId);
        Assert.Equal(assignment.StageExecutionId, retry.StageExecutionId);
        Assert.Equal(assignment.AssignmentRevision, retry.AssignmentRevision);
        Assert.NotEqual(assignment.AttemptId, retry.AttemptId);
        var direction = Assert.Single(retry.Evidence!, e => e.Kind == "manager-direction");
        Assert.Contains("Repair failed validation", direction.Value);
        Assert.DoesNotContain("beta.md", direction.Value);
        Assert.DoesNotContain("python", direction.Value);
        await RestartAsync();
        Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToListAsync());
        Assert.Single(await platform.Db.AgentWorkAttempts.Where(a => a.AgentWorkItemId == lease.WorkId).ToListAsync());
        if (scenario is "unrelated" or "retained") return;

        var correction = await execute(retry, output, scenario is "repeat" or "upgrade", false);
        var outcome = correction.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        if (scenario == "upgrade")
        {
            // Recreate the pre-upgrade verifier envelope, retaining the worker's actual checkpoint and stage.
            Assert.Equal("development.validation_failed.exhausted", Assert.Single(outcome.Diagnostics));
            var legacy = outcome with {
                Summary = "The check still fails after a directed repair. ### Technical details  - [application-validation-failed] browser submission exited -1: Bind beta.md to exactly one browser output. Retain its binding to preview.",
                Output = JsonSerializer.SerializeToElement(new {
                    checkpoint = Assert.Single(outcome.Evidence).Value,
                    sourceFingerprint = outcome.Output.GetProperty("sourceFingerprint"), assignmentRevision = retry.AssignmentRevision })
            };
            await platform.ReportExecutionAsync(lease, AgentWorkResult.Success(legacy));
            wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.Startup);
            await RestartAsync();
            lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
            var upgraded = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            Assert.Equal(retry.TaskItemId, upgraded.TaskItemId);
            Assert.Equal(retry.StageExecutionId, upgraded.StageExecutionId);
            Assert.Equal(retry.AssignmentRevision, upgraded.AssignmentRevision);
            Assert.NotEqual(retry.AttemptId, upgraded.AttemptId);
            Assert.Contains(upgraded.Evidence!, e => e.Kind == "manager-direction" &&
                e.Value.Contains(Assert.Single(legacy.Evidence).Value) && !e.Value.Contains("beta.md"));
            await RestartAsync();
            Assert.Equal(2, await platform.Db.WorkOrchestrationEvents.CountAsync(e => e.EventType == "stage.retry.requested"));
            Assert.Single(await platform.Db.AgentWorkAttempts.Where(a => a.AgentWorkItemId == lease.WorkId).ToListAsync());
            correction = await execute(upgraded, output, false, false);
            outcome = correction.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        }
        await platform.ReportExecutionAsync(lease, correction);
        if (scenario == "repeat")
        {
            Assert.Equal("development.validation_failed.exhausted", Assert.Single(outcome.Diagnostics));
            await RestartAsync();
            Assert.Null(await platform.ClaimAsync(platform.Engineer));
            Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToListAsync());
            return;
        }
        var review = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
        var handoff = review.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(assignment.TaskItemId, handoff.TaskItemId);
        Assert.Single(handoff.PriorOutcomes!, o => o.AttemptId == outcome.AttemptId && o.OutcomeCode == "code-published");

        async Task RestartAsync()
        {
            await team.StartHostsAsync();
            team.ProducerRuntime.RegisterCapability<ReadPortfolioRequest, PortfolioResponse>(
                PlatformCapabilities.PortfolioRead, (_, _) => Task.FromResult(new PortfolioResponse([])));
            await team.DeliverStoppedAsync(wake);
        }
    }
}
