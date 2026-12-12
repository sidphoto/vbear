using System.Buffers.Binary;
using System.Text;
using VBear.Core.Studio;
using VBear.Data.Studio;

namespace VBear.Data.Tests;

/// <summary>Builds the smallest byte strings that look like PNG or WebP files (checksums are not checked by the server).</summary>
internal static class FakeImages
{
    public static byte[] Png(int width = 16, int height = 16)
    {
        var b = new List<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        b.AddRange([0, 0, 0, 13]);
        b.AddRange("IHDR"u8.ToArray());
        var dims = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(dims, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(dims.AsSpan(4), (uint)height);
        b.AddRange(dims);
        b.AddRange([8, 6, 0, 0, 0]);
        b.AddRange([0, 0, 0, 0]);                                   // IHDR crc
        b.AddRange([0, 0, 0, 0, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82]);   // IEND
        return [.. b];
    }

    /// <summary>A lossless (VP8L) WebP header with the given size.</summary>
    public static byte[] WebpLossless(int width = 16, int height = 16)
    {
        var body = new byte[4 + 8 + 5 + 12];   // "WEBP" + chunk header + signature/size bits + a little padding
        "WEBP"u8.CopyTo(body);
        "VP8L"u8.CopyTo(body.AsSpan(4));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), 9);
        body[12] = 0x2F;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13), (uint)((width - 1) | ((height - 1) << 14)));
        return Riff(body);
    }

    /// <summary>An extended (VP8X) WebP header with the given size.</summary>
    public static byte[] WebpExtended(int width = 16, int height = 16)
    {
        var body = new byte[4 + 8 + 10];
        "WEBP"u8.CopyTo(body);
        "VP8X"u8.CopyTo(body.AsSpan(4));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), 10);
        body[16] = (byte)((width - 1) & 0xFF); body[17] = (byte)(((width - 1) >> 8) & 0xFF); body[18] = (byte)(((width - 1) >> 16) & 0xFF);
        body[19] = (byte)((height - 1) & 0xFF); body[20] = (byte)(((height - 1) >> 8) & 0xFF); body[21] = (byte)(((height - 1) >> 16) & 0xFF);
        return Riff(body);
    }

    private static byte[] Riff(byte[] body)
    {
        var all = new byte[8 + body.Length];
        "RIFF"u8.CopyTo(all);
        BinaryPrimitives.WriteUInt32LittleEndian(all.AsSpan(4), (uint)body.Length);
        body.CopyTo(all.AsSpan(8));
        return all;
    }

    public static byte[] Svg() => Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><script>alert(1)</script></svg>");
}

public class CustomImageTests
{
    [Fact]
    public void A_real_png_is_accepted_with_its_size()
    {
        var info = CustomImage.Inspect(FakeImages.Png(64, 48), out var error);
        Assert.NotNull(info);
        Assert.Equal((".png", "image/png", 64, 48), (info.Extension, info.ContentType, info.Width, info.Height));
        Assert.Equal("", error);
    }

    [Fact]
    public void Lossless_and_extended_webp_are_accepted_with_their_sizes()
    {
        var a = CustomImage.Inspect(FakeImages.WebpLossless(100, 50), out _);
        Assert.Equal((".webp", 100, 50), (a!.Extension, a.Width, a.Height));
        var b = CustomImage.Inspect(FakeImages.WebpExtended(300, 200), out _);
        Assert.Equal((".webp", 300, 200), (b!.Extension, b.Width, b.Height));
    }

    [Fact]
    public void Svg_is_never_accepted()
    {
        Assert.Null(CustomImage.Inspect(FakeImages.Svg(), out var error));
        Assert.Contains("SVG", error);
    }

    [Theory]
    [InlineData("GIF89a-not-allowed-here-................")]
    [InlineData("<html><body>hello</body></html>------------")]
    [InlineData("MZ-an-executable-pretending-to-be-a-picture")]
    public void Other_formats_are_rejected_by_their_bytes(string content)
    {
        Assert.Null(CustomImage.Inspect(Encoding.ASCII.GetBytes(content), out var error));
        Assert.NotEqual("", error);
    }

    [Fact]
    public void Empty_truncated_and_oversized_files_are_rejected()
    {
        Assert.Null(CustomImage.Inspect([], out _));
        var png = FakeImages.Png();
        Assert.Null(CustomImage.Inspect(png.AsSpan(0, png.Length - 5), out _));     // cut off: no IEND
        Assert.Null(CustomImage.Inspect(png.AsSpan(0, 20), out _));
        var huge = new byte[CustomImage.MaxBytes + 1];
        FakeImages.Png().CopyTo(huge, 0);
        Assert.Null(CustomImage.Inspect(huge, out var error));
        Assert.Contains("10 MB", error);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    [InlineData(4097, 10)]
    [InlineData(10, 4097)]
    public void Absurd_dimensions_are_rejected(int w, int h)
    {
        Assert.Null(CustomImage.Inspect(FakeImages.Png(w, h), out var error));
        Assert.Contains("尺寸", error);
    }

    [Fact]
    public void A_webp_whose_riff_size_does_not_match_the_file_is_rejected()
    {
        var webp = FakeImages.WebpLossless();
        Assert.Null(CustomImage.Inspect(webp.AsSpan(0, webp.Length - 2), out _));
    }
}

public class CustomAssetStoreTests
{
    [Fact]
    public void Save_stores_the_file_under_assets_custom_with_a_generated_id()
    {
        using var home = new TempHome();
        var store = new CustomAssetStore(home.Path);
        var id = store.Save(FakeImages.Png(), out var info, out _);

        Assert.Matches("^custom-[0-9a-f]{12}$", id);
        Assert.Equal(".png", info!.Extension);
        Assert.True(File.Exists(Path.Combine(home.Path, "assets", "custom", id + ".png")));
        Assert.Empty(Directory.GetFiles(store.Folder, ".*.tmp"));
    }

    [Fact]
    public void Resolve_returns_the_saved_picture_with_its_content_type()
    {
        using var home = new TempHome();
        var store = new CustomAssetStore(home.Path);
        var png = store.Save(FakeImages.Png(), out _, out _)!;
        var webp = store.Save(FakeImages.WebpLossless(), out _, out _)!;

        Assert.Equal("image/png", store.Resolve(png)!.ContentType);
        Assert.Equal("image/webp", store.Resolve(webp)!.ContentType);
        Assert.Null(store.Resolve("custom-000000000000"));
    }

    [Theory]
    [InlineData("../../etc/passwd")]
    [InlineData("custom-../x")]
    [InlineData("custom-ABCDEF123456")]
    [InlineData("custom-0123456789abc")]
    [InlineData("coffee")]
    [InlineData("")]
    public void Resolve_refuses_ids_that_are_not_generated_ones(string id)
    {
        using var home = new TempHome();
        Assert.Null(new CustomAssetStore(home.Path).Resolve(id));
    }

    [Fact]
    public void A_bad_upload_writes_nothing()
    {
        using var home = new TempHome();
        var store = new CustomAssetStore(home.Path);
        Assert.Null(store.Save(FakeImages.Svg(), out var info, out var error));
        Assert.Null(info);
        Assert.NotEqual("", error);
        Assert.False(Directory.Exists(store.Folder));
    }

    [Fact]
    public void A_file_swapped_for_something_else_is_no_longer_served()
    {
        using var home = new TempHome();
        var store = new CustomAssetStore(home.Path);
        var id = store.Save(FakeImages.Png(), out _, out _)!;
        File.WriteAllBytes(Path.Combine(store.Folder, id + ".png"), FakeImages.Svg());
        Assert.Null(store.Resolve(id));
    }

    [Fact]
    public void A_symlink_in_the_folder_is_not_followed()
    {
        using var home = new TempHome();
        var store = new CustomAssetStore(home.Path);
        Directory.CreateDirectory(store.Folder);
        var outside = Path.Combine(home.Path, "outside.png");
        File.WriteAllBytes(outside, FakeImages.Png());
        File.CreateSymbolicLink(Path.Combine(store.Folder, "custom-aaaaaaaaaaaa.png"), outside);
        Assert.Null(store.Resolve("custom-aaaaaaaaaaaa"));
    }

    [Fact]
    public void A_custom_folder_that_is_a_link_serves_nothing_even_if_the_files_inside_look_plain()
    {
        using var home = new TempHome();
        var store = new CustomAssetStore(home.Path);
        var elsewhere = Path.Combine(home.Path, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllBytes(Path.Combine(elsewhere, "custom-bbbbbbbbbbbb.png"), FakeImages.Png());
        Directory.CreateDirectory(Path.GetDirectoryName(store.Folder)!);
        Directory.CreateSymbolicLink(store.Folder, elsewhere);

        Assert.Null(store.Resolve("custom-bbbbbbbbbbbb"));
    }

    [Fact]
    public void An_assets_folder_that_is_a_link_serves_nothing()
    {
        using var home = new TempHome();
        var store = new CustomAssetStore(home.Path);
        var elsewhere = Path.Combine(home.Path, "elsewhere");
        Directory.CreateDirectory(Path.Combine(elsewhere, "custom"));
        File.WriteAllBytes(Path.Combine(elsewhere, "custom", "custom-cccccccccccc.png"), FakeImages.Png());
        Directory.CreateSymbolicLink(Path.Combine(home.Path, "assets"), elsewhere);

        Assert.Null(store.Resolve("custom-cccccccccccc"));
    }

    [Fact]
    public void A_real_folder_still_serves_its_pictures()
    {
        using var home = new TempHome();
        var store = new CustomAssetStore(home.Path);
        var id = store.Save(FakeImages.Png(), out _, out _);
        Assert.NotNull(id);
        Assert.NotNull(store.Resolve(id!));
    }

    [Fact]
    public void Discard_removes_the_file()
    {
        using var home = new TempHome();
        var store = new CustomAssetStore(home.Path);
        var id = store.Save(FakeImages.Png(), out _, out _)!;
        store.Discard(id);
        Assert.Null(store.Resolve(id));
    }
}

public class StudioLayoutServiceCustomObjectTests
{
    [Fact]
    public void An_uploaded_anchor_is_saved_and_still_there_after_a_restart()
    {
        using var home = new TempHome();
        var first = new StudioLayoutService(new StudioLayoutStore(home.Path));
        var start = first.Current.Revision;
        var added = first.AddCustomObject("obj-abc", "自製咖啡機", AnchorBehavior.Coffee, "custom-aaaaaaaaaaaa", 2, 2);
        Assert.True(added.Succeeded);
        Assert.Equal(start + 1, added.Layout!.Revision);

        var second = new StudioLayoutService(new StudioLayoutStore(home.Path));
        var back = second.Current.Objects.Single(o => o.Id == "obj-abc");
        Assert.Equal((ObjectKind.InteractiveAnchor, AnchorBehavior.Coffee, "custom-aaaaaaaaaaaa", "自製咖啡機"),
            (back.Kind, back.Behavior, back.AssetId, back.Name));
        Assert.Contains(second.Current.Waypoints, w => w.Id == "anchor-obj-abc");
    }

    [Fact]
    public void Without_a_behaviour_the_upload_is_a_decoration_with_no_walking_node()
    {
        using var home = new TempHome();
        var service = new StudioLayoutService(new StudioLayoutStore(home.Path));
        var layout = service.AddCustomObject("obj-deco", "海報", AnchorBehavior.None, "custom-bbbbbbbbbbbb", 1, 2).Layout!;
        Assert.Equal(ObjectKind.Decoration, layout.Objects.Single(o => o.Id == "obj-deco").Kind);
        Assert.DoesNotContain(layout.Waypoints, w => w.Id == "anchor-obj-deco");
    }

    [Fact]
    public void A_stored_layout_from_an_older_build_gets_a_fresh_walking_graph_on_load()
    {
        using var home = new TempHome();
        var store = new StudioLayoutStore(home.Path);
        var old = DefaultStudioLayout.Create();
        store.Save(old with { Waypoints = [new Waypoint("hall-1", 3, 7, [])] });

        var service = new StudioLayoutService(new StudioLayoutStore(home.Path));
        Assert.Contains(service.Current.Waypoints, w => w.Id == "desk-editor-bear");
    }

    [Fact]
    public void Too_many_custom_objects_and_a_full_floor_are_refused_without_saving()
    {
        using var home = new TempHome();
        var service = new StudioLayoutService(new StudioLayoutStore(home.Path));
        Assert.False(service.AddCustomObject("obj-big", "太大", AnchorBehavior.Coffee, "custom-cccccccccccc", 24, 14).Succeeded);
        Assert.False(File.Exists(Path.Combine(home.Path, StudioLayoutStore.FileName)));

        var added = 0;
        for (var i = 0; i < 80; i++)
            if (service.AddCustomObject($"obj-{i}", "裝飾", AnchorBehavior.None, "custom-dddddddddddd", 1, 1).Succeeded) added++;
        Assert.Equal(StudioLayoutPlacement.MaxCustomObjects, added);
    }
}
