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
    public Task Upgrade_reassesses_the_original_return_without_reversing_the_reader_edge() => ReplayReaderAsync(false);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Failed_legacy_correction_reopens_its_pinned_parent_instead_of_resending() => ReplayReaderAsync(false, true);

    [NeonCascadeLiveFact, Trait("Category", "LiveModel"), Trait("Category", "AgentHarness")]
    public Task Live_Prism_Breaker_distinguishes_the_downstream_reader_from_an_input() => ReplayReaderAsync(true);

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Upgrade_resumes_the_existing_commitment_and_leases_once_after_redelivery()
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync(reachedWait: () => team.HasStoryAnswer);
        var original = team.StoryAnswer.SessionId;
        await team.RecoverPendingReviewAsync();
        await team.PlanAsync();
        await team.RestartAndRedeliverAsync();
        var sprint = Assert.Single(await platform.Db.WorkSprints.ToListAsync());
        var ticket = Assert.Single(await platform.Db.CoreWorkTasks.Where(t => t.IsExecutable).ToListAsync());
        Assert.Equal(original, ticket.ProposalCoordinationSessionId);
        Assert.Equal(sprint.Id, ticket.SprintId);
        var lease = await platform.ClaimAsync(platform.Engineer);
        Assert.NotNull(lease);
        Assert.Equal(ticket.Id, lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.ItemId);
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
        Assert.Equal(1, model.Admissions);
    }

    private sealed record ReaderBrief(string Title, string Description, string[] Criteria);

    private async Task ReplayReaderAsync(bool live, bool failedCorrection = false)
    {
        var briefs = JsonSerializer.Deserialize<ReaderBrief[]>(await File.ReadAllTextAsync(Path.Combine(
            AppContext.BaseDirectory, "Fixtures", "prism-breaker-downstream-reader.json")), JsonSerializerOptions.Web)!;
        var story = briefs[0];
        var model = new FirstSprintModel(false) {
            Pitch = story.Description + " Pin the development toolchain and record its dependency licenses.",
            Outcome = story.Description, StoryCriteria = story.Criteria, EpicTitle = story.Title,
            RunnableCriterionIndexes = [], // The inherited check requires a versioned document.
            Stack = new("Framework-free Canvas 2D", "TypeScript", [], "Use browser-native APIs.", "Restore with npm ci.", null)
        };
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        const string prefix = "CSWEET_NEON_CHECKPOINT";
        var endpoint = live ? await CheckpointModelEndpoint.OpenAsync(platform.Db, platform.Gabriel, platform.Organization, team.ProviderId, prefix) : null;
        team.SetModel(platform.Victor, "scripted", (request, _) => {
            var messages = request.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("text").GetString()!).ToArray();
            object response;
            if (messages.Any(m => m.StartsWith("Plan the requested Story")))
                response = new { setupTaskIndex = 0, tasks = briefs.Skip(1).Select((b, i) => new {
                    b.Title, description = b.Title, workItemTypeKey = "video-game.task.v1",
                    accountableRoleKey = i == 0 ? "game-engineer" : "game-technical-director",
                    requiredSpecializationKeys = Array.Empty<string>(), preferredSpecializationKeys = Array.Empty<string>(),
                    storyCriterionIndexes = i == 0 ? Array.Empty<int>() : Enumerable.Range(0, story.Criteria.Length + 1).ToArray(),
                    additionalCriteria = b.Criteria.Except(story.Criteria), browserVerification = "none",
                    interactionCriteria = Array.Empty<int>(), earlierTaskIndexes = i == 0 ? Array.Empty<int>() : new[] { 0 },
                    priorTaskIndexes = Array.Empty<int>(), planningCheckIndexes = Array.Empty<int>() }) };
            else if (messages.Any(m => m.StartsWith("Return ONLY") && m.Contains("Tasks on this page: ")))
                response = new { items = briefs.Skip(1).Select((b, i) => new {
                    proposalKey = $"roadmap-epic-1.story-1.task-{i+1}", b.Description }) };
            else response = model.Answer(platform.Victor, request);
            return Task.FromResult<object>(new { text = JsonSerializer.Serialize(response, JsonSerializerOptions.Web) });
        });
        var reviews = 0;
        team.SetModel(platform.Gabriel, endpoint?.Model ?? "scripted", async (request, token) => {
            var data = JsonDocument.Parse(request.GetProperty("messages")[1].GetProperty("text").GetString()!).RootElement;
            if (data.TryGetProperty("provisional", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
            {
                reviews++;
                Assert.Contains("is read by roadmap-epic-1.story-1.task-2", tasks[0].GetProperty("Description").GetString());
                if (endpoint != null)
                {
                    var answer = await endpoint.GenerateTextAsync(request, token, TimeSpan.FromMinutes(5));
                    using var result = JsonDocument.Parse(answer);
                    if (result.RootElement.TryGetProperty("requiredInputs", out var rows))
                        output.WriteLine($"Model input selections: {rows.GetRawText()}");
                    return new { text = answer };
                }
                var review = JsonSerializer.SerializeToNode(model.Answer(platform.Gabriel, request), JsonSerializerOptions.Web)!;
                review["requiredInputs"] = JsonSerializer.SerializeToNode(new int[][] { [], [0] });
                return new { text = review.ToJsonString() };
            }
            return new { text = JsonSerializer.Serialize(model.Answer(platform.Gabriel, request), JsonSerializerOptions.Web) };
        });
        await team.StartHostsAsync();
        await team.PlanAsync(reachedWait: () => team.HasStoryAnswer);
        var original = team.StoryAnswer.SessionId;
        if (failedCorrection) await team.RetainFailedCorrectionAsync();
        else if (!live) await team.RecoverPendingReviewAsync();
        string? revision = null;
        await team.PlanAsync(reachedWait: () => revision != null || platform.Db.CoreWorkTasks.Any(t => t.IsExecutable),
            deliverSession: s => {
                if (s.Target == platform.Victor && s.Subject.StartsWith("Refine next increment"))
                    revision = s.Turns[0].Artifact!.Payload.GetRawText();
                return false;
            });
        Assert.True(reviews > 0);
        if (revision != null && live)
        {
            // The captured briefs also bundle separate outcomes. Allow a genuine scope correction.
            var review = await team.LatestReviewTextAsync();
            output.WriteLine(review[..Math.Min(review.Length, 720)]);
            Assert.DoesNotContain("Reconcile missing inputs from roadmap-epic-1.story-1.task-2", review);
            Assert.Contains("ticketCorrections", revision);
            return;
        }
        Assert.Null(revision);
        output.WriteLine("Published the original two tickets.");
        var published = await platform.Db.CoreWorkTasks.Where(t => t.BoardId == platform.Board && t.IsExecutable).ToListAsync();
        Assert.Equal(2, published.Count);
        Assert.All(published, task => Assert.Equal(original, task.ProposalCoordinationSessionId));
        var first = published.Single(t => t.Title == briefs[1].Title);
        var second = published.Single(t => t.Title == briefs[2].Title);
        Assert.Empty(JsonSerializer.Deserialize<WorkItemPlanningSpecification>(first.PlanningSpecificationJson!, JsonSerializerOptions.Web)!.DependencyItemIds);
        Assert.Equal(first.Id, Assert.Single(JsonSerializer.Deserialize<WorkItemPlanningSpecification>(second.PlanningSpecificationJson!, JsonSerializerOptions.Web)!.DependencyItemIds));
        Assert.Equal(1, reviews);
    }

    internal sealed partial class PlanningTeam
    {
        public async Task<string> LatestReviewTextAsync()
        {
            var request = sessions.Values.Last(s => s.Target == platform.Victor);
            var pin = request.Turns[0].Artifact!.Payload.GetProperty("storyReview").Deserialize<CollaborationDocumentReference>(JsonSerializerOptions.Web)!;
            var doc = await platforms[platform.Gabriel.OrganizationUserId].CreateContext().Platform.Artifacts.GetAsync(pin.DocumentId);
            return doc.Revisions.Single(r => r.Id == pin.RevisionId).Content;
        }

        public async Task RetainFailedCorrectionAsync()
        {
            var api = platforms[platform.Gabriel.OrganizationUserId].CreateContext().Platform;
            var state = (await api.ReadOperatingStateAsync<GameProducer.ProducerOperatingState>("video-game/producer/portfolio"))!;
            var cycle = state.Payload.PlanningCycles[platform.Project];
            var progress = cycle.Progressive!;
            var story = progress.PendingStoryKey!;
            var parent = sessions.Values.Single(s => s.Id == StoryAnswer.SessionId);
            var turn = parent.Turns[0];
            var input = turn.Artifact!;
            var payload = System.Text.Json.Nodes.JsonNode.Parse(input.Payload.GetRawText())!;
            payload["refinementContract"] = "scoped-planning-recovery.v17";
            var request = payload["progressivePlanning"]!;
            request["previousDraft"] = parent.Id;
            request["previousDigest"] = parent.Turns.Last().Artifact!.Digest;
            request["ticketCorrections"] = new System.Text.Json.Nodes.JsonObject { [story + ".task-1"] = "" };
            string basis = FreshTeamSprintPlatform.Digest("old correction");
            request["draftBasis"] = basis;
            request["acceptedBases"]![story] = basis;
            var failed = parent with { Id = Guid.NewGuid(), Status = "Blocked",
                Turns = [turn with { Artifact = input with { Payload = JsonSerializer.SerializeToElement(payload) } }] };
            sessions.Add("legacy-correction", failed);
            var retained = progress with { ReviewPolicy = null, RefinementSessionId = null, PendingStoryKey = null,
                FailedStorySessionId = failed.Id, StoryRetries = 1, AcceptedBases = new Dictionary<string,string> { [story] = basis } };
            var cycles = new Dictionary<Guid, GameProducer.ProducerPlanningCycleState>(state.Payload.PlanningCycles) {
                [platform.Project] = cycle with { Progressive = retained }
            };
            await api.WriteOperatingStateAsync(new(state.StateKey, state.SchemaId, state.SchemaVersion, state.Status, state.SourceRevisions,
                state.ConditionCodes, state.DecisionFingerprint, state.OpenCommitmentCorrelations, state.AttentionReviewId,
                JsonSerializer.SerializeToElement(state.Payload with { PlanningCycles = cycles }, JsonSerializerOptions.Web), state.Revision, "failed-correction"));
            await StartHostsAsync();
        }

        public async Task RecoverPendingReviewAsync()
        {
            var runtime = platforms[platform.Gabriel.OrganizationUserId];
            var api = runtime.CreateContext().Platform;
            var state = (await api.ReadOperatingStateAsync<GameProducer.ProducerOperatingState>("video-game/producer/portfolio"))!;
            var cycle = state.Payload.PlanningCycles[platform.Project];
            var cycles = new Dictionary<Guid, GameProducer.ProducerPlanningCycleState>(state.Payload.PlanningCycles) {
                [platform.Project] = cycle with { Progressive = cycle.Progressive! with { ReviewPolicy = null } }
            };
            await api.WriteOperatingStateAsync(new(state.StateKey, state.SchemaId, state.SchemaVersion, state.Status, state.SourceRevisions,
                state.ConditionCodes, state.DecisionFingerprint, state.OpenCommitmentCorrelations, state.AttentionReviewId,
                JsonSerializer.SerializeToElement(state.Payload with { PlanningCycles = cycles }, JsonSerializerOptions.Web), state.Revision, "pre-upgrade"));
            var card = (await api.PersonalTodo.ListAsync()).Boards.SelectMany(b => b.Items).Single(i => i.CorrelationId!.StartsWith("producer-planning:"));
            Assert.NotNull(card.Wait);
            var requeues = 0;
            runtime.RegisterCapability<ReadPortfolioRequest, PortfolioResponse>(PlatformCapabilities.PortfolioRead, (_, _) =>
                Task.FromResult(JsonSerializer.Deserialize<PortfolioResponse>("{}")! with { Workstreams = [] }));
            runtime.RegisterCapability<RequeuePersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Requeue, (r, _) => {
                Assert.True(r.ReconcileOnly);
                Assert.Equal(card.Id, r.ItemId);
                Assert.Equal(card.Revision, r.ExpectedRevision);
                requeues++;
                var ready = card with { Status = "Ready", Wait = null, Revision = card.Revision + 1 };
                queue.Track(ready);
                return Task.FromResult(ready);
            });
            var now = DateTimeOffset.UtcNow;
            var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), "configuration.changed");
            for (int n = 0; n < 2; n++)
            {
                await StartHostsAsync();
                await DeliverStoppedAsync(wake);
            }
            Assert.Equal(1, requeues);
        }
    }
}
