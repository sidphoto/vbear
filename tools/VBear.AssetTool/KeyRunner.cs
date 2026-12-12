using System.Text.Json;
using System.Text.Json.Serialization;

namespace VBear.AssetTool;

/// <summary>One input to process. <see cref="Background"/> null means "use the run default".</summary>
public sealed record KeyJob(string Path, string? Background);

public sealed class KeyRunOptions
{
    public required string OutputDirectory { get; init; }
    public KeyingOptions Keying { get; init; } = new();
    public int Tile { get; init; } = 320;
    public int Columns { get; init; } = 4;
    public string OverviewName { get; init; } = "overview";
}

public sealed class ReportFile
{
    public required string Input { get; init; }
    public required string Output { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public required KeyingStats Stats { get; init; }
}

public sealed class Report
{
    public required string Tool { get; init; }
    public required KeyingParameters Parameters { get; init; }
    public required List<ReportFile> Files { get; init; }
    public required List<string> Overviews { get; init; }
}

public sealed class KeyingParameters
{
    public required string DefaultBackground { get; init; }
    public bool EstimateBackground { get; init; }
    public double Low { get; init; }
    public double High { get; init; }
    public int EdgeRadius { get; init; }
    public int SamplingRadius { get; init; }
}

public static class KeyRunner
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Output must never land under an "assets" folder or on top of an input.</summary>
    public static void GuardOutputDirectory(string outDir, IEnumerable<string> inputFiles)
    {
        var full = Path.GetFullPath(outDir);
        var segments = full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s.Equals("assets", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                $"拒絕寫入 assets/ 底下：{full}。去背成品只能放 artifacts/，要不要搬進 assets 由負責人決定。");
        var outPrefix = full.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var f in inputFiles)
            if (Path.GetFullPath(f).StartsWith(outPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"輸出資料夾不可包含輸入檔：{f}");
    }

    public static Report Run(IReadOnlyList<KeyJob> jobs, KeyRunOptions run)
    {
        if (jobs.Count == 0) throw new ArgumentException("沒有輸入檔。");
        var stems = jobs.Select(j => Path.GetFileNameWithoutExtension(j.Path)).ToList();
        var dup = stems.GroupBy(s => s, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null) throw new InvalidOperationException($"輸入檔名重複（會互相覆蓋）：{dup.Key}");
        GuardOutputDirectory(run.OutputDirectory, jobs.Select(j => j.Path));
        Directory.CreateDirectory(run.OutputDirectory);

        var files = new List<ReportFile>();
        var sheetItems = new List<(string, RgbaImage)>();
        foreach (var job in jobs)
        {
            var src = PngCodec.ReadFile(job.Path);
            var opts = Clone(run.Keying);
            if (job.Background is { } bgText)
            {
                if (bgText.Equals("auto", StringComparison.OrdinalIgnoreCase)) opts.EstimateBackground = true;
                else { opts.EstimateBackground = false; opts.Background = Rgb.Parse(bgText); }
            }
            var result = ChromaKeyer.Key(src, opts);
            var stem = Path.GetFileNameWithoutExtension(job.Path);
            var outPath = Path.Combine(run.OutputDirectory, stem + ".png");
            PngCodec.WriteFile(outPath, result.Image);
            files.Add(new ReportFile
            {
                Input = Path.GetFileName(job.Path),
                Output = Path.GetFileName(outPath),
                Width = src.Width,
                Height = src.Height,
                Stats = result.Stats
            });
            sheetItems.Add((stem, result.Image));
        }

        var overviews = new List<string>();
        foreach (var (kind, suffix) in new[] { (OverviewBackdrop.Checker, "checker"), (OverviewBackdrop.Magenta, "magenta") })
        {
            var name = $"{run.OverviewName}-{suffix}.png";
            PngCodec.WriteFile(Path.Combine(run.OutputDirectory, name),
                Overview.Compose(sheetItems, kind, run.Tile, run.Columns));
            overviews.Add(name);
        }

        var report = new Report
        {
            Tool = "VBear.AssetTool key",
            Parameters = new KeyingParameters
            {
                DefaultBackground = run.Keying.EstimateBackground ? "auto" : run.Keying.Background.ToHex(),
                EstimateBackground = run.Keying.EstimateBackground,
                Low = run.Keying.LowThreshold,
                High = run.Keying.HighThreshold,
                EdgeRadius = run.Keying.EdgeRadius,
                SamplingRadius = run.Keying.SamplingRadius
            },
            Files = files,
            Overviews = overviews
        };
        File.WriteAllText(Path.Combine(run.OutputDirectory, "report.json"),
            JsonSerializer.Serialize(report, JsonOptions));
        return report;
    }

    private static KeyingOptions Clone(KeyingOptions o) => new()
    {
        Background = o.Background,
        EstimateBackground = o.EstimateBackground,
        LowThreshold = o.LowThreshold,
        HighThreshold = o.HighThreshold,
        EdgeRadius = o.EdgeRadius,
        SamplingRadius = o.SamplingRadius,
        Despill = o.Despill
    };
}
