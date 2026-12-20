using CSweet.Domain.Analytics;
using CSweet.Domain.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Npgsql;

namespace CSweet.Infrastructure.Persistence;

/// <summary>Replays a database-only operation after a competing execution projection wins.</summary>
public static class WorkExecutionConflictRetry
{
    // Hold the lock from before the first lease read through the save of the
    // confirmation, execution interval and progress. Transaction scope releases
    // queued writers on cancellation, rollback and loss of a host connection.
    internal static Task LockAttemptAsync(CSweetDbContext db, Guid workId, int number, CancellationToken token)
    {
        if (!db.Database.IsNpgsql()) return Task.CompletedTask;
        var key = $"agent-work-attempt:{workId:D}:{number}";
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", token);
    }

    internal static Task<T> WriteAttemptAsync<T>(CSweetDbContext db, Guid workId, int number,
        Func<Task<T>> operation, CancellationToken token) =>
        RunAsync(db, async () =>
        {
            if (!db.Database.IsNpgsql()) return await operation();
            var ownTransaction = db.Database.CurrentTransaction is null && System.Transactions.Transaction.Current is null;
            await using var transaction = ownTransaction ? await db.Database.BeginTransactionAsync(token) : null;
            await LockAttemptAsync(db, workId, number, token);
            var result = await operation();
            if (transaction is not null) await transaction.CommitAsync(token);
            return result;
        }, token, retryAbortedTransaction: true);

    internal static Task WriteAttemptAsync(CSweetDbContext db, Guid workId, int number,
        Func<Task> operation, CancellationToken token) =>
        WriteAttemptAsync(db, workId, number, async () => { await operation(); return true; }, token);

    // Only retry transactions PostgreSQL explicitly aborted, never an unknown commit outcome.
    public static bool IsAttemptConflict(Exception error) => error switch
    {
        DbUpdateConcurrencyException conflict => conflict.Entries.Count > 0 && conflict.Entries.All(IsReplayable),
        DbUpdateException { InnerException: PostgresException pg } => IsAttemptConflict(pg),
        PostgresException pg => pg.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected,
        _ => false
    };

    public static async Task<T> RunAsync<T>(CSweetDbContext db, Func<Task<T>> operation,
        CancellationToken cancellationToken, bool retryAbortedTransaction = false)
    {
        // Never discard a caller's pending changes or replay part of its transaction.
        // Each operation must perform its reads/authorization again and commit atomically.
        var canRetry = db.Database.CurrentTransaction is null && System.Transactions.Transaction.Current is null &&
            !db.ChangeTracker.HasChanges();
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return await operation(); }
            catch (Exception exception) when (canRetry && attempt < 3 &&
                db.Database.CurrentTransaction is null && (retryAbortedTransaction || exception is DbUpdateConcurrencyException) &&
                IsAttemptConflict(exception))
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
