using VBear.Agents;
using VBear.Core.Jobs;
using VBear.Data.Jobs;

namespace VBear.Host.Tests;

public sealed class OrchestratorTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "vbear2-orch-" + Guid.NewGuid().ToString("N"));
    private readonly RecordingSink _sink = new();

    public void Dispose()
    {
        if (Directory.Exists(_home)) Directory.Delete(_home, recursive: true);
    }

    private sealed class RecordingSink : IOrchestratorSink
    {
        public List<string> Log { get; } = [];
        public bool AllowStart { get; set; } = true;
        public Task<bool> BearStartedAsync(string bearId, CancellationToken ct) { lock (Log) Log.Add($"start:{bearId}:{AllowStart}"); return Task.FromResult(AllowStart); }
        public Task BearFinishedAsync(string bearId, bool success, CancellationToken ct) { lock (Log) Log.Add($"finish:{bearId}:{success}"); return Task.CompletedTask; }
        public Task JobChangedAsync(Job job, CancellationToken ct) { lock (Log) Log.Add($"job:{job.Status}"); return Task.CompletedTask; }
    }

    private sealed class LambdaRunner(Func<AgentRunRequest, Task<IReadOnlyList<ProducedFile>>> run) : IAgentRunner
    {
        public int Calls;
        public Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return run(request);
        }
    }

    private Job Upload(JobStore store, string bearId = "editor-bear")
    {
        var upload = store.BeginUpload();
        File.WriteAllBytes(upload.TempPath, JobStoreBytes.Mp4());
        return store.Commit(upload, bearId, "clip.mp4", ".mp4");
    }

    private Orchestrator Make(JobStore store, IAgentRunner? runner = null) =>
        new(store, new Dictionary<string, IAgentRunner> { ["editor-bear"] = runner ?? new FakeEditorRunner(TimeSpan.Zero) }, _sink);

    [Fact]
    public async Task Fake_runner_takes_a_job_from_queued_to_waiting_review_with_a_registered_preview()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        await Make(store).ProcessAsync(job.Id, CancellationToken.None);

        var done = store.Get(job.Id)!;
        Assert.Equal(JobStatus.WaitingReview, done.Status);
        var artifact = Assert.Single(done.Artifacts);
        Assert.Equal(("preview.mp4", "video/mp4"), (artifact.Name, artifact.ContentType));
        var resolved = store.ResolveArtifact(job.Id, "preview.mp4")!;
        Assert.Equal(File.ReadAllBytes(store.InputPath(done)!), File.ReadAllBytes(resolved.Path));
        Assert.Equal(["start:editor-bear:True", "job:Running", "finish:editor-bear:True", "job:WaitingReview"], _sink.Log);
    }

    [Fact]
    public async Task A_runner_that_throws_fails_the_job_and_sends_the_bear_back_to_idle()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        string? problem = null;
        var orch = Make(store, new LambdaRunner(_ => throw new InvalidOperationException("secret /Users/x/path")));
        orch.OnProblem = (m, _) => problem = m;
        await orch.ProcessAsync(job.Id, CancellationToken.None);

        var failed = store.Get(job.Id)!;
        Assert.Equal(JobStatus.Failed, failed.Status);
        Assert.Contains("InvalidOperationException", failed.Error);
        Assert.DoesNotContain("/Users/x", failed.Error); // the exception text can hold paths; only its type is shown
        Assert.Contains(job.Id, problem);
        Assert.Contains("finish:editor-bear:False", _sink.Log);
    }

    [Theory]
    [InlineData("../input/source.mp4")]
    [InlineData("..")]
    [InlineData("sub/preview.mp4")]
    [InlineData("/etc/hosts")]
    [InlineData("page.html")]    // not a type a runner may produce
    [InlineData("missing.mp4")]  // named but never written
    public async Task A_runner_cannot_register_a_name_outside_output_or_a_file_that_is_not_there(string name)
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        var orch = Make(store, new LambdaRunner(r =>
        {
            File.WriteAllText(Path.Combine(r.OutputDirectory, "page.html"), "<script>alert(1)</script>");
            return Task.FromResult<IReadOnlyList<ProducedFile>>([new ProducedFile(name)]);
        }));
        await orch.ProcessAsync(job.Id, CancellationToken.None);

        var failed = store.Get(job.Id)!;
        Assert.Equal(JobStatus.Failed, failed.Status);
        Assert.Empty(failed.Artifacts);
    }

    [Fact]
    public async Task A_runner_cannot_register_a_symlink_to_a_file_elsewhere()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        var secret = Path.Combine(_home, "secret.mp4");
        File.WriteAllBytes(secret, JobStoreBytes.Mp4());
        var orch = Make(store, new LambdaRunner(r =>
        {
            File.CreateSymbolicLink(Path.Combine(r.OutputDirectory, "preview.mp4"), secret);
            return Task.FromResult<IReadOnlyList<ProducedFile>>([new ProducedFile("preview.mp4")]);
        }));
        await orch.ProcessAsync(job.Id, CancellationToken.None);
        Assert.Equal(JobStatus.Failed, store.Get(job.Id)!.Status);
    }

    [Fact]
    public async Task A_runner_with_no_output_fails_the_job()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        await Make(store, new LambdaRunner(_ => Task.FromResult<IReadOnlyList<ProducedFile>>([]))).ProcessAsync(job.Id, CancellationToken.None);
        Assert.Equal(JobStatus.Failed, store.Get(job.Id)!.Status);
    }

    [Fact]
    public async Task When_the_bear_cannot_start_the_runner_is_never_called()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        var runner = new LambdaRunner(_ => throw new InvalidOperationException("should not run"));
        _sink.AllowStart = false;
        await Make(store, runner).ProcessAsync(job.Id, CancellationToken.None);

        Assert.Equal(0, runner.Calls);
        Assert.Equal(JobStatus.Failed, store.Get(job.Id)!.Status);
        Assert.DoesNotContain(_sink.Log, l => l.StartsWith("finish"));
    }

    [Fact]
    public async Task A_job_for_a_bear_without_a_runner_fails()
    {
        var store = new JobStore(_home);
        var job = Upload(store, "design-bear");
        await Make(store).ProcessAsync(job.Id, CancellationToken.None);
        Assert.Equal(JobStatus.Failed, store.Get(job.Id)!.Status);
    }

    [Fact]
    public async Task A_job_that_is_not_queued_is_left_alone()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        var orch = Make(store);
        await orch.ProcessAsync(job.Id, CancellationToken.None);
        _sink.Log.Clear();
        await orch.ProcessAsync(job.Id, CancellationToken.None); // already WaitingReview
        await orch.ProcessAsync("job-ffffffffffff", CancellationToken.None); // unknown
        Assert.Empty(_sink.Log);
        Assert.Equal(JobStatus.WaitingReview, store.Get(job.Id)!.Status);
    }

    [Fact]
    public async Task The_queue_runs_jobs_one_at_a_time_in_the_order_they_came()
    {
        var store = new JobStore(_home);
        var first = Upload(store);
        var second = Upload(store);
        var active = 0;
        var maxActive = 0;
        var order = new List<string>();
        var runner = new LambdaRunner(async r =>
        {
            var now = Interlocked.Increment(ref active);
            maxActive = Math.Max(maxActive, now);
            lock (order) order.Add(r.Job.Id);
            await Task.Delay(50);
            File.Copy(r.InputPath, Path.Combine(r.OutputDirectory, "preview.mp4"));
            Interlocked.Decrement(ref active);
            return [new ProducedFile("preview.mp4")];
        });
        var orch = Make(store, runner);
        orch.Enqueue(first.Id);
        orch.Enqueue(second.Id);

        using var cts = new CancellationTokenSource();
        var loop = orch.RunAsync(cts.Token);
        await WaitFor(() => store.List().All(j => j.Status == JobStatus.WaitingReview));
        cts.Cancel();
        await loop;

        Assert.Equal(1, maxActive);
        Assert.Equal([first.Id, second.Id], order);
    }

    [Fact]
    public async Task After_a_restart_queued_jobs_run_again_and_running_jobs_are_failed_not_guessed()
    {
        var store = new JobStore(_home);
        var queued = Upload(store);
        var interrupted = Upload(store);
        store.Update(interrupted.Id, j => JobRules.Transition(j, JobStatus.Running, DateTimeOffset.UtcNow));
        var reviewed = Upload(store);
        store.Update(reviewed.Id, j => JobRules.Transition(j, JobStatus.Running, DateTimeOffset.UtcNow));
        store.Update(reviewed.Id, j => JobRules.Transition(j, JobStatus.WaitingReview, DateTimeOffset.UtcNow, artifacts: []));

        var orch = Make(store);
        using var cts = new CancellationTokenSource();
        var loop = orch.RunAsync(cts.Token);
        await WaitFor(() => store.Get(queued.Id)!.Status == JobStatus.WaitingReview);
        cts.Cancel();
        await loop;

        Assert.Equal(JobStatus.Failed, store.Get(interrupted.Id)!.Status);
        Assert.Contains("上次", store.Get(interrupted.Id)!.Error);
        Assert.Equal(JobStatus.WaitingReview, store.Get(reviewed.Id)!.Status); // untouched
    }

    private sealed class BlockingRunner(TaskCompletionSource started) : IAgentRunner
    {
        public async Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return [];
        }
    }

    [Fact]
    public async Task Stopping_the_app_mid_job_leaves_it_running_on_disk_for_the_next_start_to_settle()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        var started = new TaskCompletionSource();
        var orch = Make(store, new BlockingRunner(started));
        using var cts = new CancellationTokenSource();
        orch.Enqueue(job.Id);
        var loop = orch.RunAsync(cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await loop.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(JobStatus.Running, store.Get(job.Id)!.Status);   // not marked failed by a shutdown
        Assert.DoesNotContain(_sink.Log, l => l.StartsWith("finish")); // and the bear is not told it finished
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("condition not reached");
            await Task.Delay(20);
        }
    }
}

internal static class JobStoreBytes
{
    public static byte[] Mp4(int extra = 100)
    {
        var bytes = new byte[24 + extra];
        new byte[] { 0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'m', (byte)'p', (byte)'4', (byte)'2' }.CopyTo(bytes, 0);
        return bytes;
    }
}
