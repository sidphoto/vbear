using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using VBear.Host;

namespace VBear.Host.Tests;

public class HostStartupTests
{
    private static int PortOf(string url) => new Uri(url).Port;

    private static WebApplication BuildOn(string urls) => StudioApp.Build(["--urls", urls]);

    private static Task BusyBinder(WebApplication _) =>
        throw new IOException("Failed to bind to address http://127.0.0.1:5248: address already in use.",
            new SocketException((int)SocketError.AddressAlreadyInUse));

    [Fact]
    public async Task Busy_port_falls_back_to_a_free_loopback_port_and_says_so()
    {
        using var squatter = new TcpListener(IPAddress.Loopback, 0);
        squatter.Start();
        var busyPort = ((IPEndPoint)squatter.LocalEndpoint).Port;

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var outcome = await HostStartup.StartAsync(() => BuildOn($"http://127.0.0.1:{busyPort}"), stdout, stderr);
        try
        {
            Assert.Equal(HostStartup.ExitOk, outcome.ExitCode);
            Assert.NotNull(outcome.App);
            var actual = new Uri(outcome.Url!);
            Assert.Equal("127.0.0.1", actual.Host);
            Assert.NotEqual(busyPort, actual.Port);
            Assert.NotEqual(0, actual.Port);
            Assert.Contains("已被佔用", stdout.ToString());
            Assert.Contains($"{busyPort} 埠已被佔用，改用 127.0.0.1:{actual.Port}", stdout.ToString());
            Assert.Equal("", stderr.ToString());

            // The fallback server really answers on the reported URL.
            using var http = new HttpClient();
            var health = await http.GetAsync(new Uri(actual, "/api/health"));
            health.EnsureSuccessStatusCode();
        }
        finally
        {
            if (outcome.App is { } app) await app.StopAsync();
        }
    }

    [Fact]
    public async Task Free_port_is_used_as_configured_without_the_fallback_message()
    {
        int freePort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            freePort = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        var stdout = new StringWriter();
        var outcome = await HostStartup.StartAsync(() => BuildOn($"http://127.0.0.1:{freePort}"), stdout, new StringWriter());
        try
        {
            Assert.Equal(HostStartup.ExitOk, outcome.ExitCode);
            Assert.Equal(freePort, PortOf(outcome.Url!));
            Assert.DoesNotContain("已被佔用", stdout.ToString());
        }
        finally
        {
            if (outcome.App is { } app) await app.StopAsync();
        }
    }

    [Fact]
    public async Task Non_loopback_address_is_still_refused_with_exit_2_and_never_bound()
    {
        var starts = 0;
        var stderr = new StringWriter();
        var outcome = await HostStartup.StartAsync(
            () => BuildOn("http://0.0.0.0:5248"), new StringWriter(), stderr,
            _ => { starts++; return Task.CompletedTask; });

        Assert.Equal(HostStartup.ExitRefused, outcome.ExitCode);
        Assert.Equal(2, HostStartup.ExitRefused);
        Assert.Null(outcome.App);
        Assert.Equal(0, starts);
        Assert.Contains("refused", stderr.ToString());
    }

    [Fact]
    public async Task Busy_port_retries_once_on_a_loopback_port_zero_url()
    {
        var attempts = new List<string[]>();
        var stderr = new StringWriter();
        var outcome = await HostStartup.StartAsync(
            () => BuildOn("http://127.0.0.1:5248"), new StringWriter(), stderr,
            app =>
            {
                attempts.Add([.. app.Urls]);
                return BusyBinder(app);
            });

        Assert.Equal(2, attempts.Count);
        Assert.Equal(["http://127.0.0.1:5248"], attempts[0]);
        Assert.Equal(["http://127.0.0.1:0"], attempts[1]);
        foreach (var a in attempts) LoopbackPolicy.EnsureLoopbackOnly(a);
        Assert.Equal(HostStartup.ExitBindFailed, outcome.ExitCode);
    }

    [Fact]
    public async Task Failing_fallback_returns_exit_3_with_a_friendly_message_and_no_stack_trace()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var outcome = await HostStartup.StartAsync(
            () => BuildOn("http://127.0.0.1:5248"), stdout, stderr, BusyBinder);

        Assert.Equal(3, HostStartup.ExitBindFailed);
        Assert.Equal(HostStartup.ExitBindFailed, outcome.ExitCode);
        Assert.Null(outcome.App);

        var message = stderr.ToString();
        Assert.Contains("http://127.0.0.1:5248", message);
        Assert.Contains("--urls http://127.0.0.1:", message);
        Assert.Contains("VBear 無法啟動", message);
        Assert.DoesNotContain("   at ", message);
        Assert.DoesNotContain("Exception", message);
        Assert.Single(message.TrimEnd().Split('\n'));
    }

    [Fact]
    public async Task Other_bind_errors_do_not_fall_back_and_exit_3_without_a_stack_trace()
    {
        var starts = 0;
        var stderr = new StringWriter();
        var outcome = await HostStartup.StartAsync(
            () => BuildOn("http://127.0.0.1:5248"), new StringWriter(), stderr,
            _ =>
            {
                starts++;
                throw new UnauthorizedAccessException("Permission denied");
            });

        Assert.Equal(HostStartup.ExitBindFailed, outcome.ExitCode);
        Assert.Equal(1, starts);
        Assert.Contains("Permission denied", stderr.ToString());
        Assert.DoesNotContain("   at ", stderr.ToString());
    }

    [Fact]
    public async Task Port_zero_failure_does_not_loop_into_a_fallback()
    {
        var starts = 0;
        var outcome = await HostStartup.StartAsync(
            () => BuildOn("http://127.0.0.1:0"), new StringWriter(), new StringWriter(),
            app => { starts++; return BusyBinder(app); });

        Assert.Equal(HostStartup.ExitBindFailed, outcome.ExitCode);
        Assert.Equal(1, starts);
    }

    [Fact]
    public void Address_in_use_is_recognised_from_the_exception_chain()
    {
        Assert.True(HostStartup.IsAddressInUse(
            new IOException("x", new SocketException((int)SocketError.AddressAlreadyInUse))));
        Assert.True(HostStartup.IsAddressInUse(new IOException("Failed to bind: address already in use.")));
        Assert.False(HostStartup.IsAddressInUse(new UnauthorizedAccessException("Permission denied")));
    }
}
