using System.Diagnostics;
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Agent.Engineer.VideoGame;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Memory;
using CSweet.WorkManagement.Contracts;
using Microsoft.Extensions.AI;
using OpenAI;
using Xunit;

namespace CSweet.TicketReplay.Tests;

public sealed class TicketReplayTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static T Empty<T>() => JsonSerializer.Deserialize<T>("{}", Json)!;

    private sealed class LiveReplayAttribute : FactAttribute
    {
        public LiveReplayAttribute(bool retained = false)
        {
            if (!File.Exists("/input/ticket.json") || !OperatingSystem.IsLinux() ||
                Environment.GetEnvironmentVariable("CSWEET_ISOLATED_REPLAY") != "1" || retained && !File.Exists("/resume.zip"))
                Skip = "Requires an isolated recorded assignment and, for resubmission, its retained candidate.";
        }
    }

    private sealed class LiveFactory(TestModelEndpoint endpoint) : IAgentLlmClientFactory
    {
        // The host relay enforces the trial deadline. Match the platform's unlimited per-generation timeout.
        private static readonly PipelineTransport Transport = new HttpClientPipelineTransport(new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        });

        public Task<IChatClient> CreateChatClientAsync(AgentLlmSelection selection, CancellationToken cancellationToken = default) =>
            Task.FromResult(new OpenAIClient(new ApiKeyCredential("isolated-relay"), new OpenAIClientOptions
            {
                Endpoint = endpoint.BaseUrl,
                NetworkTimeout = Timeout.InfiniteTimeSpan,
                Transport = Transport
            }).GetChatClient(endpoint.Model).AsIChatClient());
    }

    // Only the broker is simulated. The agent uses its normal prompts, tools, shell, validators and checkpoints.
    [LiveReplay, Trait("Category", "AgentHarness")]
    public Task Assigned_engineer_publishes_from_the_recorded_ticket() => PublishAsync(false);

    [LiveReplay(true), Trait("Category", "AgentHarness")]
    public Task Retained_submission_publishes_the_independently_measured_controls() => PublishAsync(true);

    private async Task PublishAsync(bool retained)
    {
        var fixture = JsonDocument.Parse(await File.ReadAllTextAsync("/input/ticket.json")).RootElement;
        var baseline = await File.ReadAllBytesAsync("/input/base.zip");
        var initialWorkspace = File.Exists("/resume.zip") ? await File.ReadAllBytesAsync("/resume.zip") : baseline;
        var planning = fixture.GetProperty("planning").Deserialize<WorkItemPlanningSpecification>(Json)!;
        var previous = File.Exists("/previous/candidate.json")
            ? JsonDocument.Parse(await File.ReadAllBytesAsync("/previous/candidate.json")).RootElement : default;
        var repositoryId = previous.ValueKind == JsonValueKind.Object
            ? JsonDocument.Parse(await File.ReadAllBytesAsync("/previous/result.json")).RootElement.GetProperty("result")
                .GetProperty("value").GetProperty("output").GetProperty("RepositoryId").GetGuid()
            : Guid.NewGuid();
        var brief = fixture.GetProperty("description").GetString()!;
        if (File.Exists("/variant/brief.txt")) brief += "\n" + await File.ReadAllTextAsync("/variant/brief.txt");
        var item = Empty<WorkItem>() with
        {
            Id = previous.ValueKind == JsonValueKind.Object && previous.TryGetProperty("itemId", out var priorItem) ? priorItem.GetGuid() : Guid.NewGuid(),
            Title = fixture.GetProperty("title").GetString()!,
            Description = brief,
            Planning = planning,
            PlanningRevision = 1,
            Development = new(repositoryId, "linux", [brief, .. planning.Requirements], planning.AcceptanceCriteria, planning.Constraints)
        };
        var assignment = Empty<WorkExecutionAssignment>() with
        {
            Scope = "Task",
            SprintId = Guid.NewGuid(),
            BoardId = Guid.NewGuid(),
            SprintExecutionId = Guid.NewGuid(),
            PolicyRevisionId = Guid.NewGuid(),
            StageExecutionId = Guid.NewGuid(),
            AttemptId = Guid.NewGuid(),
            ItemId = item.Id,
            AssignmentRevision = 1,
            Evidence = [],
            PriorOutcomes = File.Exists("/variant/prior-outcomes.json")
                ? JsonSerializer.Deserialize<WorkExecutionOutcomeV1[]>(await File.ReadAllBytesAsync("/variant/prior-outcomes.json"), Json)!
                : [],
            Item = JsonSerializer.SerializeToElement(new { }),
            Input = JsonSerializer.SerializeToElement(new { allowedOutcomeCodes = new[] { "code-published", "blocked" } })
        };
        var repository = Directory.CreateTempSubdirectory("ticket-history-").FullName;
        await PlatformGitWorkspaceClient.RestoreSourceAsync(baseline, repository);
        string Git(params string[] arguments)
        {
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = repository,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var arg in new[] { "-c", "user.name=Replay", "-c", "user.email=replay@example.invalid", "-c", "core.hooksPath=/dev/null" }.Concat(arguments))
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, error.GetAwaiter().GetResult());
            return output;
        }
        Git("init", "-q");
        if (previous.ValueKind == JsonValueKind.Object)
        {
            Git("fetch", "-q", "/previous/candidate.bundle", "HEAD");
            Assert.Equal(previous.GetProperty("source").GetString(), Git("rev-parse", "FETCH_HEAD").Trim());
            var originalTarget = previous.GetProperty("target").GetString()!;
            Assert.Equal(originalTarget, Git("rev-parse", "FETCH_HEAD^").Trim());
            Git("checkout", "-q", "-B", "story", originalTarget, "--force");
        }
        else
        {
            Git("add", "-A");
            Git("commit", "-qm", "Recorded starting tree");
        }
        var target = Git("rev-parse", "HEAD").Trim();
        var workspace = Guid.NewGuid();
        var installation = Guid.NewGuid();
        byte[]? latest = null;
        var states = new Dictionary<string, AgentOperatingStateResponse>();
        var runtime = new AgentTestRuntime()
            .RegisterCapability<TeamRosterRequest, TeamRosterResponse>(PlatformCapabilities.TeamRosterRead, (_, _) =>
                Task.FromResult(new TeamRosterResponse(new AgentTeamContext("replay", "Team", "Team", 1, "manager", "Producer", [], [], 1, false))))
            .RegisterCapability<WorkItemReference, WorkItem>(WorkManagementCapabilityNames.ItemRead, (_, _) => Task.FromResult(item))
            .RegisterCapability<WorkBoardReference, WorkBoardDetail>(WorkManagementCapabilityNames.BoardRead, (_, _) =>
                Task.FromResult(new WorkBoardDetail(Empty<WorkBoardSummary>(), [], [])))
            .RegisterCapability<ReadWorkItemCommentsRequest, WorkItemCommentPage>(WorkManagementCapabilityNames.ItemCommentsRead, (_, _) =>
                Task.FromResult(new WorkItemCommentPage([], 1, 20, false, 1)))
            .RegisterCapability<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,
                (r, _) => Task.FromResult(new AgentOperatingStateReadResponse(states.GetValueOrDefault(r.StateKey))))
            .RegisterCapability<AgentOperatingStateWriteRequest, AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite,
                (r, _) => Task.FromResult(states[r.StateKey] = new(Guid.NewGuid(), r.StateKey, r.SchemaId, r.SchemaVersion, r.Status, r.SourceRevisions,
                    r.ConditionCodes, r.DecisionFingerprint, r.OpenCommitmentCorrelations, r.AttentionReviewId, r.Payload,
                    (states.GetValueOrDefault(r.StateKey)?.Revision ?? 0) + 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)))
            .RegisterCapability<PrepareGitWorkspaceRequest, GitWorkspaceResult>(GitWorkspaceCapabilities.Prepare, (_, _) =>
                Task.FromResult(new GitWorkspaceResult(workspace, item.Id, "/remote", item.Development.RepositoryId, "InternalGit", "BranchOnly", target, "Ready", false)))
            .RegisterCapability<GitWorkspaceSyncRequest, GitWorkspaceSyncResult>(PlatformGitWorkspaceClient.SyncCapability, async (r, ct) =>
            {
                if (r.Direction == "pull") return new GitWorkspaceSyncResult(initialWorkspace);
                latest = r.Archive!;
                const string checkpoint = "/tmp/results/checkpoint.zip";
                await File.WriteAllBytesAsync(checkpoint + ".tmp", latest, ct);
                File.Move(checkpoint + ".tmp", checkpoint, true);
                return new GitWorkspaceSyncResult { Checkpoint = new(workspace, 1, Convert.ToHexStringLower(SHA256.HashData(latest))) };
            })
            .RegisterCapability<InspectGitWorkspaceRequest, GitWorkspaceInspection>(GitWorkspaceCapabilities.Inspect, async (_, ct) =>
            {
                var current = Directory.CreateTempSubdirectory("ticket-inspection-").FullName;
                await PlatformGitWorkspaceClient.RestoreSourceAsync(latest ?? initialWorkspace, current, ct);
                Git("--work-tree", current, "add", "-A");
                var paths = Git("diff", "--cached", "--name-only", "-z", target).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                return new GitWorkspaceInspection(workspace, paths.Length == 0 ? "Clean" : "Modified", paths.Length > 0, paths, []);
            })
            .RegisterCapability<PublishGitWorkspaceRequest, GitWorkspacePublication>(GitWorkspaceCapabilities.Publish, async (r, ct) =>
            {
                var current = Directory.CreateTempSubdirectory("ticket-candidate-").FullName;
                await PlatformGitWorkspaceClient.RestoreSourceAsync(latest!, current, ct);
                Git("--work-tree", current, "add", "-A");
                Git("commit", "-qm", "Replay submission");
                var source = Git("rev-parse", "HEAD").Trim();
                var files = Git("diff", "--name-only", "-z", target, source).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                await File.WriteAllTextAsync("/tmp/results/candidate.json", JsonSerializer.Serialize(new
                {
                    itemId = item.Id,
                    item.Title,
                    source,
                    target,
                    files,
                    originalTarget = fixture.GetProperty("target"),
                    planning,
                    validations = r.Validations,
                    patch = Git("diff", "--no-ext-diff", target, source)
                }, Json), ct);
                await File.WriteAllBytesAsync("/tmp/results/candidate.zip", latest!, ct);
                Git("bundle", "create", "/tmp/results/candidate.bundle", "HEAD");
                return new GitWorkspacePublication(Guid.NewGuid(), workspace, item.Development.RepositoryId, "InternalGit", "BranchOnly", "work/replay", source, null, "Published");
            })
            .RegisterCapability<CommentOnWorkItemRequest, WorkItemComment>(WorkManagementCapabilityNames.ItemComment, (_, _) => Task.FromResult(Empty<WorkItemComment>()))
            .RegisterCapability<CleanupGitWorkspaceRequest, GitWorkspaceCleanupResult>(GitWorkspaceCapabilities.Cleanup, (_, _) =>
                Task.FromResult(new GitWorkspaceCleanupResult(workspace, false, null)));
        var endpoint = TestModelEndpoint.FromEnvironment("CSWEET_REPLAY");
        IAgentLlmClientFactory factory = retained ? new RetainedSubmissionClient() : new LiveFactory(endpoint!);
        const string employee = "85e521ff-d480-4d48-9965-ac2f24303665";
        const string business = "0f550c89-4a22-4d0c-b83f-512cc065fd2c";
        const string database = "/tmp/results/employee-memory.sqlite";
        if (File.Exists("/employee-memory.sqlite")) File.Copy("/employee-memory.sqlite", database);
        await using var memory = new SqliteMemoryStore(database);
        await memory.InitializeAsync();
        runtime.RegisterCapability<CSweetMemoryCommand, IReadOnlyList<MemoryCandidate>>(CSweetMemoryCapabilities.Query, async (request, ct) =>
        {
            Assert.Equal("search", request.Operation);
            // Mirror the broker's IReadOnlySet converter when reading the actual wire request.
            var fields = System.Text.Json.Nodes.JsonNode.Parse(request.Payload.GetRawText())!.AsObject();
            var layers = fields["layers"]?.Deserialize<HashSet<MemoryLayer>>(Json);
            fields.Remove("layers");
            var search = fields.Deserialize<MemorySearchRequest>(Json)! with { Layers = layers };
            Assert.Equal(EmployeeMemoryNamespaces.Employee(business, employee, "csweet").Partition, search.Partition);
            var records = await memory.SearchAsync(search, ct);
            await File.AppendAllTextAsync("/tmp/results/memory.jsonl", JsonSerializer.Serialize(new { op = "recall", ids = records.Select(r => r.Id) }) + "\n", ct);
            return records;
        }).RegisterCapability<CSweetMemoryCommand, MemoryWriteResult>(CSweetMemoryCapabilities.Write, async (request, ct) =>
        {
            Assert.Equal("append-episode", request.Operation);
            var episode = request.Payload.Deserialize<MemoryEpisode>(Json)!;
            Assert.Equal(EmployeeMemoryNamespaces.Employee(business, employee, "csweet").Partition, episode.Partition);
            var saved = await memory.AppendEpisodeAsync(episode, ct);
            await File.AppendAllTextAsync("/tmp/results/memory.jsonl", JsonSerializer.Serialize(new { op = "record", saved.Id }) + "\n", ct);
            return saved;
        });
        var host = new AgentTestHost(new GameEngineerAgent(factory), runtime, new(employee, "Developer", null, null, null, [], null, null, null),
            businessId: business, installationId: installation.ToString());
        var settings = new Dictionary<string, JsonElement>
        {
            ["llmProviderId"] = JsonSerializer.SerializeToElement(Guid.NewGuid().ToString()),
            ["llmModel"] = JsonSerializer.SerializeToElement(retained ? "retained-submission" : endpoint!.Model)
        };
        Assert.True((await host.ApplyConfigurationAsync(new(installation, "1.0", settings, settings.Keys.ToArray(), 1, "benchmark"))).Succeeded);
        var timer = Stopwatch.StartNew();
        var result = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
        await File.WriteAllTextAsync("/tmp/results/result.json", JsonSerializer.Serialize(new { elapsedSeconds = timer.Elapsed.TotalSeconds, result }, Json));
        Assert.True(result.Succeeded, result.Error);
        var outcome = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Json)!;
        Assert.True(outcome.OutcomeCode == "code-published", outcome.Summary);
        Assert.True(File.Exists("/tmp/results/candidate.json"));
        if (retained)
        {
            var published = JsonDocument.Parse(await File.ReadAllBytesAsync("/tmp/results/candidate.json")).RootElement;
            var receipt = Assert.Single(published.GetProperty("validations").Deserialize<GitValidationResult[]>(Json)!,
                r => r.Command == "node .csweet/pre-review-scenario.mjs");
            Assert.Contains(Convert.ToHexStringLower(SHA256.HashData(latest!)), receipt.DiagnosticExcerpt);
            Assert.Contains("clean-wrapper | observed hits=0 | verifier exit=0", receipt.DiagnosticExcerpt);
            Assert.Contains("boot-media | observed hits=1 | verifier exit=1 | reported /sfx/boot-probe.ogg=true", receipt.DiagnosticExcerpt);
            Assert.Contains(outcome.Evidence, e => e.Kind == "commit" && e.Value == published.GetProperty("source").GetString());
            var reviewInput = System.Text.Json.Nodes.JsonNode.Parse(published.GetRawText())!.AsObject();
            reviewInput["repositoryId"] = repositoryId;
            reviewInput["outcome"] = JsonSerializer.SerializeToNode(outcome, Json);
            reviewInput["priorOutcomes"] = new System.Text.Json.Nodes.JsonArray();
            const string reviewPath = "/tmp/results/review-input.json";
            await File.WriteAllTextAsync(reviewPath, reviewInput.ToJsonString());
            await TechnicalReviewReplayTests.ReviewAsync(reviewPath, scripted: true);
        }
    }

    // Only the author turn is scripted. All shell, checkpoint, verification and publication callbacks run normally.
    private sealed class RetainedSubmissionClient : IAgentLlmClientFactory, IChatClient
    {
        private int calls;
        public Task<IChatClient> CreateChatClientAsync(AgentLlmSelection selection, CancellationToken cancellationToken = default) =>
            Task.FromResult<IChatClient>(this);
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken);
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            ++calls;
            if (calls > 2) { yield return new(ChatRole.Assistant, "Submitted the retained candidate."); yield break; }
            const string command = "node scripts/verify-scenario-harness.mjs";
            object args = calls == 1 ? new { steps = new[] {
                new { requirement = "Restore the retained project", verification = "npm ci" },
                new { requirement = "Build the candidate", verification = "npm run build" },
                new { requirement = "Verify the retained scenario runner", verification = command } } }
                : new { fileName = ".csweet/outcome.json", overwrite = true, content = JsonSerializer.Serialize(new {
                    summary = "Submit the retained scenario verifier.", changedFiles = new[] { "scripts/verify-scenario-harness.mjs" },
                    browserBuildDirectory = "dist", validations = new[] { "npm ci", "npm run build", "npm test", command }
                        .Select(c => new { command = c, succeeded = true, exitCode = 0 }) }) };
            yield return new(ChatRole.Assistant, [new FunctionCallContent("submission-" + calls,
                calls == 1 ? "record_execution_plan" : "file_access_write", JsonSerializer.SerializeToElement(args).Deserialize<Dictionary<string, object?>>()!)]);
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
