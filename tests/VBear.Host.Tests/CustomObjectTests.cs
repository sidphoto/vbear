using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using VBear.Core;
using VBear.Core.Bears;
using VBear.Core.Studio;

namespace VBear.Host.Tests;

internal static class Pictures
{
    public static byte[] Png(int width = 16, int height = 16)
    {
        var b = new List<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13]);
        b.AddRange("IHDR"u8.ToArray());
        var dims = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(dims, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(dims.AsSpan(4), (uint)height);
        b.AddRange(dims);
        b.AddRange([8, 6, 0, 0, 0, 0, 0, 0, 0]);
        b.AddRange([0, 0, 0, 0, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82]);
        return [.. b];
    }

    public static byte[] Svg() => Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");

    /// <summary>A PNG whose header is fine but that carries <paramref name="extraBytes"/> of padding before IEND.</summary>
    public static byte[] PaddedPng(long extraBytes)
    {
        var png = Png();
        var padded = new byte[png.Length + extraBytes];
        Array.Copy(png, 0, padded, 0, png.Length - 12);
        Array.Copy(png, png.Length - 12, padded, padded.Length - 12, 12);
        return padded;
    }
}

public class CustomObjectUploadTests
{
    private static MultipartFormDataContent Form(byte[] bytes, string fileName, string? name = "自製咖啡機",
        string? behavior = "coffee", string? width = null, string? height = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", fileName);
        if (name is not null) form.Add(new StringContent(name), "name");
        if (behavior is not null) form.Add(new StringContent(behavior), "behavior");
        if (width is not null) form.Add(new StringContent(width), "widthCells");
        if (height is not null) form.Add(new StringContent(height), "heightCells");
        return form;
    }

    private static Task<HttpResponseMessage> Upload(StudioFixture host, HttpContent form, string? origin = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/studio/custom-objects") { Content = form };
        if (origin is not null) request.Headers.Add("Origin", origin);
        return host.Client.SendAsync(request);
    }

    private static string[] CustomFiles(string home)
    {
        var folder = Path.Combine(home, "assets", "custom");
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    [Fact]
    public async Task A_png_is_stored_registered_as_a_coffee_anchor_and_served_back()
    {
        using var host = new StudioFixture();
        var before = await host.GetLayout();
        var png = Pictures.Png(64, 64);

        var response = await Upload(host, Form(png, "my-coffee.png"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var layout = await StudioFixture.Read<StudioLayout>(response);
        Assert.Equal(before.Revision + 1, layout.Revision);
        var added = layout.Objects.Single(o => o.AssetId.StartsWith("custom-"));
        Assert.Equal(("自製咖啡機", ObjectKind.InteractiveAnchor, AnchorBehavior.Coffee, 2, 2),
            (added.Name, added.Kind, added.Behavior, added.WidthCells, added.HeightCells));
        Assert.Contains(layout.Waypoints, w => w.Id == $"anchor-{added.Id}");

        var picture = await host.Client.GetAsync($"/api/studio/assets/{added.AssetId}");
        Assert.Equal(HttpStatusCode.OK, picture.StatusCode);
        Assert.Equal("image/png", picture.Content.Headers.ContentType!.MediaType);
        Assert.Equal(png, await picture.Content.ReadAsByteArrayAsync());
        Assert.Single(CustomFiles(host.Home));
        Assert.StartsWith(Path.Combine(host.Home, "assets", "custom"), CustomFiles(host.Home)[0]);
    }

    [Fact]
    public async Task The_custom_object_and_its_picture_are_still_there_after_a_restart()
    {
        var home = StudioFixture.NewTemp("home");
        var assets = StudioFixture.NewTemp("assets");
        string assetId;
        using (var first = new StudioFixture(home: home, assetsRoot: assets))
        {
            var layout = await StudioFixture.Read<StudioLayout>(await Upload(first, Form(Pictures.Png(), "c.png")));
            assetId = layout.Objects.Single(o => o.AssetId.StartsWith("custom-")).AssetId;
        }

        using var second = new StudioFixture(home: home, assetsRoot: assets);
        var back = await second.GetLayout();
        Assert.Contains(back.Objects, o => o.AssetId == assetId && o.Behavior == AnchorBehavior.Coffee);
        Assert.Equal(HttpStatusCode.OK, (await second.Client.GetAsync($"/api/studio/assets/{assetId}")).StatusCode);
    }

    [Fact]
    public async Task Width_height_and_a_decoration_without_behaviour_are_respected()
    {
        using var host = new StudioFixture();
        var layout = await StudioFixture.Read<StudioLayout>(
            await Upload(host, Form(Pictures.Png(), "poster.png", name: "海報", behavior: null, width: "1", height: "3")));
        var poster = layout.Objects.Single(o => o.Name == "海報");
        Assert.Equal((ObjectKind.Decoration, 1, 3), (poster.Kind, poster.WidthCells, poster.HeightCells));
    }

    [Theory]
    [InlineData("logo.svg")]      // an SVG with an SVG name
    [InlineData("logo.png")]      // an SVG pretending to be a PNG
    [InlineData("logo.webp")]     // ... or a WebP
    public async Task Svg_is_rejected_whatever_it_is_called(string fileName)
    {
        using var host = new StudioFixture();
        var before = await host.GetLayout();

        var response = await Upload(host, Form(Pictures.Svg(), fileName));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await StudioFixture.Read<ApiError>(response)).Error));
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await host.GetLayout()));
        Assert.Empty(CustomFiles(host.Home));
    }

    [Theory]
    [InlineData("coffee.gif")]
    [InlineData("coffee.jpg")]
    [InlineData("coffee")]
    [InlineData("coffee.png.exe")]
    public async Task A_name_that_is_not_png_or_webp_is_rejected_even_if_the_bytes_are_a_png(string fileName)
    {
        using var host = new StudioFixture();
        var response = await Upload(host, Form(Pictures.Png(), fileName));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(CustomFiles(host.Home));
    }

    [Fact]
    public async Task A_png_renamed_to_webp_is_a_fake_extension_and_is_rejected()
    {
        using var host = new StudioFixture();
        var response = await Upload(host, Form(Pictures.Png(), "coffee.webp"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("副檔名", (await StudioFixture.Read<ApiError>(response)).Error);
        Assert.Empty(CustomFiles(host.Home));
    }

    [Fact]
    public async Task A_text_file_named_png_is_rejected_by_its_bytes()
    {
        using var host = new StudioFixture();
        var response = await Upload(host, Form("not a picture at all, just words"u8.ToArray(), "coffee.png"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(CustomFiles(host.Home));
    }

    [Fact]
    public async Task A_picture_over_10_MB_is_rejected_with_413_and_nothing_is_kept()
    {
        using var host = new StudioFixture();
        var before = await host.GetLayout();

        var response = await Upload(host, Form(Pictures.PaddedPng(10L * 1024 * 1024 + 1 - Pictures.Png().Length), "big.png"));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await host.GetLayout()));
        Assert.Empty(CustomFiles(host.Home));
    }

    [Fact]
    public async Task A_request_far_over_the_limit_is_rejected_with_413()
    {
        using var host = new StudioFixture();
        var response = await Upload(host, Form(Pictures.PaddedPng(13L * 1024 * 1024), "huge.png"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(CustomFiles(host.Home));
    }

    /// <summary>Sends the wrapped content with Transfer-Encoding: chunked, so the server never sees a Content-Length.</summary>
    private sealed class ChunkedContent : HttpContent
    {
        private readonly HttpContent _inner;
        public ChunkedContent(HttpContent inner)
        {
            _inner = inner;
            foreach (var h in inner.Headers)
                if (!h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) Headers.TryAddWithoutValidation(h.Key, h.Value);
        }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => _inner.CopyToAsync(stream);
        protected override bool TryComputeLength(out long length) { length = -1; return false; }
    }

    [Theory]
    [InlineData(10L * 1024 * 1024 + 1)]          // just over the picture limit
    [InlineData(13L * 1024 * 1024)]              // over picture limit plus multipart framing
    [InlineData(40L * 1024 * 1024)]              // past Kestrel's own default body limit too
    public async Task A_chunked_upload_over_10_MB_is_rejected_with_413_like_a_sized_one(long pictureBytes)
    {
        using var host = new StudioFixture();
        var before = await host.GetLayout();

        var content = new ChunkedContent(Form(Pictures.PaddedPng(pictureBytes - Pictures.Png().Length), "big.png"));
        Assert.Null(content.Headers.ContentLength);
        var response = await Upload(host, content);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await host.GetLayout()));
        Assert.Empty(CustomFiles(host.Home));
    }

    [Fact]
    public async Task A_chunked_upload_of_exactly_10_MB_is_still_accepted()
    {
        using var host = new StudioFixture();
        var content = new ChunkedContent(Form(Pictures.PaddedPng(10L * 1024 * 1024 - Pictures.Png().Length), "limit.png"));
        Assert.Equal(HttpStatusCode.Created, (await Upload(host, content)).StatusCode);
    }

    [Fact]
    public async Task A_picture_of_exactly_10_MB_is_still_accepted()
    {
        using var host = new StudioFixture();
        var response = await Upload(host, Form(Pictures.PaddedPng(10L * 1024 * 1024 - Pictures.Png().Length), "limit.png"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task A_post_from_another_website_is_refused()
    {
        using var host = new StudioFixture();
        var response = await Upload(host, Form(Pictures.Png(), "c.png"), origin: "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(CustomFiles(host.Home));

        Assert.Equal(HttpStatusCode.Created, (await Upload(host, Form(Pictures.Png(), "c.png"), origin: "http://127.0.0.1:7790")).StatusCode);
    }

    [Theory]
    [InlineData("0", "2")]
    [InlineData("9", "2")]
    [InlineData("2", "-1")]
    [InlineData("abc", "2")]
    public async Task Sizes_outside_1_to_8_cells_are_rejected(string width, string height)
    {
        using var host = new StudioFixture();
        var response = await Upload(host, Form(Pictures.Png(), "c.png", width: width, height: height));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(CustomFiles(host.Home));
    }

    [Fact]
    public async Task An_unknown_behaviour_and_a_request_without_a_file_are_rejected()
    {
        using var host = new StudioFixture();
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(host, Form(Pictures.Png(), "c.png", behavior: "teleport"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(host, new MultipartFormDataContent { { new StringContent("x"), "name" } })).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await host.Client.PostAsJsonAsync("/api/studio/custom-objects", new { name = "x" })).StatusCode);
        Assert.Empty(CustomFiles(host.Home));
    }

    [Fact]
    public async Task A_full_office_refuses_the_upload_and_leaves_no_file_behind()
    {
        using var host = new StudioFixture();
        var response = await Upload(host, Form(Pictures.Png(), "c.png", width: "8", height: "8"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);          // 8x8 still fits somewhere
        var big = await Upload(host, Form(Pictures.Png(), "c.png", width: "8", height: "8"));
        var big2 = await Upload(host, Form(Pictures.Png(), "c.png", width: "8", height: "8"));
        var big3 = await Upload(host, Form(Pictures.Png(), "c.png", width: "8", height: "8"));
        var statuses = new[] { big, big2, big3 }.Select(r => r.StatusCode).ToList();
        Assert.Contains(HttpStatusCode.Conflict, statuses);
        var kept = (await host.GetLayout()).Objects.Count(o => o.AssetId.StartsWith("custom-"));
        Assert.Equal(kept, CustomFiles(host.Home).Length);                   // every stored file belongs to an object
    }

    [Fact]
    public async Task Connected_clients_hear_about_the_new_object()
    {
        using var host = new StudioFixture();
        var got = new TaskCompletionSource<LayoutChanged>();
        await using var connection = host.Connect();
        connection.On<LayoutChanged>(StudioHub.LayoutChangedEvent, e => got.TrySetResult(e));
        await connection.StartAsync();

        await Upload(host, Form(Pictures.Png(), "c.png"));

        var changed = await got.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains(changed.Layout.Objects, o => o.AssetId.StartsWith("custom-"));
    }

    [Theory]
    [InlineData("custom-000000000000")]
    [InlineData("custom-zzzzzzzzzzzz")]
    public async Task An_unknown_custom_picture_is_404(string id)
    {
        using var host = new StudioFixture();
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"/api/studio/assets/{id}")).StatusCode);
    }
}

public class HudAndBehaviourTests
{
    private sealed class FixedSource(string id, string? value, string? source) : IHudMetricSource
    {
        public string MetricId => id;
        public HudMetric? Read() => new(id, "", value, source, null);
    }

    [Fact]
    public async Task Hud_has_three_cells_and_only_the_spend_cell_has_a_source_the_ledger()
    {
        using var host = new StudioFixture();
        var hud = await host.Client.GetFromJsonAsync<HudSnapshot>("/api/studio/hud", StudioJson.Create());
        Assert.Equal(["spendToday", "modelQuota", "kpi"], hud!.Metrics.Select(m => m.Id));
        Assert.Equal(["今日花費", "模型配額", "KPI"], hud.Metrics.Select(m => m.Label));
        // P3-d: the spend cell reads the spend stop's own ledger (nothing has run, so NT$0); quota and KPI still have no source.
        Assert.Equal(("NT$0", "本機帳本"), (hud.Metrics[0].Value, hud.Metrics[0].Source));
        Assert.Contains("上限未設定", hud.Metrics[0].Note);
        Assert.All(hud.Metrics.Skip(1), m => { Assert.Null(m.Value); Assert.Null(m.Source); });
    }

    [Fact]
    public async Task A_cell_shows_a_value_only_when_its_source_also_says_where_it_came_from()
    {
        using var host = new StudioFixture(services: s =>
        {
            s.AddSingleton<IHudMetricSource>(new FixedSource("kpi", "3/5", "kpi.csv"));
            s.AddSingleton<IHudMetricSource>(new FixedSource("modelQuota", "80%", null));      // no source -> unknown
        });
        var hud = await host.Client.GetFromJsonAsync<HudSnapshot>("/api/studio/hud", StudioJson.Create());
        Assert.Equal(("3/5", "kpi.csv"), (hud!.Metrics[2].Value, hud.Metrics[2].Source));
        Assert.Null(hud.Metrics[1].Value);
        Assert.Null(hud.Metrics[1].Source);
    }

    /// <summary>Polls up to 5 seconds for something the server does asynchronously; the caller asserts afterwards.</summary>
    private static async Task WaitUntil(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < until) await Task.Delay(25);
    }

    [Fact]
    public async Task Reporting_visibility_over_the_hub_is_tracked_and_forgotten_on_disconnect()
    {
        using var host = new StudioFixture();
        var visibility = host.Services.GetRequiredService<ClientVisibility>();
        await using (var connection = host.Connect())
        {
            await connection.StartAsync();
            // StartAsync returns once the handshake is done; the hub's OnConnectedAsync can still be running on the server.
            await WaitUntil(() => visibility.ConnectedCount == 1);
            Assert.Equal(1, visibility.ConnectedCount);
            Assert.True(visibility.AnyVisible);                  // visible until the page says otherwise

            await connection.InvokeAsync("ReportVisibility", false);
            Assert.False(visibility.AnyVisible);
            Assert.Equal(1, visibility.ConnectedCount);

            await connection.InvokeAsync("ReportVisibility", true);
            Assert.True(visibility.AnyVisible);
        }
        // The server notices the disconnect asynchronously; under a loaded machine a fixed 300 ms is not always enough.
        await WaitUntil(() => visibility.ConnectedCount == 0);
        Assert.Equal(0, visibility.ConnectedCount);
        Assert.False(visibility.AnyVisible);
    }

    [Fact]
    public async Task One_visible_window_is_enough_to_keep_the_fast_tick()
    {
        var visibility = new ClientVisibility();
        visibility.Set("a", false);
        visibility.Set("b", true);
        Assert.True(visibility.AnyVisible);
        visibility.Set("b", false);
        Assert.False(visibility.AnyVisible);
        visibility.Remove("a");
        Assert.Equal(1, visibility.ConnectedCount);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_change_of_visibility_wakes_the_waiting_service()
    {
        var visibility = new ClientVisibility();
        visibility.Set("a", false);
        var waiting = visibility.WaitForChangeAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.False(waiting.IsCompleted);
        visibility.Set("a", true);
        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void The_service_ticks_slowly_when_nobody_is_looking()
    {
        var options = new StudioOptions { VisibleTickMs = 1000, HiddenTickMs = 10000 };
        Assert.Equal(TimeSpan.FromSeconds(1), BearBehaviorService.NextDelay(true, options));
        Assert.Equal(TimeSpan.FromSeconds(10), BearBehaviorService.NextDelay(false, options));
    }

    [Fact]
    public async Task An_idle_bear_really_walks_to_the_new_anchor_over_the_wire()
    {
        using var host = new StudioFixture(settings: new Dictionary<string, string?>
        {
            ["Studio:WanderEnabled"] = "true",
            ["Studio:IdleWanderSeconds"] = "0.3",
            ["Studio:AnchorDwellSeconds"] = "0.3",
            ["Studio:VisibleTickMs"] = "50",
        });
        var walking = new TaskCompletionSource<BearStateChanged>();
        await using var connection = host.Connect();
        connection.On<BearStateChanged>(StudioHub.BearStateChangedEvent, c =>
        {
            if (c.State == BearState.WalkingToAnchor && c.BearId == "editor-bear") walking.TrySetResult(c);
        });
        await connection.StartAsync();

        var change = await walking.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var layout = await host.GetLayout();
        Assert.Equal("desk-editor-bear", change.Path![0]);
        Assert.Equal($"anchor-{change.AnchorId}", change.Path[^1]);
        Assert.All(change.Path, id => Assert.Contains(layout.Waypoints, w => w.Id == id));
    }
}
