using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CSweet.Infrastructure.WorkManagement;

public enum WorkLane { Sprint, Delivery }

// Each lane has its own clock, page, cancellation budget and service scopes.
// Only the first visit for each business can occupy a lane slot at a time.
public sealed class WorkPulse(IServiceScopeFactory scopes, CSweetDbContext db, TimeProvider clock, ILogger<WorkPulse> logger)
{
    public async Task RunAsync(WorkLane lane, bool wake, CancellationToken stopping)
    {
        var delivery = lane == WorkLane.Delivery;
        var start = clock.GetTimestamp();
        var page = await new WorkSchedule(db, clock, delivery).PageAsync(wake, stopping);
        var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stopping };
        await Parallel.ForEachAsync(page.GroupBy(v => v.OrganizationId), options, async (business, ct) =>
        {
            foreach (var visit in business)
            {
                ct.ThrowIfCancellationRequested();
                if (clock.GetElapsedTime(start) >= TimeSpan.FromSeconds(45)) break;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var services = scope.ServiceProvider;
                    var schedule = new WorkSchedule(services.GetRequiredService<CSweetDbContext>(), clock, delivery);
                    if (delivery)
                        await schedule.VisitAsync(visit, services.GetRequiredService<WorkDeliveryService>().ExamineAsync, ct);
                    else
                        await schedule.VisitAsync(visit, services.GetRequiredService<WorkOrchestrator>().ExamineAsync, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    logger.LogError(ex, "{Lane} visit failed for {Id} at generation {Generation}.",
                        lane, visit.Id, visit.Generation + 1);
                }
            }
        });
    }
}

internal sealed partial class WorkSchedule
{
    // Public service calls are explicit wakes. A host without a scope factory
    // (including AgentTestHost) still uses the same page and claim protocol.
    internal async Task RunAsync(Func<Visit, CancellationToken, Task> examine, CancellationToken ct)
    {
        foreach (var visit in await PageAsync(true, ct))
            await VisitAsync(visit, examine, ct);
    }

    internal async Task VisitAsync(Visit visit, Func<Visit, CancellationToken, Task> examine, CancellationToken ct)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30), clock);
        using var slice = CancellationTokenSource.CreateLinkedTokenSource(ct, budget.Token);
        if (!await ClaimAsync(visit, slice.Token)) return;

        bool changed = false, complete = false;
        void Observe(object? _, SavedChangesEventArgs save) => changed |= save.EntitiesSavedCount > 0;
        db.SavedChanges += Observe;
        try
        {
            await examine(visit, slice.Token);
            complete = true;
        }
        finally
        {
            db.SavedChanges -= Observe;
            // Release by generation, even on cancellation. A dead host needs no
            // cleanup. Its claim expires by database time.
            if (complete || db.Database.IsNpgsql())
            {
                using var release = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await FinishAsync(visit, complete && changed, release.Token);
            }
        }
    }
}
