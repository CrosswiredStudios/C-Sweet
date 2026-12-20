extern alias Producer;

using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using GameProducer = Producer::CSweet.Agent.Producer.VideoGame;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public Task Victor_narrows_overlapping_setup_before_Gabriels_first_admission() => FirstSubmissionAsync(false);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("planned")]
    [InlineData("active")]
    [InlineData("empty")]
    [InlineData("different-provider")]
    public Task Selected_recipe_deliverable_reaches_one_published_ticket(string selection) =>
        FirstSubmissionAsync(false, recipe: selection);

    [NeonCascadeLiveFact, Trait("Category", "LiveModel")]
    public Task Live_recipe_deliverable_reaches_one_published_ticket() => FirstSubmissionAsync(true, recipe: "planned");

    [Fact, Trait("Category", "AgentHarness")]
    public Task Reopened_review_with_a_lost_session_link_publishes_the_original_return_once() =>
        FirstSubmissionAsync(false, lostReviewLink: true);

    [NeonCascadeLiveFact, Trait("Category", "LiveModel")]
    public Task Live_first_submission_reaches_Gabriel_without_a_return() => FirstSubmissionAsync(true);

    [NeonCascadeLiveFact, Trait("Category", "LiveModel")]
    public Task Live_split_browser_runner_remains_a_prerequisite_at_publication() => FirstSubmissionAsync(true, true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Open_revision_retires_duplicate_rebinds_evidence_and_publishes_once_after_restart() =>
        FirstSubmissionAsync(false, retireDuplicate: true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Focused_open_revision_can_retire_a_duplicate_outside_the_reviewed_page() =>
        FirstSubmissionAsync(false, retireDuplicate: true, focusedFirst: true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Review_of_a_retained_draft_delivers_the_exact_ticket_corrections_to_its_author() =>
        FirstSubmissionAsync(false, retireDuplicate: true, focusedFirst: true, retainBeforeReview: true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Returned_ticket_can_depend_on_a_later_sibling_without_changing_ticket_identity() =>
        FirstSubmissionAsync(false, retireDuplicate: true, focusedFirst: true, laterInput: true);

    [NeonCascadeLiveFact, Trait("Category", "LiveModel")]
    public Task Live_review_routes_the_later_prerequisite_into_the_published_ticket_graph() =>
        FirstSubmissionAsync(false, retireDuplicate: true, focusedFirst: true, laterInput: true, liveRouting: true);

    [NeonCascadeLiveFact, Trait("Category", "LiveModel")]
    public Task Live_Gabriel_retires_the_superseded_audio_ticket_in_an_open_revision() =>
        FirstSubmissionAsync(false, retireDuplicate: true, liveRetirement: true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Missing_verification_input_returns_only_the_consumer_then_publishes_its_dependency() =>
        FirstSubmissionAsync(false, focusedFirst: true, missingInput: true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Repeated_successful_returns_reopen_the_full_graph_then_stop_without_duplicate_dispatch() =>
        FirstSubmissionAsync(false, focusedFirst: true, repeat: true);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("source")]
    [InlineData("service")]
    [InlineData("unclear")]
    public Task Browser_preview_rechecks_retained_story_before_publication(string surface) =>
        FirstSubmissionAsync(false, retainBeforeReview: true, browserSurface: surface);

    [NeonCascadeLiveFact, Trait("Category", "LiveModel"), Trait("Category", "AgentHarness")]
    public async Task Live_browser_review_separates_local_build_from_service_behavior()
    {
        await FirstSubmissionAsync(false, browserSurface: "source", liveBrowser: true);
        await FirstSubmissionAsync(false, browserSurface: "service", liveBrowser: true);
    }

    private static async Task FirstSubmissionAsync(bool live, bool replayRunnerSplit = false, bool retireDuplicate = false, bool liveRetirement = false, bool focusedFirst = false, bool retainBeforeReview = false, bool laterInput = false, bool liveRouting = false, bool lostReviewLink = false, bool missingInput = false, bool repeat = false, string? browserSurface = null, bool liveBrowser = false, string? recipe = null)
    {
        string[] criteria = ["A clean checkout opens the static canvas shell in desktop Chromium.",
            "A user press produces one code-generated Web Audio tone.",
            "A controlled hit shows a flash by default; with reduced flash enabled the same hit produces no flash.",
            "The feasibility note records the shell, tone and reduced-flash observations together."];
        if (browserSurface != null)
            criteria[0] = browserSurface == "service"
                ? "Run npm run dev and verify hot reload and server response headers on that exact origin in Chromium."
                : "Clean-restore verification passes: from a fresh checkout on Node.js 20 LTS or newer, npm ci installs the pinned tooling from the committed package-lock.json, npm run typecheck (tsc --noEmit) passes, and the npm run build output serves via npm run preview in Chromium with zero external asset or network requests (all visuals code-generated).";
        var browserCalls = 0;
        var model = new FirstSprintModel(false) {
            Outcome = criteria[^1],
            Pitch = "Plan a bounded, framework-free Canvas 2D and Web Audio feasibility spike. " + string.Join(" ", criteria),
            Stack = new("Canvas 2D (framework-free)", "JavaScript (ES2022, ES modules)", [],
                "The spike needs no external dependencies.", "Open the static page in Chromium.", null)
        };
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        const string requirement = "The static shell includes a web app manifest with a nonempty name.";
        var expected = recipe is "planned" or "active";
        if (recipe != null) platform.SetRecipe(recipe, requirement);
        var team = new PlanningTeam(platform, model);
        if (repeat || browserSurface != null) team.AllowReturnBlock();
        const string prefix = "CSWEET_NEON_CHECKPOINT";
        var victor = live || liveRetirement || liveRouting ? await CheckpointModelEndpoint.OpenAsync(platform.Db, platform.Victor, platform.Organization, team.ProviderId, prefix) : null;
        var gabriel = live || liveRetirement || liveBrowser ? await CheckpointModelEndpoint.OpenAsync(platform.Db, platform.Gabriel, platform.Organization, team.ProviderId, prefix) : null;
        int inventories = 0, initialDrafts = 0, correctedRoutes = 0;
        var submissions = new HashSet<Guid>();
        string[] titles = ["Boot the static shell", "Activate the audio cue", "Show the default hit flash", "Suppress flash when requested", "Publish the feasibility note"];
        if (retireDuplicate) titles = [.. titles, "Play the press-triggered Web Audio cue"];
        const string extraAudioCheck = "Each press emits exactly one oscillator start event.";
        object Draft(int i, int[] inputs) => new {
            title = titles[i], description = i switch {
                0 => "Create the runnable shell and initialize the audio cue.",
                1 when retireDuplicate => "Earlier provisional Web Audio cue ticket. The later press-triggered Web Audio cue ticket covers this exact implementation and owns its oscillator evidence.",
                1 or 5 => criteria[1],
                2 => "Draw a visible flash on a controlled hit.",
                3 => "Implement only the reduced-flash preference. Consume the existing controlled-hit flash and suppress it when the preference is enabled.",
                _ => "Write and publish the feasibility note using the three observations."
            },
            accountableRoleKey = i == 4 ? "game-technical-director" : "game-engineer",
            workItemTypeKey = "video-game.task.v1", requiredSpecializationKeys = Array.Empty<string>(), preferredSpecializationKeys = Array.Empty<string>(),
            storyCriterionIndexes = i is 2 or 5 ? Array.Empty<int>() : new[] { i < 2 ? i : i - 1 },
            additionalCriteria = i == 5 ? new[] { extraAudioCheck } : i == 2 ? new[] { "A controlled hit draws a visible flash." } : Array.Empty<string>(),
            browserVerification = i is 2 or 3 ? "canvas" : "page",
            interactionCriteria = i is 1 or 2 or 3 ? new[] { 0 } : Array.Empty<int>(), earlierTaskIndexes = inputs,
            priorTaskIndexes = Array.Empty<int>(), planningCheckIndexes = expected && i == 0 ? new[] { 0 } : Array.Empty<int>(), technicalConstraintIndexes = Array.Empty<int>()
        };
        static string Reply(object value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
        var results = live || liveRetirement ? Environment.GetEnvironmentVariable(prefix + "_RESULTS") : null;
        using var recorded = replayRunnerSplit ? JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(
            AppContext.BaseDirectory, "Fixtures", "first-submission-runner-split.json"))) : null;
        int calls = 0;
        async Task<object> Generate(CheckpointModelEndpoint endpoint, string phase, JsonElement request, CancellationToken token)
        {
            var answer = await endpoint.GenerateTextAsync(request, token, TimeSpan.FromMinutes(10));
            if (results != null)
            {
                Directory.CreateDirectory(results);
                await File.WriteAllTextAsync(Path.Combine(results, $"{++calls:D2}-{phase}.json"), answer, token);
            }
            return new { text = answer };
        }
        team.SetModel(platform.Victor, victor?.Model ?? "scripted", async (request, token) => {
            var messages = request.GetProperty("messages").EnumerateArray().ToArray();
            var phase = messages.Last(m => m.GetProperty("role").GetString()!.Equals("system", StringComparison.OrdinalIgnoreCase))
                .GetProperty("text").GetString()!;
            object answer;
            if (phase.StartsWith("Group the complete approved product commitments"))
                answer = new { epics = new[] { new { title = "Runtime spike", outcome = model.Pitch, acceptanceCriteria = new[] { model.Outcome },
                    sourceIndexes = new[] { 0 }, prerequisiteIndexes = Array.Empty<int>() } }, feasibilityFindings = Array.Empty<string>(),
                    technicalConstraints = Array.Empty<string>(), openFeasibilityDecisions = Array.Empty<string>() };
            else if (phase.StartsWith("Split ONLY this approaching Epic"))
                answer = new { runnableCriterionIndexes = new[] { 0 }, stories = new[] { new { title = "Bounded runtime spike", outcome = model.Pitch, acceptanceCriteria = criteria,
                    epicCriterionIndexes = new[] { 0 }, prerequisiteIndexes = Array.Empty<int>(), deliversRunnableBuild = true } } };
            else if (phase.StartsWith("Plan the requested Story"))
            {
                initialDrafts++;
                Assert.Equal(expected, messages.Any(m => m.GetProperty("text").GetString()!.Contains(requirement)));
                Assert.DoesNotContain(messages, m => m.GetProperty("text").GetString()!.Contains("fixture-only-check"));
                if (recorded != null) return new { text = recorded.RootElement.GetProperty("draft").GetRawText() };
                if (live) return await Generate(victor!, "draft", request, token);
                var tasks = new List<object> { Draft(0, []), Draft(1, [0]), Draft(2, [0]), Draft(3, [2]), Draft(4, missingInput ? [0, 3] : [0, 1, 3]) };
                if (retireDuplicate) tasks.Add(Draft(5, []));
                answer = new { tasks, setupTaskIndex = 0 };
            }
            else if (phase.StartsWith("Review the provisional task graph"))
            {
                inventories++;
                if (recorded != null) return new { text = recorded.RootElement.GetProperty("review").GetRawText() };
                if (live) return await Generate(victor!, "review", request, token);
                object Part(string title) => new { title, overlappingSourceIndex = 1, test = criteria[0], browserVerification = "page", observeInteraction = false };
                object[][] groups = [[Part(inventories == 1 ? titles[1] : titles[0])], [], [], [], []];
                if (inventories == 2) Assert.Contains(messages, m => m.GetProperty("text").GetString()!.Contains("two tickets titled 'Activate the audio cue'"));
                if (retireDuplicate) groups = [.. groups, []];
                answer = new { groups };
            }
            else if ((liveRetirement || live && recipe != null) && phase.StartsWith("Revise only the returned tickets"))
                return await Generate(victor!, "targeted", request, token);
            else if (focusedFirst && phase.StartsWith("Revise only the returned tickets"))
            {
                if (missingInput) Assert.Contains(messages, m => m.GetProperty("text").GetString()!.Contains(
                    "Reconcile missing inputs from roadmap-epic-1.story-1.task-2", StringComparison.Ordinal));
                answer = new { groups = new[] { new[] { new { title = titles[4], test = criteria[3], browserVerification = "page", observeInteraction = false } } } };
            }
            else if (phase.StartsWith("Wire the reviewed outcomes"))
            {
                if (live || liveRetirement && submissions.Count > 0 || liveRouting && submissions.Count == 1)
                    return await Generate(victor!, "wiring", request, token);
                var ledger = JsonDocument.Parse(messages[0].GetProperty("text").GetString()!).RootElement;
                if (focusedFirst && (submissions.Count == 1 || repeat && submissions.Count > 0))
                {
                    var routes = new[] { new { consumer = 4, inputs = laterInput ? new[] { 0, 1, 3, 5 } : new[] { 0, 1, 3 } } };
                    if (laterInput && correctedRoutes++ == 0) routes = [.. routes, new { consumer = 5, inputs = new[] { 4 } }];
                    return new { text = Reply(new { routes, checkOwners = ledger.GetProperty("checks").EnumerateArray().Select(_ => 4) }) };
                }
                if (!retireDuplicate) Assert.Equal(criteria[1], ledger.GetProperty("leaves")[1].GetProperty("consumerScope").GetString());
                Assert.True(ledger.GetProperty("leaves")[1].GetProperty("needsBrowserScenario").GetBoolean());
                answer = new { routes = new[] { 1, 2, 4 }.Select(i => new { consumer = i, inputs = new[] { 0 } }),
                    checkOwners = ledger.GetProperty("checks").EnumerateArray().Select(_ => 0) };
            }
            else if (phase.StartsWith("Return ONLY") && phase.Contains("Tasks on this page: "))
            {
                if (live || liveRetirement && submissions.Count > 0) return await Generate(victor!, "briefs", request, token);
                var page = JsonDocument.Parse(phase.Split("Tasks on this page: ")[^1]).RootElement;
                var beforePage = phase.Split("Direct prerequisite and parent ledger:")[0];
                Assert.Contains("Other tickets in these Stories", beforePage);
                var onPage = page.EnumerateArray().Select(t => t.GetProperty("title").GetString()).ToHashSet();
                foreach (var sibling in titles.Where(t => !onPage.Contains(t) && !(retireDuplicate && submissions.Count >= (focusedFirst ? 2 : 1) && t == titles[1]))) Assert.Contains(sibling, beforePage);
                answer = new { items = page.EnumerateArray().Select(item => new { proposalKey = item.GetProperty("proposalKey"),
                    description = "Outcome: " + item.GetProperty("title").GetString() + ".\nContext: Use the spike workspace.\nPseudocode: " +
                        item.GetProperty("description").GetString() + "\nAssumptions: Recheck the named inputs.\nVerification: " +
                        item.GetProperty("acceptanceCriteria")[0].GetString() }) };
            }
            else answer = model.Answer(platform.Victor, request);
            return new { text = Reply(answer) };
        });
        team.SetModel(platform.Gabriel, gabriel?.Model ?? "scripted", async (request, token) => {
            var input = JsonDocument.Parse(request.GetProperty("messages")[1].GetProperty("text").GetString()!).RootElement;
            if (input.TryGetProperty("verificationGap", out var gap))
            {
                Assert.Contains("browser origin", gap.GetString());
                Assert.Contains(criteria[0], input.GetProperty("acceptanceCriteria").EnumerateArray().Select(c => c.GetString()));
                browserCalls++;
                return liveBrowser ? await Generate(gabriel!, "browser", request, token) : new { text = Reply(new { surface = browserSurface }) };
            }
            if (input.TryGetProperty("work", out var work) && input.TryGetProperty("capacityDirection", out _))
            {
                // The Producer may own the note. His next card estimates it during the same SDK drain as publication.
                Assert.True(await platform.Db.CoreWorkTasks.AnyAsync(t => t.BoardId == platform.Board && t.IsExecutable, token));
                return new { text = Reply(new { estimates = work.EnumerateArray().Select(_ =>
                    new { points = 1, confidence = "high", rationale = "The evidence inputs are assigned." }),
                    assumptions = Array.Empty<string>(), blockers = Array.Empty<string>() }) };
            }
            if (input.TryGetProperty("provisional", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
            {
                submissions.Add(team.StoryAnswer.SessionId);
                if (expected)
                    Assert.Contains("[Selected build recipe sample for web] " + requirement, tasks.GetRawText());
                if (gabriel != null && !liveBrowser && (!liveRetirement || submissions.Count == 1)) return await Generate(gabriel, "admission", request, token);
                if (repeat)
                {
                    var count = input.GetProperty("previousReturns").GetArrayLength();
                    Assert.Equal(submissions.Count - 1, count);
                    if (count >= 2) Assert.Equal(5, tasks.GetArrayLength());
                    var review = System.Text.Json.Nodes.JsonNode.Parse(Reply(model.Answer(platform.Gabriel, request)))!;
                    var index = tasks.EnumerateArray().ToList().FindIndex(t => t.GetProperty("Title").GetString() == titles[4]);
                    review["keepDraft"] = false;
                    review["actions"]![0]!["kind"] = "refine";
                    review["draftRevisionReason"] = "Clarify the combined observations.";
                    review["corrections"] = JsonSerializer.SerializeToNode(new[] { new { ticketIndex = index, reason = "Clarify the combined observations." } });
                    return new { text = review.ToJsonString() };
                }
                if (missingInput)
                {
                    var review = System.Text.Json.Nodes.JsonNode.Parse(Reply(model.Answer(platform.Gabriel, request)))!;
                    Assert.Equal(titles[1], input.GetProperty("inputCatalog")[1].GetProperty("Title").GetString());
                    review["requiredInputs"] = JsonSerializer.SerializeToNode(tasks.EnumerateArray()
                        .Select(t => t.GetProperty("Title").GetString() == titles[4] ? new[] { 1 } : Array.Empty<int>()));
                    return new { text = review.ToJsonString() };
                }
                if (retireDuplicate && submissions.Count <= (focusedFirst ? 2 : 1))
                {
                    var review = System.Text.Json.Nodes.JsonNode.Parse(Reply(model.Answer(platform.Gabriel, request)))!;
                    review["keepDraft"] = false;
                    review["disposition"] = "refine";
                    review["nextCandidate"] = null;
                    review["draftRevisionReason"] = "Both audio tickets deliver the same press tone. Keep the ticket with the oscillator check.";
                    review["actions"]![0]!["kind"] = "refine";
                    if (focusedFirst && submissions.Count == 1)
                    {
                        review["draftRevisionReason"] = "Specify the combined observations on the final feasibility note.";
                        review["corrections"] = JsonSerializer.SerializeToNode(new[] { new { ticketIndex = 4, reason = laterInput
                            ? "Add roadmap-epic-1.story-1.task-6 as a direct prerequisite of the note. Its observed oscillator output is required alongside the existing observations."
                            : "Record the combined observations." } });
                        return new { text = review.ToJsonString() };
                    }
                    if (focusedFirst)
                    {
                        Assert.True(tasks.GetArrayLength() < 6);
                        Assert.Equal(6, input.GetProperty("revisionCoverage").GetProperty("allTickets").GetArrayLength());
                    }
                    var survivorIndex = 5;
                    if (laterInput)
                    {
                        var items = team.StoryAnswer.Artifact!.Payload.GetProperty("DeliveryItems").EnumerateArray().ToList();
                        var note = items.Single(i => i.GetProperty("ProposalKey").GetString() == "roadmap-epic-1.story-1.task-5");
                        Assert.Contains("roadmap-epic-1.story-1.task-6", note.GetProperty("DependencyProposalKeys").EnumerateArray().Select(k => k.GetString()));
                        var catalog = input.GetProperty("revisionCoverage").GetProperty("allTickets").EnumerateArray();
                        survivorIndex = catalog.Single(t => t.GetProperty("ProposalKey").GetString() == "roadmap-epic-1.story-1.task-6")
                            .GetProperty("index").GetInt32();
                    }
                    review["retireDuplicates"] = JsonSerializer.SerializeToNode(new[] { new { duplicateIndex = 1, survivorIndex } });
                    return new { text = review.ToJsonString() };
                }
                if (retireDuplicate)
                {
                    Assert.Equal(5, input.GetProperty("revisionCoverage").GetProperty("completeTicketCount").GetInt32());
                    if (!liveRetirement) Assert.DoesNotContain(tasks.EnumerateArray(), t => t.GetProperty("Title").GetString() == titles[1]);
                    return new { text = Reply(model.Answer(platform.Gabriel, request)) };
                }
                Assert.Equal(titles, tasks.EnumerateArray().Select(t => t.GetProperty("Title").GetString()));
                Assert.DoesNotContain("initialize the audio cue", tasks[0].GetProperty("Description").GetString());
            }
            return new { text = Reply(model.Answer(platform.Gabriel, request)) };
        });
        string? revision = null;
        string audioKey = "roadmap-epic-1.story-1.task-6", duplicateKey = "roadmap-epic-1.story-1.task-2";
        await team.StartHostsAsync();
        Guid? originalReturn = null;
        if (retainBeforeReview || lostReviewLink)
        {
            await team.PlanAsync(reachedWait: () => team.HasStoryAnswer);
            originalReturn = team.StoryAnswer.SessionId;
            await team.RestoreReturnedDraftForSelectionAsync(lostReviewLink);
            await team.StartHostsAsync();
        }
        await team.PlanAsync(reachedWait: () => platform.Db.CoreWorkTasks.Any(t => t.IsExecutable) || revision != null || team.BlockedCoordination != null || team.PlanningBlock != null,
            deliverSession: s => {
                if (s.Subject.Contains("estimate", StringComparison.OrdinalIgnoreCase)) return false;
                if (s.Target == platform.Victor && s.Turns[0].Artifact?.Payload is { } payload &&
                    payload.TryGetProperty("progressivePlanning", out var scope) &&
                    scope.TryGetProperty("previousDraft", out var previous) && previous.ValueKind == JsonValueKind.String)
                {
                    if (repeat || live && recipe != null) return true;
                    if (missingInput)
                    {
                        Assert.Equal(team.StoryAnswer.SessionId, previous.GetGuid());
                        var correction = Assert.Single(scope.GetProperty("ticketCorrections").EnumerateObject());
                        Assert.Equal("roadmap-epic-1.story-1.task-5", correction.Name);
                        // The envelope pins the review document. Its content is read by the receiving agent.
                        Assert.Equal(1, submissions.Count);
                        return true;
                    }
                    if (retireDuplicate)
                    {
                        if (focusedFirst && submissions.Count == 1)
                        {
                            Assert.Equal(team.StoryAnswer.SessionId, previous.GetGuid());
                            Assert.Equal(FreshTeamSprintPlatform.Digest(team.StoryAnswer.Artifact!.Payload.GetRawText()),
                                scope.GetProperty("previousDigest").GetString());
                            Assert.True(scope.GetProperty("ticketCorrections").TryGetProperty("roadmap-epic-1.story-1.task-5", out _));
                            return true;
                        }
                        var pair = Assert.Single(scope.GetProperty("retiredTickets").EnumerateObject());
                        if (liveRetirement && pair.Name == audioKey)
                            (duplicateKey, audioKey) = (audioKey, duplicateKey);
                        Assert.Equal(duplicateKey, pair.Name);
                        Assert.Equal(audioKey, pair.Value.GetString());
                        return true;
                    }
                    revision = s.Turns[0].Content;
                    return false;
                }
                return true;
            }, replayStory: !live);
        var published = await platform.Db.CoreWorkTasks.Where(t => t.BoardId == platform.Board && t.IsExecutable).ToListAsync();
        if (browserSurface != null)
        {
            Assert.Equal(1, browserCalls);
            if (browserSurface != "source")
            {
                Assert.Empty(published);
                Assert.Contains(browserSurface == "service" ? "isolated service runner" : "must clarify", team.PlanningBlock);
            }
            else
            {
                var shell = Assert.Single(published, t => t.Title == titles[0]);
                var planning = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(shell.PlanningSpecificationJson!, JsonSerializerOptions.Web)!;
                Assert.Empty(WorkItemVerifications.ValidatePlanning(planning));
                Assert.Equal(["source"], WorkItemVerifications.BrowserSmoke(planning)!.RequiredSurfaces);
            }
            await team.ReplayBrowserPlanningAsync();
            Assert.Equal(1, browserCalls);
            var ids = await platform.Db.CoreWorkTasks.Where(t => t.BoardId == platform.Board && t.IsExecutable).Select(t => t.Id).ToListAsync();
            Assert.Equal(published.Select(t => t.Id).Order(), ids.Order());
            if (browserSurface != "source") return;
        }
        if (repeat)
        {
            Assert.Contains("must reconcile", team.PlanningBlock);
            Assert.InRange(submissions.Count, 3, 6);
            Assert.Equal(1 + submissions.Count, team.CoordinationSessionsTo(platform.Victor));
            Assert.Empty(published);
            return;
        }
        Assert.Null(revision);
        if (laterInput && !liveRouting) Assert.Equal(2, correctedRoutes);
        Assert.True(published.Count > 0, team.BlockedCoordination ?? "No tickets published on the first submission.");
        if (recipe != null)
        {
            if (!live)
            {
                var owner = published.Single(t => t.Title == titles[0]);
                Assert.Equal(owner.ProposalItemKey, team.StoryAnswer.Artifact!.Payload
                    .GetProperty("progressivePlanning").GetProperty("repositorySetupTaskKey").GetString());
            }
            var acceptance = published.SelectMany(task => JsonSerializer.Deserialize<WorkItemPlanningSpecification>(
                task.PlanningSpecificationJson!, JsonSerializerOptions.Web)!.AcceptanceCriteria).ToList();
            Assert.Equal(expected ? 1 : 0, acceptance.Count(check => check.Contains(requirement, StringComparison.Ordinal)));
            if (expected) Assert.Contains("[Selected build recipe sample for web] " + requirement, acceptance);
            Assert.DoesNotContain("fixture-only-check", acceptance);
            Assert.DoesNotContain("Unselected recipe requirement", acceptance);
        }
        if (live && recipe != null) Assert.InRange(submissions.Count, 1, 6);
        else Assert.Equal(missingInput ? 2 : focusedFirst ? 3 : retireDuplicate ? 2 : 1, submissions.Count);
        if (!live)
        {
            Assert.Equal(1, initialDrafts);
            Assert.Equal(2, inventories);
            Assert.Equal(5, published.Count);
            var specs = published.ToDictionary(task => task.Title, task =>
                JsonSerializer.Deserialize<WorkItemPlanningSpecification>(task.PlanningSpecificationJson!, JsonSerializerOptions.Web)!);
            var audioOwner = retireDuplicate ? published.Single(t => t.ProposalItemKey == audioKey).Title : titles[1];
            if (retireDuplicate)
            {
                Assert.DoesNotContain(published, t => t.ProposalItemKey == duplicateKey);
                Assert.Equal(audioKey, published.Single(t => t.Title == audioOwner).ProposalItemKey);
                Assert.Contains(extraAudioCheck, specs[audioOwner].AcceptanceCriteria);
                Assert.Equal(published.Single(t => t.Title == titles[0]).Id, Assert.Single(specs[audioOwner].DependencyItemIds));
            }
            var flashOverride = published.Single(t => t.ProposalItemKey == "roadmap-epic-1.story-1.task-4").Title;
            var criterionOwners = new[] { titles[0], audioOwner, flashOverride, titles[4] };
            for (int i = 0; i < criteria.Length; i++) Assert.Contains(criteria[i], specs[criterionOwners[i]].AcceptanceCriteria);
            Assert.DoesNotContain(criteria[1], specs[titles[0]].AcceptanceCriteria);
            var ids = published.ToDictionary(task => task.Title, task => task.Id);
            // The canvas consumer needs both its controlled hit and the declared repository setup.
            Assert.Equal(new[] { ids[titles[0]], ids[titles[2]] }.Order(), specs[flashOverride].DependencyItemIds.Order());
            Assert.True(new[] { ids[titles[0]], ids[audioOwner], ids[flashOverride] }.ToHashSet()
                .SetEquals(specs[titles[4]].DependencyItemIds));
        }
        if (recorded != null)
        {
            var byKey = published.ToDictionary(t => t.ProposalItemKey!);
            var runner = byKey["roadmap-epic-1.story-1.task-2"];
            var dependent = new HashSet<Guid> { runner.Id };
            foreach (var i in Enumerable.Range(3, 3))
            {
                var feature = byKey[$"roadmap-epic-1.story-1.task-{i}"];
                var spec = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(feature.PlanningSpecificationJson!, JsonSerializerOptions.Web)!;
                Assert.True(spec.DependencyItemIds.Any(dependent.Contains), $"{feature.Title} needs the shared scenario runner.");
                dependent.Add(feature.Id);
            }
        }
        Assert.All(published, task => Assert.Equal(team.StoryAnswer.SessionId, task.ProposalCoordinationSessionId));
        if (lostReviewLink)
        {
            Assert.Equal(originalReturn, team.StoryAnswer.SessionId);
            Assert.Equal(1, team.ReturnedRetryLookups);
            var ids = published.Select(t => t.Id).ToHashSet();
            await team.DeliverPlanningRecheckAsync();
            Assert.True(ids.SetEquals(await platform.Db.CoreWorkTasks.Where(t => t.BoardId == platform.Board && t.IsExecutable)
                .Select(t => t.Id).ToListAsync()));
        }
    }

    internal sealed partial class PlanningTeam
    {
        public void AllowReturnBlock() => queue.AllowBlock = true;
        public async Task ReplayBrowserPlanningAsync()
        {
            var original = LastPlanningDelivery;
            await StartHostsAsync();
            var replay = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(PersonalTodoEvents.Available, original.Wake, original.Id);
            Assert.True(replay.Succeeded, replay.Error);
        }
        public int ReturnedRetryLookups { get; private set; }

        public async Task RestoreReturnedDraftForSelectionAsync(bool lostReviewLink = false)
        {
            var api = platforms[platform.Gabriel.OrganizationUserId].CreateContext().Platform;
            var state = (await api.ReadOperatingStateAsync<GameProducer.ProducerOperatingState>("video-game/producer/portfolio"))!;
            var cycle = state.Payload.PlanningCycles[platform.Project];
            var progress = cycle.Progressive!;
            var story = progress.PendingStoryKey!;
            var retained = progress with {
                DraftSessionId = StoryAnswer.SessionId, DraftStoryKey = story,
                DraftDirection = progress.DirectionsDigest, DraftBasis = progress.AcceptedBases[story],
                RefinementSessionId = progress.LastPublishedSessionId, PendingStoryKey = null, AdmissionReviewBasis = null
            };
            if (lostReviewLink)
            {
                var (key, session) = sessions.Single(pair => pair.Value.Id == StoryAnswer.SessionId);
                var answer = session.Turns.Last();
                sessions[key] = session with { Turns = [session.Turns[0],
                    new(Guid.NewGuid(), 1, session.Target.OrganizationUserId, "Blocked", "The prior draft could not be validated.", answer.CreatedAt, null),
                    answer with { Ordinal = 2 }] };
                platforms[platform.Gabriel.OrganizationUserId].RegisterCapability<ListAgentCoordinationRequest, AgentCoordinationSessions>(
                    CommunicationCapabilities.CoordinationList, (query, _) => {
                        Assert.Equal(platform.Board, query.BoardContributions!.BoardId);
                        ReturnedRetryLookups++;
                        return Task.FromResult(new AgentCoordinationSessions([]) { Contributions = new([session.Id], null) });
                    });
                retained = retained with { DraftSessionId = null, DraftStoryKey = null, DraftDirection = null, DraftBasis = null };
            }
            var cycles = new Dictionary<Guid, GameProducer.ProducerPlanningCycleState>(state.Payload.PlanningCycles) {
                [platform.Project] = cycle with { Progressive = retained }
            };
            await api.WriteOperatingStateAsync(new(state.StateKey, state.SchemaId, state.SchemaVersion, state.Status, state.SourceRevisions,
                state.ConditionCodes, state.DecisionFingerprint, state.OpenCommitmentCorrelations, state.AttentionReviewId,
                JsonSerializer.SerializeToElement(state.Payload with { PlanningCycles = cycles }, JsonSerializerOptions.Web), state.Revision, "retain-returned-draft"));
        }
    }
}
