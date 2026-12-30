using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Persistence;

internal static class LeaseClock
{
    // Database comparisons use the primary's current time, including after waiting
    // on another claimant. Tests can substitute a deterministic TimeProvider.
    internal static Task<DateTimeOffset> LeaseTimeAsync(this CSweetDbContext db, TimeProvider clock, CancellationToken ct) =>
        db.Database.IsNpgsql() && ReferenceEquals(clock, TimeProvider.System)
            ? db.Database.SqlQueryRaw<DateTimeOffset>("SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct)
            : Task.FromResult(clock.GetUtcNow());
}
