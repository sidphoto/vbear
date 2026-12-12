using System.Text.Json;
using VBear.Mcp;

namespace VBear.Mcp.Tests;

/// <summary>Contract tests for the stdio client, against a fake server that can be told to misbehave.</summary>
public class StdioMcpClientTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    [Fact]
    public async Task Normal_server_handshake_list_and_call()
    {
        await using var client = new StdioMcpClient(FakeServer.Endpoint("normal"), FakeServer.Fast());
        var info = await client.InitializeAsync();
        Assert.Equal("fake-editkin", info.Name);
        Assert.Equal("9.9.9", info.Version);
        Assert.Equal("2025-06-18", info.ProtocolVersion);

        var tools = await client.ListToolsAsync();
        Assert.Equal(["make_video", "render", "job"], tools.Select(t => t.Name));
        Assert.All(tools, t => Assert.Equal(JsonValueKind.Object, t.InputSchema!.Value.ValueKind));

        var result = await client.CallToolAsync("render", Json("""{"out":"a.mp4"}"""));
        Assert.False(result.IsError);
        Assert.Equal("""render:{"out":"a.mp4"}""", result.Text);
    }

    [Fact]
    public async Task Dispose_leaves_no_process_behind()
    {
        var client = new StdioMcpClient(FakeServer.Endpoint("normal"), FakeServer.Fast());
        await client.InitializeAsync();
        var pid = client.ProcessId!.Value;
        Assert.True(FakeServer.IsAlive(pid));

        await client.DisposeAsync();
        Assert.False(FakeServer.IsAlive(pid));
        await client.DisposeAsync();                              // second dispose is harmless
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.ListToolsAsync());
    }

    [Fact]
    public async Task Tool_list_is_followed_across_pages()
    {
        await using var client = new StdioMcpClient(FakeServer.Endpoint("paginate", "a,b,c,d"), FakeServer.Fast());
        await client.InitializeAsync();
        Assert.Equal(["a", "b", "c", "d"], (await client.ListToolsAsync()).Select(t => t.Name));
    }

    [Fact]
    public async Task Server_requests_are_answered_and_banner_lines_are_ignored()
    {
        await using var ping = new StdioMcpClient(FakeServer.Endpoint("ping-first"), FakeServer.Fast());
        await ping.InitializeAsync();
        Assert.Equal(3, (await ping.ListToolsAsync()).Count);

        await using var noisy = new StdioMcpClient(FakeServer.Endpoint("garbage"), FakeServer.Fast());
        await noisy.InitializeAsync();
        Assert.Equal(3, (await noisy.ListToolsAsync()).Count);
    }

    [Fact]
    public async Task Tool_level_error_is_a_result_and_protocol_error_is_an_exception()
    {
        await using var failing = new StdioMcpClient(FakeServer.Endpoint("tool-error"), FakeServer.Fast());
        await failing.InitializeAsync();
        Assert.True((await failing.CallToolAsync("job")).IsError);

        await using var normal = new StdioMcpClient(FakeServer.Endpoint("normal"), FakeServer.Fast());
        await normal.InitializeAsync();
        var ex = await Assert.ThrowsAsync<McpProtocolException>(() => normal.CallToolAsync("nope"));
        Assert.Equal(-32602, ex.Code);
    }

    [Fact]
    public async Task Hung_server_times_out_and_is_killed_with_its_children()
    {
        var pidFile = Path.Combine(Path.GetTempPath(), "vbear-fake-child-" + Guid.NewGuid().ToString("N"));
        try
        {
            var client = new StdioMcpClient(FakeServer.Endpoint("hang-list", childPidFile: pidFile), FakeServer.Fast(0.6));
            await client.InitializeAsync();
            var pid = client.ProcessId!.Value;
            var started = DateTime.UtcNow;

            var ex = await Assert.ThrowsAsync<McpTimeoutException>(() => client.ListToolsAsync());
            Assert.Equal("tools/list", ex.Method);
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(4), "timeout must fire near RequestTimeout");

            await client.DisposeAsync();
            Assert.True(await FakeServer.DiesWithin(pid, TimeSpan.FromSeconds(3)), "server process is still running");
            var grandchild = int.Parse(File.ReadAllText(pidFile));
            Assert.True(await FakeServer.DiesWithin(grandchild, TimeSpan.FromSeconds(3)), "the server's helper process is still running");
        }
        finally
        {
            if (File.Exists(pidFile))
            {
                // Belt and braces for a failed assertion: never leave a sleeper behind.
                if (int.TryParse(File.ReadAllText(pidFile), out var pid) && FakeServer.IsAlive(pid))
                    try { System.Diagnostics.Process.GetProcessById(pid).Kill(); } catch (Exception) { }
                File.Delete(pidFile);
            }
        }
    }

    [Fact]
    public async Task Server_that_never_answers_initialize_times_out()
    {
        var client = new StdioMcpClient(FakeServer.Endpoint("hang-init"), FakeServer.Fast(0.5));
        var ex = await Assert.ThrowsAsync<McpTimeoutException>(() => client.InitializeAsync());
        Assert.Equal("initialize", ex.Method);
        var pid = client.ProcessId!.Value;
        await client.DisposeAsync();
        Assert.False(FakeServer.IsAlive(pid));
    }

    [Fact]
    public async Task Crash_during_a_request_reports_exit_code_and_stderr()
    {
        await using var client = new StdioMcpClient(FakeServer.Endpoint("crash-list"), FakeServer.Fast());
        await client.InitializeAsync();
        var ex = await Assert.ThrowsAsync<McpServerExitedException>(() => client.ListToolsAsync());
        Assert.Equal(7, ex.ExitCode);
        Assert.Contains("boom", ex.StderrTail);
    }

    [Fact]
    public async Task Server_that_exits_at_once_fails_initialize_without_waiting_for_the_timeout()
    {
        await using var client = new StdioMcpClient(FakeServer.Endpoint("exit-silent"), FakeServer.Fast(8));
        var started = DateTime.UtcNow;
        var ex = await Assert.ThrowsAsync<McpServerExitedException>(() => client.InitializeAsync());
        Assert.Equal(9, ex.ExitCode);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(6));
    }

    [Fact]
    public async Task Missing_command_is_a_start_error()
    {
        await using var client = new StdioMcpClient(new McpEndpoint("x", "/no/such/command", []), FakeServer.Fast());
        await Assert.ThrowsAsync<McpStartException>(() => client.InitializeAsync());
    }

    [Fact]
    public async Task Caller_cancellation_is_not_reported_as_a_timeout()
    {
        await using var client = new StdioMcpClient(FakeServer.Endpoint("hang-list"), FakeServer.Fast(30));
        await client.InitializeAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ListToolsAsync(cts.Token));
    }

    [Fact]
    public async Task Calls_before_initialize_are_refused()
    {
        await using var client = new StdioMcpClient(FakeServer.Endpoint("normal"), FakeServer.Fast());
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ListToolsAsync());
    }

    [Fact]
    public async Task Child_gets_a_clean_environment_plus_what_the_endpoint_asks_for()
    {
        Environment.SetEnvironmentVariable("VBEAR_TEST_SECRET", "do-not-leak");
        try
        {
            var env = new Dictionary<string, string> { ["FAKE_FLAG"] = "on" };
            await using var client = new StdioMcpClient(FakeServer.Endpoint("normal", env: env), FakeServer.Fast());
            await client.InitializeAsync();

            Assert.Equal("<unset>", (await client.CallToolAsync("env", Json("""{"name":"VBEAR_TEST_SECRET"}"""))).Text);
            Assert.Equal("on", (await client.CallToolAsync("env", Json("""{"name":"FAKE_FLAG"}"""))).Text);
            Assert.NotEqual("<unset>", (await client.CallToolAsync("env", Json("""{"name":"PATH"}"""))).Text);
        }
        finally
        {
            Environment.SetEnvironmentVariable("VBEAR_TEST_SECRET", null);
        }
    }

    [Fact]
    public void Endpoint_must_be_valid()
    {
        Assert.Throws<ArgumentException>(() => new StdioMcpClient(new McpEndpoint("", "x", [])));
    }
}
