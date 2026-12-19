using CSweet.Application.Setup;
using CSweet.Application.SourceControl;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.AgentHost.Broker;

public sealed class ProjectPipelineWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<ProjectPipelineWorker> log) : BackgroundService
{
    private Guid? _after;
    private DateTimeOffset _nextDiscovery;

    private async Task DiscoverAsync(CSweetDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        if (now < _nextDiscovery) return;
        var query = db.WorkDeliveryPlans.Where(p => (p.Status == "Active" || p.Status == "Draft") &&
            (!db.Set<ProjectPipeline>().Any(d => d.WorkstreamId == p.WorkstreamId) ||
             db.Set<ProjectEnvironments>().Any(e => e.AssessmentPlanId == p.Id && e.ReadinessStatus == "Proposed" &&
                db.Set<ProjectPipeline>().Any(d => d.WorkstreamId == p.WorkstreamId && d.Status == "Proposed" &&
                    d.Engine == ProjectPipelines.RepositoryEngine && d.Revision == 1))) &&
            !db.Set<ProjectEnvironments>().Any(e => e.WorkstreamId == p.WorkstreamId && e.ReadinessStatus == "SourceOnly"));
        if (_after is Guid cursor) query = query.Where(p => p.Id.CompareTo(cursor) > 0);
        var plans = await query.OrderBy(p => p.Id).Take(16).Select(p => p.Id).ToArrayAsync(ct);
        _after = plans.Length == 16 ? plans[^1] : null;
        _nextDiscovery = now.AddSeconds(_after.HasValue ? 5 : 30);
        foreach (var id in plans)
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            try
            {
                var context = services.GetRequiredService<CSweetDbContext>();
                await PipelineAssessment.ReconcileAsync(context, services.GetRequiredService<AgentWorkInbox>(), id, now, ct);
                // Wake only after commit. A missed hint is repaired on the next pass.
                var pending = await (from env in context.Set<ProjectEnvironments>()
                    join work in context.AgentWorkItems on env.AssessmentWorkId equals work.Id
                    where env.AssessmentPlanId == id && env.ReadinessStatus == "Assessing" &&
                        work.Status == AgentWorkStatus.Pending && work.DeadlineAt > now &&
                        context.WorkDeliveryPlans.Any(p => p.Id == id && (p.Status == "Draft" || p.Status == "Active"))
                    select (Guid?)work.AgentInstallationId).SingleOrDefaultAsync(ct);
                if (pending.HasValue && services.GetService<IAgentRuntimeManager>() is { } runtimes)
                    await runtimes.EnsureRuntimeQueuedAsync(pending.Value, "Project pipeline assessment", cancellationToken: ct);
            }
            catch (DbUpdateConcurrencyException) { /* Re-read on the next bounded pass. */ }
            catch (Exception e) when (!ct.IsCancellationRequested)
            { log.LogError(e, "Could not assess delivery plan {PlanId}", id); }
        }
    }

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
        await DiscoverAsync(db, now, ct);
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
        var due = await PipelineBuildDispatch.Due(db, now)
            .OrderBy(r => r.DueAt).ThenBy(r => r.Id).Take(16).Select(r => r.Id).ToArrayAsync(ct);
        foreach (var id in due)
        {
            await using var job = scopes.CreateAsyncScope();
            try
            {
                await job.ServiceProvider.GetRequiredService<DeliveryEvidenceCapabilityHandler>()
                    .AdvancePipelineAsync(id, ct, job.ServiceProvider.GetService<ITrustedSourceControlHostClient>(),
                        job.ServiceProvider.GetService<CSweet.Infrastructure.Compute.ComputeBroker>());
            }
            catch (DbUpdateConcurrencyException) { /* Another dispatcher won. */ }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogError(e, "Pipeline {RunId} dispatch interrupted", id);
                var run = await db.Set<PipelineRun>().AsTracking().SingleAsync(r => r.Id == id, ct);
                if (run.Status is not ("Queued" or "Building") &&
                    !(run.Status == "Blocked" && run.Diagnostic == PipelineAuthority.LegacyCapacityGap)) continue;
                run.DueAt = now.AddMinutes(1);
                run.Revision++;
                if (++run.Failures >= 3)
                {
                    run.Status = "Blocked";
                    run.Diagnostic = "Dispatch interrupted three times. Inspect the execution environment before resuming.";
                }
                await db.SaveChangesAsync(ct);
            }
        }
    }
}
