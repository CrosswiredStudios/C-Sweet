using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace CSweet.Infrastructure.Setup;

// Coalesce concurrent hints and retain one arriving during a slow admission or teardown.
public sealed class AgentScheduleWake : IDisposable
{
    private readonly SemaphoreSlim pending = new(0, 1);
    public void Signal()
    {
        lock (pending)
            if (pending.CurrentCount == 0) pending.Release();
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken token) => pending.WaitAsync(timeout, token);
    public void Dispose() => pending.Dispose();
}

public sealed class AgentScheduleListener(IServiceScopeFactory scopes, AgentScheduleWake wake,
    ILogger<AgentScheduleListener> logger) : BackgroundService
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
                connection.Notification += (_, _) => wake.Signal();
                await connection.OpenAsync(stoppingToken);
                await using var listen = new NpgsqlCommand("LISTEN csweet_agent_ready", connection);
                await listen.ExecuteNonQueryAsync(stoppingToken);
                wake.Signal();
                while (!stoppingToken.IsCancellationRequested) await connection.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (NpgsqlException error)
            {
                logger.LogWarning(error, "Runtime notifications disconnected. Scheduler recovery scans remain active.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}
