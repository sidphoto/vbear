namespace VBear.Host;

/// <summary>Settings under <c>Studio:Jobs</c>.</summary>
public sealed class JobOptions
{
    /// <summary>Largest accepted upload. A video is big, so this is generous; it still stops a runaway upload from filling the disk.</summary>
    public long MaxUploadBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>How long the fake editor "works". Long enough to see the bear working; tests and demos set it themselves.</summary>
    public int FakeDelayMs { get; set; } = 3000;
}
