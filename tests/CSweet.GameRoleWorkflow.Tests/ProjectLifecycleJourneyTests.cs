extern alias Producer;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Gabriel = Producer::CSweet.Agent.Producer.VideoGame;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class ProjectLifecycleJourneyTests
{
    private const string Pitch = "Return the ball to break a tile";
    private const string Commit = "40262e3eaeddf83c2c2a37f670e4fe068f5d36b7";

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("ticket", "Approved")]
    [InlineData("sprint", "Approved")]
    [InlineData("missing", "Pending")]
    [InlineData("owner", "Submitted")]
    [InlineData("correction", "ChangesRequired")]
    [InlineData("hold", "Pending")]
    [InlineData("legacy", "Pending")]
    public Task Completed_work_reviews_only_current_evidence_once_across_restart(string scenario, string expected) =>
        CheckGateReviewAsync(scenario, expected, false);

    private sealed class LiveGateTheoryAttribute : TheoryAttribute
    {
        public LiveGateTheoryAttribute()
        {
            if (new[] { "URL", "MODEL", "OUTPUT_TOKENS" }.Any(s =>
                    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_GATE_" + s))))
                Skip = "Configure CSWEET_GATE_URL, CSWEET_GATE_MODEL and CSWEET_GATE_OUTPUT_TOKENS for live gate judgment.";
        }
    }

    [LiveGateTheory, Trait("Category", "AgentHarness")]
    [InlineData("ticket", "Approved")]
    [InlineData("missing", "Pending")]
    [InlineData("legacy", "Pending")]
    public Task Live_manager_selects_and_reviews_demo_gates(string scenario, string expected) =>
        CheckGateReviewAsync(scenario, expected, true);

    private static async Task CheckGateReviewAsync(string scenario, string expected, bool live)
    {
        await using var studio = new FreshTeamSprintPlatform();
        var (build, evaluation) = await SeedAsync(studio);
        var db = studio.Db;
        var project = await db.Workstreams.SingleAsync();
        var actor = studio.Gabriel.OrganizationUserId;
        var now = DateTimeOffset.UtcNow;
        project.LifecycleStage = "prototype";
        project.Outcome = "Private prototype only. Return the ball and clear a tile. No production, release, or launch.";
        project.SuccessCriteriaJson = """["A playtest demonstrates a ball rebound and tile removal in the playable build."]""";
        var envelope = await db.WorkstreamAuthorityEnvelopes.SingleAsync();
        envelope.AgentAuthorizedActionKeysJson = scenario == "legacy" ? """["work-planning","gate-submit"]""" :
            """["work-planning","gate-submit","gate-review","gate-build:video-game.runnable-build.v1","gate:prototype-validated:decide"]""";
        var all = await db.WorkstreamGates.ToListAsync();
        var prototype = all.Single(g => g.LifecycleStage == "prototype");
        if (scenario != "legacy")
            foreach (var other in all.Where(g => g != prototype)) other.Status = "NotApplicable";
        if (scenario == "owner") prototype.RequiredReviewerRoleKeysJson = """["human-owner"]""";
        if (scenario == "missing") (await db.EvaluationSessions.SingleAsync()).EvidenceJson = "[]";
        if (scenario == "correction")
        {
            prototype.Status = "ChangesRequired";
            prototype.DecisionRationale = "Verify input on the corrected build.";
            await db.SaveChangesAsync();
            var review = await new WorkstreamGateReviewService(db, TimeProvider.System).ReadAsync(project, actor, [prototype], default);
            prototype.EvidenceJson = JsonSerializer.Serialize(review[prototype.Id].Available.Select(x => x.Reference));
        }
        (await db.WorkstreamTeamAssignments.SingleAsync()).EndsAt = now;
        var sprint = new CSweet.Domain.WorkManagement.WorkSprint { Id = Guid.NewGuid(), BoardId = studio.Board, Name = "Test slice", OrganizationId = studio.Organization,
            Status = WorkSprintStatus.Completed, CompletedAt = now };
        db.WorkSprints.Add(sprint);
        var ticket = new WorkTask { Id = Guid.NewGuid(), OrganizationId = studio.Organization, BoardId = studio.Board,
            Title = "Demonstrate tile removal", SprintId = sprint.Id, Status = WorkTaskStatus.Completed, UpdatedAt = now };
        db.CoreWorkTasks.Add(ticket);
        await db.SaveChangesAsync();
        var runtime = new AgentTestRuntime();
        studio.Connect(runtime, studio.Gabriel);
        studio.ConnectLifecycle(runtime);
        var state = new OperatingStateFixture(runtime);
        state.Seed("video-game/producer/portfolio", new Gabriel.ProducerOperatingState { LastWeeklyDigestAt = now });
        var endpoint = live ? await CheckpointModelEndpoint.OpenAsync(db, studio.Gabriel, studio.Organization, actor, "CSWEET_GATE") : null;
        var calls = 0;
        runtime.RegisterCapability<WorkBoardListRequest, IReadOnlyList<WorkBoardSummary>>(WorkBoardCapabilities.Read,
                (_, _) => Task.FromResult<IReadOnlyList<WorkBoardSummary>>([]))
            .RegisterCapability<ReadManagementIncidents, ManagementIncidentPage>(ProjectHealthCapabilities.Incidents,
                (_, _) => Task.FromResult(new ManagementIncidentPage([], null)))
            .RegisterCapability<ClaimPersonalTodoItemRequest, PersonalTodoClaim>(PersonalTodoCapabilities.Claim,
                (_, _) => Task.FromResult(new PersonalTodoClaim(null)))
            .RegisterCapability<JsonElement, PersonalTodoDirectory>(PersonalTodoCapabilities.Read,
                (_, _) => Task.FromResult(new PersonalTodoDirectory([], actor)))
            .RegisterCapability<JsonElement, JsonElement>("platform.management.status-report.v1",
                (_, _) => Task.FromResult(JsonSerializer.SerializeToElement(new { })))
            .RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, async (request, token) =>
            {
                calls++;
                if (endpoint != null) return JsonSerializer.SerializeToElement(new { role = "assistant",
                    text = await endpoint.GenerateTextAsync(request, token) });
                if (scenario != "legacy")
                {
                    Assert.Contains(ticket.Title, request.GetRawText());
                    Assert.Contains(sprint.Name, request.GetRawText());
                }
                var reply = scenario == "legacy"
                    ? """{"gateScope":{"preProduction":false,"prototype":true,"verticalSlice":false,"production":false,"alpha":false,"beta":false,"releaseCandidate":false,"launch":false,"stabilization":false},"rationale":"Private demo only."}"""
                    : JsonSerializer.Serialize(new { assessments = new[] { new { ready = scenario != "hold",
                        reason = scenario == "hold" ? "Verify bounce direction." : "The playtest demonstrates a cleared tile." } } });
                return JsonSerializer.SerializeToElement(new { role = "assistant", text = reply });
            });
        var identity = new AgentIdentity(actor.ToString(), "Producer", null, "game-producer", null, [], null, null, null);
        var isSprint = scenario != "ticket";
        var hint = new GenericResourceEvent(Guid.NewGuid(), now,
            new(studio.Organization, studio.Project, studio.Team, studio.Board, null, null, null, Guid.NewGuid(), null, null),
            isSprint ? "Sprint" : "WorkItem", isSprint ? sprint.Id : ticket.Id, 1, "work", "completed", JsonSerializer.SerializeToElement(new { }));
        for (int pass = 0; pass < 2; pass++)
        {
            db.ChangeTracker.Clear();
            var agent = new Gabriel.SpecialistAgent();
            await agent.ExecuteCapabilityAsync(new(Guid.NewGuid(), AgentConfigurationCapabilities.Update,
                JsonSerializer.SerializeToElement(new UpdateAgentConfigurationRequest(new Dictionary<string, JsonElement> {
                    ["llmProviderId"] = JsonSerializer.SerializeToElement(actor), ["llmModel"] = JsonSerializer.SerializeToElement(endpoint?.Model ?? "test")
                }))), runtime.CreateContext(identity: identity), default);
            var host = new AgentTestHost(agent, runtime, identity, studio.Organization.ToString());
            var result = await host.DeliverEventAsync(isSprint ? WorkstreamEventNames.SprintChangedV1 : WorkstreamEventNames.WorkItemChangedV1,
                hint, hint.EventId);
            Assert.True(result.Succeeded, result.Error);
            var saved = await db.WorkstreamGates.AsNoTracking().SingleAsync(g => g.Id == prototype.Id);
            Assert.Equal(expected, saved.Status);
            if (scenario == "legacy")
                Assert.Single(db.ActionProposals.Where(a => a.ActionType == "workstream.change.v1"));
            else if (expected is "Pending" or "ChangesRequired")
                Assert.Contains(scenario switch { "missing" => "playtest", "hold" => "bounce", _ => "Revised evidence" }, saved.SubmissionSummary);
            else
            {
                var evidence = JsonSerializer.Deserialize<EvidenceReference[]>(saved.EvidenceJson, JsonSerializerOptions.Web)!;
                Assert.Contains(evidence, x => x.ResourceId == build.Id && x.Digest == Commit);
                Assert.Contains(evidence, x => x.ResourceId == evaluation.Id);
                Assert.Equal(actor, saved.SubmittedByOrganizationUserId);
            }
            var events = await db.AgentPlatformEventOutbox.AsNoTracking().ToListAsync();
            Assert.Equal(expected is "Submitted" or "Approved" ? 1 : 0, events.Count(e => e.EventType == WorkstreamEventNames.GateRequestedV1));
            Assert.Equal(expected == "Approved" ? 1 : 0, events.Count(e => e.EventType == WorkstreamEventNames.GateDecidedV1));
            Assert.InRange(calls, 1, live ? 2 : 1);
        }
    }

    [Fact]
    public async Task Owner_can_scope_a_retained_plan_without_erasing_reviews_or_skipping_reserved_stages()
    {
        await using var studio = new FreshTeamSprintPlatform();
        await SeedAsync(studio);
        var db = studio.Db;
        var project = await db.Workstreams.SingleAsync();
        var envelope = await db.WorkstreamAuthorityEnvelopes.SingleAsync();
        envelope.AgentAuthorizedActionKeysJson = """["work-planning","gate-submit"]""";
        var target = await db.WorkstreamGates.SingleAsync(g => g.LifecycleStage == "prototype");
        target.Status = "Approved";
        var manager = await db.CoreOrganizationUsers.SingleAsync(u => u.Id == studio.Gabriel.OrganizationUserId);
        var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = studio.Organization, IsActive = true,
            EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Owner };
        db.CoreOrganizationUsers.Add(owner);
        await db.SaveChangesAsync();
        var plan = new WorkstreamGatePlan(["vision-approved", target.Key], "video-game.runnable-build.v1");
        var change = new WorkstreamChangeProposalRequest(project.Id, project.Revision, "Review scope",
            JsonSerializer.SerializeToElement(new { gatePlan = plan }), "Private demo", "scope");
        var proposal = new ActionProposal { Id = Guid.NewGuid(), OrganizationId = studio.Organization,
            ActionType = "workstream.change.v1", PayloadJson = JsonSerializer.Serialize(new { payload = change,
                profileDefinitionDigest = project.ProfileDefinitionDigest }) };
        var executor = new CSweet.Infrastructure.Core.WorkstreamManagedActionExecutor(db, TimeProvider.System);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => executor.ExecuteAsync(proposal, manager));
        await executor.ExecuteAsync(proposal, owner);
        await db.SaveChangesAsync();
        Assert.Contains("gate:prototype-validated:decide", envelope.AgentAuthorizedActionKeysJson);
        Assert.DoesNotContain("gate:launch-approved:decide", envelope.AgentAuthorizedActionKeysJson);
        Assert.Equal("Approved", target.Status);
        Assert.Equal("Submitted", (await db.WorkstreamGates.SingleAsync(g => g.Key == "vision-approved")).Status);
        Assert.Equal("NotApplicable", (await db.WorkstreamGates.SingleAsync(g => g.LifecycleStage == "pre-production")).Status);
        var service = new WorkstreamLifecycleService(db, TimeProvider.System);
        var advance = new AdvanceWorkstreamLifecycleRequest(project.Id, project.Revision, studio.ProfileDigest,
            "concept", "prototype", target.Id, target.Revision, "sparse");
        envelope.HumanRequiredActionKeysJson = """["pre-production","launch"]""";
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AdvanceAsync(studio.Organization, manager.Id, advance, default));
        envelope.HumanRequiredActionKeysJson = """["launch"]""";
        await db.SaveChangesAsync();
        Assert.True((await service.AdvanceAsync(studio.Organization, manager.Id, advance, default)).Applied);
        Assert.Equal("prototype", project.LifecycleStage);
    }

    [Theory]
    [InlineData("foreign")]
    [InlineData("validation")]
    [InlineData("stale")]
    [InlineData("revoked")]
    public async Task Managed_gate_rechecks_exact_proof_and_delegation_before_approval(string change)
    {
        await using var studio = new FreshTeamSprintPlatform();
        var (build, _) = await SeedAsync(studio);
        var db = studio.Db;
        var project = await db.Workstreams.SingleAsync();
        var actor = studio.Gabriel.OrganizationUserId;
        var authority = await db.WorkstreamAuthorityEnvelopes.SingleAsync();
        authority.AgentAuthorizedActionKeysJson = """["gate-submit","gate-review","gate-build:video-game.runnable-build.v1","gate:prototype-validated:decide"]""";
        await db.SaveChangesAsync();
        var gate = await db.WorkstreamGates.SingleAsync(g => g.LifecycleStage == "prototype");
        var service = new WorkstreamGateReviewService(db, TimeProvider.System);
        var read = (await service.ReadAsync(project, actor, [gate], default))[gate.Id];
        var references = read.Available.Select(e => e.Reference).ToArray();
        Assert.Equal(2, references.Length);
        await service.ValidateAsync(project, gate, actor, references, false, false, default);
        switch (change)
        {
            case "foreign": (await db.DeliveryBuilds.SingleAsync()).WorkstreamId = Guid.NewGuid(); break;
            case "validation": db.DeliveryValidations.Add(new() { Id = Guid.NewGuid(), OrganizationId = studio.Organization,
                WorkstreamId = project.Id, BuildId = build.Id, Status = "Blocked" }); break;
            case "stale": (await db.EvaluationSessions.SingleAsync()).Revision++; break;
            case "revoked": authority.HumanRequiredActionKeysJson = """["gate:prototype-validated:decide"]"""; break;
        }
        await db.SaveChangesAsync();
        var error = await Record.ExceptionAsync(() => service.ValidateAsync(project, gate, actor, references, true, false, default));
        Assert.True(error is DbUpdateConcurrencyException or UnauthorizedAccessException, error?.ToString());
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("periodic", "prototype")]
    [InlineData("startup", "prototype")]
    [InlineData("recovered", "prototype")]
    [InlineData("evaluation", "prototype")]
    [InlineData("url-only", "pre-production")]
    [InlineData("wrong-commit", "pre-production")]
    [InlineData("blocked", "pre-production")]
    public async Task Retained_game_reconciles_verified_phases_once_after_restart(string scenario, string expected)
    {
        await using var studio = new FreshTeamSprintPlatform();
        var (build, evaluation) = await SeedAsync(studio);
        var db = studio.Db;
        var actor = studio.Gabriel.OrganizationUserId;
        var now = DateTimeOffset.UtcNow;
        var runtime = new AgentTestRuntime();
        studio.Connect(runtime, studio.Gabriel);
        studio.ConnectLifecycle(runtime);
        var state = new OperatingStateFixture(runtime);
        state.Seed("video-game/producer/portfolio", new Gabriel.ProducerOperatingState
        {
            LastWeeklyDigestAt = now,
            AcceptedHandoffs = new Dictionary<Guid, Gabriel.ProducerAcceptedHandoff>
            {
                [studio.Project] = new(studio.Project, studio.PitchId, studio.RevisionId, FreshTeamSprintPlatform.Digest(Pitch),
                    "brief", Guid.NewGuid(), studio.PackageId, 1, now)
            }
        });
        var attention = scenario switch
        {
            "periodic" => AgentAttentionReasons.Periodic, "startup" => AgentAttentionReasons.Startup,
            "recovered" => AgentAttentionReasons.Recovered, _ => null
        };
        if (attention != null)
        {
            // No active team / planning callback is necessary to discover an earlier verified delivery.
            (await db.WorkstreamTeamAssignments.SingleAsync()).EndsAt = now;
            await db.SaveChangesAsync();
        }
        runtime.RegisterCapability<ReadEvaluationSessionRequest, IReadOnlyList<EvaluationSession>>(PlatformCapabilities.EvaluationRead,
                (_, _) => Task.FromResult<IReadOnlyList<EvaluationSession>>(scenario == "url-only" ? [] :
                    [scenario == "wrong-commit" ? evaluation with { Evidence = [evaluation.Evidence[0] with { Digest = "older" }] } : evaluation]))
            .RegisterCapability<ReadBuildV2Request, IReadOnlyList<DeliveryBuildV2>>(PlatformCapabilities.BuildRead,
                (_, _) => Task.FromResult<IReadOnlyList<DeliveryBuildV2>>([build]))
            .RegisterCapability<ReadValidationRequest, IReadOnlyList<DeliveryValidation>>(PlatformCapabilities.ValidationRead,
                (_, _) => Task.FromResult<IReadOnlyList<DeliveryValidation>>(scenario == "blocked"
                    ? [new(Guid.NewGuid(), studio.Project, build.Id, "qa", "Blocked", "Retry", [], [], now, now)] : []))
            .RegisterCapability<WorkBoardListRequest, IReadOnlyList<WorkBoardSummary>>(WorkBoardCapabilities.Read,
                (_, _) => Task.FromResult<IReadOnlyList<WorkBoardSummary>>([]))
            .RegisterCapability<ReadManagementIncidents, ManagementIncidentPage>(ProjectHealthCapabilities.Incidents,
                (_, _) => Task.FromResult(new ManagementIncidentPage([], null)))
            .RegisterCapability<ClaimPersonalTodoItemRequest, PersonalTodoClaim>(PersonalTodoCapabilities.Claim,
                (_, _) => Task.FromResult(new PersonalTodoClaim(null)))
            .RegisterCapability<JsonElement, PersonalTodoDirectory>(PersonalTodoCapabilities.Read,
                (_, _) => Task.FromResult(new PersonalTodoDirectory([], actor)));
        var identity = new AgentIdentity(actor.ToString(), "Producer", null, "game-producer", null, [], null, null, null);
        var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), attention ?? AgentAttentionReasons.StateChanged);
        var hint = new GenericResourceEvent(Guid.NewGuid(), now,
            new(studio.Organization, studio.Project, studio.Team, studio.Board, null, null, null, Guid.NewGuid(), null, null),
            "evaluation", evaluation.Id, 500, evaluation.TypeKey, "completed", JsonSerializer.SerializeToElement(new { }));
        var initial = await db.Workstreams.AsNoTracking().SingleAsync();
        for (var delivery = 0; delivery < 2; delivery++)
        {
            db.ChangeTracker.Clear();
            var host = new AgentTestHost(new Gabriel.SpecialistAgent(), runtime, identity, studio.Organization.ToString());
            var result = attention != null
                ? await host.DeliverEventAsync(AgentAttentionEvents.ReviewDue, wake, wake.ReviewId)
                : await host.DeliverEventAsync(WorkstreamEventNames.EvaluationCompletedV1, hint, hint.EventId);
            Assert.True(result.Succeeded, result.Error);
            var project = await db.Workstreams.AsNoTracking().SingleAsync();
            Assert.Equal(expected, project.LifecycleStage);
            Assert.Equal(initial.Status, project.Status);
            var count = expected == "prototype" ? 2 : 1;
            Assert.Equal(initial.Revision + count, project.Revision);
            var receipts = await db.DurableMutationReceipts.Where(r => r.ResourceKey == $"workstream-lifecycle:{studio.Project:N}").ToListAsync();
            Assert.Equal(count, receipts.Select(r => r.MutationKey).Distinct().Count());
            Assert.All(receipts, r => Assert.Equal(actor, r.PrincipalId));
            var events = (await db.AgentPlatformEventOutbox.Where(e => e.EventType == WorkstreamEventNames.ChangedV2).ToListAsync())
                .Select(e => JsonSerializer.Deserialize<GenericResourceEvent>(e.DataJson, JsonSerializerOptions.Web)!)
                .Where(e => e.Action == "lifecycle.advanced").OrderBy(e => e.Revision).ToArray();
            Assert.Equal(count, events.Length);
            Assert.All(events, e => Assert.Equal(studio.Project, e.AggregateId));
            Assert.Equal("pre-production", events[0].Metadata.GetProperty("toStage").GetString());
            if (count == 2) Assert.Equal(build.Id, events[1].Metadata.GetProperty("evaluatedBuild").GetProperty("buildId").GetGuid());
            Assert.DoesNotContain(db.WorkstreamGates, g => g.Status == "Approved");
            Assert.Empty(studio.SprintCommands);
        }
    }

    [Theory]
    [InlineData("replay")]
    [InlineData("manager")]
    [InlineData("revoked")]
    [InlineData("closed")]
    [InlineData("outdated")]
    [InlineData("profile")]
    [InlineData("gate")]
    [InlineData("skip")]
    [InlineData("reserved")]
    [InlineData("expired")]
    [InlineData("undelegated")]
    [InlineData("before-approval")]
    [InlineData("conflicting-evidence")]
    [InlineData("wrong-type")]
    [InlineData("duplicate-build-proof")]
    [InlineData("rejected")]
    [InlineData("stale-package")]
    [InlineData("failed-validation")]
    [InlineData("foreign-build")]
    [InlineData("stale-evaluation")]
    [InlineData("mismatched-evidence")]
    public async Task Headquarters_rechecks_authority_and_proof_and_binds_the_exact_receipt(string scenario)
    {
        await using var studio = new FreshTeamSprintPlatform();
        var (build, evaluation) = await SeedAsync(studio);
        var db = studio.Db;
        var project = await db.Workstreams.SingleAsync();
        project.LifecycleStage = "pre-production";
        var gate = await db.WorkstreamGates.SingleAsync(g => g.LifecycleStage == "prototype");
        var actor = studio.Gabriel.OrganizationUserId;
        var request = new AdvanceWorkstreamLifecycleRequest(project.Id, project.Revision, studio.ProfileDigest,
            "pre-production", "prototype", gate.Id, gate.Revision, "same-request")
        { EvaluatedBuild = new(studio.PackageId, 1, build.Id, Commit, evaluation.Id, evaluation.Revision) };
        switch (scenario)
        {
            case "manager": actor = studio.Victor.OrganizationUserId; break;
            case "revoked": (await db.ProjectParticipants.SingleAsync(p => p.OrganizationUserId == actor)).RemovedAt = DateTimeOffset.UtcNow; break;
            case "closed": project.Status = WorkstreamStatus.Completed; break;
            case "outdated": project.Revision++; break;
            case "profile": request = request with { ProfileDefinitionDigest = "stale" }; break;
            case "gate": gate.Revision++; break;
            case "skip": request = request with { ToStage = "vertical-slice" }; break;
            case "reserved": (await db.WorkstreamAuthorityEnvelopes.SingleAsync()).HumanRequiredActionKeysJson = """["prototype"]"""; break;
            case "expired": (await db.WorkstreamAuthorityEnvelopes.SingleAsync()).ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1); break;
            case "undelegated": (await db.WorkstreamAuthorityEnvelopes.SingleAsync()).AgentAuthorizedActionKeysJson = "[]"; break;
            case "before-approval": (await db.EvaluationSessions.SingleAsync()).UpdatedAt = DateTimeOffset.UnixEpoch; break;
            case "conflicting-evidence": (await db.EvaluationSessions.SingleAsync()).EvidenceJson =
                JsonSerializer.Serialize(new[] { evaluation.Evidence[0], evaluation.Evidence[0] with { Status = "Failed" } }); break;
            case "wrong-type": (await db.EvaluationSessions.SingleAsync()).TypeKey = "video-game.runnable-build.v1"; break;
            case "duplicate-build-proof":
                project.LifecycleStage = "prototype";
                var next = await db.WorkstreamGates.SingleAsync(g => g.LifecycleStage == "vertical-slice");
                request = request with { FromStage = "prototype", ToStage = "vertical-slice", GateId = next.Id };
                break;
            case "rejected": gate.Status = "Rejected"; break;
            case "stale-package": (await db.CoreArtifacts.SingleAsync(a => a.Id == studio.PitchId)).AcceptedRevisionId = Guid.NewGuid(); break;
            case "failed-validation": db.DeliveryValidations.Add(new() { Id = Guid.NewGuid(), OrganizationId = studio.Organization,
                WorkstreamId = project.Id, BuildId = build.Id, Status = "Failed" }); break;
            case "foreign-build": (await db.DeliveryBuilds.SingleAsync()).WorkstreamId = Guid.NewGuid(); break;
            case "stale-evaluation": (await db.EvaluationSessions.SingleAsync()).Revision++; break;
            case "mismatched-evidence": (await db.EvaluationSessions.SingleAsync()).EvidenceJson = "[]"; break;
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Task<MutationResponse> Submit(AdvanceWorkstreamLifecycleRequest command) =>
            new WorkstreamLifecycleService(db, TimeProvider.System).AdvanceAsync(studio.Organization, actor, command, default);
        if (scenario == "replay")
        {
            var accepted = await Submit(request);
            db.ChangeTracker.Clear();
            Assert.Equal(accepted, await Submit(request));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Submit(request with { ToStage = "vertical-slice" }));
        }
        else
        {
            var error = await Record.ExceptionAsync(() => Submit(request));
            Assert.True(error is InvalidOperationException or DbUpdateConcurrencyException or UnauthorizedAccessException, error?.ToString());
        }
        var count = scenario == "replay" ? 1 : 0;
        Assert.Equal(project.Revision + count, (await db.Workstreams.AsNoTracking().SingleAsync()).Revision);
        Assert.Equal(count, await db.DurableMutationReceipts.CountAsync(r => r.MutationKey == request.IdempotencyKey));
        Assert.Equal(count, await db.AgentPlatformEventOutbox.CountAsync(e => e.EventType == WorkstreamEventNames.ChangedV2));
    }

    private static async Task<(DeliveryBuildV2, EvaluationSession)> SeedAsync(FreshTeamSprintPlatform studio)
    {
        await studio.OpenAsync(Pitch);
        var db = studio.Db;
        var project = await db.Workstreams.SingleAsync();
        project.LifecycleStage = "concept";
        project.SourceProposalId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        db.ActionProposals.Add(new() { Id = project.SourceProposalId.Value, OrganizationId = studio.Organization,
            ActionType = "workstream.create.v2", Status = ProposalStatus.Approved });
        db.WorkstreamAuthorityEnvelopes.Add(new() { Id = Guid.NewGuid(), OrganizationId = studio.Organization, WorkstreamId = project.Id,
            HumanRequiredActionKeysJson = """["launch","sunset"]""", AgentAuthorizedActionKeysJson = """["work-planning","evaluation"]""" });
        var definition = JsonSerializer.Deserialize<JsonElement>((await db.WorkstreamProfileDefinitions.SingleAsync()).DefinitionJson);
        var position = 0;
        foreach (var row in definition.GetProperty("milestones").EnumerateArray())
        {
            var milestone = new WorkstreamMilestoneRecord { Id = Guid.NewGuid(), OrganizationId = studio.Organization, WorkstreamId = project.Id,
                LifecycleStage = row.GetProperty("stage").GetString()!, Key = row.GetProperty("key").GetString()!, Position = position++,
                RequiredEvidenceTypeKeysJson = row.GetProperty("requiredEvidenceTypeKeys").GetRawText(),
                RequiredReviewerRoleKeysJson = row.GetProperty("requiredReviewerRoleKeys").GetRawText() };
            db.WorkstreamMilestones.Add(milestone);
            var gate = new WorkstreamGateRecord { Id = Guid.NewGuid(), OrganizationId = studio.Organization, WorkstreamId = project.Id,
                Key = milestone.Key, MilestoneId = milestone.Id, LifecycleStage = milestone.LifecycleStage,
                RequiredEvidenceTypeKeysJson = milestone.RequiredEvidenceTypeKeysJson, RequiredReviewerRoleKeysJson = milestone.RequiredReviewerRoleKeysJson };
            if (gate.Key == "vision-approved")
            {
                gate.Status = "Submitted";
                gate.SubmittedAt = now;
                gate.EvidenceJson = JsonSerializer.Serialize(new[] { new EvidenceReference("artifact", studio.PitchId,
                    studio.RevisionId, FreshTeamSprintPlatform.Digest(Pitch), "video-game.vision.v1", "Accepted") });
            }
            db.WorkstreamGates.Add(gate);
        }
        var report = JsonSerializer.SerializeToElement(new { observed = "The ball rebounded and removed a tile." });
        var build = JsonSerializer.Deserialize<DeliveryBuildV2>("{}")! with
        {
            Id = Guid.NewGuid(), WorkstreamId = project.Id, RepositoryId = studio.Repository, Status = "Succeeded",
            SourceRevision = Commit, Outputs = [new("index.html", "hash", 18, "text/html", "web")], Configuration = report,
            Provenance = new("node", "1", "d", "image", report, "lock", ["build"], Commit, "manifest", [])
        };
        var evaluation = new EvaluationSession(Guid.NewGuid(), project.Id, build.Id, "video-game.playtest.v1", report, "team",
            "Completed", report, [new("build", build.Id, null, Commit, "browser-interaction", "Passed")], 2, now, now);
        db.DeliveryBuilds.Add(new() { Id = build.Id, OrganizationId = studio.Organization, WorkstreamId = project.Id,
            SourceRevision = Commit, Status = build.Status, RepositoryId = studio.Repository,
            OutputsJson = JsonSerializer.Serialize(build.Outputs), ProvenanceJson = JsonSerializer.Serialize(build.Provenance) });
        db.EvaluationSessions.Add(new() { Id = evaluation.Id, OrganizationId = studio.Organization, WorkstreamId = project.Id,
            BuildId = build.Id, Status = evaluation.Status, TypeKey = evaluation.TypeKey, Revision = evaluation.Revision,
            EvidenceJson = JsonSerializer.Serialize(evaluation.Evidence), ReportJson = report.GetRawText(), UpdatedAt = now });
        await db.SaveChangesAsync();
        return (build, evaluation);
    }
}
