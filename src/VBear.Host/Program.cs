using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Photino.NET;
using VBear.Host;

// --headless (or VBEAR_HEADLESS=1): serve the API and web UI without the native window (CI, tests).
var (headless, hostArgs) = StudioApp.ParseArgs(args);
var app = StudioApp.Build(hostArgs);

// Fail closed: both modes listen on 127.0.0.1 only, whatever ASPNETCORE_URLS / --urls / settings say.
try
{
    var urls = LoopbackPolicy.Resolve(app.Configuration);
    app.Urls.Clear();
    foreach (var u in urls) app.Urls.Add(u);
}
catch (ListenAddressException ex)
{
    Console.Error.WriteLine($"VBear Host refused to start: {ex.Message}");
    return 2;
}

app.Start();
try
{
    var bound = app.Services.GetRequiredService<IServer>()
        .Features.Get<IServerAddressesFeature>()!.Addresses.ToList();
    LoopbackPolicy.EnsureLoopbackOnly(bound);

    var url = bound.First();
    Console.WriteLine($"VBear Studio listening on {url}");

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
            .Load(new Uri(url))
            .WaitForClose();
    }
}
catch (ListenAddressException ex)
{
    Console.Error.WriteLine($"VBear Host stopped: {ex.Message}");
    return 2;
}
finally
{
    await app.StopAsync();
}

return 0;

// Lets WebApplicationFactory<Program> in tests reach the entry point.
public partial class Program;
