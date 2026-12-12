using VBear.Mcp;

namespace VBear.Mcp.Tests;

/// <summary>
/// The four answers of the preflight, driven by the real stdio client against the fake server:
/// normal, a missing tool, a hang, and a crash; plus every way of not being able to find out.
/// </summary>
public class EditkinPreflightTests
{
    private sealed class FakeLocator(EditkinLocateResult result) : IEditkinLocator
    {
        public EditkinLocateResult Locate() => result;
    }

    private sealed class ThrowingLocator : IEditkinLocator
    {
        public EditkinLocateResult Locate() => throw new IOException("disk on fire");
    }

    private static EditkinInstall Install(bool stateReady = true, string? node = "/fake/node", string? launcher = "/fake/launcher.mjs") =>
        new("/Applications/Editkin.app", "studio.hao.editkin", "0.30.0", node, launcher, [], "EDITKIN_AGENT_STATE_ROOT",
            "/fake/state/agent-runtime-v3", stateReady);

    private static FakeLocator Found(EditkinInstall? install = null) =>
        new(new(EditkinLocateStatus.Found, install ?? Install(), "found"));

    private sealed class Probe(string mode, string? tools = null, double timeoutSeconds = 5)
    {
        public McpEndpoint? SeenEndpoint;
        public StdioMcpClient? Client;
        public int FactoryCalls;

        public Func<McpEndpoint, McpClientOptions, IMcpClient> Factory => (endpoint, options) =>
        {
            FactoryCalls++;
            SeenEndpoint = endpoint;
            options.ShutdownGrace = TimeSpan.FromMilliseconds(300);
            return Client = new StdioMcpClient(FakeServer.Endpoint(mode, tools), options);
        };

        public EditkinPreflight Preflight(IEditkinLocator locator, string[]? required = null, string? scratch = null) =>
            new(locator, Factory, new EditkinPreflightOptions
            {
                ProbeTimeout = TimeSpan.FromSeconds(timeoutSeconds),
                RequiredTools = required ?? ["make_video", "render", "job"],
                ScratchRoot = scratch,
            });
    }

    [Fact]
    public async Task Ready_when_every_required_tool_is_listed()
    {
        var probe = new Probe("normal");
        var result = await probe.Preflight(Found()).CheckAsync();

        Assert.Equal(EditkinStatus.Ready, result.Status);
        Assert.Equal("0.30.0", result.Version);
        Assert.Empty(result.MissingTools);
        Assert.Equal(3, result.ToolCount);
        Assert.False(FakeServer.IsAlive(probe.Client!.ProcessId!.Value));
    }

    [Fact]
    public async Task Outdated_lists_exactly_the_missing_tools()
    {
        var probe = new Probe("normal", "make_video");
        var result = await probe.Preflight(Found()).CheckAsync();

        Assert.Equal(EditkinStatus.Outdated, result.Status);
        Assert.Equal(["render", "job"], result.MissingTools);
        Assert.Equal(1, result.ToolCount);
        Assert.Equal("0.30.0", result.Version);
        Assert.False(FakeServer.IsAlive(probe.Client!.ProcessId!.Value));
    }

    [Fact]
    public async Task Hang_is_unknown_not_a_guess()
    {
        var probe = new Probe("hang-list", timeoutSeconds: 0.6);
        var result = await probe.Preflight(Found()).CheckAsync();

        Assert.Equal(EditkinStatus.Unknown, result.Status);
        Assert.Empty(result.MissingTools);
        Assert.Null(result.ToolCount);
        Assert.Contains("沒有回應", result.Reason);
        Assert.False(FakeServer.IsAlive(probe.Client!.ProcessId!.Value));
    }

    [Fact]
    public async Task Crash_is_unknown_and_says_the_exit_code_only()
    {
        var probe = new Probe("crash-list");
        var result = await probe.Preflight(Found()).CheckAsync();

        Assert.Equal(EditkinStatus.Unknown, result.Status);
        Assert.Contains("結束碼 7", result.Reason);
        Assert.DoesNotContain("boom", result.Reason);            // server stderr never reaches the UI text
        Assert.False(FakeServer.IsAlive(probe.Client!.ProcessId!.Value));
    }

    [Fact]
    public async Task Server_that_cannot_start_is_unknown()
    {
        var result = await new EditkinPreflight(Found(),
            (_, o) => new StdioMcpClient(new McpEndpoint("x", "/no/such/command", []), o)).CheckAsync();
        Assert.Equal(EditkinStatus.Unknown, result.Status);
    }

    [Fact]
    public async Task Not_installed()
    {
        var probe = new Probe("normal");
        var locator = new FakeLocator(new(EditkinLocateStatus.NotInstalled, null, "這台電腦上找不到 Editkin。"));
        var result = await probe.Preflight(locator).CheckAsync();

        Assert.Equal(EditkinStatus.NotInstalled, result.Status);
        Assert.Null(result.Version);
        Assert.Equal(0, probe.FactoryCalls);
    }

    [Fact]
    public async Task Unreadable_install_and_locator_errors_are_unknown()
    {
        var probe = new Probe("normal");
        var unreadable = new FakeLocator(new(EditkinLocateStatus.Unreadable, null, "plutil 讀不懂 Editkin 的 Info.plist。"));
        Assert.Equal(EditkinStatus.Unknown, (await probe.Preflight(unreadable).CheckAsync()).Status);
        Assert.Equal(EditkinStatus.Unknown, (await probe.Preflight(new ThrowingLocator()).CheckAsync()).Status);
        Assert.Equal(0, probe.FactoryCalls);
    }

    [Fact]
    public async Task Installed_but_agent_not_set_up_is_unknown_with_the_version_and_starts_nothing()
    {
        var probe = new Probe("normal");
        var result = await probe.Preflight(Found(Install(stateReady: false))).CheckAsync();

        Assert.Equal(EditkinStatus.Unknown, result.Status);
        Assert.Equal("0.30.0", result.Version);
        Assert.Contains("Agent", result.Reason);
        Assert.Equal(0, probe.FactoryCalls);

        var noLauncher = await probe.Preflight(Found(Install(launcher: null))).CheckAsync();
        Assert.Equal(EditkinStatus.Unknown, noLauncher.Status);
        Assert.Equal(0, probe.FactoryCalls);
    }

    [Fact]
    public async Task Probe_points_workspace_and_cache_at_vbears_scratch_folder_and_sets_the_state_root()
    {
        var probe = new Probe("normal");
        await probe.Preflight(Found(), scratch: "/vbear/scratch").CheckAsync();

        var env = probe.SeenEndpoint!.Environment!;
        Assert.Equal("1", env["ELECTRON_RUN_AS_NODE"]);
        Assert.Equal("/fake/state/agent-runtime-v3", env["EDITKIN_AGENT_STATE_ROOT"]);
        Assert.Equal("/vbear/scratch/editkin-workspace", env["EDITKIN_WORKSPACE"]);
        Assert.Equal("/vbear/scratch/editkin-cache", env["EDITKIN_CACHE_ROOT"]);
        Assert.Equal("/fake/node", probe.SeenEndpoint.Command);
        Assert.Equal(["/fake/launcher.mjs"], probe.SeenEndpoint.Arguments);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_swallowed()
    {
        var probe = new Probe("hang-list", timeoutSeconds: 30);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.Preflight(Found()).CheckAsync(cts.Token));
        Assert.False(FakeServer.IsAlive(probe.Client!.ProcessId!.Value));
    }
}
