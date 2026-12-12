using System.Security.Cryptography;
using System.Text.RegularExpressions;
using VBear.AssetTool;

namespace VBear.AssetTool.Tests;

/// <summary>
/// Runs a test only when the local-only built-in bear art (raw/ and keyed/ PNGs, never committed) is on this disk.
/// On a fresh clone it shows up as skipped, not as passed.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LocalArtFactAttribute : FactAttribute
{
    public LocalArtFactAttribute()
    {
        if (!BuiltinAssetsTests.LocalArtPresent())
            Skip = "the built-in bear PNGs are local-only (not in git); this machine does not have them";
    }
}

/// <summary>
/// Checks assets/studio/builtin/SOURCES.md and the manifest (both committed), plus the install pipeline on synthetic
/// pictures. The tests marked <see cref="LocalArtFactAttribute"/> additionally check the real, uncommitted art.
/// </summary>
public sealed class BuiltinAssetsTests
{
    private sealed record Row(string Id, string Raw, string RawSha, string Keyed, string KeyedSha, int Width, int Height);

    /// <summary>True when every raw and keyed PNG that SOURCES.md lists exists locally.</summary>
    internal static bool LocalArtPresent()
    {
        try
        {
            var rows = ReadSources();
            return rows.Count > 0 && rows.All(r =>
                File.Exists(Path.Combine(BuiltinDir(), r.Raw)) && File.Exists(Path.Combine(BuiltinDir(), r.Keyed)));
        }
        catch { return false; }
    }

    private static string BuiltinDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VBear.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "assets", "studio", "builtin");
    }

    private static List<Row> ReadSources()
    {
        var rows = new List<Row>();
        var pattern = new Regex(@"^\|\s*(B\d{2})\s*\|[^|]*\|\s*(\S+)\s*\|\s*([0-9a-f]{64})\s*\|[^|]*\|\s*(\S+)\s*\|\s*([0-9a-f]{64})\s*\|\s*(\d+)x(\d+)\s*\|$");
        foreach (var line in File.ReadAllLines(Path.Combine(BuiltinDir(), "SOURCES.md")))
        {
            var m = pattern.Match(line);
            if (m.Success)
                rows.Add(new Row(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value,
                    m.Groups[5].Value, int.Parse(m.Groups[6].Value), int.Parse(m.Groups[7].Value)));
        }
        return rows;
    }

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    [Fact]
    public void SourcesListsExactlyB01ToB16()
    {
        Assert.Equal(Enumerable.Range(1, 16).Select(i => $"B{i:00}"), ReadSources().Select(r => r.Id));
    }

    // The five office objects keep their layout asset ids; the manifest points each at its B12～B16 picture.
    private static readonly Dictionary<string, string> PlaceholderOf = new()
    {
        ["B12"] = "desk", ["B13"] = "sofa", ["B14"] = "coffee", ["B15"] = "charger", ["B16"] = "plant",
    };

    [LocalArtFact]
    public void RawFilesMatchTheirRecordedSha256()
    {
        foreach (var r in ReadSources())
            Assert.Equal(r.RawSha, Sha(Path.Combine(BuiltinDir(), r.Raw)));
    }

    [LocalArtFact]
    public void B02RawIsTheCopyOfTheApprovedCandidateWhenTheCandidateIsPresent()
    {
        var candidate = Path.Combine(BuiltinDir(), "raw", "candidates", "B02-c2.png"); // local only, never committed
        if (!File.Exists(candidate)) return;
        Assert.Equal(Sha(candidate), Sha(Path.Combine(BuiltinDir(), "raw", "B02.png")));
    }

    [LocalArtFact]
    public void KeyedFilesAreValidPngsWithTransparentCornersAndTheRecordedHashAndSize()
    {
        foreach (var r in ReadSources())
        {
            var path = Path.Combine(BuiltinDir(), r.Keyed);
            Assert.True(new FileInfo(path).Length <= 1_000_000, $"{r.Id} is over 1 MB");
            Assert.Equal(r.KeyedSha, Sha(path));
            var img = PngCodec.ReadFile(path);
            Assert.Equal((r.Width, r.Height), (img.Width, img.Height));
            foreach (var (x, y) in new[] { (0, 0), (img.Width - 1, 0), (0, img.Height - 1), (img.Width - 1, img.Height - 1) })
                Assert.Equal(0, img.Get(x, y).A);
            Assert.Contains(Enumerable.Range(0, img.Width * img.Height), i => img.Pixels[i * 4 + 3] == 255);
        }
    }

    [LocalArtFact]
    public void KeyedFilesAreReproducibleFromRaw()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "vb2-repro-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(tmp, "raw"));
            foreach (var r in ReadSources())
                File.Copy(Path.Combine(BuiltinDir(), r.Raw), Path.Combine(tmp, "raw", Path.GetFileName(r.Raw)));
            BuiltinInstaller.Install(tmp, BuiltinInstaller.DefaultEntries, new KeyingOptions());
            foreach (var r in ReadSources())
                Assert.Equal(r.KeyedSha, Sha(Path.Combine(tmp, "keyed", Path.GetFileName(r.Keyed))));
        }
        finally { try { Directory.Delete(tmp, true); } catch { /* best effort */ } }
    }

    [Fact]
    public void ManifestPrefersKeyedAndKeepsThePlaceholderAsFallback()
    {
        var manifest = File.ReadAllText(Path.Combine(BuiltinDir(), "..", "manifest.json"));
        foreach (var r in ReadSources())
        {
            var keyedAt = manifest.IndexOf($"builtin/{r.Keyed}", StringComparison.Ordinal);
            var placeholder = PlaceholderOf.TryGetValue(r.Id, out var name) ? name : r.Id;
            var placeholderAt = manifest.IndexOf($"placeholder/{placeholder}.svg", StringComparison.Ordinal);
            Assert.True(keyedAt >= 0 && placeholderAt > keyedAt, $"{r.Id} manifest order");
        }
    }

    [Fact]
    public void EveryManifestPlaceholderExistsAndOfficeObjectsAndIdleBearsUseTheSecondBatch()
    {
        var assets = Path.GetFullPath(Path.Combine(BuiltinDir(), ".."));
        var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(assets, "manifest.json")));
        var byId = manifest.RootElement.GetProperty("assets").EnumerateArray()
            .ToDictionary(a => a.GetProperty("id").GetString()!,
                a => a.GetProperty("candidates").EnumerateArray().Select(c => c.GetString()!).ToArray());
        foreach (var (id, candidates) in byId)
        {
            Assert.Equal(2, candidates.Length);
            Assert.StartsWith("builtin/keyed/", candidates[0]);
            Assert.StartsWith("placeholder/", candidates[1]);
            Assert.True(File.Exists(Path.Combine(assets, candidates[1])), $"{id}: missing placeholder {candidates[1]}");
        }
        foreach (var (picture, id) in PlaceholderOf)
            Assert.Equal($"builtin/keyed/{picture}.png", byId[id][0]);
        foreach (var id in new[] { "B09", "B10", "B11" })
            Assert.Equal($"builtin/keyed/{id}.png", byId[id][0]);
    }

    [LocalArtFact]
    public void SecondBatchKeepsAtLeast80FromTheScreenColourAndHasNoBlueFringe()
    {
        // report.json is what the installer measured; B01～B08 are the first batch and keep their own limits.
        using var report = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(BuiltinDir(), "keyed", "report.json")));
        var files = report.RootElement.GetProperty("files").EnumerateArray().ToDictionary(f => f.GetProperty("id").GetString()!);
        foreach (var id in Enumerable.Range(9, 8).Select(i => $"B{i:00}"))
            Assert.True(files[id].GetProperty("stats").GetProperty("minDistanceOfOpaquePixels").GetDouble() >= 80, $"{id} min distance");
        // Measured on the pixels themselves. A fringe is a soft-edge pixel that leans blue like the screen: none may exist.
        // A fully opaque pixel that is strongly blue is the artwork's own colour; only B10's phone body has a few (b-max(r,g) = 49).
        foreach (var id in Enumerable.Range(9, 8).Select(i => $"B{i:00}"))
        {
            var img = PngCodec.ReadFile(Path.Combine(BuiltinDir(), "keyed", id + ".png"));
            int fringe = 0, opaqueBlue = 0;
            for (int i = 0; i < img.Width * img.Height; i++)
            {
                int r = img.Pixels[i * 4], g = img.Pixels[i * 4 + 1], b = img.Pixels[i * 4 + 2], a = img.Pixels[i * 4 + 3];
                int lean = b - Math.Max(r, g);
                if (a is > 20 and < 255 && lean > 25) fringe++;
                if (a > 20 && lean > 45) opaqueBlue++;
            }
            Assert.True(fringe == 0, $"{id}: {fringe} blue fringe pixels");
            Assert.True(opaqueBlue <= (id == "B10" ? 5 : 0), $"{id}: {opaqueBlue} strongly blue pixels");
        }
    }

    [Fact]
    public void InstallingSyntheticPicturesProducesAllSixteenKeyedFilesWithoutAnyRealArt()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "vb2-synth-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(tmp, "raw"));
            foreach (var e in BuiltinInstaller.DefaultEntries)
            {
                var bg = e.Background.Equals("auto", StringComparison.OrdinalIgnoreCase) ? new Rgb(12, 250, 4) : Rgb.Parse(e.Background);
                var img = new RgbaImage(64, 64);
                img.Fill(bg.R, bg.G, bg.B);
                for (int y = 16; y < 48; y++)
                    for (int x = 16; x < 48; x++) img.Set(x, y, 90, 60, 40);   // a flat brown block stands in for the art
                PngCodec.WriteFile(Path.Combine(tmp, "raw", e.Id + ".png"), img);
            }
            var result = BuiltinInstaller.Install(tmp, BuiltinInstaller.DefaultEntries, new KeyingOptions());
            Assert.Equal(Enumerable.Range(1, 16).Select(i => $"B{i:00}"), result.Files.Select(f => f.Id));
            foreach (var f in result.Files)
            {
                var path = Path.Combine(tmp, "keyed", f.Id + ".png");
                Assert.Equal(f.KeyedSha256, Sha(path));
                var img = PngCodec.ReadFile(path);
                Assert.Equal((64, 64), (img.Width, img.Height));
                Assert.Equal(0, img.Get(0, 0).A);
                Assert.Equal(255, img.Get(32, 32).A);
                Assert.True(f.Stats.MinDistanceOfOpaquePixels >= 80, $"{f.Id} min distance");
            }
            Assert.True(File.Exists(Path.Combine(tmp, "keyed", "report.json")));
        }
        finally { try { Directory.Delete(tmp, true); } catch { /* best effort */ } }
    }
}
