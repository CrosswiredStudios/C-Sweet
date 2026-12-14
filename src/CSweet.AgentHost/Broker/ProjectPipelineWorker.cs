using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.AgentHost.Broker;

public sealed class ProjectPipelineWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<ProjectPipelineWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        do
        {
            try { await ReconcileAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e) { log.LogError(e, "Pipeline reconciliation failed"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task ReconcileAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var now = clock.GetUtcNow();
        var stale = await db.Set<QualityReservation>().AsTracking().Where(q =>
            (q.Status == "Reviewing" || q.Status == "Queued") &&
            !db.WorkStageExecutions.Any(s => s.Id == q.StageId && s.AgentInstallationId == q.InstallationId &&
                s.Status != WorkStageExecutionStatus.Completed && s.Status != WorkStageExecutionStatus.Failed &&
                s.Status != WorkStageExecutionStatus.Cancelled && s.Status != WorkStageExecutionStatus.Blocked))
            .OrderBy(q => q.CreatedAt).Take(64).ToListAsync(ct);
        foreach (var q in stale)
        {
            var env = await db.Set<ProjectEnvironments>().AsTracking().SingleOrDefaultAsync(e => e.ReservationId == q.Id, ct);
            if (env != null) { env.ReservationId = null; env.Revision++; }
            q.Status = "Released";
        }
        if (stale.Count > 0) await db.SaveChangesAsync(ct);
        var due = await db.Set<PipelineRun>().Where(r => (r.Status == "Queued" || r.Status == "Building") && r.DueAt <= now)
            .OrderBy(r => r.DueAt).ThenBy(r => r.Id).Take(16).Select(r => r.Id).ToArrayAsync(ct);
        foreach (var id in due)
        {
            await using var job = scopes.CreateAsyncScope();
            try { await job.ServiceProvider.GetRequiredService<DeliveryEvidenceCapabilityHandler>().AdvancePipelineAsync(id, ct); }
            catch (DbUpdateConcurrencyException) { /* Another dispatcher won. */ }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogError(e, "Pipeline {RunId} dispatch interrupted", id);
                var run = await db.Set<PipelineRun>().AsTracking().SingleAsync(r => r.Id == id, ct);
                if (run.Status is not ("Queued" or "Building")) continue;
                run.DueAt = now.AddMinutes(1);
                run.Revision++;
                if (++run.Failures >= 3)
                {
                    run.Status = "Blocked";
                    run.Diagnostic = "Dispatch interrupted three times. Inspect the build provider before resuming.";
                }
                await db.SaveChangesAsync(ct);
            }
        }
    }
}
