using CSweet.Infrastructure.Setup;

namespace CSweet.AgentHost.Broker;

internal static class AgentDispatchLoop
{
    internal static async Task RunAsync(Func<CancellationToken, Task> dispatch, TimeProvider clock,
        ILogger logger, CancellationToken token, TimeSpan? interval = null, AgentWorkWake? wake = null)
    {
        using var local = wake is null ? new AgentWorkWake() : null;
        var pending = wake ?? local!;
        var period = interval ?? TimeSpan.FromSeconds(2);
        await using var timer = clock.CreateTimer(_ => pending.Signal(), null, period, period);
        try
        {
            do
            {
                try { await dispatch(token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception exception)
                {
                    // Each iteration owns a fresh scope. Durable pending records are retried;
                    // a database restart must not take the MCP/control-plane host down.
                    logger.LogError(exception, "Agent event dispatch failed; retrying on the next iteration.");
                }
            } while (await pending.WaitAsync(Timeout.InfiniteTimeSpan, token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
