using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VBear.AssetTool;

/// <summary>
/// One built-in image to install: its id and the background colour of its raw file. <c>High</c> and <c>Low</c> override
/// the global thresholds for this file only (the report records them); <c>Low</c> is capped at
/// <see cref="BuiltinInstaller.MaxEntryLowThreshold"/> and exists for narrow blue gaps between dark outlines.
/// </summary>
public sealed record InstallEntry(string Id, string Background, double? High = null, double? Low = null);

public sealed class InstallResult
{
    public required string Tool { get; init; }
    public required KeyingParameters Parameters { get; init; }
    public required List<InstalledFile> Files { get; init; }
}

public sealed class InstalledFile
{
    public required string Id { get; init; }
    public required string Raw { get; init; }
    public required string RawSha256 { get; init; }
    public required string Background { get; init; }
    /// <summary>The thresholds this file was keyed with (a per-file override shows here even when it differs from <c>parameters</c>).</summary>
    public double Low { get; init; }
    public double High { get; init; }
    public required string Keyed { get; init; }
    public required string KeyedSha256 { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public long Bytes { get; init; }
    public bool Downscaled { get; init; }
    public required KeyingStats Stats { get; init; }
}

/// <summary>
/// Keys <c>raw/&lt;ID&gt;.png</c> into <c>keyed/&lt;ID&gt;.png</c> under a built-in asset root.
/// The only folder it writes is <c>keyed/</c>; the raw folder is never an output, and a keyed folder
/// that is (or points into) the raw folder is refused.
/// </summary>
public static class BuiltinInstaller
{
    /// <summary>B02 is green screen, everything else (B01, B03～B16) is the Flow blue screen.</summary>
    public static readonly IReadOnlyList<InstallEntry> DefaultEntries =
    [
        new("B01", "#0047BB"), new("B02", "auto", 300), new("B03", "#0047BB"), new("B04", "#0047BB"),
        new("B05", "#0047BB"), new("B06", "#0047BB"), new("B07", "#0047BB"), new("B08", "#0047BB"),
        // Second batch (P4-e): three shared idle poses and five office objects, all on the Flow blue screen.
        new("B09", "#0047BB"), new("B10", "#0047BB", Low: 85), new("B11", "#0047BB", Low: 85), new("B12", "#0047BB", Low: 85),
        new("B13", "#0047BB"), new("B14", "#0047BB"), new("B15", "#0047BB"), new("B16", "#0047BB", Low: 85),
    ];

    /// <summary>Raising the key distance to 66 or more starts eating the dark fur (B06 has pixels at 65.7).</summary>
    public const double MaxLowThreshold = 65;
    /// <summary>
    /// A per-file <c>Low</c> may go higher, but only for pictures whose subject has no colour near the screen
    /// (B11, B12 and B16 are charcoal, wood, orange and green; nothing in them sits within 100 of #0047BB).
    /// </summary>
    public const double MaxEntryLowThreshold = 90;
    public const long DefaultMaxBytes = 1_000_000;
    public const int MinDownscaleSide = 512;

    private static readonly Regex IdPattern = new("^B\\d{2}$", RegexOptions.Compiled);

    public static InstallResult Install(string root, IReadOnlyList<InstallEntry> entries,
        KeyingOptions keying, long maxBytes = DefaultMaxBytes)
    {
        if (keying.LowThreshold > MaxLowThreshold)
            throw new ArgumentException($"--low 不可超過 {MaxLowThreshold}（66 以上會吃掉深色毛）。");
        keying.Validate();
        if (entries.Count == 0) throw new ArgumentException("沒有要安裝的項目。");
        foreach (var e in entries)
        {
            if (!IdPattern.IsMatch(e.Id)) throw new ArgumentException($"不合法的編號：{e.Id}（只接受 B01 這種格式）。");
            if (e.Low is < 0 or > MaxEntryLowThreshold)
                throw new ArgumentException($"{e.Id} 的 low 必須在 0 到 {MaxEntryLowThreshold} 之間。");
        }
        var dup = entries.GroupBy(e => e.Id).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null) throw new ArgumentException($"編號重複：{dup.Key}");

        string rawDir = Path.Combine(root, "raw");
        string keyedDir = Path.Combine(root, "keyed");
        if (!Directory.Exists(rawDir)) throw new IOException($"找不到 raw 資料夾：{rawDir}");
        Directory.CreateDirectory(keyedDir);
        GuardKeyedDirectory(rawDir, keyedDir);

        var files = new List<InstalledFile>();
        var staged = new List<(string Path, byte[] Bytes)>();
        foreach (var entry in entries)
        {
            string rawPath = Path.Combine(rawDir, entry.Id + ".png");
            string outPath = Path.Combine(keyedDir, entry.Id + ".png");
            if (!File.Exists(rawPath)) throw new IOException($"找不到原圖：{rawPath}");
            GuardOutputFile(rawDir, outPath);

            var rawBytes = File.ReadAllBytes(rawPath);
            var src = PngCodec.Decode(rawBytes);
            var opts = new KeyingOptions
            {
                LowThreshold = entry.Low ?? keying.LowThreshold, HighThreshold = entry.High ?? keying.HighThreshold,
                EdgeRadius = keying.EdgeRadius, SamplingRadius = keying.SamplingRadius,
            };
            if (entry.Background.Equals("auto", StringComparison.OrdinalIgnoreCase)) opts.EstimateBackground = true;
            else opts.Background = Rgb.Parse(entry.Background);

            var result = ChromaKeyer.Key(src, opts);
            var (image, bytes, scaled) = FitToBudget(result.Image, maxBytes);
            staged.Add((outPath, bytes));
            files.Add(new InstalledFile
            {
                Id = entry.Id,
                Raw = "raw/" + entry.Id + ".png",
                RawSha256 = Hex(SHA256.HashData(rawBytes)),
                Background = result.Stats.BackgroundHex,
                Low = opts.LowThreshold, High = opts.HighThreshold,
                Keyed = "keyed/" + entry.Id + ".png",
                KeyedSha256 = Hex(SHA256.HashData(bytes)),
                Width = image.Width, Height = image.Height, Bytes = bytes.Length, Downscaled = scaled,
                Stats = result.Stats,
            });
        }

        // Everything decoded and fitted: only now touch the output folder.
        foreach (var (path, bytes) in staged) File.WriteAllBytes(path, bytes);
        var report = new InstallResult
        {
            Tool = "VBear.AssetTool install",
            Parameters = new KeyingParameters
            {
                DefaultBackground = "per-entry", EstimateBackground = false,
                Low = keying.LowThreshold, High = keying.HighThreshold,
                EdgeRadius = keying.EdgeRadius, SamplingRadius = keying.SamplingRadius,
            },
            Files = files,
        };
        File.WriteAllText(Path.Combine(keyedDir, "report.json"), JsonSerializer.Serialize(report, KeyRunner.JsonOptions));
        return report;
    }

    /// <summary>Same file contents, if the keyed folder is the raw folder, a link into it, or nested in it.</summary>
    public static void GuardKeyedDirectory(string rawDir, string keyedDir)
    {
        string raw = RealPath(rawDir), keyed = RealPath(keyedDir);
        string sep = Path.DirectorySeparatorChar.ToString();
        if (keyed.Equals(raw, StringComparison.OrdinalIgnoreCase)
            || (keyed + sep).StartsWith(raw + sep, StringComparison.OrdinalIgnoreCase)
            || (raw + sep).StartsWith(keyed + sep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"拒絕寫入：keyed 資料夾不可是 raw 或與 raw 重疊（{keyedDir}）。");
    }

    private static void GuardOutputFile(string rawDir, string outPath)
    {
        // A pre-planted link named B01.png inside keyed/ must not redirect the write into raw/.
        var info = new FileInfo(outPath);
        if (info.Exists && info.LinkTarget is not null)
        {
            string target = RealPath(outPath);
            string raw = RealPath(rawDir) + Path.DirectorySeparatorChar;
            if (target.StartsWith(raw, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"拒絕寫入 raw/：{outPath} 是指向 raw 的連結。");
        }
    }

    /// <summary>Resolve every symlink on the way, one path segment at a time (missing tail segments are kept as is).</summary>
    public static string RealPath(string path, int depth = 0)
    {
        if (depth > 16) throw new IOException("符號連結層數過深：" + path);
        string full = Path.GetFullPath(path);
        string current = Path.GetPathRoot(full) ?? "/";
        var segments = full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.Exists && info.LinkTarget is not null)
            {
                string target = info.LinkTarget;
                if (!Path.IsPathRooted(target)) target = Path.Combine(Path.GetDirectoryName(current)!, target);
                current = RealPath(target, depth + 1);
            }
        }
        return current.Length > 1 ? current.TrimEnd(Path.DirectorySeparatorChar) : current;
    }

    /// <summary>Encode; while the file is over budget shrink proportionally (not below 512 on the short side).</summary>
    public static (RgbaImage Image, byte[] Bytes, bool Downscaled) FitToBudget(RgbaImage image, long maxBytes)
    {
        var bytes = PngCodec.Encode(image);
        bool scaled = false;
        while (bytes.Length > maxBytes)
        {
            int nw = (int)Math.Round(image.Width * 0.85), nh = (int)Math.Round(image.Height * 0.85);
            if (Math.Min(nw, nh) < MinDownscaleSide)
                throw new InvalidOperationException(
                    $"縮到 {MinDownscaleSide} 像素仍超過 {maxBytes} bytes（目前 {bytes.Length}），請改用較簡單的圖。");
            image = Downscale(image, nw, nh);
            bytes = PngCodec.Encode(image);
            scaled = true;
        }
        return (image, bytes, scaled);
    }

    /// <summary>Area-average downscale on premultiplied alpha, so transparent pixels never bleed colour.</summary>
    public static RgbaImage Downscale(RgbaImage src, int width, int height)
    {
        var dst = new RgbaImage(width, height);
        double sx = src.Width / (double)width, sy = src.Height / (double)height;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int x0 = (int)Math.Floor(x * sx), x1 = Math.Min(src.Width, Math.Max(x0 + 1, (int)Math.Ceiling((x + 1) * sx)));
                int y0 = (int)Math.Floor(y * sy), y1 = Math.Min(src.Height, Math.Max(y0 + 1, (int)Math.Ceiling((y + 1) * sy)));
                double pr = 0, pg = 0, pb = 0, pa = 0; int n = 0;
                for (int yy = y0; yy < y1; yy++)
                    for (int xx = x0; xx < x1; xx++)
                    {
                        int o = src.Offset(xx, yy);
                        double a = src.Pixels[o + 3] / 255.0;
                        pr += src.Pixels[o] * a; pg += src.Pixels[o + 1] * a; pb += src.Pixels[o + 2] * a; pa += a; n++;
                    }
                if (n == 0 || pa <= 0) { dst.Set(x, y, 0, 0, 0, 0); continue; }
                dst.Set(x, y, (byte)Math.Round(pr / pa), (byte)Math.Round(pg / pa), (byte)Math.Round(pb / pa),
                    (byte)Math.Round(pa / n * 255));
            }
        return dst;
    }

    private static string Hex(byte[] hash) => Convert.ToHexString(hash).ToLowerInvariant();
}
