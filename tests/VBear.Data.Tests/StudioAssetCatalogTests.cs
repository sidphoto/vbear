using System.Text;
using VBear.Data.Studio;

namespace VBear.Data.Tests;

public class StudioAssetCatalogTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0];

    private static string Manifest(string id, params string[] candidates) =>
        "{\"schemaVersion\":1,\"assets\":[{\"id\":\"" + id + "\",\"kind\":\"bear\",\"candidates\":["
        + string.Join(",", candidates.Select(c => "\"" + c + "\"")) + "]}]}";

    private static string Setup(TempHome home, string manifest)
    {
        var root = Path.Combine(home.Path, "studio");
        Directory.CreateDirectory(Path.Combine(root, "placeholder"));
        Directory.CreateDirectory(Path.Combine(root, "builtin", "keyed"));
        File.WriteAllText(Path.Combine(root, "manifest.json"), manifest);
        File.WriteAllText(Path.Combine(root, "placeholder", "B01.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        return root;
    }

    [Fact]
    public void Placeholder_is_used_when_no_keyed_art_exists()
    {
        using var home = new TempHome();
        var root = Setup(home, Manifest("B01", "builtin/keyed/B01.png", "placeholder/B01.svg"));
        var asset = StudioAssetCatalog.Load(root).Resolve("B01");
        Assert.NotNull(asset);
        Assert.Equal("image/svg+xml", asset!.ContentType);
        Assert.EndsWith(Path.Combine("placeholder", "B01.svg"), asset.FullPath);
    }

    [Fact]
    public void Keyed_art_wins_over_the_placeholder_as_soon_as_it_exists()
    {
        using var home = new TempHome();
        var root = Setup(home, Manifest("B01", "builtin/keyed/B01.png", "placeholder/B01.svg"));
        var catalog = StudioAssetCatalog.Load(root);
        Assert.Equal("image/svg+xml", catalog.Resolve("B01")!.ContentType);

        File.WriteAllBytes(Path.Combine(root, "builtin", "keyed", "B01.png"), Png);
        var asset = catalog.Resolve("B01")!;   // same catalog instance: no restart needed
        Assert.Equal("image/png", asset.ContentType);
        Assert.EndsWith(Path.Combine("keyed", "B01.png"), asset.FullPath);
    }

    [Fact]
    public void A_fake_png_without_the_png_signature_is_skipped()
    {
        using var home = new TempHome();
        var root = Setup(home, Manifest("B01", "builtin/keyed/B01.png", "placeholder/B01.svg"));
        File.WriteAllText(Path.Combine(root, "builtin", "keyed", "B01.png"), "<html>not a png</html>");
        Assert.Equal("image/svg+xml", StudioAssetCatalog.Load(root).Resolve("B01")!.ContentType);
    }

    [Fact]
    public void Unknown_ids_and_unsupported_extensions_resolve_to_nothing()
    {
        using var home = new TempHome();
        var root = Setup(home, Manifest("B01", "placeholder/B01.svg", "placeholder/notes.txt"));
        File.WriteAllText(Path.Combine(root, "placeholder", "notes.txt"), "x");
        var catalog = StudioAssetCatalog.Load(root);
        Assert.Null(catalog.Resolve("nope"));
        Assert.Null(catalog.Resolve("../manifest"));
        Assert.Null(catalog.Resolve("manifest.json"));
    }

    [Theory]
    [InlineData("../secret.png")]
    [InlineData("builtin/../../secret.png")]
    [InlineData("/etc/hosts")]
    public void Manifest_candidates_that_escape_the_root_are_dropped_with_a_warning(string evil)
    {
        using var home = new TempHome();
        var root = Setup(home, Manifest("B01", evil));
        File.WriteAllBytes(Path.Combine(home.Path, "secret.png"), Png);
        var warnings = new List<string>();
        var catalog = StudioAssetCatalog.Load(root, warnings.Add);
        Assert.Null(catalog.Resolve("B01"));
        Assert.Contains(warnings, w => w.Contains("不在 assets/studio"));
    }

    [Fact]
    public void A_symlink_inside_the_root_pointing_outside_is_not_served()
    {
        using var home = new TempHome();
        var root = Setup(home, Manifest("B01", "builtin/keyed/B01.png"));
        var outside = Path.Combine(home.Path, "outside.png");
        File.WriteAllBytes(outside, Png);
        File.CreateSymbolicLink(Path.Combine(root, "builtin", "keyed", "B01.png"), outside);
        Assert.Null(StudioAssetCatalog.Load(root).Resolve("B01"));
    }

    [Fact]
    public void Missing_manifest_gives_an_empty_catalog_and_a_warning()
    {
        using var home = new TempHome();
        var warnings = new List<string>();
        var catalog = StudioAssetCatalog.Load(Path.Combine(home.Path, "nowhere"), warnings.Add);
        Assert.Empty(catalog.AssetIds);
        Assert.Single(warnings);
    }

    [Fact]
    public void The_real_manifest_registers_every_bear_and_furniture_asset_and_every_placeholder_resolves()
    {
        var root = FindRepoAssets();
        var catalog = StudioAssetCatalog.Load(root);
        string[] expected = [.. Enumerable.Range(1, 11).Select(i => $"B{i:00}"), "desk", "sofa", "coffee", "charger", "plant"];
        Assert.Equal(expected.Order(), catalog.AssetIds.Order());
        foreach (var id in expected)
        {
            var asset = catalog.Resolve(id);
            Assert.NotNull(asset);
            Assert.True(File.Exists(asset!.FullPath));
        }
    }

    private static string FindRepoAssets()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var studio = Path.Combine(d.FullName, "assets", "studio");
            if (File.Exists(Path.Combine(studio, "manifest.json"))) return studio;
        }
        throw new InvalidOperationException("assets/studio/manifest.json not found above the test binary");
    }
}
