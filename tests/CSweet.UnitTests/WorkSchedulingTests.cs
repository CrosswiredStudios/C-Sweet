using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;

namespace CSweet.UnitTests;

[Trait("Category", "AgentHarness")]
public sealed class WorkSchedulingTests
{
    [Fact]
    public void An_older_low_priority_item_wins_a_slot_under_a_continuous_priority_flood()
    {
        var now = DateTimeOffset.UtcNow;
        var worker = Guid.NewGuid();
        var run = new WorkSprintExecution();
        WorkStageExecution Ready(WorkTaskPriority priority, DateTimeOffset created)
        {
            var task = new WorkTask { Id = Guid.NewGuid(), Priority = priority, CreatedAt = created };
            var item = new WorkItemExecution { WorkItem = task, WorkItemId = task.Id, Id = Guid.NewGuid() };
            run.Items.Add(item);
            return new WorkStageExecution { Id = Guid.NewGuid(), CreatedAt = created, ItemExecution = item,
                ItemExecutionId = item.Id, AgentInstallationId = worker, StageKey = "review" };
        }
        var low = Ready(WorkTaskPriority.Low, now);
        for (var i = 0; i <= 10; i++)
        {
            var next = now.AddSeconds(30 * i);
            var critical = Ready(WorkTaskPriority.Critical, next);
            var ready = WorkOrchestrator.OrderReadyWork(run, [critical, low], next);
            Assert.Same(i == 10 ? low : critical, ready[0]);
        }
    }

    [Fact]
    public async Task A_wake_reaches_both_independent_lanes()
    {
        WorkItemDiscussion.SignalOrchestration();
        foreach (var lane in Enum.GetValues<WorkLane>())
            Assert.True(await WorkItemDiscussion.WaitForChangeAsync(lane, TimeSpan.FromSeconds(2), default));
    }
}
