using System.IO.Compression;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;
using Xunit;

namespace CSweet.TicketReplay.Tests;

public sealed class IntegratedQaTests
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private static T Empty<T>() => JsonSerializer.Deserialize<T>("{}", Json)!;

    private sealed class IntegratedReplayAttribute : FactAttribute
    {
        public IntegratedReplayAttribute()
        {
            if (!File.Exists("/integrated/integration.json") || Environment.GetEnvironmentVariable("CSWEET_ISOLATED_REPLAY") != "1")
                Skip = "Requires the isolated QA worker and an integrated review handoff.";
        }
    }

    [IntegratedReplay, Trait("Category", "AgentHarness")]
    public async Task Independent_QA_assesses_the_integrated_commit()
    {
        var receipt = JsonDocument.Parse(await File.ReadAllBytesAsync("/integrated/integration.json")).RootElement;
        var archive = await File.ReadAllBytesAsync("/integrated/source.zip");
        Assert.Equal(receipt.GetProperty("archiveSha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(archive)));
        var reviewed = receipt.GetProperty("source").GetString()!;
        var baseline = receipt.GetProperty("target").GetString()!;
        var integrated = receipt.GetProperty("integrated").GetString()!;
        var verdict = receipt.GetProperty("review").Deserialize<WorkExecutionOutcomeV1>(Json)!;
        Assert.Equal("approved", verdict.OutcomeCode);
        Assert.Contains(verdict.Evidence, e => e.Kind == "commit" && e.Value == reviewed);
        var ticket = JsonDocument.Parse(await File.ReadAllBytesAsync("/input/ticket.json")).RootElement;
        var planning = ticket.GetProperty("planning").Deserialize<WorkItemPlanningSpecification>(Json)!;
        var installation = Guid.NewGuid();
        var workspace = Guid.NewGuid();
        var workstream = Guid.NewGuid();
        var repository = receipt.TryGetProperty("repositoryId", out var repositoryId) ? repositoryId.GetGuid() : Guid.NewGuid();
        var delivery = new WorkItemDeliverySpecification(repository, planning.Requirements, planning.AcceptanceCriteria, planning.Constraints)
        { BaseBranch = "story", DeliveryPlanId = Guid.NewGuid() };
        var item = Empty<WorkItem>() with
        {
            Id = receipt.TryGetProperty("itemId", out var itemId) ? itemId.GetGuid() : Guid.NewGuid(),
            Title = ticket.GetProperty("title").GetString()!, Description = ticket.GetProperty("description").GetString()!,
            Planning = planning, PlanningRevision = 1, Delivery = delivery,
            StageAssignments = [new("quality", "AgentInstallation", AgentInstallationId: installation)]
        };
        var digest = planning.ArtifactPackageDigest!.Sha256;
        var input = new WorkExecutionInputV1(workstream, Guid.NewGuid(), 1, planning)
        {
            AllowedOutcomeCodes = ["passed", "failed", "blocked"],
            AssignmentRequirements = new("game-quality-assurance", [], [], ["work.execution.run"]),
            AssignmentSelection = new(installation, 1, digest, [], digest, DateTimeOffset.UtcNow)
        };
        var assignment = Empty<WorkExecutionAssignment>() with
        {
            Scope = "Task", ExecutionId = Guid.NewGuid(), SprintExecutionId = Guid.NewGuid(), BoardId = Guid.NewGuid(),
            WorkstreamId = workstream, SprintId = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), StageExecutionId = Guid.NewGuid(),
            AttemptId = Guid.NewGuid(), PolicyRevisionId = Guid.NewGuid(), StageKey = "quality", Attempt = 1, ItemId = item.Id,
            AssignmentRevision = 1, PlanningRevision = 1, AgentInstallationId = installation, DeliveryPlanId = delivery.DeliveryPlanId,
            Identifier = item.Title, Evidence = [new("commit", "Integrated story", integrated)], PriorOutcomes = [verdict],
            Deadline = DateTimeOffset.UtcNow.AddHours(2), PermittedOutcomes = input.AllowedOutcomeCodes,
            Input = JsonSerializer.SerializeToElement(input, Json), Item = JsonSerializer.SerializeToElement(item, Json)
        };
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        using var source = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);
        var state = new Dictionary<string, AgentOperatingStateResponse>();
        var recovery = ticket.TryGetProperty("assignment", out var original);
        if (recovery)
        {
            var previous = original.Deserialize<WorkExecutionAssignment>(Json)!;
            var stop = ticket.GetProperty("stop").Deserialize<WorkExecutionOutcomeV1>(Json)!;
            Assert.Equal(previous.AttemptId, stop.AttemptId);
            Assert.Equal(previous.StageExecutionId, stop.StageExecutionId);
            Assert.Equal("Blocked", stop.Disposition);
            Assert.Equal(integrated, stop.Output.GetProperty("SourceCommitSha").GetString());
            Assert.Equal(integrated, source.Comment);
            installation = previous.AgentInstallationId!.Value;
            delivery = ticket.GetProperty("delivery").Deserialize<WorkItemDeliverySpecification>(Json)!;
            Assert.Equal(repository, delivery.RepositoryId);
            Assert.Equal(planning.AcceptanceCriteria, delivery.AcceptanceCriteria);
            item = item with { PlanningRevision = previous.PlanningRevision, Delivery = delivery,
                TypeKey = ticket.GetProperty("typeKey").GetString()!,
                StageAssignments = [new("quality", "AgentInstallation", AgentInstallationId: installation)] };
            assignment = JsonSerializer.Deserialize<WorkExecutionAssignment>(
                await File.ReadAllBytesAsync("/recovery-lease.json"), Json)!;
            Assert.Equal(previous.StageExecutionId, assignment.StageExecutionId);
            Assert.Equal(previous.Attempt + 1, assignment.Attempt);
            Assert.Equal(stop.AttemptId, assignment.PriorOutcomes.Last().AttemptId);
            Assert.NotEqual(stop.AttemptId, assignment.AttemptId);
            foreach (var row in JsonDocument.Parse(await File.ReadAllBytesAsync("/input/state.json")).RootElement.EnumerateArray())
            {
                var key = row.GetProperty("stateKey").GetString()!;
                var record = row.GetProperty("record").Deserialize<AgentOperatingStateResponse>(Json)!;
                state.Add(key, record with { Id = row.GetProperty("id").GetGuid(), StateKey = key,
                    Revision = row.GetProperty("revision").GetInt64(), CreatedAt = row.GetProperty("createdAt").GetDateTimeOffset(),
                    UpdatedAt = row.GetProperty("updatedAt").GetDateTimeOffset() });
            }
            Assert.Equal(7, state.Values.Single(s => s.SchemaId == "video-game.qa-interactions.v1").Payload.GetProperty("Run").GetInt32());
        }
        var restored = !recovery;
        var runtime = new AgentTestRuntime()
            .RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, async (request, ct) =>
            {
                Assert.True(restored, "The captured interaction checkpoint was not loaded. Check source bytes and planning identity.");
                using var response = await http.PostAsJsonAsync("http://127.0.0.1:8181/v1/chat/completions", request, ct);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            })
            .RegisterCapability<WorkItemReference, WorkItem>(WorkManagementCapabilityNames.ItemRead, (_, _) => Task.FromResult(item))
            .RegisterCapability<ReadWorkItemCommentsRequest, WorkItemCommentPage>(WorkManagementCapabilityNames.ItemCommentsRead,
                (_, _) => Task.FromResult(new WorkItemCommentPage([], 1, 20, false, 1)))
            .RegisterCapability<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,
                (r, _) =>
                {
                    var value = state.GetValueOrDefault(r.StateKey);
                    if (value?.SchemaId == "video-game.qa-interactions.v1") restored = true;
                    return Task.FromResult(new AgentOperatingStateReadResponse(value));
                })
            .RegisterCapability<AgentOperatingStateWriteRequest, AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite,
                (r, _) => Task.FromResult(state[r.StateKey] = new(Guid.NewGuid(), r.StateKey, r.SchemaId, r.SchemaVersion,
                    r.Status, r.SourceRevisions, r.ConditionCodes, r.DecisionFingerprint, r.OpenCommitmentCorrelations,
                    r.AttentionReviewId, r.Payload, (state.GetValueOrDefault(r.StateKey)?.Revision ?? 0) + 1,
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)))
            .RegisterCapability<PrepareGitWorkspaceRequest, GitWorkspaceResult>(GitWorkspaceCapabilities.Prepare,
                (_, _) => Task.FromResult(new GitWorkspaceResult(workspace, item.Id, "/remote", delivery.RepositoryId,
                    "InternalGit", "BranchOnly", integrated, "Ready", false)))
            .RegisterCapability<GitWorkspaceSyncRequest, GitWorkspaceSyncResult>(PlatformGitWorkspaceClient.SyncCapability, (r, _) =>
            {
                Assert.Equal("pull", r.Direction);
                return Task.FromResult(new GitWorkspaceSyncResult(archive));
            })
            .RegisterCapability<InspectGitWorkspaceRequest, GitWorkspaceInspection>(GitWorkspaceCapabilities.Inspect, async (r, ct) =>
            {
                var root = Path.Combine(Path.GetTempPath(), "csweet-workspaces", workspace.ToString("N"));
                var changes = new List<string>();
                foreach (var entry in source.Entries.Where(e => e.Name.Length > 0))
                {
                    var path = Path.Combine(root, entry.FullName);
                    if (!File.Exists(path)) { changes.Add(entry.FullName); continue; }
                    await using var expected = entry.Open();
                    await using var actual = File.OpenRead(path);
                    var originalHash = await SHA256.HashDataAsync(expected, ct);
                    var workspaceHash = await SHA256.HashDataAsync(actual, ct);
                    if (!originalHash.SequenceEqual(workspaceHash))
                        changes.Add(entry.FullName);
                }
                return new(workspace, changes.Count == 0 ? "Clean" : "Modified", changes.Count > 0, changes, [])
                {
                    History = r.IncludeHistory ? new(delivery.RepositoryId, integrated, reviewed, baseline, "work/replay", "story",
                        baseline, true, [new(integrated, [baseline, reviewed], "Integrate reviewed candidate", false),
                                        new(reviewed, [baseline], "Replay submission", false)], null) : null
                };
            })
            .RegisterCapability<CommentOnWorkItemRequest, WorkItemComment>(WorkManagementCapabilityNames.ItemComment,
                (_, _) => Task.FromResult(Empty<WorkItemComment>()))
            .RegisterCapability<CleanupGitWorkspaceRequest, GitWorkspaceCleanupResult>(GitWorkspaceCapabilities.Cleanup,
                (_, _) => Task.FromResult(new GitWorkspaceCleanupResult(workspace, false, null)));
        var host = new AgentTestHost(new CSweet.Agent.QA.VideoGame.SpecialistAgent(), runtime,
            businessId: assignment.OrganizationId.ToString(), installationId: installation.ToString());
        var settings = new Dictionary<string, JsonElement>
        {
            ["llmProviderId"] = JsonSerializer.SerializeToElement(Guid.NewGuid().ToString()),
            ["llmModel"] = JsonSerializer.SerializeToElement(Environment.GetEnvironmentVariable("CSWEET_REPLAY_MODEL"))
        };
        Assert.True((await host.ApplyConfigurationAsync(new(installation, "1", settings, settings.Keys.ToArray(), 1, "replay"))).Succeeded);
        var result = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
        await File.WriteAllTextAsync("/tmp/results/qa.json", JsonSerializer.Serialize(result, Json));
        if (recovery)
        {
            await File.WriteAllTextAsync("/tmp/results/recovery.json", JsonSerializer.Serialize(new {
                assignment, interactions = state.Values.Where(s => s.SchemaId == "video-game.qa-interactions.v1").Select(s => s.Payload)
            }, Json));
        }
        Assert.True(result.Succeeded, result.Error);
        var outcome = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Json)!;
        if (recovery)
        {
            Assert.True(outcome.OutcomeCode == "passed", outcome.Summary);
            Assert.Equal(assignment.AttemptId, outcome.AttemptId);
            var last = state.Values.Single(s => s.SchemaId == "video-game.qa-interactions.v1").Payload;
            // Seven prior runs, one new run and the existing optional one-time authored-probe repair.
            Assert.InRange(last.GetProperty("Run").GetInt32(), 8, 9);
            Assert.Equal(JsonValueKind.Null, last.GetProperty("Repair").ValueKind);
            Assert.True(last.GetProperty("Report").GetProperty("Passed").GetBoolean());
            Assert.DoesNotContain(last.GetProperty("Report").GetProperty("Checks").EnumerateArray(),
                c => c.GetProperty("Kind").GetString() == "inconclusive");
        }
        Assert.Contains(outcome.OutcomeCode, new[] { "passed", "failed" });
        Assert.Contains(outcome.Evidence, e => e.Kind == "commit" && e.Value == integrated);
        if (outcome.OutcomeCode == "passed")
        {
            var criteria = outcome.Output.GetProperty("criteria").EnumerateArray().ToArray();
            Assert.Equal(planning.AcceptanceCriteria.Order(), criteria.Select(c => c.GetProperty("criterion").GetString()).Order());
            Assert.All(criteria, c =>
            {
                Assert.True(c.GetProperty("satisfied").GetBoolean());
                Assert.False(string.IsNullOrWhiteSpace(c.GetProperty("evidence").GetString()));
            });
        }
    }
}
