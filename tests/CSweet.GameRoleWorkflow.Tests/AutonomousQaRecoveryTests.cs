using System.Diagnostics;
using System.Text.Json;
using CSweet.WorkManagement.Contracts;
using static CSweet.UnitTests.WorkDispatchRecoveryTests;

namespace CSweet.GameRoleWorkflow.Tests;

[Trait("Category", "AgentHarness")]
public sealed class AutonomousQaRecoveryTests
{
    public sealed class QaReplayFactAttribute : FactAttribute
    {
        public QaReplayFactAttribute(string variable)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)))
                Skip = "Requires a retained isolated QA snapshot and " + variable;
        }
    }

    [QaReplayFact("CSWEET_QA_REPLAY_RESULT")]
    public Task Archived_qa_result_reaches_done_once() => Journey("CSWEET_QA_REPLAY_RESULT", false);

    [QaReplayFact("CSWEET_QA_LIVE_OUTPUT"), Trait("Category", "LiveModel")]
    public Task Autonomous_qa_result_reaches_done_once() => Journey("CSWEET_QA_LIVE_OUTPUT", true);

    private static async Task Journey(string variable, bool live)
    {
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable(variable)!);
        var root = Directory.GetParent(output)!.FullName;
        var json = JsonSerializerOptions.Web;
        JsonElement Read(string path) => JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(path));
        var ticket = Read(Path.Combine(root, "input", "ticket.json"));
        var record = Read(Path.Combine(root, "input", "state.json")).EnumerateArray()
            .Select(r => r.GetProperty("record")).Single(r => r.GetProperty("schemaId").GetString() == "video-game.qa-interactions.v1");
        var receipt = Read(Path.Combine(root, "qa", "integration.json"));
        var original = ticket.GetProperty("assignment").Deserialize<WorkExecutionAssignment>(json)!;
        var stop = ticket.GetProperty("stop").Deserialize<WorkExecutionOutcomeV1>(json)!;
        Assert.Equal(original.AttemptId, stop.AttemptId);
        var plan = ticket.GetProperty("planning").Deserialize<WorkItemPlanningSpecification>(json)!;
        var review = receipt.GetProperty("review").Deserialize<WorkExecutionOutcomeV1>(json)!;
        var sha = receipt.GetProperty("integrated").GetString()!;
        var first = Assert.Single(original.PriorOutcomes, o => o.StageExecutionId == original.StageExecutionId);
        await ExerciseVerification("retained-live", async (assignment, item, _) =>
        {
            Assert.Equal(plan.AcceptanceCriteria, item.Delivery!.AcceptanceCriteria);
            var result = (assignment.StageKey, assignment.Attempt) switch
            {
                ("technical-review", 1) => review,
                ("quality", 1) => first,
                ("quality", 2) => stop,
                ("quality", 3) => await VerifyAsync(assignment),
                _ => throw new InvalidOperationException("Unexpected lease " + assignment.StageKey)
            };
            return result with { StageExecutionId = assignment.StageExecutionId, AttemptId = assignment.AttemptId };
        }, plan, sha, receipt.GetProperty("repositoryId").GetGuid(),
            receipt.GetProperty("source").GetString()!, receipt.GetProperty("target").GetString()!, record);

        async Task<WorkExecutionOutcomeV1> VerifyAsync(WorkExecutionAssignment dispatch)
        {
            Assert.Contains("Only one independent browser measurement remains", dispatch.Instructions);
            if (live)
            {
                // Preserve original stage and source identities for the journal keys. Use
                // the actual new attempt, deadline and instructions from the claimed lease.
                var continuation = original with { AttemptId = dispatch.AttemptId, Attempt = dispatch.Attempt,
                    Deadline = dispatch.Deadline, PriorOutcomes = [..original.PriorOutcomes, stop],
                    Instructions = original.Instructions.Split('\n')[0] + dispatch.Instructions };
                await RunWorkerAsync(root, output, continuation);
            }
            var replay = Read(Path.Combine(output, "recovery.json"));
            var lease = replay.GetProperty("assignment").Deserialize<WorkExecutionAssignment>(json)!;
            var verdict = Read(Path.Combine(output, "qa.json")).GetProperty("value").Deserialize<WorkExecutionOutcomeV1>(json)!;
            if (live) Assert.Equal(dispatch.AttemptId, verdict.AttemptId);
            Assert.Equal(stop.AttemptId, lease.PriorOutcomes.Last().AttemptId);
            Assert.Equal(original.StageExecutionId, lease.StageExecutionId);
            Assert.Equal(lease.StageExecutionId, verdict.StageExecutionId);
            Assert.Equal(lease.AttemptId, verdict.AttemptId);
            Assert.Equal("passed", verdict.OutcomeCode);
            Assert.Equal(sha, Assert.Single(verdict.Evidence, e => e.Kind == "commit").Value);
            var checks = Assert.Single(replay.GetProperty("interactions").EnumerateArray());
            Assert.Equal(sha, checks.GetProperty("Commit").GetString());
            var retained = record.GetProperty("payload");
            Assert.Equal(retained.GetProperty("BuildSha256").GetString(), checks.GetProperty("BuildSha256").GetString());
            Assert.Equal(retained.GetProperty("Identity").GetString(), checks.GetProperty("Identity").GetString());
            var results = checks.GetProperty("CriterionResults").EnumerateArray().ToDictionary(c => c.GetProperty("Index").GetInt32());
            Assert.Equal(plan.AcceptanceCriteria.Count, results.Count);
            foreach (var earlier in retained.GetProperty("CriterionResults").EnumerateArray())
            {
                var index = earlier.GetProperty("Index").GetInt32();
                if (index == 0) continue;
                Assert.True(results[index].GetProperty("Satisfied").GetBoolean());
                Assert.Equal(earlier.GetProperty("Run").GetInt32(), results[index].GetProperty("Run").GetInt32());
            }
            var finalRun = checks.GetProperty("Run").GetInt32();
            Assert.InRange(finalRun, 8, 9); // One remaining run and at most the existing script repair.
            Assert.Equal(JsonValueKind.Null, checks.GetProperty("Repair").ValueKind);
            Assert.DoesNotContain(checks.GetProperty("Report").GetProperty("Checks").EnumerateArray(),
                c => c.GetProperty("Kind").GetString() == "inconclusive");
            Assert.True(checks.GetProperty("Report").GetProperty("Passed").GetBoolean());
            Assert.True(results[0].GetProperty("Satisfied").GetBoolean());
            Assert.Equal(finalRun, results[0].GetProperty("Run").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(results[0].GetProperty("IndependentEvidence").GetString()));
            return verdict;
        }
    }

    private static async Task RunWorkerAsync(string root, string output, WorkExecutionAssignment assignment)
    {
        Assert.False(Directory.Exists(output), "Live runs require a new output directory.");
        static string Required(string name) => Environment.GetEnvironmentVariable(name) ??
            throw new InvalidOperationException("Set " + name + " for the isolated QA worker.");
        var lease = output + ".lease.json";
        await File.WriteAllTextAsync(lease, JsonSerializer.Serialize(assignment, JsonSerializerOptions.Web));
        var runner = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../CSweet.TicketReplay.Tests/run-replay.py"));
        var start = new ProcessStartInfo("python") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { runner, "--input", Path.Combine(root, "input"), "--qa", Path.Combine(root, "qa"),
            "--cache", Path.Combine(root, "cache"), "--output", output, "--recovery-lease", lease,
            "--assembly-dir", Required("CSWEET_QA_WORKER"), "--image", Required("CSWEET_QA_IMAGE"),
            "--url", Required("CSWEET_REVIEW_MODEL_URL"), "--model", Required("CSWEET_REVIEW_MODEL") })
            start.ArgumentList.Add(arg);
        using var worker = Process.Start(start)!;
        await worker.WaitForExitAsync();
        Assert.True(worker.ExitCode == 0, "The live worker failed. Inspect " + Path.Combine(output, "harness.log"));
    }
}
