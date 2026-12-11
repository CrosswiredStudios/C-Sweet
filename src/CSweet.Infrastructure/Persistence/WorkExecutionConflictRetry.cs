using CSweet.Domain.Analytics;
using CSweet.Domain.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace CSweet.Infrastructure.Persistence;

/// <summary>Replays a database-only operation after a competing execution projection wins.</summary>
public static class WorkExecutionConflictRetry
{
    public static async Task<T> RunAsync<T>(CSweetDbContext db, Func<Task<T>> operation,
        CancellationToken cancellationToken)
    {
        // Never discard a caller's pending changes or replay part of its transaction.
        // Each operation must perform its reads/authorization again and commit atomically.
        var canRetry = db.Database.CurrentTransaction is null && System.Transactions.Transaction.Current is null &&
            !db.ChangeTracker.HasChanges();
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return await operation(); }
            catch (DbUpdateConcurrencyException exception) when (canRetry && attempt < 3 &&
                db.Database.CurrentTransaction is null && exception.Entries.Count > 0 &&
                exception.Entries.All(IsReplayable))
            {
                // SaveChanges rolled back the source mutation, intervals and outbox together.
                // Remove all failed-save additions too, rather than reusing their stale revisions.
                db.ChangeTracker.Clear();
                await Task.Delay(TimeSpan.FromMilliseconds(25 * attempt), cancellationToken);
            }
        }
    }

    private static bool IsReplayable(EntityEntry entry) =>
        entry.Entity is WorkExecutionContext or WorkExecutionInterval or
            CSweet.Domain.Setup.AgentWorkItem or CSweet.Domain.Setup.AgentWorkAttempt ||
        // A heartbeat can race an edit to the claimed task. Re-read ownership and
        // revision on replay. Business edits to the task still surface conflicts.
        (entry.Entity is WorkTask && entry.State == EntityState.Modified &&
            entry.Property(nameof(WorkTask.ClaimExpiresAt)).IsModified &&
            entry.Properties.All(p => !p.IsModified || p.Metadata.Name == nameof(WorkTask.ClaimExpiresAt)));

    public static Task RunAsync(CSweetDbContext db, Func<Task> operation, CancellationToken cancellationToken) =>
        RunAsync(db, async () => { await operation(); return true; }, cancellationToken);
}
