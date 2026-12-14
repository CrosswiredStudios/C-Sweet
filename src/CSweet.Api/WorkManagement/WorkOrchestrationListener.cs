using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CSweet.Api.WorkManagement;

/// <summary>PostgreSQL delivers these hints only after the writer commits. The worker re-reads
/// durable state on every wake and retains its recovery scan across disconnects.</summary>
public sealed class WorkOrchestrationListener(IServiceScopeFactory scopes, ILogger<WorkOrchestrationListener> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
                if (!db.Database.IsNpgsql()) return;
                var settings = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString())
                    { Pooling = false, KeepAlive = 30, Multiplexing = false };
                await using var connection = new NpgsqlConnection(settings.ConnectionString);
                connection.Notification += (_, _) => WorkItemDiscussion.SignalOrchestration();
                await connection.OpenAsync(stoppingToken);
                await using var listen = new NpgsqlCommand("LISTEN csweet_work_ready", connection);
                await listen.ExecuteNonQueryAsync(stoppingToken);
                WorkItemDiscussion.SignalOrchestration();
                while (!stoppingToken.IsCancellationRequested) await connection.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (NpgsqlException error)
            {
                logger.LogWarning(error, "Work notifications disconnected. The recovery scan remains active.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}
