using System.Diagnostics;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;

namespace CSweet.AgentHost.Broker;

// During a rolling upgrade the old server can still reject a subscription or miss a change.
// Run only the scoped reconciliation, without starting another server or consuming agent work.
internal static class PipelineWaitReconciliation
{
    public static async Task RunAsync(IServiceProvider services, string[] args)
    {
        var preview = args is [_, _, _, "--preview"];
        var follow = args is [_, _, _, "--follow-host", _];
        if (!(args.Length == 3 || preview || follow) || !Guid.TryParse(args[1], out var organization) ||
            !Guid.TryParse(args[2], out var project) || project == Guid.Empty || organization == Guid.Empty)
            throw new ArgumentException("Usage: --reconcile-pipeline-waits <organization-id> <project-id> [--preview | --follow-host <pid>]");

        async Task<int> ReconcileAsync(bool dryRun)
        {
            await using var scope = services.CreateAsyncScope();
            var engine = new WorkItemMutationEngine(scope.ServiceProvider.GetRequiredService<CSweetDbContext>(),
                scope.ServiceProvider.GetRequiredService<TimeProvider>());
            return await engine.ReconcileProjectPipelineWaitsAsync(organization, project, dryRun, CancellationToken.None);
        }

        if (!follow)
        {
            Console.WriteLine($"Pipeline waits {(preview ? "eligible" : "reconciled")}: {await ReconcileAsync(preview)}");
            return;
        }

        var pid = int.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture);
        using var host = Process.GetProcessById(pid);
        if (pid == Environment.ProcessId || host.ProcessName != "CSweet.AgentHost")
            throw new ArgumentException("Expected the running AgentHost process ID.");
        var started = host.StartTime;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(PipelineWaitReconciliation));
        do
        {
            try
            {
                using var current = Process.GetProcessById(pid);
                if (current.StartTime != started) return; // PID reused after the old host exited.
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return; }

            try
            {
                // Idle passes do not lock the project. A write revalidates everything under lock.
                var count = await ReconcileAsync(true) > 0 ? await ReconcileAsync(false) : 0;
                Console.WriteLine($"{DateTimeOffset.UtcNow:O} Pipeline waits reconciled: {count}");
            }
            catch (Exception ex) when (ex is Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException or System.Data.Common.DbException)
            {
                logger.LogWarning("Pipeline wait reconciliation will recheck current state on the next tick.");
            }
        } while (await timer.WaitForNextTickAsync());
    }
}
