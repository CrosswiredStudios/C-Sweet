namespace CSweet.UnitTests;

internal sealed class ManualComputeClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset current = now;
    private readonly List<ClockTimer> timers = [];
    public override DateTimeOffset GetUtcNow() => current;
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ClockTimer(this, callback, state); timers.Add(timer); timer.Change(dueTime, period); return timer;
    }
    public void Advance(TimeSpan elapsed)
    {
        current += elapsed;
        foreach (var timer in timers.ToArray()) timer.Fire();
    }
    private sealed class ClockTimer(ManualComputeClock clock, TimerCallback callback, object? state) : ITimer
    {
        private DateTimeOffset due = DateTimeOffset.MaxValue;
        private bool disposed;
        public bool Change(TimeSpan dueTime, TimeSpan period)
        { if (disposed) return false; due = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : clock.current + dueTime; return true; }
        public void Fire() { if (!disposed && due <= clock.current) { due = DateTimeOffset.MaxValue; callback(state); } }
        public void Dispose() => disposed = true;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
