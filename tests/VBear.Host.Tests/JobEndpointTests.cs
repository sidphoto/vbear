using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using VBear.Core;
using VBear.Core.Bears;

namespace VBear.Host.Tests;

public class JobEndpointTests
{
    private static readonly JsonSerializerOptions Json = StudioJson.Create();

    private static StudioFixture Fixture(int delayMs = 0, long? maxBytes = null) =>
        new(settings: new Dictionary<string, string?>
        {
            ["Studio:Jobs:FakeDelayMs"] = delayMs.ToString(),
            ["Studio:Jobs:MaxUploadBytes"] = (maxBytes ?? 50_000_000).ToString(),
        });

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

    [Fact]
    public async Task Deliver_is_a_skeleton_that_answers_501_for_a_reviewed_job_and_never_changes_it()
    {
        using var fx = Fixture();
        var created = await StudioFixture.Read<JobView>(await Upload(fx, "clip.mp4", Mp4()));
        await WaitForStatus(fx, created.Id, VBear.Core.Jobs.JobStatus.WaitingReview);

        var response = await fx.Client.PostAsync($"/api/jobs/{created.Id}/deliver", null);
        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
        Assert.Equal(VBear.Core.Jobs.JobStatus.WaitingReview, (await fx.Client.GetFromJsonAsync<JobView>($"/api/jobs/{created.Id}", Json))!.Status);
        Assert.Equal(HttpStatusCode.NotFound, (await fx.Client.PostAsync("/api/jobs/job-ffffffffffff/deliver", null)).StatusCode);
    }

    [Fact]
    public async Task Deliver_on_a_job_that_is_not_waiting_for_review_is_409()
    {
        using var fx = Fixture(delayMs: 2000);
        var created = await StudioFixture.Read<JobView>(await Upload(fx, "clip.mp4", Mp4()));
        Assert.Equal(HttpStatusCode.Conflict, (await fx.Client.PostAsync($"/api/jobs/{created.Id}/deliver", null)).StatusCode);
    }

    private static string[] JobFolders(StudioFixture fx)
    {
        var root = Path.Combine(fx.Home, "jobs");
        return Directory.Exists(root) ? Directory.GetFileSystemEntries(root) : [];
    }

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
