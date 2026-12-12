using System.Text.Json;
using VBear.AssetTool;

namespace VBear.AssetTool.Tests;

public sealed class KeyRunnerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vb2-assettool-" + Guid.NewGuid().ToString("N"));

    public KeyRunnerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* best effort */ } }

    private string MakeInput(string name, Rgb bg)
    {
        var img = new RgbaImage(48, 48);
        img.Fill(bg.R, bg.G, bg.B);
        for (int y = 12; y < 36; y++)
            for (int x = 12; x < 36; x++) img.Set(x, y, 40, 36, 34);
        var path = Path.Combine(_dir, "in", name + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        PngCodec.WriteFile(path, img);
        return path;
    }

    [Fact]
    public void WritesKeyedPngsTwoOverviewsAndReport()
    {
        var a = MakeInput("A1", KeyingOptions.DefaultBackground);
        var b = MakeInput("A2", new Rgb(12, 250, 4));
        var outDir = Path.Combine(_dir, "artifacts", "keyed");
        var report = KeyRunner.Run([new KeyJob(a, null), new KeyJob(b, "auto")],
            new KeyRunOptions { OutputDirectory = outDir, Tile = 64, Columns = 2 });

        Assert.Equal(2, report.Files.Count);
        Assert.True(File.Exists(Path.Combine(outDir, "A1.png")));
        Assert.True(File.Exists(Path.Combine(outDir, "A2.png")));
        Assert.True(File.Exists(Path.Combine(outDir, "overview-checker.png")));
        Assert.True(File.Exists(Path.Combine(outDir, "overview-magenta.png")));
        Assert.Equal(0, PngCodec.ReadFile(Path.Combine(outDir, "A2.png")).Get(0, 0).A);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "report.json")));
        var files = doc.RootElement.GetProperty("files");
        Assert.Equal(2, files.GetArrayLength());
        Assert.Equal("corners", files[1].GetProperty("stats").GetProperty("backgroundSource").GetString());
        Assert.Equal(60, doc.RootElement.GetProperty("parameters").GetProperty("low").GetDouble());
        Assert.True(files[0].GetProperty("stats").GetProperty("transparentRatio").GetDouble() > 0.5);
    }

    [Fact]
    public void InputFileIsNotModified()
    {
        var a = MakeInput("A1", KeyingOptions.DefaultBackground);
        var before = File.ReadAllBytes(a);
        KeyRunner.Run([new KeyJob(a, null)],
            new KeyRunOptions { OutputDirectory = Path.Combine(_dir, "artifacts", "keyed"), Tile = 64 });
        Assert.Equal(before, File.ReadAllBytes(a));
    }

    [Fact]
    public void RefusesToWriteUnderAssets()
    {
        var a = MakeInput("A1", KeyingOptions.DefaultBackground);
        var bad = Path.Combine(_dir, "assets", "studio", "builtin", "keyed");
        var ex = Assert.Throws<InvalidOperationException>(() =>
            KeyRunner.Run([new KeyJob(a, null)], new KeyRunOptions { OutputDirectory = bad }));
        Assert.Contains("assets", ex.Message);
        Assert.False(Directory.Exists(bad));
    }

    [Fact]
    public void RefusesOutputFolderThatContainsAnInput()
    {
        var a = MakeInput("A1", KeyingOptions.DefaultBackground);
        var inDir = Path.GetDirectoryName(a)!;
        Assert.Throws<InvalidOperationException>(() =>
            KeyRunner.Run([new KeyJob(a, null)], new KeyRunOptions { OutputDirectory = inDir }));
    }

    [Fact]
    public void RefusesOutputFolderThatContainsAnInputEvenWhenCaseDiffers()
    {
        // macOS and Windows file systems ignore case, so "IN" and "in" are the same folder.
        var a = MakeInput("A1", KeyingOptions.DefaultBackground);
        var shouty = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(a)!)!, "IN");
        Assert.Throws<InvalidOperationException>(() => KeyRunner.GuardOutputDirectory(shouty, [a]));
    }

    [Fact]
    public void RejectsDuplicateStems()
    {
        var a = MakeInput("A1", KeyingOptions.DefaultBackground);
        var copy = Path.Combine(_dir, "other", "A1.png");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(a, copy);
        Assert.Throws<InvalidOperationException>(() =>
            KeyRunner.Run([new KeyJob(a, null), new KeyJob(copy, null)],
                new KeyRunOptions { OutputDirectory = Path.Combine(_dir, "artifacts", "k") }));
    }

    [Fact]
    public void OverviewHasRequestedLayoutAndBackdrops()
    {
        var img = new RgbaImage(16, 16); // fully transparent
        var items = Enumerable.Range(0, 8).Select(i => ($"B0{i}", img)).ToList();
        var magenta = Overview.Compose(items, OverviewBackdrop.Magenta, tile: 32, columns: 4, gap: 4);
        Assert.Equal(4 * 32 + 5 * 4, magenta.Width);
        Assert.Equal(2 * 32 + 3 * 4, magenta.Height);
        // Tile (col 0,row 0) lower-right area is pure backdrop: magenta.
        Assert.Equal(((byte)255, (byte)0, (byte)255, (byte)255), magenta.Get(4 + 30, 4 + 30));
        var checker = Overview.Compose(items, OverviewBackdrop.Checker, tile: 32, columns: 4, gap: 4);
        var p = checker.Get(4 + 30, 4 + 30);
        Assert.True(p.R == p.G && p.G == p.B);
    }
}
