using VBear.Agents;
using VBear.Core.Handoff;
using VBear.Core.Jobs;
using VBear.Data.Guard;
using VBear.Data.Jobs;

namespace VBear.Host.Tests;

/// <summary>P4-a: bears work side by side, one job per bear; Blocked jobs can be run again or given up.</summary>
public sealed class ParallelOrchestratorTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "vbear2-par-" + Guid.NewGuid().ToString("N"));
    private readonly List<CancellationTokenSource> _stops = [];
    private readonly List<Task> _loops = [];

    public void Dispose()
    {
        foreach (var stop in _stops) stop.Cancel();
        try { Task.WaitAll([.. _loops], TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        if (Directory.Exists(_home)) Directory.Delete(_home, recursive: true);
    }

    private sealed class QuietSink : IOrchestratorSink
    {
        public Task<bool> BearStartedAsync(string bearId, CancellationToken ct) => Task.FromResult(true);
        public Task BearFinishedAsync(string bearId, bool success, CancellationToken ct) => Task.CompletedTask;
        public Task JobChangedAsync(Job job, CancellationToken ct) => Task.CompletedTask;
        public Task HandoffRequestedAsync(Job job, string from, string to, CancellationToken ct) => Task.CompletedTask;
        public Task<TimeSpan?> HandoffDepartedAsync(Job job, string from, string to, CancellationToken ct) => Task.FromResult<TimeSpan?>(null);
        public Task HandoffArrivedAsync(Job job, string from, string to, CancellationToken ct) => Task.CompletedTask;
        public Task GuardBlockedAsync(Job job, string reason, GuardKind kind, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>A sink the test can hold still: a bear that is not ready to work yet, or a job change that blocks until released.</summary>
    private sealed class HoldingSink : IOrchestratorSink
    {
        public Func<string, CancellationToken, Task>? WaitForBear { get; set; }
        public Func<Job, Task>? OnJobChanged { get; set; }
        public Task<bool> BearStartedAsync(string bearId, CancellationToken ct) => Task.FromResult(true);
        public Task WaitUntilBearCanWorkAsync(string bearId, CancellationToken ct) => WaitForBear?.Invoke(bearId, ct) ?? Task.CompletedTask;
        public Task BearFinishedAsync(string bearId, bool success, CancellationToken ct) => Task.CompletedTask;
        public Task JobChangedAsync(Job job, CancellationToken ct) => OnJobChanged?.Invoke(job) ?? Task.CompletedTask;
    }

    /// <summary>Holds each run open until the test lets it go, and counts how many are open at once.</summary>
    private sealed class GateRunner(SharedCounter counter, decimal? cost = 0m) : IAgentRunner
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Started;
        public decimal? Cost { get; set; } = cost;
        public void Release() => _release.TrySetResult();
        public decimal? EstimateCostNtd(AgentRunRequest request) => Cost;
        public async Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref Started);
            counter.Enter();
            try { await _release.Task.WaitAsync(ct); }
            finally { counter.Leave(); }
            File.Copy(request.InputPath, Path.Combine(request.OutputDirectory, "preview.mp4"), overwrite: true);
            return [new ProducedFile("preview.mp4")];
        }
    }

    private sealed class SharedCounter
    {
        private int _now;
        private int _max;
        public int Now => Volatile.Read(ref _now);
        public int Max => Volatile.Read(ref _max);
        public void Enter()
        {
            var n = Interlocked.Increment(ref _now);
            int seen;
            while (n > (seen = Volatile.Read(ref _max)) && Interlocked.CompareExchange(ref _max, n, seen) != seen) { }
        }
        public void Leave() => Interlocked.Decrement(ref _now);
    }

    private Job Upload(JobStore store, string bearId)
    {
        var upload = store.BeginUpload();
        File.WriteAllBytes(upload.TempPath, JobStoreBytes.Mp4());
        return store.Commit(upload, bearId, "clip.mp4", ".mp4");
    }

    private Orchestrator Start(JobStore store, Dictionary<string, IAgentRunner> runners, decimal? cap = null, int maxParallel = 4, IOrchestratorSink? sink = null)
    {
        var orch = new Orchestrator(store, runners, sink ?? new QuietSink(), new SpendGuard(_home, cap), maxParallel: maxParallel);
        var stop = new CancellationTokenSource();
        _stops.Add(stop);
        _loops.Add(Task.Run(() => orch.RunAsync(stop.Token)));
        return orch;
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("condition not reached");
            await Task.Delay(10);
        }
    }

    private static async Task Quiet() => await Task.Delay(150); // long enough for a wrongly started run to show itself

    [Fact]
    public async Task Two_jobs_on_different_bears_run_at_the_same_time()
    {
        var store = new JobStore(_home);
        var counter = new SharedCounter();
        var editor = new GateRunner(counter);
        var design = new GateRunner(counter);
        var a = Upload(store, "editor-bear");
        var b = Upload(store, "design-bear");
        var orch = Start(store, new() { ["editor-bear"] = editor, ["design-bear"] = design });
        orch.Enqueue(a.Id);
        orch.Enqueue(b.Id);

        await WaitFor(() => counter.Now == 2);
        Assert.Equal(JobStatus.Running, store.Get(a.Id)!.Status);
        Assert.Equal(JobStatus.Running, store.Get(b.Id)!.Status);

        editor.Release();
        design.Release();
        await WaitFor(() => store.Get(a.Id)!.Status == JobStatus.WaitingReview && store.Get(b.Id)!.Status == JobStatus.WaitingReview);
        Assert.Equal(2, counter.Max);
    }

    [Fact]
    public async Task Two_jobs_on_the_same_bear_take_turns_in_the_order_they_came()
    {
        var store = new JobStore(_home);
        var counter = new SharedCounter();
        var editor = new GateRunner(counter);
        var first = Upload(store, "editor-bear");
        var second = Upload(store, "editor-bear");
        var orch = Start(store, new() { ["editor-bear"] = editor });
        orch.Enqueue(first.Id);
        orch.Enqueue(second.Id);

        await WaitFor(() => editor.Started == 1);
        await Quiet();
        Assert.Equal(1, editor.Started);                                      // the second waits in the lane
        Assert.Equal(JobStatus.Running, store.Get(first.Id)!.Status);
        Assert.Equal(JobStatus.Queued, store.Get(second.Id)!.Status);

        editor.Release();                                                     // the gate stays open for the next run
        await WaitFor(() => store.Get(second.Id)!.Status == JobStatus.WaitingReview);
        Assert.Equal(1, counter.Max);                                         // never two at once on one bear
        Assert.Equal(JobStatus.WaitingReview, store.Get(first.Id)!.Status);
    }

    [Fact]
    public async Task The_parallel_limit_holds_a_third_bear_until_a_slot_is_free()
    {
        var store = new JobStore(_home);
        var counter = new SharedCounter();
        var runners = new Dictionary<string, IAgentRunner>
        {
            ["editor-bear"] = new GateRunner(counter),
            ["design-bear"] = new GateRunner(counter),
            ["support-bear"] = new GateRunner(counter),
        };
        var jobs = runners.Keys.Select(bear => Upload(store, bear)).ToArray();
        var orch = Start(store, runners, maxParallel: 2);
        Assert.Equal(2, orch.MaxParallel);
        foreach (var job in jobs) orch.Enqueue(job.Id);

        await WaitFor(() => counter.Now == 2);
        await Quiet();
        Assert.Equal(2, counter.Now);
        Assert.Equal(1, jobs.Count(j => store.Get(j.Id)!.Status == JobStatus.Queued));   // one is waiting for a slot

        ((GateRunner)runners["editor-bear"]).Release();
        ((GateRunner)runners["design-bear"]).Release();
        ((GateRunner)runners["support-bear"]).Release();
        await WaitFor(() => jobs.All(j => store.Get(j.Id)!.Status == JobStatus.WaitingReview));
        Assert.Equal(2, counter.Max);
    }

    [Fact]
    public async Task Jobs_started_together_never_spend_past_the_daily_cap()
    {
        var store = new JobStore(_home);
        var counter = new SharedCounter();
        var runners = new Dictionary<string, IAgentRunner>
        {
            ["editor-bear"] = new GateRunner(counter, cost: 4m),
            ["design-bear"] = new GateRunner(counter, cost: 4m),
            ["support-bear"] = new GateRunner(counter, cost: 4m),
        };
        var jobs = runners.Keys.Select(bear => Upload(store, bear)).ToArray();
        var orch = Start(store, runners, cap: 10m);
        foreach (var job in jobs) orch.Enqueue(job.Id);

        await WaitFor(() => jobs.Count(j => store.Get(j.Id)!.Status == JobStatus.Blocked) == 1 && counter.Now == 2);
        foreach (var runner in runners.Values) ((GateRunner)runner).Release();
        await WaitFor(() => jobs.Count(j => store.Get(j.Id)!.Status == JobStatus.WaitingReview) == 2);

        Assert.Equal(8m, new SpendGuard(_home, 10m).Today().TotalNtd);        // 4 + 4, the third (would be 12) never started
        Assert.Contains("超過上限", jobs.Select(j => store.Get(j.Id)!).Single(j => j.Status == JobStatus.Blocked).Error);
    }

    [Fact]
    public async Task A_blocked_job_runs_again_and_passes_once_the_cost_came_down()
    {
        var store = new JobStore(_home);
        var runner = new GateRunner(new SharedCounter(), cost: 5m);
        var job = Upload(store, "editor-bear");
        var orch = Start(store, new() { ["editor-bear"] = runner }, cap: 1m);
        orch.Enqueue(job.Id);
        await WaitFor(() => store.Get(job.Id)!.Status == JobStatus.Blocked);

        runner.Cost = 0m;
        runner.Release();
        var (outcome, retried) = await orch.RetryAsync(job.Id, CancellationToken.None);
        Assert.Equal(RecoverOutcome.Done, outcome);
        Assert.Equal(JobStatus.Queued, retried!.Status);
        Assert.Null(retried.Error);
        await WaitFor(() => store.Get(job.Id)!.Status == JobStatus.WaitingReview);

        var done = store.Get(job.Id)!;
        Assert.Equal(["blocked", "retried"], done.Log.Select(l => l.Kind));
        Assert.Contains("超過上限", done.Log[0].Detail);
        Assert.Equal(1, runner.Started);
    }

    [Fact]
    public async Task A_blocked_job_that_is_run_again_with_the_same_cost_is_blocked_again_and_the_log_shows_both()
    {
        var store = new JobStore(_home);
        var runner = new GateRunner(new SharedCounter(), cost: 5m);
        var job = Upload(store, "editor-bear");
        var orch = Start(store, new() { ["editor-bear"] = runner }, cap: 1m);
        orch.Enqueue(job.Id);
        await WaitFor(() => store.Get(job.Id)!.Status == JobStatus.Blocked);

        await orch.RetryAsync(job.Id, CancellationToken.None);
        await WaitFor(() => store.Get(job.Id)!.Log.Count == 3);

        var again = store.Get(job.Id)!;
        Assert.Equal(JobStatus.Blocked, again.Status);
        Assert.Equal(["blocked", "retried", "blocked"], again.Log.Select(l => l.Kind));
        Assert.Equal(0, runner.Started);                                     // the runner never ran
        Assert.Equal(0m, new SpendGuard(_home, 1m).Today().TotalNtd);
    }

    [Fact]
    public async Task A_blocked_job_can_be_given_up_and_keeps_its_history_and_reason()
    {
        var store = new JobStore(_home);
        var runner = new GateRunner(new SharedCounter(), cost: 5m);
        var job = Upload(store, "editor-bear");
        var orch = Start(store, new() { ["editor-bear"] = runner }, cap: 1m);
        orch.Enqueue(job.Id);
        await WaitFor(() => store.Get(job.Id)!.Status == JobStatus.Blocked);
        var reason = store.Get(job.Id)!.Error;

        var (outcome, cancelled) = await orch.CancelAsync(job.Id, CancellationToken.None);
        Assert.Equal(RecoverOutcome.Done, outcome);
        Assert.Equal(JobStatus.Cancelled, cancelled!.Status);
        Assert.Equal(reason, cancelled.Error);
        Assert.Equal(["blocked", "cancelled"], cancelled.Log.Select(l => l.Kind));

        // Final: it cannot be run again, given up again, or handed on.
        Assert.Equal(RecoverOutcome.WrongState, (await orch.RetryAsync(job.Id, CancellationToken.None)).Outcome);
        Assert.Equal(RecoverOutcome.WrongState, (await orch.CancelAsync(job.Id, CancellationToken.None)).Outcome);
        Assert.Equal(DeliverOutcome.WrongState, (await orch.DeliverAsync(job.Id, "design-bear", CancellationToken.None)).Outcome);
        Assert.Equal(0, runner.Started);
    }

    [Fact]
    public async Task Only_a_blocked_job_can_be_run_again_or_given_up_and_an_unknown_id_is_not_found()
    {
        var store = new JobStore(_home);
        var runner = new GateRunner(new SharedCounter());
        var job = Upload(store, "editor-bear");
        var orch = Start(store, new() { ["editor-bear"] = runner });
        orch.Enqueue(job.Id);
        await WaitFor(() => runner.Started == 1);                            // Running now

        Assert.Equal(RecoverOutcome.WrongState, (await orch.RetryAsync(job.Id, CancellationToken.None)).Outcome);
        Assert.Equal(RecoverOutcome.WrongState, (await orch.CancelAsync(job.Id, CancellationToken.None)).Outcome);
        Assert.Equal(RecoverOutcome.NotFound, (await orch.RetryAsync("job-000000000000", CancellationToken.None)).Outcome);
        Assert.Equal(RecoverOutcome.NotFound, (await orch.CancelAsync("job-000000000000", CancellationToken.None)).Outcome);
        Assert.Equal(JobStatus.Running, store.Get(job.Id)!.Status);
        runner.Release();
    }

    [Fact]
    public async Task After_the_app_restarts_blocked_and_cancelled_jobs_stay_as_they_were_and_a_raised_cap_lets_a_retry_pass()
    {
        var store = new JobStore(_home);
        var runnerA = new GateRunner(new SharedCounter(), cost: 5m);
        var blocked = Upload(store, "editor-bear");
        var given = Upload(store, "editor-bear");
        var first = Start(store, new() { ["editor-bear"] = runnerA }, cap: 1m);
        first.Enqueue(blocked.Id);
        first.Enqueue(given.Id);
        await WaitFor(() => store.Get(blocked.Id)!.Status == JobStatus.Blocked && store.Get(given.Id)!.Status == JobStatus.Blocked);
        await first.CancelAsync(given.Id, CancellationToken.None);
        foreach (var stop in _stops) stop.Cancel();                          // the app closes

        var reopened = new JobStore(_home);                                  // and opens again, with a higher cap
        var runnerB = new GateRunner(new SharedCounter(), cost: 5m);
        runnerB.Release();
        var second = Start(reopened, new() { ["editor-bear"] = runnerB }, cap: 20m);
        await Quiet();
        Assert.Equal(JobStatus.Blocked, reopened.Get(blocked.Id)!.Status);   // recovery does not run it by itself
        Assert.Equal(JobStatus.Cancelled, reopened.Get(given.Id)!.Status);
        Assert.Equal(["blocked", "cancelled"], reopened.Get(given.Id)!.Log.Select(l => l.Kind));
        Assert.Equal(0, runnerB.Started);

        await second.RetryAsync(blocked.Id, CancellationToken.None);
        await WaitFor(() => reopened.Get(blocked.Id)!.Status == JobStatus.WaitingReview);
        Assert.Equal(5m, new SpendGuard(_home, 20m).Today().TotalNtd);
        Assert.Equal(["blocked", "retried"], reopened.Get(blocked.Id)!.Log.Select(l => l.Kind));
    }
    [Fact]
    public async Task A_job_handed_in_while_the_app_is_starting_is_not_mistaken_for_a_crash_leftover_and_runs_once()
    {
        var store = new JobStore(_home);
        var leftover = Upload(store, "design-bear");                       // the last run died while this was Running
        store.Update(leftover.Id, j => JobRules.Transition(j, JobStatus.Running, DateTimeOffset.UtcNow));
        var counter = new SharedCounter();
        var editor = new GateRunner(counter);
        var fresh = Upload(store, "editor-bear");

        var recoveryHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sink = new HoldingSink { OnJobChanged = job => job.Id == leftover.Id ? recoveryHeld.Task : Task.CompletedTask };
        var orch = new Orchestrator(store, new Dictionary<string, IAgentRunner> { ["editor-bear"] = editor, ["design-bear"] = new GateRunner(counter) },
            sink, new SpendGuard(_home, null));
        Assert.True(orch.Enqueue(fresh.Id));                                // handed in before the loop even starts
        Assert.False(orch.Enqueue(fresh.Id));                               // and never queued twice
        var stop = new CancellationTokenSource();
        _stops.Add(stop);
        _loops.Add(Task.Run(() => orch.RunAsync(stop.Token)));

        await WaitFor(() => store.Get(leftover.Id)!.Status == JobStatus.Failed);   // recovery is busy telling the windows
        await Quiet();
        Assert.Equal(0, editor.Started);                                    // no lane works before recovery is done
        Assert.Equal(JobStatus.Queued, store.Get(fresh.Id)!.Status);

        recoveryHeld.SetResult();
        await WaitFor(() => editor.Started == 1);
        Assert.Equal(JobStatus.Running, store.Get(fresh.Id)!.Status);       // it was not failed as a leftover
        editor.Release();
        await WaitFor(() => store.Get(fresh.Id)!.Status == JobStatus.WaitingReview);
        Assert.Equal(1, editor.Started);                                    // the queue held it once
        Assert.Equal(JobStatus.Failed, store.Get(leftover.Id)!.Status);
    }

    [Fact]
    public async Task A_queued_job_from_before_the_restart_is_queued_by_recovery_exactly_once_even_if_it_was_also_enqueued_by_hand()
    {
        var store = new JobStore(_home);
        var editor = new GateRunner(new SharedCounter());
        var job = Upload(store, "editor-bear");
        var orch = new Orchestrator(store, new Dictionary<string, IAgentRunner> { ["editor-bear"] = editor }, new QuietSink(), new SpendGuard(_home, null));
        Assert.True(orch.Enqueue(job.Id));
        await orch.RecoverAsync(CancellationToken.None);                    // would have added it a second time
        var stop = new CancellationTokenSource();
        _stops.Add(stop);
        _loops.Add(Task.Run(() => orch.RunAsync(stop.Token)));

        await WaitFor(() => editor.Started == 1);
        editor.Release();
        await WaitFor(() => store.Get(job.Id)!.Status == JobStatus.WaitingReview);
        await Quiet();
        Assert.Equal(1, editor.Started);
    }

    [Fact]
    public async Task A_bear_that_is_still_walking_a_handoff_finishes_its_walk_before_the_new_job_is_charged_or_started()
    {
        var store = new JobStore(_home);
        var walkOver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new List<string>();
        var sink = new HoldingSink { WaitForBear = (bear, ct) => { lock (asked) asked.Add(bear); return walkOver.Task.WaitAsync(ct); } };
        var editor = new GateRunner(new SharedCounter(), cost: 3m);
        var job = Upload(store, "editor-bear");
        var orch = Start(store, new() { ["editor-bear"] = editor }, cap: 5m, sink: sink);
        orch.Enqueue(job.Id);

        await WaitFor(() => { lock (asked) return asked.Count == 1; });
        await Quiet();
        Assert.Equal(JobStatus.Queued, store.Get(job.Id)!.Status);          // waiting, not failed
        Assert.Equal(0m, new SpendGuard(_home, 5m).Today().TotalNtd);       // nothing reserved while the bear walks
        Assert.Equal(0, editor.Started);

        walkOver.SetResult();                                               // the bear sat down
        await WaitFor(() => editor.Started == 1);
        Assert.Equal(3m, new SpendGuard(_home, 5m).Today().TotalNtd);       // charged once, now
        editor.Release();
        await WaitFor(() => store.Get(job.Id)!.Status == JobStatus.WaitingReview);
    }

    [Fact]
    public async Task A_bear_that_stays_in_its_handoff_walk_too_long_fails_the_job_without_charging_anything()
    {
        var store = new JobStore(_home);
        var sink = new HoldingSink { WaitForBear = (bear, ct) => throw new HandoffBusyException(bear) };
        var editor = new GateRunner(new SharedCounter(), cost: 3m);
        var job = Upload(store, "editor-bear");
        var orch = Start(store, new() { ["editor-bear"] = editor }, cap: 5m, sink: sink);
        orch.Enqueue(job.Id);

        await WaitFor(() => store.Get(job.Id)!.Status == JobStatus.Failed);
        Assert.Contains("60 秒", store.Get(job.Id)!.Error);
        Assert.Equal(0m, new SpendGuard(_home, 5m).Today().TotalNtd);
        Assert.Equal(0, editor.Started);
    }
}
