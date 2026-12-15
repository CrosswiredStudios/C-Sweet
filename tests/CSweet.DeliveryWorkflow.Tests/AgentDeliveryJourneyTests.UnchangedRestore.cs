using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.UnitTests;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using WorkSprint = CSweet.Domain.WorkManagement.WorkSprint;
using WorkBoardColumn = CSweet.Domain.WorkManagement.WorkBoardColumn;

namespace CSweet.DeliveryWorkflow.Tests;

public sealed partial class AgentDeliveryJourneyTests
{
    private static async Task<bool> RecoverRetainedFetchAsync(HierarchicalDeliveryServiceTests.Fixture f,
        WorkDeliveryService service, WorkDeliveryPlanResponse parent, WorkDeliveryExecutionResponse stopped, string scenario)
    {
        var db = f.Db;
        var link = Assert.Single(parent.Corrections);
        var next = new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = f.Org, WorkstreamId = f.Project,
            ManagerOrganizationUserId = f.Manager.Id, Status = "Active" };
        var sprint = new WorkSprint { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id, Status = WorkSprintStatus.Active };
        var repair = new WorkTask { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id, IsExecutable = true,
            Status = WorkTaskStatus.Blocked, SprintId = sprint.Id, PlanningRevision = 1,
            DeliverySpecificationJson = JsonSerializer.Serialize(new WorkItemDeliverySpecification(f.Repositories.Single(), [], [])
                { DeliveryPlanId = next.Id, DependencyItemIds = [f.Task.Id] }, Json) };
        var scopes = new List<WorkDeliveryScopeSnapshot>();
        var prior = repair.Id;
        foreach (var scope in parent.Scopes.Where(s => s.Scope is "Story" or "Release").OrderByDescending(s => s.Scope))
        {
            var workflow = scope.TicketWorkflow! with { TicketId = Guid.NewGuid(), EvidenceItemIds = [prior] };
            var planning = scope.Planning with { Workflow = workflow.Definition(), DependencyItemIds = [prior] };
            db.CoreWorkTasks.Add(new() { Id = workflow.TicketId, OrganizationId = f.Org, BoardId = f.Board.Id,
                Status = WorkTaskStatus.Backlog, IsExecutable = false, PlanningRevision = 1, PlanningSpecificationJson = JsonSerializer.Serialize(planning, Json) });
            scopes.Add(scope with { TicketWorkflow = workflow, ChildIds = [prior], PredecessorItemIds = [prior], Planning = planning,
                ChildPlanningRevisions = new Dictionary<Guid, long> { [prior] = 1 }, TicketPlanningRevision = 1,
                ChildDeliveryDigests = new Dictionary<Guid, string>() });
            next.Executions.Add(new() { Id = Guid.NewGuid(), PlanId = next.Id, Scope = scope.Scope, WorkItemId = scope.ItemId,
                BoardId = f.Board.Id, ScopeRevision = next.ScopeRevision, Status = "WaitingForChildren" });
            prior = workflow.TicketId;
        }
        next.ScopesJson = JsonSerializer.Serialize(scopes, Json);
        var original = await db.WorkDeliveryPlans.SingleAsync(p => p.Id == parent.Id);
        original.Status = "Paused";
        original.CorrectionsJson = JsonSerializer.Serialize(new[] { link with { Status = "Assigned", FollowUpPlanId = next.Id,
            RemediationTaskIds = [repair.Id], SourceItemId = f.Task.Id } }, Json);
        var run = new WorkItemExecution { Id = Guid.NewGuid(), WorkItemId = repair.Id, Status = WorkItemExecutionStatus.Blocked,
            CurrentStageKey = "specialist-execution", SprintExecution = new() { Id = Guid.NewGuid(), OrganizationId = f.Org,
                BoardId = f.Board.Id, SprintId = sprint.Id, Status = WorkSprintExecutionStatus.Active } };
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), StageKey = run.CurrentStageKey, Status = WorkStageExecutionStatus.Blocked };
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), Attempt = 1, Status = WorkExecutionAttemptStatus.Completed };
        var outcome = new WorkExecutionOutcomeV1(stage.Id, attempt.Id, WorkExecutionDispositions.Blocked, "blocked",
            "All pinned dependencies verified. No change to publish.", Element(new { }), [], [WorkExecutionDiagnostics.DecisionRequired]);
        attempt.ResultJson = JsonSerializer.Serialize(outcome, Json);
        stage.Attempts.Add(attempt);
        run.Stages.Add(stage);
        var decision = new WorkstreamDecisionRecord { Id = Guid.NewGuid(), OrganizationId = f.Org, WorkstreamId = f.Project,
            RequestedByOrganizationUserId = f.Manager.Id, DecidedByOrganizationUserId = f.Technical.Id, Status = "Decided",
            SelectedOptionId = "unchanged", Revision = 2, TypeDataJson = JsonSerializer.Serialize(new { facts = new {
                boardId = f.Board.Id, workItemId = repair.Id, stageId = stage.Id, latestOutcome = outcome } }, Json) };
        db.AddRange(next, sprint, repair, run, decision, new WorkBoardColumn { Id = Guid.NewGuid(), BoardId = f.Board.Id,
            Category = WorkBoardColumnCategory.Cancelled });
        if (scenario != "fetch-denied")
            db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, SubjectKind = GrantSubjectKind.OrganizationUser,
                SubjectId = f.Manager.Id, ScopeKind = GrantScopeKind.Board, ScopeId = f.Board.Id,
                Action = CSweet.Contracts.WorkManagement.WorkItemActions.Cancel });
        if (scenario == "fetch-stale") decision.SupersededByDecisionId = Guid.NewGuid();
        if (scenario == "fetch-dependent")
            db.WorkItemDependencies.Add(new() { WorkItemId = f.Story.Id, DependsOnWorkItemId = repair.Id });
        if (scenario == "fetch-published")
        {
            var workspace = new SourceControlWorkspace { Id = Guid.NewGuid(), WorkItemId = repair.Id, OrganizationId = f.Org };
            db.AddRange(workspace, new SourceControlPublication { Id = Guid.NewGuid(), WorkspaceId = workspace.Id, OrganizationId = f.Org });
        }
        await db.SaveChangesAsync();
        var request = new RecoverWorkDeliveryRequest(parent.Id, stopped.Id, stopped.Revision, "unchanged", "Revalidate unchanged source.")
            { Resolutions = [new(link.FindingIds.Single(), [repair.Id], $"decision:{decision.Id:D}:{decision.Revision}")] };
        if (scenario != "fetch-retained")
        {
            if (scenario == "fetch-denied") await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RecoverAsync(f.Org, f.Manager.Id, request));
            else await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecoverAsync(f.Org, f.Manager.Id, request));
            Assert.Equal(("Paused", "Active", WorkTaskStatus.Blocked), (original.Status, next.Status, repair.Status));
            return false;
        }
        await service.RecoverAsync(f.Org, f.Manager.Id, request);
        db.ChangeTracker.Clear();
        var recovered = await f.Service.RecoverAsync(f.Org, f.Manager.Id, request);
        Assert.Equal("Active", recovered.Status);
        Assert.Equal("Superseded", Assert.Single(recovered.Findings).Status);
        Assert.Equal("Completed", Assert.Single(recovered.Corrections).Status);
        Assert.Equal("Cancelled", (await db.WorkDeliveryPlans.SingleAsync(p => p.Id == next.Id)).Status);
        Assert.Equal(WorkItemExecutionStatus.Cancelled, (await db.WorkItemExecutions.SingleAsync(i => i.Id == run.Id)).Status);
        Assert.Equal(3, await db.CoreWorkTasks.CountAsync(t => t.Status == WorkTaskStatus.Cancelled));
        Assert.Single(await db.WorkItemComments.Where(c => c.WorkItemId == repair.Id).ToListAsync());
        Assert.Single(await db.AgentPlatformEventOutbox.Where(e => e.IdempotencyKey.EndsWith(":correction.retired")).ToListAsync());
        Assert.Single(await db.WorkDeliveryMutationReceipts.Where(r => r.IdempotencyKey == request.IdempotencyKey).ToListAsync());
        return true;
    }
}
