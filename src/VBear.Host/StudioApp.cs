using Microsoft.AspNetCore.HostFiltering;
using Microsoft.Extensions.FileProviders;
using VBear.Core;

namespace VBear.Host;

public static class StudioApp
{
    /// <summary>The only Host header values accepted (DNS-rebinding guard).</summary>
    public static readonly string[] AllowedHostNames = ["127.0.0.1", "localhost"];

    /// <summary>
    /// Splits our own <c>--headless</c> flag from the host arguments. It must be removed before the host sees the
    /// command line: the configuration parser would otherwise take the next argument (e.g. <c>--urls</c>) as its value.
    /// <c>VBEAR_HEADLESS=1</c> is equivalent.
    /// </summary>
    public static (bool Headless, string[] HostArgs) ParseArgs(string[] args)
    {
        var headless = args.Contains("--headless") || Environment.GetEnvironmentVariable("VBEAR_HEADLESS") == "1";
        return (headless, args.Where(a => a != "--headless").ToArray());
    }

    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.Configure<StudioOptions>(builder.Configuration.GetSection("Studio"));
        builder.Services.AddSingleton<HeartbeatSource>();
        builder.Services.AddHostedService<HeartbeatService>();
        builder.Services.AddSignalR();
        // HostStartup turns bind failures into one friendly line; keep the framework from also dumping the stack trace.
        StartupNoise.Configure(builder.Logging);

        // Set in code as well as in appsettings.json: appsettings.json is only found when the working
        // directory is the project directory, and Host filtering must not depend on that.
        builder.Services.PostConfigure<HostFilteringOptions>(o => o.AllowedHosts = [.. AllowedHostNames]);

        var app = builder.Build();

        app.MapGet("/api/health", () => Results.Ok(new { status = "ok", utc = DateTimeOffset.UtcNow }));
        app.MapHub<StudioHub>(StudioHub.Route);

        var webRoot = ResolveWebRoot(app.Configuration["Studio:WebRoot"]);
        if (webRoot is not null)
        {
            var files = new PhysicalFileProvider(webRoot);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        }
        return app;
    }

    /// <summary>Explicit setting first, then wwwroot next to the binary, then the dev build output.</summary>
    internal static string? ResolveWebRoot(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured)) return configured;

        var bundled = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(bundled)) return bundled;

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var dist = Path.Combine(dir.FullName, "src", "VBear.Studio.Web", "dist");
            if (Directory.Exists(dist)) return dist;
        }
        return null;
    }
}
