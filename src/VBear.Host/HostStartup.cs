using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace VBear.Host;

/// <summary>Result of <see cref="HostStartup.StartAsync"/>. <see cref="App"/> and <see cref="Url"/> are set only when <see cref="ExitCode"/> is 0.</summary>
public sealed record StartupOutcome(int ExitCode, WebApplication? App, string? Url);

/// <summary>
/// Starts the Host on loopback only, and turns bind failures into one friendly zh-TW line plus a fixed exit code
/// instead of a stack trace. When the configured port is already taken it falls back to a free
/// <c>127.0.0.1</c> port chosen by the OS; the fallback never widens what <see cref="LoopbackPolicy"/> allows.
/// </summary>
/// <summary>
/// While <see cref="HostStartup"/> binds or tears down an app that failed to start, the framework logs the bind
/// failure as an Error with a full stack trace. That is replaced by our own message, so those logs are dropped
/// for the duration. Everything else, including later runtime errors, is logged as usual.
/// </summary>
internal static class StartupNoise
{
    private static int _binding;
    private static int _tearingDown;

    public static IDisposable Binding() => Enter(isTeardown: false);
    public static IDisposable TearingDown() => Enter(isTeardown: true);

    /// <summary>Rules for the two categories only, so every other category keeps its configured level.</summary>
    public static void Configure(ILoggingBuilder logging)
    {
        // Same floor as the host default (Information); the gate only drops Error+ while a start attempt is in flight.
        logging.AddFilter("Microsoft.Extensions.Hosting.Internal.Host", level =>
            level >= LogLevel.Information && !(level >= LogLevel.Error && Active));
        logging.AddFilter("Microsoft.Hosting.Lifetime", level =>
            level >= LogLevel.Information && Volatile.Read(ref _tearingDown) == 0);
    }

    private static bool Active => Volatile.Read(ref _binding) > 0 || Volatile.Read(ref _tearingDown) > 0;

    private static Leave Enter(bool isTeardown)
    {
        if (isTeardown) Interlocked.Increment(ref _tearingDown); else Interlocked.Increment(ref _binding);
        return new Leave(isTeardown);
    }

    private sealed class Leave(bool isTeardown) : IDisposable
    {
        public void Dispose()
        {
            if (isTeardown) Interlocked.Decrement(ref _tearingDown); else Interlocked.Decrement(ref _binding);
        }
    }
}

public static class HostStartup
{
    public const int ExitOk = 0;
    /// <summary>A listen address would expose the Host beyond 127.0.0.1 (fail closed).</summary>
    public const int ExitRefused = 2;
    /// <summary>The Host could not bind any loopback address (port busy and fallback failed, or another bind error).</summary>
    public const int ExitBindFailed = 3;

    /// <param name="build">Builds a fresh app. Called again for the fallback: an app whose Start failed is not reused.</param>
    /// <param name="start">Binder; injectable so tests can simulate bind failures. Defaults to <c>app.StartAsync()</c>.</param>
    public static async Task<StartupOutcome> StartAsync(
        Func<WebApplication> build, TextWriter stdout, TextWriter stderr,
        Func<WebApplication, Task>? start = null)
    {
        start ??= app => app.StartAsync();

        var app = build();
        IReadOnlyList<string> urls;
        try
        {
            urls = LoopbackPolicy.Resolve(app.Configuration);
        }
        catch (ListenAddressException ex)
        {
            await DisposeQuietly(app);
            stderr.WriteLine($"VBear Host refused to start: {ex.Message}");
            return new StartupOutcome(ExitRefused, null, null);
        }

        var firstError = await TryBind(app, urls, start);
        if (firstError is null) return await Finish(app, stderr, stdout, requestedPort: null);

        await DisposeQuietly(app);

        if (!IsAddressInUse(firstError) || urls.All(u => PortOf(u) == 0))
            return Failed(stderr, urls, firstError);

        // Port busy: same scheme, loopback, OS-chosen port. Checked against the policy before binding.
        var requestedPort = urls.Select(PortOf).First(p => p != 0);
        var fallback = urls.Select(u => $"{SchemeOf(u)}://127.0.0.1:0").Distinct().ToList();
        LoopbackPolicy.EnsureLoopbackOnly(fallback);

        var retry = build();
        var secondError = await TryBind(retry, fallback, start);
        if (secondError is not null)
        {
            await DisposeQuietly(retry);
            return Failed(stderr, urls, secondError);
        }
        return await Finish(retry, stderr, stdout, requestedPort);
    }

    private static async Task<Exception?> TryBind(WebApplication app, IReadOnlyList<string> urls, Func<WebApplication, Task> start)
    {
        try
        {
            app.Urls.Clear();
            foreach (var u in urls) app.Urls.Add(u);
            using (StartupNoise.Binding()) await start(app);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    /// <summary>Defence in depth: re-check what the server really bound, then report the URL.</summary>
    private static async Task<StartupOutcome> Finish(WebApplication app, TextWriter stderr, TextWriter stdout, int? requestedPort)
    {
        var bound = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.ToList();
        try
        {
            LoopbackPolicy.EnsureLoopbackOnly(bound);
        }
        catch (ListenAddressException ex)
        {
            await StopQuietly(app);
            stderr.WriteLine($"VBear Host stopped: {ex.Message}");
            return new StartupOutcome(ExitRefused, null, null);
        }

        var url = bound.First();
        if (requestedPort is { } port)
            stdout.WriteLine($"{port} 埠已被佔用，改用 127.0.0.1:{PortOf(url)}");
        stdout.WriteLine($"VBear Studio listening on {url}");
        return new StartupOutcome(ExitOk, app, url);
    }

    private static StartupOutcome Failed(TextWriter stderr, IReadOnlyList<string> urls, Exception error)
    {
        stderr.WriteLine(
            $"VBear 無法啟動：無法在 {string.Join("、", urls)} 監聽（{Reason(error)}）。" +
            "可能原因：該埠已被其他程式佔用，或沒有權限。" +
            "可用 --urls http://127.0.0.1:<埠> 指定其他埠，或用 --urls http://127.0.0.1:0 讓系統挑一個空埠。");
        return new StartupOutcome(ExitBindFailed, null, null);
    }

    /// <summary>First line of the innermost exception message; never a stack trace.</summary>
    public static string Reason(Exception error)
    {
        var inner = error;
        while (inner.InnerException is not null) inner = inner.InnerException;
        var line = inner.Message.Split('\n', '\r')[0].Trim();
        return line.Length == 0 ? inner.GetType().Name : line;
    }

    public static bool IsAddressInUse(Exception error)
    {
        for (Exception? e = error; e is not null; e = e.InnerException)
        {
            if (e is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }) return true;
            if (e.GetType().Name == "AddressInUseException") return true;
            if (e.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string SchemeOf(string url) => url[..url.IndexOf("://", StringComparison.Ordinal)];

    private static int PortOf(string url)
    {
        var rest = url[(url.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var slash = rest.IndexOf('/');
        if (slash >= 0) rest = rest[..slash];
        var colon = rest.LastIndexOf(':');
        return colon >= 0 && int.TryParse(rest[(colon + 1)..], out var port) ? port : 0;
    }

    private static async Task DisposeQuietly(WebApplication app)
    {
        using var quiet = StartupNoise.TearingDown();
        try { await app.DisposeAsync(); } catch { /* the app never started; nothing to clean up */ }
    }

    private static async Task StopQuietly(WebApplication app)
    {
        try { await app.StopAsync(); await app.DisposeAsync(); } catch { /* shutting down anyway */ }
    }
}
