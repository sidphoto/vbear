using Microsoft.AspNetCore.HostFiltering;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using VBear.Agents;
using VBear.Agents.Cover;
using VBear.Agents.Real;
using VBear.Core;
using VBear.Core.Bears;
using VBear.Core.Handoff;
using VBear.Core.Jobs;
using VBear.Data;
using VBear.Data.Guard;
using VBear.Data.Jobs;
using VBear.Data.Studio;
using VBear.Mcp;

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

        // Layout, bears, assets. Data lives under $VBEAR2_HOME (default ~/.vbear2); tests point it at a temp folder.
        // Resolved lazily from IConfiguration (not here) so overrides added after Build, such as test hosts, still apply.
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<BearRoster>();
        builder.Services.AddSingleton(sp =>
        {
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("VBear.Layout");
            var home = Vbear2Home.Resolve(sp.GetRequiredService<IConfiguration>()[Vbear2Home.EnvironmentVariable]);
            return new StudioLayoutStore(home, sp.GetRequiredService<TimeProvider>(), msg => log.LogWarning("{Message}", msg));
        });
        builder.Services.AddSingleton<StudioLayoutService>();
        builder.Services.AddSingleton(sp =>
        {
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("VBear.Assets");
            var root = ResolveAssetsRoot(sp.GetRequiredService<IConfiguration>()["Studio:AssetsRoot"]);
            var home = Vbear2Home.Resolve(sp.GetRequiredService<IConfiguration>()[Vbear2Home.EnvironmentVariable]);
            return StudioAssetCatalog.Load(root ?? Path.Combine(home, "no-assets"), msg => log.LogWarning("{Message}", msg));
        });
        builder.Services.AddSingleton<StudioNotifier>();
        builder.Services.AddSingleton(sp =>
            new CustomAssetStore(Vbear2Home.Resolve(sp.GetRequiredService<IConfiguration>()[Vbear2Home.EnvironmentVariable])));
        // Editkin integration: read-only probe of what the installed Editkin can do. Nothing here starts at boot;
        // the MCP server is started only when the status endpoint is asked (and then at most once a minute).
        builder.Services.AddSingleton<IEditkinLocator>(sp =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            var options = new EditkinLocatorOptions { StateRoot = cfg["Studio:Editkin:StateRoot"] };
            if (!string.IsNullOrWhiteSpace(cfg["Studio:Editkin:AppPath"])) options.AppPath = cfg["Studio:Editkin:AppPath"]!;
            return new EditkinLocator(options);
        });
        builder.Services.AddSingleton<IEditkinPreflight>(sp =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            var home = Vbear2Home.Resolve(cfg[Vbear2Home.EnvironmentVariable]);
            var options = new EditkinPreflightOptions { ScratchRoot = Path.Combine(home, "probe") };
            if (double.TryParse(cfg["Studio:Editkin:ProbeTimeoutSeconds"], System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
                options.ProbeTimeout = TimeSpan.FromSeconds(seconds);
            if (cfg.GetSection("Studio:Editkin:RequiredTools").Get<string[]>() is { Length: > 0 } required)
                options.RequiredTools = required;
            return new EditkinPreflight(sp.GetRequiredService<IEditkinLocator>(), (e, o) => new StdioMcpClient(e, o), options,
                sp.GetRequiredService<TimeProvider>());
        });
        builder.Services.AddSingleton(sp =>
            new EditkinStatusCache(sp.GetRequiredService<IEditkinPreflight>(), sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<ClientVisibility>();
        builder.Services.AddSingleton<HudProvider>();
        builder.Services.AddSingleton<IHudMetricSource, SpendHudSource>();
        builder.Services.AddSingleton(sp =>
        {
            var o = sp.GetRequiredService<IOptions<StudioOptions>>().Value;
            return new BearBehaviorEngine(sp.GetRequiredService<BearRoster>(), sp.GetRequiredService<TimeProvider>(),
                new BehaviorOptions
                {
                    IdleBeforeWander = TimeSpan.FromSeconds(Math.Max(0, o.IdleWanderSeconds)),
                    AnchorDwell = TimeSpan.FromSeconds(Math.Max(0, o.AnchorDwellSeconds)),
                });
        });
        builder.Services.AddHostedService<BearBehaviorService>();

        // Feeding a bear: uploads are stored as JSON-described jobs under $VBEAR2_HOME/jobs, and one orchestrator runs
        // them with the runner for the bear. P2-b registers only the fake editor; the real one replaces it later.
        builder.Services.Configure<JobOptions>(builder.Configuration.GetSection("Studio:Jobs"));
        builder.Services.Configure<GuardOptions>(builder.Configuration.GetSection("Studio:Guard"));
        builder.Services.Configure<CoverOptions>(builder.Configuration.GetSection("Studio:Cover"));
        builder.Services.Configure<RunnerOptions>(builder.Configuration.GetSection("Studio:Runners"));
        builder.Services.AddSingleton(sp =>
        {
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("VBear.Jobs");
            return new JobStore(Vbear2Home.Resolve(sp.GetRequiredService<IConfiguration>()[Vbear2Home.EnvironmentVariable]),
                sp.GetRequiredService<TimeProvider>(), msg => log.LogWarning("{Message}", msg));
        });
        builder.Services.AddSingleton(sp =>
        {
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("VBear.Guard");
            var home = Vbear2Home.Resolve(sp.GetRequiredService<IConfiguration>()[Vbear2Home.EnvironmentVariable]);
            return new SpendGuard(home, sp.GetRequiredService<IOptions<GuardOptions>>().Value.DailySpendCap, sp.GetRequiredService<TimeProvider>())
            {
                OnWarning = msg => log.LogWarning("{Message}", msg),
            };
        });
        builder.Services.AddSingleton(sp => new ApprovalService(sp.GetRequiredService<JobStore>(), sp.GetRequiredService<IOrchestratorSink>(),
            sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(sp => new ArtifactEditService(sp.GetRequiredService<JobStore>(), sp.GetRequiredService<IOrchestratorSink>(),
            sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<IHandoffEvents, HubHandoffEvents>();
        builder.Services.AddSingleton(sp =>
        {
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("VBear.Handoff");
            var store = sp.GetRequiredService<JobStore>();
            var layouts = sp.GetRequiredService<StudioLayoutService>();
            return new HandoffChoreographer(sp.GetRequiredService<BearRoster>(), () => layouts.Current, sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<IHandoffEvents>(),
                holdsOtherWork: bearId => store.List().Any(j => j.Owner == bearId && j.Status is JobStatus.WaitingReview or JobStatus.AwaitingApproval),
                onProblem: (msg, ex) => log.LogWarning(ex, "{Message}", msg));
        });
        builder.Services.AddSingleton<IOrchestratorSink, BearWorkSink>();
        // Which runner each bear gets. The default is every bear's fake runner. A real runner exists only for the editor bear (Editkin,
        // through MCP) and is chosen only by Studio:Runners:Mode; see RunnerSetup.
        builder.Services.AddSingleton(sp =>
        {
            var jobs = sp.GetRequiredService<IOptions<JobOptions>>().Value;
            var clock = sp.GetRequiredService<TimeProvider>();
            var delay = TimeSpan.FromMilliseconds(Math.Max(0, jobs.FakeDelayMs));
            // Every fake runner costs nothing: nothing here calls an AI or the network. The one outside program
            // is a local ffmpeg that the design bear may run for a cover frame (found, never installed; see CoverOptions).
            var cover = sp.GetRequiredService<IOptions<CoverOptions>>().Value;
            ICoverFrameSource frames = cover.Enabled
                ? new FfmpegCoverFrameSource(FfmpegLocator.ForThisMachine(cover.FfmpegPath),
                    TimeSpan.FromMilliseconds(Math.Clamp(cover.TimeoutMs, 1000, 120_000)), Math.Clamp(cover.MaxOutputBytes, 64 * 1024, 64L * 1024 * 1024))
                : new NoCoverFrameSource("已用設定停用從影片取影格，用佔位圖。");
            var fakes = new Dictionary<string, IAgentRunner>
            {
                [JobRules.BearIdForEditing] = new FakeEditorRunner(delay, clock),
                ["design-bear"] = new FakeDesignRunner(delay, clock, frames),
                ["publish-bear"] = new FakePublishRunner(delay, clock),
                ["support-bear"] = new FakeSupportRunner(delay, clock),
            };
            foreach (var (bearId, cost) in jobs.FakeEstimateNtd)
                if (fakes.TryGetValue(bearId, out var inner) && cost >= 0) fakes[bearId] = new FakeEstimateRunner(inner, cost);
            var options = sp.GetRequiredService<IOptions<RunnerOptions>>().Value;
            var reals = new Dictionary<string, IRealRunner>
            {
                [JobRules.BearIdForEditing] = new EditkinEditorRunner(sp.GetRequiredService<IEditkinLocator>(), sp.GetRequiredService<IEditkinPreflight>()),
            };
            return new RunnerSetup(options.Mode, options.EstimateNtd, fakes, reals, clock);
        });
        builder.Services.AddSingleton(sp =>
        {
            var jobs = sp.GetRequiredService<IOptions<JobOptions>>().Value;
            return new Orchestrator(sp.GetRequiredService<JobStore>(), sp.GetRequiredService<RunnerSetup>().Runners, sp.GetRequiredService<IOrchestratorSink>(),
                sp.GetRequiredService<SpendGuard>(), sp.GetRequiredService<TimeProvider>(),
                jobs.HandoffDelayMs is { } ms ? TimeSpan.FromMilliseconds(Math.Max(0, ms)) : null,
                jobs.MaxParallel);
        });
        builder.Services.AddHostedService<OrchestratorService>();
        // Uploads are limited to 10 MB of picture; leave room for the multipart framing around it.
        builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o =>
            o.MultipartBodyLengthLimit = StudioEndpoints.MaxUploadRequestBytes);

        // One JSON shape everywhere: camelCase, enums as camelCase strings.
        var enums = new JsonStringEnumConverter(JsonNamingPolicy.CamelCase);
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(enums));
        builder.Services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(enums));
        // HostStartup turns bind failures into one friendly line; keep the framework from also dumping the stack trace.
        StartupNoise.Configure(builder.Logging);

        // Set in code as well as in appsettings.json: appsettings.json is only found when the working
        // directory is the project directory, and Host filtering must not depend on that.
        builder.Services.PostConfigure<HostFilteringOptions>(o => o.AllowedHosts = [.. AllowedHostNames]);

        var app = builder.Build();

        app.MapGet("/api/health", () => Results.Ok(new { status = "ok", utc = DateTimeOffset.UtcNow }));
        app.MapHub<StudioHub>(StudioHub.Route);
        app.MapStudioApi();

        var webRoot = ResolveWebRoot(app.Configuration["Studio:WebRoot"]);
        if (webRoot is not null)
        {
            var files = new PhysicalFileProvider(webRoot);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        }
        return app;
    }

    /// <summary>The <c>assets/studio</c> folder: explicit setting, else the nearest one above the binary that has a manifest.</summary>
    internal static string? ResolveAssetsRoot(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return Directory.Exists(configured) ? Path.GetFullPath(configured) : null;

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var studio = Path.Combine(dir.FullName, "assets", "studio");
            if (File.Exists(Path.Combine(studio, StudioAssetCatalog.ManifestFileName))) return studio;
        }
        return null;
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
