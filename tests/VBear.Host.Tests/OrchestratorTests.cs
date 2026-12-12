using VBear.Agents;
using VBear.Core.Handoff;
using VBear.Core.Jobs;
using VBear.Data.Guard;
using VBear.Data.Jobs;
using VBear.Testing;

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
        /// <summary>What the sink answers when asked how long the sender's walk takes.</summary>
        public TimeSpan? Walk { get; set; }
        /// <summary>When set, the walk gives up as the choreographer does after waiting too long for a busy bear.</summary>
        public string? BusyBear { get; set; }
        public Task<bool> BearStartedAsync(string bearId, CancellationToken ct) { lock (Log) Log.Add($"start:{bearId}:{AllowStart}"); return Task.FromResult(AllowStart); }
        public Task BearFinishedAsync(string bearId, bool success, CancellationToken ct) { lock (Log) Log.Add($"finish:{bearId}:{success}"); return Task.CompletedTask; }
        public Task JobChangedAsync(Job job, CancellationToken ct) { lock (Log) Log.Add($"job:{job.Status}"); return Task.CompletedTask; }
        public Task HandoffRequestedAsync(Job job, string from, string to, CancellationToken ct) { lock (Log) Log.Add($"handoff:{from}>{to}"); return Task.CompletedTask; }
        public Task<TimeSpan?> HandoffDepartedAsync(Job job, string from, string to, CancellationToken ct) { lock (Log) Log.Add($"depart:{from}>{to}"); return BusyBear is { } busy ? throw new HandoffBusyException(busy) : Task.FromResult(Walk); }
        public Task HandoffArrivedAsync(Job job, string from, string to, CancellationToken ct) { lock (Log) Log.Add($"arrived:{from}>{to}"); return Task.CompletedTask; }
        public string[] Snapshot() { lock (Log) return [.. Log]; }
        public Task GuardBlockedAsync(Job job, string reason, GuardKind kind, CancellationToken ct) { lock (Log) Log.Add($"guard:{kind}"); return Task.CompletedTask; }
    }

    private sealed class LambdaRunner(Func<AgentRunRequest, Task<IReadOnlyList<ProducedFile>>> run, decimal? cost = 0m) : IAgentRunner
    {
        public int Calls;
        public decimal? EstimateCostNtd(AgentRunRequest request) => cost;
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

    private SpendGuard Guard(decimal? cap = null) => new(_home, cap);

    private Orchestrator Make(JobStore store, IAgentRunner? runner = null, SpendGuard? guard = null) =>
        new(store, new Dictionary<string, IAgentRunner> { ["editor-bear"] = runner ?? new FakeEditorRunner(TimeSpan.Zero) }, _sink, guard ?? Guard());

    /// <summary>An orchestrator with the real fake runners for every bear, as the host wires it.</summary>
    private Orchestrator MakeAll(JobStore store, SpendGuard? guard = null, TimeProvider? clock = null, TimeSpan? walkOverride = null) =>
        new(store, new Dictionary<string, IAgentRunner>
        {
            ["editor-bear"] = new FakeEditorRunner(TimeSpan.Zero),
            ["design-bear"] = new FakeDesignRunner(TimeSpan.Zero),
            ["publish-bear"] = new FakePublishRunner(TimeSpan.Zero),
            ["support-bear"] = new FakeSupportRunner(TimeSpan.Zero),
        }, _sink, guard ?? Guard(), clock, walkOverride);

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
        public decimal? EstimateCostNtd(AgentRunRequest request) => 0m;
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

    // ---- Phase 3 (P3-b): the walk is on the clock, and a bear never overwrites what it was handed ----

    private static async Task Eventually(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException(what);
            await Task.Delay(2);
        }
    }

    private async Task<(JobStore Store, Orchestrator Orch, ManualTimeProvider Clock, Job Job)> ReviewedAtEditor(TimeSpan? walkOverride = null)
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero));
        var store = new JobStore(_home);
        var job = Upload(store);
        var orch = MakeAll(store, clock: clock, walkOverride: walkOverride);
        await orch.ProcessAsync(job.Id, CancellationToken.None);
        _sink.Log.Clear();
        return (store, orch, clock, store.Get(job.Id)!);
    }

    [Fact]
    public async Task The_receiver_starts_only_when_the_walk_time_has_passed_on_the_clock()
    {
        var (store, orch, clock, job) = await ReviewedAtEditor();
        _sink.Walk = TimeSpan.FromSeconds(4);
        await orch.DeliverAsync(job.Id, "design-bear", CancellationToken.None);
        var processing = orch.ProcessAsync(job.Id, CancellationToken.None, "editor-bear");

        await clock.WaitForTimersAsync();
        Assert.Equal(["handoff:editor-bear>design-bear", "job:Queued", "depart:editor-bear>design-bear"], _sink.Snapshot());
        clock.Advance(TimeSpan.FromMilliseconds(3999));
        Assert.False(processing.IsCompleted);
        Assert.DoesNotContain("arrived:editor-bear>design-bear", _sink.Snapshot());

        clock.Advance(TimeSpan.FromMilliseconds(1));
        await processing;
        Assert.Equal(["depart:editor-bear>design-bear", "arrived:editor-bear>design-bear", "start:design-bear:True"], _sink.Snapshot().Skip(2).Take(3));
        Assert.Equal(JobStatus.WaitingReview, store.Get(job.Id)!.Status);
    }

    [Fact]
    public async Task A_configured_walk_time_replaces_the_route_time_and_zero_means_no_waiting_at_all()
    {
        var (_, orch, clock, job) = await ReviewedAtEditor(walkOverride: TimeSpan.FromMilliseconds(100));
        _sink.Walk = TimeSpan.FromSeconds(60);   // the route would take a minute
        await orch.DeliverAsync(job.Id, "design-bear", CancellationToken.None);
        var processing = orch.ProcessAsync(job.Id, CancellationToken.None, "editor-bear");
        await clock.WaitForTimersAsync();
        clock.Advance(TimeSpan.FromMilliseconds(100));
        await processing;
        Assert.Contains("arrived:editor-bear>design-bear", _sink.Snapshot());

        var (_, orch0, clock0, job0) = await ReviewedAtEditor(walkOverride: TimeSpan.Zero);
        _sink.Walk = TimeSpan.FromSeconds(60);
        await orch0.DeliverAsync(job0.Id, "design-bear", CancellationToken.None);
        await orch0.ProcessAsync(job0.Id, CancellationToken.None, "editor-bear");   // returns without the clock moving
        Assert.Equal(0, clock0.PendingTimers);
    }

    [Fact]
    public async Task A_handoff_that_gave_up_waiting_for_a_busy_bear_fails_the_job_with_a_reason_and_nobody_starts()
    {
        var (store, orch, _, job) = await ReviewedAtEditor();
        _sink.BusyBear = "design-bear";
        await orch.DeliverAsync(job.Id, "design-bear", CancellationToken.None);
        await orch.ProcessAsync(job.Id, CancellationToken.None, "editor-bear");

        var failed = store.Get(job.Id)!;
        Assert.Equal(JobStatus.Failed, failed.Status);
        Assert.Contains("design-bear", failed.Error);
        Assert.Contains("這次交接沒有送出", failed.Error);
        Assert.DoesNotContain(_sink.Snapshot(), l => l.StartsWith("start:") || l.StartsWith("arrived:"));
    }

    [Fact]
    public async Task A_handoff_with_no_walk_arrives_at_once()
    {
        var (_, orch, clock, job) = await ReviewedAtEditor();
        _sink.Walk = null;   // no route
        await orch.DeliverAsync(job.Id, "design-bear", CancellationToken.None);
        await orch.ProcessAsync(job.Id, CancellationToken.None, "editor-bear");
        Assert.Equal(0, clock.PendingTimers);
        Assert.Contains("arrived:editor-bear>design-bear", _sink.Snapshot());
    }

    [Fact]
    public async Task Handoffs_to_the_same_bear_are_served_first_come_first_served_and_the_second_walk_waits_for_the_first_job_to_finish()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero));
        var store = new JobStore(_home);
        var orch = MakeAll(store, clock: clock);
        _sink.Walk = TimeSpan.FromSeconds(2);
        using var stop = new CancellationTokenSource();
        var running = orch.RunAsync(stop.Token);

        var a = Upload(store);
        var b = Upload(store);
        orch.Enqueue(a.Id);
        orch.Enqueue(b.Id);
        await Eventually(() => store.Get(a.Id)!.Status == JobStatus.WaitingReview && store.Get(b.Id)!.Status == JobStatus.WaitingReview, "both reviewed");
        _sink.Log.Clear();

        // B is delivered right after A, before A's walk has even begun to finish.
        await orch.DeliverAsync(a.Id, "design-bear", CancellationToken.None);
        await orch.DeliverAsync(b.Id, "design-bear", CancellationToken.None);
        await clock.WaitForTimersAsync();
        Assert.Contains($"depart:editor-bear>design-bear", _sink.Snapshot());
        Assert.Equal(1, _sink.Snapshot().Count(l => l.StartsWith("depart:")));   // B is waiting its turn, not walking
        Assert.Equal(JobStatus.Queued, store.Get(b.Id)!.Status);

        clock.Advance(TimeSpan.FromSeconds(2));   // A arrives and the design bear does A
        await Eventually(() => store.Get(a.Id)!.Status == JobStatus.WaitingReview, "A done");
        await clock.WaitForTimersAsync();         // now B walks
        Assert.Equal(2, _sink.Snapshot().Count(l => l.StartsWith("depart:")));
        clock.Advance(TimeSpan.FromSeconds(2));
        await Eventually(() => store.Get(b.Id)!.Status == JobStatus.WaitingReview, "B done");

        var arrivals = _sink.Snapshot().Where(l => l.StartsWith("arrived:") || l.StartsWith("finish:design")).ToList();
        Assert.Equal(["arrived:editor-bear>design-bear", "finish:design-bear:True", "arrived:editor-bear>design-bear", "finish:design-bear:True"], arrivals);
        await stop.CancelAsync();
        await running;
    }

    [Fact]
    public async Task A_runner_that_changes_a_file_it_was_handed_fails_the_job()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        var orch = new Orchestrator(store, new Dictionary<string, IAgentRunner>
        {
            ["editor-bear"] = new FakeEditorRunner(TimeSpan.Zero),
            ["design-bear"] = new LambdaRunner(r =>
            {
                var handed = r.Files.Single(f => f.Name == "preview.mp4").Path;
                var bytes = File.ReadAllBytes(handed);
                bytes[^1] ^= 0xFF;   // same size, different content
                File.WriteAllBytes(handed, bytes);
                File.WriteAllText(Path.Combine(r.OutputDirectory, "design-result.json"), "{}");
                return Task.FromResult<IReadOnlyList<ProducedFile>>([new ProducedFile("design-result.json")]);
            }),
        }, _sink, Guard());
        await orch.ProcessAsync(job.Id, CancellationToken.None);
        await HandTo(orch, store, job.Id, "design-bear");

        var failed = store.Get(job.Id)!;
        Assert.Equal(JobStatus.Failed, failed.Status);
        Assert.Contains("InvalidDataException", failed.Error);
        Assert.Empty(failed.Artifacts);
    }

    [Fact]
    public async Task A_runner_cannot_register_a_name_an_earlier_bear_already_left_on_the_job()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        var orch = new Orchestrator(store, new Dictionary<string, IAgentRunner>
        {
            ["editor-bear"] = new FakeEditorRunner(TimeSpan.Zero),
            // names the editor's preview.mp4 as its own result, without touching the file
            ["design-bear"] = new LambdaRunner(_ => Task.FromResult<IReadOnlyList<ProducedFile>>([new ProducedFile("preview.mp4")])),
        }, _sink, Guard());
        await orch.ProcessAsync(job.Id, CancellationToken.None);
        var before = File.ReadAllBytes(store.ResolveArtifact(job.Id, "preview.mp4")!.Path);
        await HandTo(orch, store, job.Id, "design-bear");

        var failed = store.Get(job.Id)!;
        Assert.Equal(JobStatus.Failed, failed.Status);
        Assert.Empty(failed.Artifacts);
        Assert.Equal(before, File.ReadAllBytes(store.ResolveArtifact(job.Id, "preview.mp4")!.Path));
        Assert.Equal(["preview.mp4"], failed.Inherited.Select(i => i.Artifact.Name));   // still the editor's
    }

    // ---- Phase 3 (P3-a): handoff, approval lock, spend stop ----

    private async Task<Job> HandTo(Orchestrator orch, JobStore store, string jobId, string to)
    {
        var from = store.Get(jobId)!.Owner;
        var (outcome, _) = await orch.DeliverAsync(jobId, to, CancellationToken.None);
        Assert.Equal(DeliverOutcome.Accepted, outcome);
        await orch.ProcessAsync(jobId, CancellationToken.None, from);
        return store.Get(jobId)!;
    }

    [Fact]
    public async Task Deliver_hands_the_job_on_by_reference_and_the_next_bears_runner_runs()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        var orch = MakeAll(store);
        await orch.ProcessAsync(job.Id, CancellationToken.None);
        _sink.Log.Clear();

        var (outcome, queued) = await orch.DeliverAsync(job.Id, "design-bear", CancellationToken.None);
        Assert.Equal(DeliverOutcome.Accepted, outcome);
        Assert.Equal((JobStatus.Queued, "design-bear", "design"), (queued!.Status, queued.Owner, queued.CurrentStage));
        var entry = Assert.Single(queued.History);
        Assert.Equal(("editor-bear", "design-bear", "human"), (entry.From, entry.To, entry.ApprovedBy));
        Assert.Empty(queued.Artifacts);
        var carried = Assert.Single(queued.Inherited);
        Assert.Equal((job.Id, "editor-bear", "preview.mp4"), (carried.SourceJobId, carried.FromBearId, carried.Artifact.Name));
        // the big file is referenced, not copied: still the one file in output/
        Assert.Equal(["preview.mp4"], Directory.GetFiles(store.OutputDirectory(job.Id)).Select(Path.GetFileName));
        Assert.NotNull(store.ResolveArtifact(job.Id, "preview.mp4")); // and still served

        await orch.ProcessAsync(job.Id, CancellationToken.None, "editor-bear");
        var done = store.Get(job.Id)!;
        Assert.Equal(JobStatus.WaitingReview, done.Status);
        Assert.Equal(["design-cover.png", "design-carousel.json", "design-copy.json", "design-cover.json"], done.Artifacts.Select(a => a.Name));
        Assert.Equal(
            ["handoff:editor-bear>design-bear", "job:Queued", "depart:editor-bear>design-bear", "arrived:editor-bear>design-bear", "start:design-bear:True", "job:Running", "finish:design-bear:True", "job:WaitingReview"],
            _sink.Log);
        Assert.Equal(["preview.mp4"], done.Inherited.Select(i => i.Artifact.Name)); // it was handed the editor's file, by reference
        Assert.Contains("clip", File.ReadAllText(store.ResolveArtifact(job.Id, "design-copy.json")!.Path)); // and wrote its text from the video's name
    }

    [Fact]
    public async Task Deliver_refuses_a_job_that_is_not_waiting_for_review_an_edge_that_does_not_exist_and_unknown_jobs()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        var orch = MakeAll(store);

        Assert.Equal(DeliverOutcome.WrongState, (await orch.DeliverAsync(job.Id, "design-bear", CancellationToken.None)).Outcome); // still Queued
        await orch.ProcessAsync(job.Id, CancellationToken.None);
        var before = store.Get(job.Id)!;
        foreach (var bad in new[] { "support-bear", "editor-bear", "archive", "nobody", "../x" })
            Assert.Equal(DeliverOutcome.IllegalTarget, (await orch.DeliverAsync(job.Id, bad, CancellationToken.None)).Outcome);
        Assert.Equal(DeliverOutcome.NotFound, (await orch.DeliverAsync("job-ffffffffffff", "design-bear", CancellationToken.None)).Outcome);
        Assert.Equal(before.UpdatedAt, store.Get(job.Id)!.UpdatedAt); // nothing moved
        Assert.Empty(store.Get(job.Id)!.History);
    }

    [Fact]
    public async Task Publish_work_stops_at_the_approval_lock_and_cannot_be_delivered_until_approved()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        var orch = MakeAll(store);
        await orch.ProcessAsync(job.Id, CancellationToken.None);
        _sink.Log.Clear();
        var held = await HandTo(orch, store, job.Id, "publish-bear");

        Assert.Equal(JobStatus.AwaitingApproval, held.Status);
        Assert.Null(held.Approval);
        Assert.Contains("guard:Approval", _sink.Log);
        Assert.DoesNotContain(Directory.GetFiles(store.OutputDirectory(job.Id)), f => f.EndsWith("publish-plan.json"));
        Assert.Equal(DeliverOutcome.WrongState, (await orch.DeliverAsync(job.Id, "support-bear", CancellationToken.None)).Outcome);
        // the state table itself refuses the shortcuts
        Assert.Throws<InvalidJobTransitionException>(() => JobRules.Transition(held with { Status = JobStatus.Running }, JobStatus.WaitingReview, DateTimeOffset.UtcNow, artifacts: []));
        Assert.Throws<InvalidJobTransitionException>(() => JobRules.Transition(held, JobStatus.WaitingReview, DateTimeOffset.UtcNow, artifacts: []));
    }

    private async Task<(JobStore Store, Orchestrator Orch, Job Held)> HeldAtTheLock()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        var orch = MakeAll(store);
        await orch.ProcessAsync(job.Id, CancellationToken.None);
        return (store, orch, await HandTo(orch, store, job.Id, "publish-bear"));
    }

    [Fact]
    public async Task Approval_with_the_right_hash_writes_only_a_simulated_publish_plan_and_opens_delivery()
    {
        var (store, orch, held) = await HeldAtTheLock();
        var approvals = new ApprovalService(store, _sink);
        var filesBefore = Directory.GetFiles(store.OutputDirectory(held.Id)).Select(Path.GetFileName).OrderBy(n => n).ToList();

        var (outcome, approved) = await approvals.ApproveAsync(held.Id, ApprovalGate.ContentHash(held), CancellationToken.None);
        Assert.Equal(ApproveOutcome.Approved, outcome);
        Assert.Equal(JobStatus.WaitingReview, approved!.Status);
        Assert.Equal(("human", true), (approved.Approval!.ApprovedBy, approved.Approval.Simulated));
        var filesAfter = Directory.GetFiles(store.OutputDirectory(held.Id)).Select(Path.GetFileName).OrderBy(n => n).ToList();
        Assert.Equal(filesBefore.Append("publish-plan.json").OrderBy(n => n), filesAfter); // the one new file, nothing else
        var plan = System.Text.Json.JsonDocument.Parse(File.ReadAllText(store.ResolveArtifact(held.Id, "publish-plan.json")!.Path)).RootElement;
        Assert.True(plan.GetProperty("simulated").GetBoolean());
        Assert.Equal("已核准（模擬，未實際發布）", plan.GetProperty("status").GetString());
        Assert.DoesNotContain("已發布", File.ReadAllText(store.ResolveArtifact(held.Id, "publish-plan.json")!.Path));
        Assert.Equal("instagram", plan.GetProperty("platforms")[0].GetString());

        Assert.Equal(DeliverOutcome.Accepted, (await orch.DeliverAsync(held.Id, "support-bear", CancellationToken.None)).Outcome);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0000")]
    public async Task Approval_with_a_missing_or_wrong_hash_does_not_open_the_lock(string? hash)
    {
        var (store, _, held) = await HeldAtTheLock();
        _sink.Log.Clear();
        var (outcome, job) = await new ApprovalService(store, _sink).ApproveAsync(held.Id, hash, CancellationToken.None);

        Assert.Equal(ApproveOutcome.HashMismatch, outcome);
        Assert.Equal(JobStatus.AwaitingApproval, job!.Status);
        Assert.Null(store.Get(held.Id)!.Approval);
        Assert.DoesNotContain(Directory.GetFiles(store.OutputDirectory(held.Id)), f => f.EndsWith("publish-plan.json"));
        Assert.Contains("guard:Approval", _sink.Log);
    }

    [Fact]
    public async Task Approval_after_the_content_changed_on_disk_does_not_open_the_lock()
    {
        var (store, _, held) = await HeldAtTheLock();
        var hashSeenByTheHuman = ApprovalGate.ContentHash(held);
        // somebody edits the draft after the human looked at it, keeping its size
        var draft = store.ResolveArtifact(held.Id, "publish-draft.json")!.Path;
        var text = File.ReadAllText(draft);
        File.WriteAllText(draft, text.Replace("instagram", "xxxxxxxxx"));

        var (outcome, _) = await new ApprovalService(store, _sink).ApproveAsync(held.Id, hashSeenByTheHuman, CancellationToken.None);
        Assert.Equal(ApproveOutcome.ContentChanged, outcome);
        Assert.Equal(JobStatus.AwaitingApproval, store.Get(held.Id)!.Status);
    }

    [Fact]
    public async Task Approval_after_a_file_an_earlier_bear_handed_on_was_changed_does_not_open_the_lock()
    {
        var (store, _, held) = await HeldAtTheLock();
        var hashSeenByTheHuman = ApprovalGate.ContentHash(held);
        var inherited = held.Inherited.Single(i => i.Artifact.Sha256 is not null);
        var path = store.ResolveArtifact(held.Id, inherited.Artifact.Name)!.Path;
        var bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 0xFF;   // same size: the registered hash is the only thing that can tell
        File.WriteAllBytes(path, bytes);

        var (outcome, _) = await new ApprovalService(store, _sink).ApproveAsync(held.Id, hashSeenByTheHuman, CancellationToken.None);
        Assert.Equal(ApproveOutcome.ContentChanged, outcome);
        Assert.Equal(JobStatus.AwaitingApproval, store.Get(held.Id)!.Status);
        Assert.DoesNotContain(Directory.GetFiles(store.OutputDirectory(held.Id)), f => f.EndsWith("publish-plan.json"));
    }

    [Fact]
    public async Task Approval_only_works_on_a_job_waiting_at_the_lock()
    {
        var (store, _, held) = await HeldAtTheLock();
        var approvals = new ApprovalService(store, _sink);
        await approvals.ApproveAsync(held.Id, ApprovalGate.ContentHash(held), CancellationToken.None);
        Assert.Equal(ApproveOutcome.WrongState, (await approvals.ApproveAsync(held.Id, ApprovalGate.ContentHash(held), CancellationToken.None)).Outcome); // twice
        Assert.Equal(ApproveOutcome.NotFound, (await approvals.ApproveAsync("job-ffffffffffff", "x", CancellationToken.None)).Outcome);
        var plain = Upload(store);
        Assert.Equal(ApproveOutcome.WrongState, (await approvals.ApproveAsync(plain.Id, ApprovalGate.ContentHash(plain), CancellationToken.None)).Outcome); // not a publish job
    }

    [Fact]
    public void The_publish_and_approval_code_references_no_network_assemblies()
    {
        foreach (var assembly in new[] { typeof(Orchestrator).Assembly, typeof(ApprovalGate).Assembly })
        {
            var names = assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
            Assert.DoesNotContain("System.Net.Http", names);
            Assert.DoesNotContain("System.Net.Sockets", names);
            Assert.DoesNotContain("System.Net.WebClient", names);
        }
    }

    [Fact]
    public async Task The_whole_line_runs_to_the_archive_and_a_closed_job_cannot_move_again()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        var orch = MakeAll(store);
        await orch.ProcessAsync(job.Id, CancellationToken.None);
        await HandTo(orch, store, job.Id, "design-bear");
        var held = await HandTo(orch, store, job.Id, "publish-bear");
        await new ApprovalService(store, _sink).ApproveAsync(job.Id, ApprovalGate.ContentHash(held), CancellationToken.None);
        await HandTo(orch, store, job.Id, "support-bear");
        var (outcome, closed) = await orch.DeliverAsync(job.Id, "archive", CancellationToken.None);

        Assert.Equal(DeliverOutcome.Accepted, outcome);
        Assert.Equal((JobStatus.Delivered, "archived"), (closed!.Status, closed.CurrentStage));
        Assert.Equal(["design-bear", "publish-bear", "support-bear", "archive"], closed.History.Select(h => h.To));
        Assert.Equal(["editor-bear", "design-bear", "publish-bear", "support-bear"], closed.History.Select(h => h.From));
        Assert.Equal(DeliverOutcome.WrongState, (await orch.DeliverAsync(job.Id, "design-bear", CancellationToken.None)).Outcome);
        Assert.Contains("arrived:support-bear>archive", _sink.Log);
    }

    [Fact]
    public async Task A_cost_above_zero_with_no_cap_set_blocks_the_job_and_the_runner_never_runs()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        var runner = new LambdaRunner(_ => throw new InvalidOperationException("must not run"), cost: 5m);
        await Make(store, runner, Guard(cap: null)).ProcessAsync(job.Id, CancellationToken.None);

        var blocked = store.Get(job.Id)!;
        Assert.Equal(JobStatus.Blocked, blocked.Status);
        Assert.Contains("上限", blocked.Error);
        Assert.Equal(0, runner.Calls);
        Assert.Equal(["job:Blocked", "guard:Spend"], _sink.Log); // the bear never started
    }

    [Fact]
    public async Task An_unknown_cost_blocks_and_a_zero_cost_runs_and_is_written_down_as_zero()
    {
        var store = new JobStore(_home);
        var unknown = Upload(store);
        await Make(store, new LambdaRunner(_ => throw new InvalidOperationException(), cost: null)).ProcessAsync(unknown.Id, CancellationToken.None);
        Assert.Equal(JobStatus.Blocked, store.Get(unknown.Id)!.Status);

        var free = Upload(store);
        var guard = Guard();
        await Make(store, guard: guard).ProcessAsync(free.Id, CancellationToken.None);
        Assert.Equal(JobStatus.WaitingReview, store.Get(free.Id)!.Status);
        Assert.Equal(0m, guard.Today().TotalNtd);
        Assert.Contains(free.Id, File.ReadAllText(guard.LedgerPath(DateTimeOffset.UtcNow)));
    }

    [Fact]
    public async Task A_runner_whose_estimate_throws_is_treated_as_unknown_cost_and_blocked()
    {
        var store = new JobStore(_home);
        var job = Upload(store);
        await Make(store, new ThrowingEstimateRunner()).ProcessAsync(job.Id, CancellationToken.None);
        Assert.Equal(JobStatus.Blocked, store.Get(job.Id)!.Status);
    }

    private sealed class ThrowingEstimateRunner : IAgentRunner
    {
        public decimal? EstimateCostNtd(AgentRunRequest request) => throw new InvalidOperationException("cannot tell");
        public Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct) => throw new InvalidOperationException();
    }

    [Fact]
    public async Task A_job_that_would_pass_the_cap_is_blocked()
    {
        var store = new JobStore(_home);
        var guard = Guard(cap: 10m);
        var first = Upload(store);
        await Make(store, new LambdaRunner(r => { File.Copy(r.InputPath, Path.Combine(r.OutputDirectory, "preview.mp4")); return Task.FromResult<IReadOnlyList<ProducedFile>>([new ProducedFile("preview.mp4")]); }, cost: 6m), guard)
            .ProcessAsync(first.Id, CancellationToken.None);
        Assert.Equal(JobStatus.WaitingReview, store.Get(first.Id)!.Status);

        var second = Upload(store);
        await Make(store, new LambdaRunner(_ => throw new InvalidOperationException(), cost: 6m), guard).ProcessAsync(second.Id, CancellationToken.None);
        Assert.Equal(JobStatus.Blocked, store.Get(second.Id)!.Status);
        Assert.Contains("超過上限", store.Get(second.Id)!.Error);
        Assert.Equal(6m, guard.Today().TotalNtd);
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
