using VBear.Mcp;

namespace VBear.Mcp.Tests;

public class EditkinStatusCacheTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CountingPreflight(Clock clock, int delayMs = 0) : IEditkinPreflight
    {
        public int Calls;
        public async Task<EditkinPreflightResult> CheckAsync(CancellationToken cancellationToken = default)
        {
            var n = Interlocked.Increment(ref Calls);
            if (delayMs > 0) await Task.Delay(delayMs, cancellationToken);
            return new EditkinPreflightResult(EditkinStatus.Unknown, null, [], null, $"run {n}", clock.GetUtcNow());
        }
    }

    [Fact]
    public async Task Answer_is_reused_until_it_expires_or_a_refresh_is_asked_for()
    {
        var clock = new Clock();
        var inner = new CountingPreflight(clock);
        var cache = new EditkinStatusCache(inner, clock, TimeSpan.FromSeconds(60));

        Assert.Equal("run 1", (await cache.GetAsync()).Reason);
        clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal("run 1", (await cache.GetAsync()).Reason);
        Assert.Equal(1, inner.Calls);

        clock.Now += TimeSpan.FromSeconds(31);
        Assert.Equal("run 2", (await cache.GetAsync()).Reason);

        clock.Now += TimeSpan.FromSeconds(5);
        Assert.Equal("run 3", (await cache.GetAsync(refresh: true)).Reason);
    }

    [Fact]
    public async Task Concurrent_callers_share_one_probe()
    {
        var clock = new Clock();
        var inner = new CountingPreflight(clock, delayMs: 200);
        var cache = new EditkinStatusCache(inner, clock);

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => cache.GetAsync()));
        Assert.Equal(1, inner.Calls);
        Assert.All(results, r => Assert.Equal("run 1", r.Reason));
    }
}
