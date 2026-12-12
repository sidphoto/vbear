using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using VBear.Core;
using Microsoft.Extensions.DependencyInjection;
using VBear.Agents;
using VBear.Core.Bears;
using VBear.Core.Handoff;
using VBear.Core.Jobs;
using VBear.Data.Guard;

namespace VBear.Host.Tests;

public class JobEndpointTests
{
    private static readonly JsonSerializerOptions Json = StudioJson.Create();

    private static StudioFixture Fixture(int delayMs = 0, long? maxBytes = null, int handoffMs = 0, decimal? cap = null,
        Action<IServiceCollection>? services = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Studio:Jobs:FakeDelayMs"] = delayMs.ToString(),
            ["Studio:Jobs:HandoffDelayMs"] = handoffMs.ToString(),
            ["Studio:Jobs:MaxUploadBytes"] = (maxBytes ?? 50_000_000).ToString(),
        };
        if (cap is { } c) settings["Studio:Guard:DailySpendCap"] = c.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new(settings: settings, services: services);
    }

    private static byte[] Mp4(int extra = 200) => JobStoreBytes.Mp4(extra);

    private static Task<HttpResponseMessage> Upload(StudioFixture fx, string name, byte[] bytes, string bear = "editor-bear", string? origin = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/jobs?bear={bear}&name={Uri.EscapeDataString(name)}")
        {
            Content = new ByteArrayContent(bytes),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (origin is not null) request.Headers.Add("Origin", origin);
        return fx.Client.SendAsync(request);
    }

    private static async Task<JobView> WaitForStatus(StudioFixture fx, string id, VBear.Core.Jobs.JobStatus status)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var job = await fx.Client.GetFromJsonAsync<JobView>($"/api/jobs/{id}", Json);
            if (job!.Status == status) return job;
            if (DateTime.UtcNow > until) throw new TimeoutException($"job stayed {job.Status}");
            await Task.Delay(20);
        }
    }

    private static async Task<BearState> StateOf(StudioFixture fx, string id) =>
        (await fx.Client.GetFromJsonAsync<List<BearSummary>>("/api/studio/bears", Json))!.First(b => b.Id == id).State;

    [Fact]
    public async Task A_dropped_mp4_runs_the_whole_chain_and_the_preview_plays_with_range_support()
    {
        using var fx = Fixture();
        var bytes = Mp4(5000);
        var response = await Upload(fx, "我的 clip.mp4", bytes);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await StudioFixture.Read<JobView>(response);
        Assert.Equal("我的 clip.mp4", created.OriginalName);

        var done = await WaitForStatus(fx, created.Id, VBear.Core.Jobs.JobStatus.WaitingReview);
        var artifact = Assert.Single(done.Artifacts);
        Assert.Equal($"/api/jobs/{created.Id}/artifacts/preview.mp4", artifact.Url);
        Assert.Equal(BearState.WaitingReview, await StateOf(fx, "editor-bear"));

        var whole = await fx.Client.GetAsync(artifact.Url);
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal("video/mp4", whole.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", whole.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("bytes", whole.Headers.AcceptRanges.Single());
        Assert.Equal(bytes, await whole.Content.ReadAsByteArrayAsync());

        var range = new HttpRequestMessage(HttpMethod.Get, artifact.Url);
        range.Headers.Range = new RangeHeaderValue(100, 199);
        var part = await fx.Client.SendAsync(range);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal(bytes[100..200], await part.Content.ReadAsByteArrayAsync());
        Assert.Equal($"bytes 100-199/{bytes.Length}", part.Content.Headers.ContentRange!.ToString());
    }

    [Fact]
    public async Task The_bear_works_then_waits_for_review_and_the_windows_hear_about_both()
    {
        using var fx = Fixture(delayMs: 400);
        var states = new List<(string Bear, BearState State)>();
        var jobEvents = new List<VBear.Core.Jobs.JobStatus>();
        await using var hub = fx.Connect();
        hub.On<BearStateChanged>(StudioHub.BearStateChangedEvent, c => { lock (states) states.Add((c.BearId, c.State)); });
        hub.On<JobView>(StudioHub.JobChangedEvent, j => { lock (jobEvents) jobEvents.Add(j.Status); });
        await hub.StartAsync();

        var created = await StudioFixture.Read<JobView>(await Upload(fx, "clip.mp4", Mp4()));
        await Eventually(async () => await StateOf(fx, "editor-bear") == BearState.Working);
        Assert.Equal(BearState.Idle, await StateOf(fx, "design-bear")); // only the editor bear moved
        await WaitForStatus(fx, created.Id, VBear.Core.Jobs.JobStatus.WaitingReview);
        await Eventually(() => Task.FromResult(jobEvents.Contains(VBear.Core.Jobs.JobStatus.WaitingReview)));

        lock (states)
        {
            var editor = states.Where(s => s.Bear == "editor-bear").Select(s => s.State).ToList();
            Assert.Equal([BearState.Idle, BearState.Working, BearState.WaitingReview], editor);
        }
        lock (jobEvents)
            Assert.Equal([VBear.Core.Jobs.JobStatus.Queued, VBear.Core.Jobs.JobStatus.Running, VBear.Core.Jobs.JobStatus.WaitingReview], jobEvents);
    }

    [Fact]
    public async Task A_mov_is_accepted_and_served_as_quicktime()
    {
        using var fx = Fixture();
        var created = await StudioFixture.Read<JobView>(await Upload(fx, "clip.MOV", Mp4()));
        var done = await WaitForStatus(fx, created.Id, VBear.Core.Jobs.JobStatus.WaitingReview);
        var response = await fx.Client.GetAsync(done.Artifacts.Single().Url);
        Assert.Equal("video/quicktime", response.Content.Headers.ContentType!.MediaType);
    }

    [Theory]
    [InlineData("clip.avi")]
    [InlineData("clip")]
    [InlineData("clip.mp4.exe")]
    [InlineData("clip.html")]
    public async Task Other_extensions_are_415(string name)
    {
        using var fx = Fixture();
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await Upload(fx, name, Mp4())).StatusCode);
        Assert.Empty(JobFolders(fx));
    }

    [Fact]
    public async Task A_file_named_mp4_whose_content_is_not_a_video_is_415_and_leaves_nothing_behind()
    {
        using var fx = Fixture();
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 1, 2, 3, 4];
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await Upload(fx, "fake.mp4", png)).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await Upload(fx, "page.mp4", "<html><script>x</script></html>"u8.ToArray())).StatusCode);
        Assert.Empty(JobFolders(fx));
        Assert.Empty(await fx.Client.GetFromJsonAsync<List<JobView>>("/api/jobs", Json) ?? []);
    }

    [Fact]
    public async Task An_empty_upload_is_400()
    {
        using var fx = Fixture();
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(fx, "clip.mp4", [])).StatusCode);
        Assert.Empty(JobFolders(fx));
    }

    [Fact]
    public async Task An_upload_over_the_size_limit_is_413_even_when_the_length_is_not_announced()
    {
        using var fx = Fixture(maxBytes: 1000);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Upload(fx, "big.mp4", Mp4(2000))).StatusCode);

        // No Content-Length (chunked): the count while streaming is what stops it.
        var chunked = new HttpRequestMessage(HttpMethod.Post, "/api/jobs?bear=editor-bear&name=big.mp4")
        {
            Content = new StreamContent(new UnannouncedLengthStream(Mp4(5000))),
        };
        chunked.Headers.TransferEncodingChunked = true;
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await fx.Client.SendAsync(chunked)).StatusCode);
        Assert.Empty(JobFolders(fx));

        // Right at the limit still works.
        Assert.Equal(HttpStatusCode.Created, (await Upload(fx, "ok.mp4", Mp4(1000 - 24))).StatusCode);
    }

    /// <summary>A stream that hides its length, so the client cannot announce a Content-Length.</summary>
    private sealed class UnannouncedLengthStream(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Only_the_editor_bear_takes_videos_and_unknown_bears_are_404()
    {
        using var fx = Fixture();
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(fx, "clip.mp4", Mp4(), bear: "design-bear")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Upload(fx, "clip.mp4", Mp4(), bear: "no-such-bear")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Upload(fx, "clip.mp4", Mp4(), bear: "../x")).StatusCode);
        Assert.Empty(JobFolders(fx));
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("http://127.0.0.1.evil.example")]
    [InlineData("null")]
    public async Task A_page_from_another_origin_cannot_feed_a_bear(string origin)
    {
        using var fx = Fixture();
        Assert.Equal(HttpStatusCode.Forbidden, (await Upload(fx, "clip.mp4", Mp4(), origin: origin)).StatusCode);
        Assert.Empty(JobFolders(fx));
        Assert.Equal(HttpStatusCode.Created, (await Upload(fx, "clip.mp4", Mp4(), origin: "http://127.0.0.1:7788")).StatusCode);
    }

    [Theory]
    [InlineData("..%2Finput%2Fsource.mp4")]
    [InlineData("..%2Fjob.json")]
    [InlineData("%2e%2e%2fjob.json")]
    [InlineData("..%5Cjob.json")]
    [InlineData("source.mp4")]
    [InlineData("job.json")]
    [InlineData("unregistered.mp4")]
    public async Task Artifact_urls_that_climb_out_or_name_something_unregistered_are_404(string name)
    {
        using var fx = Fixture();
        var created = await StudioFixture.Read<JobView>(await Upload(fx, "clip.mp4", Mp4()));
        await WaitForStatus(fx, created.Id, VBear.Core.Jobs.JobStatus.WaitingReview);
        // An unregistered file really exists in output/ and one in input/: still not served.
        File.WriteAllBytes(Path.Combine(fx.Home, "jobs", created.Id, "output", "unregistered.mp4"), Mp4());

        var response = await fx.Client.GetAsync($"/api/jobs/{created.Id}/artifacts/{name}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("preview.mp4", (await fx.Client.GetFromJsonAsync<JobView>($"/api/jobs/{created.Id}", Json))!.Artifacts.Single().Name);
    }

    [Fact]
    public async Task Another_jobs_artifact_and_malformed_job_ids_are_404()
    {
        using var fx = Fixture();
        var a = await StudioFixture.Read<JobView>(await Upload(fx, "a.mp4", Mp4()));
        await WaitForStatus(fx, a.Id, VBear.Core.Jobs.JobStatus.WaitingReview);
        Assert.Equal(HttpStatusCode.OK, (await fx.Client.GetAsync($"/api/jobs/{a.Id}/artifacts/preview.mp4")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fx.Client.GetAsync("/api/jobs/job-ffffffffffff/artifacts/preview.mp4")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fx.Client.GetAsync("/api/jobs/..%2F..%2Fx/artifacts/preview.mp4")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fx.Client.GetAsync("/api/jobs/JOB-0123456789AB")).StatusCode);
    }

    [Fact]
    public async Task A_job_that_is_still_running_has_no_artifacts_to_fetch()
    {
        using var fx = Fixture(delayMs: 2000);
        var created = await StudioFixture.Read<JobView>(await Upload(fx, "clip.mp4", Mp4()));
        await Eventually(async () => (await fx.Client.GetFromJsonAsync<JobView>($"/api/jobs/{created.Id}", Json))!.Status == VBear.Core.Jobs.JobStatus.Running);
        Assert.Equal(HttpStatusCode.NotFound, (await fx.Client.GetAsync($"/api/jobs/{created.Id}/artifacts/preview.mp4")).StatusCode);
    }

    [Fact]
    public async Task The_job_list_is_newest_first_and_can_be_filtered_by_bear()
    {
        using var fx = Fixture();
        var first = await StudioFixture.Read<JobView>(await Upload(fx, "first.mp4", Mp4()));
        await Task.Delay(30);
        var second = await StudioFixture.Read<JobView>(await Upload(fx, "second.mp4", Mp4()));
        var all = (await fx.Client.GetFromJsonAsync<List<JobView>>("/api/jobs?bear=editor-bear", Json))!;
        Assert.Equal([second.Id, first.Id], all.Select(j => j.Id));
        Assert.Empty((await fx.Client.GetFromJsonAsync<List<JobView>>("/api/jobs?bear=design-bear", Json))!);
        Assert.Equal(HttpStatusCode.NotFound, (await fx.Client.GetAsync("/api/jobs/job-ffffffffffff")).StatusCode);
    }

    // ---------------- P3-a: handoff, approval lock, spend guard ----------------

    private static Task<HttpResponseMessage> Deliver(StudioFixture fx, string id, string? to, string? origin = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/jobs/{id}/deliver")
        {
            Content = to is null ? null : JsonContent.Create(new { toBearId = to }),
        };
        if (origin is not null) request.Headers.Add("Origin", origin);
        return fx.Client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> Approve(StudioFixture fx, string id, object? body, string? origin = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/jobs/{id}/approve")
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        if (origin is not null) request.Headers.Add("Origin", origin);
        return fx.Client.SendAsync(request);
    }

    private static async Task<JobView> Reviewed(StudioFixture fx, string name = "clip.mp4")
    {
        var created = await StudioFixture.Read<JobView>(await Upload(fx, name, Mp4()));
        return await WaitForStatus(fx, created.Id, JobStatus.WaitingReview);
    }

    private static async Task<JobView> Get(StudioFixture fx, string id) =>
        (await fx.Client.GetFromJsonAsync<JobView>($"/api/jobs/{id}", Json))!;

    private static string OutputDir(StudioFixture fx, string id) => Path.Combine(fx.Home, "jobs", id, "output");

    [Fact]
    public async Task Deliver_hands_the_job_to_the_next_bear_who_runs_it_and_the_old_file_stays_available()
    {
        using var fx = Fixture();
        var job = await Reviewed(fx);

        var response = await Deliver(fx, job.Id, "design-bear");
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        var done = await WaitForStatus(fx, job.Id, JobStatus.WaitingReview);
        await Eventually(async () => (await Get(fx, job.Id)).BearId == "design-bear" && (await Get(fx, job.Id)).Artifacts.Count == 4);
        done = await Get(fx, job.Id);
        Assert.Equal(("design-bear", "design"), (done.BearId, done.Stage));
        Assert.Equal(["design-carousel.json", "design-copy.json", "design-cover.json", "design-cover.png"], done.Artifacts.Select(a => a.Name).Order(StringComparer.Ordinal));
        var inherited = Assert.Single(done.Inherited);
        Assert.Equal(("editor-bear", "preview.mp4"), (inherited.FromBearId, inherited.Name));
        var entry = Assert.Single(done.History);
        Assert.Equal(("editor-bear", "design-bear", "human"), (entry.From, entry.To, entry.ApprovedBy));

        Assert.Equal(HttpStatusCode.OK, (await fx.Client.GetAsync(inherited.Url)).StatusCode);
        Assert.Single(await fx.Client.GetFromJsonAsync<List<JobView>>("/api/jobs?bear=design-bear", Json) ?? []);
        Assert.Empty(await fx.Client.GetFromJsonAsync<List<JobView>>("/api/jobs?bear=editor-bear", Json) ?? []);
    }

    [Fact]
    public async Task Deliver_with_no_target_an_unknown_edge_or_a_foreign_page_is_refused_and_changes_nothing()
    {
        using var fx = Fixture();
        var job = await Reviewed(fx);

        Assert.Equal(HttpStatusCode.BadRequest, (await Deliver(fx, job.Id, null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Deliver(fx, job.Id, "")).StatusCode);
        foreach (var target in new[] { "support-bear", "archive", "editor-bear", "nobody", "../x" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Deliver(fx, job.Id, target)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Deliver(fx, job.Id, "design-bear", origin: "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Deliver(fx, "job-ffffffffffff", "design-bear")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Deliver(fx, "..%2Fx", "design-bear")).StatusCode);

        var after = await Get(fx, job.Id);
        Assert.Equal((JobStatus.WaitingReview, "editor-bear"), (after.Status, after.BearId));
        Assert.Empty(after.History);
    }

    [Fact]
    public async Task Deliver_on_a_job_that_is_not_waiting_for_review_is_409()
    {
        using var fx = Fixture(delayMs: 2000);
        var created = await StudioFixture.Read<JobView>(await Upload(fx, "clip.mp4", Mp4()));
        Assert.Equal(HttpStatusCode.Conflict, (await Deliver(fx, created.Id, "design-bear")).StatusCode);
    }

    [Fact]
    public async Task A_second_deliver_of_the_same_job_is_409_once_the_first_has_moved_it()
    {
        using var fx = Fixture(handoffMs: 300);
        var job = await Reviewed(fx);
        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, job.Id, "design-bear")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Deliver(fx, job.Id, "publish-bear")).StatusCode);
        Assert.Single((await Get(fx, job.Id)).History);
    }

    [Fact]
    public async Task Publish_work_stops_at_the_lock_and_only_a_matching_hash_from_our_own_page_opens_it()
    {
        using var fx = Fixture();
        var guardEvents = new List<GuardBlocked>();
        await using var hub = fx.Connect();
        hub.On<GuardBlocked>(StudioHub.GuardBlockedEvent, g => { lock (guardEvents) guardEvents.Add(g); });
        await hub.StartAsync();

        var job = await Reviewed(fx);
        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, job.Id, "publish-bear")).StatusCode);
        var held = await WaitForStatus(fx, job.Id, JobStatus.AwaitingApproval);
        Assert.Equal("publish-bear", held.BearId);
        Assert.False(string.IsNullOrEmpty(held.ContentHash));
        Assert.Equal("publish-draft.json", held.Artifacts.Single().Name);
        Assert.Null(held.Approval);
        Assert.False(File.Exists(Path.Combine(OutputDir(fx, job.Id), ApprovalGate.PlanName)));
        await Eventually(() => Task.FromResult(guardEvents.Count == 1));
        lock (guardEvents) Assert.Equal((job.Id, GuardKind.Approval), (guardEvents[0].JobId, guardEvents[0].Kind));

        // the lock cannot be walked around
        Assert.Equal(HttpStatusCode.Conflict, (await Deliver(fx, job.Id, "support-bear")).StatusCode);
        // not confirmed / no body
        Assert.Equal(HttpStatusCode.BadRequest, (await Approve(fx, job.Id, null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Approve(fx, job.Id, new { confirm = false, contentHash = held.ContentHash })).StatusCode);
        // wrong or missing hash
        Assert.Equal(HttpStatusCode.Conflict, (await Approve(fx, job.Id, new { confirm = true, contentHash = "0000" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Approve(fx, job.Id, new { confirm = true })).StatusCode);
        // a page from another site
        Assert.Equal(HttpStatusCode.Forbidden, (await Approve(fx, job.Id, new { confirm = true, contentHash = held.ContentHash }, origin: "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Approve(fx, "job-ffffffffffff", new { confirm = true, contentHash = "x" })).StatusCode);

        var still = await Get(fx, job.Id);
        Assert.Equal(JobStatus.AwaitingApproval, still.Status);
        Assert.False(File.Exists(Path.Combine(OutputDir(fx, job.Id), ApprovalGate.PlanName)));
        // each refused hash is announced as well; the notifier sends without awaiting, so the client hears them a moment later
        await Eventually(() => Task.FromResult(Count(guardEvents) >= 3));
        Assert.True(Count(guardEvents) >= 3);
    }

    [Fact]
    public async Task Approval_with_the_right_hash_writes_only_a_simulated_plan_and_the_job_can_then_go_on_to_the_archive()
    {
        using var fx = Fixture();
        var job = await Reviewed(fx);
        await Deliver(fx, job.Id, "publish-bear");
        var held = await WaitForStatus(fx, job.Id, JobStatus.AwaitingApproval);
        var before = Directory.GetFiles(OutputDir(fx, job.Id)).Select(Path.GetFileName).Order().ToArray();

        var approved = await Approve(fx, job.Id, new { confirm = true, contentHash = held.ContentHash });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var view = await StudioFixture.Read<JobView>(approved);
        Assert.Equal(JobStatus.WaitingReview, view.Status);
        Assert.Null(view.ContentHash);
        Assert.Equal((true, "human", ApprovalGate.SimulatedLabel), (view.Approval!.Simulated, view.Approval.ApprovedBy, view.Approval.Label));
        Assert.DoesNotContain("已發布", view.Approval.Label);
        Assert.Contains("模擬", view.Approval.Label);

        var after = Directory.GetFiles(OutputDir(fx, job.Id)).Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(before.Append(ApprovalGate.PlanName).Order(), after); // exactly one new file
        var plan = File.ReadAllText(Path.Combine(OutputDir(fx, job.Id), ApprovalGate.PlanName));
        Assert.Contains("\"simulated\": true", plan.Replace("\":true", "\": true"));
        Assert.Contains(ApprovalGate.PlanName, view.Artifacts.Select(a => a.Name));

        // approving twice is not possible, and now the job can leave
        Assert.Equal(HttpStatusCode.Conflict, (await Approve(fx, job.Id, new { confirm = true, contentHash = held.ContentHash })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, job.Id, "support-bear")).StatusCode);
        await Eventually(async () => (await Get(fx, job.Id)) is { BearId: "support-bear", Status: JobStatus.WaitingReview });
        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, job.Id, "archive")).StatusCode);
        var closed = await Get(fx, job.Id);
        Assert.Equal((JobStatus.Delivered, "archived"), (closed.Status, closed.Stage));
        Assert.Equal(3, closed.History.Count);
        Assert.Equal(HttpStatusCode.Conflict, (await Deliver(fx, job.Id, "support-bear")).StatusCode);
    }

    [Fact]
    public async Task A_file_changed_on_disk_after_the_page_showed_it_does_not_open_the_lock()
    {
        using var fx = Fixture();
        var job = await Reviewed(fx);
        await Deliver(fx, job.Id, "publish-bear");
        var held = await WaitForStatus(fx, job.Id, JobStatus.AwaitingApproval);

        File.WriteAllText(Path.Combine(OutputDir(fx, job.Id), "publish-draft.json"), "{\"changed\":true}");
        Assert.Equal(HttpStatusCode.Conflict, (await Approve(fx, job.Id, new { confirm = true, contentHash = held.ContentHash })).StatusCode);
        Assert.Equal(JobStatus.AwaitingApproval, (await Get(fx, job.Id)).Status);
        Assert.False(File.Exists(Path.Combine(OutputDir(fx, job.Id), ApprovalGate.PlanName)));
    }

    [Fact]
    public async Task The_handoff_is_announced_and_the_sender_walks_then_returns_while_the_receiver_works()
    {
        using var fx = Fixture(handoffMs: 500, delayMs: 400);
        var handoffs = new List<HandoffRequested>();
        var acks = new List<HandoffAcknowledged>();
        var states = new List<(string Bear, BearState State, string? Anchor, IReadOnlyList<string>? Path)>();
        await using var hub = fx.Connect();
        hub.On<HandoffRequested>(StudioHub.HandoffRequestedEvent, h => { lock (handoffs) handoffs.Add(h); });
        hub.On<HandoffAcknowledged>(StudioHub.HandoffAcknowledgedEvent, a => { lock (acks) acks.Add(a); });
        hub.On<BearStateChanged>(StudioHub.BearStateChangedEvent, c => { lock (states) states.Add((c.BearId, c.State, c.AnchorId, c.Path)); });
        await hub.StartAsync();

        var job = await Reviewed(fx);
        lock (states) states.Clear();
        await Deliver(fx, job.Id, "design-bear");

        await Eventually(() => Task.FromResult(handoffs.Count == 1));
        lock (handoffs) Assert.Equal(("editor-bear", "design-bear", job.Id), (handoffs[0].FromBearId, handoffs[0].ToBearId, handoffs[0].JobId));
        Assert.Equal(BearState.WalkingHandoff, await StateOf(fx, "editor-bear"));
        Assert.Equal(BearState.Idle, await StateOf(fx, "design-bear")); // not there yet: the walk takes its time

        await Eventually(async () => await StateOf(fx, "design-bear") == BearState.Working);
        await Eventually(async () => await StateOf(fx, "editor-bear") == BearState.Idle);
        await Eventually(async () => await StateOf(fx, "design-bear") == BearState.WaitingReview);
        lock (states)
        {
            var sender = states.Where(s => s.Bear == "editor-bear").ToList();
            Assert.Equal([BearState.WalkingHandoff, BearState.WalkingToAnchor, BearState.Idle], sender.Select(s => s.State));
            // out along the corridors to the receiver's desk, and home along the same way
            Assert.Equal("ws-design-bear", sender[0].Anchor);
            Assert.Equal("ws-editor-bear", sender[1].Anchor);
            Assert.Equal("desk-editor-bear", sender[0].Path![0]);
            Assert.Equal("desk-design-bear", sender[0].Path![^1]);
            Assert.True(sender[0].Path!.Count > 2);
            Assert.Equal(sender[0].Path!.Reverse(), sender[1].Path);
            Assert.Equal([BearState.Working, BearState.WaitingReview], states.Where(s => s.Bear == "design-bear").Select(s => s.State));
        }
        lock (acks)
        {
            var ack = Assert.Single(acks);
            Assert.Equal((job.Id, "editor-bear", "design-bear", 2000), (ack.JobId, ack.FromBearId, ack.ToBearId, ack.DurationMs));
        }
    }

    // A runner whose estimate is above zero, to prove the spend stop is in the way before anything runs.
    private sealed class CostlyRunner : IAgentRunner
    {
        public int Runs;
        public decimal? EstimateCostNtd(AgentRunRequest request) => 5m;
        public Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref Runs);
            return Task.FromResult<IReadOnlyList<ProducedFile>>([]);
        }
    }

    private static Action<IServiceCollection> WithCostlyDesignBear(CostlyRunner runner) => services =>
        services.AddSingleton(sp =>
        {
            var clock = sp.GetRequiredService<TimeProvider>();
            var runners = new Dictionary<string, IAgentRunner>
            {
                [JobRules.BearIdForEditing] = new FakeEditorRunner(TimeSpan.Zero, clock),
                ["design-bear"] = runner,
                ["publish-bear"] = new FakePassThroughRunner("publish-bear", TimeSpan.Zero, clock),
                ["support-bear"] = new FakePassThroughRunner("support-bear", TimeSpan.Zero, clock),
            };
            return new Orchestrator(sp.GetRequiredService<VBear.Data.Jobs.JobStore>(), runners,
                sp.GetRequiredService<IOrchestratorSink>(), sp.GetRequiredService<SpendGuard>(), clock, TimeSpan.Zero);
        });

    [Fact]
    public async Task A_run_that_costs_money_with_no_cap_set_is_blocked_announced_and_never_starts()
    {
        var runner = new CostlyRunner();
        using var fx = Fixture(services: WithCostlyDesignBear(runner));
        var spendEvents = new List<GuardBlocked>();
        await using var hub = fx.Connect();
        hub.On<GuardBlocked>(StudioHub.GuardBlockedEvent, g => { lock (spendEvents) spendEvents.Add(g); });
        await hub.StartAsync();

        var job = await Reviewed(fx);
        await Deliver(fx, job.Id, "design-bear");
        var blocked = await WaitForStatus(fx, job.Id, JobStatus.Blocked);
        Assert.Contains("上限", blocked.Error);
        Assert.Equal(0, runner.Runs);
        await Eventually(() => Task.FromResult(spendEvents.Count == 1));
        lock (spendEvents) Assert.Equal((GuardKind.Spend, job.Id), (spendEvents[0].Kind, spendEvents[0].JobId));
        Assert.Equal(HttpStatusCode.Conflict, (await Deliver(fx, job.Id, "publish-bear")).StatusCode); // blocked work cannot be pushed on
        var spend = await fx.Client.GetFromJsonAsync<SpendSnapshot>("/api/guard/spend", Json);
        Assert.Equal(0m, spend!.TotalNtd);
    }

    [Fact]
    public async Task With_a_cap_the_costly_run_is_allowed_up_to_the_cap_and_the_total_shows_in_the_endpoint()
    {
        var runner = new CostlyRunner();
        using var fx = Fixture(cap: 5m, services: WithCostlyDesignBear(runner));
        var first = await Reviewed(fx, "a.mp4");
        await Deliver(fx, first.Id, "design-bear");
        await Eventually(() => Task.FromResult(runner.Runs == 1));
        var spend = (await fx.Client.GetFromJsonAsync<SpendSnapshot>("/api/guard/spend", Json))!;
        Assert.Equal((5m, 5m, "本機帳本"), (spend.TotalNtd, spend.CapNtd, spend.Source));

        var second = await Reviewed(fx, "b.mp4");
        await Deliver(fx, second.Id, "design-bear");
        var blocked = await WaitForStatus(fx, second.Id, JobStatus.Blocked);
        Assert.Contains("超過", blocked.Error);
        Assert.Equal(1, runner.Runs);
    }

    [Fact]
    public async Task The_spend_endpoint_says_not_set_and_zero_by_default_and_unknown_for_a_damaged_ledger()
    {
        using var fx = Fixture();
        var fresh = (await fx.Client.GetFromJsonAsync<SpendSnapshot>("/api/guard/spend", Json))!;
        Assert.Equal((null, 0m), (fresh.CapNtd, fresh.TotalNtd));

        var ledgers = Path.Combine(fx.Home, "ledger");
        Directory.CreateDirectory(ledgers);
        // The ledger's own idea of "today" (its file name and day rule), not the test's: a test run around midnight must not miss it.
        var guard = fx.Services.GetRequiredService<SpendGuard>();
        File.WriteAllText(guard.LedgerPath(fx.Services.GetRequiredService<TimeProvider>().GetUtcNow()), "garbage");
        var damaged = (await fx.Client.GetFromJsonAsync<SpendSnapshot>("/api/guard/spend", Json))!;
        Assert.Equal(("unknown", null), (damaged.Status, damaged.TotalNtd));
    }

    // ---------------- P2-b review follow-ups ----------------

    [Fact]
    public async Task A_range_that_starts_past_the_end_is_416_and_a_malformed_one_is_ignored()
    {
        using var fx = Fixture();
        var job = await Reviewed(fx);
        var url = job.Artifacts.Single().Url;

        var past = new HttpRequestMessage(HttpMethod.Get, url);
        past.Headers.Range = new RangeHeaderValue(10_000_000, 10_000_100);
        var refused = await fx.Client.SendAsync(past);
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, refused.StatusCode);
        Assert.Equal($"bytes */{Mp4().Length}", refused.Content.Headers.ContentRange!.ToString());

        var junk = new HttpRequestMessage(HttpMethod.Get, url);
        junk.Headers.TryAddWithoutValidation("Range", "bytes=abc-");
        Assert.Equal(HttpStatusCode.OK, (await fx.Client.SendAsync(junk)).StatusCode);
    }

    [Theory]
    [InlineData(1000L, "1000 bytes")]
    [InlineData(1500L, "1 KB")]
    [InlineData(300_000L, "292 KB")]
    public async Task The_413_message_for_a_limit_under_one_megabyte_names_bytes_or_KB_never_0_MB(long limit, string expected)
    {
        using var fx = Fixture(maxBytes: limit);
        var response = await Upload(fx, "big.mp4", Mp4((int)limit + 100));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains(expected, text);
        Assert.DoesNotContain("0 MB", text);
    }

    // ---------------- P3-c: editing the copy and the draft ----------------

    private static Task<HttpResponseMessage> Put(StudioFixture fx, string id, string name, object? body, string? origin = null, string? raw = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/jobs/{id}/artifacts/{name}")
        {
            Content = raw is not null ? new StringContent(raw, System.Text.Encoding.UTF8, "application/json") : JsonContent.Create(body),
        };
        if (origin is not null) request.Headers.Add("Origin", origin);
        return fx.Client.SendAsync(request);
    }

    private static async Task<JobView> AtDesign(StudioFixture fx)
    {
        var job = await Reviewed(fx);
        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, job.Id, "design-bear")).StatusCode);
        await Eventually(async () => (await Get(fx, job.Id)) is { BearId: "design-bear", Status: JobStatus.WaitingReview } j && j.Artifacts.Count == 4);
        return await Get(fx, job.Id);
    }

    private static string DesignCopyOnDisk(StudioFixture fx, string id) =>
        File.ReadAllText(Path.Combine(OutputDir(fx, id), FakeDesignRunner.CopyName));

    [Fact]
    public async Task The_caption_can_be_edited_while_the_design_bear_waits_and_the_saved_file_and_its_hash_follow()
    {
        using var fx = Fixture();
        var before = await AtDesign(fx);
        var oldHash = before.Artifacts.Single(a => a.Name == FakeDesignRunner.CopyName);

        var response = await Put(fx, before.Id, FakeDesignRunner.CopyName, new { caption = "  新的文案  ", hashtags = new[] { "熊", "#小黑熊", "熊" } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = await StudioFixture.Read<JobView>(response);

        var saved = JsonSerializer.Deserialize<DesignCopy>(DesignCopyOnDisk(fx, before.Id), Json)!;
        Assert.Equal(("新的文案", true), (saved.Caption, saved.Simulated));
        Assert.Equal(["#熊", "#小黑熊"], saved.Hashtags);
        var newArtifact = view.Artifacts.Single(a => a.Name == FakeDesignRunner.CopyName);
        Assert.NotEqual(oldHash.Bytes, newArtifact.Bytes);
        Assert.Equal(JobStatus.WaitingReview, view.Status);
        // the other two files are untouched
        Assert.Equal(4, view.Artifacts.Count);
        Assert.Equal(new FileInfo(Path.Combine(OutputDir(fx, before.Id), FakeDesignRunner.CopyName)).Length, newArtifact.Bytes);
    }

    [Fact]
    public async Task Only_the_two_texts_can_be_edited_and_bad_requests_change_nothing()
    {
        using var fx = Fixture();
        var job = await AtDesign(fx);
        var snapshot = DesignCopyOnDisk(fx, job.Id);

        Assert.Equal(HttpStatusCode.Forbidden, (await Put(fx, job.Id, FakeDesignRunner.CopyName, new { caption = "x" }, origin: "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(fx, "job-ffffffffffff", FakeDesignRunner.CopyName, new { caption = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(fx, "..%2Fx", FakeDesignRunner.CopyName, new { caption = "x" })).StatusCode);
        foreach (var name in new[] { "design-cover.png", "design-carousel.json", "preview.mp4", "nothing.json", "..%2Fjob.json", "%2e%2e%2f%2e%2e%2fevil.json" })
        {
            var refused = await Put(fx, job.Id, name, new { caption = "x" });
            Assert.True(refused.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound, $"{name}: {refused.StatusCode}");
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(fx, job.Id, FakeDesignRunner.CopyName, new { caption = "   " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(fx, job.Id, FakeDesignRunner.CopyName, new { caption = "ok", hashtags = new[] { "has space" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(fx, job.Id, FakeDesignRunner.CopyName, null, raw: "{ not json")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(fx, job.Id, FakeDesignRunner.CopyName, null, raw: "[1,2]")).StatusCode);
        var tooBig = await Put(fx, job.Id, FakeDesignRunner.CopyName, new { caption = new string('字', 70_000) });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooBig.StatusCode);

        Assert.Equal(snapshot, DesignCopyOnDisk(fx, job.Id));
        Assert.Empty(Directory.GetFiles(OutputDir(fx, job.Id), "*.tmp"));
    }

    [Fact]
    public async Task A_text_cannot_be_edited_by_the_wrong_bear_or_in_the_wrong_state()
    {
        using var fx = Fixture();
        var atEditor = await Reviewed(fx);
        Assert.Equal(HttpStatusCode.Conflict, (await Put(fx, atEditor.Id, FakeDesignRunner.CopyName, new { caption = "x" })).StatusCode); // the editor holds no copy
        Assert.Equal(HttpStatusCode.Conflict, (await Put(fx, atEditor.Id, ApprovalGate.DraftName, new { platforms = new[] { "instagram" } })).StatusCode);

        // after the job has moved on to the publish bear, the design copy is no longer editable
        var job = await AtDesign(fx);
        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, job.Id, "publish-bear")).StatusCode);
        await WaitForStatus(fx, job.Id, JobStatus.AwaitingApproval);
        Assert.Equal(HttpStatusCode.Conflict, (await Put(fx, job.Id, FakeDesignRunner.CopyName, new { caption = "太晚了" })).StatusCode);
    }

    [Fact]
    public async Task A_saved_file_swapped_for_a_link_or_changed_behind_our_back_is_never_written_to()
    {
        using var fx = Fixture();
        var job = await AtDesign(fx);
        var copy = Path.Combine(OutputDir(fx, job.Id), FakeDesignRunner.CopyName);

        // changed on disk after it was registered: the size no longer matches
        var original = File.ReadAllText(copy);
        File.AppendAllText(copy, "  ");
        var changed = await Put(fx, job.Id, FakeDesignRunner.CopyName, new { caption = "不該寫進去" });
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.DoesNotContain("不該寫進去", File.ReadAllText(copy));
        File.WriteAllText(copy, original);

        // replaced by a symlink to some other file: the link target must stay untouched
        var outside = Path.Combine(fx.Home, "outside.txt");
        File.WriteAllText(outside, "do not touch");
        File.Delete(copy);
        File.CreateSymbolicLink(copy, outside);
        var linked = await Put(fx, job.Id, FakeDesignRunner.CopyName, new { caption = "不該寫進去" });
        Assert.Equal(HttpStatusCode.Conflict, linked.StatusCode);
        Assert.Equal("do not touch", File.ReadAllText(outside));
        Assert.True(new FileInfo(copy).LinkTarget is not null, "the link itself was left as it was");
    }

    [Fact]
    public async Task Editing_the_draft_changes_the_content_hash_so_an_old_hash_no_longer_approves_and_the_new_one_does()
    {
        using var fx = Fixture();
        var job = await Reviewed(fx);
        await Deliver(fx, job.Id, "publish-bear");
        var held = await WaitForStatus(fx, job.Id, JobStatus.AwaitingApproval);
        var when = DateTimeOffset.UtcNow.AddDays(3);

        var edited = await Put(fx, job.Id, ApprovalGate.DraftName, new { platforms = new[] { "threads", "tiktok" }, suggestedAtUtc = when, copySummary = "改過的文案" });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var view = await StudioFixture.Read<JobView>(edited);
        Assert.Equal(JobStatus.AwaitingApproval, view.Status);
        Assert.False(string.IsNullOrEmpty(view.ContentHash));
        Assert.NotEqual(held.ContentHash, view.ContentHash);

        // what the person saw before the edit can no longer open the lock
        Assert.Equal(HttpStatusCode.Conflict, (await Approve(fx, job.Id, new { confirm = true, contentHash = held.ContentHash })).StatusCode);
        Assert.False(File.Exists(Path.Combine(OutputDir(fx, job.Id), ApprovalGate.PlanName)));

        Assert.Equal(HttpStatusCode.OK, (await Approve(fx, job.Id, new { confirm = true, contentHash = view.ContentHash })).StatusCode);
        var plan = JsonSerializer.Deserialize<PublishPlan>(File.ReadAllText(Path.Combine(OutputDir(fx, job.Id), ApprovalGate.PlanName)), Json)!;
        Assert.Equal(["tiktok", "threads"], plan.Platforms);   // the catalogue order, not the request order
        Assert.Equal("改過的文案", plan.CopySummary);
        Assert.True(plan.Simulated);

        // once approved, the draft is closed
        Assert.Equal(HttpStatusCode.Conflict, (await Put(fx, job.Id, ApprovalGate.DraftName, new { platforms = new[] { "instagram" }, suggestedAtUtc = when, copySummary = "太晚了" })).StatusCode);
    }

    [Fact]
    public async Task A_draft_with_no_platform_an_unknown_platform_or_a_past_time_is_refused()
    {
        using var fx = Fixture();
        var job = await Reviewed(fx);
        await Deliver(fx, job.Id, "publish-bear");
        var held = await WaitForStatus(fx, job.Id, JobStatus.AwaitingApproval);
        var path = Path.Combine(OutputDir(fx, job.Id), ApprovalGate.DraftName);
        var before = File.ReadAllText(path);
        var future = DateTimeOffset.UtcNow.AddDays(2);

        Assert.Equal(HttpStatusCode.BadRequest, (await Put(fx, job.Id, ApprovalGate.DraftName, new { platforms = Array.Empty<string>(), suggestedAtUtc = future, copySummary = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(fx, job.Id, ApprovalGate.DraftName, new { platforms = new[] { "facebook" }, suggestedAtUtc = future, copySummary = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(fx, job.Id, ApprovalGate.DraftName, new { platforms = new[] { "instagram" }, suggestedAtUtc = DateTimeOffset.UtcNow.AddDays(-1), copySummary = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(fx, job.Id, ApprovalGate.DraftName, new { platforms = new[] { "instagram" }, copySummary = "x" })).StatusCode);

        Assert.Equal(before, File.ReadAllText(path));
        Assert.Equal(held.ContentHash, (await Get(fx, job.Id)).ContentHash);
    }

    // ---- P4-a: a Blocked job can be run again (重跑) or given up (解除) ----

    private static StudioFixture Costly(decimal? cap, string estimate = "5", string? home = null, string? assets = null) =>
        new(home: home, assetsRoot: assets, settings: new Dictionary<string, string?>
        {
            ["Studio:Jobs:FakeDelayMs"] = "0",
            ["Studio:Jobs:HandoffDelayMs"] = "0",
            ["Studio:Jobs:FakeEstimateNtd:editor-bear"] = estimate,
            ["Studio:Guard:DailySpendCap"] = cap?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });

    private static Task<HttpResponseMessage> Post(StudioFixture fx, string id, string action, string? origin = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/jobs/{id}/{action}");
        if (origin is not null) request.Headers.Add("Origin", origin);
        return fx.Client.SendAsync(request);
    }

    private static async Task<JobView> BlockedJob(StudioFixture fx)
    {
        var created = await StudioFixture.Read<JobView>(await Upload(fx, "clip.mp4", Mp4()));
        return await WaitForStatus(fx, created.Id, JobStatus.Blocked);
    }

    [Fact]
    public async Task Retrying_a_blocked_job_is_accepted_runs_the_stop_again_and_the_log_keeps_both_blocks()
    {
        using var fx = Costly(cap: 1m);
        var blocked = await BlockedJob(fx);
        Assert.Equal(["blocked"], blocked.Log.Select(l => l.Kind));

        var response = await Post(fx, blocked.Id, "retry", origin: "http://127.0.0.1:7788");
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(JobStatus.Queued, (await StudioFixture.Read<JobView>(response)).Status);

        await Eventually(async () => (await Get(fx, blocked.Id)).Log.Count == 3);
        var again = await Get(fx, blocked.Id);
        Assert.Equal(JobStatus.Blocked, again.Status);                       // the cost is still above the cap
        Assert.Equal(["blocked", "retried", "blocked"], again.Log.Select(l => l.Kind));
        Assert.Equal(0m, (await fx.Client.GetFromJsonAsync<SpendSnapshot>("/api/guard/spend", Json))!.TotalNtd);   // the stop spent nothing
    }

    [Fact]
    public async Task Giving_up_a_blocked_job_cancels_it_for_good_and_keeps_the_reason()
    {
        using var fx = Costly(cap: 1m);
        var blocked = await BlockedJob(fx);
        await using var hub = fx.Connect();
        var seen = new List<JobView>();
        hub.On<JobView>(StudioHub.JobChangedEvent, j => { lock (seen) seen.Add(j); });
        await hub.StartAsync();

        var response = await Post(fx, blocked.Id, "cancel");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cancelled = await StudioFixture.Read<JobView>(response);
        Assert.Equal(JobStatus.Cancelled, cancelled.Status);
        Assert.Equal(blocked.Error, cancelled.Error);
        Assert.Equal(["blocked", "cancelled"], cancelled.Log.Select(l => l.Kind));
        await Eventually(() => { lock (seen) return Task.FromResult(seen.Any(j => j.Id == blocked.Id && j.Status == JobStatus.Cancelled)); });

        Assert.Equal(HttpStatusCode.Conflict, (await Post(fx, blocked.Id, "retry")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(fx, blocked.Id, "cancel")).StatusCode);
        Assert.Equal(JobStatus.Cancelled, (await Get(fx, blocked.Id)).Status);
    }

    [Fact]
    public async Task Retry_and_cancel_answer_404_for_unknown_jobs_409_for_jobs_that_are_not_blocked_and_403_for_foreign_origins()
    {
        using var fx = Fixture();
        var done = await Reviewed(fx);
        foreach (var action in new[] { "retry", "cancel" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await Post(fx, "job-000000000000", action)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await Post(fx, done.Id, action)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Post(fx, done.Id, action, origin: "https://evil.example")).StatusCode);
        }
        Assert.Equal(JobStatus.WaitingReview, (await Get(fx, done.Id)).Status);
    }

    [Fact]
    public async Task A_foreign_origin_cannot_run_or_give_up_a_blocked_job()
    {
        using var fx = Costly(cap: 1m);
        var blocked = await BlockedJob(fx);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(fx, blocked.Id, "retry", origin: "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(fx, blocked.Id, "cancel", origin: "https://evil.example")).StatusCode);
        Assert.Equal(["blocked"], (await Get(fx, blocked.Id)).Log.Select(l => l.Kind));
    }

    [Fact]
    public async Task After_the_app_restarts_a_blocked_job_is_still_blocked_and_a_higher_cap_lets_the_retry_pass()
    {
        var home = StudioFixture.NewTemp("restart-home");
        string id;
        string assets;
        using (var first = Costly(cap: 1m, home: home))
        {
            assets = first.AssetsRoot;
            id = (await BlockedJob(first)).Id;
        }
        using var second = Costly(cap: 50m, home: home, assets: assets);        // the next launch has more room
        var after = await Get(second, id);
        Assert.Equal(JobStatus.Blocked, after.Status);                           // nothing runs it by itself
        Assert.Equal(["blocked"], after.Log.Select(l => l.Kind));

        Assert.Equal(HttpStatusCode.Accepted, (await Post(second, id, "retry")).StatusCode);
        var done = await WaitForStatus(second, id, JobStatus.WaitingReview);
        Assert.Equal(["blocked", "retried"], done.Log.Select(l => l.Kind));
        Assert.Equal(5m, (await second.Client.GetFromJsonAsync<SpendSnapshot>("/api/guard/spend", Json))!.TotalNtd);
    }

    [Fact]
    public async Task A_job_given_up_before_the_app_closed_is_still_cancelled_afterwards()
    {
        var home = StudioFixture.NewTemp("restart-cancel");
        string id;
        string assets;
        using (var first = Costly(cap: 1m, home: home))
        {
            assets = first.AssetsRoot;
            id = (await BlockedJob(first)).Id;
            Assert.Equal(HttpStatusCode.OK, (await Post(first, id, "cancel")).StatusCode);
        }
        using var second = Costly(cap: 50m, home: home, assets: assets);
        await Task.Delay(150);
        var after = await Get(second, id);
        Assert.Equal(JobStatus.Cancelled, after.Status);
        Assert.Equal(["blocked", "cancelled"], after.Log.Select(l => l.Kind));
        Assert.Equal(HttpStatusCode.Conflict, (await Post(second, id, "retry")).StatusCode);
    }

    private static string[] JobFolders(StudioFixture fx)
    {
        var root = Path.Combine(fx.Home, "jobs");
        return Directory.Exists(root) ? Directory.GetFileSystemEntries(root) : [];
    }

    private static int Count(List<GuardBlocked> events) { lock (events) return events.Count; }

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!await condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("condition not reached");
            await Task.Delay(20);
        }
    }
}
