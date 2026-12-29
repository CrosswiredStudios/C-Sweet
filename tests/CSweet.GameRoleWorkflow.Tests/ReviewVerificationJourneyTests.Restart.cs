extern alias Quality;
using System.IO.Compression;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;
using QA = Quality::CSweet.Agent.QA.VideoGame;
using static CSweet.UnitTests.WorkDispatchRecoveryTests;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class ReviewVerificationJourneyTests
{
    private const string RestartCommit = "d79fc10970a594e3819284af12760b1e5cfc0a99";
    private bool restart;
    private bool beforeRecovery;
    private int rejections;
    private byte[]? candidateArchive;
    private string? candidateFolder;
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    private static string RestartScript => Fixture("restart-journey.cjs");
    // First attempt reproduces the missing link. The project's shared scenario alone cites index zero.
    private string CurrentScript => beforeRecovery ? RestartScript.Replace("{criterion:0}", "{kind:'observation'}") : RestartScript;
    private const string Gap = "C-Sweet QA report validation exhausted three corrections. No QA verdict was accepted. Escalate this report-processing issue to management for code correction. Collect the missing evidence or report the unresolved gap. Criterion 1 requires an independent criterion-linked journey in one run.";

    [Fact]
    public Task Restart_qa_journey() => RestartJourney();

    [Theory]
    [InlineData("measurement")]
    [InlineData("measurement-exhausted")]
    [InlineData("measurement-failure")]
    [InlineData("measurement-digest")]
    [InlineData("measurement-decision")]
    [InlineData("measurement-other-index")]
    public Task Recovery_requires_one_matching_inconclusive_measurement(string scenario) => RestartJourney(scenario);

    [Theory]
    [InlineData("changed-candidate")]
    [InlineData("revoked")]
    [InlineData("exhausted")]
    [InlineData("repeat")]
    [InlineData("other-gap")]
    [InlineData("undeclared-index")]
    [InlineData("qa-decision")]
    public Task Restart_qa_preserves_stops(string scenario) => RestartJourney(scenario);

    public sealed class RestartFactAttribute : FactAttribute
    {
        public RestartFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_RESTART_SNAPSHOT")) ||
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL_URL")))
                Skip = "Set CSWEET_RESTART_SNAPSHOT, CSWEET_REVIEW_MODEL_URL, CSWEET_REVIEW_MODEL and NODE_PATH.";
        }
    }

    [RestartFact, Trait("Category", "LiveModel")]
    public async Task Live_audit_with_scripted_restart_tools()
    {
        live = true;
        candidateFolder = Environment.GetEnvironmentVariable("CSWEET_RESTART_SNAPSHOT")!;
        candidateArchive = File.ReadAllBytes(Path.Combine(candidateFolder, "candidate.zip"));
        using var archive = new ZipArchive(new MemoryStream(candidateArchive));
        Assert.Equal(RestartCommit, archive.Comment);
        var tests = File.ReadAllText(Path.Combine(candidateFolder,"unit.log"));
        Assert.Contains("tests/restart.test.ts (7 tests)", tests);
        Assert.Contains("74 passed", tests);
        var red = File.ReadAllText(Path.Combine(candidateFolder,"red.log"));
        Assert.Contains("+   \"tick\": 7", red);
        Assert.Contains("3 failed", red);
        await RestartJourney();
        Assert.True(judgments > 0);
    }

    private async Task RestartJourney(string scenario = "fresh")
    {
        restart = true;
        var plan = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(Fixture("prism-restart-qa.json"), Json)!;
        Assert.Equal(new[]{0,1,2,3}, WorkItemVerifications.InteractionCriteria(plan));
        var measurement = scenario.StartsWith("measurement", StringComparison.Ordinal);
        var digest = new string('a', 64);
        var record = JsonSerializer.SerializeToElement(new { schemaId = "video-game.qa-interactions.v1",
            payload = new { Identity = digest, Commit = RestartCommit, BuildSha256 = digest, ScriptSha256 = digest,
                Complete = true, Run = 7, ScenarioAssessment = new { Blockers = Array.Empty<string>() },
                Report = new { SourceCommitSha = RestartCommit, ScriptSha256 = digest, Passed = true,
                    BuildSha256 = scenario == "measurement-digest" ? new string('b', 64) : digest,
                    Errors = Array.Empty<string>(), Checks = new[] {
                        new { Criterion = 0, Kind = "assertion", Satisfied = scenario != "measurement-failure" },
                        new { Criterion = scenario == "measurement-other-index" ? 1 : 0, Kind = "inconclusive", Satisfied = false } } } } });
        await ExerciseVerification(scenario, async (assignment, item, publication) =>
        {
            if (assignment.StageKey == "technical-review")
                return new WorkExecutionOutcomeV1(assignment.StageExecutionId, assignment.AttemptId, "Completed", "approved",
                    "Reviewed source", JsonSerializer.SerializeToElement(new { }),
                    [new("commit","Source",VerificationSource), new("target-commit","Target",new string('d',40))], []);
            Assert.Equal("quality", assignment.StageKey);
            Assert.Equal(plan.AcceptanceCriteria, item.Delivery!.AcceptanceCriteria);
            Assert.Contains("zero-based acceptance criterion index", assignment.Instructions);
            beforeRecovery = assignment.Attempt == 1;
            if (beforeRecovery || scenario == "repeat")
            {
                if (!live)
                {
                    var error = scenario switch
                    {
                        "other-gap" => Gap + " Criterion 2: missing evidence.",
                        "undeclared-index" => Gap.Replace("Criterion 1", "Criterion 5"),
                        _ => Gap
                    };
                    return new(assignment.StageExecutionId, assignment.AttemptId, "Blocked", "blocked", error,
                        JsonSerializer.SerializeToElement(new { qaProcessingError = error }), [],
                        scenario == "qa-decision" ? [error, WorkExecutionDiagnostics.DecisionRequired] : [error]);
                }
                var blocked = await Respond(assignment, item, publication);
                Assert.Equal(Gap, blocked.Summary);
                Assert.True(rejections >= 3);
                // Retain the captured evidence shape at the original six-run limit. The agent must
                // recover on the one additional run its existing policy permits on this new attempt.
                var retained = states.Values.Single(s => s.SchemaId == "video-game.qa-interactions.v1");
                var checks = retained.Payload.Deserialize<QA.GameQaInteractionTesting.State>(Json)!;
                Assert.Null(checks.CriterionResults!.Single(c => c.Index == 0).IndependentEvidence);
                states[retained.StateKey] = retained with { Payload = JsonSerializer.SerializeToElement(checks with { Run = 6 }, Json) };
                return blocked;
            }
            if (measurement && assignment.Attempt == 2)
            {
                var output = JsonSerializer.SerializeToElement(new { SourceCommitSha = RestartCommit, Passed = false,
                    Findings = Array.Empty<string>(), Criteria = plan.AcceptanceCriteria.Select((criterion, i) =>
                        new { Criterion = criterion, Satisfied = i != 0, Unverifiable = i == 0, MissingEvidence = i == 0 ? "Inconclusive" : null }) });
                return new(assignment.StageExecutionId, assignment.AttemptId, "Blocked", "blocked", "Decision needed", output,
                    [new("commit", "Candidate", RestartCommit)], [WorkExecutionDiagnostics.DecisionRequired,
                        scenario == "measurement-decision" ? "Separate decision" : "Unverifiable: " + plan.AcceptanceCriteria[0]]);
            }
            Assert.Equal(measurement ? 3 : 2, assignment.Attempt);
            Assert.Contains("criterion 1 (zero-based index 0)", assignment.Instructions);
            Assert.Equal(Gap, assignment.PriorOutcomes.First(o => o.StageExecutionId == assignment.StageExecutionId).Summary);
            return await Respond(assignment, item, publication);
        }, plan, RestartCommit, retainedMeasurement: measurement ? record : null);
        Assert.Equal(live ? 4 : scenario is "fresh" or "measurement" ? 2 : 0, launches);
    }

    private Task<QA.LocalBrowserResult> RestartBrowser(QA.LocalBrowserRun run, CancellationToken ct)
    {
        Assert.Equal(RestartCommit, run.Commit);
        if (run.Script != null && !(beforeRecovery && run.Script == QA.GameQaInteractionTesting.ScenarioScript))
            Assert.Equal(CurrentScript, run.Script);
        if (live) return Chromium(run, ct);
        object report = run.Script == null
            ? new QA.GameQaBrowserTesting.BrowserReport(run.RequestId, run.Commit, run.BuildHash, "Chromium fixture",
                true, [new(1280,720,true,true,false,[])], "", 0)
            : new QA.GameQaInteractionTesting.Report(run.RequestId, run.Commit, run.BuildHash, run.ScriptHash!, "Chromium fixture",
                true, [new("Tracking contact restart",true,Play,0),new("Play",true,Play,1),
                    new("Foundation",true,Play,2),new("Restore",true,Restore,3)], [], "", 0);
        return Task.FromResult(new QA.LocalBrowserResult(Archive(("result.json", JsonSerializer.Serialize(report, Json)), ("trace.zip","fixture"))));
    }

    private const string Play = "Locally served Vite build in Chromium. In normal play the paddle followed both pointer moves synchronously. First contact at launch lit the pixels next to the ball. After the ball moved, one Space restored the unlaunched session with visible ball and paddle. This exercises the Phase 0 foundation without any content dependency.";
    private const string Restore = "The committed tests/browser-scenarios/restart.json scenario passed all eight checks. In independent play one Space restored the boot ball and velocity, tick 0, launched false and empty log, visibly rendered with no relaunch. npm test passed all 74 including tests/restart.test.ts (7 tests), which dirties the ball, launch and tick and checks deep equality, cleared log and inert second identical action on the fresh restart controller. Omitting tick with npm run test:broken-restart failed three assertions (7 instead of 0).";

    private async Task<JsonElement> RestartReply(JsonElement request, Guid workspace, WorkItem item, int call, CancellationToken ct)
    {
        var criteria = item.Delivery!.AcceptanceCriteria;
        if (request.GetRawText().Contains("Audit the proposed QA pass"))
        {
            var audit = JsonSerializer.Deserialize<JsonElement>(request.GetProperty("messages")[1].GetProperty("text").GetString()!);
            Assert.Equal(criteria, audit.GetProperty("criteria").Deserialize<string[]>());
            if (beforeRecovery)
            {
                Assert.False(audit.GetProperty("independentRuns").TryGetProperty("0", out _));
                rejections++;
                return Answer(new { assessments = criteria.Select((_,i) => new { supported=i!=0, requiresJourney=true,
                    reason=i==0 ? "Missing independent sequence." : Play }) });
            }
            Assert.Contains(live ? "Run 7:" : "Run 1:", audit.GetProperty("independentRuns").GetProperty("0").GetString());
            if (live) return await Infer(request, false, ct);
            return Answer(new { assessments = criteria.Select((_,i) => new { supported=true, requiresJourney=true, reason=i==3?Restore:Play }) });
        }
        if (call == 1)
        {
            if (!beforeRecovery) Assert.Contains("zero-based index 0", request.GetRawText());
            var folder = Directory.CreateDirectory(Path.Combine(PlatformGitWorkspaceClient.LocalWorkspacePath(workspace), "dist"));
            if (candidateFolder == null) File.WriteAllText(Path.Combine(folder.FullName, "index.html"), Source);
            else
            {
                var build = Path.Combine(candidateFolder, "source", "dist");
                foreach (var path in Directory.GetFiles(build, "*", SearchOption.AllDirectories))
                {
                    var target = Path.Combine(folder.FullName, Path.GetRelativePath(build,path));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(path, target);
                }
            }
            return Tool("test_web_build", new { buildDirectory="dist", viewportWidths=new[]{1280}, requireWebGl=false });
        }
        if (beforeRecovery)
        {
            if (call == 2) return Tool("run_scenario_contract",new {});
            call -= 1 + rejections; // Scenario and audit callbacks are separate from report submissions.
        }
        if (call == 2) return Tool("save_browser_test_script", new { script = CurrentScript });
        if (call == 3) return Tool("test_web_interactions",new { testScriptPath="qa/browser-"+Hash(CurrentScript)+".cjs" });
        var last = request.GetProperty("messages").EnumerateArray().Last().ToString();
        output.WriteLine(last[..Math.Min(800,last.Length)]);
        Assert.InRange(call,4,8);
        return Tool("submit_qa_report", new { passed=true, summary=Play, findings=Array.Empty<string>(),
            validations=new[]{ new GitValidationResult("npm test",true,0,"tests/restart.test.ts (7 tests), Tests 74 passed (74)"),
                new GitValidationResult("Chromium",true,0,Play) },
            criteria=criteria.Select((criterion,i)=>new {criterion, satisfied=true, evidence=i==3?Restore:Play}) });
    }
}
