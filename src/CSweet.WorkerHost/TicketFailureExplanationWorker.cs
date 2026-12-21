using CSweet.Infrastructure.WorkManagement;

namespace CSweet.WorkerHost;

internal sealed class TicketFailureExplanationWorker(IServiceScopeFactory scopes,
    ILogger<TicketFailureExplanationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<TicketFailureExplanationService>().ProcessNextAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                logger.LogWarning("Kept the original ticket failure explanation after {ErrorType}.", error.GetType().Name);
            }
        }
    }
}
