using VBear.Agents;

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

    /// <summary>How many runners may work at the same moment (one per bear at most). Default 4; a value below 1 means 1.</summary>
    public int MaxParallel { get; set; } = Orchestrator.DefaultMaxParallel;

    /// <summary>
    /// For demos and tests only: what a bear's fake runner claims a run will cost, by bear id (<c>Studio:Jobs:FakeEstimateNtd:design-bear=5</c>).
    /// Nothing is ever really spent; it only lets the spend stop be seen working. Not set (the default) means every estimate is 0.
    /// </summary>
    public Dictionary<string, decimal> FakeEstimateNtd { get; set; } = [];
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

/// <summary>Settings under <c>Studio:Cover</c>: where the design bear gets its cover picture from.</summary>
public sealed class CoverOptions
{
    /// <summary>False means the cover is always the placeholder and ffmpeg is never run. Tests set this to false.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Full path of an ffmpeg that is already installed. Not set: look on PATH, then in the usual places. Nothing is ever installed or downloaded.</summary>
    public string? FfmpegPath { get; set; }

    /// <summary>How long ffmpeg may take for the frame before it is stopped and the placeholder is used.</summary>
    public int TimeoutMs { get; set; } = 20_000;

    /// <summary>Biggest picture accepted from ffmpeg, in bytes. A bigger one is refused and the placeholder is used.</summary>
    public long MaxOutputBytes { get; set; } = 8L * 1024 * 1024;
}
