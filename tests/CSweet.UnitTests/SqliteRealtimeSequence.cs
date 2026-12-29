using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CSweet.UnitTests;

internal sealed class SqliteRealtimeSequence : SaveChangesInterceptor
{
    private long sequence;
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken token = default)
    {
        // SQLite cannot generate the PostgreSQL outbox identity column.
        foreach (var entry in eventData.Context!.ChangeTracker.Entries<CSweet.Domain.Notifications.ApplicationRealtimeOutboxItem>()
                     .Where(x => x.State == EntityState.Added && x.Entity.Sequence == 0))
            entry.Entity.Sequence = ++sequence;
        return ValueTask.FromResult(result);
    }
}
