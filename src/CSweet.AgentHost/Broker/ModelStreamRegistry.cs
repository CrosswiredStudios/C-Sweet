using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CSweet.AgentHost.Broker;

public sealed class ModelStreamRegistry(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ModelStreamRegistry> scopeLogger) : BackgroundService
{
    public static readonly Guid HostId = Guid.NewGuid();
    private readonly ConcurrentDictionary<Guid, Stream> streams = new();

    internal Stream Start(AgentRunLog run, string input)
    {
        var stream = new Stream(ModelStreamKey.From(run), input, clock);
        if (!streams.TryAdd(run.Id, stream)) throw new InvalidOperationException("Duplicate provider run.");
        return stream;
    }

    internal sealed class Stream(ModelStreamKey key, string input, TimeProvider time)
    {
        private const int Limit = 256 * 1024;
        private readonly Queue<(long Sequence, ModelPart Part, int Size)> replay = new();
        private readonly object gate = new();
        private TaskCompletionSource pulse = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int bytes;
        private long version;
        private string status = "Running";
        private DateTimeOffset? ended;
        public ModelStreamKey Key => key;
        public bool Expired { get { lock (gate) return ended.HasValue && time.GetUtcNow() - ended >= TimeSpan.FromSeconds(60); } }

        private void Wake()
        {
            pulse.TrySetResult();
            pulse = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void Append(ModelPart part)
        {
            lock (gate)
            {
                if (ended.HasValue) return;
                var overhead = part.Kind.Length + 32;
                var size = Encoding.UTF8.GetByteCount(part.Text) + overhead;
                if (size > Limit)
                {
                    // A provider may emit an entire answer in a single update. Preserve
                    // a valid UTF-8 suffix and leave a sequence gap for the lost prefix.
                    var encoded = Encoding.UTF8.GetBytes(part.Text);
                    var start = encoded.Length - (Limit - overhead);
                    while ((encoded[start] & 0xc0) == 0x80) start++;
                    part = part with { Text = Encoding.UTF8.GetString(encoded, start, encoded.Length - start) };
                    size = encoded.Length - start + overhead;
                    version++;
                }
                replay.Enqueue((++version, part, size));
                bytes += size;
                while (bytes > Limit) bytes -= replay.Dequeue().Size;
                Wake();
            }
        }

        public void End(string state)
        {
            lock (gate)
            {
                if (ended.HasValue && state != "Erased") return;
                status = state;
                if (state == "Erased") { replay.Clear(); input = ""; }
                ended = time.GetUtcNow();
                completed.TrySetResult();
                version++;
                Wake();
            }
        }

        // Subscribers keep only a cursor. A stalled socket cannot block the writer or grow a queue.
        public async IAsyncEnumerable<ModelStreamEvent> Watch([EnumeratorCancellation] CancellationToken ct)
        {
            long cursor = -1;
            while (!ct.IsCancellationRequested)
            {
                Task changed;
                ModelStreamEvent? frame = null;
                lock (gate)
                {
                    changed = pulse.Task;
                    if (cursor != version)
                    {
                        var first = replay.TryPeek(out var head) ? head.Sequence : version + (ended.HasValue ? 0 : 1);
                        var snapshot = cursor < 0 || cursor + 1 < first || status == "Erased";
                        var changes = replay.Where(x => snapshot || x.Sequence > cursor).Select(x => x.Part).ToArray();
                        frame = new(Key.RunId, version, status, snapshot ? new(input, changes, first > 1) : null,
                            snapshot ? [] : changes, ended.HasValue);
                        cursor = version;
                    }
                }
                if (frame != null)
                {
                    yield return frame;
                    if (frame.Terminal) yield break;
                    if (cursor > 0) await Task.WhenAny(completed.Task, Task.Delay(100, ct));
                }
                else await changed.WaitAsync(ct);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var pair in streams)
                if (pair.Value.Expired) streams.TryRemove(pair.Key, out _);
            var ids = streams.Keys.ToArray();
            if (ids.Length == 0) continue;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
                var valid = await db.AgentRunLogs.AsNoTracking().Where(x => ids.Contains(x.Id) && x.MemoryErasedAt == null)
                    .Select(x => x.Id).ToListAsync(stoppingToken);
                foreach (var id in ids.Except(valid))
                    if (streams.TryRemove(id, out var erased)) erased.End("Erased");
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                scopeLogger.LogWarning("Inspection buffer check unavailable ({Type}).", e.GetType().Name);
            }
        }
    }

    public async Task ServeAsync(HttpContext http, IDataProtectionProvider protection, CancellationToken ct)
    {
        ModelStreamGrant? grant;
        try
        {
            var request = protection.CreateProtector(ModelStreamKey.Purpose, "grant").ToTimeLimitedDataProtector();
            grant = JsonSerializer.Deserialize<ModelStreamGrant>(request.Unprotect(http.Request.Headers["X-Inspection"].ToString()));
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException or JsonException)
        { http.Response.StatusCode = 403; return; }
        if (grant == null || !streams.TryGetValue(grant.Key.RunId, out var source) || source.Key != grant.Key)
        { http.Response.StatusCode = 404; return; }
        var channel = protection.CreateProtector(ModelStreamKey.Purpose, "response", grant.SessionId.ToString("N"));
        http.Response.ContentType = "application/x-ndjson";
        http.Response.Headers.CacheControl = "no-store";
        await foreach (var frame in source.Watch(ct))
        {
            await http.Response.WriteAsync(channel.Protect(JsonSerializer.Serialize(frame)) + "\n", ct);
            await http.Response.Body.FlushAsync(ct);
        }
    }
}
