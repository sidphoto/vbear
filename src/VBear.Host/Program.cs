using Photino.NET;
using VBear.Host;

// --headless (or VBEAR_HEADLESS=1): serve the API and web UI without the native window (CI, tests).
var (headless, hostArgs) = StudioApp.ParseArgs(args);

// Fail closed: both modes listen on 127.0.0.1 only, whatever ASPNETCORE_URLS / --urls / settings say.
// If the configured port is busy, HostStartup falls back to a free loopback port.
// Exit codes: 0 ok, 2 non-loopback address refused, 3 could not bind (see docs/ARCHITECTURE.md).
var started = await HostStartup.StartAsync(() => StudioApp.Build(hostArgs), Console.Out, Console.Error);
if (started.App is not { } app) return started.ExitCode;

try
{
    if (headless)
    {
        await app.WaitForShutdownAsync();
    }
    else
    {
        // Photino must run on the main thread on macOS.
        new PhotinoWindow()
            .SetTitle("VBear Studio")
            .SetUseOsDefaultSize(false)
            .SetSize(1100, 720)
            .Center()
            .Load(new Uri(started.Url!))
            .WaitForClose();
    }
}
finally
{
    await app.StopAsync();
}

return 0;

// Lets WebApplicationFactory<Program> in tests reach the entry point.
public partial class Program;
