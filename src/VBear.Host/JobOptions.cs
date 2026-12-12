namespace VBear.Host;

/// <summary>Settings under <c>Studio:Jobs</c>.</summary>
public sealed class JobOptions
{
    /// <summary>Largest accepted upload. A video is big, so this is generous; it still stops a runaway upload from filling the disk.</summary>
    public long MaxUploadBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>How long the fake editor "works". Long enough to see the bear working; tests and demos set it themselves.</summary>
    public int FakeDelayMs { get; set; } = 3000;

    /// <summary>
    /// Replaces how long a handoff walk lasts. Not set (the default) means the real walk: route length ÷ 3 cells per second,
    /// the same speed the pictures use. Tests and demos set a number so nothing waits for a real walk.
    /// </summary>
    public int? HandoffDelayMs { get; set; }
}

/// <summary>Settings under <c>Studio:Guard</c>.</summary>
public sealed class GuardOptions
{
    /// <summary>
    /// Most the studio may spend in one day, in NT$. Not set means "no money may be spent": the fake runners cost 0 and
    /// still run, anything that costs more is stopped.
    /// </summary>
    public decimal? DailySpendCap { get; set; }
}
