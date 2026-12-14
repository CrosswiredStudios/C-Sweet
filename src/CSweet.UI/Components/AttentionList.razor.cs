using CSweet.UI.Services;

namespace CSweet.UI.Components;

public partial class AttentionList
{
    private sealed record Snapshot(IReadOnlyList<AttentionEntry> Entries)
    {
        public HashSet<string> Keys { get; } = Entries.Select(entry => entry.Key).ToHashSet();
    }

    private List<AttentionEntry> _rows = [];
    private readonly Dictionary<string, object> _exits = [];
    private HashSet<string> _activeKeys = [];
    private Snapshot? _pending;
    private int _window;
    private bool _disposed;

    private void UpdateRows(bool canWait)
    {
        var next = new Snapshot(Entries);
        if (canWait && !_activeKeys.SetEquals(next.Keys) && !next.Keys.Overlaps(_exits.Keys))
        {
            // Deactivate removed actions now, but let a brief remove/add pair settle
            // before changing the visible count, empty state or card geometry.
            if (_pending is null) _ = SettleAsync(++_window);
            _pending = next;
            return;
        }
        ApplyRows(next);
    }

    private async Task SettleAsync(int window)
    {
        await Task.Delay(100);
        if (_disposed || window != _window || _pending is null) return;
        ApplyRows(_pending);
        StateHasChanged();
    }

    private void ApplyRows(Snapshot snapshot)
    {
        _pending = null;
        _activeKeys = snapshot.Keys;
        var next = snapshot.Entries.ToList();
        if (!RendererInfo.IsInteractive || Failed)
        {
            _exits.Clear();
        }
        else
        {
            KeepExitingRows(next);
        }
        _rows = next;
        _counts = snapshot.Entries.CountBy(e => e.Group).ToDictionary();
        if (_counts.Count < 2 || !_counts.ContainsKey(_group)) _group = AttentionGroup.All;
    }

    private void KeepExitingRows(List<AttentionEntry> next)
    {
        // Keep a departing card in its old position, inert, just long enough to fold away.
        // A returning key reuses its DOM and reverses the transition, even mid-exit.
        object? batch = null;
        for (var i = 0; i < _rows.Count; ++i)
        {
            var row = _rows[i];
            if (_activeKeys.Contains(row.Key) || !Visible(row))
            {
                _exits.Remove(row.Key);
                continue;
            }

            next.Insert(Math.Min(i, next.Count), row);
            if (!_exits.ContainsKey(row.Key))
                _exits.Add(row.Key, batch ??= new object());
        }
        if (batch is not null) _ = FinishExitAsync(batch);
    }

    private async Task FinishExitAsync(object batch)
    {
        // Leave a frame of headroom after the 200 ms CSS transition. A previous batch
        // must never evict a card that returned and then started another exit.
        await Task.Delay(230);
        if (_disposed) return;
        var removed = _rows.RemoveAll(row => _exits.GetValueOrDefault(row.Key) == batch && _exits.Remove(row.Key));
        if (removed > 0) StateHasChanged();
    }

    public void Dispose() => _disposed = true;
}
