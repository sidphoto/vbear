using System.Security.Cryptography;
using System.Threading.Channels;
using VBear.Core.Handoff;
using VBear.Core.Jobs;
using VBear.Data.Guard;
using VBear.Data.Jobs;

namespace VBear.Agents;

/// <summary>What <see cref="Orchestrator.DeliverAsync"/> decided.</summary>
public enum DeliverOutcome { Accepted, NotFound, WrongState, IllegalTarget }

/// <summary>What <see cref="Orchestrator.RetryAsync"/> and <see cref="Orchestrator.CancelAsync"/> decided.</summary>
public enum RecoverOutcome { Done, NotFound, WrongState }

/// <summary>
/// Runs queued jobs, one lane per bear (P4-a). A lane is a queue plus one worker: it takes the jobs the bear holds one at
/// a time, so a bear never does two things at once, while different bears work at the same time. At most
/// <c>maxParallel</c> runners execute together (a semaphore around the run); the rest wait their turn. The stored job file
/// is the truth, so after a restart queued jobs run again and jobs that were running are marked failed. Before a runner
/// starts, the <see cref="SpendGuard"/> must say yes; it answers under one lock and writes the estimate to the ledger
/// before it returns, so several lanes asking at the same moment can never be allowed more than the cap together
/// (the entry is the reservation; nothing is ever given back). A handoff puts the job in the receiver's lane. When the job
/// reaches the front of that lane the sender walks (the sink says how long that takes; <paramref name="walkTimeOverride"/>
/// replaces it, for tests and demos), the job arrives, and then the receiver starts. A blocked job can be run again
/// (<see cref="RetryAsync"/>: back in its lane, through the guards once more) or given up (<see cref="CancelAsync"/>).
/// </summary>
public sealed class Orchestrator(
    JobStore store,
    IReadOnlyDictionary<string, IAgentRunner> runners,
    IOrchestratorSink sink,
    SpendGuard guard,
    TimeProvider? clock = null,
    TimeSpan? walkTimeOverride = null,
    int maxParallel = Orchestrator.DefaultMaxParallel)
{
    /// <summary>One run per bear is the most that can happen, and the office has four bears.</summary>
    public const int DefaultMaxParallel = 4;

    /// <summary>Jobs whose holder has no runner share this lane; they fail at once.</summary>
    private const string UnassignedLane = "_unassigned";

    private sealed record WorkItem(string JobId, string? ArrivedFrom);

    private sealed class Lane(Channel<WorkItem> queue)
    {
        public Channel<WorkItem> Queue { get; } = queue;
        public Task? Worker { get; set; }
    }

    private readonly Dictionary<string, Lane> _lanes = new(StringComparer.Ordinal);
    private readonly object _laneGate = new();
    private readonly SemaphoreSlim _slots = new(Math.Clamp(maxParallel, 1, 64), Math.Clamp(maxParallel, 1, 64));
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private CancellationToken _runToken;
    private bool _running;
    // Jobs that sit in a lane, not yet taken by its worker; and jobs a worker is processing right now. Both are guarded by
    // _laneGate. RecoverAsync uses them so that it neither queues a job twice nor fails a job that is really running.
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> _active = new(StringComparer.Ordinal);

    /// <summary>Raised when a job fails for a reason worth logging (the host wires this to its logger).</summary>
    public Action<string, Exception?>? OnProblem { get; set; }

    /// <summary>How many runners may execute at the same moment.</summary>
    public int MaxParallel { get; } = Math.Clamp(maxParallel, 1, 64);

    /// <summary>Puts a queued job in the lane of the bear that holds it.</summary>
    public bool Enqueue(string jobId)
    {
        var job = store.Get(jobId);
        return job is not null && Write(job.Owner, new WorkItem(jobId, null));
    }

    private bool Write(string bearId, WorkItem item)
    {
        lock (_laneGate)
        {
            if (!_pending.Add(item.JobId)) return false; // already waiting in a lane: never queued twice
        }
        var lane = LaneFor(runners.ContainsKey(bearId) ? bearId : UnassignedLane);
        if (lane.Queue.Writer.TryWrite(item)) return true;
        lock (_laneGate) _pending.Remove(item.JobId);
        return false;
    }

    private Lane LaneFor(string key)
    {
        lock (_laneGate)
        {
            if (!_lanes.TryGetValue(key, out var lane))
            {
                lane = new Lane(Channel.CreateUnbounded<WorkItem>(new UnboundedChannelOptions { SingleReader = true }));
                _lanes[key] = lane;
                if (_running) lane.Worker = Task.Run(() => LaneLoopAsync(lane, _runToken));
            }
            return lane;
        }
    }

    /// <summary>
    /// Runs until <paramref name="ct"/> is cancelled. Recovery comes first and no lane worker exists until it is done, so a
    /// job that was handed in while the app was starting (it waits in its lane) can never be mistaken for one that was
    /// left Running by a crash. Jobs queued before the start are kept as they are; recovery adds only the ones missing.
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        lock (_laneGate) _runToken = ct;
        try
        {
            await RecoverAsync(ct);
            lock (_laneGate)
            {
                _running = true;
                foreach (var lane in _lanes.Values)
                    lane.Worker ??= Task.Run(() => LaneLoopAsync(lane, ct));
            }
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        Task[] workers;
        lock (_laneGate) workers = [.. _lanes.Values.Select(l => l.Worker).OfType<Task>()];
        try { await Task.WhenAll(workers); }
        catch (OperationCanceledException) { }
    }

    private async Task LaneLoopAsync(Lane lane, CancellationToken ct)
    {
        try
        {
            await foreach (var item in lane.Queue.Reader.ReadAllAsync(ct))
            {
                lock (_laneGate)
                {
                    _pending.Remove(item.JobId);
                    _active.Add(item.JobId);
                }
                try
                {
                    await ProcessAsync(item.JobId, ct, item.ArrivedFrom);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One bad job must not stop the bear's lane (or any other lane).
                    OnProblem?.Invoke($"job {item.JobId}: the lane caught an unexpected error", ex);
                    try { await FailAsync(item.JobId, "執行失敗：" + ex.GetType().Name, ct); } catch (Exception) when (!ct.IsCancellationRequested) { }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Queued jobs go back in the queue (unless they already wait in a lane); jobs left Running by a stopped app cannot be
    /// trusted and become Failed (unless a worker of this orchestrator is running them right now).
    /// </summary>
    public async Task RecoverAsync(CancellationToken ct)
    {
        foreach (var job in store.List().Reverse()) // oldest first
        {
            if (job.Status == JobStatus.Queued) Enqueue(job.Id);
            else if (job.Status == JobStatus.Running)
            {
                bool ours;
                lock (_laneGate) ours = _active.Contains(job.Id);
                if (!ours) await FailAsync(job.Id, "上次執行到一半程式就結束了。", ct);
            }
        }
    }

    /// <summary>
    /// Hands a reviewed job to the next bear. Only a job that is waiting for review, along an edge of
    /// <see cref="HandoffGraph"/>, and (for publish work) already approved, is accepted; nothing is changed otherwise.
    /// </summary>
    public async Task<(DeliverOutcome Outcome, Job? Job)> DeliverAsync(string jobId, string toBearId, CancellationToken ct)
    {
        var from = "";
        var outcome = DeliverOutcome.Accepted;
        var updated = store.Update(jobId, current =>
        {
            if (current.Status != JobStatus.WaitingReview
                || (BearRole.RequiresApprovalFor(current.Owner) && current.Approval is null))
            {
                outcome = DeliverOutcome.WrongState;
                return current;
            }
            if (!HandoffGraph.IsAllowed(current.Owner, toBearId))
            {
                outcome = DeliverOutcome.IllegalTarget;
                return current;
            }
            from = current.Owner;
            return JobRules.Handoff(current, toBearId, _clock.GetUtcNow());
        });
        if (updated is null) return (DeliverOutcome.NotFound, null);
        if (outcome != DeliverOutcome.Accepted) return (outcome, updated);

        await sink.HandoffRequestedAsync(updated, from, toBearId, ct);
        await sink.JobChangedAsync(updated, ct);
        if (toBearId == HandoffGraph.Archive)
            await sink.HandoffArrivedAsync(updated, from, toBearId, ct); // nobody to walk to
        else
            Write(toBearId, new WorkItem(jobId, from));
        return (DeliverOutcome.Accepted, updated);
    }

    /// <summary>
    /// Runs a blocked job again: it goes back to <see cref="JobStatus.Queued"/> in its bear's lane and meets the spend stop
    /// (and, for publish work, the approval lock) like any other run. It only passes when the cap was raised or the cost came down.
    /// </summary>
    public async Task<(RecoverOutcome Outcome, Job? Job)> RetryAsync(string jobId, CancellationToken ct)
    {
        var outcome = RecoverOutcome.Done;
        var updated = store.Update(jobId, current =>
        {
            if (current.Status != JobStatus.Blocked)
            {
                outcome = RecoverOutcome.WrongState;
                return current;
            }
            return JobRules.Transition(current, JobStatus.Queued, _clock.GetUtcNow());
        });
        if (updated is null) return (RecoverOutcome.NotFound, null);
        if (outcome != RecoverOutcome.Done) return (outcome, updated);
        await sink.JobChangedAsync(updated, ct);
        Write(updated.Owner, new WorkItem(jobId, null)); // already arrived: no walk this time
        return (RecoverOutcome.Done, updated);
    }

    /// <summary>Gives a blocked job up (解除). It becomes <see cref="JobStatus.Cancelled"/>, final; the reason and the log stay on the job.</summary>
    public async Task<(RecoverOutcome Outcome, Job? Job)> CancelAsync(string jobId, CancellationToken ct)
    {
        var outcome = RecoverOutcome.Done;
        var updated = store.Update(jobId, current =>
        {
            if (current.Status != JobStatus.Blocked)
            {
                outcome = RecoverOutcome.WrongState;
                return current;
            }
            return JobRules.Transition(current, JobStatus.Cancelled, _clock.GetUtcNow(), current.Error);
        });
        if (updated is null) return (RecoverOutcome.NotFound, null);
        if (outcome != RecoverOutcome.Done) return (outcome, updated);
        await sink.JobChangedAsync(updated, ct);
        return (RecoverOutcome.Done, updated);
    }

    /// <summary>Runs one job to its end. Public so tests can drive the queue step by step.</summary>
    public async Task ProcessAsync(string jobId, CancellationToken ct, string? arrivedFrom = null)
    {
        lock (_laneGate) _active.Add(jobId);
        try { await ProcessCoreAsync(jobId, ct, arrivedFrom); }
        finally { lock (_laneGate) _active.Remove(jobId); }
    }

    private async Task ProcessCoreAsync(string jobId, CancellationToken ct, string? arrivedFrom)
    {
        var job = store.Get(jobId);
        if (job is null || job.Status != JobStatus.Queued) return;
        var owner = job.Owner;

        if (!runners.TryGetValue(owner, out var runner))
        {
            await FailAsync(jobId, $"沒有負責 {owner} 的執行器。", ct);
            return;
        }
        var inputPath = store.InputPath(job);
        if (inputPath is null)
        {
            await FailAsync(jobId, "找不到上傳的檔案。", ct);
            return;
        }

        if (arrivedFrom is not null)
        {
            // The sender walks to the receiver's desk, for as long as the route takes; then the job is there.
            TimeSpan? walk;
            try { walk = await sink.HandoffDepartedAsync(job, arrivedFrom, owner, ct); }
            catch (HandoffBusyException ex)
            {
                // A bear stayed busy for too long: the job does not go on silently; it fails with the reason.
                OnProblem?.Invoke($"job {jobId}: {ex.Message}", ex);
                await FailAsync(jobId, ex.Message, ct);
                return;
            }
            var wait = walkTimeOverride ?? walk ?? TimeSpan.Zero;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, _clock, ct);
            await sink.HandoffArrivedAsync(job, arrivedFrom, owner, ct);
        }

        // At most MaxParallel runners at once; the job waits here (still Queued) for a free slot.
        await _slots.WaitAsync(ct);
        try
        {
            // A bear that is still walking a handoff finishes its walk first. This comes before the spend check on purpose:
            // nothing is reserved for a job that is only waiting for its bear to sit down.
            try { await sink.WaitUntilBearCanWorkAsync(owner, ct); }
            catch (HandoffBusyException ex)
            {
                OnProblem?.Invoke($"job {jobId}: {ex.Message}", ex);
                await FailAsync(jobId, ex.Message, ct);
                return;
            }

            var request = new AgentRunRequest(job, inputPath, store.OutputDirectory(jobId), UpstreamOf(job));
            // A runner may refuse before any money question (a real runner that is not ready, or has no usable cost estimate).
            string? refused;
            try { refused = runner.RefuseReason(request); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                OnProblem?.Invoke($"job {jobId}: refuse check failed", ex);
                refused = "執行器無法確認自己能不能執行，先擋下。";
            }
            if (refused is not null)
            {
                await BlockAsync(jobId, refused, ct);
                return;
            }

            decimal? estimate;
            try { estimate = runner.EstimateCostNtd(request); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                OnProblem?.Invoke($"job {jobId}: cost estimate failed", ex);
                estimate = null; // unknown is a no
            }
            var decision = guard.Check(jobId, owner, estimate);
            if (!decision.Allowed)
            {
                await BlockAsync(jobId, decision.Reason ?? "花費停損擋下這個工作。", ct);
                return;
            }

            if (!await sink.BearStartedAsync(owner, ct))
            {
                await FailAsync(jobId, "熊現在不能開工（可能正在走動交接）。", ct);
                return;
            }

            var running = store.Update(jobId, j => JobRules.Transition(j, JobStatus.Running, _clock.GetUtcNow()));
            if (running is not null) await sink.JobChangedAsync(running, ct);

            try
            {
                var produced = await runner.RunAsync(request with { Job = running ?? job }, ct);
                VerifyInheritedUntouched(running ?? job);
                var artifacts = RegisterArtifacts(running ?? job, produced);
                var holdForApproval = BearRole.RequiresApprovalFor(owner);
                var done = store.Update(jobId, j => JobRules.Transition(
                    j, holdForApproval ? JobStatus.AwaitingApproval : JobStatus.WaitingReview, _clock.GetUtcNow(), artifacts: artifacts));
                await sink.BearFinishedAsync(owner, success: true, ct);
                if (done is not null)
                {
                    await sink.JobChangedAsync(done, ct);
                    if (holdForApproval) await sink.GuardBlockedAsync(done, ApprovalGate.AwaitingReason, GuardKind.Approval, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // The app is stopping. The job stays Running on disk; RecoverAsync marks it Failed at the next start.
                throw;
            }
            catch (Exception ex)
            {
                OnProblem?.Invoke($"job {jobId} failed", ex);
                await FailAsync(jobId, "執行失敗：" + ex.GetType().Name, ct);
                await sink.BearFinishedAsync(owner, success: false, ct);
            }
        }
        finally
        {
            _slots.Release();
        }
    }

    /// <summary>The files earlier bears left on the job, as paths a runner may read. Only real files in the output folder are listed.</summary>
    private List<UpstreamFile> UpstreamOf(Job job)
    {
        var list = new List<UpstreamFile>();
        foreach (var i in job.Inherited)
            if (store.ResolveArtifact(job.Id, i.Artifact.Name) is { } resolved)
                list.Add(new UpstreamFile(i.Artifact.Name, resolved.Path, i.FromBearId));
        return list;
    }

    /// <summary>The files an earlier bear handed on must still be exactly what was registered; a runner that changed one fails the job.</summary>
    private void VerifyInheritedUntouched(Job job)
    {
        foreach (var inherited in job.Inherited.Where(i => i.Artifact.Sha256 is not null))
        {
            var file = store.ResolveArtifact(job.Id, inherited.Artifact.Name);
            if (file is null || Sha256Of(file.Path, file.Bytes) != inherited.Artifact.Sha256)
                throw new InvalidDataException("上一棒留下的檔案被改動了。");
        }
    }

    /// <summary>
    /// Only files the runner named, with a safe name, a known type, really inside the output folder, become artifacts.
    /// A name an earlier bear already left on the job is refused: a bear may never overwrite what it was handed.
    /// </summary>
    private List<Artifact> RegisterArtifacts(Job job, IReadOnlyList<ProducedFile> produced)
    {
        var jobId = job.Id;
        var folder = Path.GetFullPath(store.OutputDirectory(jobId));
        var list = new List<Artifact>();
        foreach (var file in produced)
        {
            if (!JobRules.IsArtifactName(file.Name)) throw new InvalidDataException("成品名稱不合法。");
            if (job.Inherited.Any(i => string.Equals(i.Artifact.Name, file.Name, StringComparison.Ordinal)))
                throw new InvalidDataException("成品名稱和上一棒留下的檔案相同，不能覆蓋。");
            var contentType = JobRules.ContentTypeFor(file.Name) ?? throw new InvalidDataException("成品類型不支援。");
            var path = Path.GetFullPath(Path.Combine(folder, file.Name));
            var info = new FileInfo(path);
            if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !info.Exists || info.LinkTarget is not null)
                throw new InvalidDataException("成品不在輸出資料夾內。");
            if (list.Any(a => a.Name == file.Name)) continue;
            list.Add(new Artifact(file.Name, contentType, info.Length, Sha256Of(path, info.Length)));
        }
        if (list.Count == 0) throw new InvalidDataException("執行器沒有產出任何成品。");
        return list;
    }

    /// <summary>Lower-case hex SHA-256 of a file up to <see cref="JobRules.HashLimitBytes"/>; null for a bigger one.</summary>
    internal static string? Sha256Of(string path, long length)
    {
        if (length > JobRules.HashLimitBytes) return null;
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>Queued → Blocked with the reason, and the same "stopped at the money gate" signal the spend stop uses. Retry and cancel work from Blocked.</summary>
    private async Task BlockAsync(string jobId, string reason, CancellationToken ct)
    {
        var blocked = store.Update(jobId, j =>
            JobRules.CanTransition(j.Status, JobStatus.Blocked) ? JobRules.Transition(j, JobStatus.Blocked, _clock.GetUtcNow(), reason) : j);
        if (blocked is null) return;
        await sink.JobChangedAsync(blocked, ct);
        await sink.GuardBlockedAsync(blocked, reason, GuardKind.Spend, ct);
    }

    private async Task FailAsync(string jobId, string reason, CancellationToken ct)
    {
        var failed = store.Update(jobId, j =>
            JobRules.CanTransition(j.Status, JobStatus.Failed) ? JobRules.Transition(j, JobStatus.Failed, _clock.GetUtcNow(), reason) : j);
        if (failed is not null) await sink.JobChangedAsync(failed, ct);
    }
}
