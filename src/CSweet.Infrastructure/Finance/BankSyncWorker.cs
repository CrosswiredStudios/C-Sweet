using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CSweet.Infrastructure.Finance;

public sealed class BankSyncWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<BankSyncWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5), clock);
        do
        {
            try { await RunDueAsync(stoppingToken); }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Bank sync discovery failed. Retrying on the next interval.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task RunDueAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var now = clock.GetUtcNow();
        var due = await db.Set<BankConnection>().AsNoTracking().Where(x => x.NextAttempt <= now)
            .OrderBy(x => x.NextAttempt).Select(x => new { x.OrganizationId, x.Revision }).Take(50).ToListAsync(ct);
        foreach (var row in due)
        {
            await using var attempt = scopes.CreateAsyncScope();
            try
            {
                await attempt.ServiceProvider.GetRequiredService<BankFeedService>().SyncAsync(row.OrganizationId, row.Revision, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Bank sync interrupted for {Organization}. Will recheck the saved schedule.", row.OrganizationId);
            }
        }
    }
}
