using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using CSweet.Domain.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.Llm;

public sealed class InferenceBudgetMonthWorker(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock, ILogger<InferenceBudgetMonthWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = clock.GetUtcNow();
            using var changed = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            using var subscription = configuration.GetReloadToken().RegisterChangeCallback(_ => changed.Cancel(), null);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
                var budgets = new InferenceBudgetService(db, configuration);
                await budgets.RecoverMonthAsync(now, stoppingToken);
                var providers = await (from work in db.AgentWorkItems
                    join receipt in db.AgentRunLogs on work.BudgetWaitReceiptId equals (Guid?)receipt.Id
                    where work.Status == AgentWorkStatus.WaitingForBudget
                    select receipt.ProviderProfileId).Distinct().ToListAsync(stoppingToken);
                foreach (var provider in providers) await budgets.RecoverProviderWaitsAsync(provider, now, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(error, "Could not resume work after a budget or provider configuration change");
                await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
                continue;
            }
            var next = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);
            var delay = next - clock.GetUtcNow();
            if (delay > TimeSpan.Zero)
                try { await Task.Delay(delay, clock, changed.Token); }
                catch (OperationCanceledException) when (changed.IsCancellationRequested) { }
        }
    }
}
