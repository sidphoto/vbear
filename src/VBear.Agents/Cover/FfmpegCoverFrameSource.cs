using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VBear.Agents.Cover;

/// <summary>
/// Takes a cover frame with a local ffmpeg, called as an outside program: the arguments are an array (no shell is
/// involved), it has a time limit and an output size limit, and it may write only one temporary file inside the job's own
/// output folder, which is checked and renamed only if it is a real PNG within the limit. The input must be a plain
/// (not linked) file; ffmpeg is told to open local files only. Nothing is installed or downloaded; a missing or broken
/// ffmpeg is a normal "no" with a reason.
/// </summary>
public sealed partial class FfmpegCoverFrameSource(FfmpegLocator locator, TimeSpan timeout, long maxOutputBytes) : ICoverFrameSource
{
    public const string PartialName = "design-cover.partial.png";
    public static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(5);
    private const int KeptTextChars = 4000;
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex PlainName();

    /// <summary>Where in the video the frame is taken: one second in, then (for a clip shorter than that) the first frame.</summary>
    public static readonly double[] SeekSeconds = [1.0, 0.0];

    public async Task<CoverFrameResult> ExtractAsync(string inputPath, string outputDirectory, string outputFileName, CancellationToken ct)
    {
        // The two names that reach the command line are checked here, not trusted from the caller.
        if (!PlainName().IsMatch(outputFileName) || !outputFileName.EndsWith(".png", StringComparison.Ordinal))
            return CoverFrameResult.Fail("輸出檔名不合規定。");
        if (!Path.IsPathRooted(inputPath) || !Path.IsPathRooted(outputDirectory))
            return CoverFrameResult.Fail("影片或輸出資料夾的路徑不是完整路徑。");
        var input = new FileInfo(inputPath);
        if (!input.Exists || input.LinkTarget is not null || input.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || !(input.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || input.Extension.Equals(".mov", StringComparison.OrdinalIgnoreCase)))
            return CoverFrameResult.Fail("找不到可用的影片檔。");
        var outDir = new DirectoryInfo(outputDirectory);
        if (!outDir.Exists || outDir.LinkTarget is not null)
            return CoverFrameResult.Fail("輸出資料夾不可用。");

        var location = locator.Find();
        if (!location.Found) return CoverFrameResult.Fail(location.Reason ?? "本機找不到 ffmpeg。");
        var ffmpeg = location.Path!;

        var version = await ReadVersionAsync(ffmpeg, outDir.FullName, ct);
        if (version.Reason is not null) return CoverFrameResult.Fail(version.Reason);

        var partial = Path.Combine(outDir.FullName, PartialName);
        var final = Path.Combine(outDir.FullName, outputFileName);
        try
        {
            foreach (var at in SeekSeconds)
            {
                DeleteIfPlain(partial);
                var args = new List<string>
                {
                    "-hide_banner", "-nostdin", "-loglevel", "error",
                    "-protocol_whitelist", "file",
                    "-ss", at.ToString("0.###", CultureInfo.InvariantCulture),
                    "-i", input.FullName,
                    "-frames:v", "1",
                    "-vf", "scale='min(720,iw)':-2",
                    "-fs", maxOutputBytes.ToString(CultureInfo.InvariantCulture),
                    "-update", "1", "-y", partial,
                };
                var run = await RunAsync(ffmpeg, args, outDir.FullName, timeout, ct);
                if (run.TimedOut) return CoverFrameResult.Fail($"ffmpeg 超過 {timeout.TotalSeconds:0.#} 秒沒做完，已中止。", version.Line);
                if (run.ExitCode != 0)
                    return CoverFrameResult.Fail($"ffmpeg 失敗（結束碼 {run.ExitCode}）{Tail(run.Stderr)}", version.Line);

                var file = new FileInfo(partial);
                if (!file.Exists || file.Length == 0) continue; // a clip shorter than the seek point writes nothing: try the first frame
                if (file.LinkTarget is not null) return CoverFrameResult.Fail("ffmpeg 的輸出不是一般檔案，不採用。", version.Line);
                if (file.Length >= maxOutputBytes)
                    return CoverFrameResult.Fail($"ffmpeg 的輸出超過 {maxOutputBytes / (1024.0 * 1024):0.#} MB 上限，不採用。", version.Line);
                if (!await HasPngSignatureAsync(partial, ct))
                    return CoverFrameResult.Fail("ffmpeg 的輸出不是 PNG 圖，不採用。", version.Line);

                File.Move(partial, final, overwrite: true);
                return new CoverFrameResult(true, version.Line, at, null);
            }
            return CoverFrameResult.Fail("影片沒有可取的影格（ffmpeg 沒有輸出圖）。", version.Line);
        }
        finally
        {
            DeleteIfPlain(partial);
        }
    }

    private static void DeleteIfPlain(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static async Task<bool> HasPngSignatureAsync(string path, CancellationToken ct)
    {
        var head = new byte[PngSignature.Length];
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var read = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        return read == head.Length && head.AsSpan().SequenceEqual(PngSignature);
    }

    private static string Tail(string stderr)
    {
        var line = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        return string.IsNullOrEmpty(line) ? "。" : "：" + (line.Length > 160 ? line[..160] + "…" : line);
    }

    private async Task<(string? Line, string? Reason)> ReadVersionAsync(string ffmpeg, string workDir, CancellationToken ct)
    {
        var run = await RunAsync(ffmpeg, ["-version"], workDir, VersionTimeout, ct);
        if (run.TimedOut) return (null, "ffmpeg -version 沒有在時限內回答，不採用。");
        var line = run.Stdout.Split('\n', StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        if (run.ExitCode != 0 || !line.StartsWith("ffmpeg version", StringComparison.OrdinalIgnoreCase))
            return (null, "找到的程式不像 ffmpeg（-version 沒有回答版本），不採用。");
        return (line.Length > 200 ? line[..200] : line, null);
    }

    private sealed record RunResult(int ExitCode, string Stdout, string Stderr, bool TimedOut);

    private static async Task<RunResult> RunAsync(string exe, IReadOnlyList<string> args, string workDir, TimeSpan limit, CancellationToken ct)
    {
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        Process process;
        try { process = Process.Start(info) ?? throw new InvalidOperationException("no process"); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new RunResult(-1, "", ex.Message, false);
        }
        using (process)
        {
            try { process.StandardInput.Close(); } catch (IOException) { }
            var stdout = ReadBoundedAsync(process.StandardOutput);
            var stderr = ReadBoundedAsync(process.StandardError);
            using var timeoutCts = new CancellationTokenSource(limit);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            try
            {
                await process.WaitForExitAsync(linked.Token);
            }
            catch (OperationCanceledException)
            {
                KillTree(process);
                await process.WaitForExitAsync(CancellationToken.None);
                if (ct.IsCancellationRequested) throw;
                return new RunResult(-1, "", "", true);
            }
            return new RunResult(process.ExitCode, await stdout, await stderr, false);
        }
    }

    private static void KillTree(Process p)
    {
        try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
    }

    /// <summary>Reads to the end (so the program never blocks on a full pipe) but keeps only the first few thousand characters.</summary>
    private static async Task<string> ReadBoundedAsync(StreamReader reader)
    {
        var kept = new StringBuilder();
        var buffer = new char[1024];
        int n;
        while ((n = await reader.ReadAsync(buffer)) > 0)
            if (kept.Length < KeptTextChars) kept.Append(buffer, 0, Math.Min(n, KeptTextChars - kept.Length));
        return kept.ToString();
    }
}
