using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;

namespace CSweet.Api.Llm;

public sealed class InferenceBudgetMonthWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<InferenceBudgetMonthWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = clock.GetUtcNow();
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await new InferenceBudgetService(scope.ServiceProvider.GetRequiredService<CSweetDbContext>()).RecoverMonthAsync(now, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(error, "Could not resume work at the beginning of the budget period");
                await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
                continue;
            }
            var next = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);
            var delay = next - clock.GetUtcNow();
            if (delay > TimeSpan.Zero) await Task.Delay(delay, clock, stoppingToken);
        }
    }
}
