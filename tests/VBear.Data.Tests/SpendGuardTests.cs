using VBear.Data.Guard;

namespace VBear.Data.Tests;

public sealed class SpendGuardTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "vbear2-spend-" + Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        if (Directory.Exists(_home)) Directory.Delete(_home, recursive: true);
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public void Advance(TimeSpan by) => _now += by;
    }

    private SpendGuard Guard(decimal? cap) => new(_home, cap, _clock);
    private string LedgerFile => Path.Combine(_home, "ledger", "spend-2026-12-12.json");

    [Fact]
    public void Many_estimates_at_the_same_moment_never_add_up_past_the_cap()
    {
        var guard = Guard(20m);
        var allowed = 0;
        Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 16 }, i =>
        {
            if (guard.Check($"job-{i:D3}", "editor-bear", 1m).Allowed) Interlocked.Increment(ref allowed);
        });
        Assert.Equal(20, allowed);                                  // exactly the cap, never one more
        Assert.Equal(20m, guard.Today().TotalNtd);
        Assert.Equal(20, System.Text.Json.JsonDocument.Parse(File.ReadAllText(LedgerFile)).RootElement.GetProperty("entries").GetArrayLength());
    }

    [Fact]
    public void A_zero_estimate_is_allowed_even_with_no_cap_and_is_recorded_as_zero()
    {
        var guard = Guard(null);
        var decision = guard.Check("job-1", "editor-bear", 0m);
        Assert.True(decision.Allowed);
        Assert.Null(decision.Reason);
        Assert.Equal(0m, guard.Today().TotalNtd);
        Assert.Contains("job-1", File.ReadAllText(LedgerFile));
    }

    [Fact]
    public void A_cost_with_no_cap_set_is_blocked_fail_closed_and_not_recorded()
    {
        var guard = Guard(null);
        var decision = guard.Check("job-1", "editor-bear", 1m);
        Assert.False(decision.Allowed);
        Assert.Contains("上限", decision.Reason);
        Assert.False(File.Exists(LedgerFile));
        Assert.Null(guard.Today().CapNtd);
    }

    [Fact]
    public void An_unknown_or_negative_estimate_is_blocked()
    {
        var guard = Guard(100m);
        Assert.False(guard.Check("job-1", "editor-bear", null).Allowed);
        Assert.False(guard.Check("job-1", "editor-bear", -1m).Allowed);
        Assert.Contains("未知", guard.Check("job-1", "editor-bear", null).Reason);
    }

    [Fact]
    public void The_running_total_plus_the_estimate_may_not_pass_the_cap_but_may_reach_it()
    {
        var guard = Guard(10m);
        Assert.True(guard.Check("job-1", "editor-bear", 4m).Allowed);
        Assert.True(guard.Check("job-2", "editor-bear", 6m).Allowed); // exactly 10
        var over = guard.Check("job-3", "editor-bear", 0.5m);
        Assert.False(over.Allowed);
        Assert.Contains("超過上限", over.Reason);
        Assert.Equal(10m, guard.Today().TotalNtd);
        Assert.True(guard.Check("job-4", "editor-bear", 0m).Allowed); // free work still goes on
    }

    [Fact]
    public void The_total_survives_a_restart_and_a_new_day_starts_at_zero()
    {
        Assert.True(Guard(10m).Check("job-1", "editor-bear", 7m).Allowed);
        Assert.Equal(7m, Guard(10m).Today().TotalNtd); // a new instance reads the file
        Assert.False(Guard(10m).Check("job-2", "editor-bear", 4m).Allowed);

        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0m, Guard(10m).Today().TotalNtd);
        Assert.True(Guard(10m).Check("job-3", "editor-bear", 4m).Allowed);
        Assert.True(File.Exists(Path.Combine(_home, "ledger", "spend-2026-12-13.json")));
    }

    [Fact]
    public void A_damaged_ledger_is_set_aside_not_overwritten_and_the_day_is_unknown_for_anything_that_costs()
    {
        Directory.CreateDirectory(Path.Combine(_home, "ledger"));
        File.WriteAllText(LedgerFile, "{ this is not json");
        var warnings = new List<string>();
        var guard = new SpendGuard(_home, 100m, _clock) { OnWarning = warnings.Add };

        var decision = guard.Check("job-1", "editor-bear", 1m);
        Assert.False(decision.Allowed);
        Assert.Contains("損毀", decision.Reason);
        var aside = Directory.GetFiles(Path.Combine(_home, "ledger"), "*.corrupt-*");
        Assert.Single(aside);
        Assert.Equal("{ this is not json", File.ReadAllText(aside[0])); // the damaged bytes are kept
        Assert.Contains(warnings, w => w.Contains("損毀"));

        // free work is still allowed, but the day stays unknown (also after a restart)
        Assert.True(guard.Check("job-2", "editor-bear", 0m).Allowed);
        var after = Guard(100m);
        Assert.False(after.Check("job-3", "editor-bear", 1m).Allowed);
        var snapshot = after.Today();
        Assert.Equal(("unknown", null), (snapshot.Status, snapshot.TotalNtd));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"date\":\"2020-01-01\",\"unknown\":false,\"entries\":[]}")]
    [InlineData("{\"date\":\"2026-12-12\",\"unknown\":false,\"entries\":[{\"jobId\":\"a\",\"bearId\":\"b\",\"estimateNtd\":-5,\"utc\":\"2026-12-12T00:00:00+00:00\"}]}")]
    public void A_ledger_that_parses_but_makes_no_sense_counts_as_damaged(string content)
    {
        Directory.CreateDirectory(Path.Combine(_home, "ledger"));
        File.WriteAllText(LedgerFile, content);
        Assert.False(Guard(100m).Check("job-1", "editor-bear", 1m).Allowed);
        Assert.Single(Directory.GetFiles(Path.Combine(_home, "ledger"), "*.corrupt-*"));
    }

    [Fact]
    public void Reading_todays_total_does_not_touch_a_damaged_file()
    {
        Directory.CreateDirectory(Path.Combine(_home, "ledger"));
        File.WriteAllText(LedgerFile, "nope");
        var snapshot = Guard(5m).Today();
        Assert.Equal(("unknown", null, 5m, "本機帳本"), (snapshot.Status, snapshot.TotalNtd, snapshot.CapNtd, snapshot.Source));
        Assert.Equal("nope", File.ReadAllText(LedgerFile)); // a read never renames
    }

    [Fact]
    public void A_ledger_folder_that_is_a_link_is_not_used()
    {
        var elsewhere = Path.Combine(_home, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Directory.CreateSymbolicLink(Path.Combine(_home, "ledger"), elsewhere);
        Assert.False(Guard(null).Check("job-1", "editor-bear", 0m).Allowed);
        Assert.Empty(Directory.GetFiles(elsewhere));
    }

    [Fact]
    public void A_cap_that_is_negative_counts_as_not_set()
    {
        var guard = Guard(-3m);
        Assert.Null(guard.Cap);
        Assert.False(guard.Check("job-1", "editor-bear", 1m).Allowed);
    }

    [Fact]
    public void Writes_leave_no_temp_file_behind()
    {
        Guard(10m).Check("job-1", "editor-bear", 1m);
        Assert.Empty(Directory.GetFiles(Path.Combine(_home, "ledger"), "*.tmp"));
    }
}
