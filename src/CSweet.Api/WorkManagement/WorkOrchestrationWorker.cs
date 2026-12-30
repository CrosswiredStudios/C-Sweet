using CSweet.Infrastructure.WorkManagement;

namespace CSweet.Api.WorkManagement;

public sealed class WorkOrchestrationWorker(
    IServiceScopeFactory scopes,
    ILogger<WorkOrchestrationWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(RunAsync(WorkLane.Sprint, stoppingToken), RunAsync(WorkLane.Delivery, stoppingToken));

    private async Task RunAsync(WorkLane lane, CancellationToken stoppingToken)
    {
        var wake = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<WorkPulse>().RunAsync(lane, wake, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError(exception, "{Lane} orchestration pulse failed.", lane);
            }
            wake = await WorkItemDiscussion.WaitForChangeAsync(lane, TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
