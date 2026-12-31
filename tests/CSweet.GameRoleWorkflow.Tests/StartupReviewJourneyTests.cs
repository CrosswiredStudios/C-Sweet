using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using CSweet.WorkManagement.Contracts;

namespace CSweet.GameRoleWorkflow.Tests;

internal sealed record StartupReviewIncident(string Title, string[] Requirements, string[] Criteria, string[] Constraints,
    string[] Goals, JsonElement Reply);

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("publication")]
    [InlineData("missing-declaration")]
    [InlineData("already-built")]
    [InlineData("review")]
    [InlineData("missing-receipt")]
    [InlineData("legacy")]
    [InlineData("broken")]
    [InlineData("correction-loop")]
    [InlineData("stale-publication")]
    [InlineData("advisory")]
    public async Task Adrian_startup_PR_is_reviewed_against_its_six_published_criteria(string scenario)
    {
        var incident = JsonSerializer.Deserialize<StartupReviewIncident>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "Fixtures", "prism-breaker-startup-review.json")), JsonSerializerOptions.Web)!;
        var repository = scenario is "missing-declaration" or "already-built";
        if (repository) incident = incident with { Constraints = [.. incident.Constraints[..5], "QA requires source inspection."] };
        var model = new FirstSprintModel(true) {
            Startup = incident, Pitch = string.Join(" ", incident.Goals), SetupTitle = incident.Title,
            Outcome = incident.Criteria[4], StoryCriteria = incident.Criteria[..4],
            Stack = new("PixiJS v7 WebGL renderer with a custom TypeScript game loop; collision and layout logic implemented directly (no full arcade engine)",
                "TypeScript", ["pixi.js"], "The WebGL renderer supports the desktop canvas.", "Restore and render a frame.", "package-lock.json")
        };
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        if (scenario != "publication") await platform.SeedReviewedWebPipelineAsync();
        if (repository)
        {
            var pipeline = await platform.Db.Set<ProjectPipeline>().AsTracking().SingleAsync();
            pipeline.Engine = ProjectPipelines.RepositoryEngine;
            pipeline.Specification = JsonSerializer.Serialize(new RepositoryExecution(), JsonSerializerOptions.Web);
            pipeline.WebRoot = ".";
            platform.Db.Add(new PipelineRun
            {
                Id = Guid.NewGuid(), PipelineId = pipeline.Id, RepositoryId = pipeline.RepositoryId,
                WorkstreamId = pipeline.WorkstreamId, CreatedAt = DateTimeOffset.UtcNow, Trigger = "Release",
                CommitSha = new string('a', 40), BuildId = Guid.NewGuid(), TriggerId = Guid.NewGuid(),
                Status = scenario == "already-built" ? "Succeeded" : "Failed",
                Diagnostic = scenario == "already-built" ? null : RepositoryBuild.MissingDeclaration(".csweet/pipeline.json")
            });
            await platform.Db.SaveChangesAsync();
        }
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        if (scenario == "publication") await team.PlanAcrossPipelineActivationAsync();
        else await team.PlanAsync();
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var execution = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        var board = await team.ReadPublishedBoardAsync();
        var item = Assert.Single(board.Items, i => i.Id == execution.TaskItemId);
        Assert.Contains(incident.Title, item.Title);
        Assert.Equal(incident.Criteria, item.Planning!.AcceptanceCriteria);
        Assert.Equal(incident.Requirements, item.Planning.Requirements);
        var constraints = item.Planning.Constraints!;
        if (repository)
        {
            Assert.True(ProjectPipelines.SourceReview(item.Planning));
            Assert.True(ProjectPipelines.BrowserReview(item.Planning));
            var declarations = execution.Evidence.Where(e => e.Kind == "repository-pipeline").ToArray();
            if (scenario == "already-built") Assert.Empty(declarations);
            else Assert.Equal(".csweet/pipeline.json", Assert.Single(declarations).Name);
            return;
        }
        if (scenario == "publication")
        {
            var epic = Assert.Single(board.Items, i => i.ProposalProvenance?.ProposalItemKey == "roadmap-epic-1");
            Assert.All(incident.Goals, goal => Assert.Contains(goal, epic.Planning!.Constraints!));
            Assert.Empty(constraints.Intersect(incident.Goals));
            Assert.All(incident.Constraints[..6], rule => Assert.Contains(rule, constraints));
            Assert.Equal(constraints, item.Delivery!.Constraints);
            return;
        }
        if (scenario == "legacy")
            item = item with { Planning = item.Planning with { Constraints = constraints.Union(incident.Goals).ToArray() } };
        if (scenario == "advisory")
        {
            var sha = new string('a', 40);
            var submission = new WorkExecutionOutcomeV1(execution.StageExecutionId, execution.AttemptId, WorkExecutionDispositions.Completed,
                "code-published", "Submitted the verified startup.", JsonSerializer.SerializeToElement(new { commitSha = sha }),
                [new("commit", "Task publication", sha)], []);
            await platform.ReportExecutionAsync(lease, AgentWorkResult.Success(submission));
            var pickup = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
            var assigned = pickup.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            var verdict = await team.ReviewStartupAsync(assigned, item, incident, scenario);
            Assert.Equal("approved", verdict.OutcomeCode);
            Assert.Empty(verdict.Diagnostics);
            await platform.ReportExecutionAsync(pickup, AgentWorkResult.Success(verdict));
            var card = platform.Db.WorkItemExecutions.Single(i => i.WorkItemId == item.Id);
            Assert.DoesNotContain(card.CurrentStageKey, new[] { "specialist-execution", "technical-review" });
            Assert.Contains(platform.Db.WorkItemComments, c => c.CausationId == verdict.AttemptId.ToString("D") &&
                c.Body.Contains("Advisory (no rework requested)") && c.Body.Contains("occupied port"));
            return;
        }
        if (scenario == "stale-publication")
        {
            var sha = new string('a', 40);
            var submitted = new WorkExecutionOutcomeV1(execution.StageExecutionId, execution.AttemptId, WorkExecutionDispositions.Completed,
                "code-published", "Submitted the verified startup.", JsonSerializer.SerializeToElement(new { commitSha = sha }),
                [new("commit", "Task publication", sha)], []);
            await platform.ReportExecutionAsync(lease, AgentWorkResult.Success(submitted));
            var reviewLease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
            var assigned = reviewLease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            var returned = await team.ReviewStartupAsync(assigned, item, incident, scenario);
            Assert.Equal("rejected", returned.OutcomeCode);
            Assert.False(returned.Output.GetProperty("reviewPerformed").GetBoolean());
            await platform.ReportExecutionAsync(reviewLease, AgentWorkResult.Success(returned));
            var pickup = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
            var correction = pickup.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            Assert.Equal(item.Id, correction.TaskItemId);
            Assert.Contains(correction.PriorOutcomes!, r => r.AttemptId == returned.AttemptId && r.Output.GetRawText() == returned.Output.GetRawText());
            Assert.Contains(platform.Db.WorkItemComments, c => c.WorkItemId == item.Id && c.Body.Contains("publish its current tip"));
            var retained = await CSweet.UnitTests.AgentGitPushRuleTests.PublishRetainedStartupAsync();
            var republished = submitted with { StageExecutionId = correction.StageExecutionId, AttemptId = correction.AttemptId,
                Output = JsonSerializer.SerializeToElement(new { commitSha = retained.CommitSha }),
                Evidence = [new("commit", "Republished source", retained.CommitSha!)] };
            await platform.ReportExecutionAsync(pickup, AgentWorkResult.Success(republished));
            var nextReview = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
            var nextAssignment = nextReview.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            var reviewed = await team.ReviewStartupAsync(nextAssignment, item, incident, "review", retained: retained);
            Assert.Equal("approved", reviewed.OutcomeCode);
            Assert.Contains(reviewed.Evidence, e => e.Kind == "commit" && e.Value == retained.CommitSha);
            return;
        }
        if (scenario == "correction-loop")
        {
            string? firstFinding = null;
            for (var round = 0; round < 4; round++)
            {
                var author = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
                Assert.Equal(item.Id, author.TaskItemId);
                var published = new WorkExecutionOutcomeV1(author.StageExecutionId, author.AttemptId, WorkExecutionDispositions.Completed,
                    author.PermittedOutcomes.Contains("code-published") ? "code-published" : "completed", "Published startup correction",
                    JsonSerializer.SerializeToElement(new { commitSha = (round + 1).ToString("x40") }), [], []);
                await platform.ReportExecutionAsync(lease, AgentWorkResult.Success(published));
                var reviewLease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
                var assignedReview = reviewLease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
                var review = await team.ReviewStartupAsync(assignedReview, item, incident, scenario, round);
                Assert.Equal("rejected", review.OutcomeCode);
                firstFinding ??= Assert.Single(review.Output.GetProperty("openFindingIds").EnumerateArray()).GetString();
                if (round == 3)
                    Assert.Contains(review.Output.GetProperty("resolutions").EnumerateArray(), r =>
                        r.GetProperty("findingId").GetString() == firstFinding && r.GetProperty("disposition").GetString() == "resolved");
                await platform.ReportExecutionAsync(reviewLease, AgentWorkResult.Success(review));
                lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
                var correction = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
                Assert.Contains(correction.PriorOutcomes!, r => r.AttemptId == review.AttemptId &&
                    r.Output.GetRawText() == review.Output.GetRawText());
                Assert.Contains(platform.Db.WorkItemComments, c => c.WorkItemId == item.Id &&
                    c.CausationId == review.AttemptId.ToString("D") && c.Body.Contains(round == 3 ? "Resolved" : "startup"));
            }
            return;
        }
        // Keep the production result contract, assignment and attempt together. An author
        // lease cannot be converted to a review by substituting a different stage name.
        var commit = new string('a', 40);
        var publishedStartup = new WorkExecutionOutcomeV1(execution.StageExecutionId, execution.AttemptId,
            WorkExecutionDispositions.Completed, "code-published", "Published startup candidate",
            JsonSerializer.SerializeToElement(new { commitSha = commit }), [new("commit", "Task publication", commit)], []);
        await platform.ReportExecutionAsync(lease, AgentWorkResult.Success(publishedStartup));
        var reviewWork = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
        var reviewAssignment = reviewWork.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Contains(reviewAssignment.PriorOutcomes!, o => o.AttemptId == execution.AttemptId);
        var result = await team.ReviewStartupAsync(reviewAssignment, item, incident, scenario);
        await platform.ReportExecutionAsync(reviewWork, AgentWorkResult.Success(result));
        var saved = await platform.Db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == result.StageExecutionId);
        Assert.Equal(result.OutcomeCode, saved.LastOutcomeCode);
        if (scenario == "missing-receipt")
        {
            Assert.Equal("rejected", result.OutcomeCode);
            Assert.Contains(result.Diagnostics, reason => reason.Contains(WorkItemVerificationKinds.BrowserSmokeReceiptCommand));
            return;
        }
        Assert.True(result.OutcomeCode == (scenario == "broken" ? "rejected" : "approved"), result.Summary);
        var grades = result.Output.GetProperty("criteria").EnumerateArray().ToArray();
        Assert.Equal(incident.Criteria, grades.Select(c => c.GetProperty("criterionText").GetString()));
        Assert.Equal(scenario == "broken" ? 1 : 0, grades.Count(c => !c.GetProperty("satisfied").GetBoolean()));
        Assert.Contains(result.Evidence, e => e.Kind == "target-commit");
    }

    internal sealed partial class PlanningTeam
    {
        public async Task PlanAcrossPipelineActivationAsync()
        {
            PersonalTodoItem? waiting = null;
            queue.OnDefer = (request, card) =>
            {
                if (request.Dependency?.Kind == ProjectPipelineCapabilities.Changed) waiting = card;
                return Task.FromResult(card);
            };
            await PlanAsync(reachedWait: () => waiting != null);
            Assert.NotNull(waiting);
            Assert.Equal(new PersonalTodoDependency(ProjectPipelineCapabilities.Changed, platform.Project, "missing"),
                waiting.Wait!.Dependency);
            Assert.Empty(platform.Db.WorkSprintExecutions);
            var first = Assert.Single(platform.SprintCommands).Result.Deserialize<WorkSprintPreflightResult>(JsonSerializerOptions.Web)!;
            Assert.Contains(first.Errors, e => e.Code == "item.pipeline_readiness");
            await platform.SeedReviewedWebPipelineAsync();
            // The personal board clock is simulated here. ProjectPipelineTests covers the transactional wake.
            queue.Track(waiting with { Wait = null, Status = PersonalTodoStatuses.Ready, Revision = waiting.Revision + 1 });
            queue.OnDefer = null;
            await StartHostsAsync();
            await PlanAsync();
            Assert.Single(platform.Db.WorkSprintExecutions);
        }

        public Task<WorkBoardDetail> ReadPublishedBoardAsync() =>
            platforms[platform.Gabriel.OrganizationUserId].CreateContext().Platform.Work.ReadBoardAsync(platform.Board);

        public async Task<WorkExecutionOutcomeV1> ReviewStartupAsync(WorkExecutionAssignment execution, WorkItem item,
            StartupReviewIncident incident, string scenario, int round = 0, CSweet.Contracts.SourceControl.InternalGitSnapshotResult? retained = null)
        {
            var victor = platform.Victor;
            var runtime = platforms[victor.OrganizationUserId];
            var web = JsonSerializerOptions.Web;
            var broken = scenario == "broken";
            var stage = item.StageAssignments.Single(a => a.StageKey == "technical-review");
            Assert.Equal(victor.AgentInstallationId, stage.AgentInstallationId);
            Assert.Equal(stage.StageKey, execution.StageKey);
            Assert.Equal(stage.AgentInstallationId, execution.AgentInstallationId);
            var assignment = execution;
            runtime.RegisterCapability<WorkItemReference, WorkItem>(WorkManagementCapabilityNames.ItemRead, (_, _) => Task.FromResult(item));
            var patch = "diff --git a/src/main.ts b/src/main.ts\nnew file mode 100644\n--- /dev/null\n+++ b/src/main.ts\n@@ -0,0 +1,3 @@\n" +
                "+import { Application } from 'pixi.js';\n+const app = new Application<HTMLCanvasElement>();\n+" +
                (broken ? "throw new Error('startup failed');" : "document.body.appendChild(app.view);") + "\n";
            if (retained is not null) patch = retained.DiffSummary;
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(patch)));
            if (scenario == "correction-loop")
            {
                patch += $"+// review round {round}\n";
                hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(patch)));
            }
            var candidate = new GitMergeReview(Guid.NewGuid(), platform.Repository, item.Id, item.Title, retained?.CommitSha ?? hash[..40], null, "", [], [], "AwaitingValidation") {
                ChangedFiles = ["src/main.ts"], SourceBranch = $"task/startup/r{round}", TargetBranch = item.Delivery!.BaseBranch, TargetCommitSha = new string('b', 40),
                PatchDigest = hash, ImplementationEvidence = [new("npm ci", true, 0, "Clean restore"), new("npm run build", true, 0, "Built"),
                    new(WorkItemVerificationKinds.BrowserSmokeReceiptCommand + " dist --canvas", true, 0, "Visible canvas")]
            };
            if (scenario == "missing-receipt") candidate = candidate with { ImplementationEvidence = candidate.ImplementationEvidence.Take(2).ToArray() };
            runtime.RegisterCapability<ReviewGitMergeRequest, GitMergeReview>(GitMergeCapabilities.Review, (r, _) =>
                scenario == "stale-publication"
                    ? throw new PlatformCapabilityException(GitMergeCapabilities.Review, PlatformCapabilityErrorCode.Conflict,
                        "The task branch changed; publish and review its current commit.")
                    : Task.FromResult(r.DiffRead is null ? r.IncludePatch ? candidate with { DiffSummary = patch } : candidate :
                        candidate with { DiffPage = new(hash, 0, patch.Length, patch, null) }));
            var decisions = 0;
            runtime.RegisterCapability<JsonElement, object>(PlatformCapabilities.LlmChatStream, (request, ct) => {
                var messages = request.GetProperty("messages");
                var data = JsonDocument.Parse(messages[1].GetProperty("text").GetString()!).RootElement;
                object answer;
                if (scenario == "advisory" && data.TryGetProperty("advisories", out var notes))
                {
                    Assert.Contains("occupied port", Assert.Single(notes.EnumerateArray()).GetRawText());
                    answer = new { reviews = new[] { new { confirmedDefect = false, withinScope = false,
                        unresolvedContradiction = false, reason = "The check starts with a free port.",
                        criterionNumber = (int?)null, check = "Open the page in a clean checkout." } } };
                }
                else if (scenario == "correction-loop" && data.TryGetProperty("page", out _))
                    answer = new { summary = "Checked startup behavior.", observations = Array.Empty<string>(), questions = Array.Empty<string>(),
                        blockingFindings = new[] { new { path = "src/main.ts", problem = round < 3 ? "Missing startup title" : "Incorrect startup label",
                            evidence = round < 3 ? "The title is absent." : "The label is misspelled.", correction = round < 3 ? "Set the title." : "Correct the label." } } };
                else if (scenario == "correction-loop")
                {
                    decisions++;
                    answer = new { summary = "A startup correction is required.", additionalFindings = Array.Empty<object>(),
                        resolutions = data.GetProperty("findings").EnumerateArray().Select(f => new {
                            disposition = round == 3 && f.GetProperty("finding").GetProperty("problem").GetString() == "Missing startup title" ? "resolved" : "unresolved",
                            reason = "Compared the title and label with the revised source.", evidenceOffsets = new[] { 0 } }),
                        criteria = incident.Criteria.Select(_ => new { satisfied = true, evidence = "Existing startup checks pass.", evidenceOffsets = new[] { 0 } }) };
                }
                else if (data.TryGetProperty("page", out _))
                    answer = new { summary = broken ? "Startup throws." : "Startup mounts a canvas.", blockingFindings = Array.Empty<object>(),
                        observations = Array.Empty<string>(), questions = Array.Empty<string>() };
                else
                {
                    decisions++;
                    var planning = data.GetProperty("reference").GetProperty("planning");
                    Assert.Equal(incident.Criteria, planning.GetProperty("acceptanceCriteria").EnumerateArray().Select(c => c.GetString()));
                    var schema = request.GetProperty("responseSchema").GetProperty("properties").GetProperty("criteria");
                    // A legacy ticket replays the actual invalid reply before following the corrected schema.
                    if (scenario == "legacy" && decisions == 1 || !schema.TryGetProperty("maxItems", out var count) || count.GetInt32() != incident.Criteria.Length)
                        answer = incident.Reply;
                    else
                    {
                        Assert.Contains("reference.planning.acceptanceCriteria", messages[0].GetProperty("text").GetString());
                        Assert.Equal(incident.Criteria.Length, schema.GetProperty("minItems").GetInt32());
                        answer = new { summary = broken ? "Startup fails." : "The startup slice passes.", additionalFindings = Array.Empty<object>(),
                            advisories = scenario == "advisory" ? new[] { "An occupied port is outside this clean startup check." } : Array.Empty<string>(),
                            resolutions = Array.Empty<object>(), criteria = incident.Criteria.Select((_, i) => new {
                                satisfied = !broken || i != 2, evidence = broken && i == 2 ? "main.ts throws before mount." : "Candidate source and supplied restore, build and canvas receipts support this check.",
                                evidenceOffsets = new[] { 0 } }) };
                    }
                }
                return Task.FromResult<object>(new { text = JsonSerializer.Serialize(answer, web) });
            });
            var result = await hosts[victor.OrganizationUserId].ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            Assert.True(result.Succeeded, result.Error);
            var outcome = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(web)!;
            var expectedDecisions = scenario switch { "missing-receipt" or "stale-publication" => 0, "legacy" => 2, _ => 1 };
            Assert.True(decisions == expectedDecisions, $"Expected {expectedDecisions} synthesis calls, got {decisions}. {outcome.Summary}");
            return outcome;
        }
    }
}
