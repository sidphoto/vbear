using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using VBear.Mcp;

namespace VBear.Host.Tests;

public class EditkinEndpointTests
{
    private sealed class FakePreflight(EditkinPreflightResult result) : IEditkinPreflight
    {
        public int Calls;
        public Task<EditkinPreflightResult> CheckAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(result);
        }
    }

    private static EditkinPreflightResult Result(EditkinStatus status, string reason, string? version = "0.30.0",
        IReadOnlyList<string>? missing = null, int? tools = null) =>
        new(status, version, missing ?? [], tools, reason, DateTimeOffset.UtcNow);

    private static StudioFixture With(FakePreflight fake) =>
        new(services: s =>
        {
            s.AddSingleton<IEditkinPreflight>(fake);
            s.AddSingleton(sp => new EditkinStatusCache(fake));
        });

    [Theory]
    [InlineData(EditkinStatus.Ready, "ready")]
    [InlineData(EditkinStatus.Outdated, "outdated")]
    [InlineData(EditkinStatus.NotInstalled, "notInstalled")]
    [InlineData(EditkinStatus.Unknown, "unknown")]
    public async Task Endpoint_returns_each_of_the_four_results(EditkinStatus status, string wire)
    {
        var fake = new FakePreflight(Result(status, "一句話原因", missing: status == EditkinStatus.Outdated ? ["render"] : null));
        using var fx = With(fake);

        var response = await fx.Client.GetAsync("/api/integrations/editkin");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(wire, doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("一句話原因", doc.RootElement.GetProperty("reason").GetString());
        Assert.Equal(status == EditkinStatus.Outdated ? 1 : 0, doc.RootElement.GetProperty("missingTools").GetArrayLength());
    }

    [Fact]
    public async Task Answer_is_cached_between_calls_and_refresh_is_accepted()
    {
        var fake = new FakePreflight(Result(EditkinStatus.Ready, "ok", tools: 11));
        using var fx = With(fake);

        await fx.Client.GetAsync("/api/integrations/editkin");
        await fx.Client.GetAsync("/api/integrations/editkin");
        Assert.Equal(1, fake.Calls);

        // Refresh inside the 2 s dedupe window of the cache returns the fresh result without a second probe.
        var refreshed = await fx.Client.GetAsync("/api/integrations/editkin?refresh=1");
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
    }

    [Fact]
    public async Task A_page_from_another_origin_is_refused()
    {
        var fake = new FakePreflight(Result(EditkinStatus.Ready, "ok"));
        using var fx = With(fake);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/integrations/editkin");
        request.Headers.Add("Origin", "https://evil.example");

        var response = await fx.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public async Task Loopback_origin_is_accepted()
    {
        var fake = new FakePreflight(Result(EditkinStatus.Ready, "ok"));
        using var fx = With(fake);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/integrations/editkin");
        request.Headers.Add("Origin", "http://127.0.0.1:5248");

        Assert.Equal(HttpStatusCode.OK, (await fx.Client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task With_no_Editkin_on_this_machine_the_default_wiring_says_not_installed()
    {
        // Fixture points Studio:Editkin:AppPath at a path that does not exist; nothing is started.
        using var fx = new StudioFixture();

        using var doc = JsonDocument.Parse(await fx.Client.GetStringAsync("/api/integrations/editkin"));

        Assert.Equal("notInstalled", doc.RootElement.GetProperty("status").GetString());
    }
}
