extern alias Technical;
extern alias Quality;
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;
using Xunit.Abstractions;
using QA = Quality::CSweet.Agent.QA.VideoGame;
using Reviewer = Technical::CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent;
using static CSweet.UnitTests.WorkDispatchRecoveryTests;

namespace CSweet.GameRoleWorkflow.Tests;

[Trait("Category", "AgentHarness")]
public sealed partial class ReviewVerificationJourneyTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private readonly Dictionary<string, AgentOperatingStateResponse> states = [];
    private bool live;
    private bool contradictoryAdvisory;
    private bool directSite;
    private bool interruptCapture;
    private RefinementInferenceCapture? recoveredSource;
    private readonly Dictionary<string, string> smokeHashes = [];

    [Fact]
    public async Task Direct_site_preserves_each_candidate_through_review_verification_and_final_QA()
    {
        directSite = true;
        await ExerciseVerification("fresh", Respond);
        Assert.Equal(4, launches);
        Assert.Equal(2, comments);
        Assert.Equal(2, smokeHashes.Count);
    }

    [Fact]
    public async Task Contradictory_advisory_requests_one_measurement_before_integration_and_final_QA()
    {
        contradictoryAdvisory = true;
        await ExerciseVerification("fresh", Respond);
        Assert.Equal(4, launches);
        Assert.Equal(2, comments);
    }
    private bool legacyGateway;
    private int judgments;
    private int comments;
    private int launches;

    internal async Task<WorkExecutionOutcomeV1> ObserveRecoveredSourceAsync(WorkExecutionAssignment assignment,
        WorkItem item, Guid publication, bool liveInference)
    {
        directSite = true;
        live = liveInference;
        if (live) recoveredSource = new("g4-measurement", Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL_URL"),
            Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL"));
        Assert.Equal(ReviewVerification.Stage, assignment.StageKey);
        var observation = await Respond(assignment, item, publication);
        Assert.True(observation.OutcomeCode == ReviewVerification.Measured, observation.Summary);
        Assert.Equal(2, launches);
        Assert.Equal(1, comments);
        Assert.True(!live || judgments > 0);
        return observation;
    }

    [Theory]
    [InlineData("lease-expired")]
    [InlineData("lease-faulted")]
    [InlineData("lease-reassigned")]
    [InlineData("lease-exhausted")]
    [InlineData("lease-refreshing")]
    [InlineData("lease-retained-refresh")]
    [InlineData("lease-retained-reassigned")]
    [InlineData("lease-retained-superseded")]
    [InlineData("lease-retained-hold")]
    public Task Interrupted_verification_uses_the_quality_budget_and_retains_the_original_request(string scenario)
        => ExerciseVerification(scenario, Respond);

    [Theory]
    [InlineData("upgrade")]
    [InlineData("fresh")]
    [InlineData("decision")]
    [InlineData("foreign-measurement")]
    [InlineData("old-qa")]
    [InlineData("paused")]
    [InlineData("superseded")]
    [InlineData("legacy-schema")]
    [InlineData("legacy-schema-superseded")]
    [InlineData("legacy-schema-exhausted")]
    [InlineData("legacy-schema-decision")]
    public Task Retained_verification_resumes_once_under_current_authority(string scenario)
    {
        legacyGateway = scenario.StartsWith("legacy-schema", StringComparison.Ordinal);
        return ExerciseVerification(scenario, Respond);
    }

    public sealed class LiveFactAttribute : FactAttribute
    {
        public LiveFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL_URL")))
                Skip = "Set CSWEET_REVIEW_MODEL_URL, CSWEET_REVIEW_MODEL and NODE_PATH for local Chromium and live judgments.";
        }
    }

    [LiveFact, Trait("Category", "LiveModel")]
    public async Task Live_review_of_independent_Chromium_measurement()
    {
        live = true;
        legacyGateway = true;
        await ExerciseVerification("legacy-schema", Respond);
        Assert.True(judgments >= 3);
        Assert.Equal(4, launches);
        Assert.Equal(2, comments);
    }

    private static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    private async Task<WorkExecutionOutcomeV1> Respond(WorkExecutionAssignment assignment, WorkItem item, Guid publication)
    {
        var worker = assignment.AgentInstallationId!.Value.ToString();
        var final = assignment.StageKey == "quality";
        var qa = final || assignment.StageKey == ReviewVerification.Stage;
        var commit = final ? (restart ? RestartCommit : IntegratedSha) : VerificationSource;
        var resumed = assignment.Attempt > 1;
        var workspace = Guid.NewGuid();
        var runtime = new AgentTestRuntime()
            .RegisterCapability<WorkItemReference, WorkItem>(WorkItemCapabilities.Read, (_, _) => Task.FromResult(item))
            .RegisterCapability<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,
                (read, _) => Task.FromResult(new AgentOperatingStateReadResponse(states.GetValueOrDefault(read.StateKey))))
            .RegisterCapability<AgentOperatingStateWriteRequest, AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite, (write, _) =>
            {
                var saved = new AgentOperatingStateResponse(Guid.NewGuid(), write.StateKey, write.SchemaId, write.SchemaVersion,
                    write.Status, write.SourceRevisions, write.ConditionCodes, write.DecisionFingerprint, write.OpenCommitmentCorrelations,
                    write.AttentionReviewId, write.Payload, (states.GetValueOrDefault(write.StateKey)?.Revision ?? 0) + 1,
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
                states[write.StateKey] = saved;
                return Task.FromResult(saved);
            });
        var calls = 0;
        if (qa)
        {
            if (final) Assert.Null(assignment.Verification);
            else
            {
                Assert.Equal(VerificationSource, assignment.Verification!.SourceCommitSha);
                Assert.Equal(publication, assignment.Verification.PublicationId);
            }
            Assert.Null(assignment.QualityDeployment);
            runtime.RegisterCapability<PrepareGitWorkspaceRequest, GitWorkspaceResult>(GitWorkspaceCapabilities.Prepare,
                (_, _) => Task.FromResult(new GitWorkspaceResult(workspace, item.Id, "/remote", item.Delivery!.RepositoryId,
                    "InternalGit", "Code", commit, "Ready", false)))
                .RegisterCapability<GitWorkspaceSyncRequest, GitWorkspaceSyncResult>(PlatformGitWorkspaceClient.SyncCapability,
                    (_, _) => Task.FromResult(new GitWorkspaceSyncResult(candidateArchive ?? Archive(("index.html", Source)))))
                .RegisterCapability<InspectGitWorkspaceRequest, GitWorkspaceInspection>(GitWorkspaceCapabilities.Inspect,
                    (_, _) => Task.FromResult(new GitWorkspaceInspection(workspace, "Ready", false, [], [])))
                .RegisterCapability<CleanupGitWorkspaceRequest, GitWorkspaceCleanupResult>(GitWorkspaceCapabilities.Cleanup,
                    (_, _) => Task.FromResult(new GitWorkspaceCleanupResult(workspace, false, null)))
                .RegisterCapability<CommentOnWorkItemRequest, WorkItemComment>(WorkItemCapabilities.Comment, (r, _) =>
                {
                    comments++;
                    Assert.InRange(r.Body.Length, 1, 400);
                    return Task.FromResult(JsonSerializer.Deserialize<WorkItemComment>("{}")!);
                });
        }
        else
        {
            var history = Assert.Single(assignment.Evidence, e => e.Kind == ReviewVerification.HistoryKind);
            Assert.Contains("earlier observation record is stale", history.Value);
            if (resumed)
            {
                var entry = Assert.Single(assignment.Evidence, e => e.Kind == ReviewVerification.EvidenceKind);
                Assert.Equal(publication, JsonSerializer.Deserialize<ReviewMeasurement>(entry.Value, Json)!.Request.PublicationId);
            }
            runtime.RegisterCapability<ReviewGitMergeRequest, GitMergeReview>(GitMergeCapabilities.Review, (r, _) =>
            {
                CSweet.UnitTests.GitReviewSdkSchemaTests.ValidateReviewCall(r, legacyGateway && assignment.Attempt == 2);
                const string patch = "diff --git a/report.md b/report.md\n--- a/report.md\n+++ b/report.md\n@@ -1 +1 @@\n-Old run\n+Chromium recorded one life-lost event. Lives 3 to 2. Coordinates after reset x400 y528.\n";
                var site = directSite ? "." : "dist";
                var reference = new GitMergeReview(publication, item.Delivery!.RepositoryId, item.Id, "Lose a life on a miss",
                    VerificationSource, null, "", [], [], "AwaitingValidation")
                {
                    ChangedFiles = ["report.md"], SourceBranch = "task", TargetBranch = "story",
                    TargetCommitSha = resumed ? new string('d', 40) : VerificationTarget, PatchDigest = Hash(patch),
                    ImplementationEvidence = [new(WorkItemVerificationKinds.BrowserScenariosReceiptCommand + " " + site, true, 0, "7/7 checks. One life-lost event, lives 3 to 2."),
                        new(WorkItemVerificationKinds.BrowserSmokeReceiptCommand + " " + site + " --canvas", true, 0, "Visible canvas")],
                    SourceContext = r.IncludeSourceContext && resumed ? JsonSerializer.Serialize(new { path = "index.html", text = Source }) : null
                };
                return Task.FromResult(r.DiffRead is { } read ? reference with
                    { DiffPage = new(read.PatchDigest, read.Offset, patch.Length, patch[read.Offset..], null) } : reference);
            });
        }
        var reads = new List<GitHistoryQuery>();
        var ancestor = new string('e', 40);
        runtime.RegisterCapability<GitHistoryQuery, GitHistoryResult>(GitWorkspaceCapabilities.History, (q, _) =>
        {
            reads.Add(q);
            Assert.Equal(item.Id, q.Assignment.WorkItemId);
            Assert.Equal(assignment.AssignmentRevision, q.Assignment.AssignmentRevision);
            Assert.Equal(commit, q.Assignment.ExpectedCommitSha);
            if (qa) Assert.Equal(workspace, q.Assignment.WorkspaceId);
            else Assert.Equal(publication, q.Assignment.PublicationId);
            return Task.FromResult(q.Operation == "blame"
                ? new GitHistoryResult(commit, commit, q.Path, [new(1, 1, ancestor, "Original behavior", "sample", false)],
                    null, [], null, null, false, [])
                : new GitHistoryResult(commit, ancestor, null, [], "Preserve the original behavior", [],
                    "+sample", null, false, []));
        });
        runtime.RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, async (r, ct) =>
        {
            if (restart) return await RestartReply(r, workspace, item, ++calls, ct);
            if (qa && r.GetRawText().Contains("Audit the proposed QA pass"))
            {
                if (live) return await Infer(r, false, ct);
                return Answer(new { assessments = new[] { new { supported = true, requiresJourney = false, reason = Evidence } } });
            }
            if (!live && calls == 0)
            {
                Assert.Contains("git_blame", r.GetRawText());
                Assert.Contains("git_show", r.GetRawText());
                if (reads.Count == 0) return Tool("git_blame", new { path = qa ? "index.html" : "report.md" });
                if (reads.Count == 1)
                {
                    Assert.Contains(ancestor, r.GetRawText());
                    return Tool("git_show", new { commitSha = ancestor });
                }
                Assert.Contains("Preserve the original behavior", r.GetRawText());
            }
            calls++;
            if (qa)
            {
                if (calls == 1)
                {
                    if (directSite)
                        return Tool("test_web_build", new { buildDirectory = "./", viewportWidths = new[] { 1280 }, requireWebGl = false });
                    var folder = Directory.CreateDirectory(Path.Combine(PlatformGitWorkspaceClient.LocalWorkspacePath(workspace), "dist"));
                    File.WriteAllText(Path.Combine(folder.FullName, "index.html"), Source);
                    return Tool("test_web_build", new { buildDirectory = "dist", viewportWidths = new[] { 1280 }, requireWebGl = false });
                }
                if (calls == 2) return Tool("save_browser_test_script", new { script = Probe });
                if (calls == 3) return Tool("test_web_interactions", new { testScriptPath = "qa/browser-" + Hash(Probe) + ".cjs" });
                var observation = r.GetProperty("messages").EnumerateArray().Last().ToString();
                output.WriteLine(observation[..Math.Min(observation.Length, 1000)]);
                Assert.InRange(calls, 4, 7);
                if (live) return await Infer(r, true, ct);
                return Tool("submit_qa_report", new { passed = true, summary = Evidence, findings = Array.Empty<string>(),
                    validations = new[] { new GitValidationResult("Chromium", true, 0, Evidence) },
                    criteria = new[] { new { criterion = VerificationCriterion, satisfied = true, evidence = Evidence } } });
            }
            var prompt = JsonSerializer.Deserialize<JsonElement>(r.GetProperty("messages")[1].GetProperty("text").GetString()!);
            if (prompt.TryGetProperty("candidateSourceIndex", out _)) return Answer("Use supplied excerpts.");
            if (resumed && live) return await Infer(r, false, ct);
            if (prompt.TryGetProperty("page", out _)) return Answer(new { summary = "Observed numeric decrement.",
                blockingFindings = Array.Empty<object>(), observations = Array.Empty<string>(), questions = Array.Empty<string>() });
            if (contradictoryAdvisory && !resumed)
            {
                if (prompt.TryGetProperty("advisories", out _))
                    return Answer(new { reviews = new[] { new { confirmedDefect = false, withinScope = true, unresolvedContradiction = true,
                        reason = "The numeric decrement conflicts with the visible count.", criterionNumber = 1,
                        check = "Measure the trigger and the visible count after rendering." } } });
                return Answer(new { summary = "Decrement observed.", additionalFindings = Array.Empty<object>(),
                    resolutions = Array.Empty<object>(), advisories = new[] { "The display still shows the previous count. It might refresh later." },
                    criteria = new[] { new { satisfied = true, evidence = "Count decremented.",
                        evidenceOffsets = new[] { prompt.GetProperty("pages")[0].GetProperty("offset").GetInt32() } } } });
            }
            if (resumed) Assert.Contains("Independent pre-integration observation", prompt.ToString());
            return Answer(new { summary = resumed ? Evidence : "The receipt shows only an event and the reset position.",
                additionalFindings = Array.Empty<object>(), resolutions = Array.Empty<object>(), advisories = Array.Empty<string>(),
                criteria = new[] { new { satisfied = resumed, evidence = resumed ? Evidence : "No independent rendering or crossing measurement.",
                    evidenceOffsets = new[] { prompt.GetProperty("pages")[0].GetProperty("offset").GetInt32() } } },
                verificationRequest = resumed ? null : new { criterionNumber = 1,
                    reason = "Numeric decrement is evidenced, but on-canvas visibility of the updated value and the genuine below-canvas-bottom trigger are ambiguous from the supplied source and receipts.",
                    check = "On the current commit in Chromium through the supported workflow, drive the ball so its top passes below the 600px canvas bottom without a paddle intercept. Capture expected and observed values for: lives before and after, exactly one life-lost event, no life-lost before the bottom-pass, and independent rendered-canvas evidence that the Lives text shows the updated value 2, rather than relying only on the event's livesAfter field." } });
        });
        async Task<WorkExecutionOutcomeV1> Run()
        {
            var host = new AgentTestHost(qa ? new QA.SpecialistAgent(Browser) : new Reviewer(), runtime,
                businessId: assignment.OrganizationId.ToString(), installationId: worker);
            var configured = await host.ExecuteCapabilityAsync(AgentConfigurationCapabilities.Update,
                new { settings = new { llmProviderId = Guid.NewGuid(), llmModel = "review-test" } });
            Assert.True(configured.Succeeded, configured.Error);
            var work = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            Assert.True(work.Succeeded, work.Error);
            return work.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Json)!;
        }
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
            var outcome = await Run();
            output.WriteLine($"{assignment.StageKey} {outcome.OutcomeCode} {outcome.Summary}");
            if ((qa || resumed) && !(restart && !resumed))
            {
                var count = calls;
                var replay = await Run();
                Assert.Equal(outcome.AttemptId, replay.AttemptId);
                Assert.Equal(outcome.OutcomeCode, replay.OutcomeCode);
                Assert.Equal(outcome.Evidence, replay.Evidence);
                Assert.Equal(outcome.Summary, replay.Summary);
                Assert.Equal(count, calls);
            }
            if (!live && !restart && calls > 0)
            {
                Assert.Equal(new[] { "blame", "show" }, reads.Select(q => q.Operation));
                Assert.Equal(ancestor, reads[1].CommitSha);
            }
            return outcome;
        }
        finally
        {
            foreach (var (key, value) in previous) Environment.SetEnvironmentVariable(key, value);
            var root = PlatformGitWorkspaceClient.LocalWorkspacePath(workspace);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static JsonElement Tool(string name, object arguments) => JsonSerializer.SerializeToElement(new
    {
        role = "assistant", contents = new[] { new { kind = "function_call", callId = Guid.NewGuid().ToString("N"), name, arguments } }
    }, Json);
    private static JsonElement Answer(object reply) => JsonSerializer.SerializeToElement(new
        { role = "assistant", text = reply as string ?? JsonSerializer.Serialize(reply, Json) });

    private const string Evidence = "At top 600 lives remained 3 and zero events. At 604 one life-lost event, 3 to 2, reset y528. Canvas pixels matched Lives 2.";
    private const string Source = """
        <!doctype html><link rel="icon" href="data:,"><canvas width="800" height="600"></canvas><script>
        const ctx=document.querySelector('canvas').getContext('2d');
        let y=604, lives=3;
        function draw(){ctx.clearRect(0,0,800,600);ctx.font='24px sans-serif';ctx.fillText('Lives '+lives,20,40);
          ctx.fillRect(390,550,70,10);ctx.fillRect(96,y-8,8,16)}
        window.advance=()=>{ y+=4; if(y-8>600){ lives--; window.dispatchEvent(new CustomEvent('life-lost',{detail:{y,lives}})); y=528; }
          draw(); return {y,lives}; };
        draw();
        </script>
        """;
    private const string Probe = """
        await page.goto(origin);
        const sample=await page.evaluate(()=>{
          const events=[];
          window.addEventListener('life-lost',e=>events.push(e.detail));
          const canvas=document.querySelector('canvas');
          const reference=document.createElement('canvas');
          const pixels=c=>c.getContext('2d').getImageData(0,0,180,60).data;
          function matches(n){const ctx=reference.getContext('2d');ctx.clearRect(0,0,180,60);
            ctx.font='24px sans-serif';ctx.fillText('Lives '+n,20,40);
            const wanted=pixels(reference);return pixels(canvas).every((v,i)=>v===wanted[i]);}
          const before=matches(3),edge=window.advance(),early=events.length;
          const after=window.advance(),visible=matches(2),old=matches(3);
          window.advance();
          return {before,edge,early,after,events,visible,old};
        });
        check('no early loss',sample.before&&sample.edge.y-8===600&&sample.early===0&&sample.edge.lives===3,JSON.stringify(sample),{criterion:0});
        check('one loss below bottom before reset',sample.events.length===1&&sample.events[0].y-8===604&&sample.after.y===528&&sample.after.lives===2,JSON.stringify(sample),{criterion:0});
        check('canvas pixels match Lives 2 and differ from Lives 3',sample.visible&&!sample.old,JSON.stringify(sample),{criterion:0});
        """;

    private static byte[] Archive(params (string Name, string Content)[] files)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
            foreach (var file in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(file.Name).Open());
                writer.Write(file.Content);
            }
        return bytes.ToArray();
    }

    private Task<QA.LocalBrowserResult> Browser(QA.LocalBrowserRun run, CancellationToken ct)
    {
        launches++;
        if (restart) return RestartBrowser(run, ct);
        Assert.Equal(launches <= 2 ? VerificationSource : IntegratedSha, run.Commit);
        if (run.Script != null) Assert.Equal(Probe, run.Script);
        if (interruptCapture && run.Commit == IntegratedSha && run.Script != null)
            throw new QA.LocalQaBrowser.Interrupted("Capture deadline expired.",
                new(run.RequestId, run.ScriptHash!, "capture", [new("one loss", true, Evidence, 0)]));
        if (directSite)
        {
            using var site = new ZipArchive(new MemoryStream(run.Build));
            Assert.Equal("index.html", Assert.Single(site.Entries).FullName);
            if (run.Script is null) smokeHashes.Add(run.Commit, run.BuildHash);
            else Assert.Equal(smokeHashes[run.Commit], run.BuildHash);
        }
        if (live || contradictoryAdvisory && Environment.GetEnvironmentVariable("CSWEET_REVIEW_BROWSER") == "1")
            return Chromium(run, ct);
        object report = run.Script is null
            ? new QA.GameQaBrowserTesting.BrowserReport(run.RequestId, run.Commit, run.BuildHash, "Chromium fixture", true,
                [new(1280, 720, true, true, false, [])], "", 0)
            : new QA.GameQaInteractionTesting.Report(run.RequestId, run.Commit, run.BuildHash, run.ScriptHash!, "Chromium fixture",
                true, [new("one loss", true, Evidence, 0)], [], "", 0);
        return Task.FromResult(new QA.LocalBrowserResult(Archive(("result.json", JsonSerializer.Serialize(report, Json)), ("trace.zip", "fixture"))));
    }
    private async Task<JsonElement> Infer(JsonElement request, bool report, CancellationToken token)
    {
        judgments++;
        var messages = new List<object>();
        if (request.TryGetProperty("instructions", out var instructions) && instructions.ValueKind == JsonValueKind.String)
            messages.Add(new { role = "system", content = instructions.GetString() });
        foreach (var message in request.GetProperty("messages").EnumerateArray())
        {
            var role = message.GetProperty("role").GetString();
            var content = message.TryGetProperty("text", out var t) ? t.GetString() : null;
            var calls = new List<object>();
            if (message.TryGetProperty("contents", out var contents))
            foreach (var part in contents.EnumerateArray())
            {
                switch (part.GetProperty("kind").GetString())
                {
                    case "function_call":
                        calls.Add(new { id = part.GetProperty("callId"), type = "function", function = new {
                            name = part.GetProperty("name"), arguments = part.GetProperty("arguments").GetRawText() } });
                        break;
                    case "function_result":
                        messages.Add(new { role = "tool", tool_call_id = part.GetProperty("callId"),
                            content = part.GetProperty("result").ToString() });
                        break;
                }
            }
            if (calls.Count > 0) messages.Add(new { role, content, tool_calls = calls });
            else if (role != "tool") messages.Add(new { role, content = content ?? "" });
        }
        var url = new Uri(Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL_URL")!.TrimEnd('/') + "/chat/completions");
        Assert.True(url.IsLoopback || (restart || directSite) && url.Scheme == "http" &&
            url.Host == Environment.GetEnvironmentVariable("CSWEET_QA_TEST_HOST"));
        var model = Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL")!;
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        var body = new Dictionary<string, object> { ["model"] = model, ["messages"] = messages,
            ["temperature"] = 0, ["max_tokens"] = 4096 };
        if (restart) body["chat_template_kwargs"] = new { enable_thinking = false };
        if (report)
        {
            var tool = request.GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("name").GetString() == "submit_qa_report");
            body["tools"] = new[] { new { type = "function", function = new { name = "submit_qa_report",
                description = tool.GetProperty("description"), parameters = tool.GetProperty("jsonSchema") } } };
            body["tool_choice"] = "required";
        }
        else if (request.TryGetProperty("responseSchema", out var schema) && schema.ValueKind == JsonValueKind.Object)
            body["response_format"] = new { type = "json_schema", json_schema = new { name = "Review", schema } };
        else body["response_format"] = new { type = "json_object" };
        var result = recoveredSource is null ? await SendAsync() :
            await recoveredSource.SendAsync(client, report ? "report" : "audit", body, token);
        var reply = result.GetProperty("choices")[0].GetProperty("message");

        async Task<JsonElement> SendAsync()
        {
            using var response = await client.PostAsJsonAsync(url, body, token);
            var raw = await response.Content.ReadAsStringAsync(token);
            Assert.True(response.IsSuccessStatusCode, raw[..Math.Min(1000, raw.Length)]);
            return JsonSerializer.Deserialize<JsonElement>(raw);
        }
        if (!report)
        {
            var text = reply.GetProperty("content").GetString()!;
            output.WriteLine(text[..Math.Min(text.Length, 1200)]);
            return Answer(text);
        }
        var selected = Assert.Single(reply.GetProperty("tool_calls").EnumerateArray()).GetProperty("function");
        Assert.Equal("submit_qa_report", selected.GetProperty("name").GetString());
        var args = selected.GetProperty("arguments").GetString()!;
        output.WriteLine(args[..Math.Min(args.Length, 1200)]);
        return Tool("submit_qa_report", JsonSerializer.Deserialize<JsonElement>(args));
    }

    // Only the checked-in probe and static page run here. No generated code is executed.
    private async Task<QA.LocalBrowserResult> Chromium(QA.LocalBrowserRun run, CancellationToken token)
    {
        var temporary = Directory.CreateTempSubdirectory("csweet-qa-browser-");
        try
        {
            var build = temporary.CreateSubdirectory("build").FullName;
            var evidence = temporary.CreateSubdirectory("evidence").FullName;
            using (var archive = new ZipArchive(new MemoryStream(run.Build, writable: false), ZipArchiveMode.Read))
                archive.ExtractToDirectory(build);
            await WriteRunnerAsync("qa-local-browser.cjs", token);
            await WriteRunnerAsync("qa-request-policy.cjs", token);
            var runner = "qa-local-browser.cjs";
            if (run.Script is not null)
            {
                runner = "qa-interactions.cjs";
                await WriteRunnerAsync(runner, token);
                await File.WriteAllTextAsync(Path.Combine(temporary.FullName, "test.cjs"), run.Script, token);
            }

            var args = JsonSerializer.Serialize(new
            {
                run.RequestId, sourceCommitSha = run.Commit, buildSha256 = run.BuildHash,
                viewportWidths = run.Widths, run.RequireWebGl, scriptSha256 = run.ScriptHash, run.CriteriaCount
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var start = new ProcessStartInfo("node")
            {
                WorkingDirectory = temporary.FullName, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, ArgumentList = { runner, args }
            };
            start.Environment["CSWEET_QA_LOCAL_BROWSER"] = "1";
            using var process = Process.Start(start)!;
            var stderr = process.StandardError.ReadToEndAsync(token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(1));
            try { await process.WaitForExitAsync(timeout.Token); }
            finally { if (!process.HasExited) process.Kill(true); }
            Assert.True(process.ExitCode == 0, await stderr);
            var report = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(evidence, "result.json"), token));
            output.WriteLine(report.ToString()[..Math.Min(1400, report.ToString().Length)]);
            Assert.True(report.GetProperty("passed").GetBoolean(), report.ToString());
            using var packed = new MemoryStream();
            using (var archive = new ZipArchive(packed, ZipArchiveMode.Create, leaveOpen: true))
            {
                long total = 0;
                foreach (var path in Directory.EnumerateFiles(evidence).Order(StringComparer.Ordinal))
                {
                    var file = new FileInfo(path);
                    total += file.Length;
                    if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || total > 4 * 1024 * 1024)
                        throw new InvalidOperationException("QA browser evidence exceeded 4 MiB or contained an unsupported link. Split the browser checks.");
                    archive.CreateEntryFromFile(path, file.Name, CompressionLevel.Fastest);
                }
            }
            return new(packed.ToArray());

            Task WriteRunnerAsync(string name, CancellationToken ct) => File.WriteAllTextAsync(
                Path.Combine(temporary.FullName, name), QA.GameQaInteractionTesting.Resource(name), ct);
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }
}
