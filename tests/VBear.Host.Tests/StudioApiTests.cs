using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VBear.Core;
using VBear.Core.Bears;
using VBear.Core.Studio;

namespace VBear.Host.Tests;

/// <summary>A Host on a temp VBEAR2_HOME and a temp copy of assets/studio (manifest + placeholders only).</summary>
public sealed class StudioFixture : IDisposable
{
    private static readonly JsonSerializerOptions Json = StudioJson.Create();
    private readonly WebApplicationFactory<Program> _factory;

    public string Home { get; }
    public string AssetsRoot { get; }

    public StudioFixture(string environment = "Development", string? home = null, string? assetsRoot = null,
        IDictionary<string, string?>? settings = null, Action<IServiceCollection>? services = null)
    {
        Home = home ?? NewTemp("home");
        AssetsRoot = assetsRoot ?? CopyAssets();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            b.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["VBEAR2_HOME"] = Home,
                ["Studio:AssetsRoot"] = AssetsRoot,
                ["Studio:HeartbeatIntervalMs"] = "60000",
                ["Studio:WanderEnabled"] = "false",      // tests that need the wandering switch it on themselves
                // Never look at (or start) the real Editkin from a test.
                ["Studio:Editkin:AppPath"] = Path.Combine(Home, "no-such-editkin.app"),
                // Never run the local ffmpeg from a test unless the test asks (the cover is then the placeholder, whatever this machine has).
                ["Studio:Cover:Enabled"] = "false",
            }.Concat(settings ?? new Dictionary<string, string?>()).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value)));
            if (services is not null) b.ConfigureServices(services);
        });
        Client = _factory.CreateClient();
    }

    public HttpClient Client { get; }
    public TestServer Server => _factory.Server;
    public IServiceProvider Services => _factory.Services;

    public HubConnection Connect()
    {
        var server = _factory.Server;
        return new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, StudioHub.Route), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions = StudioJson.Create())
            .Build();
    }

    public Task<HttpResponseMessage> Put(string objectId, object body) =>
        Client.PutAsync($"/api/studio/objects/{objectId}/position",
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));

    public Task<HttpResponseMessage> DevState(string bearId, string state) =>
        Client.PostAsJsonAsync($"/api/dev/bears/{bearId}/state", new { state });

    public async Task<StudioLayout> GetLayout() =>
        (await Client.GetFromJsonAsync<StudioLayout>("/api/studio/layout", Json))!;

    public static async Task<T> Read<T>(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<T>(Json))!;

    public void Dispose()
    {
        Client.Dispose();
        _factory.Dispose();
    }

    private static readonly System.Collections.Concurrent.ConcurrentBag<string> Created = [];

    static StudioFixture() =>
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            foreach (var dir in Created)
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        };

    /// <summary>A fresh temp folder, removed when the test process exits.</summary>
    public static string NewTemp(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), $"vbear2-{name}-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        Created.Add(path);
        return path;
    }

    private static string CopyAssets()
    {
        string? source = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null && source is null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "assets", "studio");
            if (File.Exists(Path.Combine(candidate, "manifest.json"))) source = candidate;
        }
        Assert.NotNull(source);
        var target = NewTemp("assets");
        File.Copy(Path.Combine(source!, "manifest.json"), Path.Combine(target, "manifest.json"));
        Directory.CreateDirectory(Path.Combine(target, "placeholder"));
        foreach (var f in Directory.GetFiles(Path.Combine(source!, "placeholder")))
            File.Copy(f, Path.Combine(target, "placeholder", Path.GetFileName(f)));
        Directory.CreateDirectory(Path.Combine(target, "builtin", "keyed"));
        return target;
    }
}

public class StudioLayoutApiTests
{
    [Fact]
    public async Task Get_layout_returns_the_default_office_when_nothing_was_saved()
    {
        using var host = new StudioFixture();
        var layout = await host.GetLayout();
        Assert.Equal((24, 14), (layout.Columns, layout.Rows));
        Assert.Equal(8, layout.Objects.Count);
        Assert.False(File.Exists(Path.Combine(host.Home, "studio-layout.json")));
    }

    [Fact]
    public async Task Put_position_moves_the_object_bumps_the_revision_and_saves_the_file()
    {
        using var host = new StudioFixture();
        var before = await host.GetLayout();

        var response = await host.Put("coffee-1", new { gridX = 16, gridY = 10 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = await StudioFixture.Read<StudioLayout>(response);
        Assert.Equal(before.Revision + 1, after.Revision);
        var coffee = after.Objects.Single(o => o.Id == "coffee-1");
        Assert.Equal((16, 10), (coffee.GridX, coffee.GridY));
        Assert.True(File.Exists(Path.Combine(host.Home, "studio-layout.json")));
        Assert.Equal(after.Objects, (await host.GetLayout()).Objects);
    }

    [Fact]
    public async Task Put_position_outside_the_grid_is_400_with_a_zh_message_and_changes_nothing()
    {
        using var host = new StudioFixture();
        var before = await host.GetLayout();

        var response = await host.Put("sofa-1", new { gridX = 22, gridY = 0 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await StudioFixture.Read<ApiError>(response);
        Assert.Contains("超出", error.Error);
        var after = await host.GetLayout();
        Assert.Equal(before.Revision, after.Revision);
        Assert.Equal(before.Objects, after.Objects);
        Assert.False(File.Exists(Path.Combine(host.Home, "studio-layout.json")));
    }

    [Theory]
    [InlineData("{\"gridX\": 3}")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("not json")]
    [InlineData("{\"gridX\": \"a\", \"gridY\": 2}")]
    public async Task Put_position_with_a_bad_body_is_400(string body)
    {
        using var host = new StudioFixture();
        var response = await host.Client.PutAsync("/api/studio/objects/coffee-1/position",
            new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Put_position_for_an_unknown_object_is_404()
    {
        using var host = new StudioFixture();
        var response = await host.Put("ghost", new { gridX = 1, gridY = 1 });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("ghost", (await StudioFixture.Read<ApiError>(response)).Error);
    }

    [Fact]
    public async Task A_moved_object_is_still_there_after_the_Host_is_rebuilt()
    {
        var home = StudioFixture.NewTemp("restart");
        using (var first = new StudioFixture(home: home))
            Assert.Equal(HttpStatusCode.OK, (await first.Put("plant-1", new { gridX = 4, gridY = 11 })).StatusCode);

        using var second = new StudioFixture(home: home);
        var plant = (await second.GetLayout()).Objects.Single(o => o.Id == "plant-1");
        Assert.Equal((4, 11), (plant.GridX, plant.GridY));
    }

    [Fact]
    public async Task A_corrupt_layout_file_is_kept_and_the_default_is_served()
    {
        var home = StudioFixture.NewTemp("corrupt");
        File.WriteAllText(Path.Combine(home, "studio-layout.json"), "{ broken");
        using var host = new StudioFixture(home: home);

        var layout = await host.GetLayout();

        Assert.Equal(8, layout.Objects.Count);
        var kept = Assert.Single(Directory.GetFiles(home, "studio-layout.json.corrupt-*"));
        Assert.Equal("{ broken", File.ReadAllText(kept));
    }
}

public class StudioBearsAndAssetsApiTests
{
    [Fact]
    public async Task Get_bears_lists_the_four_bears_all_idle_with_their_asset_ids()
    {
        using var host = new StudioFixture();
        var bears = (await host.Client.GetFromJsonAsync<List<BearSummary>>("/api/studio/bears", StudioJson.Create()))!;
        Assert.Equal(["剪輯熊", "圖文熊", "發布熊", "客服熊"], bears.Select(b => b.Name));
        Assert.All(bears, b => Assert.Equal(BearState.Idle, b.State));
        Assert.Equal(["B01", "B03", "B05", "B07"], bears.Select(b => b.SittingAssetId));
        Assert.Equal(["B02", "B04", "B06", "B08"], bears.Select(b => b.StandingAssetId));
    }

    [Fact]
    public async Task Bears_json_uses_camelCase_string_states()
    {
        using var host = new StudioFixture();
        var raw = await host.Client.GetStringAsync("/api/studio/bears");
        Assert.Contains("\"state\":\"idle\"", raw);
        Assert.Contains("\"sittingAssetId\":\"B01\"", raw);
    }

    [Fact]
    public async Task Asset_endpoint_serves_the_placeholder_svg_with_hardening_headers()
    {
        using var host = new StudioFixture();
        var response = await host.Client.GetAsync("/api/studio/assets/B01");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/svg+xml", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("nosniff", response.Headers.GetValues("X-Content-Type-Options"));
        Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("<svg", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Keyed_png_replaces_the_placeholder_without_a_restart()
    {
        using var host = new StudioFixture();
        Assert.Equal("image/svg+xml", (await host.Client.GetAsync("/api/studio/assets/B03")).Content.Headers.ContentType!.MediaType);

        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        File.WriteAllBytes(Path.Combine(host.AssetsRoot, "builtin", "keyed", "B03.png"), png);

        var response = await host.Client.GetAsync("/api/studio/assets/B03");
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(png, await response.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("/api/studio/assets/nope")]
    [InlineData("/api/studio/assets/manifest.json")]
    [InlineData("/api/studio/assets/..%2fmanifest.json")]
    [InlineData("/api/studio/assets/..%2f..%2f..%2f..%2fetc%2fhosts")]
    [InlineData("/api/studio/assets/%2e%2e%2fmanifest")]
    [InlineData("/api/studio/assets/B01/../../manifest.json")]
    [InlineData("/api/studio/assets/..%5cmanifest.json")]
    public async Task Asset_endpoint_refuses_unregistered_ids_and_path_traversal(string url)
    {
        using var host = new StudioFixture();
        var response = await host.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("schemaVersion", body);
        Assert.DoesNotContain("localhost", body);
    }
}

public class StudioDevEndpointTests
{
    [Fact]
    public async Task Dev_endpoint_switches_state_in_Development()
    {
        using var host = new StudioFixture("Development");
        var response = await host.DevState("editor-bear", "working");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var change = await StudioFixture.Read<BearStateChanged>(response);
        Assert.Equal((BearState.Working, BearState.Idle), (change.State, change.FromState));

        var bears = (await host.Client.GetFromJsonAsync<List<BearSummary>>("/api/studio/bears", StudioJson.Create()))!;
        Assert.Equal(BearState.Working, bears.Single(b => b.Id == "editor-bear").State);
    }

    [Fact]
    public async Task Dev_endpoint_rejects_illegal_moves_unknown_states_and_unknown_bears()
    {
        using var host = new StudioFixture("Development");
        var illegal = await host.DevState("editor-bear", "waitingReview");
        Assert.Equal(HttpStatusCode.Conflict, illegal.StatusCode);
        Assert.Contains("目前可以去", (await StudioFixture.Read<ApiError>(illegal)).Error);

        Assert.Equal(HttpStatusCode.BadRequest, (await host.DevState("editor-bear", "flying")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.DevState("editor-bear", "42")).StatusCode);
        // A numeric string must not be accepted as an enum value, even a defined one such as "0" or "1".
        Assert.Equal(HttpStatusCode.BadRequest, (await host.DevState("editor-bear", "0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.DevState("editor-bear", "1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.DevState("editor-bear", " 1 ")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.DevState("nobody-bear", "working")).StatusCode);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Dev_endpoint_is_404_outside_Development(string environment)
    {
        using var host = new StudioFixture(environment);
        var response = await host.DevState("editor-bear", "working");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var bears = (await host.Client.GetFromJsonAsync<List<BearSummary>>("/api/studio/bears", StudioJson.Create()))!;
        Assert.All(bears, b => Assert.Equal(BearState.Idle, b.State));
    }
}

public class StudioSignalRTests
{
    [Fact]
    public async Task New_client_receives_one_BearStateChanged_per_bear_all_idle_with_no_from_state()
    {
        using var host = new StudioFixture();
        var received = new List<BearStateChanged>();
        var four = new TaskCompletionSource();
        await using var connection = host.Connect();
        connection.On<BearStateChanged>(StudioHub.BearStateChangedEvent, c =>
        {
            lock (received) { received.Add(c); if (received.Count == 4) four.TrySetResult(); }
        });

        await connection.StartAsync();
        await four.Task.WaitAsync(TimeSpan.FromSeconds(10));

        lock (received)
        {
            Assert.Equal(["editor-bear", "design-bear", "publish-bear", "support-bear"], received.Select(r => r.BearId));
            Assert.All(received, r => { Assert.Equal(BearState.Idle, r.State); Assert.Null(r.FromState); });
        }
    }

    [Fact]
    public async Task Client_receives_BearStateChanged_with_from_state_when_a_bear_changes()
    {
        using var host = new StudioFixture();
        var changes = new List<BearStateChanged>();
        var got = new TaskCompletionSource<BearStateChanged>();
        await using var connection = host.Connect();
        connection.On<BearStateChanged>(StudioHub.BearStateChangedEvent, c =>
        {
            if (c.FromState is not null) got.TrySetResult(c);
        });
        await connection.StartAsync();

        await host.DevState("design-bear", "working");

        var change = await got.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("design-bear", change.BearId);
        Assert.Equal(BearState.Working, change.State);
        Assert.Equal(BearState.Idle, change.FromState);
        Assert.Equal(TimeSpan.Zero, change.UtcTime.Offset);
    }

    [Fact]
    public async Task Walking_state_carries_anchor_and_path_over_the_wire()
    {
        using var host = new StudioFixture();
        var got = new TaskCompletionSource<BearStateChanged>();
        await using var connection = host.Connect();
        connection.On<BearStateChanged>(StudioHub.BearStateChangedEvent, c =>
        {
            if (c.State == BearState.WalkingToAnchor) got.TrySetResult(c);
        });
        await connection.StartAsync();

        var post = await host.Client.PostAsJsonAsync("/api/dev/bears/publish-bear/state",
            new { state = "walkingToAnchor", anchorId = "coffee-1", path = new[] { "desk-publish-bear", "hall-3", "hall-2" } });
        Assert.Equal(HttpStatusCode.OK, post.StatusCode);

        var change = await got.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("coffee-1", change.AnchorId);
        Assert.Equal(["desk-publish-bear", "hall-3", "hall-2"], change.Path);
    }

    [Fact]
    public async Task Client_receives_LayoutChanged_with_the_new_revision_after_a_move()
    {
        using var host = new StudioFixture();
        var got = new TaskCompletionSource<LayoutChanged>();
        await using var connection = host.Connect();
        connection.On<LayoutChanged>(StudioHub.LayoutChangedEvent, e => got.TrySetResult(e));
        await connection.StartAsync();
        var before = await host.GetLayout();

        Assert.Equal(HttpStatusCode.OK, (await host.Put("charger-1", new { gridX = 7, gridY = 11 })).StatusCode);

        var evt = await got.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(before.Revision + 1, evt.Revision);
        Assert.Equal(evt.Revision, evt.Layout.Revision);
        var charger = evt.Layout.Objects.Single(o => o.Id == "charger-1");
        Assert.Equal((7, 11), (charger.GridX, charger.GridY));
    }

    [Fact]
    public async Task A_rejected_move_sends_no_LayoutChanged()
    {
        using var host = new StudioFixture();
        var any = new TaskCompletionSource<LayoutChanged>();
        await using var connection = host.Connect();
        connection.On<LayoutChanged>(StudioHub.LayoutChangedEvent, e => any.TrySetResult(e));
        await connection.StartAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await host.Put("charger-1", new { gridX = 99, gridY = 0 })).StatusCode);
        await Task.Delay(300);
        Assert.False(any.Task.IsCompleted);
    }
}
