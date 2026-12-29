using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

internal sealed partial class FreshTeamSprintPlatform
{
    public async Task AddRetainedCursorsAsync(Guid sprint, Guid column)
    {
        var run = await Db.WorkSprintExecutions.SingleAsync(r => r.SprintId == sprint);
        var terminal = await Db.WorkOrchestrationStages.FirstAsync(s => s.PolicyRevisionId == run.PolicyRevisionId &&
            s.Type == WorkOrchestrationStageType.Terminal && s.IsSuccessfulTerminal);
        WorkTask Retain(int sequence, string key, WorkOrchestrationStageType type)
        {
            var ticket = new WorkTask
            {
                Id = Guid.NewGuid(), OrganizationId = Organization, BoardId = Board, BoardColumnId = column,
                SprintId = sprint, Title = "Retained brick scoring review " + sequence, Identifier = $"LEGACY-{sequence}",
                IdentifierSequence = sequence, Status = WorkTaskStatus.Assigned, AssignmentRevision = 1
            };
            var item = new WorkItemExecution { Id = Guid.NewGuid(), SprintExecutionId = run.Id, WorkItemId = ticket.Id,
                WorkItem = ticket, ItemIdentifier = ticket.Identifier, CurrentStageKey = key, Status = WorkItemExecutionStatus.Pending };
            item.Stages.Add(new() { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = key, StageType = type,
                PrincipalKind = WorkOrchestrationPrincipalKind.PlatformAction, Status = WorkStageExecutionStatus.Pending });
            Db.WorkItemExecutions.Add(item);
            return ticket;
        }
        var broken = Retain(9001, "retired-queue", WorkOrchestrationStageType.Queue);
        Retain(9002, terminal.Key, terminal.Type);
        var child = Retain(9003, terminal.Key, terminal.Type);
        dispatchLogger.ExpectedIsolation = run.Items.Single(i => i.WorkItemId == broken.Id).Id;
        child.Dependencies.Add(new() { WorkItemId = child.Id, DependsOnWorkItemId = broken.Id });
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
    }

    public async Task VerifyIsolatedPickupAsync(Guid sprint, Guid taskId, Guid workId)
    {
        Db.ChangeTracker.Clear();
        await Dispatcher(new AgentWorkInbox(Db, protection, clock)).PulseAsync();
        var run = await Db.WorkSprintExecutions.AsNoTracking().Include(r => r.Items).ThenInclude(i => i.WorkItem)
            .Include(r => r.Items).ThenInclude(i => i.Stages).ThenInclude(s => s.Attempts).SingleAsync(r => r.SprintId == sprint);
        Assert.Null(dispatchLogger.ExpectedIsolation);
        var broken = run.Items.Single(i => i.ItemIdentifier == "LEGACY-9001");
        Assert.Equal(WorkItemExecutionStatus.Blocked, broken.Status);
        var fault = Assert.Single(await Db.WorkOrchestrationEvents.Where(e => e.SprintExecutionId == run.Id &&
            e.EventType == "stage.faulted").ToArrayAsync());
        Assert.Equal(broken.Id, fault.ItemExecutionId);
        Assert.Equal(WorkItemExecutionStatus.Completed, run.Items.Single(i => i.ItemIdentifier == "LEGACY-9002").Status);
        var child = run.Items.Single(i => i.ItemIdentifier == "LEGACY-9003");
        Assert.Equal(WorkItemExecutionStatus.Pending, child.Status);
        Assert.Contains(broken.ItemIdentifier, child.WorkItem!.BlockReason);
        Assert.Empty(run.Items.Where(i => i.ItemIdentifier.StartsWith("LEGACY-")).SelectMany(i => i.Stages).SelectMany(s => s.Attempts));
        var attempt = Assert.Single(run.Items.Single(i => i.WorkItemId == taskId).Stages.SelectMany(s => s.Attempts));
        Assert.Equal(workId, attempt.AgentWorkItemId);
        Assert.Equal(WorkSprintExecutionStatus.Active, run.Status);
    }
}
