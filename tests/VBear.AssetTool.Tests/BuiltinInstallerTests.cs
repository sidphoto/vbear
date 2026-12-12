using VBear.AssetTool;

namespace VBear.AssetTool.Tests;

public sealed class BuiltinInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vb2-install-" + Guid.NewGuid().ToString("N"));

    public BuiltinInstallerTests() => Directory.CreateDirectory(Path.Combine(_root, "raw"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    private void MakeRaw(string id, Rgb bg, int size = 48)
    {
        var img = new RgbaImage(size, size);
        img.Fill(bg.R, bg.G, bg.B);
        for (int y = size / 4; y < size * 3 / 4; y++)
            for (int x = size / 4; x < size * 3 / 4; x++) img.Set(x, y, 40, 36, 34);
        PngCodec.WriteFile(Path.Combine(_root, "raw", id + ".png"), img);
    }

    private static IReadOnlyList<InstallEntry> One(string id = "B01", string bg = "#0047BB") => [new InstallEntry(id, bg)];

    [Fact]
    public void WritesOnlyIntoKeyedAndLeavesRawUntouched()
    {
        MakeRaw("B01", KeyingOptions.DefaultBackground);
        MakeRaw("B02", new Rgb(12, 250, 4));
        var rawBefore = Directory.GetFiles(Path.Combine(_root, "raw")).ToDictionary(f => f, File.ReadAllBytes);

        var result = BuiltinInstaller.Install(_root, [new("B01", "#0047BB"), new("B02", "auto")], new KeyingOptions());

        Assert.Equal(2, result.Files.Count);
        Assert.Equal(0, PngCodec.ReadFile(Path.Combine(_root, "keyed", "B01.png")).Get(0, 0).A);
        Assert.Equal(0, PngCodec.ReadFile(Path.Combine(_root, "keyed", "B02.png")).Get(0, 0).A);
        Assert.True(File.Exists(Path.Combine(_root, "keyed", "report.json")));
        foreach (var (path, bytes) in rawBefore) Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(rawBefore.Keys.Order(), Directory.GetFiles(Path.Combine(_root, "raw")).Order());
        Assert.Equal(["B01.png", "B02.png", "report.json"],
            Directory.GetFiles(Path.Combine(_root, "keyed")).Select(f => Path.GetFileName(f)!).Order().ToArray());
    }

    [Fact]
    public void ReportRecordsEachFilesOwnThresholdsIncludingAnOverride()
    {
        MakeRaw("B01", KeyingOptions.DefaultBackground);
        MakeRaw("B02", new Rgb(12, 250, 4));

        var result = BuiltinInstaller.Install(_root, [new("B01", "#0047BB"), new("B02", "auto", 300)], new KeyingOptions());

        Assert.Equal(140, result.Files[0].High);
        Assert.Equal(300, result.Files[1].High);
        Assert.Equal(new KeyingOptions().LowThreshold, result.Files[1].Low);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "keyed", "report.json")));
        var files = doc.RootElement.GetProperty("files");
        Assert.Equal(140, files[0].GetProperty("high").GetDouble());
        Assert.Equal(300, files[1].GetProperty("high").GetDouble());
    }

    [Fact]
    public void RefusesAKeyedFolderThatPointsAtRaw()
    {
        MakeRaw("B01", KeyingOptions.DefaultBackground);
        Directory.CreateSymbolicLink(Path.Combine(_root, "keyed"), Path.Combine(_root, "raw"));
        var before = File.ReadAllBytes(Path.Combine(_root, "raw", "B01.png"));

        var ex = Assert.Throws<InvalidOperationException>(() => BuiltinInstaller.Install(_root, One(), new KeyingOptions()));

        Assert.Contains("raw", ex.Message);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(_root, "raw", "B01.png")));
        Assert.False(File.Exists(Path.Combine(_root, "raw", "report.json")));
    }

    [Fact]
    public void RefusesAKeyedFolderLinkedThroughAnotherRelativeLink()
    {
        MakeRaw("B01", KeyingOptions.DefaultBackground);
        var elsewhere = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Directory.CreateSymbolicLink(Path.Combine(elsewhere, "hop"), "../raw");
        Directory.CreateSymbolicLink(Path.Combine(_root, "keyed"), "elsewhere/hop");

        Assert.Throws<InvalidOperationException>(() => BuiltinInstaller.Install(_root, One(), new KeyingOptions()));
    }

    [Fact]
    public void RefusesAnOutputFileThatIsALinkIntoRaw()
    {
        MakeRaw("B01", KeyingOptions.DefaultBackground);
        Directory.CreateDirectory(Path.Combine(_root, "keyed"));
        File.CreateSymbolicLink(Path.Combine(_root, "keyed", "B01.png"), Path.Combine(_root, "raw", "B01.png"));
        var before = File.ReadAllBytes(Path.Combine(_root, "raw", "B01.png"));

        Assert.Throws<InvalidOperationException>(() => BuiltinInstaller.Install(_root, One(), new KeyingOptions()));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(_root, "raw", "B01.png")));
    }

    [Theory]
    [InlineData("../B01")]
    [InlineData("B1")]
    [InlineData("B01.png")]
    [InlineData("raw/B01")]
    public void RejectsIdsThatCouldEscapeTheFolder(string id)
    {
        MakeRaw("B01", KeyingOptions.DefaultBackground);
        Assert.Throws<ArgumentException>(() => BuiltinInstaller.Install(_root, One(id), new KeyingOptions()));
    }

    [Theory]
    [InlineData(66)]
    [InlineData(80)]
    public void RefusesAKeyThresholdOfSixtySixOrMore(double low)
    {
        MakeRaw("B01", KeyingOptions.DefaultBackground);
        Assert.Throws<ArgumentException>(() => BuiltinInstaller.Install(_root, One(), new KeyingOptions { LowThreshold = low }));
        Assert.False(Directory.Exists(Path.Combine(_root, "keyed")));
    }

    [Fact]
    public void AcceptsSixtyFiveAndRecordsTheThreshold()
    {
        MakeRaw("B01", KeyingOptions.DefaultBackground);
        var result = BuiltinInstaller.Install(_root, One(), new KeyingOptions { LowThreshold = 65 });
        Assert.Equal(65, result.Parameters.Low);
    }

    [Fact]
    public void APerFileLowIsRecordedAndOnlyAppliesToThatFile()
    {
        MakeRaw("B01", KeyingOptions.DefaultBackground);
        MakeRaw("B10", KeyingOptions.DefaultBackground);
        var result = BuiltinInstaller.Install(_root, [new("B01", "#0047BB"), new("B10", "#0047BB", Low: 85)], new KeyingOptions());
        Assert.Equal(60, result.Files[0].Low);
        Assert.Equal(85, result.Files[1].Low);
        Assert.Equal(60, result.Parameters.Low);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "keyed", "report.json")));
        Assert.Equal(85, doc.RootElement.GetProperty("files")[1].GetProperty("low").GetDouble());
    }

    [Fact]
    public void APerFileLowAboveTheEntryCapIsRefusedBeforeAnythingIsWritten()
    {
        MakeRaw("B10", KeyingOptions.DefaultBackground);
        Assert.Throws<ArgumentException>(() =>
            BuiltinInstaller.Install(_root, [new("B10", "#0047BB", Low: BuiltinInstaller.MaxEntryLowThreshold + 1)], new KeyingOptions()));
        Assert.False(Directory.Exists(Path.Combine(_root, "keyed")));
    }

    [Theory]
    [InlineData(-0.001)]
    [InlineData(-1)]
    [InlineData(-85)]
    [InlineData(91)]
    public void APerFileLowOutsideZeroToTheCapIsRefusedBeforeAnythingIsReadOrWritten(double low)
    {
        // No raw file exists: a refusal must come from the entry check, not from a missing file.
        var ex = Assert.Throws<ArgumentException>(() =>
            BuiltinInstaller.Install(_root, [new("B10", "#0047BB", Low: low)], new KeyingOptions()));
        Assert.Contains("low", ex.Message);
        Assert.False(Directory.Exists(Path.Combine(_root, "keyed")));
        Assert.False(File.Exists(Path.Combine(_root, "keyed", "report.json")));
    }

    [Fact]
    public void ABadLowOnLaterEntryStopsTheWholeBatchBeforeAnyFileIsWritten()
    {
        MakeRaw("B01", KeyingOptions.DefaultBackground);
        MakeRaw("B02", KeyingOptions.DefaultBackground);
        Assert.Throws<ArgumentException>(() =>
            BuiltinInstaller.Install(_root, [new("B01", "#0047BB"), new("B02", "#0047BB", Low: -5)], new KeyingOptions()));
        Assert.False(Directory.Exists(Path.Combine(_root, "keyed")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void APerFileLowAtTheBoundariesIsAccepted(double low)
    {
        MakeRaw("B10", KeyingOptions.DefaultBackground);
        var result = BuiltinInstaller.Install(_root, [new("B10", "#0047BB", Low: low)], new KeyingOptions());
        Assert.Single(result.Files);
        Assert.Equal(low, result.Files[0].Low);
        Assert.True(File.Exists(Path.Combine(_root, "keyed", "B10.png")));
    }

    [Fact]
    public void MissingRawFileFailsBeforeAnythingIsWritten()
    {
        MakeRaw("B01", KeyingOptions.DefaultBackground);
        Assert.Throws<IOException>(() => BuiltinInstaller.Install(_root, [new("B01", "#0047BB"), new("B02", "auto")], new KeyingOptions()));
        Assert.False(File.Exists(Path.Combine(_root, "keyed", "B01.png")));
    }

    [Fact]
    public void ShrinksProportionallyWhenOverBudgetAndFailsBelowTheFloor()
    {
        var rnd = new Random(7);
        var img = new RgbaImage(1200, 1200);
        for (int i = 0; i < img.Pixels.Length; i++) img.Pixels[i] = (byte)rnd.Next(256);
        for (int i = 3; i < img.Pixels.Length; i += 4) img.Pixels[i] = 255;

        var (small, bytes, scaled) = BuiltinInstaller.FitToBudget(img, 3_500_000);
        Assert.True(scaled);
        Assert.True(bytes.Length <= 3_500_000);
        Assert.Equal(small.Width, small.Height);
        Assert.InRange(small.Width, 512, 1199);

        Assert.Throws<InvalidOperationException>(() => BuiltinInstaller.FitToBudget(img, 10_000));
    }

    [Fact]
    public void DownscaleKeepsTransparentPixelsFromBleedingColour()
    {
        var img = new RgbaImage(8, 8);              // fully transparent black
        for (int y = 0; y < 8; y++) img.Set(7, y, 200, 100, 50, 255);
        var small = BuiltinInstaller.Downscale(img, 4, 4);
        var edge = small.Get(3, 0);
        Assert.Equal((200, 100, 50), (edge.R, edge.G, edge.B));
        Assert.Equal(0, small.Get(0, 0).A);
    }

    [Fact]
    public void DespillRemovesBlueAndGreenRimsFromSilhouettePixels()
    {
        // A dark body with a one-pixel rim that is 40% screen colour (what an anti-aliased edge looks like).
        Rgb[] screens = [new(0x00, 0x47, 0xBB), new(0x0C, 0xFA, 0x04)];
        foreach (var screen in screens)
        {
            var img = new RgbaImage(32, 32);
            img.Fill(screen.R, screen.G, screen.B);
            for (int y = 8; y < 24; y++)
                for (int x = 8; x < 24; x++) img.Set(x, y, 40, 36, 34);
            for (int y = 8; y < 24; y++)
            {
                byte Mix(int body, int bgc) => (byte)Math.Round(body * 0.6 + bgc * 0.4);
                img.Set(8, y, Mix(40, screen.R), Mix(36, screen.G), Mix(34, screen.B));
            }
            var keyed = ChromaKeyer.Key(img, new KeyingOptions { EstimateBackground = false, Background = screen, HighThreshold = 300 }).Image;
            for (int y = 10; y < 22; y++)
            {
                var (r, g, b, a) = keyed.Get(8, y);
                if (a == 0) continue;
                int dominant = screen.G > screen.B ? g : b;
                int others = screen.G > screen.B ? Math.Max(r, b) : Math.Max(r, g);
                Assert.True(dominant <= others + 1, $"rim at (8,{y}) still shows the screen colour: {r},{g},{b}");
            }
        }
    }
}
