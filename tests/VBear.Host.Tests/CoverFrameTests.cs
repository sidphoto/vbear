using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using VBear.Agents;
using VBear.Agents.Cover;
using VBear.Core;
using VBear.Core.Handoff;
using VBear.Core.Jobs;
using VBear.Data.Jobs;
using VBear.Testing;

namespace VBear.Host.Tests;

/// <summary>
/// P4-c: the design bear's cover is a real video frame when a local ffmpeg can take one, and the placeholder (with the reason) when not.
/// Nothing here depends on this machine having ffmpeg: every "ffmpeg" is a shell script written into a temp folder.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")] // the fake ffmpeg is a /bin/sh script
public sealed class CoverFrameTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = StudioJson.Create();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vbear2-cover-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 12, 12, 9, 30, 45, TimeSpan.Zero));

    public CoverFrameTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    // ---- helpers ----

    private string ArgsLog => Path.Combine(_dir, "args.log");

    /// <summary>The picture the fake ffmpeg "extracts": the placeholder PNG, so it is a valid PNG of a known size.</summary>
    private string FramePng()
    {
        var path = Path.Combine(_dir, "frame.png");
        if (!File.Exists(path)) File.WriteAllBytes(path, PlaceholderPng.Cover());
        return path;
    }

    /// <summary>Writes an executable script named ffmpeg. <paramref name="body"/> runs for any call except <c>-version</c>.</summary>
    private string FakeFfmpeg(string body, string versionLine = "ffmpeg version 9.9-fake Copyright (c) test", string? folder = null)
    {
        var dir = folder ?? Path.Combine(_dir, "bin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "ffmpeg");
        File.WriteAllText(path,
            "#!/bin/sh\n" +
            $"if [ \"$1\" = \"-version\" ]; then echo '{versionLine}'; exit 0; fi\n" +
            "for a; do last=\"$a\"; done\n" +
            $"printf '%s\\n' \"$@\" > '{ArgsLog}'\n" +
            body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private const UnixFileMode UserWrite = UnixFileMode.UserWrite;

    private string[] ArgsSeen() => File.Exists(ArgsLog) ? File.ReadAllLines(ArgsLog) : [];

    private FfmpegCoverFrameSource Source(string ffmpegPath, int timeoutMs = 20_000, long maxBytes = 8 * 1024 * 1024) =>
        new(new FfmpegLocator(ffmpegPath, []), TimeSpan.FromMilliseconds(timeoutMs), maxBytes);

    /// <summary>A real-looking job folder: an input video and an output folder.</summary>
    private (string Input, string Output) JobFolders(string inputName = "source.mp4")
    {
        var job = Path.Combine(_dir, "job-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(job, "input"));
        Directory.CreateDirectory(Path.Combine(job, "output"));
        var input = Path.Combine(job, "input", inputName);
        File.WriteAllBytes(input, JobStoreBytes.Mp4());
        return (input, Path.Combine(job, "output"));
    }

    private static string[] Left(string output) =>
        [.. Directory.GetFiles(output).Select(Path.GetFileName).Select(n => n!).Order(StringComparer.Ordinal)];

    // ---- locator: only looks, never installs ----

    [Fact]
    public void A_configured_path_wins_and_a_wrong_one_is_reported_not_replaced()
    {
        var onPath = FakeFfmpeg("exit 0");
        var configured = FakeFfmpeg("exit 0");
        var good = new FfmpegLocator(configured, [Path.GetDirectoryName(onPath)!]).Find();
        Assert.Equal(configured, good.Path);

        var bad = new FfmpegLocator(Path.Combine(_dir, "nope", "ffmpeg"), [Path.GetDirectoryName(onPath)!]).Find();
        Assert.Null(bad.Path);
        Assert.Contains("設定的 ffmpeg 路徑", bad.Reason);
    }

    [Fact]
    public void Without_a_setting_the_search_folders_are_tried_in_order_and_non_runnable_files_are_skipped()
    {
        var empty = Path.Combine(_dir, "empty"); Directory.CreateDirectory(empty);
        var notRunnable = Path.Combine(_dir, "flat"); Directory.CreateDirectory(notRunnable);
        File.WriteAllText(Path.Combine(notRunnable, "ffmpeg"), "#!/bin/sh\n"); // no execute bit
        var first = FakeFfmpeg("exit 0");
        var second = FakeFfmpeg("exit 0");

        var found = new FfmpegLocator(null, [empty, notRunnable, Path.GetDirectoryName(first)!, Path.GetDirectoryName(second)!, "relative/dir"]).Find();
        Assert.Equal(first, found.Path);

        var none = new FfmpegLocator(null, [empty, notRunnable]).Find();
        Assert.Null(none.Path);
        Assert.Contains("找不到 ffmpeg", none.Reason);
        Assert.Contains("不會自動安裝", none.Reason);
    }

    // ---- the outside program: arguments, limits, output ----

    [Fact]
    public async Task A_working_ffmpeg_gives_a_real_frame_with_its_version_and_leaves_no_temp_file()
    {
        var ffmpeg = FakeFfmpeg($"cp '{FramePng()}' \"$last\"");
        var (input, output) = JobFolders();

        var result = await Source(ffmpeg).ExtractAsync(input, output, "design-cover.png", CancellationToken.None);

        Assert.True(result.Ok, result.Reason);
        Assert.Equal("ffmpeg version 9.9-fake Copyright (c) test", result.FfmpegVersion);
        Assert.Equal(1.0, result.AtSeconds);
        Assert.Null(result.Reason);
        Assert.Equal(["design-cover.png"], Left(output)); // the partial file was renamed, nothing else is there
        Assert.Equal(File.ReadAllBytes(FramePng()), File.ReadAllBytes(Path.Combine(output, "design-cover.png")));

        var args = ArgsSeen();
        Assert.Equal(input, args[Array.IndexOf(args, "-i") + 1]);
        Assert.Equal("file", args[Array.IndexOf(args, "-protocol_whitelist") + 1]); // local files only
        Assert.Contains("-nostdin", args);
        Assert.Equal(Path.Combine(output, FfmpegCoverFrameSource.PartialName), args[^1]); // writes only into the job's output folder
        Assert.Equal("8388608", args[Array.IndexOf(args, "-fs") + 1]); // the size limit is also given to ffmpeg itself
    }

    [Fact]
    public async Task The_arguments_are_an_array_so_a_hostile_looking_path_is_never_interpreted_by_a_shell()
    {
        var ffmpeg = FakeFfmpeg($"cp '{FramePng()}' \"$last\"");
        var job = Path.Combine(_dir, "evil dir; touch pwned #");
        Directory.CreateDirectory(Path.Combine(job, "output"));
        var input = Path.Combine(job, "a b $(touch pwned2).mp4");
        File.WriteAllBytes(input, JobStoreBytes.Mp4());

        var result = await Source(ffmpeg).ExtractAsync(input, Path.Combine(job, "output"), "design-cover.png", CancellationToken.None);

        Assert.True(result.Ok, result.Reason);
        var args = ArgsSeen();
        Assert.Equal(input, args[Array.IndexOf(args, "-i") + 1]); // one argument, byte for byte
        Assert.Empty(Directory.GetFiles(_dir, "pwned*", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "pwned")));
    }

    [Fact]
    public async Task A_clip_shorter_than_the_seek_point_falls_back_to_its_first_frame()
    {
        var count = Path.Combine(_dir, "count");
        var ffmpeg = FakeFfmpeg($"if [ -e '{count}' ]; then cp '{FramePng()}' \"$last\"; else touch '{count}'; fi");
        var (input, output) = JobFolders();

        var result = await Source(ffmpeg).ExtractAsync(input, output, "design-cover.png", CancellationToken.None);

        Assert.True(result.Ok, result.Reason);
        Assert.Equal(0.0, result.AtSeconds);
    }

    [Fact]
    public async Task No_output_at_all_is_a_no_with_a_reason()
    {
        var (input, output) = JobFolders();
        var result = await Source(FakeFfmpeg("exit 0")).ExtractAsync(input, output, "design-cover.png", CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Contains("沒有可取的影格", result.Reason);
        Assert.Empty(Left(output));
    }

    [Fact]
    public async Task A_failing_ffmpeg_is_a_no_that_carries_its_message_and_leaves_nothing_behind()
    {
        var ffmpeg = FakeFfmpeg("echo 'half written' > \"$last\"; echo 'Invalid data found when processing input' >&2; exit 1");
        var (input, output) = JobFolders();

        var result = await Source(ffmpeg).ExtractAsync(input, output, "design-cover.png", CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("結束碼 1", result.Reason);
        Assert.Contains("Invalid data found", result.Reason);
        Assert.Equal("ffmpeg version 9.9-fake Copyright (c) test", result.FfmpegVersion);
        Assert.Empty(Left(output));
    }

    [Fact]
    public async Task An_ffmpeg_that_takes_too_long_is_stopped_and_the_cover_falls_back_with_the_reason()
    {
        var ffmpeg = FakeFfmpeg("exec sleep 30");
        var (input, output) = JobFolders();
        var watch = Stopwatch.StartNew();

        var result = await Source(ffmpeg, timeoutMs: 600).ExtractAsync(input, output, "design-cover.png", CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("沒做完，已中止", result.Reason);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"took {watch.Elapsed}");
        Assert.Empty(Left(output));
    }

    [Fact]
    public async Task A_picture_over_the_size_limit_is_refused_even_though_ffmpeg_said_it_was_fine()
    {
        var ffmpeg = FakeFfmpeg($"cp '{FramePng()}' \"$last\"");
        var (input, output) = JobFolders();
        var size = new FileInfo(FramePng()).Length;

        var result = await Source(ffmpeg, maxBytes: size - 1).ExtractAsync(input, output, "design-cover.png", CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("上限", result.Reason);
        Assert.Empty(Left(output));
    }

    [Fact]
    public async Task Output_that_is_not_a_png_is_refused()
    {
        var ffmpeg = FakeFfmpeg("echo 'this is not a picture' > \"$last\"");
        var (input, output) = JobFolders();
        var result = await Source(ffmpeg).ExtractAsync(input, output, "design-cover.png", CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Contains("不是 PNG", result.Reason);
        Assert.Empty(Left(output));
    }

    [Fact]
    public async Task A_program_that_does_not_answer_ffmpeg_version_is_not_used_and_is_not_asked_to_make_a_frame()
    {
        var ffmpeg = FakeFfmpeg($"cp '{FramePng()}' \"$last\"", versionLine: "hello from something else");
        var (input, output) = JobFolders();
        var result = await Source(ffmpeg).ExtractAsync(input, output, "design-cover.png", CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Contains("不像 ffmpeg", result.Reason);
        Assert.Empty(ArgsSeen()); // the frame call never happened
        Assert.Empty(Left(output));
    }

    [Fact]
    public async Task A_linked_input_a_bad_output_name_or_a_missing_ffmpeg_never_start_a_process()
    {
        var ffmpeg = FakeFfmpeg($"cp '{FramePng()}' \"$last\"");
        var (input, output) = JobFolders();

        var link = Path.Combine(Path.GetDirectoryName(input)!, "link.mp4");
        File.CreateSymbolicLink(link, input);
        Assert.False((await Source(ffmpeg).ExtractAsync(link, output, "design-cover.png", CancellationToken.None)).Ok);

        foreach (var name in new[] { "../x.png", "a/b.png", "cover.jpg", "" })
            Assert.False((await Source(ffmpeg).ExtractAsync(input, output, name, CancellationToken.None)).Ok, name);

        Assert.False((await Source(ffmpeg).ExtractAsync(Path.Combine(_dir, "no.mp4"), output, "design-cover.png", CancellationToken.None)).Ok);
        Assert.False((await Source(ffmpeg).ExtractAsync("relative.mp4", output, "design-cover.png", CancellationToken.None)).Ok);
        Assert.Empty(ArgsSeen());

        var missing = await Source(Path.Combine(_dir, "gone", "ffmpeg")).ExtractAsync(input, output, "design-cover.png", CancellationToken.None);
        Assert.False(missing.Ok);
        Assert.Contains("不存在或不能執行", missing.Reason);
    }

    // ---- the design bear ----

    private async Task<(string Output, DesignCoverInfo Info)> RunDesign(ICoverFrameSource? source)
    {
        var home = Path.Combine(_dir, "home-" + Guid.NewGuid().ToString("N"));
        var store = new JobStore(home);
        var pending = store.BeginUpload();
        File.WriteAllBytes(pending.TempPath, JobStoreBytes.Mp4());
        var job = store.Commit(pending, "editor-bear", "春日咖啡.mp4", ".mp4");
        var output = store.OutputDirectory(job.Id);
        Directory.CreateDirectory(output);
        var request = new AgentRunRequest(job, store.InputPath(job)!, output, []);

        var produced = await new FakeDesignRunner(TimeSpan.Zero, _clock, source).RunAsync(request, CancellationToken.None);

        Assert.Equal(["design-cover.png", "design-carousel.json", "design-copy.json", "design-cover.json"], produced.Select(p => p.Name));
        Assert.Equal(produced.Select(p => p.Name).Order(StringComparer.Ordinal), Left(output)); // no stray temp file
        var info = JsonSerializer.Deserialize<DesignCoverInfo>(File.ReadAllText(Path.Combine(output, FakeDesignRunner.CoverInfoName)), Json)!;
        return (output, info);
    }

    [Fact]
    public async Task With_a_working_ffmpeg_the_cover_is_the_real_frame_and_the_record_says_so()
    {
        var png = Path.Combine(_dir, "marker.png");
        var bytes = PlaceholderPng.Cover().Concat(new byte[] { 0 }).ToArray(); // different from the placeholder, still starts as a PNG
        File.WriteAllBytes(png, bytes);
        var ffmpeg = FakeFfmpeg($"cp '{png}' \"$last\"");

        var (output, info) = await RunDesign(Source(ffmpeg));

        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(output, FakeDesignRunner.CoverName)));
        Assert.Equal(new DesignCoverInfo("ffmpeg", "ffmpeg version 9.9-fake Copyright (c) test", 1.0, null), info);
    }

    [Fact]
    public async Task Without_ffmpeg_the_cover_is_the_placeholder_and_the_record_says_why()
    {
        var (output, info) = await RunDesign(Source(Path.Combine(_dir, "gone", "ffmpeg")));
        Assert.Equal(PlaceholderPng.Cover(), File.ReadAllBytes(Path.Combine(output, FakeDesignRunner.CoverName)));
        Assert.Equal("placeholder", info.FrameSource);
        Assert.Null(info.FfmpegVersion);
        Assert.Null(info.AtSeconds);
        Assert.Contains("不存在或不能執行", info.Reason);
    }

    [Fact]
    public async Task A_failing_or_slow_ffmpeg_gives_the_placeholder_and_the_reason_and_a_missing_source_says_so_too()
    {
        var (failOut, failInfo) = await RunDesign(Source(FakeFfmpeg("echo boom >&2; exit 3")));
        Assert.Equal(PlaceholderPng.Cover(), File.ReadAllBytes(Path.Combine(failOut, FakeDesignRunner.CoverName)));
        Assert.Equal("placeholder", failInfo.FrameSource);
        Assert.Contains("結束碼 3", failInfo.Reason);

        var (slowOut, slowInfo) = await RunDesign(Source(FakeFfmpeg("exec sleep 30"), timeoutMs: 500));
        Assert.Equal(PlaceholderPng.Cover(), File.ReadAllBytes(Path.Combine(slowOut, FakeDesignRunner.CoverName)));
        Assert.Contains("已中止", slowInfo.Reason);

        var (_, noneInfo) = await RunDesign(null);
        Assert.Equal(new DesignCoverInfo("placeholder", null, null, FakeDesignRunner.NoSourceReason), noneInfo);
        var (_, offInfo) = await RunDesign(new NoCoverFrameSource("已用設定停用"));
        Assert.Equal("已用設定停用", offInfo.Reason);
    }

    // ---- through the host: the setting really reaches the design bear ----

    private static async Task<JobView> WaitFor(StudioFixture fx, string id, Func<JobView, bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var job = (await fx.Client.GetFromJsonAsync<JobView>($"/api/jobs/{id}", Json))!;
            if (done(job)) return job;
            if (DateTime.UtcNow > until) throw new TimeoutException($"job {id} stuck at {job.Status}");
            await Task.Delay(20);
        }
    }

    private async Task<DesignCoverInfo> DesignThroughHost(Dictionary<string, string?> extra)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Studio:Jobs:FakeDelayMs"] = "0",
            ["Studio:Jobs:HandoffDelayMs"] = "0",
        };
        foreach (var (k, v) in extra) settings[k] = v;
        using var fx = new StudioFixture(settings: settings);
        var upload = new HttpRequestMessage(HttpMethod.Post, "/api/jobs?bear=editor-bear&name=demo.mp4") { Content = new ByteArrayContent(JobStoreBytes.Mp4()) };
        upload.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var created = await StudioFixture.Read<JobView>(await fx.Client.SendAsync(upload));
        await WaitFor(fx, created.Id, j => j.Status == JobStatus.WaitingReview);
        Assert.Equal(HttpStatusCode.Accepted, (await fx.Client.PostAsJsonAsync($"/api/jobs/{created.Id}/deliver", new { toBearId = "design-bear" })).StatusCode);
        var designed = await WaitFor(fx, created.Id, j => j is { BearId: "design-bear", Status: JobStatus.WaitingReview });
        var url = designed.Artifacts.Single(a => a.Name == FakeDesignRunner.CoverInfoName).Url;
        return JsonSerializer.Deserialize<DesignCoverInfo>(await fx.Client.GetStringAsync(url), Json)!;
    }

    [Fact]
    public async Task Cover_settings_reach_the_design_bear_in_the_running_host()
    {
        // default in tests: switched off, so the answer never depends on this machine
        var off = await DesignThroughHost([]);
        Assert.Equal("placeholder", off.FrameSource);
        Assert.Contains("停用", off.Reason);

        // on, with a fake ffmpeg set by path
        var ffmpeg = FakeFfmpeg($"cp '{FramePng()}' \"$last\"");
        var on = await DesignThroughHost(new() { ["Studio:Cover:Enabled"] = "true", ["Studio:Cover:FfmpegPath"] = ffmpeg });
        Assert.Equal("ffmpeg", on.FrameSource);
        Assert.Equal("ffmpeg version 9.9-fake Copyright (c) test", on.FfmpegVersion);

        // on, with a path that is not there: the placeholder and the reason
        var missing = await DesignThroughHost(new() { ["Studio:Cover:Enabled"] = "true", ["Studio:Cover:FfmpegPath"] = Path.Combine(_dir, "nothing", "ffmpeg") });
        Assert.Equal("placeholder", missing.FrameSource);
        Assert.Contains("不存在或不能執行", missing.Reason);
    }
}
