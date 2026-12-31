using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

[Trait("Category", "AgentHarness")]
public sealed class WorkOutcomeTests
{
    private static readonly JsonSerializerOptions Web = JsonSerializerOptions.Web;
    private static readonly Guid Org = Guid.NewGuid(), Project = Guid.NewGuid(), First = Guid.NewGuid(), Second = Guid.NewGuid();
    private readonly DbContextOptions<CSweetDbContext> options = new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    private async Task<CSweetDbContext> Seed()
    {
        var db = new CSweetDbContext(options);
        foreach (var person in new[] { First, Second })
            db.CoreOrganizationUsers.Add(new() { Id = person, OrganizationId = Org, AgentInstallationId = person,
                DisplayName = "Manager", EmployeeType = EmployeeType.Agent, IsActive = true });
        db.Workstreams.Add(new() { Id = Project, OrganizationId = Org, AccountableManagerOrganizationUserId = First,
            Name = "Arcade", Status = WorkstreamStatus.Active, Outcome = "Playable game", ProfileKey = "arcade",
            ProfileVersion = 1, ProfileDefinitionDigest = "approved", LifecycleStage = "Delivery",
            SuccessCriteriaJson = """["Preserve the score","Support keyboard controls"]""" });
        db.WorkstreamProfileDefinitions.Add(new() { Id = Guid.NewGuid(), Key = "arcade", Version = 1,
            MetadataSchemaJson = "{}", DefinitionDigest = "approved",
            DefinitionJson = """{"lifecycle":{"stages":[{"key":"Delivery"},{"key":"Completed"},{"key":"Cancelled"}],"transitions":[{"from":"Delivery","to":"Completed"},{"from":"Delivery","to":"Cancelled"}]}}""" });
        await db.SaveChangesAsync();
        return db;
    }

    private static async Task<CapabilityResult> Invoke(CSweetDbContext db, Guid actor, string capability, object body, bool granted = true)
    {
        var handler = new WorkstreamGovernanceCapabilityHandler(db, new TestAuditEventWriter(), new AgentEmployeeIdentityResolver(db), TimeProvider.System);
        var session = new AgentSession("session", "project-observer", actor.ToString(), Org.ToString(), "runtime", "tick",
            new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), granted ? new HashSet<string> { capability } : new HashSet<string>(), 1));
        var request = new RequestCapability { RequestId = "outcomes", Capability = capability,
            Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(body, Web)) };
        await foreach (var response in handler.HandleAsync(session, request, default)) return response;
        throw new InvalidOperationException("Missing response.");
    }

    private sealed class Observer : CSweetAgentBase
    {
        public override string AgentId => "project.observer";
        public override string Version => "1.0.0";
        public WorkOutcomePage? Page;
        public WorkOutcomeReceipt? Receipt;
        protected override async Task<AgentWorkResult> ExecuteCapabilityCoreAsync(
            AgentCapabilityRequest request, AgentRuntimeContext context, CancellationToken token)
        {
            if (request.Arguments.TryGetProperty("changes", out _))
                Receipt = await context.Platform.ReconcileWorkOutcomesAsync(request.Arguments.Deserialize<ReconcileWorkOutcomesRequest>(Web)!, token);
            Page = await context.Platform.ReadAllWorkOutcomesAsync(Project, token: token);
            return AgentWorkResult.Success(new { Page.Total });
        }
    }

    private async Task<Observer> Deliver(Guid actor, object payload)
    {
        await using var db = new CSweetDbContext(options);
        var runtime = new AgentTestRuntime();
        foreach (var capability in new[] { WorkstreamCapabilityNames.ReadOutcomesV1, WorkstreamCapabilityNames.ReconcileOutcomesV1 })
            runtime.RegisterCapability<JsonElement, JsonElement>(capability, async (request, _) =>
            {
                var reply = await Invoke(db, actor, capability, request);
                Assert.True(reply.Succeeded, reply.Error);
                return JsonSerializer.Deserialize<JsonElement>(reply.Payload.Span);
            });
        var observer = new Observer();
        var result = await new AgentTestHost(observer, runtime).ExecuteCapabilityAsync("inspect", payload);
        Assert.True(result.Succeeded, result.Error);
        return observer;
    }

    [Fact]
    public async Task X2_direct_publication_requires_the_reviewed_item_on_the_current_basis()
    {
        await using var db = await Seed();
        var board=Guid.NewGuid();
        db.WorkBoards.Add(new() { Id=board, OrganizationId=Org, WorkstreamId=Project,
            ManagerOrganizationUserId=First, Key="PLAY", Name="Play" });
        await db.SaveChangesAsync();
        var page=(await Deliver(First,new {})).Page!;
        var session=Guid.NewGuid();
        var keys=new[]{RefinementPublication.ItemKey("test",0),RefinementPublication.ItemKey("test",1)};
        WorkItemPlanningSpecification plan=new(["guide"],["Read the source"],[RefinementPublication.Group(keys)]);
        WorkProposedItem Item(int n) => new(keys[n],WorkProposalAdmission.ContentDigest(
            "Guide "+n,"guide","Task","document",null,[],plan),true);
        WorkProposalReview review=new(board,session,"draft",[Item(0),Item(1)],
            [new("result","Guide",page.Outcomes.Select(o=>o.Key).ToArray(),keys,false)]);
        var command=new ReconcileWorkOutcomesRequest(Project,page.Basis,[],"review"){Proposal=review};
        async Task Publish(int index,string? title=null,bool omitMapping=false)
        {
            await using var writer=new CSweetDbContext(options);
            writer.CoreWorkTasks.Add(new() { Id=Guid.NewGuid(), OrganizationId=Org, BoardId=board, TypeKey="document",
                Title=title??"Guide "+index, Description="guide", IsExecutable=true,
                Kind=WorkItemKind.Task, Status=WorkTaskStatus.Ready,
                ProposalCoordinationSessionId=session, ProposalArtifactDigest="draft", ProposalItemKey=keys[index],
                PlanningSpecificationJson=omitMapping?null:JsonSerializer.Serialize(plan,Web) });
            await writer.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Publish(0));
        Assert.True((await Deliver(First,command)).Receipt!.Applied);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Publish(0,"Different work"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Publish(0,omitMapping:true));
        Assert.Empty(db.CoreWorkTasks);
        await Publish(0);
        var retained=await db.CoreWorkTasks.AsNoTracking().SingleAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>WorkEvidenceOwnership.RequireCompleteAsync(db,retained,default));
        var project=await db.Workstreams.SingleAsync();
        project.Revision++;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Publish(1));
        Assert.Equal(retained.Id,(await db.CoreWorkTasks.AsNoTracking().SingleAsync()).Id);
        Assert.Single(db.WorkOutcomeRecords);
        var refreshed=(await Deliver(First,new {})).Page!;
        Assert.NotEqual(page.Basis,refreshed.Basis);
        Assert.Equal(page.Basis.Digest,refreshed.Basis.Digest);
        var next=command with { Expected=refreshed.Basis,IdempotencyKey="current-review" };
        Assert.False((await Invoke(db,First,WorkstreamCapabilityNames.ReconcileOutcomesV1,next with {
            Proposal=review with {Items=[Item(0) with {ContentDigest="changed"},Item(1)]}
        })).Succeeded);
        var receipt=(await Deliver(First,next)).Receipt!;
        Assert.True(receipt.Applied);
        Assert.Equal(refreshed.Basis,receipt.Basis);
        await Publish(1);
        Assert.Equal(receipt.ReviewedProposalDigest,(await Deliver(First,next)).Receipt!.ReviewedProposalDigest);
        Assert.Equal(page.Basis,(await Deliver(First,command)).Receipt!.Basis);
        var members=await db.CoreWorkTasks.AsNoTracking().ToArrayAsync();
        Assert.Equal(2,members.Length);
        Assert.Equal(retained.Id,Assert.Single(members,t=>t.ProposalItemKey==keys[0]).Id);
        foreach (var member in members) await WorkEvidenceOwnership.RequireCompleteAsync(db,member,default);
        Assert.Equal(new long[]{1,2},await db.WorkOutcomeRecords.OrderBy(r=>r.Revision).Select(r=>r.Revision).ToArrayAsync());
        Assert.Equal(2,await db.AgentPlatformEventOutbox.CountAsync());
        Assert.Equal(2,await db.DurableMutationReceipts.CountAsync());
    }

    [Fact]
    public async Task G2_manager_review_binds_the_current_result_map_once_and_rejects_a_false_merge()
    {
        await using var db = await Seed();
        var board = Guid.NewGuid();
        db.WorkBoards.Add(new() { Id=board, OrganizationId=Org, WorkstreamId=Project,
            ManagerOrganizationUserId=First, Key="PLAY", Name="Play" });
        await db.SaveChangesAsync();
        var page=(await Deliver(First,new {})).Page!;
        var scope=page.Outcomes.Single(x => x.Origin=="outcome");
        var criteria=page.Outcomes.Where(x=>x.Key!=scope.Key).ToArray();
        Assert.Equal(2,criteria.Length);
        WorkProposedResult a=new("a",criteria[0].Statement,[scope.Key,criteria[0].Key],["first"],true);
        WorkProposedResult b=new("b",criteria[1].Statement,[scope.Key,criteria[1].Key],["second"],true);
        WorkProposalReview review=new(board,Guid.NewGuid(),"candidate",
            [new("first","first-body",true),new("second","second-body",true)],[a,b]);
        var command=new ReconcileWorkOutcomesRequest(Project,page.Basis,[],"review"){Proposal=review};
        const string action=WorkstreamCapabilityNames.ReconcileOutcomesV1;
        foreach(var bad in new[] {
            review with { Results=[a,b with {ProposalItemKeys=["first"]}], Items=[review.Items[0]] },
            review with { Results=[a] },
            review with { BoardId=Guid.NewGuid() }
        })
            Assert.False((await Invoke(db,First,action,command with { Proposal=bad })).Succeeded);
        Assert.False((await Invoke(db,Second,action,command)).Succeeded);
        Assert.Empty(db.WorkOutcomeRecords);
        var accepted=(await Deliver(First,command)).Receipt!;
        Assert.True(accepted.Applied);
        Assert.Equal(WorkProposalAdmission.Digest(review),accepted.ReviewedProposalDigest);
        var replay=await Deliver(First,command);
        Assert.Equal(accepted.ReviewedProposalDigest,replay.Receipt!.ReviewedProposalDigest);
        Assert.All(replay.Page!.Outcomes,row=>Assert.Equal("Unverified",row.Status));
        Assert.Single(db.DurableMutationReceipts);
        Assert.Single(db.AgentPlatformEventOutbox);
        Assert.Single(db.WorkOutcomeRecords);
        Assert.False((await Invoke(db,First,action,command with { IdempotencyKey="alter",
            Proposal=review with {ArtifactDigest="other"} })).Succeeded);
        Assert.Single(db.WorkOutcomeRecords);
    }

    [Fact]
    public async Task Coverage_survives_restart_replay_and_reassignment_without_conferring_approval()
    {
        await using var db = await Seed();
        var page = (await Deliver(First, new { })).Page!;
        Assert.True(page.IsComplete);
        Assert.Equal(3, page.Total);
        var key = page.Outcomes.First().Key;
        Assert.Empty(db.WorkOutcomeRecords);
        var command = new ReconcileWorkOutcomesRequest(Project, page.Basis, [new(key, "Awaiting independent evidence")], "link");
        var first = await Deliver(First, command);
        var replay = await Deliver(First, command);
        Assert.Equal(first.Receipt!.Basis, replay.Receipt!.Basis);
        Assert.Equal([key], replay.Receipt.ChangedKeys);
        Assert.Single(db.AgentPlatformEventOutbox);
        Assert.Single(db.DurableMutationReceipts);
        Assert.Single(db.WorkOutcomeRecords.Where(x => x.Key == key));
        var conflict = await Deliver(First, command with { IdempotencyKey = "new" });
        Assert.False(conflict.Receipt!.Applied);
        Assert.Equal(first.Page!.Basis, conflict.Receipt.Basis);
        Assert.False((await Invoke(db, First, WorkstreamCapabilityNames.ReconcileOutcomesV1,
            command with { Changes = [new(key, "Changed content")] })).Succeeded);
        var project = await db.Workstreams.SingleAsync();
        project.AccountableManagerOrganizationUserId = Second;
        project.Revision++;
        await db.SaveChangesAsync();
        Assert.False((await Invoke(db, First, WorkstreamCapabilityNames.ReconcileOutcomesV1, command)).Succeeded);
        var transferred = (await Deliver(Second, new { })).Page!;
        Assert.All(transferred.Outcomes, x => { Assert.Equal(Second, x.AccountableOwnerId); Assert.Equal("Unverified", x.Status); });
        Assert.Equal(command.Changes[0].Rationale, transferred.Outcomes.Single(x => x.Key == key).Coverage!.Rationale);
        var noop = await Deliver(Second, command with { Expected = transferred.Basis, IdempotencyKey = "unchanged" });
        Assert.Empty(noop.Receipt!.ChangedKeys);
        Assert.Single(db.AgentPlatformEventOutbox);
    }

    [Fact]
    public async Task Coverage_requires_scope_and_grant_and_restricted_members_get_an_explicit_gap()
    {
        await using var db = await Seed();
        var read = WorkstreamCapabilityNames.ReadOutcomesV1;
        var request = new ReadWorkOutcomesRequest(Project);
        Assert.False((await Invoke(db, First, read, request, false)).Succeeded);
        Assert.False((await Invoke(db, Second, read, request)).Succeeded);
        var team = Guid.NewGuid();
        db.WorkstreamTeamAssignments.Add(new() { Id = Guid.NewGuid(), WorkstreamId = Project, OrganizationId = Org, TeamId = team });
        db.TeamMemberships.Add(new() { Id = Guid.NewGuid(), TeamId = team, OrganizationId = Org, OrganizationUserId = Second });
        await db.SaveChangesAsync();
        var page = (await Deliver(Second, request)).Page!;
        Assert.False(page.IsComplete);
        Assert.Contains("coverage-restricted", page.IncompleteReasons);
        Assert.All(page.Outcomes, x => Assert.Null(x.Coverage));
        Assert.False((await Invoke(db, Second, read, request with { ApprovedRevision = 1 })).Succeeded);
    }

    [Fact]
    public async Task Paging_rejects_stale_and_malformed_cursors_and_preserves_identical_criteria()
    {
        await using var db = await Seed();
        var project = await db.Workstreams.SingleAsync();
        project.SuccessCriteriaJson = JsonSerializer.Serialize(Enumerable.Repeat("Score", 102));
        await db.SaveChangesAsync();
        var inventory = (await Deliver(First, new { })).Page!;
        Assert.Equal(103, inventory.Total);
        Assert.True(inventory.IsComplete);
        Assert.Equal(103, inventory.Outcomes.Select(x => x.Key).Distinct().Count());
        var service = new WorkOutcomeService(db, TimeProvider.System);
        var request = new ReadWorkOutcomesRequest(Project, PageSize: 1);
        var page = await service.ReadAsync(project, request, true, default);
        Assert.False(page.IsComplete);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ReadAsync(project, request with { Cursor = "1.bad" }, true, default));
        project.Revision++;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ReadAsync(project, request with { Cursor = page.NextCursor }, true, default));
        project.SuccessCriteriaJson = "[";
        var broken = await service.ReadAsync(project, request, true, default);
        Assert.Contains("invalid-criteria", broken.IncompleteReasons);
        Assert.False(broken.IsComplete);
    }

    private static async Task<Guid> Change(CSweetDbContext db, object changes)
    {
        var workstream = await db.Workstreams.SingleAsync();
        var request = new WorkstreamChangeProposalRequest(Project, workstream.Revision, "Change approved requirements",
            JsonSerializer.SerializeToElement(changes), "Update the brief", Guid.NewGuid().ToString("N"));
        var proposal = new ActionProposal { Id = Guid.NewGuid(), OrganizationId = Org, ActionType = "workstream.change.v1",
            Status = ProposalStatus.Approved, PayloadJson = JsonSerializer.Serialize(new { profileDefinitionDigest = "approved", payload = request }, Web) };
        await new WorkstreamManagedActionExecutor(db, TimeProvider.System).ExecuteAsync(proposal, await db.CoreOrganizationUsers.SingleAsync(x => x.Id == First));
        await db.SaveChangesAsync();
        return proposal.Id;
    }

    [Fact]
    public async Task Reordered_scope_split_and_superseded_decision_retain_lineage_and_history()
    {
        await using var db = await Seed();
        var project = await db.Workstreams.SingleAsync();
        var service = new WorkOutcomeService(db, TimeProvider.System);
        Task<WorkOutcomePage> Read(long? approved = null, long? version = null) =>
            service.ReadAsync(project, new(Project, approved, version), true, default);
        var before = await Read();
        await Change(db, new { successCriteria = new[] { "Support keyboard controls", "Preserve the score" } });
        Assert.Equal(before.Outcomes.Select(x => x.Key), (await Read()).Outcomes.Select(x => x.Key));
        var id = await Change(db, new { successCriteria = new[] { "Support keyboard controls", "Keep score on loss", "Keep score on win" } });
        var changed = await Read();
        var old = Assert.Single(changed.Outcomes, x => x.RemovedAt != null);
        Assert.Equal(id, old.ChangeProposalId);
        Assert.Contains("change-needs-disposition", old.Reasons);
        var successors = changed.Outcomes.Where(x => x.IntroducedAt == 3).Select(x => x.Key).ToArray();
        Assert.Equal(2, successors.Length);
        var policy = new WorkOutcomePolicy(old.Key, changed.Basis.Digest, "split", WorkOutcomePolicy.Replace, Successors: successors);
        var decision = new WorkstreamDecisionRecord { Id = Guid.NewGuid(), OrganizationId = Org, WorkstreamId = Project,
            TypeKey = WorkOutcomePolicy.DecisionType, AuthorityRuleKey = WorkOutcomePolicy.Authority,
            Status = DecisionStatuses.Decided, SelectedOptionId = "split", DecidedByOrganizationUserId = Second,
            TypeDataJson = JsonSerializer.Serialize(policy, Web), Revision = 2 };
        db.WorkstreamDecisions.Add(decision);
        await db.SaveChangesAsync();
        var action = new ReconcileWorkOutcomesRequest(Project, changed.Basis,
            [new(old.Key, "Split the approved score check", Decision: new(decision.Id, 2))], "split");
        await service.ReconcileAsync(Org, First, action, default);
        var split = await Read();
        Assert.Equal("Replaced", split.Outcomes.Single(x => x.Key == old.Key).Status);
        Assert.All(split.Outcomes.Where(x => successors.Contains(x.Key)), x => Assert.Contains(old.Key, x.Predecessors));
        decision.SupersededByDecisionId = Guid.NewGuid(); decision.Revision++;
        await db.SaveChangesAsync();
        Assert.Contains("decision-missing-or-stale", (await Read()).Outcomes.Single(x => x.Key == old.Key).Reasons);
        await Change(db, new { successCriteria = new[] { "Preserve the score", "Keep score on loss", "Keep score on win" } });
        var history = await Read(version: 1);
        Assert.True(history.Historical);
        Assert.Equal(Second, history.Outcomes.Single(x => x.Key == old.Key).PolicyOwnerId);
        Assert.Equal(3, (await Read(1)).Total);
        Assert.NotEqual(old.Key, (await Read()).Outcomes.Single(x => x.Statement == old.Statement && x.RemovedAt == null).Key);
    }

    [Fact]
    public async Task Managed_closure_cannot_bypass_final_review_with_a_lifecycle_change()
    {
        await using var db = await Seed();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Change(db, new { lifecycleStage = "Completed" }));
        db.ChangeTracker.Clear();
        Assert.NotEqual(WorkstreamStatus.Completed, (await db.Workstreams.SingleAsync()).Status);
        Assert.Empty(await db.AgentPlatformEventOutbox.ToListAsync());
        Assert.Empty(await db.WorkOutcomeRecords.ToListAsync());
    }

    [Fact]
    public async Task Explicit_cancellation_releases_the_project_without_accepting_a_result()
    {
        await using var db = await Seed();
        await Change(db, new { lifecycleStage = "Cancelled" });
        Assert.Equal(WorkstreamStatus.Cancelled, (await db.Workstreams.SingleAsync()).Status);
        Assert.Empty(await db.WorkOutcomeRecords.Where(x => x.Key == WorkOutcomeService.AcceptanceKey).ToListAsync());
        Assert.Single(await db.AgentPlatformEventOutbox.ToListAsync());
    }

    [Theory]
    [InlineData("work")]
    [InlineData("issue")]
    [InlineData("finding")]
    [InlineData("proposal")]
    [InlineData("decision")]
    [InlineData("source")]
    [InlineData("proof")]
    public async Task Unknown_or_foreign_targets_are_rejected_atomically(string kind)
    {
        await using var db = await Seed();
        var page = (await Deliver(First, new { })).Page!;
        var key = page.Outcomes.First().Key;
        var id = Guid.NewGuid();
        var other = new Workstream { Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid() };
        db.Add(other);
        db.WorkIssueCases.Add(new() { Id = id, OrganizationId = other.OrganizationId, WorkstreamId = other.Id });
        await db.SaveChangesAsync();
        var link = new WorkOutcomeCoverage(key, "Attach evidence");
        link = kind switch
        {
            "work" => link with { WorkItemIds = [id] },
            "issue" => link with { IssueIds = [id] },
            "finding" => link with { FindingIds = [id] },
            "proposal" => link with { ProposalSessionIds = [id] },
            "decision" => link with { Decision = new(id, 1) },
            "source" => link with { Source = new(id, id, "digest") },
            _ => link with { Proofs = [new(id, id, id, "candidate")] }
        };
        var response = await Invoke(db, First, WorkstreamCapabilityNames.ReconcileOutcomesV1,
            new ReconcileWorkOutcomesRequest(Project, page.Basis, [new(page.Outcomes.Last().Key, "Other link"), link], "invalid"));
        Assert.False(response.Succeeded);
        Assert.Empty(db.WorkOutcomeRecords);
        Assert.Empty(db.AgentPlatformEventOutbox);
        Assert.Empty(db.DurableMutationReceipts);
    }

    [Fact]
    public async Task Observing_a_changed_branch_never_recovers_a_promotion_or_queues_a_build()
    {
        await using var f = await HierarchicalDeliveryServiceTests.Fixture.Create(false);
        var repo = Assert.Single(f.Repositories);
        var entry = new WorkDeliveryRepositoryCandidate(repo, "review", "main", "source", "target", "candidate");
        var plan = new CSweet.Domain.WorkManagement.WorkDeliveryPlan
            { Id = Guid.NewGuid(), OrganizationId = f.Org, WorkstreamId = f.Project, ScopeRevision = 1 };
        var execution = new CSweet.Domain.WorkManagement.WorkDeliveryExecution
        {
            Id = Guid.NewGuid(), PlanId = plan.Id, Scope = "Release", ScopeRevision = 1,
            CandidateJson = JsonSerializer.Serialize(new WorkDeliveryCandidate("sample", 1, [entry], []), Web)
        };
        IOutcomeCandidateCheck verifier = f.Service;
        f.Host.SetHead(repo, "review", "source");
        f.Host.SetHead(repo, "main", "target");
        await verifier.CheckAsync(plan, execution, default);
        f.Host.SetHead(repo, "main", "candidate");
        await Assert.ThrowsAsync<InvalidOperationException>(() => verifier.CheckAsync(plan, execution, default));
        Assert.Equal(2, f.Host.BranchCalls);
        Assert.Empty(execution.Promotions);
        Assert.Empty(f.Host.SuccessfulPromotions);
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task Decision_cannot_be_removed_by_relinking_or_reused_for_another_outcome()
    {
        await using var db = await Seed();
        var service = new WorkOutcomeService(db, TimeProvider.System);
        var project = await db.Workstreams.SingleAsync();
        var page = await service.ReadAsync(project, new(Project), true, default);
        var key = page.Outcomes[0].Key;
        var option = new WorkOutcomePolicy(key, page.Basis.Digest, "accepted", WorkOutcomePolicy.Waive);
        db.WorkstreamSupervisionAssignments.Add(new() { Id = Guid.NewGuid(), OrganizationId = Org, WorkstreamId = Project,
            SupervisorOrganizationUserId = Second, RoleKey = "supervisor" });
        await db.SaveChangesAsync();
        var request = new DecisionRequest(Project, WorkOutcomePolicy.DecisionType, "Accept the missing score check for this release?",
            WorkOutcomePolicy.Authority, [new("accepted", "Accept this exception", null), new("declined", "Keep the check", null)],
            "declined", [], null, "The score check is outstanding.", null, "score-policy", JsonSerializer.SerializeToElement(option, Web));
        var proposed = await Invoke(db, First, DecisionCapabilityNames.RequestV1, request);
        Assert.True(proposed.Succeeded, proposed.Error);
        var pending = JsonSerializer.Deserialize<DecisionRecord>(proposed.Payload.Span, Web)!;
        var link = new WorkOutcomeCoverage(key, "Exception requested", Decision: new(pending.Id, pending.Revision));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ReconcileAsync(Org, First,
            new(Project, page.Basis, [link], "waive"), default));
        var choice = new DecideDecisionRequest(pending.Id, pending.Revision, "accepted", "Approved for this limited release.", "scope");
        Assert.False((await Invoke(db, Second, DecisionCapabilityNames.DecideV1, choice)).Succeeded);
        db.WorkstreamAuthorityEnvelopes.Add(new() { Id = Guid.NewGuid(), OrganizationId = Org, WorkstreamId = Project,
            AgentAuthorizedActionKeysJson = JsonSerializer.Serialize(new[] { WorkOutcomePolicy.Authority }) });
        await db.SaveChangesAsync();
        var reply = await Invoke(db, Second, DecisionCapabilityNames.DecideV1, choice);
        Assert.True(reply.Succeeded, reply.Error);
        var decided = JsonSerializer.Deserialize<DecisionRecord>(reply.Payload.Span, Web)!;
        link = link with { Decision = new(decided.Id, decided.Revision) };
        var applied = await Deliver(First, new ReconcileWorkOutcomesRequest(Project, page.Basis, [link], "waive"));
        var receipt = applied.Receipt!;
        var next = applied.Page!;
        Assert.Equal(Second, next.Outcomes.Single(x => x.Key == key).PolicyOwnerId);
        Assert.Equal("Waived", next.Outcomes.Single(x => x.Key == key).Status);
        foreach (var invalid in new[] { link with { Decision = null }, link with { Key = page.Outcomes[1].Key } })
            await Assert.ThrowsAsync<ArgumentException>(() => service.ReconcileAsync(Org, First,
                new(Project, receipt.Basis, [invalid], Guid.NewGuid().ToString("N")), default));
        Assert.Single(db.DurableMutationReceipts);
        Assert.Single(db.AgentPlatformEventOutbox.Where(x => x.EventType == WorkstreamEventNames.ChangedV2));
    }
}
