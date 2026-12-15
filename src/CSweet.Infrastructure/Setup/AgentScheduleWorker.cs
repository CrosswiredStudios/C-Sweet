using CSweet.Application.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CSweet.Infrastructure.Setup;

public sealed class AgentScheduleWorker(IServiceScopeFactory scopeFactory, AgentScheduleWake wake, ILogger<AgentScheduleWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextScan = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            var scan = DateTimeOffset.UtcNow >= nextScan;
            if (scan) nextScan = DateTimeOffset.UtcNow + PollInterval;
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var manager = scope.ServiceProvider.GetRequiredService<IAgentRuntimeManager>();
                if (scan)
                {
                    await manager.EnsureAlwaysOnRuntimesAsync(stoppingToken);
                    await manager.ProcessDueSchedulesAsync(stoppingToken);
                }
                var queued = await manager.EnsurePendingOnDemandRuntimesAsync(stoppingToken);
                if (scan || queued > 0 || await scope.ServiceProvider.GetRequiredService<Persistence.CSweetDbContext>()
                    .AgentRuntimeInstances.AnyAsync(r => r.Status == Domain.Setup.AgentRuntimeStatus.Queued &&
                        r.DeliveryBuildId == null, stoppingToken))
                    await manager.ReconcileAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { logger.LogError(exception, "The agent schedule worker iteration failed."); }
            var remaining = nextScan - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero)
                await wake.WaitAsync(remaining > PollInterval ? PollInterval : remaining, stoppingToken);
        }
    }
}
