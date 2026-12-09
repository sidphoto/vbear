using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using VBear.Core;
using VBear.Host;

namespace VBear.Host.Tests;

public class StudioHubTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public StudioHubTests(WebApplicationFactory<Program> factory)
    {
        // Fast heartbeat so the test does not wait a full second per beat.
        _factory = factory.WithWebHostBuilder(b =>
            b.ConfigureAppConfiguration((_, cfg) =>
                cfg.AddInMemoryCollection(new Dictionary<string, string?> { ["Studio:HeartbeatIntervalMs"] = "50" })));
    }

    [Fact]
    public async Task Health_endpoint_returns_ok()
    {
        var response = await _factory.CreateClient().GetAsync("/api/health");
        response.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Requests_with_a_foreign_Host_header_are_rejected()
    {
        var client = _factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Host = "evil.example";
        var response = await client.SendAsync(request);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Client_receives_consecutive_heartbeats_over_signalr()
    {
        var server = _factory.Server;
        var received = new List<Heartbeat>();
        var gotThree = new TaskCompletionSource();

        await using var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, StudioHub.Route), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
            })
            .Build();

        connection.On<Heartbeat>(StudioHub.HeartbeatEvent, beat =>
        {
            lock (received)
            {
                received.Add(beat);
                if (received.Count >= 3) gotThree.TrySetResult();
            }
        });

        await connection.StartAsync();
        await gotThree.Task.WaitAsync(TimeSpan.FromSeconds(10));

        lock (received)
        {
            Assert.True(received.Count >= 3);
            for (var i = 1; i < received.Count; i++)
                Assert.True(received[i].Sequence > received[i - 1].Sequence);
            Assert.All(received, b => Assert.Equal(TimeSpan.Zero, b.UtcTime.Offset));
        }
    }
}
