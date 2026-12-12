namespace VBear.Agents.Cover;

/// <summary>Where ffmpeg was found, or why it was not. Only ever looked for: nothing here installs, downloads or bundles it.</summary>
public sealed record FfmpegLocation(string? Path, string? Reason)
{
    public bool Found => Path is not null;
}

/// <summary>
/// Finds an ffmpeg that is already on this computer. A configured path wins and is the only place looked at (a wrong
/// setting is reported, not silently replaced); otherwise the folders on <c>PATH</c> and a few usual places are searched
/// in order. A found file must exist, not be a folder and be runnable by someone; a link is fine (Homebrew links its programs).
/// </summary>
public sealed class FfmpegLocator(string? configuredPath, IReadOnlyList<string> searchDirectories)
{
    public static readonly string[] CommonDirectories = ["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"];

    /// <summary>The locator the host uses: the setting if there is one, else PATH, else the usual places.</summary>
    public static FfmpegLocator ForThisMachine(string? configuredPath) =>
        new(configuredPath, [.. (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries), .. CommonDirectories]);

    public FfmpegLocation Find()
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
            return IsRunnableFile(configuredPath)
                ? new FfmpegLocation(Path.GetFullPath(configuredPath), null)
                : new FfmpegLocation(null, $"設定的 ffmpeg 路徑不存在或不能執行：{configuredPath}");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dir in searchDirectories)
        {
            if (!Path.IsPathRooted(dir) || !seen.Add(dir)) continue;
            var candidate = Path.Combine(dir, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            if (IsRunnableFile(candidate)) return new FfmpegLocation(candidate, null);
        }
        return new FfmpegLocation(null, "本機找不到 ffmpeg（只偵測，不會自動安裝）。");
    }

    private static bool IsRunnableFile(string path)
    {
        try
        {
            if (!Path.IsPathRooted(path) || Directory.Exists(path)) return false;
            var info = new FileInfo(path);
            if (!info.Exists) return false;
            if (OperatingSystem.IsWindows()) return true;
            var mode = File.GetUnixFileMode(path); // follows a link to the real program
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
