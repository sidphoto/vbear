using System.Globalization;
using VBear.AssetTool;

return Cli.Run(args);

internal static class Cli
{
    private const string Usage = """
        用法：
          VBear.AssetTool key <輸入...> [選項]
          VBear.AssetTool install [--root <資料夾>] [--review <資料夾>] [選項]

        輸入：PNG 檔或資料夾（資料夾只取其中的 .png，不遞迴）。
              單一檔案可用「路徑@底色」覆寫底色，底色為 #RRGGBB 或 auto（取四角估計）。

        install：把 <root>/raw/B01～B08.png 去背後寫進 <root>/keyed/（只寫這一個資料夾，
              不會寫 raw/）。B02 用 auto 底色，其餘用 #0047BB。root 預設 assets/studio/builtin。
              --review <資料夾> 另外寫深底／淺底總覽與邊緣放大圖（不可在 assets/ 底下）。
              --low 不可超過 65；每張 keyed 超過 --max-bytes（預設 1000000）會等比縮小（不小於 512）。

        選項：
          --out <資料夾>     輸出資料夾（預設 artifacts/keyed；不可在 assets/ 底下）
          --bg <#RRGGBB|auto>  預設底色（預設 #0047BB）
          --low <距離>       此距離（含）以內為背景（預設 60）
          --high <距離>      邊緣帶內超過此距離視為實心（預設 140）
          --radius <像素>    柔邊帶寬度（預設 2）
          --name <名稱>      總覽圖檔名前綴（預設 overview）
          --tile <像素>      總覽圖每格大小（預設 320）
          --columns <欄數>   總覽圖欄數（預設 4）
        """;

    public static int Run(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "-h" or "--help") { Console.WriteLine(Usage); return args.Length == 0 ? 2 : 0; }
            if (args[0] == "install") return Install(args[1..]);
            if (args[0] != "key") { Console.Error.WriteLine($"未知指令：{args[0]}\n\n{Usage}"); return 2; }
            return Key(args[1..]);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or FormatException
                                      or ArgumentException or PngFormatException or NotSupportedException
                                      or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("錯誤：" + e.Message);
            return 1;
        }
    }

    private static int Install(string[] args)
    {
        string root = Path.Combine("assets", "studio", "builtin");
        string? review = null;
        long maxBytes = BuiltinInstaller.DefaultMaxBytes;
        var keying = new KeyingOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} 需要一個值。");
            switch (args[i])
            {
                case "--root": root = Next(); break;
                case "--review": review = Next(); break;
                case "--low": keying.LowThreshold = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--high": keying.HighThreshold = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--radius": keying.EdgeRadius = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--max-bytes": maxBytes = long.Parse(Next(), CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException($"install 不認得：{args[i]}");
            }
        }
        if (review is not null)
        {
            var parts = Path.GetFullPath(review).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Any(s => s.Equals("assets", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"--review 不可在 assets/ 底下：{review}");
        }

        var result = BuiltinInstaller.Install(root, BuiltinInstaller.DefaultEntries, keying, maxBytes);
        Console.WriteLine($"完成 {result.Files.Count} 張 → {Path.GetFullPath(Path.Combine(root, "keyed"))}");
        Console.WriteLine($"{"編號",-6}{"底色",-9}{"尺寸",-11}{"bytes",9}{"透明%",7}{"封閉區",6}{"最小距",8}{"光暈失",7}  提示");
        foreach (var f in result.Files)
        {
            var s = f.Stats;
            Console.WriteLine($"{f.Id,-6}{f.Background,-9}{f.Width + "x" + f.Height,-11}{f.Bytes,9}{s.TransparentRatio * 100,7:F1}" +
                              $"{s.EnclosedBackgroundRegions,6}{s.MinDistanceOfOpaquePixels,8:F1}{s.GlowPixelsLost,7}  " +
                              string.Join("；", s.Warnings) + (f.Downscaled ? "已縮小" : ""));
        }
        if (review is not null)
        {
            Directory.CreateDirectory(review);
            var items = result.Files.Select(f => (f.Id, PngCodec.ReadFile(Path.Combine(root, f.Keyed)))).ToList();
            foreach (var (kind, tag) in new[] { (OverviewBackdrop.Dark, "dark"), (OverviewBackdrop.Light, "light") })
            {
                PngCodec.WriteFile(Path.Combine(review, $"overview-{tag}.png"), Overview.Compose(items, kind, 320, 4));
                PngCodec.WriteFile(Path.Combine(review, $"edges-{tag}.png"), Overview.ComposeEdgeCloseups(items, kind));
            }
            File.Copy(Path.Combine(root, "keyed", "report.json"), Path.Combine(review, "report.json"), true);
            Console.WriteLine("審查圖：" + Path.GetFullPath(review));
        }
        return 0;
    }

    private static int Key(string[] args)
    {
        var inputs = new List<string>();
        string outDir = Path.Combine("artifacts", "keyed");
        var keying = new KeyingOptions();
        string name = "overview";
        int tile = 320, columns = 4;

        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} 需要一個值。");
            switch (args[i])
            {
                case "--out": outDir = Next(); break;
                case "--bg":
                    var bg = Next();
                    if (bg.Equals("auto", StringComparison.OrdinalIgnoreCase)) keying.EstimateBackground = true;
                    else keying.Background = Rgb.Parse(bg);
                    break;
                case "--low": keying.LowThreshold = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--high": keying.HighThreshold = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--radius": keying.EdgeRadius = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--name": name = Next(); break;
                case "--tile": tile = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--columns": columns = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                default:
                    if (args[i].StartsWith("--")) throw new ArgumentException($"未知選項：{args[i]}");
                    inputs.Add(args[i]);
                    break;
            }
        }

        var jobs = new List<KeyJob>();
        foreach (var input in inputs)
        {
            string path = input; string? bgOverride = null;
            int at = input.LastIndexOf('@');
            if (at > 0 && !File.Exists(input) && !Directory.Exists(input)) { path = input[..at]; bgOverride = input[(at + 1)..]; }
            if (Directory.Exists(path))
                jobs.AddRange(Directory.GetFiles(path, "*.png").OrderBy(p => p, StringComparer.Ordinal).Select(p => new KeyJob(p, bgOverride)));
            else if (File.Exists(path))
                jobs.Add(new KeyJob(path, bgOverride));
            else
                throw new IOException($"找不到輸入：{path}");
        }

        var report = KeyRunner.Run(jobs, new KeyRunOptions
        {
            OutputDirectory = outDir, Keying = keying, Tile = tile, Columns = columns, OverviewName = name
        });

        Console.WriteLine($"完成 {report.Files.Count} 張 → {Path.GetFullPath(outDir)}");
        Console.WriteLine($"{"檔案",-14}{"底色",-9}{"透明%",7}{"半透明%",8}{"封閉區",6}{"最小距",8}{"光暈失",7}  提示");
        foreach (var f in report.Files)
        {
            var s = f.Stats;
            Console.WriteLine($"{f.Input,-14}{s.BackgroundHex,-9}{s.TransparentRatio * 100,7:F1}{s.PartialRatio * 100,8:F2}" +
                              $"{s.EnclosedBackgroundRegions,6}{s.MinDistanceOfOpaquePixels,8:F1}{s.GlowPixelsLost,7}  " +
                              string.Join("；", s.Warnings));
        }
        Console.WriteLine("總覽圖：" + string.Join("、", report.Overviews));
        return 0;
    }
}
