using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CSweet.Infrastructure.Finance;

public sealed class FinanceReminderWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<FinanceReminderWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<BankFeedService>().ActivateDueRemindersAsync(stoppingToken);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Finance reminder delivery will resume on the next interval.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
