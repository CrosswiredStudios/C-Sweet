using CSweet.Application.WorkManagement;

namespace CSweet.Api.WorkManagement;

public sealed class WorkOrchestrationWorker(
    IServiceScopeFactory scopes,
    ILogger<WorkOrchestrationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IWorkOrchestrator>()
                    .PulseAsync(stoppingToken);
                await scope.ServiceProvider.GetRequiredService<IWorkDeliveryService>()
                    .PulseAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                logger.LogError(exception, "Board work orchestration pulse failed.");
            }
            await CSweet.Infrastructure.WorkManagement.WorkItemDiscussion.WaitForChangeAsync(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
