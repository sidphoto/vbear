using VBear.AssetTool;

namespace VBear.AssetTool.Tests;

public class ChromaKeyerTests
{
    private static readonly Rgb Blue = KeyingOptions.DefaultBackground; // #0047BB = (0,71,187)
    private static readonly (byte R, byte G, byte B) Fur = (40, 36, 34);

    /// <summary>
    /// 64x64 blue screen. A 36x36 dark body at (14,14) with:
    ///  - a 6x6 enclosed blue island at (28,28)   (the gap between chair legs)
    ///  - a 6x6 bright cyan block at (18,18)      (the V mark, ~100 away from the blue)
    /// </summary>
    private static RgbaImage Scene()
    {
        var img = new RgbaImage(64, 64);
        img.Fill(Blue.R, Blue.G, Blue.B);
        for (int y = 14; y < 50; y++)
            for (int x = 14; x < 50; x++) img.Set(x, y, Fur.R, Fur.G, Fur.B);
        for (int y = 28; y < 34; y++)
            for (int x = 28; x < 34; x++) img.Set(x, y, Blue.R, Blue.G, Blue.B);
        for (int y = 18; y < 24; y++)
            for (int x = 18; x < 24; x++) img.Set(x, y, 70, 200, 230);
        return img;
    }

    private static double Dist((byte R, byte G, byte B) c) =>
        Math.Sqrt(Math.Pow(c.R - Blue.R, 2) + Math.Pow(c.G - Blue.G, 2) + Math.Pow(c.B - Blue.B, 2));

    [Fact]
    public void BorderBackgroundBecomesTransparent()
    {
        var res = ChromaKeyer.Key(Scene(), new KeyingOptions());
        Assert.Equal(0, res.Image.Get(0, 0).A);
        Assert.Equal(0, res.Image.Get(63, 63).A);
        Assert.Equal(0, res.Image.Get(5, 40).A);
    }

    [Fact]
    public void EnclosedBackgroundIslandBecomesTransparent()
    {
        var res = ChromaKeyer.Key(Scene(), new KeyingOptions());
        Assert.Equal(0, res.Image.Get(30, 30).A);
        Assert.Equal(0, res.Image.Get(28, 28).A);
        Assert.Equal(1, res.Stats.EnclosedBackgroundRegions);
        Assert.Equal(36, res.Stats.EnclosedBackgroundPixels);
        Assert.Equal(2, res.Stats.BackgroundRegions); // outer + island
    }

    [Fact]
    public void BrightCyanAboutHundredFromBlueIsKeptUntouched()
    {
        Assert.InRange(Dist((70, 200, 230)), 95, 160); // the test colour really is a "V" colour
        var res = ChromaKeyer.Key(Scene(), new KeyingOptions());
        for (int y = 18; y < 24; y++)
            for (int x = 18; x < 24; x++)
                Assert.Equal(((byte)70, (byte)200, (byte)230, (byte)255), res.Image.Get(x, y));
        Assert.False(res.Stats.GlowHoleHint);
        Assert.Equal(0, res.Stats.GlowPixelsLost);
    }

    [Fact]
    public void ActualVLikeColourAtDistanceHundredIsKept()
    {
        // (0,71,187) + (0, 100, 0) -> distance exactly 100, bright green-cyan inside the body.
        var img = Scene();
        img.Set(20, 40, 0, 171, 187);
        var res = ChromaKeyer.Key(img, new KeyingOptions());
        Assert.Equal(((byte)0, (byte)171, (byte)187, (byte)255), res.Image.Get(20, 40));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(59)]
    [InlineData(60)]
    public void PixelsWithinSixtyOfBackgroundAreTransparentEvenInsideTheBody(int d)
    {
        var img = Scene();
        // A lone near-blue pixel deep inside the body: image-wide classification must drop it.
        img.Set(40, 20, Blue.R, (byte)(Blue.G + d), Blue.B);
        var res = ChromaKeyer.Key(img, new KeyingOptions());
        Assert.Equal(0, res.Image.Get(40, 20).A);
    }

    [Fact]
    public void PixelJustOverSixtyInsideTheBodyIsNotRemoved()
    {
        var img = Scene();
        img.Set(40, 20, Blue.R, (byte)(Blue.G + 61), Blue.B);
        var res = ChromaKeyer.Key(img, new KeyingOptions());
        Assert.Equal(255, res.Image.Get(40, 20).A);
    }

    [Fact]
    public void EdgeIsSoftAndHasNoBlueSpill()
    {
        // Half blue / half fur edge pixel column between the background and the body.
        var img = new RgbaImage(40, 20);
        img.Fill(Blue.R, Blue.G, Blue.B);
        for (int y = 0; y < 20; y++)
        {
            for (int x = 21; x < 40; x++) img.Set(x, y, Fur.R, Fur.G, Fur.B);
            img.Set(20, y, (byte)((Fur.R + Blue.R) / 2), (byte)((Fur.G + Blue.G) / 2), (byte)((Fur.B + Blue.B) / 2));
        }
        var res = ChromaKeyer.Key(img, new KeyingOptions());
        var edge = res.Image.Get(20, 10);
        Assert.InRange(edge.A, 60, 200);               // partially transparent
        Assert.InRange(edge.B, 0, Fur.B + 12);          // blue was un-mixed, not left in
        Assert.Equal(0, res.Image.Get(10, 10).A);
        Assert.Equal(255, res.Image.Get(30, 10).A);
    }

    [Fact]
    public void BackgroundCanBeEstimatedFromCorners()
    {
        var img = new RgbaImage(64, 64);
        img.Fill(12, 250, 4); // green screen
        for (int y = 20; y < 44; y++)
            for (int x = 20; x < 44; x++) img.Set(x, y, 30, 30, 30);
        var res = ChromaKeyer.Key(img, new KeyingOptions { EstimateBackground = true });
        Assert.Equal("#0CFA04", res.Stats.BackgroundHex);
        Assert.Equal("corners", res.Stats.BackgroundSource);
        Assert.Equal(0, res.Image.Get(2, 2).A);
        Assert.Equal(255, res.Image.Get(30, 30).A);
    }

    [Fact]
    public void WrongBackgroundIsFlaggedInsteadOfSilentlyPassing()
    {
        var img = new RgbaImage(32, 32);
        img.Fill(12, 250, 4);
        var res = ChromaKeyer.Key(img, new KeyingOptions()); // default blue on a green image
        Assert.Equal(0, res.Stats.TransparentRatio);
        Assert.Contains(res.Stats.Warnings, w => w.Contains("透明比例"));
    }

    [Fact]
    public void LostGlowIsReportedAsHoleHint()
    {
        // Red screen; an orange glow block ~57 away from it (inside the "within 60" ball) is keyed away,
        // and because it is bright, saturated and a different hue, the report must flag it.
        var bg = new Rgb(200, 40, 40);
        var img = new RgbaImage(64, 64);
        img.Fill(bg.R, bg.G, bg.B);
        for (int y = 14; y < 50; y++)
            for (int x = 14; x < 50; x++) img.Set(x, y, 40, 36, 34);
        for (int y = 30; y < 34; y++)
            for (int x = 30; x < 34; x++) img.Set(x, y, 220, 90, 20);
        var res = ChromaKeyer.Key(img, new KeyingOptions { Background = bg });
        Assert.Equal(0, res.Image.Get(31, 31).A);
        Assert.True(res.Stats.GlowHoleHint);
        Assert.Equal(16, res.Stats.GlowPixelsLost);
        Assert.NotEmpty(res.Stats.GlowLostExamples);
    }

    [Fact]
    public void InvalidOptionsAreRejected()
    {
        var img = Scene();
        Assert.Throws<ArgumentException>(() => ChromaKeyer.Key(img, new KeyingOptions { LowThreshold = -1 }));
        Assert.Throws<ArgumentException>(() => ChromaKeyer.Key(img, new KeyingOptions { LowThreshold = 80, HighThreshold = 60 }));
    }

    [Fact]
    public void SourceIsNeverMutated()
    {
        var img = Scene();
        var before = (byte[])img.Pixels.Clone();
        ChromaKeyer.Key(img, new KeyingOptions());
        Assert.Equal(before, img.Pixels);
    }
}
