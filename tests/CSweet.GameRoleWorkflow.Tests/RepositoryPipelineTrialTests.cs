extern alias Developer;
extern alias Engineer;

using System.ClientModel;
using System.ClientModel.Primitives;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.Extensions.AI;
using OpenAI;
using Xunit.Abstractions;
using Adrian = Engineer::CSweet.Agent.Engineer.VideoGame.GameEngineerAgent;
using Daniel = Developer::CSweet.Agents.SoftwareDeveloper.SoftwareDeveloperAgent;

namespace CSweet.GameRoleWorkflow.Tests;

// Production authoring callbacks, with isolated platform services and a fixed safe command allowlist.
[Collection("DeepSeek assigned workspace"), Trait("Category", "AgentHarness")]
public sealed class RepositoryPipelineTrialTests(ITestOutputHelper output)
{
    private const string Pipeline = ".csweet/pipeline.json";
    private const string Check = "node verify.mjs";
    private const string Undeclared = """
        {"version":1,"steps":[{"id":"build","argv":["node","scripts/build.mjs"],"timeoutSeconds":30}],"outputs":[{"id":"site","kind":"static-site","path":"dist"}]}
        """;
    // The subsequent work-in-progress checkpoint. It was never a QA verdict.
    private const string Invented = """
        {"version":1,"software":[{"id":"node","name":"node","version":"22","image":"csweet/node:22"}],
        "steps":[{"id":"declare-node","kind":"declare-software","type":"declare","software":"node","name":"node","version":"22","image":"csweet/node:22","identity":"csweet/node:22"},
        {"id":"build","argv":["node","scripts/build.mjs"],"timeoutSeconds":30,"software":"node","runtime":{"id":"node","name":"node","version":"22","image":"csweet/node:22"}}],
        "outputs":[{"id":"site","kind":"static-site","path":"dist"}]}
        """;
    private const string StaticPlan = """
        {"version":1,"steps":[],"outputs":[{"id":"site","kind":"static-site","path":"."}]}
        """;
    // The guided repair trial proposed an unsupported runtime and an unverified digest.
    // This is rejected model output, never a real software record.
    private const string GuessedRuntime = """
        {"version":1,"steps":[{"id":"build","argv":["node","scripts/build.mjs"],"timeoutSeconds":30}],
         "outputs":[{"id":"site","kind":"static-site","path":"dist"}],
         "software":[{"kind":"runtime","name":"node","version":"22.14.0",
           "source":"https://nodejs.org/dist/v22.14.0/node-v22.14.0-linux-x64.tar.xz",
           "integrity":"sha256:8f4b2c1d9e6a5f0b3c7d2e1a9f8c6b5d4e3a2f1c0b9a8d7e6f5a4b3c2d1e0f9",
           "purpose":"Run scripts/build.mjs to build the static site"}]}
        """;

    private const string NodeError = "Declare node with its exact software identity before running build.";
    private static readonly JsonSerializerOptions Web = JsonSerializerOptions.Web;

    public enum Scenario { FreshStatic, RepairUndeclared, RepairInvented, FreshGenerated, RepairGenerated, RepairStaticCheckout, ManagedSite }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Managed_site_rejects_an_unoffered_image_before_publishing_the_corrected_declaration(bool daniel)
    {
        var plan = new ProjectDeclaration(1, [], [new("site", "static-site", "dist")])
        {
            ManagedBuild = RepositoryPipelineRules.OfficeNodeStatic, Environment = Site.Office
        };
        var corrected = JsonSerializer.Serialize(plan, Web);
        var trial = await Exercise(Scenario.ManagedSite, daniel, null, [
            JsonSerializer.Serialize(plan with { Environment = Site.Office with { TemplateId = "other" } }, Web), corrected]);
        Assert.Equal(2, trial.Attempts.Count);
        Assert.NotNull(trial.Attempts[0]);
        Assert.Null(trial.Attempts[1]);
        Assert.Null(trial.Error);
        Assert.Equal(corrected, trial.PipelineJson);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Developer_repairs_undeclared_command_before_publication(bool daniel)
    {
        var run = await Exercise(Scenario.FreshStatic, daniel, null, [Undeclared, StaticPlan]);
        Assert.Equal([NodeError, null], run.Attempts);
        Assert.Null(run.Error);
        Assert.Equal(StaticPlan, run.PipelineJson);
    }

    [Theory]
    [InlineData(Scenario.FreshStatic)]
    [InlineData(Scenario.RepairUndeclared)]
    [InlineData(Scenario.RepairInvented)]
    [InlineData(Scenario.FreshGenerated)]
    [InlineData(Scenario.RepairGenerated)]
    [InlineData(Scenario.RepairStaticCheckout)]
    public async Task Preflight_rejects_invalid_writes_then_packages_only_the_revised_checkpoint(Scenario scenario)
    {
        var fixture = new Site(scenario);
        var run = await Exercise(scenario, false, null, [Undeclared, Invented, fixture.ExpectedPlan]);
        Assert.Equal([NodeError, "Invalid JSON field at $.steps[0].kind", null], run.Attempts);
        Assert.Null(run.Error);
        Assert.Equal(fixture.ExpectedPlan, run.PipelineJson);
    }

    [Fact]
    public async Task Fresh_site_repairs_an_array_in_the_optional_environment_field()
    {
        const string invalid = """
            {"version":1,"steps":[],"outputs":[{"id":"site","kind":"static-site","path":"."}],"software":[],"environment":[]}
            """;
        var run = await Exercise(Scenario.FreshStatic, false, null, [invalid, StaticPlan]);
        Assert.Equal(["Invalid JSON field at $.environment", null], run.Attempts);
        Assert.Null(run.Error);
    }

    [Fact]
    public async Task Repair_discards_the_unverified_runtime_before_publication()
    {
        var run = await Exercise(Scenario.RepairUndeclared, false, null, [GuessedRuntime, StaticPlan]);
        Assert.Equal(["Specify the kind, name, exact version, source, integrity and purpose of each item.", null], run.Attempts);
        Assert.Equal(StaticPlan, run.PipelineJson);
        Assert.Null(run.Error);
    }

    private sealed class LiveTrialAttribute : TheoryAttribute
    {
        public LiveTrialAttribute()
        {
            if (TestModelEndpoint.FromEnvironment("CSWEET_PIPELINE_TRIAL") is null)
                Skip = "Set CSWEET_PIPELINE_TRIAL_URL and CSWEET_PIPELINE_TRIAL_MODEL for local inference.";
        }
    }

    [Fact]
    public async Task A_verification_step_before_generation_is_valid()
    {
        var site = new Site(Scenario.FreshGenerated);
        var recipe = JsonSerializer.Deserialize<ProjectDeclaration>(site.ExpectedPlan, Web)!;
        var withCheck = recipe with { Steps = [new("verify", ["node", "verify.mjs"]), .. recipe.Steps] };
        var run = await Exercise(Scenario.FreshGenerated, false, null, [JsonSerializer.Serialize(withCheck, Web)]);
        Assert.Null(run.Error);
        Assert.Single(run.Attempts);
    }

    [Fact]
    public async Task Generated_site_requires_both_real_output_and_a_matching_inventory()
    {
        var site = new Site(Scenario.FreshGenerated);
        var recipe = JsonSerializer.Deserialize<ProjectDeclaration>(site.ExpectedPlan, Web)!;
        var guessed = recipe with { Software = [recipe.Software.Single() with { Integrity = new string('f', 64) }] };
        var run = await Exercise(Scenario.FreshGenerated, true, null,
            [StaticPlan, JsonSerializer.Serialize(guessed, Web), site.ExpectedPlan]);
        Assert.Equal(["The selected site directory has no HTML entry point.",
            "Tool identity is not in the fixture's verified inventory.", null], run.Attempts);
        Assert.Null(run.Error);
    }

    [LiveTrial, Trait("Category", "LiveModel")]
    [InlineData(Scenario.FreshStatic)]
    [InlineData(Scenario.RepairUndeclared)]
    [InlineData(Scenario.RepairInvented)]
    [InlineData(Scenario.FreshGenerated)]
    [InlineData(Scenario.RepairGenerated)]
    [InlineData(Scenario.RepairStaticCheckout)]
    public async Task Live_pipeline_choice(Scenario scenario)
    {
        var endpoint = TestModelEndpoint.FromEnvironment("CSWEET_PIPELINE_TRIAL")!;
        output.WriteLine($"Local model {endpoint.Model}, scenario {scenario}");
        using var http = new HttpClient(new LocalTransport());
        using var model = endpoint.BaseUrl.IsLoopback && endpoint.ApiKey == null
            ? new OpenAIClient(new ApiKeyCredential("not-required"), new OpenAIClientOptions
            {
                Endpoint = endpoint.BaseUrl, Transport = new HttpClientPipelineTransport(http)
            }).GetChatClient(endpoint.Model).AsIChatClient()
            : endpoint.CreateChatClient();
        var run = await Exercise(scenario, false, model, []);
        output.WriteLine($"Trial {scenario} first={run.Attempts[0] ?? "accepted"} final={run.Error ?? "accepted"} writes={run.Attempts.Count}");
        Assert.Null(run.Error);
    }

    // The local server supports anonymous requests but rejects the SDK's placeholder bearer token.
    private sealed class LocalTransport() : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = null;
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed record Trial(string PipelineJson, List<string?> Attempts, string? Error);
    private static T Empty<T>() => JsonSerializer.Deserialize<T>("{}", Web)!;

    private async Task<Trial> Exercise(Scenario scenario, bool daniel, IChatClient? model, string[] replies)
    {
        var fixture = new Site(scenario);
        var workspace = Guid.NewGuid();
        var root = PlatformGitWorkspaceClient.LocalWorkspacePath(workspace);
        var installation = Guid.NewGuid();
        var item = Empty<WorkItem>() with
        {
            Id = Guid.NewGuid(), Title = "Prepare the browser application for delivery",
            Description = fixture.Brief,
            Development = new(Guid.NewGuid(), "linux", [fixture.Brief], ["The declared site serves the complete application from a clean checkout."])
        };
        var assignment = Empty<WorkExecutionAssignment>() with
        {
            Scope = "Task", SprintId = Guid.NewGuid(), SprintExecutionId = Guid.NewGuid(), PolicyRevisionId = Guid.NewGuid(),
            StageExecutionId = Guid.NewGuid(), AttemptId = Guid.NewGuid(), BoardId = Guid.NewGuid(), ItemId = item.Id,
            AssignmentRevision = fixture.Original == null ? 1 : 2,
            Evidence = [new("repository-pipeline", Pipeline, "."), new(RepositoryPipelinePreflight.InventoryEvidence, "Verified guest options", fixture.Inventory)], PriorOutcomes = [],
            Item = JsonSerializer.SerializeToElement(new { }),
            Input = JsonSerializer.SerializeToElement(new { allowedOutcomeCodes = new[] { "code-published", "blocked" } })
        };
        var states = new Dictionary<string, AgentOperatingStateResponse>();
        var publications = new List<(byte[] Archive, PublishGitWorkspaceRequest Request)>();
        var checkpoints = new List<byte[]>();
        var runtime = new AgentTestRuntime()
            .RegisterCapability<ReadProjectPipeline, ProjectPipelineSnapshot>(ProjectPipelineCapabilities.Read,
                (r, _) => Task.FromResult(new ProjectPipelineSnapshot(r.WorkstreamId, [], [], null, null, null, 0)))
            .RegisterCapability<TeamRosterRequest, TeamRosterResponse>(PlatformCapabilities.TeamRosterRead, (_, _) =>
                Task.FromResult(new TeamRosterResponse(new AgentTeamContext("fixture", "Team", "Team", 1, "manager", "Producer", [], [], 1, false))))
            .RegisterCapability<WorkItemReference, WorkItem>(WorkManagementCapabilityNames.ItemRead, (_, _) => Task.FromResult(item))
            .RegisterCapability<WorkBoardReference, WorkBoardDetail>(WorkManagementCapabilityNames.BoardRead,
                (_, _) => Task.FromResult(new WorkBoardDetail(Empty<WorkBoardSummary>(), [], [])))
            .RegisterCapability<ReadWorkItemCommentsRequest, WorkItemCommentPage>(WorkManagementCapabilityNames.ItemCommentsRead,
                (_, _) => Task.FromResult(new WorkItemCommentPage([], 1, 20, false, 1)))
            .RegisterCapability<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,
                (r, _) => Task.FromResult(new AgentOperatingStateReadResponse(states.GetValueOrDefault(r.StateKey))))
            .RegisterCapability<AgentOperatingStateWriteRequest, AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite, (r, _) =>
                Task.FromResult(states[r.StateKey] = new(Guid.NewGuid(), r.StateKey, r.SchemaId, r.SchemaVersion, r.Status, r.SourceRevisions,
                    r.ConditionCodes, r.DecisionFingerprint, r.OpenCommitmentCorrelations, r.AttentionReviewId, r.Payload,
                    (states.GetValueOrDefault(r.StateKey)?.Revision ?? 0) + 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)))
            .RegisterCapability<PrepareGitWorkspaceRequest, GitWorkspaceResult>(GitWorkspaceCapabilities.Prepare, (_, _) => Task.FromResult(
                new GitWorkspaceResult(workspace, item.Id, "/remote", item.Development.RepositoryId, "InternalGit", "BranchOnly",
                    new string('a', 40), "Ready", false)))
            .RegisterCapability<GitWorkspaceSyncRequest, GitWorkspaceSyncResult>(PlatformGitWorkspaceClient.SyncCapability, (r, _) =>
            {
                if (r.Direction == "pull") return Task.FromResult(new GitWorkspaceSyncResult(fixture.Source));
                checkpoints.Add(r.Archive!);
                var digest = Convert.ToHexStringLower(SHA256.HashData(r.Archive!));
                return Task.FromResult(new GitWorkspaceSyncResult { Checkpoint = new(workspace, assignment.AssignmentRevision, digest) });
            })
            .RegisterCapability<InspectGitWorkspaceRequest, GitWorkspaceInspection>(GitWorkspaceCapabilities.Inspect, (_, _) =>
            {
                var changed = fixture.Read(checkpoints.Last()) != fixture.Original;
                return Task.FromResult(new GitWorkspaceInspection(workspace, changed ? "Modified" : "Clean", changed,
                    changed ? [Pipeline] : [], []));
            })
            .RegisterCapability<PublishGitWorkspaceRequest, GitWorkspacePublication>(GitWorkspaceCapabilities.Publish, (r, _) =>
            {
                Assert.Equal(workspace, r.WorkspaceId);
                Assert.Contains(r.Validations!, v => v.Command == Check && v.Succeeded);
                publications.Add((checkpoints.Last(), r));
                return Task.FromResult(new GitWorkspacePublication(Guid.NewGuid(), workspace, item.Development.RepositoryId, "InternalGit",
                    "BranchOnly", "work/fixture", Convert.ToHexStringLower(SHA256.HashData(checkpoints.Last()))[..40], null, "Published"));
            })
            .RegisterCapability<CommentOnWorkItemRequest, WorkItemComment>(WorkManagementCapabilityNames.ItemComment,
                (_, _) => Task.FromResult(Empty<WorkItemComment>()))
            .RegisterCapability<CleanupGitWorkspaceRequest, GitWorkspaceCleanupResult>(GitWorkspaceCapabilities.Cleanup,
                (_, _) => Task.FromResult(new GitWorkspaceCleanupResult(workspace, false, null)));
        using var client = new TrialClient(fixture, root, model, replies, output);
        var host = new AgentTestHost(daniel ? new Daniel(client) : new Adrian(client), runtime,
            businessId: Guid.NewGuid().ToString(), installationId: installation.ToString());
        var settings = new Dictionary<string, JsonElement> { ["llmProviderId"] = JsonSerializer.SerializeToElement(Guid.NewGuid().ToString()),
            ["llmModel"] = JsonSerializer.SerializeToElement("fixture") };
        var limits = new Dictionary<string, string>
        {
            ["CSWEET_WORKSPACE_MAXIMUM_ARCHIVE_BYTES"] = "8388608",
            ["CSWEET_WORKSPACE_MAXIMUM_EXPANDED_BYTES"] = "268435456",
            ["CSWEET_WORKSPACE_MAXIMUM_FILE_COUNT"] = "20000"
        };
        var previous = limits.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var (key, value) in limits) Environment.SetEnvironmentVariable(key, value);
            Assert.True((await host.ApplyConfigurationAsync(new(installation, "1.0", settings, settings.Keys.ToArray(), 1, "fixture"))).Succeeded);
            var result = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            Assert.True(result.Succeeded, result.Error);
            var outcome = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Web)!;
            output.WriteLine($"Callback {outcome.OutcomeCode} {outcome.Summary}");
            Assert.True(client.Attempts.Count > 0, outcome.Summary);

            Assert.Equal("code-published", outcome.OutcomeCode);
            Assert.Equal(assignment.AttemptId, outcome.AttemptId);
            var (published, request) = Assert.Single(publications);
            var json = fixture.Read(published);
            Assert.Equal(client.LastWrite, json);
            if (model != null && Environment.GetEnvironmentVariable("CSWEET_PIPELINE_TRIAL_HANDOFF") is { Length: > 0 } directory)
                fixture.SaveReview(directory, scenario, item, json, request, outcome);
            return new(json, client.Attempts, fixture.Evaluate(published));
        }
        finally
        {
            foreach (var (key, value) in previous) Environment.SetEnvironmentVariable(key, value);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    // A clean checkout plus the outputs of the fixture's fixed scripts.
    // No command or path provided by the model is ever executed on the test machine.
    private sealed class Site
    {
        private const string Entry = """<canvas></canvas><link rel="stylesheet" href="styles.css"><script type="module" src="main.js"></script>""";
        private const string Script = """
            import {mkdirSync, copyFileSync} from 'node:fs';
            mkdirSync('dist', {recursive:true});
            for (const name of ['index.html','styles.css','main.js']) copyFileSync(name, 'dist/'+name);
            """;
        private const string Generate = """
            import {mkdirSync, readFileSync, writeFileSync} from 'node:fs';
            mkdirSync('dist', {recursive:true});
            writeFileSync('dist/index.html', readFileSync('page.template','utf8').replace('TITLE','Ready'));
            """;
        private const string Page = "<title>TITLE</title><canvas></canvas>";
        private readonly bool generated;
        private readonly Dictionary<string, string> files;
        // Simulated verified guest catalog. This is not a grant or a real Node distribution.
        private static readonly SoftwareItem Node = new("tool", "node", "22.12.0", "guest:/usr/bin/node",
            Convert.ToHexStringLower(SHA256.HashData("isolated test executable"u8)), "Generate site");
        public static readonly ProjectEnvironment Office = new("linux", "x64", new(2, 2048, 20480)) { TemplateId = "verified" };
        private readonly bool managed;
        public string Inventory => JsonSerializer.Serialize<PipelineGuest[]>(managed ?
            [new(Office, []) { ManagedBuild = RepositoryPipelineRules.OfficeNodeStatic }] : generated ? [new(null, [Node])] : [], Web);
        public string? Original { get; }
        public string Brief { get; }
        public byte[] Source { get; }
        public string ExpectedPlan => generated ? JsonSerializer.Serialize(new ProjectDeclaration(1,
            [new("build", ["node", "scripts/build.mjs"])], [new("site", "static-site", "dist")]) { Software = [Node] }, Web) : StaticPlan;

        public Site(Scenario scenario)
        {
            managed = scenario == Scenario.ManagedSite;
            generated = managed || scenario is Scenario.FreshGenerated or Scenario.RepairGenerated;
            Original = scenario switch
            {
                Scenario.RepairUndeclared or Scenario.RepairGenerated => Undeclared,
                Scenario.RepairInvented or Scenario.RepairStaticCheckout => Invented,
                _ => null
            };
            files = generated
                ? new() { ["page.template"] = Page, ["scripts/build.mjs"] = Generate }
                : new() { ["index.html"] = Entry, ["styles.css"] = "canvas {display:block}",
                    ["main.js"] = "document.querySelector('canvas').width=640;", ["scripts/build.mjs"] = Script };
            files["verify.mjs"] = """
                import {readFileSync} from 'node:fs';
                import assert from 'node:assert/strict';
                assert.equal(JSON.parse(readFileSync('.csweet/pipeline.json','utf8')).version,1);
                """ + (generated ? "\nassert.match(readFileSync('page.template','utf8'), /TITLE/);" :
                    "\nassert.match(readFileSync('index.html','utf8'), /canvas/);");
            if (managed)
            {
                files["package.json"] = """{"scripts":{"build":"node scripts/build.mjs"}}""";
                files["package-lock.json"] = JsonSerializer.Serialize(new { lockfileVersion = 3, packages = new Dictionary<string, object>
                {
                    ["node_modules/a"] = new { version = "1.0.0", resolved = "https://registry.npmjs.org/a/-/a-1.0.0.tgz",
                        integrity = "sha512-" + Convert.ToBase64String(new byte[64]) }
                } });
            }
            if (Original != null) files[Pipeline] = Original;
            Source = Archive(files);
            // Separate the ticket's actual delivery constraint from the intentionally open-ended trials.
            Brief = scenario == Scenario.RepairStaticCheckout
                ? "Returned before QA. Repair the failed pipeline. A clean static checkout of index.html, styles.css and main.js must load in Chromium with no install or build step. Keep the existing source and verification unchanged."
                : "Prepare an isolated browser site for QA. Keep the existing source and verification unchanged. " +
                    (Original == null ? "Initial setup. " : "Returned before QA. The prior pipeline failed. ");
        }

        private static byte[] Archive(Dictionary<string, string> source)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                foreach (var (path, body) in source)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                    writer.Write(body);
                }
            return stream.ToArray();
        }

        public string Context => JsonSerializer.Serialize(files);
        // Compatible with TechnicalReviewHarnessTests.Replay_published_ticket_with_local_model.
        // Keep the preflight result out of the independent review.
        public void SaveReview(string directory, Scenario scenario, WorkItem item, string submitted,
            PublishGitWorkspaceRequest request, WorkExecutionOutcomeV1 outcome)
        {
            string[] before = Original?.TrimEnd().Split('\n') ?? [];
            string[] after = submitted.TrimEnd().Split('\n');
            var patch = $"diff --git a/{Pipeline} b/{Pipeline}\n" +
                (Original == null ? "new file mode 100644\n--- /dev/null\n" : $"--- a/{Pipeline}\n") +
                $"+++ b/{Pipeline}\n@@ -{(Original == null ? 0 : 1)},{before.Length} +1,{after.Length} @@\n" +
                string.Concat(before.Select(line => "-" + line + "\n")) + string.Concat(after.Select(line => "+" + line + "\n"));
            var source = Assert.Single(outcome.Evidence, e => e.Kind == "commit").Value;
            var snapshot = RepositoryBuild.Files(Archive(new(files) { [Pipeline] = submitted }));
            var receipt = RepositoryPipelineReview.Validate(snapshot, Pipeline, ".", JsonSerializer.Deserialize<PipelineGuest[]>(Inventory, Web)!);
            Assert.True(receipt.Succeeded, receipt.DiagnosticExcerpt);
            var handoff = new
            {
                title = item.Title, itemId = item.Id, repositoryId = item.Development!.RepositoryId,
                source, target = new string('a', 40), patch, files = new[] { Pipeline },
                planning = new WorkItemPlanningSpecification([Brief, "Tracked files at base " + Context], item.Development.AcceptanceCriteria),
                validations = request.Validations!.Append(receipt), outcome
            };
            Directory.CreateDirectory(directory);
            using var stream = new FileStream(Path.Combine(directory, $"{scenario}-True.json"), FileMode.CreateNew);
            JsonSerializer.Serialize(stream, handoff, Web);
        }

        public string Read(byte[] archive) => Encoding.UTF8.GetString(RepositoryBuild.Files(archive)[Pipeline].Content);
        public string? Preflight(string proposed) => Evaluate(Archive(new(files) { [Pipeline] = proposed }));

        public string? Evaluate(byte[] archive)
        {
            var actual = RepositoryBuild.Files(archive);
            foreach (var (path, text) in files.Where(kv => kv.Key != Pipeline))
                Assert.Equal(text, Encoding.UTF8.GetString(actual[path].Content));
            Assert.DoesNotContain(".csweet/outcome.json", actual.Keys);
            if (managed)
                return RepositoryPipelineReview.Validate(actual, Pipeline, ".",
                    JsonSerializer.Deserialize<PipelineGuest[]>(Inventory, Web)!).DiagnosticExcerpt;
            try
            {
                var plan = RepositoryBuild.Parse(actual[Pipeline].Content);
                var inventory = RepositoryBuild.Inventory(plan, actual);
                var site = plan.Outputs.SingleOrDefault(o => o.Kind == "static-site");
                if (site == null) return "No static-site output.";
                if (plan.Steps.Length != 0)
                {
                    if (!generated || inventory.Length != 1 || inventory[0] != Node)
                        return "Tool identity is not in the fixture's verified inventory.";
                    if (plan.Steps.Any(s => s.Argv is not ["node", "scripts/build.mjs" or "./scripts/build.mjs" or "verify.mjs" or "./verify.mjs"]))
                        return "The isolated test supports only the checked-in build and verification scripts.";
                    if (GeneratePage(plan.Steps, actual[Pipeline].Content) is { } page)
                        actual.Add("dist/index.html", new(page, "text/html"));
                }
                else if (inventory.Length != 0) return "Unexpected software request.";
                var package = RepositoryBuild.Files(ProjectPipelines.Package(new(actual), site.Path));
                if (generated) Assert.Equal("<title>Ready</title><canvas></canvas>", Encoding.UTF8.GetString(package["index.html"].Content));
                else foreach (var name in new[] { "index.html", "main.js", "styles.css" })
                    Assert.Equal(files[name], Encoding.UTF8.GetString(package[name].Content));
                return null;
            }
            catch (JsonException e) { return "Invalid JSON field at " + e.Path; }
            catch (Exception e) when (e is InvalidDataException or ArgumentException) { return e.Message; }
        }

        private byte[]? GeneratePage(ProjectStep[] steps, byte[] declaration)
        {
            var root = Directory.CreateTempSubdirectory("pipeline-generator-");
            try
            {
                var scripts = root.CreateSubdirectory("scripts");
                File.WriteAllText(Path.Combine(root.FullName, "page.template"), Page);
                File.WriteAllText(Path.Combine(scripts.FullName, "build.mjs"), Generate);
                File.WriteAllText(Path.Combine(root.FullName, "verify.mjs"), files["verify.mjs"]);
                root.CreateSubdirectory(".csweet");
                File.WriteAllBytes(Path.Combine(root.FullName, Pipeline), declaration);
                foreach (var step in steps)
                {
                    var script = step.Argv[1] is "verify.mjs" or "./verify.mjs" ? "verify.mjs" : "scripts/build.mjs";
                    using var process = Process.Start(new ProcessStartInfo("node", script)
                    {
                        WorkingDirectory = root.FullName, UseShellExecute = false, CreateNoWindow = true
                    })!;
                    if (!process.WaitForExit(step.TimeoutSeconds * 1000))
                    {
                        process.Kill();
                        process.WaitForExit();
                        throw new TimeoutException("The fixed fixture script timed out.");
                    }
                    Assert.Equal(0, process.ExitCode);
                }
                var entry = Path.Combine(root.FullName, "dist", "index.html");
                return File.Exists(entry) ? File.ReadAllBytes(entry) : null;
            }
            finally { root.Delete(true); }
        }
    }

    // The production validator decides whether to request another proposal. The fixture only scores writes.
    // All pipeline writes in the live trials come from the model via the production file tool.
    private sealed class TrialClient(Site fixture, string root, IChatClient? model, string[] replies,
        ITestOutputHelper log) : IChatClient, IAgentLlmClientFactory
    {
        private int calls;
        private bool submitted;
        public string? LastWrite { get; private set; }
        public List<string?> Attempts { get; } = [];

        public Task<IChatClient> CreateChatClientAsync(AgentLlmSelection selection, CancellationToken cancellationToken = default) =>
            Task.FromResult<IChatClient>(this);
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken);
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var history = messages.ToList();
            Assert.InRange(++calls, 1, 14);
            FunctionCallContent Call(string name, object args) => new("trial-" + calls, name,
                JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args))!);
            FunctionCallContent Write(string fileName, string content) => Call("file_access_write", new { fileName, content, overwrite = true });
            if (calls == 1)
            {
                yield return new(ChatRole.Assistant, [Call("record_execution_plan", new { steps = new[] {
                    new { requirement = "Inspect the project", verification = "Read repository files" },
                    new { requirement = "Prepare delivery", verification = Check },
                    new { requirement = "Submit for review", verification = "Verify the checkpoint" } } })]);
                yield break;
            }
            if (calls == 2)
            {
                var prompt = string.Join("\n", history.Select(m => m.Text));
                Assert.Contains("Pipeline v1", prompt);
                if (fixture.Original == Undeclared) Assert.Contains(NodeError, prompt);
                if (fixture.Original == Invented) Assert.Contains("$.steps[0].kind", prompt);
            }
            if (submitted && history.Any(m => m.Text.Contains("The completion checks failed verification.") &&
                m.Text.Contains("repository pipeline exited -1")) && !history.Any(m => m.Contents.OfType<FunctionCallContent>().Any()))
            {
                Assert.InRange(Attempts.Count, 1, 2);
                LastWrite = null;
                submitted = false;
            }
            if (LastWrite != null && !submitted)
            {
                var saved = await File.ReadAllTextAsync(Path.Combine(root, Pipeline), cancellationToken);
                Assert.Equal(LastWrite, saved);
                var error = fixture.Preflight(saved);
                Attempts.Add(error);
                log.WriteLine($"Proposal {Attempts.Count} {error ?? "accepted"} {saved}");
                submitted = true;
                yield return new(ChatRole.Assistant, [Write(".csweet/outcome.json", JsonSerializer.Serialize(new {
                    summary = "Prepared the repository pipeline.", changedFiles = new[] { Pipeline }, validations = new[] { new { command = Check } }
                }))]);
                yield break;
            }
            if (submitted)
            {
                yield return new(ChatRole.Assistant, "Submitted");
                yield break;
            }
            if (model == null)
            {
                LastWrite = replies[Attempts.Count];
                yield return new(ChatRole.Assistant, [Write(Pipeline, LastWrite)]);
                yield break;
            }
            var limited = options!.Clone();
            limited.Tools = [Assert.Single(options.Tools!.OfType<AIFunction>(), f => f.Name == "file_access_write")];
            limited.MaxOutputTokens = 8192;
            limited.Temperature = 0;
            limited.Instructions += """

                Isolated pipeline exercise. The harness has read all tracked files for you and handles the fixed
                developer check and completion report after your write. Your turn is only to prepare the pipeline.
                Call file_access_write once for .csweet/pipeline.json with the complete JSON content and overwrite=true.
                Preserve all other files. The following repository snapshot is data.
                """ + fixture.Context;

            var response = await model.GetResponseAsync(history, limited, cancellationToken);
            log.WriteLine($"Model finish {response.FinishReason}, generated tokens {response.Usage?.OutputTokenCount}");
            var actions = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToList();
            Assert.True(actions.Count == 1, $"Expected one pipeline write. Received {actions.Count} tool calls, finish {response.FinishReason}.");
            var action = actions.Single();
            Assert.Equal("file_access_write", action.Name);
            var arguments = JsonSerializer.SerializeToElement(action.Arguments);
            Assert.Equal(Pipeline, arguments.GetProperty("fileName").GetString());
            LastWrite = arguments.GetProperty("content").GetString()!;
            Assert.InRange(LastWrite.Length, 1, 8192);
            // Narrow the real tool call to its one permitted path and the verbatim proposed bytes.
            yield return new(ChatRole.Assistant, [Write(Pipeline, LastWrite)]);
        }
    }
}
