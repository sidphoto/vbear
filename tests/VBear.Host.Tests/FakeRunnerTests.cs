using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using VBear.Agents;
using VBear.Core;
using VBear.Core.Handoff;
using VBear.Core.Jobs;
using VBear.Data.Jobs;
using VBear.Testing;

namespace VBear.Host.Tests;

/// <summary>The design, publish and support stand-ins: what they write, that it is all marked simulated, and that no file name comes from a person.</summary>
public sealed class FakeRunnerTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = StudioJson.Create();
    private readonly string _home = Path.Combine(Path.GetTempPath(), "vbear2-runner-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 12, 12, 9, 30, 45, TimeSpan.Zero));

    public void Dispose()
    {
        if (Directory.Exists(_home)) Directory.Delete(_home, recursive: true);
    }

    private (AgentRunRequest Request, string JobDir) Request(string displayName, params (string Name, object Body)[] upstream)
    {
        var store = new JobStore(_home);
        var pending = store.BeginUpload();
        File.WriteAllBytes(pending.TempPath, JobStoreBytes.Mp4());
        var job = store.Commit(pending, "editor-bear", displayName, ".mp4");
        var output = store.OutputDirectory(job.Id);
        Directory.CreateDirectory(output);
        var files = new List<UpstreamFile>();
        var feed = Path.Combine(_home, "feed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(feed);
        foreach (var (name, body) in upstream)
        {
            var path = Path.Combine(feed, name);
            File.WriteAllText(path, JsonSerializer.Serialize(body, Json));
            files.Add(new UpstreamFile(name, path, "design-bear"));
        }
        return (new AgentRunRequest(job, store.InputPath(job)!, output, files), Path.Combine(store.Root, job.Id));
    }

    private static PublishDraft ReadDraft(AgentRunRequest request) =>
        JsonSerializer.Deserialize<PublishDraft>(File.ReadAllText(Path.Combine(request.OutputDirectory, ApprovalGate.DraftName)), Json)!;

    private static string[] Tree(string dir) =>
        [.. Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(dir, p)).Order(StringComparer.Ordinal)];

    // ---- design ----

    [Fact]
    public async Task The_design_bear_writes_a_valid_placeholder_cover_three_cards_and_a_simulated_caption_and_costs_nothing()
    {
        var (request, _) = Request("春日咖啡.mp4");
        var runner = new FakeDesignRunner(TimeSpan.Zero, _clock);
        Assert.Equal(0m, runner.EstimateCostNtd(request));

        var produced = await runner.RunAsync(request, CancellationToken.None);

        Assert.Equal(["design-cover.png", "design-carousel.json", "design-copy.json", "design-cover.json"], produced.Select(p => p.Name));
        Assert.Equal(produced.Select(p => p.Name).Order(StringComparer.Ordinal), Directory.GetFiles(request.OutputDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        var png = File.ReadAllBytes(Path.Combine(request.OutputDirectory, FakeDesignRunner.CoverName));
        AssertValidPng(png, PlaceholderPng.Width, PlaceholderPng.Height);

        var carousel = JsonSerializer.Deserialize<DesignCarousel>(File.ReadAllText(Path.Combine(request.OutputDirectory, FakeDesignRunner.CarouselName)), Json)!;
        Assert.True(carousel.Simulated);
        Assert.Equal(3, carousel.Cards.Count);
        Assert.All(carousel.Cards, c => Assert.False(string.IsNullOrWhiteSpace(c.Title + c.Body)));
        Assert.Contains("春日咖啡", carousel.Cards[0].Title);
        Assert.Contains("模擬", carousel.Note);

        var copy = JsonSerializer.Deserialize<DesignCopy>(File.ReadAllText(Path.Combine(request.OutputDirectory, FakeDesignRunner.CopyName)), Json)!;
        Assert.True(copy.Simulated);
        Assert.Contains("春日咖啡", copy.Caption);
        Assert.Contains("模擬", copy.Caption);
        Assert.All(copy.Hashtags, t => Assert.StartsWith("#", t));
    }

    [Theory]
    [InlineData("../../evil.mp4")]
    [InlineData("..\\..\\evil.mp4")]
    [InlineData("/etc/passwd.mp4")]
    [InlineData("a/../../b.mp4")]
    [InlineData("con\u0000.mp4")]
    public async Task A_hostile_video_name_only_ends_up_as_text_inside_the_json_never_as_a_path(string displayName)
    {
        var (request, jobDir) = Request(displayName);
        var before = Tree(_home);
        await new FakeDesignRunner(TimeSpan.Zero, _clock).RunAsync(request, CancellationToken.None);

        var created = Tree(_home).Except(before).ToArray();
        // everything new sits in this job's output folder under one of the three fixed names
        var outputRelative = Path.GetRelativePath(_home, request.OutputDirectory);
        Assert.All(created, p => Assert.StartsWith(outputRelative + Path.DirectorySeparatorChar, p));
        Assert.Equal(["design-carousel.json", "design-copy.json", "design-cover.json", "design-cover.png"], created.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(Directory.GetFiles(_home, "evil*", SearchOption.AllDirectories), _ => true);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(jobDir)!, "evil.mp4")));
    }

    [Fact]
    public async Task A_very_long_video_name_is_cut_in_the_caption()
    {
        var (request, _) = Request(new string('長', 150) + ".mp4");
        await new FakeDesignRunner(TimeSpan.Zero, _clock).RunAsync(request, CancellationToken.None);
        var copy = JsonSerializer.Deserialize<DesignCopy>(File.ReadAllText(Path.Combine(request.OutputDirectory, FakeDesignRunner.CopyName)), Json)!;
        Assert.True(copy.Caption.Length < 120);
    }

    [Fact]
    public async Task A_runner_with_a_delay_waits_on_the_clock_not_on_real_time()
    {
        var (request, _) = Request("clip.mp4");
        var run = new FakeDesignRunner(TimeSpan.FromSeconds(30), _clock).RunAsync(request, CancellationToken.None);
        await _clock.WaitForTimersAsync();
        Assert.False(run.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(4, (await run).Count);
    }

    // ---- publish ----

    [Fact]
    public async Task The_publish_bear_drafts_a_plan_for_tomorrow_on_the_hour_from_the_design_bears_caption()
    {
        var (request, _) = Request("clip.mp4", (FakeDesignRunner.CopyName, new DesignCopy(true, "好喝的咖啡", ["#咖啡", "#VBear"])));
        var runner = new FakePublishRunner(TimeSpan.Zero, _clock);
        Assert.Equal(0m, runner.EstimateCostNtd(request));

        var produced = await runner.RunAsync(request, CancellationToken.None);

        Assert.Equal(["publish-draft.json"], produced.Select(p => p.Name));
        Assert.Equal(["publish-draft.json"], Directory.GetFiles(request.OutputDirectory).Select(Path.GetFileName));
        var draft = JsonSerializer.Deserialize<PublishDraft>(File.ReadAllText(Path.Combine(request.OutputDirectory, ApprovalGate.DraftName)), Json)!;
        Assert.True(draft.Simulated);
        Assert.Equal(PublishPlatforms.Default, draft.Platforms);
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 9, 0, 0, TimeSpan.Zero), draft.SuggestedAtUtc);
        Assert.Equal("好喝的咖啡 #咖啡 #VBear", draft.CopySummary);
        Assert.False(File.Exists(Path.Combine(request.OutputDirectory, ApprovalGate.PlanName)), "the runner never writes the plan: only an approval does");
    }

    [Fact]
    public async Task The_publish_bear_without_a_caption_or_with_a_broken_one_falls_back_to_the_video_name()
    {
        var (none, _) = Request("春日咖啡.mp4");
        await new FakePublishRunner(TimeSpan.Zero, _clock).RunAsync(none, CancellationToken.None);
        Assert.Contains("春日咖啡", ReadDraft(none).CopySummary);

        var (broken, _) = Request("春日咖啡.mp4");
        var feed = Path.Combine(_home, "broken");
        Directory.CreateDirectory(feed);
        File.WriteAllText(Path.Combine(feed, FakeDesignRunner.CopyName), "{ not json");
        broken = broken with { Upstream = [new UpstreamFile(FakeDesignRunner.CopyName, Path.Combine(feed, FakeDesignRunner.CopyName), "design-bear")] };
        await new FakePublishRunner(TimeSpan.Zero, _clock).RunAsync(broken, CancellationToken.None);
        Assert.Contains("春日咖啡", ReadDraft(broken).CopySummary);
    }

    [Fact]
    public async Task The_publish_bear_does_not_follow_a_link_or_read_a_huge_upstream_file()
    {
        var (request, _) = Request("clip.mp4");
        var feed = Path.Combine(_home, "feed-x");
        Directory.CreateDirectory(feed);
        var secret = Path.Combine(feed, "secret.json");
        File.WriteAllText(secret, JsonSerializer.Serialize(new DesignCopy(true, "不該被讀到", []), Json));
        var link = Path.Combine(feed, FakeDesignRunner.CopyName);
        File.CreateSymbolicLink(link, secret);
        await new FakePublishRunner(TimeSpan.Zero, _clock).RunAsync(request with { Upstream = [new UpstreamFile(FakeDesignRunner.CopyName, link, "design-bear")] }, CancellationToken.None);
        Assert.DoesNotContain("不該被讀到", ReadDraft(request).CopySummary);

        var (big, _) = Request("clip.mp4");
        var huge = Path.Combine(feed, "huge.json");
        File.WriteAllText(huge, JsonSerializer.Serialize(new DesignCopy(true, new string('x', 200_000), []), Json));
        await new FakePublishRunner(TimeSpan.Zero, _clock).RunAsync(big with { Upstream = [new UpstreamFile(FakeDesignRunner.CopyName, huge, "design-bear")] }, CancellationToken.None);
        Assert.DoesNotContain("xxxxxxxxxx", ReadDraft(big).CopySummary);
    }

    // ---- support ----

    [Fact]
    public async Task The_support_bear_writes_rules_and_scripts_for_the_platforms_of_the_plan_and_marks_them_simulated()
    {
        var plan = new PublishPlan(["instagram", "threads"], new DateTimeOffset(2026, 12, 13, 9, 0, 0, TimeSpan.Zero), "文案", "已核准（模擬，未實際發布）", true, "human", DateTimeOffset.UnixEpoch, "h");
        var (request, _) = Request("clip.mp4", (ApprovalGate.PlanName, plan));
        var runner = new FakeSupportRunner(TimeSpan.Zero, _clock);
        Assert.Equal(0m, runner.EstimateCostNtd(request));

        var produced = await runner.RunAsync(request, CancellationToken.None);

        Assert.Equal(["support-brief.json"], produced.Select(p => p.Name));
        var brief = JsonSerializer.Deserialize<SupportBrief>(File.ReadAllText(Path.Combine(request.OutputDirectory, FakeSupportRunner.BriefName)), Json)!;
        Assert.True(brief.Simulated);
        Assert.Equal(["instagram", "threads"], brief.Platforms);
        Assert.NotEmpty(brief.Rules);
        Assert.All(brief.Rules, r => Assert.Contains(brief.Scripts, s => s.Id == r.ScriptId));
        Assert.All(brief.Scripts, s => Assert.All(s.Steps, step => Assert.Contains("模擬", step)));
        Assert.Contains("模擬", brief.Note);
    }

    [Fact]
    public async Task The_support_bear_ignores_unknown_platform_names_and_falls_back_to_the_defaults()
    {
        var plan = new PublishPlan(["myspace", "../etc"], DateTimeOffset.UnixEpoch, "文案", "x", true, "human", DateTimeOffset.UnixEpoch, "h");
        var (request, _) = Request("clip.mp4", (ApprovalGate.PlanName, plan));
        await new FakeSupportRunner(TimeSpan.Zero, _clock).RunAsync(request, CancellationToken.None);
        var brief = JsonSerializer.Deserialize<SupportBrief>(File.ReadAllText(Path.Combine(request.OutputDirectory, FakeSupportRunner.BriefName)), Json)!;
        Assert.Equal(PublishPlatforms.Default, brief.Platforms);
    }

    [Fact]
    public void None_of_the_fake_runners_references_a_network_or_process_api()
    {
        foreach (var type in new[] { typeof(FakeDesignRunner), typeof(FakePublishRunner), typeof(FakeSupportRunner), typeof(PlaceholderPng), typeof(ArtifactEditService) })
        {
            var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "VBear.Agents", type.Name + ".cs"));
            // The design runner only talks to ffmpeg through ICoverFrameSource (it is named in its comments), so "ffmpeg" is allowed there.
            var banned = type == typeof(FakeDesignRunner)
                ? new[] { "System.Net", "HttpClient", "Process.Start", "System.Diagnostics.Process", "ProcessStartInfo", "Socket" }
                : new[] { "System.Net", "HttpClient", "Process.Start", "System.Diagnostics.Process", "ProcessStartInfo", "Socket", "ffmpeg" };
            foreach (var word in banned)
                Assert.DoesNotContain(word, source.Replace("(not even ffmpeg)", "").Replace("no ffmpeg", ""), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_only_place_in_the_agents_project_that_starts_a_program_is_the_ffmpeg_cover_source()
    {
        var root = Path.Combine(RepoRoot(), "src", "VBear.Agents");
        var starters = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllText(f).Contains("ProcessStartInfo", StringComparison.Ordinal) || File.ReadAllText(f).Contains("Process.Start", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .ToList();
        Assert.Equal(["Cover/FfmpegCoverFrameSource.cs"], starters);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VBear.slnx")) && !Directory.Exists(Path.Combine(dir.FullName, "src", "VBear.Agents"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root");
    }

    /// <summary>Signature, IHDR size, every chunk's CRC, and an IDAT stream that inflates to exactly the pixel rows.</summary>
    private static void AssertValidPng(byte[] png, int width, int height)
    {
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
        var at = 8;
        var idat = new MemoryStream();
        var sawIhdr = false;
        var sawIend = false;
        while (at < png.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at, 4));
            var type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);
            var data = png.AsSpan(at + 8, length);
            var crc = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at + 8 + length, 4));
            Assert.Equal(Crc32(png.AsSpan(at + 4, 4 + length)), crc);
            if (type == "IHDR")
            {
                sawIhdr = true;
                Assert.Equal((uint)width, BinaryPrimitives.ReadUInt32BigEndian(data[..4]));
                Assert.Equal((uint)height, BinaryPrimitives.ReadUInt32BigEndian(data[4..8]));
            }
            if (type == "IDAT") idat.Write(data);
            if (type == "IEND") sawIend = true;
            at += 12 + length;
        }
        Assert.True(sawIhdr && sawIend);
        Assert.Equal(png.Length, at);
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        Assert.Equal((width * 3 + 1) * height, raw.Length);
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }
}
