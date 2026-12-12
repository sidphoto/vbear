namespace VBear.Testing;

/// <summary>
/// A <see cref="TimeProvider"/> the test moves by hand, timers included (BCL only, no package). Anything that waits through
/// the provider (<c>Task.Delay(delay, provider)</c>, <c>CreateTimer</c>) fires only when <see cref="Advance"/> passes its due
/// time, so a test can turn a walk of several seconds into one line without sleeping.
/// </summary>
internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private readonly object _gate = new();
    private DateTimeOffset _now = start;
    private readonly List<ManualTimer> _timers = [];

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate) return _now;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>How many timers are waiting to fire.</summary>
    public int PendingTimers
    {
        get { lock (_gate) return _timers.Count(t => t.IsArmed); }
    }

    /// <summary>
    /// Moves time forward, firing every timer that falls due on the way, earliest first, with the clock set to that timer's
    /// due time while its callback runs (a repeating timer can fire several times).
    /// </summary>
    public void Advance(TimeSpan by)
    {
        DateTimeOffset target;
        lock (_gate) target = _now + by;
        while (true)
        {
            ManualTimer? next;
            lock (_gate)
            {
                next = _timers.Where(t => t.IsArmed && t.DueAt <= target).OrderBy(t => t.DueAt).FirstOrDefault();
                if (next is null)
                {
                    _now = target;
                    return;
                }
                if (next.DueAt > _now) _now = next.DueAt;
            }
            next.Fire();
        }
    }

    /// <summary>Waits (in real time, briefly) until at least <paramref name="count"/> timers are armed, so a test advances only after the code under test is waiting.</summary>
    public async Task WaitForTimersAsync(int count = 1)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (PendingTimers < count)
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"only {PendingTimers} timer(s) armed, wanted {count}");
            await Task.Delay(1);
        }
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period = Timeout.InfiniteTimeSpan;

        public DateTimeOffset DueAt { get; private set; }
        public bool IsArmed { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                _period = period;
                if (dueTime == Timeout.InfiniteTimeSpan)
                {
                    IsArmed = false;
                    owner._timers.Remove(this);
                    return true;
                }
                DueAt = owner._now + dueTime;
                IsArmed = true;
                if (!owner._timers.Contains(this)) owner._timers.Add(this);
                return true;
            }
        }

        public void Fire()
        {
            lock (owner._gate)
            {
                if (_period == Timeout.InfiniteTimeSpan || _period <= TimeSpan.Zero)
                {
                    IsArmed = false;
                    owner._timers.Remove(this);
                }
                else DueAt += _period;
            }
            callback(state);
        }

        public void Dispose()
        {
            lock (owner._gate)
            {
                IsArmed = false;
                owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
