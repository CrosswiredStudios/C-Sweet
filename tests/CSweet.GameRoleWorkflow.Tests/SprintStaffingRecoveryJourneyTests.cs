extern alias Director;
extern alias Producer;

using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.SDK.VideoGame.Contracts;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;
using Manager = Director::CSweet.Agent.Director.VideoGame;
using Production = Producer::CSweet.Agent.Producer.VideoGame;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class SprintStaffingRecoveryJourneyTests
{
    private static T Empty<T>() => JsonSerializer.Deserialize<T>("{}")!;
    private static readonly JsonSerializerOptions Web = JsonSerializerOptions.Web;

    [Fact, Trait("Category", "AgentHarness")]
    public Task Returned_mixed_staffing_resumes_original_card_and_reaches_one_manager_decision() => Run(false);

    private sealed class LocalFactAttribute : FactAttribute
    {
        public LocalFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL_URL")) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL"))) Skip = "Local inference is not configured.";
        }
    }

    [LocalFact, Trait("Category", "AgentHarness")]
    public Task Live_producer_and_director_review_separate_quality_obligations() => Run(true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Returned_evidence_question_preserves_schedule_and_returns_stage_outcome() => Run(false, true);

    [LocalFact, Trait("Category", "AgentHarness")]
    public Task Live_evidence_revision_keeps_the_review_record_read_only() => Run(true, true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Muse_returned_sprint_recovers_once_after_upgrade_and_redelivery() => Run(false, muse: true);

    [LocalFact, Trait("Category", "AgentHarness")]
    public Task Live_Muse_revises_only_the_seven_delegated_checks() => Run(true, muse: true);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("active")]
    [InlineData("superseded")]
    [InlineData("covered")]
    [InlineData("denied")]
    public Task Muse_changed_facts_do_not_authorize_the_retained_retry(string change) =>
        Run(false, muse: true, change: change);

    private static async Task Run(bool live, bool followUp = false, bool muse = false, string? change = null)
    {
        var org = Guid.NewGuid(); var project = Guid.NewGuid(); var team = Guid.NewGuid(); var board = Guid.NewGuid();
        var manager = Guid.NewGuid(); var owner = Guid.NewGuid(); var install = Guid.NewGuid(); var leadInstall = Guid.NewGuid();
        var sprint = new WorkSprint(Guid.NewGuid(), board, "Production Sprint 1", "First increment", "Planned",
            null, null, null, null, null, 0, 0, 0, 0, 1) { Sequence = 1 };
        var summary = new WorkBoardSummary(board, "GAME", muse ? "Neon Breakout" : "Prism Breaker", false, false, 1, [])
            { TeamId = team, WorkstreamId = project, ManagerOrganizationUserId = owner };
        const string digest = "accepted-increment";
        const string qa = "game-quality-assurance";
        WorkItem Ticket(string id, string title, string role, string criterion) =>
            new(Guid.NewGuid(), board, null, sprint.Id, "Task", title, title, "Ready", "High", null, 0, 1, null)
            {
                Identifier = id, ExecutionMode = WorkItemExecutionModes.Executable,
                ProposalProvenance = new(Guid.NewGuid(), digest, id),
                Planning = new([title], [criterion]) { DelegationRecommendations = [
                    new("specialist-execution", role, ["work.execution.run"], null, true, title),
                    new("quality", qa, ["work.execution.run"], null, true, "Independently check delivered evidence.")] }
            };
        WorkItem[] items = [
            Ticket("GAME-13", "Initialize the repository toolchain", "game-engineer", "Commit the lockfile, typecheck and prove the assertion scripts fail on defects."),
            Ticket("GAME-14", "Review the published D1 revision and record the reviewer and outcome", "game-producer", "Record the exact revision, reviewer, outcome and open items.")
        ];
        var author = new WorkStageAssignment("specialist-execution", "AgentInstallation", owner, install)
            { Requirements = new("game-producer", [], [], ["work.execution.run"]), SelectionEvidence = new(install, 4, "", [], "selection", DateTimeOffset.UtcNow) };
        items[1] = items[1] with { StageAssignments = [author], Planning = items[1].Planning! with {
            DependencyItemIds = [items[0].Id], DelegationRecommendations = [items[1].Planning!.DelegationRecommendations[0]] } };
        var changes = 0;
        var member = new AgentTeammate(owner.ToString(), "Gabriel", "Agent", null, null, "DirectReport", "Available")
            { AgentInstallationId = install, RuntimeEligibility = "Eligible", EffectiveCapabilities = ["work.execution.run"], DeclaredRoleKeys = ["game-producer"] };
        var roster = new AgentTeamContext(team.ToString(), "games", "Games", 4, manager.ToString(), "Marcus", [member], [], 1, false);
        int[] delegated = [10, 11, 12, 13, 14, 15, 18];
        var engineer = member with { EmployeeId = Guid.NewGuid().ToString(), DisplayName = "Engineer",
            AgentInstallationId = Guid.NewGuid(), DeclaredRoleKeys = ["game-engineer"] };
        var technical = member with { EmployeeId = Guid.NewGuid().ToString(), DisplayName = "Technical lead",
            AgentInstallationId = Guid.NewGuid(), DeclaredRoleKeys = ["game-technical-director"] };
        if (muse)
        {
            roster = roster with { Members = [member with { DeclaredRoleKeys = ["manager", "game-producer"] }, engineer, technical] };
            var story = Guid.NewGuid();
            var ids = Enumerable.Range(8, 12).ToDictionary(n => n, _ => Guid.NewGuid());
            string[] titles = ["Browser harness", "Playable canvas", "Keyboard paddle", "Ball collision", "Mouse paddle",
                "Wall bounce", "Brick scoring", "Lose a life", "Game over", "Restart"];
            items = new[] { 8 }.Concat(Enumerable.Range(10, 10)).Select(n =>
            {
                var specialist = n == 8 ? technical : engineer;
                var role = specialist.DeclaredRoleKeys.Single();
                var ticket = Ticket($"GAME-{n}", n == 8 ? "Record technical feasibility" : titles[n-10], role,
                    n == 8 ? "Publish a versioned feasibility document." : $"Verify {titles[n-10]} in Chromium against the pinned build.");
                var assignment = author with { OrganizationUserId = Guid.Parse(specialist.EmployeeId),
                    AgentInstallationId = specialist.AgentInstallationId, Requirements = new(role, [], [], ["work.execution.run"]),
                    SelectionEvidence = new(specialist.AgentInstallationId!.Value, 4, "", [], "selection", DateTimeOffset.UtcNow) };
                int[] dependencies = n switch { 8 => [], 10 => [8], 11 => [8,10], 16 or 17 => [8,10,11,13,15],
                    18 => [8,10,11,17], 19 => [8,10,11,16,17,18], _ => [8,10,11] };
                return ticket with { Id = ids[n], ParentItemId = story, Rank = n,
                    SprintId = n == 8 || delegated.Contains(n) ? sprint.Id : null, StageAssignments = [assignment],
                    PlanningRevision = delegated.Contains(n) ? 2 : 1,
                    Planning = ticket.Planning! with { DependencyItemIds = dependencies.Select(d => ids[d]).ToArray(),
                        DelegationRecommendations = delegated.Contains(n) ? ticket.Planning.DelegationRecommendations :
                            [ticket.Planning.DelegationRecommendations[0]] } };
            }).ToArray();
        }
        ResourceChangeRole Role(string key) => new(key, "games", key, "Delivery", 1, 3, "Next increment",
            ["work.execution.run"], false, owner, null);
        var baseline = new ResourceChangeRequestResponse(Guid.NewGuid(), org, owner, install, manager, Guid.NewGuid(), Guid.Empty,
            "First playable", "Staff the approved work", 4, [Role("game-producer"), Role("game-engineer")], [], [], [], null,
            "Approved", "Delivered", null, DateTimeOffset.UtcNow.AddDays(-1), null) { TeamId = team, WorkstreamId = project };
        if (muse) baseline = baseline with { Roles = [..baseline.Roles, Role("game-technical-director")] };
        var oldRole = Role(qa) with { Purpose = "Verify GAME-13 and author the D1 review on GAME-14." };
        var returned = baseline with { Id = Guid.NewGuid(), Status = "RevisionRequested", CreatedAt = DateTimeOffset.UtcNow.AddHours(-1),
            Roles = [..baseline.Roles, oldRole], Deltas = [new("Add", oldRole, null)],
            Evidence = [new("scope-capability-gap", "current", oldRole.Purpose)],
            DecisionComment = "Scope build validation to GAME-13. Leave the D1 review with the Producer or explain the separate check and authoritative record. Include access needed to check the revision. Limit coverage to these tickets." };
        if (followUp)
        {
            oldRole = oldRole with {
                Timing = $"Assign before {sprint.Name} ({sprint.Id:D}) starts. Verify each named candidate when available and finish at its recorded quality result. Further coverage requires its own workload assessment. Check each output as it becomes available without waiting for the other.",
                RequiredCapabilities = ["work.execution.run", "work.delivery.read.v1", "work.delivery.evidence.read.v1", "compute.execute.v1", "compute.read.v1", "work.item.read", "platform.artifact.read.v1"],
                Purpose = "GAME-13 QA records an observed pass or failure against each criterion. GAME-14 Record a separate quality pass or failure with missing evidence. The Producer retains the authoritative record." };
            returned = returned with {
                Roles = [..baseline.Roles, oldRole], Deltas = [new("Add", oldRole, null)],
                DecisionComment = "The proposal's alternative of honoring the wording literally is acceptable only if you also rewrite both ticket entries to state that the quality result is emitted as this stage's own delivery evidence and nothing is written to the D1 document or the review record, and the capability list must then still be able to produce that evidence. Leave the scope, headcount, timing, reporting line and the author/verifier split exactly as submitted." };
        }
        if (muse)
        {
            oldRole = oldRole with { Purpose = string.Join(" ", Enumerable.Range(10, 10).Concat(delegated).Select(n => $"GAME-{n}")) };
            returned = returned with { Roles = [..baseline.Roles, oldRole], Deltas = [new("Add", oldRole, null)],
                DecisionComment = "Remove GAME-16, GAME-17 and GAME-19. One independent verifier for seven checks on GAME-10 through GAME-15 and GAME-18. List each check once.",
                Evidence = [new("scope-capability-gap", "current", oldRole.Purpose)] };
        }
        var requests = new List<ResourceChangeRequestResponse> { baseline, returned };
        // Retained fields from the failed judgment. The historical rationale remains evidence only.
        var priorReply = new {
            canSupportRequest = false,
            rationale = muse ? "The revised proposal fixes duplicates and bounds the role: one independent game-quality-assurance verifier, distinct from author Adrian Silva, assigned before Production Sprint 1, verifying each pinned candidate when available and ending at each recorded quality result, recording pass/fail and observations as WorkExecutionOutcomeV1 via work.execution.run while technical review and milestone acceptance retain their existing owners. It still cannot be supported because the purpose and evidence retain VGE70CE76A59-16, -17, and -19, which have no recorded quality delegations and were required to be removed. Gabriel Reyes must remove those three tickets and restrict the proposal to -10, -11, -12, -13, -14, -15, and -18, with Marcus Vale approving the corrected scope before hiring." : followUp
                ? "this revision still ships the read-only capability set (work.execution.run, work.delivery.read.v1, work.delivery.evidence.read.v1, compute.execute.v1, compute.read.v1, work.item.read, platform.artifact.read.v1) with no write grant"
                : "The revision is textually identical to the previous proposal, so none of the four required changes were made: the Purpose still carries the full VG0E166AA8F0-14 D1-revision-review block even though recordedQualityDelegations names only VG0E166AA8F0-13"
        };
        var task = Empty<PersonalTodoItem>() with { Id = Guid.NewGuid(), OwnerOrganizationUserId = owner, BoardId = Guid.NewGuid(),
            Status = "Blocked", Revision = 9, CorrelationId = $"producer-estimation:{board:N}:{digest}:1:sprint-v5",
            WorkContext = new(project, team, board, SourceFingerprint: digest),
            BlockReason = $"Repeated issue: Sprint staffing review {returned.Id:D} remains unresolved. {priorReply.rationale}" };
        var key = ManagerWorkRecovery.Prefix + task.Id.ToString("N");
        var review = Empty<PersonalTodoItem>() with { Id = Guid.NewGuid(), OwnerOrganizationUserId = manager, BoardId = Guid.NewGuid(),
            Status = "Blocked", Revision = 6, CorrelationId = key + ":9",
            WorkContext = new(project, team, WorkItemId: task.Id, SourceFingerprint: key + ":9") };
        var cycle = new Production.ProducerPlanningCycleState(project, board, team, "brief", null, null, null, null, digest, digest,
            DateTimeOffset.UtcNow) { AdaptivePlanning = true };
        var states = new Dictionary<string, AgentOperatingStateResponse>();
        void Seed(string id, object payload) => states[id] = Empty<AgentOperatingStateResponse>() with {
            StateKey = id, Status = "Active", SourceRevisions = new Dictionary<string,string>(), Revision = 1,
            Payload = JsonSerializer.SerializeToElement(payload, Web) };
        Seed(key, new { target = task.Id, episode = 9, open = true, reviewedBasis = "before", disposition = "Escalate",
            reason = "The failed operation is unknown. A corrected proposal is needed." });
        Seed("video-game/producer/portfolio", new Production.ProducerOperatingState
            { PlanningCycles = new Dictionary<Guid, Production.ProducerPlanningCycleState> { [project] = cycle } });
        int retries = 0, decisions = 0, answers = 0, judgments = 0;
        var basis = "before";
        var failure = Guid.NewGuid();
        var sessions = new Dictionary<string, AgentCoordinationSession>();
        var preflight = new List<AddPersonalTodoItemRequest>();
        var deferred = new List<Guid>();
        void AssertSevenChecks(string text)
        {
            foreach (var n in Enumerable.Range(10, 10))
                Assert.Equal(delegated.Contains(n) ? 1 : 0, text.Split($"GAME-{n}").Length - 1);
        }
        using var http = new HttpClient();
        async Task<object> Model(JsonElement input, CancellationToken ct)
        {
            var messages = input.GetProperty("messages").EnumerateArray().Select(m => new {
                role = m.GetProperty("role").GetString(), content = m.GetProperty("text").GetString() }).ToArray();
            if (change != null)
            {
                Assert.Contains("Review the actual blocked work", messages[0].content);
                return new { text = """{"action":"Escalate","reason":"The original review no longer applies."}""" };
            }
            var producer = messages[0].content!.Contains("proposed role");
            if (producer)
            {
                answers++;
                Assert.Contains("GAME-13", messages[1].content);
                if (muse)
                {
                    var facts = JsonSerializer.Deserialize<JsonElement>(messages[1].content!);
                    AssertSevenChecks(facts.GetProperty("proposedRoles")[0].GetProperty("Purpose").GetString()!);
                    AssertSevenChecks(facts.GetProperty("evidence").GetString()!);
                }
                else Assert.Contains("independent evidence check only", messages[1].content);
            }
            else
            {
                judgments++;
                Assert.Contains("Independently assess", messages[0].content);
                Assert.Contains(muse ? "compute.execute.v1" : "platform.artifact.read.v1", messages[1].content);
            }
            if (!live && muse && producer) return new { text =
                """{"canSupportRequest":true,"rationale":"The single independent verifier covers the seven declared checks once each.","alternatives":["The author cannot verify their own change."]}""" };
            if (!live) return new { text = producer ?
                """{"canSupportRequest":true,"rationale":"Separate checks on the two submitted outputs.","alternatives":["No other independent verifier is eligible."],"verificationOrder":"record-first"}""" :
                """{"approveAsSubmitted":true,"reason":"Coverage is limited to independent checks.","requiredChanges":[]}""" };
            var endpoint = Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL_URL")!.TrimEnd('/') + "/chat/completions";
            using var response = await http.PostAsJsonAsync(endpoint,
                new { model = Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL"), messages, temperature = 0 }, ct);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            return new { text = result.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() };
        }
        AgentTestRuntime Runtime(bool lead) => new AgentTestRuntime()
            .RegisterCapability<JsonElement, object>(PlatformCapabilities.LlmChatStream, Model)
            .RegisterCapability<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,
                (r, _) => Task.FromResult(new AgentOperatingStateReadResponse(states.GetValueOrDefault(r.StateKey))))
            .RegisterCapability<AgentOperatingStateWriteRequest, AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite,
                (r, _) => Task.FromResult(states[r.StateKey] = new AgentOperatingStateResponse(Guid.NewGuid(), r.StateKey,
                    r.SchemaId, r.SchemaVersion, r.Status, r.SourceRevisions, [], "accepted", [], Guid.NewGuid(), r.Payload,
                    (r.ExpectedRevision ?? 0) + 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)))
            .RegisterCapability<object, PersonalTodoDirectory>(PersonalTodoCapabilities.Read, (_, _) => Task.FromResult(
                new PersonalTodoDirectory([new(task.BoardId, owner, "Gabriel", manager, "Marcus", 1, [task]),
                    new(review.BoardId, manager, "Marcus", null, null, 1, [review])], lead ? manager : owner)))
            .RegisterCapability<ReadWorkRecoveryRequest, WorkRecoveryFacts>(WorkRecoveryCapabilities.Read, (r, _) =>
                Task.FromResult(new WorkRecoveryFacts(task.Id, owner, install, board, muse ? "unknown" : "capability.conflict",
                    muse ? null : PersonalTodoCapabilities.Defer, change == "denied" ? "Denied" : "Unknown", basis,
                    "The owner's implementation changed. No additional grants.") { FailureEventId = failure }))
            .RegisterCapability<RequeuePersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Requeue, (r, _) => {
                Assert.True(lead);
                var source = r.ItemId == task.Id ? task : review;
                Assert.Equal(source.Id, r.ItemId);
                Assert.Equal(source.Revision, r.ExpectedRevision);
                Assert.Equal("Blocked", source.Status);
                var ready = source with { Status = "Ready", BlockReason = null, Revision = source.Revision + 1 };
                if (r.ItemId == task.Id) { retries++; task = ready; } else review = ready;
                return Task.FromResult(ready);
            })
            .RegisterCapability<ClaimPersonalTodoItemRequest, PersonalTodoClaim>(PersonalTodoCapabilities.Claim, (r, _) => {
                var source = lead ? review : task;
                if (source.Status != "Ready") return Task.FromResult(new PersonalTodoClaim(null));
                var running = source with { Status = "Running", Revision = source.Revision + 1 };
                if (lead) review = running; else task = running;
                return Task.FromResult(new PersonalTodoClaim(running));
            })
            .RegisterCapability<BlockPersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Block, (r, _) => {
                Assert.True(lead && change != null, r.Reason);
                return Task.FromResult(review = review with { Status = "Blocked", BlockReason = r.Reason, Revision = review.Revision + 1 });
            })
            .RegisterCapability<DeferPersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Defer, (r, _) => {
                var source = lead ? review : task;
                Assert.Equal(source.Id, r.ItemId);
                Assert.Equal(source.Revision, r.ExpectedRevision);
                var waiting = source with { Revision = source.Revision + 1, Wait = new(r.NextReviewAt, r.Reason, r.WaitingOnOrganizationUserId) { Dependency = r.Dependency } };
                if (lead) review = waiting; else task = waiting;
                return Task.FromResult(waiting);
            })
            .RegisterCapability<WorkBoardListRequest, IReadOnlyList<WorkBoardSummary>>(WorkBoardCapabilities.Read,
                (_, _) => Task.FromResult<IReadOnlyList<WorkBoardSummary>>([summary]))
            .RegisterCapability<ReadWorkstreamRequest, WorkstreamDetail>(PlatformCapabilities.WorkstreamRead,
                (_, _) => Task.FromResult(Empty<WorkstreamDetail>() with { Id = project, Name = summary.Name }))
            .RegisterCapability<WorkBoardReference, WorkBoardDetail>(WorkItemCapabilities.Read,
                (_, _) => Task.FromResult(new WorkBoardDetail(summary, [new(board, "Ready", "ToDo", 0, "None", null)], items)))
            .RegisterCapability<WorkBoardReference, IReadOnlyList<WorkSprint>>(WorkSprintCapabilities.Read,
                (_, _) => Task.FromResult<IReadOnlyList<WorkSprint>>([sprint]))
            .RegisterCapability<TeamRosterV2Request, TeamRosterV2Response>(PlatformCapabilities.TeamRosterReadV2,
                (_, _) => Task.FromResult(new TeamRosterV2Response(roster, project)))
            .RegisterCapability<StartBoardCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationStartBoard, (r, _) => {
                Assert.True(muse);
                if (sessions.TryGetValue(r.IdempotencyKey, out var prior)) return Task.FromResult(prior);
                var request = r.Artifact!.Payload.Deserialize<GameRoleEstimateCapacityRequestV1>()!;
                var specialist = roster.Members.Single(m => m.EmployeeId == r.TargetOrganizationUserId.ToString());
                var person = new AgentCoordinationParticipant(r.TargetOrganizationUserId, specialist.AgentInstallationId!.Value,
                    specialist.DisplayName, request.RoleKey);
                Assert.All(request.WorkItems, t => Assert.InRange(items.Single(x => x.Id == t.WorkItemId).Rank, 8, 15));
                var proposal = new GameRoleEstimateCapacityProposalV1(board, request.RoleKey, request.PlanningRevision,
                    request.PlanningDigest, request.WorkItems.Select(t => new GameWorkItemEstimateV1(t.WorkItemId, 3, "high")).ToArray(),
                    24, [], [], "estimates");
                return Task.FromResult(sessions[r.IdempotencyKey] = Empty<AgentCoordinationSession>() with {
                    Id = Guid.NewGuid(), Initiator = new(owner, install, "Gabriel", "Producer"), Target = person,
                    Status = "Completed", Revision = 2, Turns = [new(Guid.NewGuid(), 1, person.OrganizationUserId, "Complete",
                        "Evidence", DateTimeOffset.UtcNow, new("video-game.production.role-estimate-capacity-proposal.v1",
                            "1.0", "evidence", 1, true, JsonSerializer.SerializeToElement(proposal), r.IdempotencyKey))] });
            })
            .RegisterCapability<EstimateWorkItemRequest, WorkItem>(WorkItemCapabilities.Estimate, (r, _) => {
                var i = Array.FindIndex(items, t => t.Id == r.ItemId);
                return Task.FromResult(items[i] = items[i] with { EstimatePoints = r.EstimatePoints,
                    EstimateProvenance = r.Provenance, Revision = items[i].Revision + 1 });
            })
            .RegisterCapability<ReviseWorkItemPlanningRequest, WorkItem>(WorkItemCapabilities.RevisePlanning, (r, _) => {
                Assert.False(lead);
                if (muse)
                {
                    Assert.True(roster.Revision > 4);
                    var index = Array.FindIndex(items, t => t.Id == r.ItemId);
                    var t = items[index];
                    Assert.Equal(t.Revision, r.ExpectedRevision);
                    Assert.Equal(t.PlanningRevision, r.ExpectedPlanningRevision);
                    return Task.FromResult(items[index] = t with { StageAssignments = r.StageAssignments!,
                        Planning = r.Planning, Revision = t.Revision + 1, PlanningRevision = t.PlanningRevision + 1 });
                }
                Assert.Equal(items[1].Id, r.ItemId);
                Assert.Null(r.StageAssignments);
                Assert.Equal(JsonSerializer.Serialize(items[1].ProposalProvenance), JsonSerializer.Serialize(r.ProposalProvenance));
                var quality = Assert.Single(r.Planning.DelegationRecommendations, d => d.StageKey == "quality");
                Assert.Contains("platform.artifact.read.v1", quality.RequiredCapabilityKeys);
                changes++;
                return Task.FromResult(items[1] = items[1] with { Planning = r.Planning, Revision = items[1].Revision + 1,
                    PlanningRevision = items[1].PlanningRevision + 1 });
            })
            .RegisterCapability<SetWorkItemSprintRequest, WorkItem>(WorkSprintCapabilities.ManageScope, (r, _) => {
                Assert.Null(r.SprintId);
                var i = Array.FindIndex(items, t => t.Id == r.ItemId);
                Assert.Equal(18, items[i].Rank);
                deferred.Add(r.ItemId);
                return Task.FromResult(items[i] = items[i] with { SprintId = null, Revision = items[i].Revision + 1 });
            })
            .RegisterCapability<SetWorkSprintCapacityRequest, WorkSprint>(WorkSprintCapabilities.ManageCapacity, (r, _) =>
                Task.FromResult(sprint = sprint with { CapacityPoints = r.CapacityPoints, Revision = sprint.Revision + 1 }))
            .RegisterCapability<AddPersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Add, (r, _) => {
                preflight.Add(r);
                return Task.FromResult(task with { Id = Guid.NewGuid(), CorrelationId = r.CorrelationId, WorkContext = r.WorkContext, Status = "Ready" });
            })
            .RegisterCapability<CompletePersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Complete, (r, _) => {
                Assert.Equal(task.Id, r.ItemId);
                return Task.FromResult(task = task with { Status = "Completed", Revision = task.Revision + 1 });
            })
            .RegisterCapability<ResourceChangeReadRequest, ResourceChangeReadResponse>(PlatformCapabilities.ResourceChangeRead,
                (r, _) => Task.FromResult(new ResourceChangeReadResponse(requests.Where(x => r.RequestId == null || r.RequestId == x.Id).ToArray())))
            .RegisterCapability<ReadWorkFlowMetricsRequest, WorkFlowMetricsReport>(WorkFlowMetricCapabilities.Read,
                (_, _) => Task.FromResult(Empty<WorkFlowMetricsReport>() with { SourceRevision = "current" }))
            .RegisterCapability<CreateCommunicationChat, object>(CommunicationCapabilities.ChatCreate,
                (_, _) => Task.FromResult<object>(new { chat = new { id = Guid.NewGuid() } }))
            .RegisterCapability<ResourceChangeProposalRequest, ResourceChangeRequestResponse>(PlatformCapabilities.ResourceChangePropose,
                (r, _) => {
                    Assert.False(lead);
                    Assert.Equal(returned.Id, r.RevisesRequestId);
                    Assert.Equal(baseline.Id, r.SupersedesRequestId);
                    var role = Assert.Single(r.Roles, x => x.RoleKey == qa);
                    Assert.Equal(1, role.Headcount);
                    if (muse)
                    {
                        AssertSevenChecks(role.Purpose);
                        AssertSevenChecks(Assert.Single(r.Evidence).Summary);
                    }
                    else
                    {
                        Assert.Contains("GAME-13", role.Purpose);
                        Assert.Contains("GAME-14", role.Purpose);
                        Assert.DoesNotContain(items[1].Title, role.Purpose);
                        Assert.Contains("work.item.read", role.RequiredCapabilities);
                        Assert.Contains("platform.artifact.read.v1", role.RequiredCapabilities);
                    }
                    Assert.DoesNotContain("platform.artifact.create.v1", role.RequiredCapabilities);
                    Assert.Contains("compute.execute.v1", role.RequiredCapabilities);
                    Assert.Equal(muse ? 7 : 2, role.Purpose.Split("WorkExecutionOutcomeV1").Length - 1);
                    Assert.DoesNotContain("work.item.comment", role.RequiredCapabilities);
                    if (followUp) Assert.Equal(oldRole.Timing, role.Timing);
                    else if (!live && !muse) Assert.Contains("record first", role.Timing);
                    var proposed = returned with { Id = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow,
                        Status = "Pending", Roles = r.Roles, Deltas = [new("Add", role, null)], DecisionComment = null,
                        ExpectedTeamRevision = r.ExpectedTeamRevision, RevisesRequestId = r.RevisesRequestId, Rationale = r.Rationale,
                        AlternativesConsidered = r.AlternativesConsidered, Evidence = r.Evidence, ExpectedEffect = r.ExpectedEffect };
                    requests.Add(proposed);
                    return Task.FromResult(proposed);
                })
            .RegisterCapability<ResourceChangeDecisionRequest, ResourceChangeRequestResponse>(PlatformCapabilities.ResourceChangeDecide,
                (r, _) => {
                    Assert.True(lead);
                    Assert.Equal(requests[^1].Id, r.RequestId);
                    Assert.True(r.Decision == ResourceChangeDecisionKinds.Approve, r.Comment);
                    decisions++;
                    return Task.FromResult(requests[^1] = requests[^1] with { Status = "Approved" });
                });

        async Task Deliver(bool lead, string type, object payload, Guid eventId)
        {
            var identity = new AgentIdentity((lead ? manager : owner).ToString(), lead ? "Marcus" : "Gabriel", null, null, null, [],
                null, lead ? null : manager.ToString(), lead ? null : "Marcus");
            var host = new AgentTestHost(lead ? new Manager.VideoGameDirectorAgent() : new Production.SpecialistAgent(),
                Runtime(lead), identity, org.ToString(), (lead ? leadInstall : install).ToString());
            var configured = await host.ExecuteCapabilityAsync(AgentConfigurationCapabilities.Update,
                new UpdateAgentConfigurationRequest(new Dictionary<string, JsonElement> {
                    ["llmProviderId"] = JsonSerializer.SerializeToElement(manager),
                    ["llmModel"] = JsonSerializer.SerializeToElement("staffing-review") }));
            Assert.True(configured.Succeeded, configured.Error);
            var result = await host.DeliverEventAsync(type, payload, eventId);
            Assert.True(result.Succeeded, result.Error);
        }

        var wake = Guid.NewGuid();
        await Deliver(true, WorkRecoveryEvents.Changed, new WorkRecoveryChangedEvent(owner), wake);
        Assert.Equal("Blocked", review.Status);
        basis = "updated-installation";
        await Deliver(true, WorkRecoveryEvents.Changed, new WorkRecoveryChangedEvent(owner), Guid.NewGuid());
        Assert.Equal("Ready", review.Status);
        var reviewEvent = Guid.NewGuid();
        if (change != null)
        {
            if (change == "active") sprint = sprint with { Status = "Active" };
            if (change == "superseded") requests.Add(returned with { Id = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow,
                Status = "Pending", RevisesRequestId = returned.Id });
            if (change == "covered")
            {
                var assigned = new WorkStageAssignment("quality", "AgentInstallation", Guid.NewGuid(), Guid.NewGuid());
                items = items.Select(t => t with { StageAssignments = [..t.StageAssignments, assigned] }).ToArray();
            }
            await Deliver(true, PersonalTodoEvents.Available, new PersonalTodoAvailableEvent(manager, review.BoardId, review.Id), reviewEvent);
            Assert.Equal("Blocked", review.Status);
            Assert.Equal("Blocked", task.Status);
            Assert.Equal(0, retries);
            Assert.Equal(0, decisions);
            return;
        }
        var sourceEvent = Guid.NewGuid();
        var requestEvent = Guid.NewGuid();
        Infrastructure.Setup.ClaimedAgentWork? recovered = null;
        for (int pass = 0; pass < 2; pass++)
        {
            await Deliver(true, PersonalTodoEvents.Available, new PersonalTodoAvailableEvent(manager, review.BoardId, review.Id), reviewEvent);
            Assert.Equal(1, retries);
            await Deliver(false, PersonalTodoEvents.Available, new PersonalTodoAvailableEvent(owner, task.BoardId, task.Id), sourceEvent);
            Assert.True(changes == (muse ? 0 : 1), $"writes {changes} answers {answers} requests {requests.Count} wait {task.Wait?.Reason}");
            if (muse)
            {
                Assert.Equal(2, sessions.Count);
                Assert.Equal(7, items.Count(t => t.EstimatePoints.HasValue));
                Assert.Null(items.Single(t => t.Rank == 18).EstimatePoints);
            }
            else Assert.Equal(author, Assert.Single(items[1].StageAssignments));
            Assert.Equal(3, requests.Count);
            var proposal = requests[^1];
            Assert.Equal(proposal.Id, task.Wait?.Dependency?.ResourceId);
            recovered ??= await RecoverManagerDeliveryAsync(new ResourceChangeDecisionEvent(
                proposal.Id, org, owner, manager, "Pending", proposal.CreatedAt) { WorkstreamId = project, TeamId = team },
                requestEvent, leadInstall);
            await Deliver(true, recovered.Name, recovered.Payload, recovered.EventId!.Value);
            Assert.Equal(1, decisions);
        }
        // Apply the actual manager decision as the dependency wake. No hire has arrived.
        Assert.Equal("Approved", requests[^1].Status);
        Assert.Equal(requests[^1].Id, task.Wait?.Dependency?.ResourceId);
        task = task with { Status = "Ready", Wait = null, Revision = task.Revision + 1 };
        await Deliver(false, PersonalTodoEvents.Available, new PersonalTodoAvailableEvent(owner, task.BoardId, task.Id), Guid.NewGuid());
        Assert.Equal(new PersonalTodoDependency(WorkforceEvents.Changed, team, roster.Revision.ToString()), task.Wait?.Dependency);
        if (muse)
        {
            Assert.Empty(preflight);
            var verifier = member with { EmployeeId = Guid.NewGuid().ToString(), DisplayName = "Verifier",
                AgentInstallationId = Guid.NewGuid(), DeclaredRoleKeys = [qa],
                EffectiveCapabilities = requests[^1].Deltas.Single().Role.RequiredCapabilities };
            roster = roster with { Members = [.. roster.Members, verifier], Revision = 5 };
            task = task with { Status = "Ready", Wait = null, Revision = task.Revision + 1 };
            var staffed = Guid.NewGuid();
            for (int pass = 0; pass < 2; pass++)
                await Deliver(false, PersonalTodoEvents.Available, new PersonalTodoAvailableEvent(owner, task.BoardId, task.Id), staffed);
            Assert.True(task.Status == "Completed", $"{task.Status} {task.Wait?.Reason} {task.BlockReason}");
            Assert.Equal(sprint.Id, Assert.Single(preflight).WorkContext?.SprintId);
            Assert.Equal(items.Single(t => t.Rank == 18).Id, Assert.Single(deferred));
            var committed = items.Where(t => t.SprintId == sprint.Id).ToArray();
            Assert.Equal(7, committed.Length);
            Assert.Equal(committed.Sum(t => t.EstimatePoints), sprint.CapacityPoints);
            foreach (var item in committed)
            {
                Assert.All(item.Planning!.DependencyItemIds, id => Assert.Contains(committed, t => t.Id == id));
                if (item.Rank != 8)
                    Assert.Equal(verifier.AgentInstallationId, Assert.Single(item.StageAssignments, a => a.StageKey == "quality").AgentInstallationId);
            }
        }
        Assert.Equal(3, requests.Count);
        Assert.Equal(muse ? 0 : 1, changes);
        Assert.Equal(1, answers);
        Assert.Equal(1, judgments);
    }
}
