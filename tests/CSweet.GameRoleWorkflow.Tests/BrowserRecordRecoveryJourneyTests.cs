extern alias DeveloperTests;
extern alias EngineerTests;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using EngineerIncident = EngineerTests::CSweet.Agent.Engineer.VideoGame.Tests.BrowserTargetIncident;
using DeveloperIncident = DeveloperTests::CSweet.Agents.SoftwareDeveloper.Tests.BrowserTargetIncident;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task Browser_target_upgrade_resumes_attempt_two_once_and_hands_both_receipts_to_review(bool substitute) =>
        ResumeAuthorAsync(substitute, false);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task Existing_integration_conflict_recovers_once_after_restart_and_returns_verified_candidate(bool substitute) =>
        ResumeAuthorAsync(substitute, true);

    private sealed class IntegrationLiveAttribute : TheoryAttribute
    {
        public IntegrationLiveAttribute()
        {
            if (TestModelEndpoint.FromEnvironment("CSWEET_RECOVERY") is null) Skip = "Configure the local recovery model.";
        }
    }

    [IntegrationLive, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    [InlineData(false)]
    [InlineData(true)]
    public Task Live_integration_repair_verifies_both_targets_and_resubmits(bool substitute) =>
        ResumeAuthorAsync(substitute, true, true);

    private async Task ResumeAuthorAsync(bool substitute, bool conflict, bool live = false)
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: substitute);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var run = await platform.Db.WorkSprintExecutions.Include(x => x.Items).SingleAsync();
        var item = Assert.Single(run.Items);
        var ticket = await platform.Db.CoreWorkTasks.SingleAsync(x => x.Id == item.WorkItemId);
        var now = DateTimeOffset.UtcNow;
        const string failure = "A required check failed, so I couldn't verify that this work is ready.  Please review the failing checks in the technical details and correct the cause. Then retry the ticket so I can run the checks again.  ### Technical details  - [application-validation-failed] node tests/verify-observations.mjs exited 1: OBSERVATION RECORD CHECK FAILED: - Observed run must be the harness fixture build (fixture-passing scenario) - Observed run must not be the site build (neon-arena-shell scenario); regenerate from fixture/ instead of index.html - Observed run must list the fixture emitted events (fixture-result) - Observed run must not contain site-shell events (canvas-inspected, arena-sampled)";
        ticket.Status = CSweet.Domain.Core.WorkTaskStatus.Blocked;
        ticket.AssignmentRevision = 8;
        ticket.BlockReason = item.BlockedReason = failure;
        item.Status = WorkItemExecutionStatus.Blocked;
        item.Traversal = 7;
        item.CurrentStageKey = "specialist-execution";

        // Historical public results from before the upgrade. Both stop notifications have already been consumed.
        WorkStageExecution Stage(int traversal, WorkStageExecutionStatus status, string code)
        {
            var stage = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = item.Id,
                StageKey = item.CurrentStageKey, StageType = WorkOrchestrationStageType.AgentExecution, Traversal = traversal,
                Status = status, PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation,
                AgentInstallationId = platform.Engineer.AgentInstallationId, OrganizationUserId = platform.Engineer.OrganizationUserId,
                LastOutcomeCode = code, CreatedAt = now, UpdatedAt = now };
            platform.Db.WorkStageExecutions.Add(stage);
            return stage;
        }
        void Retain(WorkStageExecution stage, int number, WorkExecutionOutcomeV1 result) =>
            stage.Attempts.Add(new() { Id = result.AttemptId, StageExecutionId = stage.Id, Attempt = number, CreatedAt = now,
                CompletedAt = now, Status = WorkExecutionAttemptStatus.Completed, IdempotencyKey = $"prior-{stage.Id:N}-{number}",
                ResultJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web) });
        var prior = Stage(6, WorkStageExecutionStatus.Completed, "code-published");
        prior.CompletedAt = now;
        var repository = Guid.NewGuid();
        Retain(prior, 1, EngineerIncident.Published(prior.Id, repository, conflict ? 'b' : 'a'));
        if (conflict)
        {
            var merge = Stage(6, WorkStageExecutionStatus.Completed, "integration_conflicts");
            merge.StageKey = "task-integration";
            merge.StageType = WorkOrchestrationStageType.TrustedPlatformAction;
            merge.PrincipalKind = WorkOrchestrationPrincipalKind.PlatformAction;
            merge.AgentInstallationId = merge.OrganizationUserId = null;
            merge.PlatformAction = HierarchicalWorkflows.TaskIntegrationAction;
            merge.CompletedAt = now;
            Retain(merge, 1, new(merge.Id, Guid.NewGuid(), WorkExecutionDispositions.Completed, "integration_conflicts",
                "Prepared private conflict workspace", JsonSerializer.SerializeToElement(new {
                    publicationId = Guid.NewGuid(), repositoryId = repository, assignmentRevision = 7L,
                    sourceCommitSha = new string('b', 40), targetCommitSha = new string('c', 40),
                    reworkCommitSha = new string('a', 40), targetBranch = "story", conflictPaths = new[] { "alpha.md", "beta.md" }
                }), [], []));
        }
        var stopped = Stage(7, WorkStageExecutionStatus.Blocked, "blocked");
        stopped.LastError = stopped.LastSummary = failure;
        foreach (var n in new[] { 1, 2 })
        {
            var reason = n == 1 ? "A final check rewrote evidence." : failure;
            Retain(stopped, n, new(stopped.Id, Guid.NewGuid(), WorkExecutionDispositions.Blocked, "blocked",
                reason, JsonSerializer.SerializeToElement(new { }), [], [reason]));
        }
        await platform.Db.SaveChangesAsync();

        await team.StartHostsAsync();
        var before = await platform.ReadOperationAsync(ticket.Id, stopped.Id);
        Assert.Equal(2, before.AttemptsUsed);
        Assert.True(before.MaximumAttempts >= 3);
        var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5),
            substitute ? AgentAttentionReasons.Recovered : AgentAttentionReasons.Startup);
        await team.DeliverStoppedAsync(wake);
        var lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var delivery = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.NotNull(delivery.ResultContract);
        Assert.Equal(WorkSchema.Version, delivery.ResultContract.Version);
        Assert.Equal(ticket.Id, delivery.TaskItemId);
        Assert.Equal(stopped.Id, delivery.StageExecutionId);
        Assert.Equal(8, delivery.AssignmentRevision);
        Assert.Equal(3, delivery.Attempt);
        Assert.Contains(delivery.Evidence!, e => e.Kind == "manager-direction" &&
            e.Value.StartsWith(conflict ? "Resume retained integration repair" : "Repair browser record targets"));
        if (conflict) Assert.Single(delivery.PriorOutcomes!, x => x.OutcomeCode == "integration_conflicts");
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(wake with { ReviewId = Guid.NewGuid(), TriggerCategory = "work.stage-stopped",
            CorrelationId = stopped.Id, Reason = AgentAttentionReasons.StateChanged });
        var resumed = await platform.ReadOperationAsync(ticket.Id, stopped.Id);
        Assert.Equal(before.OperationKey, resumed.OperationKey);
        Assert.Equal(before.MaximumAttempts, resumed.MaximumAttempts);
        Assert.Equal(3, resumed.AttemptsUsed);
        Assert.Equal(WorkOperationFacts.InFlight, resumed.State);
        var repaired = substitute ? await DeveloperIncident.ExecuteAsync(delivery, output, live)
            : await EngineerIncident.ExecuteAsync(delivery, output, live);
        Assert.True(repaired.Succeeded, repaired.Error);
        Assert.Null(delivery.ResultContract.CheckSubmission(delivery, repaired.Value));
        await platform.ReportExecutionAsync(lease, repaired);
        var review = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
        var published = Assert.Single(review.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.PriorOutcomes!,
            o => o.AttemptId == delivery.AttemptId && o.OutcomeCode == "code-published");
        var commands = published.Output.GetProperty("Validations").EnumerateArray().Select(v => v.GetProperty("Command").GetString()).ToArray();
        Assert.Contains("node .csweet/browser-scenarios.cjs sample --record alpha.md", commands);
        Assert.Contains("node .csweet/browser-scenarios.cjs web --record beta.md", commands);
        var retry = Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(x => x.EventType == "stage.retry.requested").ToListAsync());
        Assert.Equal(conflict ? $"producer-integration-repair:{stopped.Id:N}:8" : $"producer-browser-record-repair:{stopped.Id:N}:8", retry.IdempotencyKey);
        Assert.Single(await platform.Db.AgentWorkAttempts.Where(a => a.AgentWorkItemId == lease.WorkId).ToListAsync());
        Assert.Equal(3, await platform.Db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId == stopped.Id));
    }
}
