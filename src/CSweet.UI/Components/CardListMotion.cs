namespace CSweet.UI.Components;

/// <summary>Coalesces short-lived membership changes and keeps exiting rows keyed until their CSS transition ends.</summary>
internal sealed class CardListMotion<T>(Func<T, string> key, Action render,
    Action<IReadOnlyList<T>>? applied = null, Func<T, bool>? visible = null) : IDisposable
{
    private sealed record Snapshot(IReadOnlyList<T> Entries, HashSet<string> Keys);

    private List<T> _rows = [];
    private readonly Dictionary<string, object> _exits = [];
    private HashSet<string> _activeKeys = [];
    private Snapshot? _pending;
    private int _window;
    private bool _disposed;

    public IReadOnlyList<T> Rows => _rows;
    public int Count => _activeKeys.Count;
    public bool Leaving(string id) => _exits.ContainsKey(id);
    public bool Inactive(string id) => Leaving(id) || _pending?.Keys.Contains(id) == false;

    public void Update(IReadOnlyList<T> entries, bool animate, bool canWait)
    {
        var next = new Snapshot(entries, entries.Select(key).ToHashSet());
        if (animate && canWait && !_activeKeys.SetEquals(next.Keys) && !next.Keys.Overlaps(_exits.Keys))
        {
            // Deactivate removed actions now, but let a brief remove/add pair settle
            // before changing the visible count, empty state or card geometry.
            if (_pending is null) _ = SettleAsync(++_window);
            _pending = next;
            return;
        }
        ApplyRows(next, animate);
    }

    private async Task SettleAsync(int window)
    {
        await Task.Delay(100);
        if (_disposed || window != _window || _pending is null) return;
        ApplyRows(_pending, animate: true);
        render();
    }

    private void ApplyRows(Snapshot snapshot, bool animate)
    {
        _pending = null;
        _activeKeys = snapshot.Keys;
        var next = snapshot.Entries.ToList();
        if (animate) KeepExitingRows(next);
        else _exits.Clear();
        _rows = next;
        applied?.Invoke(snapshot.Entries);
    }

    private void KeepExitingRows(List<T> next)
    {
        // Keep a departing card in its old position, inert, just long enough to fold away.
        // A returning key reuses its DOM and reverses the transition, even mid-exit.
        object? batch = null;
        for (var i = 0; i < _rows.Count; ++i)
        {
            var row = _rows[i];
            var id = key(row);
            if (_activeKeys.Contains(id) || visible?.Invoke(row) == false)
            {
                _exits.Remove(id);
                continue;
            }

            next.Insert(Math.Min(i, next.Count), row);
            if (!_exits.ContainsKey(id))
                _exits.Add(id, batch ??= new object());
        }
        if (batch is not null) _ = FinishExitAsync(batch);
    }

    private async Task FinishExitAsync(object batch)
    {
        // Leave a frame of headroom after the 200 ms CSS transition. A previous batch
        // must never evict a card that returned and then started another exit.
        await Task.Delay(230);
        if (_disposed) return;
        var removed = _rows.RemoveAll(row => _exits.GetValueOrDefault(key(row)) == batch && _exits.Remove(key(row)));
        if (removed > 0) render();
    }

    public void Dispose() => _disposed = true;
}
