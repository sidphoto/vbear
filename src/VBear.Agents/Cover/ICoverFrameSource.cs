namespace VBear.Agents.Cover;

/// <summary>
/// The result of asking for one frame of a video. On <see cref="Ok"/> the picture is at the asked place; otherwise
/// nothing was left behind and <see cref="Reason"/> says why, in zh-TW.
/// </summary>
public sealed record CoverFrameResult(bool Ok, string? FfmpegVersion, double? AtSeconds, string? Reason)
{
    public static CoverFrameResult Fail(string reason, string? version = null) => new(false, version, null, reason);
}

/// <summary>Takes one frame out of an uploaded video as a PNG. The design bear falls back to its stand-in when this says no.</summary>
public interface ICoverFrameSource
{
    /// <summary>
    /// Writes <paramref name="outputFileName"/> (a plain file name) inside <paramref name="outputDirectory"/> and nowhere else.
    /// Never throws for a bad video or a missing program; only cancellation is thrown.
    /// </summary>
    Task<CoverFrameResult> ExtractAsync(string inputPath, string outputDirectory, string outputFileName, CancellationToken ct);
}

/// <summary>Always says no, with a fixed reason: the setting is off, or nothing was configured.</summary>
public sealed class NoCoverFrameSource(string reason) : ICoverFrameSource
{
    public Task<CoverFrameResult> ExtractAsync(string inputPath, string outputDirectory, string outputFileName, CancellationToken ct) =>
        Task.FromResult(CoverFrameResult.Fail(reason));
}
