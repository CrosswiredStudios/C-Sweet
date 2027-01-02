using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkDeliveryService
{
    private async Task BindAcceptedDependenciesAsync(CSweet.Domain.WorkManagement.WorkDeliveryPlan plan, CancellationToken ct)
    {
        var ids = Scopes(plan).SelectMany(s => s.ChildIds).Distinct().ToArray();
        var tasks = await db.CoreWorkTasks.Include(t => t.Dependencies).Where(t => ids.Contains(t.Id) &&
            t.OrganizationId == plan.OrganizationId && t.IsExecutable).ToListAsync(ct);
        var changed = false;
        foreach (var task in tasks.Where(t => t.Status is CSweet.Domain.Core.WorkTaskStatus.Backlog or CSweet.Domain.Core.WorkTaskStatus.Ready))
            changed |= await AcceptedDocumentDependencies.BindAsync(db, plan, task, clock.GetUtcNow(), ct);
        if (changed) Queue(plan, AcceptedDocumentDependencies.Event);
    }
}
