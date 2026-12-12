using System.Security.Cryptography;
using System.Text.RegularExpressions;
using VBear.AssetTool;

namespace VBear.AssetTool.Tests;

/// <summary>Checks the committed built-in art against assets/studio/builtin/SOURCES.md.</summary>
public sealed class BuiltinAssetsTests
{
    private sealed record Row(string Id, string Raw, string RawSha, string Keyed, string KeyedSha, int Width, int Height);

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
    public void SourcesListsExactlyB01ToB08()
    {
        Assert.Equal(Enumerable.Range(1, 8).Select(i => $"B0{i}"), ReadSources().Select(r => r.Id));
    }

    [Fact]
    public void RawFilesMatchTheirRecordedSha256()
    {
        foreach (var r in ReadSources())
            Assert.Equal(r.RawSha, Sha(Path.Combine(BuiltinDir(), r.Raw)));
    }

    [Fact]
    public void B02RawIsTheCopyOfTheApprovedCandidateWhenTheCandidateIsPresent()
    {
        var candidate = Path.Combine(BuiltinDir(), "raw", "candidates", "B02-c2.png"); // local only, never committed
        if (!File.Exists(candidate)) return;
        Assert.Equal(Sha(candidate), Sha(Path.Combine(BuiltinDir(), "raw", "B02.png")));
    }

    [Fact]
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

    [Fact]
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
            var placeholderAt = manifest.IndexOf($"placeholder/{r.Id}.svg", StringComparison.Ordinal);
            Assert.True(keyedAt >= 0 && placeholderAt > keyedAt, $"{r.Id} manifest order");
        }
    }
}
