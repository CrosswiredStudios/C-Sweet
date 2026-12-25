extern alias Producer;

using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.UnitTests;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using GameProducer = Producer::CSweet.Agent.Producer.VideoGame;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class BetweenSprintCorrectionTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public Task Producer_accepts_independent_technical_approval_and_QA_pass_once_after_restart() =>
        DeliveryCorrectionTests.ExerciseCloseoutAsync(reconcile: async (f, original) =>
        {
            var manager = f.Manager.Id;
            var runtime = new AgentTestRuntime();
            _ = new OperatingStateFixture(runtime);
            var resolved = new List<Guid>();
            var board = new WorkBoardSummary(f.Board.Id, "Board", "", false, false, 1, [])
                { ManagerOrganizationUserId = manager, TeamId = f.Board.TeamId, WorkstreamId = f.Project };
            runtime.RegisterCapability<WorkBoardReference, WorkBoardDetail>(WorkItemCapabilities.Read,
                (_, _) => Task.FromResult(new WorkBoardDetail(board, [], [])));
            runtime.RegisterCapability<WorkBoardReference, IReadOnlyList<WorkSprint>>(WorkSprintCapabilities.Read,
                (_, _) => Task.FromResult<IReadOnlyList<WorkSprint>>([]));
            runtime.RegisterCapability<ReadWorkDeliveryPlansRequest, IReadOnlyList<WorkDeliveryPlanResponse>>(
                WorkDeliveryCapabilities.Read, (r, ct) => f.Service.ReadAsync(f.Org, manager, r, ct));
            runtime.RegisterCapability<CoordinateWorkDeliveryCorrectionRequest, WorkDeliveryPlanResponse>(
                WorkDeliveryCapabilities.Correct, async (r, ct) =>
                {
                    var result = await f.Service.CoordinateCorrectionAsync(f.Org, manager, r, ct);
                    resolved.Add(result.Id);
                    return result;
                });
            runtime.RegisterCapability<ReadPortfolioRequest, PortfolioResponse>(PlatformCapabilities.PortfolioRead,
                (_, _) => Task.FromResult(new PortfolioResponse([])));
            runtime.RegisterCapability<WorkBoardListRequest, IReadOnlyList<WorkBoardSummary>>(WorkBoardCapabilities.Read,
                (_, _) => Task.FromResult<IReadOnlyList<WorkBoardSummary>>([]));
            runtime.RegisterCapability<ReadManagementIncidents, ManagementIncidentPage>(ProjectHealthCapabilities.Incidents,
                (_, _) => Task.FromResult(new ManagementIncidentPage([], null)));
            runtime.RegisterCapability<ClaimPersonalTodoItemRequest, PersonalTodoClaim>(PersonalTodoCapabilities.Claim,
                (_, _) => Task.FromResult(new PersonalTodoClaim(null)));
            runtime.RegisterCapability<object, PersonalTodoDirectory>(PersonalTodoCapabilities.Read,
                (_, _) => Task.FromResult(new PersonalTodoDirectory([], manager)));
            var now = DateTimeOffset.UtcNow;
            var identity = new AgentIdentity(manager.ToString(), "Manager", null, "game-producer", null, [], null, null, null)
                { AssignedProject = new(f.Project, "Project", null, f.Board.Id, "Producer", 1, now) };
            var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.Periodic);
            for (var replay = 0; replay < 2; replay++)
            {
                f.Db.ChangeTracker.Clear();
                var host = new AgentTestHost(new GameProducer.SpecialistAgent(), runtime, identity, f.Org.ToString());
                var result = await host.DeliverEventAsync(AgentAttentionEvents.ReviewDue, wake, wake.ReviewId);
                Assert.True(result.Succeeded, result.Error);
                Assert.Equal(original, Assert.Single(resolved));
            }
        });

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Producer_resumes_retained_draft_between_sprints_and_prepares_only_the_replacement_once(bool rejectedTwice)
    {
        await using var f = await HierarchicalDeliveryServiceTests.Fixture.Create(artifact: true);
        var now = DateTimeOffset.UtcNow;
        var manager = f.Manager.Id;
        var project = f.Project;
        var team = f.Board.TeamId!.Value;
        var board = new WorkBoardSummary(f.Board.Id, "Board", "", false, false, 1, [])
            { ManagerOrganizationUserId = manager, TeamId = team, WorkstreamId = project };
        var source = f.Task;
        var request = f.Request();
        var release = request.TicketWorkflows.Single(t => t.Scope == "Release") with { EvidenceItemIds = [source.Id] };
        var review = await f.Db.CoreWorkTasks.SingleAsync(t => t.Id == release.TicketId);
        var planning = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(review.PlanningSpecificationJson!, JsonSerializerOptions.Web)!;
        review.PlanningSpecificationJson = JsonSerializer.Serialize(planning with { DependencyItemIds = [source.Id] }, JsonSerializerOptions.Web);
        await f.Activate(await f.Configure(request with { TicketWorkflows = [release] }));
        await f.CompleteTasks();
        var rejected = await DeliveryCorrectionTests.Reject(f, tasksCompleted: true);
        if (rejectedTwice)
        {
            var first = await BindDraft(f, rejected, 1);
            await f.Service.ControlAsync(f.Org, manager, new(first.Draft.Id, first.Draft.Revision, "activate", "first-correction"));
            f.PlanId = first.Draft.Id;
            f.Task = await f.Db.CoreWorkTasks.SingleAsync(t => t.Id == first.Repair.Id);
            await f.CompleteTasks();
            rejected = await DeliveryCorrectionTests.Reject(f, tasksCompleted: true);
            source = f.Task;
            review = await f.Db.CoreWorkTasks.SingleAsync(t => t.Id == first.Final.TicketId);
        }
        var prior = Assert.Single(rejected.Scopes);
        var (draft, repair, final, delivery) = await BindDraft(f, rejected, 2);
        var tickets = new Dictionary<Guid, Guid> { [review.Id] = board.Id };
        Assert.Empty(await WorkCorrectionProgressReader.ReadAsync(f.Db, f.Org, Guid.NewGuid(), tickets, default));
        var pending = (await WorkCorrectionProgressReader.ReadAsync(f.Db, f.Org, manager, tickets, default))[review.Id];
        Assert.Equal("Draft", pending.PlanStatus);
        Assert.True(pending.DraftIncludesReplacedInput);
        Assert.Equal(repair.Id, Assert.Single(pending.Tickets).Id);
        Assert.Null(pending.Tickets.Single().Assignee);
        Assert.Equal(f.Author.DisplayName, pending.Tickets.Single().PlannedAuthor);

        var task = new WorkItem(repair.Id, Guid.NewGuid(), null, null, "Task", repair.Title, "", "Ready", "High", null, 1, 1, null)
            { ExecutionMode = WorkItemExecutionModes.Executable, Delivery = delivery };
        var cycle = new GameProducer.ProducerPlanningCycleState(project, board.Id, team, "planning", null, null, null,
            null, null, "digest", now);
        var state = new AgentOperatingStateResponse(Guid.NewGuid(), "video-game/producer/portfolio", "portfolio", 1,
            "Active", new Dictionary<string,string>(), [], "binding", [], Guid.NewGuid(), JsonSerializer.SerializeToElement(
                new GameProducer.ProducerOperatingState { PlanningCycles = new Dictionary<Guid, GameProducer.ProducerPlanningCycleState> { [project] = cycle } }), 1, now, now);
        var todos = new List<PersonalTodoItem>();
        var activations = new List<ControlWorkDeliveryPlanRequest>();
        var runtime = new AgentTestRuntime()
            .RegisterCapability<ControlWorkDeliveryPlanRequest, WorkDeliveryPlanResponse>(WorkDeliveryCapabilities.Control,
                (r, ct) => { activations.Add(r); return f.Service.ControlAsync(f.Org, manager, r, ct); })
            .RegisterCapability<ReadWorkDeliveryPlansRequest, IReadOnlyList<WorkDeliveryPlanResponse>>(WorkDeliveryCapabilities.Read,
                (r, ct) => f.Service.ReadAsync(f.Org, manager, r, ct))
            .RegisterCapability<ReadWorkItemCommentsRequest, WorkItemCommentPage>(WorkItemCapabilities.ReadComments,
                (_, _) => Task.FromResult(new WorkItemCommentPage([], 1, 20, false, 1)))
            .RegisterCapability<ReadPortfolioRequest, PortfolioResponse>(PlatformCapabilities.PortfolioRead, (_, _) =>
                Task.FromResult(JsonSerializer.Deserialize<PortfolioResponse>("{}")! with { Workstreams = [] }))
            .RegisterCapability<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,
                (r, _) => Task.FromResult(new AgentOperatingStateReadResponse(r.StateKey == state.StateKey ? state : null)))
            .RegisterCapability<WorkBoardReference, WorkBoardDetail>(WorkItemCapabilities.Read, (_, _) => Task.FromResult(new WorkBoardDetail(board, [], [task])))
            .RegisterCapability<WorkBoardReference, IReadOnlyList<WorkSprint>>(WorkSprintCapabilities.Read,
                (_, _) => Task.FromResult<IReadOnlyList<WorkSprint>>([]))
            .RegisterCapability<WorkBoardListRequest, IReadOnlyList<WorkBoardSummary>>(WorkBoardCapabilities.Read,
                (_, _) => Task.FromResult<IReadOnlyList<WorkBoardSummary>>([]))
            .RegisterCapability<ReadManagementIncidents, ManagementIncidentPage>(ProjectHealthCapabilities.Incidents,
                (_, _) => Task.FromResult(new ManagementIncidentPage([], null)))
            .RegisterCapability<ClaimPersonalTodoItemRequest, PersonalTodoClaim>(PersonalTodoCapabilities.Claim,
                (_, _) => Task.FromResult(new PersonalTodoClaim(null)))
            .RegisterCapability<JsonElement, PersonalTodoDirectory>(PersonalTodoCapabilities.Read, (_, _) =>
                Task.FromResult(new PersonalTodoDirectory([new(Guid.NewGuid(), manager, "Manager", null, null, 1, todos)], manager)))
            .RegisterCapability<AddPersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Add, (r, _) =>
            {
                var saved = JsonSerializer.Deserialize<PersonalTodoItem>("{}")! with {
                    Id = Guid.NewGuid(), Status = "Ready", CorrelationId = r.CorrelationId, WorkContext = r.WorkContext };
                todos.Add(saved);
                return Task.FromResult(saved);
            });
        var identity = new AgentIdentity(manager.ToString(), "Manager", null, "game-producer", null, [], null, null, null)
            { AssignedProject = new(project, "Project", null, board.Id, "Producer", 1, now) };
        var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), "delivery.changed");
        for (var replay = 0; replay < 2; replay++)
        {
            f.Db.ChangeTracker.Clear();
            var host = new AgentTestHost(new GameProducer.SpecialistAgent(), runtime, identity, f.Org.ToString());
            var result = await host.DeliverEventAsync(AgentAttentionEvents.ReviewDue, wake, wake.ReviewId);
            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(repair.Id, Assert.Single(todos).WorkContext!.WorkItemId);
        }
        Assert.Equal(draft.Id, Assert.Single(activations).PlanId);
        var active = Assert.Single(await f.Service.ReadAsync(f.Org, manager, new(project, draft.Id)));
        Assert.Equal("Active", active.Status);
        Assert.False((await WorkCorrectionProgressReader.ReadAsync(f.Db, f.Org, manager, tickets, default))[review.Id].DraftIncludesReplacedInput);
        Assert.Single(active.Executions);
        var scope = Assert.Single(active.Scopes);
        Assert.Equal(final.TicketId, scope.TicketWorkflow!.TicketId);
        Assert.Equal(prior.PredecessorItemIds.Append(repair.Id), scope.PredecessorItemIds);
        Assert.Equal([repair.Id], scope.TicketWorkflow.EvidenceItemIds);
        Assert.Equal([repair.Id], scope.ChildDeliveryDigests.Keys);
        Assert.Equal(prior.Planning.AcceptanceCriteria, scope.Planning.AcceptanceCriteria);
        Assert.Equal("Open", Assert.Single((await f.Read()).Findings).Status);
        Assert.Equal(WorkTaskStatus.Completed, (await f.Db.CoreWorkTasks.FindAsync(source.Id))!.Status);
        Assert.Equal(WorkTaskStatus.Blocked, (await f.Db.CoreWorkTasks.FindAsync(review.Id))!.Status);
        Assert.Single(await f.Db.WorkItemActivities.Where(a => a.WorkItemId == final.TicketId && a.EventType == "work.item.workflow.evidence.replaced").ToListAsync());
    }

    [Theory]
    [InlineData("missing-link")]
    [InlineData("changed-source")]
    [InlineData("reopened-source")]
    public async Task Activation_preserves_the_draft_if_the_replacement_is_no_longer_valid(string change)
    {
        await using var f = await HierarchicalDeliveryServiceTests.Fixture.Create(artifact: true);
        var rejected = await DeliveryCorrectionTests.Reject(f);
        var (draft, repair, final, delivery) = await BindDraft(f, rejected, 1);
        var original = await f.Db.CoreWorkTasks.SingleAsync(t => t.Id == f.Task.Id);
        var replacement = await f.Db.CoreWorkTasks.SingleAsync(t => t.Id == repair.Id);
        if (change == "reopened-source") original.Status = WorkTaskStatus.Ready;
        if (change == "changed-source") original.AccountableOrganizationUserId = Guid.NewGuid();
        if (change == "missing-link") replacement.DeliverySpecificationJson = JsonSerializer.Serialize(
            delivery with { DependencyItemIds = [] }, JsonSerializerOptions.Web);
        await f.Db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ControlAsync(f.Org, f.Manager.Id,
            new(draft.Id, draft.Revision, "activate", "activate-invalid")));
        Assert.Contains("linked to its replacement", error.Message);
        f.Db.ChangeTracker.Clear();
        var retained = Assert.Single(await f.Service.ReadAsync(f.Org, f.Manager.Id, new(f.Project, draft.Id)));
        Assert.Equal("Draft", retained.Status);
        Assert.Empty(retained.Executions);
        Assert.Equal(final.EvidenceItemIds, Assert.Single(retained.Scopes).ChildIds);
        Assert.Equal("Open", Assert.Single((await f.Read()).Findings).Status);
    }

    private static async Task<(WorkDeliveryPlanResponse Draft, WorkTask Repair, WorkDeliveryTicketWorkflow Final,
        WorkItemDeliverySpecification Delivery)> BindDraft(HierarchicalDeliveryServiceTests.Fixture f,
            WorkDeliveryPlanResponse rejected, int sequence)
    {
        var correction = Assert.Single(rejected.Corrections);
        var prior = rejected.Scopes.Single(s => s.Scope == "Release");
        var source = f.Task;
        var repair = new WorkTask { Id = Guid.NewGuid(), Identifier = "FIX-" + sequence, OrganizationId = f.Org, BoardId = f.Board.Id,
            ParentWorkTaskId = source.ParentWorkTaskId, AccountableOrganizationUserId = f.Author.Id, Kind = source.Kind,
            TypeKey = source.TypeKey, Title = "Replace the evidence", IsExecutable = true, PlanningRevision = 1,
            CreatedAt = DateTimeOffset.UtcNow, PlanningSpecificationJson = source.PlanningSpecificationJson };
        var assignments = await f.Db.WorkItemStageAssignments.Where(a => a.WorkItemId == source.Id).ToArrayAsync();
        foreach (var a in assignments)
            f.Db.WorkItemStageAssignments.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id,
                WorkItemId = repair.Id, StageKey = a.StageKey, PrincipalKind = a.PrincipalKind, OrganizationUserId = a.OrganizationUserId });
        // Retained SDK drafts included the previous report in both lists.
        var final = prior.TicketWorkflow! with { TicketId = Guid.NewGuid(), EvidenceItemIds = [source.Id, repair.Id] };
        f.Db.AddRange(repair, new WorkTask { Id = final.TicketId, OrganizationId = f.Org, BoardId = f.Board.Id,
            Title = "Repeat acceptance", TypeKey = WorkItemTypeKeys.WorkflowTicketV1, IsExecutable = false, PlanningRevision = 1,
            PlanningSpecificationJson = JsonSerializer.Serialize(prior.Planning with {
                DependencyItemIds = prior.PredecessorItemIds.Append(source.Id).Append(repair.Id).Distinct().ToArray(),
                Workflow = final.Definition() }, JsonSerializerOptions.Web) });
        await f.Db.SaveChangesAsync();
        var draft = await f.Service.ConfigureAsync(f.Org, f.Manager.Id, new(f.Project, "Correction", f.Manager.Id, rejected.EpicItemIds,
            [], [], "correct-" + correction.Id) { TicketWorkflows = [final] });
        var delivery = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(source.DeliverySpecificationJson!, JsonSerializerOptions.Web)!
            with { DeliveryPlanId = draft.Id, DependencyItemIds = [source.Id] };
        repair.DeliverySpecificationJson = JsonSerializer.Serialize(delivery, JsonSerializerOptions.Web);
        await f.Db.SaveChangesAsync();
        await f.Service.CoordinateCorrectionAsync(f.Org, f.Manager.Id, new(rejected.Id, correction.Id, correction.Revision,
            "assign-" + correction.Id, source.Id, draft.Id, [repair.Id]) { SourceItemIds = [source.Id] });
        return (draft, repair, final, delivery);
    }
}
