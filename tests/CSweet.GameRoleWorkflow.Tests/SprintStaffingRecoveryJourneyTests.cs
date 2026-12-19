extern alias Director;
extern alias Producer;

using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Agent.SDK;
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

    private static async Task Run(bool live, bool followUp = false)
    {
        var org = Guid.NewGuid(); var project = Guid.NewGuid(); var team = Guid.NewGuid(); var board = Guid.NewGuid();
        var manager = Guid.NewGuid(); var owner = Guid.NewGuid(); var install = Guid.NewGuid(); var leadInstall = Guid.NewGuid();
        var sprint = new WorkSprint(Guid.NewGuid(), board, "Production Sprint 1", "First increment", "Planned",
            null, null, null, null, null, 0, 0, 0, 0, 1) { Sequence = 1 };
        var summary = new WorkBoardSummary(board, "GAME", "Prism Breaker", false, false, 1, [])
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
        ResourceChangeRole Role(string key) => new(key, "games", key, "Delivery", 1, 3, "Next increment",
            ["work.execution.run"], false, owner, null);
        var baseline = new ResourceChangeRequestResponse(Guid.NewGuid(), org, owner, install, manager, Guid.NewGuid(), Guid.Empty,
            "First playable", "Staff the approved work", 4, [Role("game-producer"), Role("game-engineer")], [], [], [], null,
            "Approved", "Delivered", null, DateTimeOffset.UtcNow.AddDays(-1), null) { TeamId = team, WorkstreamId = project };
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
        var requests = new List<ResourceChangeRequestResponse> { baseline, returned };
        // Retained fields from the failed judgment. The historical rationale remains evidence only.
        var priorReply = new {
            canSupportRequest = false,
            rationale = followUp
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
        Seed(key, new { target = task.Id, episode = 9, open = true, reviewedBasis = "before", disposition = "Escalate" });
        Seed("video-game/producer/portfolio", new Production.ProducerOperatingState
            { PlanningCycles = new Dictionary<Guid, Production.ProducerPlanningCycleState> { [project] = cycle } });
        int retries = 0, decisions = 0, answers = 0, judgments = 0;
        var basis = "before";
        using var http = new HttpClient();
        async Task<object> Model(JsonElement input, CancellationToken ct)
        {
            var messages = input.GetProperty("messages").EnumerateArray().Select(m => new {
                role = m.GetProperty("role").GetString(), content = m.GetProperty("text").GetString() }).ToArray();
            var producer = messages[0].content!.Contains("proposed role");
            if (producer)
            {
                answers++;
                Assert.Contains("GAME-13", messages[1].content);
                Assert.Contains("independent evidence check only", messages[1].content);
            }
            else
            {
                judgments++;
                Assert.Contains("Independently assess", messages[0].content);
                Assert.Contains("platform.artifact.read.v1", messages[1].content);
            }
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
                Task.FromResult(new WorkRecoveryFacts(task.Id, owner, install, board, "capability.conflict", PersonalTodoCapabilities.Defer,
                    "Unknown", basis, "The owner's implementation changed. No additional grants.")))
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
                (_, _) => Task.FromResult(Empty<WorkstreamDetail>() with { Id = project, Name = "Prism Breaker" }))
            .RegisterCapability<WorkBoardReference, WorkBoardDetail>(WorkItemCapabilities.Read,
                (_, _) => Task.FromResult(new WorkBoardDetail(summary, [], items)))
            .RegisterCapability<WorkBoardReference, IReadOnlyList<WorkSprint>>(WorkSprintCapabilities.Read,
                (_, _) => Task.FromResult<IReadOnlyList<WorkSprint>>([sprint]))
            .RegisterCapability<TeamRosterV2Request, TeamRosterV2Response>(PlatformCapabilities.TeamRosterReadV2,
                (_, _) => Task.FromResult(new TeamRosterV2Response(roster, project)))
            .RegisterCapability<ReviseWorkItemPlanningRequest, WorkItem>(WorkItemCapabilities.RevisePlanning, (r, _) => {
                Assert.False(lead);
                Assert.Equal(items[1].Id, r.ItemId);
                Assert.Null(r.StageAssignments);
                Assert.Equal(JsonSerializer.Serialize(items[1].ProposalProvenance), JsonSerializer.Serialize(r.ProposalProvenance));
                var quality = Assert.Single(r.Planning.DelegationRecommendations, d => d.StageKey == "quality");
                Assert.Contains("platform.artifact.read.v1", quality.RequiredCapabilityKeys);
                changes++;
                return Task.FromResult(items[1] = items[1] with { Planning = r.Planning, Revision = items[1].Revision + 1,
                    PlanningRevision = items[1].PlanningRevision + 1 });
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
                    Assert.Contains("GAME-13", role.Purpose);
                    Assert.Contains("GAME-14", role.Purpose);
                    Assert.DoesNotContain(items[1].Title, role.Purpose);
                    Assert.Contains("work.item.read", role.RequiredCapabilities);
                    Assert.Contains("platform.artifact.read.v1", role.RequiredCapabilities);
                    Assert.DoesNotContain("platform.artifact.create.v1", role.RequiredCapabilities);
                    Assert.Contains("compute.execute.v1", role.RequiredCapabilities);
                    Assert.Equal(2, role.Purpose.Split("WorkExecutionOutcomeV1").Length - 1);
                    Assert.DoesNotContain("work.item.comment", role.RequiredCapabilities);
                    if (followUp) Assert.Equal(oldRole.Timing, role.Timing);
                    else if (!live) Assert.Contains("record first", role.Timing);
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
        var sourceEvent = Guid.NewGuid();
        var requestEvent = Guid.NewGuid();
        Infrastructure.Setup.ClaimedAgentWork? recovered = null;
        for (int pass = 0; pass < 2; pass++)
        {
            await Deliver(true, PersonalTodoEvents.Available, new PersonalTodoAvailableEvent(manager, review.BoardId, review.Id), reviewEvent);
            Assert.Equal(1, retries);
            await Deliver(false, PersonalTodoEvents.Available, new PersonalTodoAvailableEvent(owner, task.BoardId, task.Id), sourceEvent);
            Assert.True(changes == 1, $"writes {changes} answers {answers} requests {requests.Count} wait {task.Wait?.Reason}");
            Assert.Equal(author, Assert.Single(items[1].StageAssignments));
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
        Assert.Equal(3, requests.Count);
        Assert.Equal(1, changes);
        Assert.Equal(1, answers);
        Assert.Equal(1, judgments);
    }
}
