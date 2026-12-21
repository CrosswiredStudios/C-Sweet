using Microsoft.Extensions.Caching.Memory;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Short-lived copies of internal Git archives between authorized page reads.
/// A miss or eviction always falls back to the original source at the pinned commit.</summary>
public sealed class DeliveryArchiveCache : IDisposable
{
    // Bound combined cache memory independently of transfer size. A large archive
    // still transfers correctly if the cache cannot retain it.
    private readonly MemoryCache cache = new(new MemoryCacheOptions
    {
        SizeLimit = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 32
    });

    internal sealed record Key(Guid Organization, Guid Actor, Guid Execution, Guid Repository,
        string Candidate, string Commit, string Branch);
    internal sealed record Snapshot(byte[] Archive, string Sha256);

    internal Snapshot? Read(Key key) => cache.Get<Snapshot>(key);

    internal void Remember(Key key, Snapshot value) =>
        cache.Set(key, value, new MemoryCacheEntryOptions
        {
            Size = value.Archive.LongLength,
            SlidingExpiration = TimeSpan.FromMinutes(1),
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5)
        });

    public void Dispose() => cache.Dispose();
}
