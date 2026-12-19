using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class BrowserFloorInferenceTheoryAttribute : TheoryAttribute
{
    public BrowserFloorInferenceTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("CSWEET_BROWSER_FLOOR_MODE") != "live")
            Skip = "Set CSWEET_BROWSER_FLOOR_MODE=live to run the Producer's admission review against the configured model.";
    }
}

public sealed partial class FreshTeamSprintJourneyTests
{
    public enum BrowserObservationPlan { MissingSource, DependencyWithoutObservation, QaProducesObservation, UnlinkedObservation, PartialObservation }

    private const string ShellTitle = "Bootstrap the restorable Prism Breaker project shell";
    private const string ReportTitle = "Record the acceptance Chromium browser and version floor";
    private const string Observation = "Record the date, acceptance Chromium channel and exact major version, WebGL 2 context creation and successful PixiJS v8 renderer initialization on the pinned candidate.";
    private const string ReportCriterion = "Commit docs/verification-target.md with one exact Chromium major version floor justified by a dated observation from the acceptance harness.";

    private static async Task<(PlanningTeam Team, FirstSprintModel Model)> PrepareBrowserFloorReviewAsync(
        FreshTeamSprintPlatform platform, BrowserObservationPlan plan)
    {
        var shellCriterion = "Restore the locked project dependencies and build the project shell from a clean checkout.";
        var qaProducesObservation = plan is BrowserObservationPlan.QaProducesObservation or BrowserObservationPlan.UnlinkedObservation;
        var linksToShell = plan is not (BrowserObservationPlan.MissingSource or BrowserObservationPlan.UnlinkedObservation);
        if (qaProducesObservation) shellCriterion += " QA's required output during the shell quality stage: " + Observation;
        if (plan == BrowserObservationPlan.PartialObservation)
            shellCriterion += " QA's required output: Record the date, acceptance Chromium channel and exact major version.";
        var model = new FirstSprintModel(true) {
            SetupTitle = ShellTitle, StoryCriteria = [shellCriterion], Outcome = ReportCriterion,
            // The inherited report consumes evidence. The separate shell task and its QA stage supply the observation.
            RunnableCriterionIndexes = [],
            Stack = new("PixiJS v8", "TypeScript", ["pixi.js"], "Render on WebGL 2.", "Restore the candidate and build the shell.", "package-lock.json")
        };
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        var shellBrief = $"Outcome: Deliver the project shell. Context: This is the first build. Pseudocode: Restore, build and launch. Assumptions: The repository is empty. Verification: {shellCriterion}";
        var reportBrief = $"Outcome: {ReportCriterion} Context: Use the project's acceptance harness. Pseudocode: {Observation} Document the floor. Assumptions: The harness channel is already available. Verification: Reject a guess or a range.";
        team.SetModel(platform.Victor, "browser-floor-fixture", (request, cancellationToken) => {
            var input = request.GetProperty("messages").EnumerateArray().Last().GetProperty("text").GetString()!;
            object answer;
            if (input.StartsWith("{\"work\":[", StringComparison.Ordinal))
                answer = new { estimates = new[] { new { points = 1, confidence = "high", rationale = "One browser target record." } },
                    capacityAssessment = new { offeredPoints = 3, rationale = "One report fits." }, assumptions = Array.Empty<string>(), blockers = Array.Empty<string>() };
            else
            {
                var scripted = JsonSerializer.SerializeToElement(model.Answer(platform.Victor, request));
                answer = scripted;
                if (scripted.TryGetProperty("tasks", out _))
                    answer = new { setupTaskIndex = 0, tasks = new[] {
                        TaskDraft(ShellTitle, shellBrief, "game-engineer", 0, []),
                        TaskDraft(ReportTitle, reportBrief, "game-technical-director", 1, linksToShell ? [0] : []) } };
                if (scripted.TryGetProperty("items", out _))
                    answer = new { items = new[] { new { proposalKey = "roadmap-epic-1.story-1.task-1", description = shellBrief },
                        new { proposalKey = "roadmap-epic-1.story-1.task-2", description = reportBrief } } };
            }
            return Task.FromResult<object>(new { text = JsonSerializer.Serialize(answer) });
        });
        return (team, model);
    }

    [BrowserFloorInferenceTheory, Trait("Category", "AgentHarness"), Trait("Inference", "Live")]
    [InlineData(BrowserObservationPlan.MissingSource)]
    [InlineData(BrowserObservationPlan.DependencyWithoutObservation)]
    [InlineData(BrowserObservationPlan.QaProducesObservation)]
    public async Task Prism_Breaker_live_Producer_reviews_the_browser_observation_source(BrowserObservationPlan plan)
    {
        await using var platform = new FreshTeamSprintPlatform();
        var (team, model) = await PrepareBrowserFloorReviewAsync(platform, plan);
        var endpoint = await CheckpointModelEndpoint.OpenAsync(platform.Db, platform.Gabriel, platform.Organization, team.ProviderId);
        var modelReplies = 0;
        team.SetModel(platform.Gabriel, endpoint.Model, async (request, token) => {
            var messages = request.GetProperty("messages");
            using var input = JsonDocument.Parse(messages[1].GetProperty("text").GetString()!);
            var facts = input.RootElement;
            if (facts.TryGetProperty("provisional", out var tickets) && tickets.ValueKind == JsonValueKind.Array &&
                tickets.EnumerateArray().Any(t => t.GetProperty("Title").GetString()!.EndsWith(ReportTitle, StringComparison.Ordinal)))
            {
                var reply = await endpoint.GenerateTextAsync(request, token, TimeSpan.FromMinutes(20));
                modelReplies++;
                return new { text = reply };
            }
            return new { text = JsonSerializer.Serialize(model.Answer(platform.Gabriel, request), JsonSerializerOptions.Web) };
        });

        string? revision = null;
        await team.StartHostsAsync();
        await team.PlanAsync(reachedWait: () => revision != null || platform.Db.CoreWorkTasks.Any(t => t.IsExecutable),
            deliverSession: session => {
                if (session.Target == platform.Victor && session.Turns[0].Artifact?.Payload is { } payload &&
                    payload.TryGetProperty("progressivePlanning", out var scope) && scope.TryGetProperty("previousDraft", out _))
                {
                    // Capture the actual return to Victor before he can change the input to this trial.
                    revision = session.Turns[0].Content;
                    return false;
                }
                return true;
            }, replayStory: false);
        Assert.True(modelReplies > 0, "Gabriel must review the two-ticket proposal using the selected inference endpoint.");
        var published = await platform.Db.CoreWorkTasks.Include(t => t.Dependencies).Where(t => t.IsExecutable).ToListAsync();
        if (plan == BrowserObservationPlan.QaProducesObservation)
        {
            Assert.Null(revision);
            var shell = Assert.Single(published, t => t.Title.EndsWith(ShellTitle, StringComparison.Ordinal));
            var report = Assert.Single(published, t => t.Title.EndsWith(ReportTitle, StringComparison.Ordinal));
            Assert.Contains(report.Dependencies, d => d.DependsOnWorkItemId == shell.Id);
            Assert.Contains(Observation, shell.PlanningSpecificationJson!);
        }
        else
        {
            Assert.Empty(published);
            Assert.NotNull(revision);
            Assert.Matches("(?i)chromium|webgl|pixi|browser|harness", revision);
            Assert.Matches("(?i)evidence|observ|measur|verif|receipt", revision);
        }
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(BrowserObservationPlan.MissingSource)]
    [InlineData(BrowserObservationPlan.DependencyWithoutObservation)]
    [InlineData(BrowserObservationPlan.UnlinkedObservation)]
    [InlineData(BrowserObservationPlan.PartialObservation)]
    [InlineData(BrowserObservationPlan.QaProducesObservation)]
    public async Task Prism_Breaker_browser_floor_requires_a_source_for_the_observation_before_sprint_start(BrowserObservationPlan plan)
    {
        await using var platform = new FreshTeamSprintPlatform();
        var (team, _) = await PrepareBrowserFloorReviewAsync(platform, plan);
        var qaProducesObservation = plan == BrowserObservationPlan.QaProducesObservation;
        await team.StartHostsAsync();
        await team.PlanAsync(reachedWait: () => platform.SprintCommands.Count > 0);
        var db = platform.Db;
        var sprint = await db.WorkSprints.SingleAsync();
        var tickets = await db.CoreWorkTasks.Include(t => t.Dependencies).Include(t => t.StageAssignments)
            .Where(t => t.IsExecutable && t.SprintId == sprint.Id).ToListAsync();
        var shell = Assert.Single(tickets, t => t.Title.EndsWith(ShellTitle, StringComparison.Ordinal));
        var report = Assert.Single(tickets, t => t.Title.EndsWith(ReportTitle, StringComparison.Ordinal));
        Assert.Equal(platform.Victor.OrganizationUserId, report.AccountableOrganizationUserId);
        Assert.Equal(team.StoryAnswer.SessionId, report.ProposalCoordinationSessionId);
        Assert.Contains(ReportCriterion, report.Description);
        if (plan is not (BrowserObservationPlan.MissingSource or BrowserObservationPlan.UnlinkedObservation))
            Assert.Equal(shell.Id, Assert.Single(report.Dependencies).DependsOnWorkItemId);
        else
            Assert.Empty(report.Dependencies);
        var shellPlan = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(shell.PlanningSpecificationJson!, JsonSerializerOptions.Web)!;
        Assert.Equal(qaProducesObservation || plan == BrowserObservationPlan.UnlinkedObservation,
            shellPlan.AcceptanceCriteria.Any(c => c.Contains(Observation, StringComparison.Ordinal)));
        var preflight = Assert.Single(platform.SprintCommands, c => c.Action == CSweet.Contracts.WorkManagement.WorkOrchestrationActions.Preflight)
            .Result.Deserialize<WorkSprintPreflightResult>(JsonSerializerOptions.Web)!;
        if (!qaProducesObservation)
        {
            Assert.False(preflight.IsValid, $"Preflight accepted {plan} with no source for Victor's required observation. Sprint state: {sprint.Status}.");
            var error = Assert.Single(preflight.Errors, e => e.ItemId == report.Id && e.Code == "item.browser_observation_source");
            Assert.Contains(Observation.TrimEnd('.'), error.Message);
            Assert.Equal(platform.Gabriel.OrganizationUserId, error.OwnerOrganizationUserId);
            var orchestration = new WorkOrchestrationService(db, TimeProvider.System);
            var rejected = await Assert.ThrowsAsync<WorkOrchestrationValidationException>(() =>
                orchestration.StartAsync(platform.Organization, platform.Board, sprint.Id, platform.Gabriel.AgentInstallationId,
                    new(sprint.Revision, "start-with-missing-observation")));
            Assert.Contains(rejected.Errors, e => e.Code == error.Code && e.ItemId == report.Id);
            Assert.Equal(WorkSprintStatus.Planned, sprint.Status);
            Assert.Empty(await db.WorkSprintExecutions.ToListAsync());
            Assert.Null(await platform.ClaimAsync(platform.Engineer));
            Assert.Null(await platform.ClaimAsync(platform.Victor));
        }
        else
        {
            var qa = Assert.Single(shell.StageAssignments, a => a.StageKey == "quality");
            Assert.Equal(platform.Roster.Members.Single(m => m.DeclaredRoleKeys.Contains("game-quality-assurance")).AgentInstallationId, qa.AgentInstallationId);
            Assert.True(preflight.IsValid, string.Join(", ", preflight.Errors.Select(e => e.Message)));
            Assert.Equal(WorkSprintStatus.Active, sprint.Status);
            var lease = await platform.ClaimAsync(platform.Engineer);
            Assert.NotNull(lease);
            Assert.Equal(shell.Id, lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.ItemId);
            Assert.Null(await platform.ClaimAsync(platform.Victor));
            Assert.Equal(WorkItemExecutionStatus.Pending, (await db.WorkItemExecutions.SingleAsync(x => x.WorkItemId == report.Id)).Status);
        }

    }

    private static object TaskDraft(string title, string description, string role, int criterion, int[] prerequisites) => new {
            title, description, workItemTypeKey = "video-game.task.v1", accountableRoleKey = role,
            requiredSpecializationKeys = Array.Empty<string>(), preferredSpecializationKeys = Array.Empty<string>(),
            storyCriterionIndexes = new[] { criterion }, additionalCriteria = Array.Empty<string>(), browserVerification = "none",
            interactionCriteria = Array.Empty<int>(), earlierTaskIndexes = prerequisites, priorTaskIndexes = Array.Empty<int>()
        };
}
