using System.Text.Json;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class NeonCascadeLiveFactAttribute : FactAttribute
{
    public NeonCascadeLiveFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("CSWEET_NEON_CHECKPOINT_MODE") != "live")
            Skip = "Select the live Neon Cascade checkpoint explicitly.";
    }
}

public sealed partial class FreshTeamSprintJourneyTests
{
    [NeonCascadeLiveFact, Trait("Category", "LiveModel")]
    public Task Neon_Cascade_live_segmentation_and_admission() => RunNeonCascadeAsync(false, live: true);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task Neon_Cascade_segmentation_unblocks_paddle_on_the_runnable_canvas(bool omitConsumerOnFirstReview) =>
        RunNeonCascadeAsync(omitConsumerOnFirstReview, live: false);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Neon_Cascade_large_index_survives_restart_and_publishes_all_44_tickets() =>
        RunNeonCascadeAsync(false, live: false, largeIndex: true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Neon_Cascade_sparse_review_keeps_72_tickets_after_a_miscounted_inventory() =>
        RunNeonCascadeAsync(false, live: false, sparseReview: true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Neon_Cascade_split_preserves_every_unchanged_direct_dependency_on_publication() =>
        RunNeonCascadeAsync(false, live: false, splitRouting: true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Neon_Cascade_named_ticket_return_reuses_reviewed_briefs_and_publishes_the_revision() =>
        RunNeonCascadeAsync(false, live: false, namedReturn: true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Neon_Cascade_corrected_ticket_can_release_an_obsolete_input_only_on_its_own_behalf() =>
        RunNeonCascadeAsync(false, live: false, retireInput: true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Prism_Breaker_split_preserves_browser_evidence_through_story_publication() =>
        RunNeonCascadeAsync(false, live: false, inheritVerification: true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Prism_Breaker_revision_assigns_the_smoke_record_to_engineering_and_scopes_setup_to_its_ticket() =>
        RunNeonCascadeAsync(false, live: false, retireInput: true, reassignSmoke: true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Prism_Breaker_returned_static_setup_publishes_its_specific_check_without_reintroducing_the_rejected_launch_binding() =>
        RunNeonCascadeAsync(false, live: false, namedReturn: true, staticSetup: true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Prism_Breaker_returned_Story_publishes_a_shared_criterion_once_on_its_verification_task() =>
        RunNeonCascadeAsync(false, live: false, namedReturn: true, sharedCriterion: true);

    private static async Task RunNeonCascadeAsync(bool omitConsumerOnFirstReview, bool live, bool largeIndex = false, bool sparseReview = false,
        bool splitRouting = false, bool namedReturn = false, bool retireInput = false, bool inheritVerification = false, bool reassignSmoke = false,
        bool staticSetup = false, bool sharedCriterion = false)
    {
        var fixture = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures",
            "neon-cascade-segmentation.json"))).RootElement;
        var criteria = fixture.GetProperty("criteria").Deserialize<string[]>()!;
        var original = fixture.GetProperty("draft");
        var model = new FirstSprintModel(false) {
            Pitch = "Deliver a desktop Chromium breakout game with procedural visuals and audio." +
                (live ? "\nAccepted Story criteria:\n" + string.Join("\n", criteria) : ""),
            Outcome = criteria[^1], Stack = new("Canvas 2D (framework-free)", "JavaScript (ES2022, ES modules)", [],
                "The approved game needs no external dependencies.", "Open the single-page canvas in Chromium.", null)
        };
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        int reviews = 0;
        const string prefix = "CSWEET_NEON_CHECKPOINT";
        var victor = live ? await CheckpointModelEndpoint.OpenAsync(platform.Db, platform.Victor, platform.Organization, team.ProviderId, prefix) : null;
        var gabriel = live ? await CheckpointModelEndpoint.OpenAsync(platform.Db, platform.Gabriel, platform.Organization, team.ProviderId, prefix) : null;
        var directory = live ? Directory.CreateDirectory(Environment.GetEnvironmentVariable(prefix + "_RESULTS")
            ?? throw new InvalidOperationException("Supply a trial output directory.")) : null;
        int calls = 0;
        int retainedCalls = 0;
        var retainedTechnicalTrial = Environment.GetEnvironmentVariable(prefix + "_RETAINED_TECHNICAL");
        var revisionOrdinal = int.Parse(Environment.GetEnvironmentVariable(prefix + "_RETAINED_REVISION") ?? "0");
        if (revisionOrdinal != 0 && (revisionOrdinal < 1 || retainedTechnicalTrial == null))
            throw new InvalidOperationException("A revision checkpoint requires its original trial directory and positive call ordinal.");
        var seedFile = Environment.GetEnvironmentVariable(prefix + "_SEED_INDEX");
        if (seedFile != null && (!live || retainedTechnicalTrial != null))
            throw new InvalidOperationException("Select either a fresh live evaluation of a returned index or a retained technical transcript.");
        if (revisionOrdinal != 0) seedFile = Path.Combine(retainedTechnicalTrial!, $"{revisionOrdinal:D2}-victor-revision-reply.txt");
        if (sparseReview || splitRouting) seedFile = Path.Combine(AppContext.BaseDirectory, "Fixtures", "neon-72-revision.json");
        var seed = seedFile == null ? original : JsonDocument.Parse(await File.ReadAllTextAsync(seedFile)).RootElement;
        if (sharedCriterion)
        {
            var draft = System.Text.Json.Nodes.JsonNode.Parse(seed.GetRawText())!;
            var verifier = draft["tasks"]![3]!;
            // The returned bootstrap and the retained verifier already cover the same Story check.
            verifier["storyCriterionIndexes"]!.AsArray().Insert(0, 0);
            verifier["interactionCriteria"] = JsonSerializer.SerializeToNode(
                verifier["interactionCriteria"]!.AsArray().Select(i => i!.GetValue<int>() + 1));
            seed = JsonSerializer.SerializeToElement(draft);
        }
        if (reassignSmoke)
        {
            var draft = System.Text.Json.Nodes.JsonNode.Parse(seed.GetRawText())!;
            draft["tasks"]![5]!["accountableRoleKey"] = "game-quality-assurance";
            draft["tasks"]![5]!["additionalCriteria"]!.AsArray().Insert(0, "Obtain separate QA sign-off on the smoke record.");
            draft["tasks"]![5]!["additionalCriteria"]!.AsArray().Add(draft["tasks"]![5]!["description"]!.GetValue<string>());
            seed = JsonSerializer.SerializeToElement(draft);
        }
        var returnedTrial = live ? Environment.GetEnvironmentVariable(prefix + "_RETURNED_TRIAL") : null;
        if (returnedTrial != null && (seedFile is null || retainedTechnicalTrial != null))
            throw new InvalidOperationException("Supply the returned trial's seed and leave technical replay unset.");
        int resumeCall = int.Parse(Environment.GetEnvironmentVariable(prefix + "_RESUME_CALL") ?? "0");
        if (resumeCall != 0 && (returnedTrial == null || resumeCall <= 1))
            throw new InvalidOperationException("Resuming requires a captured trial and a positive routing or admission call ordinal.");
        bool replayedReturn = false;
        int admissions = 0;
        bool replayedBlanketApproval = false;
        bool replayedIncompleteReview = false;
        JsonElement lastProposal = default;
        JsonElement priorProposal = default;
        var regenerated = new HashSet<string>();
        JsonElement CurrentProposal() => JsonSerializer.SerializeToElement(team.StoryAnswer.Artifact!.Payload
            .GetProperty("DeliveryItems").EnumerateArray().Where(t => t.GetProperty("ParentProposalKey").GetString() == "roadmap-epic-1.story-1"));
        async Task<object> Generate(CheckpointModelEndpoint endpoint, string phase, JsonElement request, CancellationToken token)
        {
            var path = Path.Combine(directory!.FullName, $"{++calls:D2}-{phase}");
            await File.WriteAllTextAsync(path + "-request.json", request.GetRawText(), token);
            string reply;
            var saved = retainedTechnicalTrial == null ? null : Path.Combine(retainedTechnicalTrial, $"{calls + revisionOrdinal:D2}-{phase}");
            if (returnedTrial != null && (!replayedReturn || calls <= resumeCall))
            {
                // Reconstruct the original handoff through the callbacks. The entire resulting proposal is checked
                // against the reviewed artifact before the historical rejection can enter the new revision flow.
                var capture = Path.Combine(returnedTrial, $"{calls:D2}-{phase}");
                var priorRequest = JsonDocument.Parse(await File.ReadAllTextAsync(capture + "-request.json", token)).RootElement;
                Assert.Equal(endpoint.Model, priorRequest.GetProperty("model").GetString());
                reply = await File.ReadAllTextAsync(capture + "-reply.txt", token);
                if (calls == resumeCall && phase == "victor-routing")
                {
                    static JsonElement RoutingInputs(JsonElement call)
                    {
                        var data = JsonDocument.Parse(call.GetProperty("messages")[0].GetProperty("text").GetString()!).RootElement;
                        return JsonSerializer.SerializeToElement(new {
                            leaves = data.GetProperty("leaves").EnumerateArray().Select(l => new { index = l.GetProperty("index"), source = l.GetProperty("source"),
                                title = l.GetProperty("title"), test = l.GetProperty("test"), browser = l.GetProperty("browserVerification") }),
                            edges = data.GetProperty("affectedDependencies").EnumerateArray().Select(e => new { consumers = e.GetProperty("consumers"), inputs = e.GetProperty("inputs") }),
                            checks = data.GetProperty("checks") });
                    }
                    Assert.True(JsonElement.DeepEquals(RoutingInputs(priorRequest), RoutingInputs(request)));
                    reply = await endpoint.GenerateTextAsync(request, token, TimeSpan.FromMinutes(20));
                    await File.WriteAllTextAsync(path + "-reply.txt", reply, token);
                    return new { text = reply };
                }
                if (calls == resumeCall && phase != "gabriel-admission") throw new InvalidOperationException("Select a routing or admission boundary.");
                if (phase == "gabriel-admission")
                {
                    var priorReview = JsonDocument.Parse(priorRequest.GetProperty("messages")[1].GetProperty("text").GetString()!).RootElement;
                    var currentReview = JsonDocument.Parse(request.GetProperty("messages")[1].GetProperty("text").GetString()!).RootElement;
                    // Each isolated approved package has its own digest, an input to every criterion binding key.
                    // Preserve key equivalence and compare all other binding fields, including approved text and source.
                    static JsonElement NormalizePackageBindings(JsonElement review)
                    {
                        var tasks = System.Text.Json.Nodes.JsonNode.Parse(review.GetProperty("provisional").GetRawText())!.AsArray();
                        var bindings = new Dictionary<string,int>();
                        foreach (var task in tasks)
                            foreach (var binding in task!["CriterionBindings"]!.AsArray())
                            {
                                var key = binding!["Key"]!.GetValue<string>();
                                Assert.True(key.Length == 64 && key.All(Uri.IsHexDigit));
                                if (!bindings.ContainsKey(key)) bindings.Add(key, bindings.Count);
                                binding["Key"] = bindings[key];
                            }
                        return JsonSerializer.SerializeToElement(tasks);
                    }
                    Assert.True(JsonElement.DeepEquals(NormalizePackageBindings(priorReview), NormalizePackageBindings(currentReview)),
                        "Checkpoint proposal differs from the actual reviewed ticket graph and briefs.");
                    if (calls == resumeCall)
                    {
                        var old = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(returnedTrial, $"victor-proposal-{admissions:D2}.json"), token)).RootElement;
                        JsonElement Wrap(JsonElement tasks) => JsonSerializer.SerializeToElement(new { provisional = tasks });
                        Assert.True(JsonElement.DeepEquals(NormalizePackageBindings(Wrap(old)), NormalizePackageBindings(Wrap(CurrentProposal()))));
                        // Every authored brief and edge has matched. Obtain the decision using the current review context.
                        reply = await endpoint.GenerateTextAsync(request, token, TimeSpan.FromMinutes(20));
                        await File.WriteAllTextAsync(path + "-reply.txt", reply, token);
                        return new { text = reply };
                    }
                    Assert.False(JsonDocument.Parse(reply).RootElement.GetProperty("keepDraft").GetBoolean());
                    replayedReturn = true;
                }
                retainedCalls++;
            }
            else if (admissions == 0 && phase.StartsWith("victor-") && saved != null && File.Exists(saved + "-reply.txt"))
            {
                // Only restore technical replies up to the first handoff in this host. Later decisions use the provider.
                var previous = JsonDocument.Parse(await File.ReadAllTextAsync(saved + "-request.json", token)).RootElement;
                foreach (var field in new[] { "model", "temperature", "maxOutputTokens", "reasoningEffort", "responseSchema" })
                    Assert.Equal(previous.GetProperty(field).GetRawText(), request.GetProperty(field).GetRawText());
                IEnumerable<string> CheckpointInputs(JsonElement payload)
                {
                    // Fresh isolated boards assign different GUIDs. Preserve equality between references and all authored text.
                    var identities = new Dictionary<Guid, int>();
                    foreach (var message in payload.GetProperty("messages").EnumerateArray())
                    {
                        var content = message.GetProperty("text").GetString()!;
                        // At the returned-index checkpoint the prior conversation has already supplied the seed.
                        // Require identical scope, source graph, routing ledger, every brief page and all corrections.
                        if (revisionOrdinal > 0 && (content.StartsWith("Producer coordination request and recorded project decisions") ||
                            content.StartsWith("Earlier provisional work for the same Story."))) continue;
                        yield return message.GetProperty("role").GetString() + " " + System.Text.RegularExpressions.Regex.Replace(
                            message.GetProperty("text").GetString()!, @"\b(?:[0-9a-f]{32}|[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})\b",
                            match => {
                                var id = Guid.Parse(match.Value);
                                if (!identities.TryGetValue(id, out int ordinal)) identities[id] = ordinal = identities.Count;
                                return "<id-" + ordinal + ">";
                            });
                    }
                }
                Assert.Equal(CheckpointInputs(previous), CheckpointInputs(request));
                reply = await File.ReadAllTextAsync(saved + "-reply.txt", token);
                retainedCalls++;
            }
            else
            {
                if (revisionOrdinal != 0 && admissions == 0 && phase.StartsWith("victor-"))
                    throw new InvalidOperationException("A returned-index checkpoint requires every recorded technical reply through handoff.");
                reply = await endpoint.GenerateTextAsync(request, token, TimeSpan.FromMinutes(20));
            }
            await File.WriteAllTextAsync(path + "-reply.txt", reply, token);
            return new { text = reply };
        }
        team.SetModel(platform.Victor, victor?.Model ?? "scripted", async (request, token) =>
        {
            var phase = SystemInstruction(request);
            bool revising = request.GetProperty("messages").EnumerateArray().Any(m => m.GetProperty("text").GetString()!.StartsWith("Earlier provisional work for the same Story"));
            if (splitRouting && phase.StartsWith("Review the provisional task graph"))
                return new { text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "neon-72-splits.json"), token) };
            if (splitRouting && phase.StartsWith("Wire the reviewed outcomes"))
            {
                if (++reviews == 1)
                    return new { text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "neon-72-dropped-dependency.json"), token) };
                var ledger = JsonDocument.Parse(request.GetProperty("messages")[0].GetProperty("text").GetString()!).RootElement;
                var leaves = ledger.GetProperty("leaves").EnumerateArray().ToArray();
                var edges = ledger.GetProperty("affectedDependencies").EnumerateArray().Select(edge => (
                    Consumer: edge.GetProperty("consumers")[0].GetInt32(), Input: edge.GetProperty("inputs")[0].GetInt32())).ToArray();
                Assert.All(edges, edge => Assert.Contains(new[] { edge.Consumer, edge.Input }, i => leaves[i].GetProperty("source").GetInt32() is 46 or 55));
                return new { text = JsonSerializer.Serialize(new {
                    routes = edges.GroupBy(e => e.Consumer).Select(g => new { consumer = g.Key, inputs = g.Select(e => e.Input) }),
                    checkOwners = ledger.GetProperty("checks").EnumerateArray().Select(c => Array.FindIndex(leaves,
                        leaf => leaf.GetProperty("source").GetInt32() == c.GetProperty("source").GetInt32())) }) };
            }
            if (sparseReview && phase.StartsWith("Review the provisional task graph"))
            {
                Assert.Contains("Return only splits", phase);
                if (reviews++ == 0)
                    return new { text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "neon-72-miscount.json"), token) };
                return new { text = """{"splits":[]}""" };
            }
            if (largeIndex && (phase.StartsWith("Review the provisional task graph") || phase.StartsWith("Wire the reviewed outcomes")))
            {
                var file = phase.StartsWith("Wire") ? "neon-44-routing.json" : "neon-44-outcomes.json";
                return new { text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", file), token) };
            }
            if (largeIndex && phase.StartsWith("Return ONLY") && phase.Contains("Tasks on this page: "))
            {
                var page = JsonDocument.Parse(phase.Split("Tasks on this page: ")[^1]).RootElement;
                var keys = page.EnumerateArray().Select(t => t.GetProperty("proposalKey").GetString()).ToHashSet();
                var rows = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures",
                    "neon-44-briefs.json"), token)).RootElement.EnumerateArray();
                return new { text = JsonSerializer.Serialize(new { items = rows.Where(r => keys.Contains(r.GetProperty("proposalKey").GetString())) }) };
            }
            if (victor != null && phase.StartsWith("Revise only the returned tickets"))
                return await Generate(victor, "victor-replacements", request, token);
            if (victor != null && revising && phase.StartsWith("Plan the requested Story"))
                return await Generate(victor, "victor-revision", request, token);
            if (victor != null && phase.StartsWith("Wire the reviewed outcomes"))
                return await Generate(victor, "victor-routing", request, token);
            if (victor != null && phase.StartsWith("Review the provisional task graph"))
                return await Generate(victor, "victor-segmentation", request, token);
            if (victor != null && phase.StartsWith("Return ONLY") && phase.Contains("Tasks on this page: "))
                return await Generate(victor, "victor-briefs", request, token);
            return new { text = JsonSerializer.Serialize(VictorReply(request), JsonSerializerOptions.Web) };
        });
        team.SetModel(platform.Gabriel, gabriel?.Model ?? "scripted", async (request, token) =>
        {
            var messages = request.GetProperty("messages");
            var input = JsonDocument.Parse(messages[1].GetProperty("text").GetString()!).RootElement;
            if (input.TryGetProperty("provisional", out var provisional) && provisional.ValueKind == JsonValueKind.Array)
            {
                if (largeIndex || sparseReview || splitRouting)
                {
                    Assert.Equal(splitRouting ? 75 : sparseReview ? 72 : 44, provisional.GetArrayLength());
                    lastProposal = provisional.Clone();
                    return new { text = JsonSerializer.Serialize(model.Answer(platform.Gabriel, request), JsonSerializerOptions.Web) };
                }
                if (!live && !replayedBlanketApproval)
                {
                    replayedBlanketApproval = true;
                    return new { text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures",
                        "neon-flash-next-bundled-admission.json"), token) };
                }
                if (namedReturn && admissions == 1 && !replayedIncompleteReview)
                {
                    replayedIncompleteReview = true;
                    return new { text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures",
                        "neon-incomplete-focused-review.json"), token) };
                }
                admissions++;
                if (gabriel != null)
                {
                    lastProposal = CurrentProposal();
                    await File.WriteAllTextAsync(Path.Combine(directory!.FullName, $"victor-proposal-{admissions:D2}.json"), lastProposal.GetRawText(), token);
                    return await Generate(gabriel, "gabriel-admission", request, token);
                }
                Assert.Contains("which output the consumer actually needs", messages[0].GetProperty("text").GetString());
                if (admissions == 1)
                {
                    Assert.Contains(messages.EnumerateArray(), m => m.GetProperty("text").GetString()!.Contains("Admission needs taskOutcomes"));
                    Assert.Equal(6, provisional.GetArrayLength());
                    priorProposal = provisional.Clone();
                    var reply = JsonSerializer.SerializeToNode(model.Answer(platform.Gabriel, request), JsonSerializerOptions.Web)!;
                    if (retireInput)
                    {
                        var correction = reassignSmoke ? "Assign the observational Chromium smoke record to game-engineer. Use the selected stack, independent of the engine selection memo." :
                            "Use the selected Canvas 2D stack for the feasibility analysis. It does not consume the engine selection memo.";
                        reply["keepDraft"] = false;
                        reply["draftRevisionReason"] = correction;
                        reply["corrections"] = JsonSerializer.SerializeToNode(new[] { new { ticketIndex = 5, reason = correction } });
                        reply["actions"]![0]!["kind"] = "refine";
                        reply["actions"]![0]!["rationale"] = correction;
                        return new { text = reply.ToJsonString() };
                    }
                    reply["taskOutcomes"]![0] = new System.Text.Json.Nodes.JsonArray("Clean runnable frame", "Animated start screen", "Gesture-driven audio");
                    if (namedReturn)
                    {
                        var reason = staticSetup ? "Replace the setup launch criterion with the clean static-page test. Keep renderer and audio checks with their own tasks." :
                            "Separate the clean runnable frame, animated menu and gesture-driven audio into focused tickets.";
                        reply["keepDraft"] = false;
                        reply["draftRevisionReason"] = reason;
                        reply["corrections"] = JsonSerializer.SerializeToNode(new[] { new { ticketIndex = 0, reason } });
                        reply["actions"]![0]!["kind"] = "refine";
                        reply["actions"]![0]!["rationale"] = reason;
                        reply.AsObject().Remove("taskOutcomes");
                    }
                    return new { text = reply.ToJsonString() };
                }
                lastProposal = CurrentProposal();
                if (retireInput)
                {
                    Assert.Single(provisional.EnumerateArray());
                    return new { text = JsonSerializer.Serialize(model.Answer(platform.Gabriel, request), JsonSerializerOptions.Web) };
                }
                if (namedReturn)
                    Assert.Contains("revisionCoverage.allTickets is the complete proposed plan", messages[0].GetProperty("text").GetString());
                Assert.Equal(8, lastProposal.GetArrayLength());
                Assert.InRange(provisional.GetArrayLength(), 4, 7);
                var coverage = input.GetProperty("revisionCoverage");
                Assert.Equal(8, coverage.GetProperty("completeTicketCount").GetInt32());
                Assert.Equal(provisional.GetArrayLength(), coverage.GetProperty("briefsUnderReview").GetInt32());
                Assert.Equal(lastProposal.GetArrayLength(), coverage.GetProperty("allTickets").GetArrayLength());
                foreach (var old in priorProposal.EnumerateArray().Skip(4))
                {
                    var oldKey = old.GetProperty("ProposalKey").GetString()!;
                    Assert.DoesNotContain(oldKey, regenerated);
                    var summary = Assert.Single(coverage.GetProperty("allTickets").EnumerateArray(), t => t.GetProperty("ProposalKey").GetString() == oldKey);
                    Assert.True(summary.GetProperty("previouslyReviewed").GetBoolean());
                    Assert.False(string.IsNullOrWhiteSpace(summary.GetProperty("outcome").GetString()));
                    var retained = Assert.Single(lastProposal.EnumerateArray(), t => t.GetProperty("ProposalKey").GetString() == oldKey);
                    Assert.Equal(old.GetProperty("Description").GetString(), retained.GetProperty("Description").GetString());
                    Assert.DoesNotContain(provisional.EnumerateArray(), t => t.GetProperty("ProposalKey").GetString() == oldKey);
                }
                Assert.Equal(provisional[0].GetProperty("ProposalKey").GetString(),
                    Assert.Single(provisional[3].GetProperty("DependencyProposalKeys").EnumerateArray()).GetString());
            }
            return new { text = JsonSerializer.Serialize(model.Answer(platform.Gabriel, request), JsonSerializerOptions.Web) };
        });
        await team.StartHostsAsync();
        await team.PlanAsync(reachedWait: () => platform.Db.CoreWorkTasks.Any(t => t.IsExecutable) ||
                live && team.BlockedCoordination != null,
            deliverSession: s => !s.Subject.Contains("estimate", StringComparison.OrdinalIgnoreCase), replayStory: !live);

        var executable = await platform.Db.CoreWorkTasks.Where(t => t.IsExecutable).ToListAsync();
        var approvedTasks = executable.Count == 0 ? [] : CurrentProposal().EnumerateArray().ToArray();
        var order = approvedTasks.Select(t => t.GetProperty("ProposalKey").GetString()).ToList();
        var published = executable.OrderBy(t => order.IndexOf(t.ProposalItemKey)).ToList();
        var stories = (await platform.Db.CoreWorkTasks.Where(t => t.Kind == CSweet.Domain.Core.WorkItemKind.Story)
            .ToListAsync()).ToDictionary(t => t.Id);
        foreach (var ticket in published)
        {
            var approved = Assert.Single(approvedTasks, t => t.GetProperty("ProposalKey").GetString() == ticket.ProposalItemKey);
            Assert.Equal(approved.GetProperty("Title").GetString(), ticket.Title);
            Assert.True(ticket.ParentWorkTaskId.HasValue && stories.ContainsKey(ticket.ParentWorkTaskId.Value));
            Assert.Equal(approved.GetProperty("ParentProposalKey").GetString(), stories[ticket.ParentWorkTaskId.Value].ProposalItemKey);
        }
        if (live)
        {
            await File.WriteAllTextAsync(Path.Combine(directory!.FullName, "outcome.json"),
                JsonSerializer.Serialize(new { model = victor!.Model, calls, retainedCalls, retainedTechnicalTrial, returnedTrial, resumeCall, revisionOrdinal, seedFile, admissions, team.BlockedCoordination,
                    published = published.Select(t => new { t.ProposalItemKey, t.Title }) }));
            Assert.True(published.Count > 0, team.BlockedCoordination ?? "No reviewed proposal reached publication.");
            Assert.Equal(lastProposal.EnumerateArray().Select(t => t.GetProperty("ProposalKey").GetString()), published.Select(t => t.ProposalItemKey));
            return;
        }
        if (splitRouting)
        {
            Assert.Equal(2, reviews);
            Assert.Equal(75, published.Count);
            var sources = seed.GetProperty("tasks").EnumerateArray().ToArray();
            var unchanged = published.Where(t => sources.Any(s => t.Title == s.GetProperty("title").GetString()))
                .ToDictionary(t => t.Title);
            Assert.Equal(70, unchanged.Count);
            foreach (var task in sources.Where(t => unchanged.ContainsKey(t.GetProperty("title").GetString()!)))
            {
                var row = unchanged[task.GetProperty("title").GetString()!];
                var spec = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(row.PlanningSpecificationJson!, JsonSerializerOptions.Web)!;
                var expected = task.GetProperty("earlierTaskIndexes").EnumerateArray().Select(i => sources[i.GetInt32()].GetProperty("title").GetString()!)
                    .Where(unchanged.ContainsKey).Select(title => unchanged[title].Id).Order();
                var preserved = spec.DependencyItemIds.Where(id => unchanged.Values.Any(t => t.Id == id)).Order();
                Assert.Equal(expected, preserved);
            }
            return;
        }
        if (sparseReview)
        {
            Assert.Equal(2, reviews);
            Assert.Equal(72, published.Count);
            Assert.Equal(lastProposal.EnumerateArray().Select(t => t.GetProperty("ProposalKey").GetString()), published.Select(t => t.ProposalItemKey));
            return;
        }
        if (largeIndex)
        {
            Assert.Equal(44, published.Count);
            var rules = team.StoryAnswer.Artifact!.Payload.GetProperty("progressivePlanning").GetProperty("taskConstraints");
            var catalog = rules.GetProperty("catalog").Deserialize<string[]>()!;
            foreach (var row in published)
            {
                var assigned = rules.GetProperty("byTask").GetProperty(row.ProposalItemKey!).Deserialize<int[]>()!;
                var spec = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(row.PlanningSpecificationJson!, JsonSerializerOptions.Web)!;
                Assert.All(assigned, i => Assert.Contains(catalog[i], spec.Constraints ?? []));
            }
            Assert.Equal(lastProposal.EnumerateArray().Select(t => t.GetProperty("ProposalKey").GetString()), published.Select(t => t.ProposalItemKey));
            Assert.All(published, task => Assert.Equal(team.StoryAnswer.SessionId, task.ProposalCoordinationSessionId));
            return;
        }
        if (retireInput)
        {
            Assert.Equal(2, reviews);
            Assert.Equal(6, published.Count);
            if (reassignSmoke)
            {
                Assert.Equal("game-engineer", lastProposal[5].GetProperty("AccountableRoleKey").GetString());
                Assert.DoesNotContain("separate QA sign-off", lastProposal[5].GetProperty("AcceptanceCriteria").GetRawText());
                Assert.DoesNotContain(lastProposal[5].GetProperty("AcceptanceCriteria").EnumerateArray(),
                    c => c.GetString() == seed.GetProperty("tasks")[5].GetProperty("description").GetString());
                var setupCheck = Assert.Single(lastProposal[0].GetProperty("AcceptanceCriteria").EnumerateArray(), c =>
                    c.GetString()!.Contains("entry point delivered by this ticket")).GetString()!;
                Assert.DoesNotContain(model.Stack.Engine, setupCheck);
                Assert.Equal(team.StoryAnswer.SessionId, published[5].ProposalCoordinationSessionId);
            }
            Assert.Single(regenerated);
            var lastDependencies = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(
                published[^1].PlanningSpecificationJson!, JsonSerializerOptions.Web)!.DependencyItemIds;
            if (reassignSmoke) Assert.Equal([published[0].Id], lastDependencies);
            else Assert.Empty(lastDependencies);
            Assert.Equal([published[0].Id], JsonSerializer.Deserialize<WorkItemPlanningSpecification>(published[1].PlanningSpecificationJson!, JsonSerializerOptions.Web)!.DependencyItemIds);
            return;
        }
        Assert.Equal(8, published.Count);
        if (inheritVerification)
            Assert.All(lastProposal.EnumerateArray().Take(3), t => {
                Assert.NotEmpty(t.GetProperty("InteractionCriteria").EnumerateArray());
                Assert.Equal("canvas", t.GetProperty("BrowserVerification").GetString());
            });
        Assert.Equal(2, admissions);
        Assert.Equal(omitConsumerOnFirstReview ? 2 : 1, reviews);
        Assert.True(model.Admissions > 0);
        Assert.All(published, t => Assert.Equal(team.StoryAnswer.SessionId, t.ProposalCoordinationSessionId));
        Assert.DoesNotContain(published, t => t.Title.Contains("Rendering Loop & Start Screen"));
        Assert.Equal(original.GetProperty("tasks").EnumerateArray().Skip(1).Select(t => t.GetProperty("title").GetString()),
            published.Skip(3).Select(t => t.Title));
        var specs = published.Select(t => JsonSerializer.Deserialize<WorkItemPlanningSpecification>(t.PlanningSpecificationJson!, JsonSerializerOptions.Web)!).ToArray();
        Assert.Empty(specs[0].DependencyItemIds);
        foreach (var index in new[] { 1, 2, 3 }) Assert.Equal([published[0].Id], specs[index].DependencyItemIds);
        // The collision task consumes both the paddle implementation and the web build setup.
        Assert.Equal(new[] { published[3].Id, published[0].Id }.Order(), specs[4].DependencyItemIds.Order());
        Assert.Equal(published.Take(5).Select(t => t.Id).Order(), specs[5].DependencyItemIds.Order());
        if (sharedCriterion)
        {
            Assert.Single(specs[5].AcceptanceCriteria, c => c == criteria[0]);
            var verifier = lastProposal[5];
            Assert.Contains(verifier.GetProperty("InteractionCriteria").EnumerateArray(), i =>
                verifier.GetProperty("AcceptanceCriteria")[i.GetInt32()].GetString() == criteria[0]);
        }
        foreach (var i in new[] { 0, 7, 16 })
        {
            Assert.Contains(specs[5].AcceptanceCriteria, c => c.Contains(criteria[i], StringComparison.Ordinal));
            Assert.DoesNotContain(specs.Take(3).SelectMany(s => s.AcceptanceCriteria), c => c.Contains(criteria[i], StringComparison.Ordinal));
        }
        var originalChecks = original.GetProperty("tasks")[0].GetProperty("additionalCriteria").Deserialize<string[]>()!;
        for (int i = 0; i < 3; i++)
            Assert.Contains(specs[new[] { 1, 2, 0 }[i]].AcceptanceCriteria, c => c.Contains(originalChecks[i], StringComparison.Ordinal));
        Assert.Contains(staticSetup ? "static shell" : "Canvas", published[0].Title);
        if (staticSetup)
        {
            Assert.Contains("Verify the static page marker from a clean checkout.", specs[0].AcceptanceCriteria);
            Assert.DoesNotContain(specs[0].AcceptanceCriteria, c => c.Contains("launch the entry point delivered by this ticket"));
            Assert.Contains(specs[0].Constraints!, c => c.Contains("Verify the setup ticket's stated outcome from a clean checkout."));
            Assert.DoesNotContain(lastProposal[0].GetProperty("CriterionBindings").EnumerateArray(), c =>
                c.GetProperty("ApprovedText").GetString()!.Contains("launch the entry point delivered by this ticket"));
        }
        Assert.Contains("start screen", published[1].Title);
        Assert.Contains("audio", published[2].Title);

        object VictorReply(JsonElement request)
        {
            var messages = request.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("text").GetString()!).ToArray();
            var phase = SystemInstruction(request);
            if (phase.StartsWith("Group the complete approved product commitments"))
                return new { epics = new[] { new { title = "Playable core", outcome = model.Pitch, acceptanceCriteria = new[] { model.Outcome },
                    sourceIndexes = new[] { 0 }, prerequisiteIndexes = Array.Empty<int>() } }, feasibilityFindings = Array.Empty<string>(),
                    technicalConstraints = fixture.GetProperty("technicalConstraints"), openFeasibilityDecisions = Array.Empty<string>() };
            if (phase.StartsWith("Split ONLY this approaching Epic"))
                // The inherited check records the stack decision. The executable checks are local to this Story.
                return new { runnableCriterionIndexes = Array.Empty<int>(), stories = new[] { new { title = fixture.GetProperty("story"), outcome = model.Pitch,
                    acceptanceCriteria = criteria, epicCriterionIndexes = new[] { 0 }, prerequisiteIndexes = Array.Empty<int>(), deliversRunnableBuild = true } } };
            if (phase.StartsWith("Plan the requested Story")) return seed;
            if (phase.StartsWith("Review the provisional task graph") || phase.StartsWith("Revise only the returned tickets"))
            {
                if (admissions == 0) return new { groups = Enumerable.Range(0, 6).Select(_ => Array.Empty<object>()) };
                Assert.StartsWith("Revise only the returned tickets", phase);
                if (reassignSmoke) return new { groups = new[] { new[] { new { title = "Record Chromium smoke observations",
                    test = "Capture the measured frame budget from the approved Canvas 2D workload.", browserVerification = "page",
                    observeInteraction = true, accountableRoleKey = "game-engineer", replacedAdditionalCriterionIndexes = new[] { 0 } } } } };
                if (retireInput) return new { groups = new[] { new[] { new { title = "Assess Canvas 2D frame budget",
                    test = "Report the frame budget from the approved Canvas 2D workload.", browserVerification = "none", observeInteraction = false } } } };
                return new { groups = new object[][] {
                    [staticSetup ? Part("Build a static shell", "Verify the static page marker from a clean checkout.") : Part("Boot a Canvas frame", "Launch the game and present the first frame."),
                     Part("Render the animated start screen", "Observe the animated title."),
                     Part("Initialize gesture-driven audio", "Observe the AudioContext on the first Enter gesture.")] } };
            }
            if (phase.StartsWith("Wire the reviewed outcomes"))
            {
                if (admissions == 0) return new { routes = Array.Empty<object>(), checkOwners = Array.Empty<int>() };
                reviews++;
                if (retireInput)
                {
                    var data = JsonDocument.Parse(messages[0]).RootElement;
                    Assert.Equal("roadmap-epic-1.story-1.task-6", data.GetProperty("leaves")[5].GetProperty("reviewedKey").GetString());
                    if (reviews > 1) Assert.Contains(messages, m => m.Contains("Only retire an existing direct input of a returned consumer"));
                    return new { routes = Array.Empty<object>(), checkOwners = data.GetProperty("checks").EnumerateArray().Select(_ => 5),
                        obsoleteInputs = new[] { new { consumerSource = reviews == 1 ? 1 : 5, inputSource = reviews == 1 ? 0 : 4, reason = "The selected stack is already approved." } } };
                }
                if (reviews == 2) Assert.Contains(messages, m => m.Contains("[3] <- [0,1,2]"));
                var checks = JsonDocument.Parse(messages[0]).RootElement.GetProperty("checks").EnumerateArray();
                int firstExtras = 0;
                var owners = checks.Select(c => {
                    int src = c.GetProperty("source").GetInt32();
                    if (src > 0) return src + 2;
                    string text = c.GetProperty("text").GetString()!;
                    int criterion = Array.IndexOf(criteria, text);
                    if (criterion == 17) return 0;
                    if (criterion >= 0) return 5;
                    return new[] { 1, 2, 0 }[firstExtras++];
                }).ToArray();
                var routes = new List<(int Consumer, int[] Inputs)> { (1, [0]), (2, [0]), (5, [1, 2]) };
                if (!omitConsumerOnFirstReview || reviews > 1) routes.Add((3, [0]));
                return new { routes = routes.Select(r => new { consumer = r.Consumer, inputs = r.Inputs }), checkOwners = owners };
            }
            if (phase.StartsWith("Return ONLY") && phase.Contains("Tasks on this page: "))
            {
                var page = JsonDocument.Parse(phase.Split("Tasks on this page: ")[^1]).RootElement;
                if (admissions > 0) foreach (var task in page.EnumerateArray()) regenerated.Add(task.GetProperty("proposalKey").GetString()!);
                return new { items = page.EnumerateArray().Select(t => new { proposalKey = t.GetProperty("proposalKey"),
                    description = $"Outcome: {t.GetProperty("title").GetString()}. Context: {t.GetProperty("description").GetString()} Pseudocode: consume the specified inputs, implement the scoped behavior, then record its result. Assumptions: Use the approved stack. Verification: Exercise each listed criterion against this deliverable." }) };
            }
            return model.Answer(platform.Victor, request);
        }
        static string SystemInstruction(JsonElement request) => request.GetProperty("messages").EnumerateArray().Last(m =>
            string.Equals(m.GetProperty("role").GetString(), "system", StringComparison.OrdinalIgnoreCase)).GetProperty("text").GetString()!;
        object Part(string title, string test) => new { title, test, browserVerification = inheritVerification ? "none" : "canvas", observeInteraction = !inheritVerification };
    }
}
