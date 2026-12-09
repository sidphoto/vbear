namespace VBear.Core;

/// <summary>One heartbeat pushed from the Host to Studio.Web.</summary>
public sealed record Heartbeat(long Sequence, DateTimeOffset UtcTime);

/// <summary>Produces consecutive heartbeats with a monotonically increasing sequence number.</summary>
public sealed class HeartbeatSource
{
    private readonly TimeProvider _clock;
    private long _sequence;

    public HeartbeatSource(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    public Heartbeat Next() => new(Interlocked.Increment(ref _sequence), _clock.GetUtcNow());
}
