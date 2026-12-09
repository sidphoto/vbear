using VBear.Core;

namespace VBear.Core.Tests;

public class HeartbeatSourceTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void Sequence_starts_at_one_and_increases_by_one()
    {
        var source = new HeartbeatSource();
        Assert.Equal(1, source.Next().Sequence);
        Assert.Equal(2, source.Next().Sequence);
        Assert.Equal(3, source.Next().Sequence);
    }

    [Fact]
    public void Time_comes_from_the_injected_clock_in_utc()
    {
        var now = new DateTimeOffset(2026, 12, 9, 14, 0, 0, TimeSpan.Zero);
        var beat = new HeartbeatSource(new FixedClock(now)).Next();
        Assert.Equal(now, beat.UtcTime);
        Assert.Equal(TimeSpan.Zero, beat.UtcTime.Offset);
    }
}
