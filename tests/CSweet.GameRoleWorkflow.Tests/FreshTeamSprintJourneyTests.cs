extern alias Accessibility;
extern alias Creative;
extern alias Designer;
extern alias Director;
extern alias Developer;
extern alias DeveloperTests;
extern alias Engineer;
extern alias Producer;
extern alias Quality;
extern alias Technical;

using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using GameProducer = Producer::CSweet.Agent.Producer.VideoGame;
using SoftwareDeveloper = Developer::CSweet.Agents.SoftwareDeveloper.SoftwareDeveloperAgent;
using GameEngineer = Engineer::CSweet.Agent.Engineer.VideoGame.GameEngineerAgent;
using GameTechnicalDirector = Technical::CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Blocked_proof_or_legacy_pipeline_returns_to_the_same_worker_once_after_executor_update(bool pipeline)
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        var summary = pipeline
            ? "A required check failed, so I couldn't verify that this work is ready.  Please review the failing checks in the technical details and correct the cause. Then retry the ticket so I can run the checks again.  ### Technical details  - [application-validation-failed] repository pipeline exited -1: Correct the version 1 repository pipeline JSON before submitting."
            : "A required check failed, so I couldn't verify that this work is ready.  Please review the failing checks in the technical details and correct the cause. Then retry the ticket so I can run the checks again.  ### Technical details  - [application-validation-failed] regression R1.2 exited -1: The negative control must fail with the named behavioral assertion. A green control or an unrelated exit is insufficient.";
        await platform.ReportExecutionAsync(lease, AgentWorkResult.Success(new WorkExecutionOutcomeV1(
            assignment.StageExecutionId, assignment.AttemptId, WorkExecutionDispositions.Blocked, "blocked",
            summary, JsonSerializer.SerializeToElement(new { }), [], [summary])));
        var last = await platform.Db.WorkExecutionAttempts.SingleAsync(a => a.Id == assignment.AttemptId);
        var installation = await platform.Db.AgentInstallations.SingleAsync(i => i.Id == platform.Engineer.AgentInstallationId);
        platform.Db.AgentRunLogs.Add(new() { Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
            AgentWorkItemId = lease.WorkId, AgentPackageVersion = "4.7.14", StartedAt = last.StartedAt!.Value });
        await platform.Db.SaveChangesAsync();
        Assert.Null(await platform.ClaimAsync());
        // A scheduler pass ends its unit of work. Apply the upgrade to the retained installation.
        installation = await platform.Db.AgentInstallations.SingleAsync(i => i.Id == installation.Id);
        installation.UpdatedAt = last.CompletedAt!.Value.AddTicks(1);
        installation.ConfigurationSyncStatus = CSweet.Domain.Setup.AgentConfigurationSyncStatus.Current;
        await platform.Db.SaveChangesAsync();
        await team.StartHostsAsync();
        var retry = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var resumed = retry.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(assignment.StageExecutionId, resumed.StageExecutionId);
        Assert.Equal(assignment.AssignmentRevision, resumed.AssignmentRevision);
        Assert.NotEqual(assignment.AttemptId, resumed.AttemptId);
        Assert.Null(await platform.ClaimAsync());
        Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.executor-update.recovery").ToListAsync());
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Orchestrated_completion_exposes_the_final_ticket_in_the_producers_sprint_report_after_restart()
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var run = await platform.Db.WorkSprintExecutions.Include(x => x.Items).SingleAsync();
        var item = Assert.Single(run.Items);
        var terminal = await platform.Db.WorkOrchestrationStages.FirstAsync(s =>
            s.PolicyRevisionId == run.PolicyRevisionId && s.Type == WorkOrchestrationStageType.Terminal && s.IsSuccessfulTerminal);
        // Retained state immediately after the last successful transition, before the scheduler closes the sprint.
        item.CurrentStageKey = terminal.Key;
        platform.Db.WorkStageExecutions.Add(new() { Id = Guid.NewGuid(), ItemExecutionId = item.Id,
            StageKey = terminal.Key, StageType = terminal.Type, Traversal = item.Traversal, Status = WorkStageExecutionStatus.Pending });
        await platform.Db.SaveChangesAsync();
        await platform.ClaimAsync();
        await team.StartHostsAsync();
        Assert.Empty((await team.ReadSprintReportAsync()).Sprints);
        var acceptance = await SprintAcceptance.ReadAsync(platform.Db, platform.Organization, platform.Board, default);
        Assert.True(acceptance.Pending(run.SprintId));
        var plan = await platform.Db.WorkDeliveryPlans.Include(p => p.Executions).SingleAsync();
        var tickets = WorkDeliveryService.Scopes(plan).Select(s => s.TicketWorkflow!.TicketId).ToArray();
        Assert.NotEmpty(tickets);
        Assert.All(tickets, ticket => Assert.Equal(run.SprintId, acceptance.SprintFor(ticket)));
        Assert.Null(await platform.ClaimAsync());
        Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "sprint.awaiting-acceptance").ToListAsync());
        Assert.Empty(await platform.Db.WorkSprintSnapshots.ToListAsync());
        Assert.Empty(await platform.Db.AgentPlatformEventOutbox.Where(e => e.IdempotencyKey.StartsWith("sprint-completed:")).ToListAsync());
        // Model a retained successful delivery receipt. This scenario tests the
        // sprint boundary, independent of the reviewers' judgments.
        plan = await platform.Db.WorkDeliveryPlans.Include(p => p.Executions).SingleAsync(p => p.Id == plan.Id);
        foreach (var execution in plan.Executions) execution.Status = "Completed";
        plan.Status = "Completed";
        await platform.Db.SaveChangesAsync();
        await team.StartHostsAsync();
        Assert.Null(await platform.ClaimAsync());
        var snapshot = Assert.Single((await team.ReadSprintReportAsync()).Sprints);
        Assert.Equal(run.SprintId, snapshot.SprintId);
        var last = Assert.Single(snapshot.Items);
        Assert.Equal(item.WorkItemId, last.ItemId);
        Assert.True(last.Completed);
        Assert.Equal(1, snapshot.CompletedItemCount);
        Assert.Equal(last.EstimatePoints ?? 0, snapshot.CompletedPoints);
        await platform.ClaimAsync();
        Assert.Equal(snapshot.Id, Assert.Single((await team.ReadSprintReportAsync()).Sprints).Id);
        Assert.Single(await platform.Db.AgentPlatformEventOutbox.Where(e =>
            e.IdempotencyKey.StartsWith("sprint-completed:")).ToListAsync());
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Malformed_review_proof_resumes_the_assigned_developer_once_from_checkpoint(bool reviewUpdate)
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: true);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var first = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        var incident = new DeveloperTests::CSweet.Agents.SoftwareDeveloper.Tests.ReviewProofIncident();
        var result = await incident.ExecuteAsync(assignment, output);
        var blocker = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        await platform.ReportExecutionAsync(first, result);
        var schedule = await platform.Db.AgentSchedules.AsNoTracking().SingleAsync(s => s.AgentInstallationId == platform.Gabriel.AgentInstallationId);
        Assert.Equal(assignment.StageExecutionId, schedule.PendingAttentionCorrelationId);
        var now = schedule.NextAttentionReviewAt!.Value;
        var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), schedule.PendingAttentionReason!)
            { TriggerCategory = schedule.PendingAttentionTriggerCategory, CorrelationId = schedule.PendingAttentionCorrelationId };
        await team.DeliverStoppedAsync(wake);
        var repair = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var next = repair.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(assignment.StageExecutionId, next.StageExecutionId);
        Assert.Equal(assignment.AssignmentRevision, next.AssignmentRevision);
        var direction = Assert.Single(next.Evidence!, e => e.Kind == "manager-direction").Value;
        Assert.Contains(Assert.Single(blocker.Evidence).Value, direction);
        Assert.Contains("R1.1", direction);
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(wake);
        Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToListAsync());
        var fixedResult = await incident.ExecuteAsync(next, output);
        var published = fixedResult.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        Assert.Equal("code-published", published.OutcomeCode);
        await platform.ReportExecutionAsync(repair, fixedResult);
        var review = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
        var reviewAssignment = review.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Contains(reviewAssignment.PriorOutcomes!, o => o.AttemptId == published.AttemptId &&
            o.Evidence.Any(e => e.Kind == "commit" && e.Value == published.Evidence.Single(c => c.Kind == "commit").Value));
        if (reviewUpdate)
        {
            const string failure = "File evidence did not compact enough for a reliable final review.";
            await platform.ReportExecutionAsync(review, AgentWorkResult.Success(new WorkExecutionOutcomeV1(
                reviewAssignment.StageExecutionId, reviewAssignment.AttemptId, WorkExecutionDispositions.Blocked, "blocked",
                failure, JsonSerializer.SerializeToElement(new { reviewProcessingError = failure }), [], [failure])));
            var stage = await platform.Db.WorkStageExecutions.SingleAsync(x => x.Id == reviewAssignment.StageExecutionId);
            var install = await platform.Db.AgentInstallations.Include(i => i.PackageVersion)
                .SingleAsync(i => i.Id == platform.Victor.AgentInstallationId);
            platform.Db.AgentRunLogs.Add(new() { Id = Guid.NewGuid(), AgentInstallationId = install.Id,
                AgentWorkItemId = review.WorkId, AgentPackageVersion = "6.15.42", StartedAt = DateTimeOffset.UtcNow });
            install.UpdatedAt = stage.UpdatedAt.AddSeconds(1);
            install.PackageVersion!.Version = "6.15.42";
            install.ConfigurationSyncStatus = CSweet.Domain.Setup.AgentConfigurationSyncStatus.Current;
            await platform.Db.SaveChangesAsync();
            Assert.Null(await platform.ClaimAsync(platform.Victor));
            Assert.Equal(WorkStageExecutionStatus.Blocked, (await platform.Db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == stage.Id)).Status);
            install = await platform.Db.AgentInstallations.Include(i => i.PackageVersion).SingleAsync(i => i.Id == install.Id);
            install.PackageVersion!.Version = "6.15.43";
            await platform.Db.SaveChangesAsync();
            await team.StartHostsAsync();
            var claimed = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
            var resumed = claimed.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            Assert.Equal(stage.Id, resumed.StageExecutionId);
            Assert.NotEqual(reviewAssignment.AttemptId, resumed.AttemptId);
            Assert.Contains(resumed.PriorOutcomes!, o => o.AttemptId == published.AttemptId &&
                o.Evidence.Any(e => e.Kind == "commit" && e.Value == published.Evidence.Single(c => c.Kind == "commit").Value));
            await team.StartHostsAsync();
            Assert.Null(await platform.ClaimAsync(platform.Victor));
            Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(e =>
                e.StageExecutionId == stage.Id && e.EventType == "stage.executor-update.recovery").ToListAsync());
        }
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(0)]
    [InlineData(2131)]
    [InlineData(130000)]
    public async Task Brickstorm_conditional_scope_review_creates_one_owned_check_and_allows_engineering_pickup_after_restart(int reasonLength)
    {
        const string check = "Record the spike result and whether the approved audio composition count is feasible.";
        const string reason = "A possible future change has no observed trigger.";
        var model = new FirstSprintModel(false) {
            Pitch = "Keep the approved browser stack and six distinct code-generated compositions. Run the bounded spike first.",
            PlanningCheck = check,
            PlanningReason = reason.PadRight(reasonLength, 'x')
        };
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var checkCase = Assert.Single(await platform.Db.WorkIssueCases.Where(x => x.Status == "Open").ToListAsync());
        Assert.Equal(platform.Gabriel.OrganizationUserId, checkCase.AccountableEmployeeId);
        Assert.Equal("AwaitingEvidence", checkCase.Phase);
        Assert.Contains(check, checkCase.Detail);
        Assert.Contains("WorkItem", checkCase.LinksJson);
        var ownerOverview = await platform.ReadOverviewAsOwnerAsync();
        var teamCheck = Assert.Single(ownerOverview.Team, card => card.IssueId == checkCase.Id);
        Assert.Equal(platform.Gabriel.OrganizationUserId, teamCheck.OwnerOrganizationUserId);
        Assert.Contains(teamCheck.AffectedWork, work => !string.IsNullOrWhiteSpace(work.Title));
        Assert.Empty(ownerOverview.UserActions);
        Assert.Equal(2, model.PlanningCheckReviews);
        Assert.Empty(await platform.Db.WorkstreamDecisions.ToListAsync());
        await team.RestartAndRedeliverAsync();
        Assert.Equal(checkCase.Id, (await platform.Db.WorkIssueCases.SingleAsync()).Id);
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(platform.Engineer.OrganizationUserId, assignment.OrganizationUserId);
        Assert.Contains(check, (await platform.Db.CoreWorkTasks.SingleAsync(t => t.Id == assignment.ItemId)).PlanningSpecificationJson);
        const string observation = "The recorded spike ran in Chromium and produced six distinct code-generated compositions.";
        await platform.ReportPlanningEvidenceAsync(lease, observation);
        await team.DeliverPlanningRecheckAsync();
        var resolved = await platform.Db.WorkIssueCases.SingleAsync();
        Assert.Equal(checkCase.Id, resolved.Id);
        Assert.Equal("Resolved", resolved.Status);
        Assert.Contains(observation, resolved.ResolutionEvidence);
        Assert.Equal(1, model.PlanningCheckEvidenceReviews);
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Observed_incompatibility_stops_the_affected_planning_handoff()
    {
        var model = new FirstSprintModel(false) {
            Pitch = "The field installation must work offline.\n\nAn approved site test confirmed the required identity verification calls an external service and fails without network access.",
            Outcome = "Operators can verify identities offline.", PlanningCheck = "Check offline identity verification.",
            ObservedPlanningConflict = true
        };
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync(reachedWait: () => team.PlanningBlock is not null);
        Assert.NotNull(team.PlanningBlock);
        Assert.Contains("required identity verification calls an external service", team.PlanningBlock);
        Assert.Contains("Current planning conflict", team.PlanningBlock);
        Assert.Equal(1, model.PlanningCheckReviews);
        Assert.Empty(await platform.Db.WorkIssueCases.ToListAsync());
        Assert.Empty(await platform.Db.CoreWorkTasks.ToListAsync());
        Assert.Null(await platform.ClaimAsync());
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task Fresh_team_starts_Sprint_1_and_engineer_claims_stack_setup_once_after_restart(bool dependencies) =>
        VerifyFirstClaimAsync(new FirstSprintModel(dependencies));

    [Fact, Trait("Category", "AgentHarness")]
    public Task Breakout_setup_spike_and_provider_recipe_reach_the_first_engineer_claim() =>
        VerifyFirstClaimAsync(new FirstSprintModel(false) { ReplaysBreakout = true });

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Prism_Breaker_first_epic_assigns_only_the_approved_baseline_to_Adrian(bool reviseConflictingDraft, bool refineWithoutCandidate)
    {
        var stack = JsonSerializer.Deserialize<CheckpointStack>(await File.ReadAllTextAsync(Path.Combine(
            AppContext.BaseDirectory, "Fixtures", "prism-breaker-stack.json")), JsonSerializerOptions.Web)!;
        await VerifyFirstClaimAsync(new FirstSprintModel(true) {
            Pitch = "Build a single-screen brick breaker. Start with a playable baseline and deliver audio and visual effects in later epics.",
            Outcome = "Clearing a single row of bricks scores points and allows a restart.",
            StoryCriteria = [
                "The delivered source and runtime remain a 2D top-down single-playfield baseline and do not introduce 3D presentation, 3D game pipeline, or presentation-changing post-processing such as bloom, chromatic aberration, hit-stop, screen shake, or particle juice in this increment.",
                "Restore the dependencies with npm ci and verify the playable baseline in Chromium."
            ],
            Stack = stack,
            RefineWithoutCandidate = refineWithoutCandidate,
            SupersededCriterion = reviseConflictingDraft
                ? $"From a clean checkout, launch the first runnable slice using {stack.Engine} and {stack.Language}. {stack.Setup} Commit {stack.Lockfile} and verify a clean dependency restore."
                : null
        }, ["screen shake", "hit-stop", "particle bursts", "chromatic aberration", "game-over sting"]);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("Assignment revision, traversal, and attempt must be positive.", true)]
    [InlineData("Assignment not authorized.", false)]
    public async Task Updated_executor_reclaims_only_a_rejected_initial_traversal(string reason, bool recover)
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: true);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var first = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(0, assignment.Traversal);
        await platform.ReportRejectedAsync(first, reason);
        await team.StartHostsAsync();
        var next = await platform.ClaimAsync();
        if (!recover) { Assert.Null(next); return; }
        Assert.NotNull(next);
        var resumed = next.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(assignment.StageExecutionId, resumed.StageExecutionId);
        Assert.Equal(assignment.AssignmentRevision, resumed.AssignmentRevision);
        Assert.Equal(assignment.Attempt + 1, resumed.Attempt);
        Assert.Null(await platform.ClaimAsync());
        Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.executor-update.recovery").ToArrayAsync());
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ticket19_exhausted_renewal_resumes_the_same_assignment_once_after_restart(bool software)
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: software);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var first = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var before = first.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        await platform.ReportRenewalInterruptionAsync(first);
        await team.RestartAndRedeliverAsync();
        var retry = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var after = retry.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(before.StageExecutionId, after.StageExecutionId);
        Assert.Equal(before.AssignmentRevision, after.AssignmentRevision);
        Assert.Equal(before.ItemId, after.ItemId);
        Assert.Equal(before.Attempt + 1, after.Attempt);
        Assert.Equal(platform.Engineer.OrganizationUserId, after.OrganizationUserId);
        Assert.Equal(platform.Engineer.AgentInstallationId,
            (await platform.Db.AgentWorkItems.SingleAsync(w => w.Id == retry.WorkId)).AgentInstallationId);
        Assert.Null(await platform.ClaimAsync());
        var comments = await platform.Db.WorkItemComments.Where(c => c.WorkItemId == before.TaskItemId).ToListAsync();
        var failure = Assert.Single(comments, c => c.Kind == "agent.failure");
        Assert.Contains("try again automatically", failure.Body);
        Assert.DoesNotContain("HTTP 500", failure.Body);
        Assert.Contains("\"httpStatus\":500", (await platform.Db.WorkItemActivities.SingleAsync(
            x => x.IdempotencyKey == failure.IdempotencyKey)).DataJson);
        Assert.Single(comments, c => c.Kind == "agent.recovery");
        Assert.DoesNotContain(comments, c => c.Kind == "review.result");
        Assert.Equal(2, await platform.Db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId == before.StageExecutionId));
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lost_computer_then_program_abort_explains_each_interruption_and_leases_one_retry(bool software)
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: software);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var first = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        await platform.RetireWorkerBeforeLeaseExpiresAsync(first, "The runtime assignment lease expired.", null);
        await team.RestartAndRedeliverAsync();
        var second = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        Assert.NotEqual(first.WorkId, second.WorkId);
        Assert.Equal(1, second.Attempt);
        await platform.RetireWorkerBeforeLeaseExpiresAsync(second,
            "Headquarters rejected the authenticated guest broker session: The isolated guest workload exited (process-exited, exit 134).",
            """{"peakMemoryBytes":1261826048,"log":"private-value.Out of memory."}""");
        await team.RestartAndRedeliverAsync();
        var third = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var resumed = third.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(assignment.StageExecutionId, resumed.StageExecutionId);
        Assert.Equal(assignment.AssignmentRevision, resumed.AssignmentRevision);
        Assert.Equal(assignment.TaskItemId, resumed.TaskItemId);
        Assert.Equal(3, resumed.Attempt);
        Assert.Equal(platform.Engineer.OrganizationUserId, resumed.OrganizationUserId);
        await team.RestartAndRedeliverAsync();
        Assert.Null(await platform.ClaimAsync());
        var comments = await platform.Db.WorkItemComments.Where(c => c.WorkItemId == assignment.TaskItemId).ToListAsync();
        var failures = comments.Where(c => c.Kind == "agent.failure").OrderBy(c => c.CreatedAt).ToArray();
        Assert.Equal(2, failures.Length);
        Assert.StartsWith("Attempt 1", failures[0].Body);
        Assert.Contains("could no longer confirm", failures[0].Body);
        Assert.StartsWith("Attempt 2", failures[1].Body);
        Assert.Contains("reported that it ran out of memory", failures[1].Body);
        Assert.All(failures, failure =>
        {
            Assert.Contains("try again automatically", failure.Body);
            Assert.DoesNotContain("heartbeat", failure.Body);
            Assert.DoesNotContain("private-value", failure.Body);
        });
        Assert.Equal(2, comments.Count(c => c.Kind == "agent.recovery"));
        var attempts = await platform.Db.WorkExecutionAttempts.Where(a => a.StageExecutionId == assignment.StageExecutionId).ToListAsync();
        Assert.Equal(3, attempts.Count);
        Assert.Equal(third.WorkId, Assert.Single(attempts, a => a.Status == WorkExecutionAttemptStatus.Running).AgentWorkItemId);
        var active = await platform.Db.AgentWorkItems.SingleAsync(i => i.Id == third.WorkId);
        Assert.Equal(platform.Engineer.AgentInstallationId, active.AgentInstallationId);
        Assert.Equal(0, active.ResourceReplacementCount);
        Assert.Equal(0, active.RequestedMemoryMb);
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Repeated_unnamed_timeout_gets_one_manager_diagnosis_on_original_assignment()
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: true);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var first = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        await platform.ReportTimeoutAsync(first, null);
        for (var i = 0; i < 2; i++)
            await platform.ReportTimeoutAsync(Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync()), null);
        var stage = await platform.Db.WorkStageExecutions.SingleAsync(s => s.Id == assignment.StageExecutionId);
        Assert.Equal(WorkStageExecutionStatus.Blocked, stage.Status);
        Assert.Contains("cause=workspace.command.timeout", stage.LastError);
        var work = platform.Db.WorkExecutionAttempts.Where(a => a.StageExecutionId == stage.Id).Select(a => a.AgentWorkItemId);
        Assert.Equal(3, await platform.Db.AgentWorkAttempts.CountAsync(a => work.Contains(a.AgentWorkItemId)));
        var schedule = await platform.Db.AgentSchedules.AsNoTracking().SingleAsync(s => s.AgentInstallationId == platform.Gabriel.AgentInstallationId);
        Assert.Equal("work.stage-stopped", schedule.PendingAttentionTriggerCategory);
        Assert.Equal(stage.Id, schedule.PendingAttentionCorrelationId);
        var now = schedule.NextAttentionReviewAt!.Value;
        var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), schedule.PendingAttentionReason!)
            { TriggerCategory = schedule.PendingAttentionTriggerCategory, CorrelationId = schedule.PendingAttentionCorrelationId };
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(wake);
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var next = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(assignment.StageExecutionId, next.StageExecutionId);
        Assert.Equal(assignment.AssignmentRevision, next.AssignmentRevision);
        Assert.Contains("bounded diagnostics", Assert.Single(next.Evidence, e => e.Kind == "manager-direction").Value);
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(wake);
        await platform.ReportTimeoutAsync(lease, null);
        platform.Db.ChangeTracker.Clear();
        var controls = new WorkOrchestrationService(platform.Db, TimeProvider.System);
        var denied = await Assert.ThrowsAsync<InvalidOperationException>(() => controls.RetryAsync(platform.Organization,
            platform.Board, stage.Id, platform.Gabriel.AgentInstallationId,
            new(next.AssignmentRevision, "another-diagnosis", "Investigate the same failure again.")));
        Assert.Contains("budget", denied.Message);
        Assert.Null(await platform.ClaimAsync());
        Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToArrayAsync());
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(true, "node scripts/export-setup-record.mjs setup.json")]
    [InlineData(false, "node scripts/export-setup-record.mjs setup.json")]
    [InlineData(true, "npm run verify:scaffold")]
    [InlineData(true, "npm run verify:visual-loop")]
    [InlineData(false, "npm run verify:visual-loop")]
    public async Task Workspace_timeout_names_the_command_on_the_ticket_and_preserves_recovery_evidence(bool automatic, string command)
    {
        const string checkpoint = "e36ffb1ba0a4bbbc634083761688844e7ac61afb";
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: true);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var first = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        platform.Db.SourceControlWorkspaces.Add(new() { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
            WorkItemId = assignment.TaskItemId, AssignmentRevision = assignment.AssignmentRevision, TeamId = platform.Team,
            RepositoryId = platform.Repository, AgentInstallationId = platform.Engineer.AgentInstallationId,
            CheckpointAt = DateTimeOffset.UnixEpoch, CheckpointDigest = checkpoint,
            Status = CSweet.Domain.Setup.SourceControlWorkspaceStatus.Ready });
        await platform.Db.SaveChangesAsync();
        await platform.ReportTimeoutAsync(first, command);
        var firstComment = await platform.Db.WorkItemComments.SingleAsync(c => c.WorkItemId == assignment.TaskItemId &&
            c.Kind == "agent.failure");
        Assert.Contains("A step took longer than allowed", firstComment.Body);
        Assert.Contains("saved copy", firstComment.Body);
        Assert.Contains("try again automatically", firstComment.Body);
        Assert.DoesNotContain(command, firstComment.Body);
        var second = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var firstRetry = second.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        var interrupted = Assert.Single(firstRetry.Evidence, e => e.Kind == "workspace-command-timeout");
        Assert.Equal(command, interrupted.Name);
        Assert.Contains(checkpoint, interrupted.Value);
        await platform.ReportTimeoutAsync(second, command);
        var stage = await platform.Db.WorkStageExecutions.SingleAsync(s => s.Id == assignment.StageExecutionId);
        Assert.Equal(WorkStageExecutionStatus.Blocked, stage.Status);
        Assert.Contains("cause=workspace.command.timeout", stage.LastError);
        Assert.Contains(command, stage.LastError);
        var manager = Guid.NewGuid();
        var direction = new CommunicationMessageReceivedEvent(Guid.NewGuid(), Guid.NewGuid().ToString(), manager.ToString(),
            $"Retry ticket {assignment.Identifier}: Daniel, repair the exporter and submit the result for review.", new Dictionary<string, string> {
                [CommunicationMessageContextKeys.SenderEmployeeType] = "Human",
                [CommunicationMessageContextKeys.SenderOrganizationUserId] = manager.ToString(),
                ["senderIsReportingAncestor"] = "true" }, Guid.NewGuid(), 1, Guid.NewGuid());
        var schedule = await platform.Db.AgentSchedules.AsNoTracking().SingleAsync(s => s.AgentInstallationId == platform.Gabriel.AgentInstallationId);
        Assert.Equal("work.stage-stopped", schedule.PendingAttentionTriggerCategory);
        Assert.Equal(stage.Id, schedule.PendingAttentionCorrelationId);
        var now = schedule.NextAttentionReviewAt!.Value;
        var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), schedule.PendingAttentionReason!)
            { TriggerCategory = schedule.PendingAttentionTriggerCategory, CorrelationId = schedule.PendingAttentionCorrelationId };
        if (automatic) await team.DeliverStoppedAsync(wake);
        else await team.DeliverDirectionAsync(direction);
        var repaired = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var next = repaired.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal("Daniel Kim", platform.Engineer.DisplayName);
        Assert.Equal(platform.Engineer.AgentInstallationId, (await platform.Db.AgentWorkItems.SingleAsync(w => w.Id == repaired.WorkId)).AgentInstallationId);
        Assert.Equal(assignment.ItemId, next.ItemId);
        Assert.Equal(assignment.StageExecutionId, next.StageExecutionId);
        var evidence = Assert.Single(next.Evidence!, e => e.Kind == "manager-direction");
        Assert.Contains(command, evidence.Value);
        Assert.Contains(checkpoint, evidence.Value);
        Assert.Equal(interrupted, Assert.Single(next.Evidence, e => e.Kind == "workspace-command-timeout"));
        await team.StartHostsAsync();
        if (automatic) await team.DeliverStoppedAsync(wake);
        else await team.DeliverDirectionAsync(direction);
        Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToListAsync());
        if (command == "npm run verify:scaffold")
        {
            var result = await new DeveloperTests::CSweet.Agents.SoftwareDeveloper.Tests.ShatterpointExecutionTests(output)
                .RunTimeoutRepairAsync(next);
            var published = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
            Assert.Equal("code-published", published.OutcomeCode);
            await platform.ReportExecutionAsync(repaired, result);
            Assert.Equal(WorkExecutionAttemptStatus.Completed,
                (await platform.Db.WorkExecutionAttempts.SingleAsync(a => a.Id == next.AttemptId)).Status);
        }
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Whole_story_ticket_is_refined_and_independent_authors_claim_parallel_work()
    {
        var model = new FirstSprintModel(true) { SplitDelivery = true, SetupTitle = "Clean-Checkout PixiJS Breakout Core Slice",
            StoryCriteria = ["Boot the canvas from a clean checkout.", "Reverse the ball velocity at the wall."], Outcome = "Show one rally on the canvas." };
        await using var platform = new FreshTeamSprintPlatform(secondEngineer: true);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        Assert.True(model.ReviewedStoryCopy);
        var tasks = await platform.Db.CoreWorkTasks.Where(t => t.IsExecutable && t.ProposalItemKey != null).OrderBy(t => t.ProposalItemKey).ToListAsync();
        Assert.Equal(3, tasks.Count);
        Assert.All(tasks, t => Assert.Equal(team.StoryAnswer.SessionId, t.ProposalCoordinationSessionId));
        Assert.Equal(2, tasks.Take(2).Select(t => t.AccountableOrganizationUserId).Distinct().Count());
        var dependency = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(tasks[2].PlanningSpecificationJson!, JsonSerializerOptions.Web)!;
        Assert.Equal(tasks.Take(2).Select(t => t.Id).Order(), dependency.DependencyItemIds.Order());
        foreach (var author in platform.Engineers)
        {
            var lease = await platform.ClaimAsync(author);
            Assert.NotNull(lease);
            var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            Assert.Equal(tasks.Take(2).Single(t => t.AccountableOrganizationUserId == author.OrganizationUserId).Id, assignment.ItemId);
            Assert.Null(await platform.ClaimAsync(author));
        }
        Assert.Equal(2, await platform.Db.AgentWorkAttempts.CountAsync());
    }

    [Fact, Trait("Category", "AgentHarness")]
    public Task Indivisible_story_with_a_reviewed_reason_reaches_one_worker_lease() =>
        VerifyFirstClaimAsync(new FirstSprintModel(false) { SetupTitle = "Playable opening scene",
            Outcome = "The selected tile moves one square.", StoryCriteria = ["A keypress moves that tile exactly once."],
            IndivisibleReason = "Both checks observe the same single tile movement from one keypress." });

    [Fact, Trait("Category", "AgentHarness")]
    public Task Neon_Breaker_two_approved_outline_documents_reach_the_assigned_engineer() =>
        VerifyFirstClaimAsync(new FirstSprintModel(false) {
            AdditionalApprovedSource = "Each keypress moves the selected tile exactly one square."
        });

    private static async Task VerifyFirstClaimAsync(FirstSprintModel model, string[]? deferredFeatures = null)
    {
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        if (model.AdditionalApprovedSource is { } source)
            await platform.AddApprovedPlanningSourceAsync(source);
        Assert.Empty(await platform.Db.WorkSprints.ToListAsync());
        Assert.Empty(await platform.Db.CoreWorkTasks.ToListAsync());
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        if (model.AdditionalApprovedSource is not null)
        {
            var outline = team.OutlineHandoff;
            Assert.Equal(2, outline.Payload.GetProperty("documentReferences").GetArrayLength());
            Assert.False(outline.Payload.TryGetProperty("storyReview", out _));
        }
        if (model.SupersededCriterion is not null)
        {
            var request = team.AcceptedStoryRequest.Payload;
            var review = request.GetProperty("storyReview").Deserialize<CollaborationDocumentReference>(JsonSerializerOptions.Web)!;
            var revision = await platform.Db.ArtifactRevisions.SingleAsync(r => r.Id == review.RevisionId && r.ArtifactId == review.DocumentId);
            var document = await platform.Db.CoreArtifacts.SingleAsync(a => a.Id == review.DocumentId);
            Assert.Equal("video-game.story-review.handoff.v1", document.DocumentType);
            Assert.Equal(revision.ContentSha256, review.ContentSha256);
            var references = request.GetProperty("documentReferences").EnumerateArray().Select(r =>
                r.Deserialize<CollaborationDocumentReference>(JsonSerializerOptions.Web)!).ToArray();
            Assert.Equal(team.OutlineHandoff.Payload.GetProperty("documentReferences").EnumerateArray().Select(r =>
                r.Deserialize<CollaborationDocumentReference>(JsonSerializerOptions.Web)!).Append(review), references);
        }
        var sprint = Assert.Single(await platform.Db.WorkSprints.ToListAsync());
        Assert.Equal(1, sprint.Sequence);
        Assert.Equal(WorkSprintStatus.Active, sprint.Status);
        var setup = Assert.Single(await platform.Db.CoreWorkTasks.Where(t => t.SprintId == sprint.Id && t.IsExecutable).ToListAsync());
        Assert.Equal(platform.Engineer.OrganizationUserId, setup.AccountableOrganizationUserId);
        Assert.Equal(team.StoryAnswer.SessionId, setup.ProposalCoordinationSessionId);
        var planning = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(setup.PlanningSpecificationJson!, JsonSerializerOptions.Web)!;
        var stack = model.Stack;
        var decision = Assert.Single(planning.Constraints!, c => c.Contains(stack.Rationale, StringComparison.Ordinal));
        Assert.Contains(stack.Engine, decision);
        Assert.Contains(stack.Language, decision);
        Assert.All(stack.Libraries, library => Assert.Contains(library, decision));
        var delivery = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(setup.DeliverySpecificationJson!, JsonSerializerOptions.Web)!;
        Assert.Equal("Code", delivery.DeliveryKind);
        var criterion = Assert.Single(delivery.AcceptanceCriteria, c => c.StartsWith("From a clean checkout, launch the entry point delivered by this ticket"));
        Assert.Contains(model.Outcome, delivery.AcceptanceCriteria);
        Assert.All(model.StoryCriteria, c => Assert.Contains(c, delivery.AcceptanceCriteria));
        foreach (var feature in deferredFeatures ?? [])
            Assert.DoesNotContain(delivery.AcceptanceCriteria.Except(model.StoryCriteria), c => c.Contains(feature, StringComparison.OrdinalIgnoreCase));
        if (stack.Lockfile is not null)
            Assert.Contains(stack.Lockfile, criterion);
        else
            Assert.All(delivery.AcceptanceCriteria, c => Assert.DoesNotMatch(@"(?i)\block[ -]?files?\b|[.-]lock\b", c));
        var lease = await platform.ClaimAsync(platform.Engineer);
        Assert.True(lease is not null, "Missing engineer lease. Stages: " +
            string.Join(", ", (await platform.Db.WorkItemExecutions.ToListAsync()).Select(s => $"{s.CurrentStageKey}/{s.Status}: {s.BlockedReason}")) +
            ". Inbox: " + string.Join(", ", (await platform.Db.AgentWorkItems.ToListAsync()).Select(w => $"{w.Name}/{w.Status}: {w.LastError}")));
        Assert.Equal(WorkManagementCapabilityNames.ExecutionRun, lease.Name);
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(setup.Id, assignment.ItemId);
        Assert.Equal(sprint.Id, assignment.SprintId);
        Assert.Equal("specialist-execution", assignment.StageKey);
        Assert.Equal(1, lease.Attempt);
        Assert.Empty(await platform.Db.WorkItemApprovals.ToListAsync());

        Assert.Equal(model.SupersededCriterion is null ? 0 : 1, model.RevisionRequests);
        if (model.RevisionRequests > 0)
        {
            var review = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(
                AppContext.BaseDirectory, "Fixtures", "prism-breaker-refine-review.json")));
            // Gabriel's revision request reached Victor as one pinned handoff document that Victor may read, not as
            // message text. It is a readable record, so it never enters the owner's approval queue.
            var handoff = Assert.Single(await platform.Db.CoreArtifacts.Where(a => a.DocumentType == "video-game.story-review.handoff.v1" &&
                a.Content.Contains(review.GetProperty("draftRevisionReason").GetString()!)).ToListAsync());
            Assert.Equal(CSweet.Domain.Core.ApprovalStatus.NotRequired, handoff.ApprovalStatus);
            Assert.StartsWith("# Story planning review: ", handoff.Content);
            Assert.Contains(review.GetProperty("actions")[0].GetProperty("rationale").GetString()!, handoff.Content);
            Assert.Contains(team.TechnicalPlanningRequests, message => message.Contains("using the attached planning review", StringComparison.Ordinal));
            Assert.True(await platform.Db.ScopedActionGrants.AnyAsync(g => g.ScopeId == handoff.Id &&
                g.SubjectId == platform.Victor.AgentInstallationId && g.Action == CSweet.Contracts.Core.ArtifactActions.Read));
        }
        // Gabriel attaches a review whenever he has guidance, not only on revisions. A restart reuses each one.
        var reviewDocuments = await platform.Db.CoreArtifacts.CountAsync(a => a.DocumentType == "video-game.story-review.handoff.v1");
        await team.RestartAndRedeliverAsync(model.RevisionRequests, replayOutline: model.AdditionalApprovedSource is not null);
        Assert.Equal(reviewDocuments, await platform.Db.CoreArtifacts.CountAsync(a => a.DocumentType == "video-game.story-review.handoff.v1"));
        Assert.Null(await platform.ClaimAsync());
        Assert.Empty(await platform.Db.WorkItemApprovals.ToListAsync());
        Assert.Single(await platform.Db.WorkSprints.ToListAsync());
        Assert.Single(await platform.Db.CoreWorkTasks.Where(t => t.ProposalItemKey == setup.ProposalItemKey).ToListAsync());
        Assert.Single(await platform.Db.WorkSprintExecutions.ToListAsync());
        Assert.Single(await platform.Db.CoreWorkTasks.Where(t => t.IsExecutable && t.ProposalItemKey != null).ToListAsync());
        Assert.Equal(lease.WorkId, (await platform.Db.AgentWorkAttempts.SingleAsync()).AgentWorkItemId);
        Assert.Equal(assignment.AttemptId, (await platform.Db.WorkExecutionAttempts.SingleAsync()).Id);
        Assert.Equal(1, model.StackChoices);
        Assert.Equal(1, model.Admissions);
        Assert.Equal(1, model.Estimates);
        if (model.ReplaysBreakout) Assert.Equal(1, model.RecipeCorrections);
    }

    // Retain each installation's platform state and coordination receipts across fresh SDK dispatchers.
    internal sealed partial class PlanningTeam
    {
        private readonly FreshTeamSprintPlatform platform;
        private readonly Guid? manager;
        private readonly FreshTeamPlanningQueue queue;
        private readonly bool allowPlanningBlock;
        private readonly Dictionary<Guid, AgentTestRuntime> platforms = [];
        private readonly Dictionary<Guid, AgentTestHost> hosts = [];
        private readonly Dictionary<string, AgentCoordinationSession> sessions = [];
        private readonly Dictionary<Guid, (AgentCoordinationTurnRequest Request, Guid Event)> deliveries = [];
        private readonly Dictionary<string, RespondToAgentCoordinationRequest> replies = [];
        private PersonalTodoAvailableEvent firstWake = null!;
        private readonly Guid firstEvent = Guid.NewGuid();
        private readonly Guid provider = Guid.NewGuid();
        private readonly Dictionary<Guid, string> modelNames = [];
        public Guid ProviderId => provider;
        public Task<WorkSprintReport> ReadSprintReportAsync() =>
            platforms[platform.Gabriel.OrganizationUserId].CreateContext().Platform.Work.ReadSprintReportAsync(platform.Board);
        public string? PlanningBlock => queue.BlockReason;
        public Task PlanScheduledSprintAsync() => PlanAsync(() => Task.FromResult((queue.NextWake(card =>
            card.CorrelationId?.StartsWith("producer-estimation:") == true || card.CorrelationId?.StartsWith("producer-readiness:") == true), Guid.NewGuid())));
        public void ConnectFeedbackPlanning(AgentTestRuntime runtime)
        {
            var actor = platform.Gabriel.OrganizationUserId;
            queue.Connect(runtime, actor);
            var client = platforms[actor].CreateContext().Platform;
            runtime.RegisterCapability<ReadAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationRead,
                (r, ct) => client.Communication.ReadCoordinationAsync(r.SessionId, ct));
            foreach (var capability in new[] { PlatformCapabilities.AgentOperatingStateRead, PlatformCapabilities.AgentOperatingStateWrite })
                runtime.RegisterCapability<JsonElement, JsonElement>(capability, (r, ct) => client.InvokeAsync<JsonElement, JsonElement>(capability, r, ct));
        }
        public string? BlockedCoordination => replies.Values.LastOrDefault(r => r.Disposition == "Blocked")?.Content;
        public IReadOnlyList<AgentTestCall> CallsOf(AgentCoordinationParticipant actor) => platforms[actor.OrganizationUserId].Calls;
        public int CoordinationSessionsTo(AgentCoordinationParticipant actor) => sessions.Values.Count(s => s.Target == actor);
        public AgentCoordinationArtifact OutlineHandoff => sessions.Values.Select(s => s.Turns[0].Artifact).OfType<AgentCoordinationArtifact>()
            .Single(a => a.Payload.TryGetProperty("progressivePlanning", out var plan) && plan.GetProperty("phase").GetString() == "Outline");

        public void SetModel(AgentCoordinationParticipant actor, string name, Func<JsonElement, CancellationToken, Task<object>> answer)
        {
            modelNames[actor.OrganizationUserId] = name;
            platforms[actor.OrganizationUserId].RegisterCapability(PlatformCapabilities.LlmChatStream, answer);
        }

        public Task<AgentOperatingState<CheckpointStack>?> ReadStackAsync()
        {
            var key = AgentOperatingStateKey.Create("game-stack:v1", new { project = platform.Project, revision = platform.RevisionId });
            return platforms[platform.Victor.OrganizationUserId].CreateContext().Platform.ReadOperatingStateAsync<CheckpointStack>(key);
        }

        public RespondToAgentCoordinationRequest StoryAnswer => replies.Values.Last(r =>
            r.Artifact?.Payload.TryGetProperty("progressivePlanning", out var evidence) == true &&
            evidence.GetProperty("phase").GetString() == "Story");
        public AgentCoordinationArtifact AcceptedStoryRequest => deliveries[StoryAnswer.SessionId].Request.Transcript[0].Artifact!;

        public PlanningTeam(FreshTeamSprintPlatform platform, FirstSprintModel model, GameProducer.ProducerAcceptedHandoff? planningSource = null,
            PersonalTodoItem? planningCard = null, Guid? manager = null, bool includeQuality = false, bool restoreTeam = false,
            Guid? providerId = null)
        {
            if (providerId.HasValue) provider = providerId.Value;
            this.platform = platform;
            this.manager = manager;
            allowPlanningBlock = model.ObservedPlanningConflict;
            queue = new(platform.Gabriel.OrganizationUserId, planningCard?.BoardId) { AllowBlock = allowPlanningBlock };
            var digest = FreshTeamSprintPlatform.Digest(model.Pitch);
            var now = DateTimeOffset.UtcNow;
            var fingerprint = FreshTeamSprintPlatform.Digest(platform.Project.ToString() + digest);
            var handoff = planningSource ?? new GameProducer.ProducerAcceptedHandoff(platform.Project, platform.PitchId, platform.RevisionId, digest,
                digest, Guid.NewGuid(), platform.PackageId, 1, now);
            var participants = new[] { platform.Gabriel, platform.Victor }.Concat(platform.Engineers);
            if (restoreTeam) participants = platform.SavedParticipants;
            foreach (var actor in includeQuality ? participants.Append(platform.Quality) : participants)
            {
                var runtime = platforms[actor.OrganizationUserId] = new();
                var state = new OperatingStateFixture(runtime);
                if (actor == platform.Victor) technicalState = state;
                if (actor == platform.Gabriel) producerState = state;
                if (actor == platform.Gabriel && !restoreTeam)
                    state.Seed("video-game/producer/portfolio", new GameProducer.ProducerOperatingState {
                        AcceptedHandoffs = new Dictionary<Guid, GameProducer.ProducerAcceptedHandoff> { [platform.Project] = handoff },
                        PlanningCycles = new Dictionary<Guid, GameProducer.ProducerPlanningCycleState> {
                            [platform.Project] = new(platform.Project, platform.Board, platform.Team, fingerprint, null, null, null, null, null, null, now) } });
                platform.Connect(runtime, actor);
                queue.Connect(runtime, actor.OrganizationUserId);
                runtime.RegisterCapability<ReadWorkstreamRequest, WorkstreamDetail>(PlatformCapabilities.WorkstreamRead, (_, _) =>
                    Task.FromResult(new WorkstreamDetail(platform.Project, "First playable", model.Pitch, [model.Outcome], "concept", "Approved",
                        platform.Gabriel.OrganizationUserId, null, null, null, "video-game-production.v2", 8, null, platform.ProfileDigest, 1)));
                runtime.RegisterCapability<TeamRosterV2Request, TeamRosterV2Response>(PlatformCapabilities.TeamRosterReadV2, (_, _) => Task.FromResult(new TeamRosterV2Response(platform.Roster, platform.Project)));
                var providerDecision = new DecisionRecord(Guid.NewGuid(), platform.Project, "video-game.toolchain-selection.v1",
                    "Select a certified provider for the 2D web packaging recipe.", "routine-certified-toolchain-selection",
                    [], "provider", "provider", DecisionStatuses.Decided, "Available for the web target.", [], null, null, null, 2, now, now);
                runtime.RegisterCapability<ReadDecisionRequest, IReadOnlyList<DecisionRecord>>(PlatformCapabilities.DecisionRead, (_, _) =>
                    Task.FromResult<IReadOnlyList<DecisionRecord>>(model.ReplaysBreakout ? [providerDecision] : []));
                runtime.RegisterCapability<ResourceChangeReadRequest, ResourceChangeReadResponse>(PlatformCapabilities.ResourceChangeRead, (_, _) => Task.FromResult(new ResourceChangeReadResponse([])));
                runtime.RegisterCapability<ResourceRead, IReadOnlyList<ResourceRequestState>>(ResourceCapabilities.Read, (_, _) => Task.FromResult<IReadOnlyList<ResourceRequestState>>([]));
                runtime.RegisterCapability<TeamRepositoryOptionsRequest, IReadOnlyList<TeamRepositoryOption>>(SourceControlCapabilities.TeamRepositoryOptions,
                    (_, _) => Task.FromResult<IReadOnlyList<TeamRepositoryOption>>([new(platform.Repository, "Game", "InternalGit", "game", "main", "PullRequest")]));
                runtime.RegisterCapability<ProvisionSourceControlRepositoryRequest, RepositoryProvisioningResult>(SourceControlCapabilities.ProvisionRepository,
                    (_, _) => Task.FromResult(new RepositoryProvisioningResult(platform.Repository, "Completed", platform.Repository, null, null)));
                runtime.RegisterCapability<ReadAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationRead,
                    (r, _) => Task.FromResult(sessions.Values.Single(v => v.Id == r.SessionId)));
                runtime.RegisterCapability<RespondToAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationRespond,
                    (r, _) => Task.FromResult(Respond(actor, r)));
                runtime.RegisterCapability<JsonElement, object>(PlatformCapabilities.LlmChatStream, (r, _) =>
                    Task.FromResult<object>(new { text = JsonSerializer.Serialize(model.Answer(actor, r), JsonSerializerOptions.Web) }));
            }
            platforms[platform.Gabriel.OrganizationUserId].RegisterCapability<StartBoardCoordinationRequest, AgentCoordinationSession>(
                CommunicationCapabilities.CoordinationStartBoard, StartSessionAsync);
            if (planningCard != null) queue.Track(planningCard);
            else queue.Add(new("Plan the accepted game", "Plan the first playable increment", "High", null, "kickoff",
                CorrelationId: $"producer-planning:{platform.Project:N}:{fingerprint}") { WorkContext = new(platform.Project, platform.Team, platform.Board, SourceFingerprint: fingerprint) });
        }

        public async Task StartHostsAsync()
        {
            var agents = new (AgentCoordinationParticipant, ICSweetAgent)[] {
                (platform.Gabriel, new GameProducer.SpecialistAgent()), (platform.Victor, new GameTechnicalDirector()) }.Concat(platform.Engineers.Select(person => (person, (ICSweetAgent)(person.Role == "software-developer" ? new SoftwareDeveloper() : new GameEngineer()))));
            if (platforms.ContainsKey(platform.Quality.OrganizationUserId))
                agents = agents.Append((platform.Quality, new Quality::CSweet.Agent.QA.VideoGame.SpecialistAgent()));
            foreach (var actor in platform.SavedParticipants.Where(a => platforms.ContainsKey(a.OrganizationUserId)))
            {
                if (actor.Role == "creative-director")
                    agents = agents.Append((actor, new Creative::CSweet.Agent.CreativeDirector.VideoGame.VideoGameCreativeDirectorAgent()));
                if (actor.Role == "game-director")
                    agents = agents.Append((actor, new Director::CSweet.Agent.Director.VideoGame.VideoGameDirectorAgent()));
                if (actor.Role == "game-designer")
                    agents = agents.Append((actor, new Designer::CSweet.Agent.GameDesigner.VideoGameDesignerAgent()));
                if (actor.Role == "game-ui-ux-accessibility-designer")
                    agents = agents.Append((actor, new Accessibility::CSweet.Agent.UiUxAccessibilityDesigner.VideoGame.SpecialistAgent()));
            }
            foreach (var (actor, agent) in agents)
            {
                var reportsTo = reportingManagers.GetValueOrDefault(actor.OrganizationUserId) ??
                    (actor == platform.Gabriel ? manager?.ToString() : null);
                var identity = new AgentIdentity(actor.OrganizationUserId.ToString(), actor.DisplayName, null, actor.Role, null, [], null, reportsTo, null) { TeamContext = platform.Roster };
                if (reviewingRelease && actor == platform.Gabriel)
                    identity = identity with { ManagedWorkstreams = [new(Guid.NewGuid(), platform.Project, actor.OrganizationUserId,
                        actor.Role, DateTimeOffset.UtcNow.AddHours(-1), null, 1)] };
                var host = hosts[actor.OrganizationUserId] = new(agent, platforms[actor.OrganizationUserId], identity, platform.Organization.ToString(), actor.AgentInstallationId.ToString());
                var settings = new Dictionary<string, JsonElement> { ["llmProviderId"] = JsonSerializer.SerializeToElement(hiredProviders.GetValueOrDefault(actor.OrganizationUserId, provider)), ["llmModel"] = JsonSerializer.SerializeToElement(modelNames.GetValueOrDefault(actor.OrganizationUserId, "scripted")) };
                var configured = await host.ApplyConfigurationAsync(new(actor.AgentInstallationId, "1.0", settings, settings.Keys.ToArray(), 1, "fixture"));
                Assert.True(configured.Succeeded, configured.Error);
            }
        }

        private readonly Dictionary<Guid, string?> reportingManagers = [];

        public async Task DeliverStoppedAsync(AgentAttentionReviewDueEvent wake)
        {
            platforms[platform.Gabriel.OrganizationUserId].RegisterCapability<ReadManagementIncidents, ManagementIncidentPage>(
                ProjectHealthCapabilities.Incidents, (_, _) => Task.FromResult(new ManagementIncidentPage([], null)));
            var result = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(AgentAttentionEvents.ReviewDue, wake, wake.ReviewId);
            Assert.True(result.Succeeded, result.Error);
        }

        public async Task DeliverPlanningRecheckAsync()
        {
            var wake = queue.NextWake(card => card.CorrelationId?.StartsWith("producer-planning:", StringComparison.Ordinal) == true);
            var eventId = Guid.NewGuid();
            for (var delivery = 0; delivery < 2; delivery++)
            {
                await StartHostsAsync();
                var result = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(PersonalTodoEvents.Available, wake, eventId);
                Assert.True(result.Succeeded, result.Error);
            }
        }

        public async Task DeliverDirectionAsync(CommunicationMessageReceivedEvent direction)
        {
            // A published installation has the delegation tools. Any accidental detour into
            // generic employee selection fails this journey before the leased retry.
            var runtime = platforms[platform.Gabriel.OrganizationUserId];
            runtime.RegisterCapability<JsonElement, JsonElement>(DelegationCapabilities.Create,
                (_, _) => throw new InvalidOperationException("A board retry must not create a delegation."));
            runtime.RegisterCapability<ReadDelegationRequest, IReadOnlyList<DelegationSnapshot>>(DelegationCapabilities.Read,
                (_, _) => Task.FromResult<IReadOnlyList<DelegationSnapshot>>([]));
            var result = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(CommunicationEvents.MessageReceived, direction, direction.TurnId);
            Assert.True(result.Succeeded, result.Error);
        }

        public async Task PlanAsync(Func<Task<(PersonalTodoAvailableEvent, Guid)>>? nextWake = null, Func<bool>? reachedWait = null,
            Func<AgentCoordinationSession, bool>? deliverSession = null, bool replayStory = true)
        {
            var existingWork = await platform.Db.CoreWorkTasks.Where(t => t.BoardId == platform.Board && t.IsExecutable)
                .Select(t => t.Id).ToListAsync();
            for (var step = 0; step < 16; step++)
            {
                var (wake, deliveryId) = nextWake is null ? (queue.NextWake(), Guid.NewGuid()) : await nextWake();
                if (firstWake is null) { firstWake = wake; deliveryId = firstEvent; }
                LastPlanningDelivery = (wake, deliveryId);
                var result = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(PersonalTodoEvents.Available, wake, deliveryId);
                Assert.True(result.Succeeded, result.Error);
                foreach (var session in sessions.Values.Where(s => s.Status == "Active" && deliverSession?.Invoke(s) != false).ToArray())
                {
                    var turn = new AgentCoordinationTurnRequest(session.Id, session.Revision, session.NextTurnOrdinal, session.Subject,
                        session.Objective, session.SuccessCriteria, session.Target, session.Initiator, false, session.Turns)
                        { SourceKind = "Board", BoardSource = session.BoardSource, WorkContext = session.WorkContext };
                    var eventId = Guid.NewGuid();
                    deliveries.Add(session.Id, (turn, eventId));
                    var answer = await hosts[session.Target.OrganizationUserId].DeliverCoordinationTurnAsync(turn, eventId);
                    Assert.True(answer.Succeeded, answer.Error);
                    if (replayStory && turn.Transcript[0].Artifact!.Payload.TryGetProperty("progressivePlanning", out var request) &&
                        request.GetProperty("phase").GetString() == "Story")
                    {
                        // Crash after the authoritative return, before the Producer can read or publish it.
                        Assert.Empty(await platform.Db.CoreWorkTasks.Where(t => t.BoardId == platform.Board && t.IsExecutable &&
                            !existingWork.Contains(t.Id)).ToListAsync());
                        await StartHostsAsync();
                        var duplicate = await hosts[session.Target.OrganizationUserId].DeliverCoordinationTurnAsync(turn, eventId);
                        Assert.True(duplicate.Succeeded, duplicate.Error);
                    }
                }
                if (reachedWait?.Invoke() == true) return;
                if (await platform.Db.WorkSprints.AnyAsync(s => s.Status == WorkSprintStatus.Active)) return;
            }
            throw new InvalidOperationException("Sprint 1 did not start: " + queue.Describe());
        }

        public async Task RestartAndRedeliverAsync(int revisionRequests = 0, int expectedEstimates = 1, int blockedSessions = 0, bool replayOutline = false)
        {
            var counts = (sessions.Count, replies.Count);
            Assert.Equal(expectedEstimates, sessions.Values.Count(s => s.Target == platform.Engineer));
            Assert.Equal(blockedSessions, sessions.Values.Count(s => s.Status == "Blocked"));
            int secondarySessions = ReopenedSession.HasValue ? 1 : 0;
            Assert.Equal(2 + revisionRequests + expectedEstimates + blockedSessions + secondarySessions, sessions.Count);
            Assert.Equal(sessions.Count - blockedSessions - secondarySessions, replies.Count);
            await StartHostsAsync();
            if (replayOutline)
            {
                var outline = Assert.Single(deliveries.Values, d => d.Request.Transcript[0].Artifact == OutlineHandoff);
                var replay = await hosts[outline.Request.Self.OrganizationUserId].DeliverCoordinationTurnAsync(outline.Request, outline.Event);
                Assert.True(replay.Succeeded, replay.Error);
            }
            var (turn, eventId) = deliveries[StoryAnswer.SessionId];
            var answer = await hosts[turn.Self.OrganizationUserId].DeliverCoordinationTurnAsync(turn, eventId);
            Assert.True(answer.Succeeded, answer.Error);
            var wake = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(PersonalTodoEvents.Available, firstWake, firstEvent);
            Assert.True(wake.Succeeded, wake.Error);
            Assert.Equal(counts, (sessions.Count, replies.Count));
        }

        private async Task<AgentCoordinationSession> StartSessionAsync(StartBoardCoordinationRequest r, CancellationToken token)
        {
            if (sessions.TryGetValue(r.IdempotencyKey, out var existing)) return existing;
            var target = platform.SavedParticipants.Single(p => p.OrganizationUserId == r.TargetOrganizationUserId);
            Assert.Equal(platform.Board, r.BoardId);
            await CSweet.Infrastructure.Communications.CoordinationDocumentSharing.ShareAsync(platform.Db, platform.Organization,
                platform.Gabriel.OrganizationUserId, platform.Gabriel.AgentInstallationId, target.AgentInstallationId, r.Artifact, token);
            await platform.Db.SaveChangesAsync(token);
            var now = DateTimeOffset.UtcNow;
            return sessions[r.IdempotencyKey] = new(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, Guid.Empty, Guid.Empty, platform.Gabriel,
                target, r.Subject, r.Objective, r.SuccessCriteria, "Active", 1, 1, target.OrganizationUserId, false, null, now, now,
                [new(Guid.NewGuid(), 0, platform.Gabriel.OrganizationUserId, "Continue", r.InitialMessage, now, Store(r.Artifact!))])
                { SourceKind = "Board", BoardSource = new(platform.Board), WorkContext = new(platform.Organization, platform.Project,
                    platform.Team, platform.Board, null, null, null, Guid.NewGuid(), null, "video-game-production.v2") };
        }

        private AgentCoordinationSession Respond(AgentCoordinationParticipant actor, RespondToAgentCoordinationRequest r)
        {
            var (key, session) = sessions.Single(pair => pair.Value.Id == r.SessionId);
            Assert.Equal(session.Target, actor);
            if (allowPlanningBlock && r.Disposition == "Blocked")
                return sessions[key] = session with { Status = r.Disposition, Revision = session.Revision + 1,
                    FinalSummary = r.Content, Turns = [.. session.Turns,
                        new(Guid.NewGuid(), r.ExpectedTurnOrdinal, actor.OrganizationUserId, r.Disposition, r.Content, DateTimeOffset.UtcNow, null)] };
            Assert.True(r.Disposition == "Completed", $"{actor.DisplayName} {session.Subject}: {r.Content}");
            Assert.NotNull(r.Artifact);
            if (replies.TryGetValue(r.IdempotencyKey, out var prior))
            {
                Assert.Equal(prior.Artifact!.Payload.GetRawText(), r.Artifact.Payload.GetRawText());
                return session;
            }
            Assert.Equal(session.Revision, r.ExpectedRevision);
            replies.Add(r.IdempotencyKey, r);
            return sessions[key] = session with { Status = r.Disposition, Revision = session.Revision + 1,
                Turns = [.. session.Turns, new(Guid.NewGuid(), r.ExpectedTurnOrdinal, actor.OrganizationUserId, r.Disposition,
                    r.Content, DateTimeOffset.UtcNow, Store(r.Artifact))] };
        }

        private static AgentCoordinationArtifact Store(AgentCoordinationArtifactSubmission a) =>
            new(a.Type, a.SchemaVersion, a.Key, a.PageOrdinal, a.IsFinalPage, a.Payload, FreshTeamSprintPlatform.Digest(a.Payload.GetRawText()));
    }
}
