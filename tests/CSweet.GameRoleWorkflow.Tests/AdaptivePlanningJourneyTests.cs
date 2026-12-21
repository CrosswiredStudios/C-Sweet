using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Coordination = CSweet.Domain.Communications;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class AdaptivePlanningLiveTheoryAttribute : TheoryAttribute
{
    public AdaptivePlanningLiveTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_PLANNING_URL")))
            Skip = "Supply the planning checkpoint endpoint to run live judgments.";
    }
}

public sealed partial class FreshTeamSprintJourneyTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public async Task Planning_evidence_counts_scoped_returns_dependencies_and_measured_cost_only()
    {
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync("A synthetic project with a board.");
        var db = platform.Db;
        var end = DateTimeOffset.UtcNow;
        var older = AddPlanningSample(platform, end.AddDays(-2), 60, true);
        var used = AddPlanningSample(platform, end.AddDays(-1), 180, false);
        var deferred = AddPlanningSample(platform, end.AddHours(-2), 5, true);
        var answer = deferred.Turns.Last();
        answer.ArtifactType = WorkPlanningDeferral.ArtifactType;
        answer.ArtifactIsFinalPage = true;
        answer.Disposition = "Completed";
        db.AgentRunLogs.Add(new() { Id = Guid.NewGuid(), AgentWorkItemId = deferred.Turns.First().AgentWorkItemId, OrganizationId = platform.Organization,
            StartedAt = deferred.CreatedAt, CompletedAt = deferred.CompletedAt, ReportedInputTokens = 12, ReportedOutputTokens = 3 });
        var foreign = AddPlanningSample(platform, end.AddDays(-1), 500, true);
        foreign.SourceBoardId = Guid.NewGuid();
        var work = older.Turns.First().AgentWorkItemId;
        foreach (var kind in new[] { "agent-inference", "llm-queue" })
            db.AgentRunLogs.Add(new() { Id = Guid.NewGuid(), AgentWorkItemId = work, OrganizationId = platform.Organization,
                StartedAt = older.CreatedAt, CompletedAt = older.CompletedAt, InvocationKind = kind,
                ReportedInputTokens = 100, ReportedOutputTokens = 20, FallbackPreferenceId = Guid.NewGuid(), FallbackFromReceiptId = Guid.NewGuid(),
                PromptPreview = "private", OutputPreview = "private" });
        var column = await db.WorkBoardColumns.Where(c => c.BoardId == platform.Board).Select(c => c.Id).FirstAsync();
        WorkTask TaskRow(string title) => new() { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
            BoardId = platform.Board, BoardColumnId = column, Title = title, Status = WorkTaskStatus.Ready };
        var first = TaskRow("first");
        var second = TaskRow("second");
        first.ProposalCoordinationSessionId = used.Id;
        first.EstimatePoints = 3;
        db.CoreWorkTasks.AddRange(first, second);
        db.WorkItemDependencies.Add(new() { WorkItemId = second.Id, DependsOnWorkItemId = first.Id });
        await db.SaveChangesAsync();
        var team = new PlanningTeam(platform, new FirstSprintModel(false));
        await team.StartHostsAsync();
        var request = new ReadWorkFlowMetricsRequest(platform.Board) { TeamId = platform.Team, WorkstreamId = platform.Project };
        var legacy = await team.FlowAsync(platform.Gabriel, request);
        Assert.Null(legacy.Planning);
        request = request with { IncludePlanning = true };
        var report = await team.FlowAsync(platform.Victor, request);
        var facts = Assert.IsType<WorkPlanningEvidence>(report.Planning);
        Assert.Equal((2, 1, 1), (facts.Drafts.Returned, facts.Drafts.Published, facts.Drafts.EarlierUnpublished));
        Assert.Equal(120m, facts.Drafts.MedianSeconds);
        Assert.Equal(1, facts.ProvisionalDrafts.Returned);
        Assert.Equal(1, facts.ProvisionalDrafts.Deferred);
        Assert.Equal(135L, facts.ProvisionalDrafts.ReportedTokens);
        Assert.Equal(120L, facts.ProvisionalDrafts.EarlierUnpublishedTokens);
        Assert.Equal(2, facts.Drafts.Calls);
        Assert.Equal(1, facts.Drafts.PricedCalls);
        Assert.Equal(0m, facts.Drafts.EstimatedLowUsd);
        Assert.Equal(0m, facts.Drafts.EstimatedHighUsd);
        Assert.Equal((2, 1, 1), (facts.RemainingItems, facts.QueuedWithoutOpenDependencies, facts.WaitingOnDependencies));
        Assert.Equal(3, facts.RemainingEstimatedPoints);
        Assert.Equal(1, facts.UnestimatedItems);
        Assert.Null(facts.MedianItemSeconds);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(facts));
        Assert.Equal(facts.Revision, (await team.FlowAsync(platform.Gabriel, request)).Planning!.Revision);
        first.Status = WorkTaskStatus.Completed;
        await db.SaveChangesAsync();
        var changed = (await team.FlowAsync(platform.Victor, request)).Planning!;
        Assert.NotEqual(facts.Revision, changed.Revision);
        Assert.Equal((1, 0), (changed.QueuedWithoutOpenDependencies, changed.WaitingOnDependencies));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => WorkFlowMetricsBuilder.BuildAsync(db, platform.Organization,
            request with { WorkstreamId = Guid.NewGuid() }, default));
    }

    private static Coordination.AgentCoordinationSession AddPlanningSample(FreshTeamSprintPlatform p,
        DateTimeOffset completed, int seconds, bool provisional)
    {
        var session = new Coordination.AgentCoordinationSession {
            Id = Guid.NewGuid(), OrganizationId = p.Organization, SourceKind = "Board", SourceBoardId = p.Board,
            TeamId = p.Team, WorkstreamId = p.Project, InitiatorOrganizationUserId = p.Gabriel.OrganizationUserId,
            TargetOrganizationUserId = p.Victor.OrganizationUserId, Status = Coordination.AgentCoordinationStatus.Completed,
            CreatedAt = completed.AddSeconds(-seconds), UpdatedAt = completed, CompletedAt = completed,
            Turns = [new() { Id = Guid.NewGuid(), Ordinal = 0, SpeakerOrganizationUserId = p.Gabriel.OrganizationUserId,
                AgentWorkItemId = Guid.NewGuid(), ArtifactKey = "sample",
                ArtifactPayloadJson = JsonSerializer.Serialize(new { boardIncrement = new WorkPlanningIncrement("same", "private", provisional) }, JsonSerializerOptions.Web) },
                new() { Id = Guid.NewGuid(), Ordinal = 1, SpeakerOrganizationUserId = p.Victor.OrganizationUserId, ArtifactKey = "sample" }]
        };
        p.Db.AgentCoordinationSessions.Add(session);
        return session;
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("defer")]
    [InlineData("prepare")]
    [InlineData("multiple")]
    [InlineData("redirect")]
    public Task Adaptive_planning_while_engineering_holds_the_lease(string scenario) => RunPlanningAsync(scenario, false);

    [AdaptivePlanningLiveTheory, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel"), Trait("Inference", "Live")]
    [InlineData("defer")]
    [InlineData("prepare")]
    [InlineData("mixed")]
    public Task Live_adaptive_planning_while_engineering_holds_the_lease(string scenario) => RunPlanningAsync(scenario, true);

    private async Task RunPlanningAsync(string scenario, bool live)
    {
        var defer = scenario == "defer";
        var multiple = scenario is "multiple" or "mixed";
        var successor = defer ? "Serialize replays against the exact final input format. The format is unresolved until the running prototype is tested."
            : "Add the approved high contrast palette from the frozen color table. Independent of tile movement and its implementation.";
        var model = new FirstSprintModel(false) { Pitch = "A browser tile puzzle. Deliver one-square movement first. " + successor +
            (multiple ? " Also add an independent mute button. Replay serialization requires the final input format, which is unknown until prototype acceptance." : "") };
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var db = platform.Db;
        AddPlanningSample(platform, DateTimeOffset.UtcNow.AddDays(-1), 1800, false);
        await db.SaveChangesAsync();
        var team = new PlanningTeam(platform, model);
        var manager = live && !defer ? await CheckpointModelEndpoint.OpenAsync(db, platform.Gabriel, platform.Organization, team.ProviderId, "CSWEET_PLANNING") : null;
        var technical = live ? await CheckpointModelEndpoint.OpenAsync(db, platform.Victor, platform.Organization, team.ProviderId, "CSWEET_PLANNING") : null;
        bool leased = false, pause = !defer && scenario != "redirect", sawAdvice = false;
        var pending = new WorkstreamDecisionRecord { Id = Guid.NewGuid(), OrganizationId = platform.Organization, WorkstreamId = platform.Project,
            Status = DecisionStatuses.Pending, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            RequestedByOrganizationUserId = platform.Victor.OrganizationUserId,
            Summary = "The owner is considering cancelling the entire palette and mute scope. Both depend on that decision and all related detail would be wasted if cancelled." };
        int reviews = 0, timings = 0, taskIndexes = 0;
        team.SetModel(platform.Gabriel, manager?.Model ?? "scripted", async (request, token) =>
        {
            var messages = request.GetProperty("messages");
            if (leased && messages[0].GetProperty("text").GetString()!.Contains("nextCandidate"))
            {
                var data = JsonSerializer.Deserialize<JsonElement>(messages[1].GetProperty("text").GetString()!);
                var facts = data.GetProperty("planning").Deserialize<WorkPlanningEvidence>()!;
                Assert.Equal(1800, facts.Drafts.MedianSeconds);
                Assert.Null(facts.Drafts.EstimatedLowUsd);
                Assert.Equal(1, facts.RemainingItems);
                Assert.NotEmpty(data.GetProperty("candidates").EnumerateArray());
                if (data.GetProperty("provisional").ValueKind == JsonValueKind.Array)
                    return await Answer(model.Answer(platform.Gabriel, request));
                reviews++;
                if (scenario == "redirect" && reviews == 1)
                {
                    db.WorkstreamDecisions.Add(pending);
                    await db.SaveChangesAsync(token);
                }
                sawAdvice |= data.GetProperty("technicalAdvice").ValueKind == JsonValueKind.Object;
                if (manager != null)
                {
                    var text = await manager.GenerateTextAsync(request, token, TimeSpan.FromMinutes(5));
                    output.WriteLine("Gabriel " + text);
                    return new { text };
                }
                var citation = !pause ? 0 : Array.FindIndex(data.GetProperty("evidence").EnumerateArray().ToArray(),
                    f => f.GetProperty("Kind").GetString() == "pending-direction");
                return await Answer(new { disposition = pause ? "wait" : "select", nextCandidate = pause ? null : (int?)0,
                    draftAhead = !pause, keepDraft = false, nextGoal = "Prepare the next Story while engineering works.",
                    revisitWhen = "The project decision closes", feelSummary = "Prototype running.",
                    additionalDraftCandidates = multiple && !pause ? new[] { 1 } : Array.Empty<int>(),
                    actions = new[] { new { kind = "proceed", evidenceIndexes = new[] { citation }, rationale = defer
                        ? "Check whether the unknown replay format makes planning premature."
                        : "The next independent change takes 30 minutes to plan and engineering has only one job left." } } });
            }
            return await Answer(model.Answer(platform.Gabriel, request));
        });
        team.SetModel(platform.Victor, technical?.Model ?? "scripted", async (request, token) =>
        {
            var messages = request.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("text").GetString()!).ToArray();
            if (messages.Any(m => m.StartsWith("Assess provisional planning timing")))
            {
                timings++;
                var data = JsonSerializer.Deserialize<JsonElement>(messages[0]);
                Assert.Equal(1800, data.GetProperty("planning").GetProperty("drafts").GetProperty("medianSeconds").GetDecimal());
                if (technical != null)
                {
                    var text = await technical.GenerateTextAsync(request, token, TimeSpan.FromMinutes(5));
                    output.WriteLine("Victor " + text);
                    return new { text };
                }
                return await Answer(new { prepareDetail = !defer, rationale = defer ? "Replay depends on the unresolved format." : "Independent of the prototype.",
                    revisitWhen = "The input format is accepted" });
            }
            if (messages.Any(m => m.StartsWith("Split ONLY this approaching Epic")))
            {
                var slices = JsonSerializer.SerializeToNode(model.Answer(platform.Victor, request), JsonSerializerOptions.Web)!;
                void Add(string title, string outcome) => slices["stories"]!.AsArray().Add(JsonSerializer.SerializeToNode(new {
                    title, outcome, acceptanceCriteria = new[] { outcome }, epicCriterionIndexes = Array.Empty<int>(),
                    prerequisiteIndexes = Array.Empty<int>(), deliversRunnableBuild = true }));
                Add(defer ? "Persist the final replay format" : "High contrast palette", successor);
                if (multiple)
                {
                    Add("Mute control", "The independent mute control silences playback using the frozen audio interface.");
                    Add("Serialize the replay", "Its file layout depends entirely on the unknown input format that the running prototype will determine.");
                }
                return await Answer(slices);
            }
            if (leased && messages.Any(m => m.StartsWith("Plan the requested Story as dependency-closed")))
            {
                taskIndexes++;
                return await Answer(new { tasks = new[] { new { title = "Apply the approved settings", description = "Apply the selected preference and verify the visible effect.",
                    workItemTypeKey = "video-game.task.v1", accountableRoleKey = "game-engineer",
                    requiredSpecializationKeys = Array.Empty<string>(), preferredSpecializationKeys = Array.Empty<string>(),
                    storyCriterionIndexes = new[] { 0 }, additionalCriteria = Array.Empty<string>(),
                    planningCheckIndexes = Array.Empty<int>(), technicalConstraintIndexes = Array.Empty<int>(),
                    browserVerification = "none", interactionCriteria = Array.Empty<int>(), earlierTaskIndexes = Array.Empty<int>(), priorTaskIndexes = Array.Empty<int>() } } });
            }
            if (leased && messages.Any(m => m.Contains("roadmap-epic-1.story-") && m.Contains(".task-1")) &&
                !messages.Any(m => m.StartsWith("Review the provisional task graph") || m.StartsWith("Wire the reviewed outcomes")))
            {
                var key = messages.Any(m => m.Contains("roadmap-epic-1.story-3.task-1")) ? "roadmap-epic-1.story-3.task-1" : "roadmap-epic-1.story-2.task-1";
                return await Answer(new { items = new[] { new { proposalKey = key, description = "Outcome: Apply the selected setting.\nContext: The preferences panel owns the control.\nPseudocode: read setting and update its target.\nAssumptions: The target is independent of movement.\nVerification: Toggle the setting and verify the requested effect." } } });
            }
            return await Answer(model.Answer(platform.Victor, request));
        });

        await team.StartHostsAsync();
        await team.PlanAsync();
        var ticket = Assert.Single(await db.CoreWorkTasks.Where(t => t.BoardId == platform.Board && t.IsExecutable).ToListAsync());
        Assert.Equal(team.StoryAnswer.SessionId, ticket.ProposalCoordinationSessionId);
        var claim = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        Assert.Equal(ticket.Id, claim.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.ItemId);
        leased = true;
        team.ObserveDecision(pending);
        if (scenario == "redirect")
        {
            await team.ReviewPlanningCardAsync();
            Assert.Equal(1, reviews);
            Assert.Empty(team.ProvisionalRequests);
            Assert.Equal(0, timings);
            Assert.Equal(0, taskIndexes);
            Assert.Null(await platform.ClaimAsync());
            return;
        }
        if (pause)
        {
            db.WorkstreamDecisions.Add(pending);
            await db.SaveChangesAsync();
            await team.DeliverPlanningRecheckAsync();
            Assert.Empty(team.ProvisionalRequests);
            Assert.Equal(1, reviews);
            pause = false;
            pending.Status = DecisionStatuses.Decided;
            pending.Summary = "The owner confirmed the frozen palette and mute scope. Both are independent of the running prototype.";
            await db.SaveChangesAsync();
        }
        await team.PlanAsync(team.NextPlanningWakeAsync);
        var ids = team.ProvisionalRequests;
        // A live reviewer may sensibly choose either or both independent candidates.
        if (scenario == "mixed") Assert.InRange(ids.Length, 1, 2);
        else Assert.Equal(multiple ? 2 : 1, ids.Length);
        if (multiple)
            Assert.All(ids, id => Assert.Contains(team.IncrementKey(id), new[] { "roadmap-epic-1.story-2", "roadmap-epic-1.story-3" }));
        Assert.Equal(ids.Length, timings);
        Assert.Equal(defer ? 0 : ids.Length, taskIndexes);
        foreach (var id in ids)
        {
            Assert.Equal(defer ? WorkPlanningDeferral.ArtifactType : "video-game.production.technical-delivery-proposal.v1",
                team.ReturnFor(id).Type);
            await team.AcknowledgePlanningAsync(id, defer);
        }
        await team.DeliverPlanningRecheckAsync();
        Assert.Equal(ids, team.ProvisionalRequests);
        Assert.Equal(ids.Length, timings);
        if (defer)
        {
            Assert.Equal(1, reviews);
            pause = true;
            db.WorkstreamDecisions.Add(pending);
            await db.SaveChangesAsync();
            await team.DeliverPlanningRecheckAsync();
            Assert.True(sawAdvice);
            Assert.Equal(2, reviews);
            Assert.Equal(ids, team.ProvisionalRequests);
        }
        Assert.Equal(ticket.Id, await db.CoreWorkTasks.Where(t => t.BoardId == platform.Board && t.IsExecutable).Select(t => t.Id).SingleAsync());
        Assert.Single(await db.AgentWorkAttempts.ToListAsync());
        Assert.Null(await platform.ClaimAsync());
    }

    internal sealed partial class PlanningTeam
    {
        public async Task AcknowledgePlanningAsync(Guid id, bool deferred)
        {
            var session = sessions.Values.Single(s => s.Id == id);
            var turn = new AgentCoordinationTurnRequest(id, session.Revision, 2, session.Subject, session.Objective,
                session.SuccessCriteria, session.Initiator, session.Target, true, session.Turns)
                { SourceKind = "Board", BoardSource = session.BoardSource, WorkContext = session.WorkContext };
            var actor = platform.Gabriel.OrganizationUserId;
            var receipts = new HashSet<string>();
            platforms[actor].RegisterCapability<RespondToAgentCoordinationRequest, AgentCoordinationSession>(
                CommunicationCapabilities.CoordinationRespond, (r, _) =>
                {
                    Assert.Equal(id, r.SessionId);
                    Assert.Equal("Completed", r.Disposition);
                    Assert.Contains(deferred ? "advice received" : "proposal received", r.Content);
                    receipts.Add(r.IdempotencyKey);
                    return Task.FromResult(session);
                });
            var eventId = Guid.NewGuid();
            for (int i = 0; i < 2; i++)
            {
                await StartHostsAsync();
                var result = await hosts[actor].DeliverCoordinationTurnAsync(turn, eventId);
                Assert.True(result.Succeeded, result.Error);
            }
            Assert.Single(receipts);
        }

        public void ObserveDecision(WorkstreamDecisionRecord record) =>
            platforms[platform.Gabriel.OrganizationUserId].RegisterCapability<ReadDecisionRequest, IReadOnlyList<DecisionRecord>>(
                PlatformCapabilities.DecisionRead, (_, _) => Task.FromResult<IReadOnlyList<DecisionRecord>>(
                    !platform.Db.WorkstreamDecisions.Local.Contains(record) ? [] :
                    [new(record.Id, platform.Project, "project-direction", record.Summary, "owner", [], "keep", null, record.Status,
                        null, [], null, null, null, 1, record.CreatedAt, record.UpdatedAt) { RequestedByOrganizationUserId = record.RequestedByOrganizationUserId }]));

        public Task<WorkFlowMetricsReport> FlowAsync(AgentCoordinationParticipant actor, ReadWorkFlowMetricsRequest request) =>
            platforms[actor.OrganizationUserId].CreateContext().Platform.Work.ReadFlowMetricsAsync(request);
        public Guid[] ProvisionalRequests => sessions.Values.Where(s => s.Turns[0].Artifact?.Payload.TryGetProperty("boardIncrement", out var marker) == true &&
            marker.GetProperty("provisional").GetBoolean()).Select(s => s.Id).ToArray();
        public AgentCoordinationArtifactSubmission ReturnFor(Guid id) => replies.Values.Single(r => r.SessionId == id).Artifact!;
        public string IncrementKey(Guid id) => deliveries[id].Request.Transcript[0].Artifact!.Payload
            .GetProperty("boardIncrement").GetProperty("key").GetString()!;
        public Task<(PersonalTodoAvailableEvent, Guid)> NextPlanningWakeAsync() =>
            Task.FromResult((queue.NextWake(card => card.CorrelationId?.StartsWith("producer-planning:") == true), Guid.NewGuid()));
    }
}
