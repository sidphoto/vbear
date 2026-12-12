using System.Security.Cryptography;
using System.Threading.Channels;
using VBear.Core.Handoff;
using VBear.Core.Jobs;
using VBear.Data.Guard;
using VBear.Data.Jobs;

namespace VBear.Agents;

/// <summary>What <see cref="Orchestrator.DeliverAsync"/> decided.</summary>
public enum DeliverOutcome { Accepted, NotFound, WrongState, IllegalTarget }

/// <summary>
/// Takes queued jobs one at a time and runs each with the runner for the bear that holds it. A <see cref="Channel{T}"/>
/// is the queue; the stored job file is the truth, so after a restart queued jobs run again and jobs that were running
/// are marked failed. Before a runner starts, the <see cref="SpendGuard"/> must say yes. A handoff puts the job back in
/// the queue for the next bear. When the job reaches the front of the queue the sender walks (the sink says how long that
/// takes; <paramref name="walkTimeOverride"/> replaces it, for tests and demos), the job arrives, and then the receiver starts.
/// One job at a time for the whole studio: enough for now, and the point where per-bear lanes would be added later.
/// </summary>
public sealed class Orchestrator(
    JobStore store,
    IReadOnlyDictionary<string, IAgentRunner> runners,
    IOrchestratorSink sink,
    SpendGuard guard,
    TimeProvider? clock = null,
    TimeSpan? walkTimeOverride = null)
{
    private sealed record WorkItem(string JobId, string? ArrivedFrom);

    private readonly Channel<WorkItem> _queue = Channel.CreateUnbounded<WorkItem>(new UnboundedChannelOptions { SingleReader = true });
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Raised when a job fails for a reason worth logging (the host wires this to its logger).</summary>
    public Action<string, Exception?>? OnProblem { get; set; }

    public bool Enqueue(string jobId) => _queue.Writer.TryWrite(new WorkItem(jobId, null));

    /// <summary>Runs until <paramref name="ct"/> is cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        await RecoverAsync(ct);
        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(ct))
                await ProcessAsync(item.JobId, ct, item.ArrivedFrom);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    /// <summary>Queued jobs go back in the queue; jobs left Running by a stopped app cannot be trusted and become Failed.</summary>
    public async Task RecoverAsync(CancellationToken ct)
    {
        foreach (var job in store.List().Reverse()) // oldest first
        {
            if (job.Status == JobStatus.Queued) Enqueue(job.Id);
            else if (job.Status == JobStatus.Running)
                await FailAsync(job.Id, "上次執行到一半程式就結束了。", ct);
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
            _queue.Writer.TryWrite(new WorkItem(jobId, from));
        return (DeliverOutcome.Accepted, updated);
    }

    /// <summary>Runs one job to its end. Public so tests can drive the queue step by step.</summary>
    public async Task ProcessAsync(string jobId, CancellationToken ct, string? arrivedFrom = null)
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

        var request = new AgentRunRequest(job, inputPath, store.OutputDirectory(jobId), UpstreamOf(job));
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
            var reason = decision.Reason ?? "花費停損擋下這個工作。";
            var blocked = store.Update(jobId, j =>
                JobRules.CanTransition(j.Status, JobStatus.Blocked) ? JobRules.Transition(j, JobStatus.Blocked, _clock.GetUtcNow(), reason) : j);
            if (blocked is not null)
            {
                await sink.JobChangedAsync(blocked, ct);
                await sink.GuardBlockedAsync(blocked, reason, GuardKind.Spend, ct);
            }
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

    private async Task FailAsync(string jobId, string reason, CancellationToken ct)
    {
        var failed = store.Update(jobId, j =>
            JobRules.CanTransition(j.Status, JobStatus.Failed) ? JobRules.Transition(j, JobStatus.Failed, _clock.GetUtcNow(), reason) : j);
        if (failed is not null) await sink.JobChangedAsync(failed, ct);
    }
}
