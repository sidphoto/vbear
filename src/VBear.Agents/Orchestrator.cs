using System.Threading.Channels;
using VBear.Core.Jobs;
using VBear.Data.Jobs;

namespace VBear.Agents;

/// <summary>
/// Takes queued jobs one at a time and runs each with the runner for its bear. A <see cref="Channel{T}"/> is the queue;
/// the stored job file is the truth, so after a restart queued jobs run again and jobs that were running are marked failed.
/// One job at a time for the whole studio: enough for P2-b, and the point where per-bear lanes would be added later.
/// </summary>
public sealed class Orchestrator(
    JobStore store,
    IReadOnlyDictionary<string, IAgentRunner> runners,
    IOrchestratorSink sink,
    TimeProvider? clock = null)
{
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Raised when a job fails for a reason worth logging (the host wires this to its logger).</summary>
    public Action<string, Exception?>? OnProblem { get; set; }

    public bool Enqueue(string jobId) => _queue.Writer.TryWrite(jobId);

    /// <summary>Runs until <paramref name="ct"/> is cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        await RecoverAsync(ct);
        try
        {
            await foreach (var id in _queue.Reader.ReadAllAsync(ct))
                await ProcessAsync(id, ct);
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

    /// <summary>Runs one job to its end. Public so tests can drive the queue step by step.</summary>
    public async Task ProcessAsync(string jobId, CancellationToken ct)
    {
        var job = store.Get(jobId);
        if (job is null || job.Status != JobStatus.Queued) return;

        if (!runners.TryGetValue(job.BearId, out var runner))
        {
            await FailAsync(jobId, $"沒有負責 {job.BearId} 的執行器。", ct);
            return;
        }
        var inputPath = store.InputPath(job);
        if (inputPath is null)
        {
            await FailAsync(jobId, "找不到上傳的檔案。", ct);
            return;
        }
        if (!await sink.BearStartedAsync(job.BearId, ct))
        {
            await FailAsync(jobId, "熊現在不能開工（可能正在走動交接）。", ct);
            return;
        }

        var running = store.Update(jobId, j => JobRules.Transition(j, JobStatus.Running, _clock.GetUtcNow()));
        if (running is not null) await sink.JobChangedAsync(running, ct);

        try
        {
            var produced = await runner.RunAsync(new AgentRunRequest(running ?? job, inputPath, store.OutputDirectory(jobId)), ct);
            var artifacts = RegisterArtifacts(jobId, produced);
            var done = store.Update(jobId, j => JobRules.Transition(j, JobStatus.WaitingReview, _clock.GetUtcNow(), artifacts: artifacts));
            await sink.BearFinishedAsync(job.BearId, success: true, ct);
            if (done is not null) await sink.JobChangedAsync(done, ct);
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
            await sink.BearFinishedAsync(job.BearId, success: false, ct);
        }
    }

    /// <summary>Only files the runner named, with a safe name, a known type, really inside the output folder, become artifacts.</summary>
    private List<Artifact> RegisterArtifacts(string jobId, IReadOnlyList<ProducedFile> produced)
    {
        var folder = Path.GetFullPath(store.OutputDirectory(jobId));
        var list = new List<Artifact>();
        foreach (var file in produced)
        {
            if (!JobRules.IsArtifactName(file.Name)) throw new InvalidDataException("成品名稱不合法。");
            var contentType = JobRules.ContentTypeFor(file.Name) ?? throw new InvalidDataException("成品類型不支援。");
            var path = Path.GetFullPath(Path.Combine(folder, file.Name));
            var info = new FileInfo(path);
            if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !info.Exists || info.LinkTarget is not null)
                throw new InvalidDataException("成品不在輸出資料夾內。");
            if (list.Any(a => a.Name == file.Name)) continue;
            list.Add(new Artifact(file.Name, contentType, info.Length));
        }
        if (list.Count == 0) throw new InvalidDataException("執行器沒有產出任何成品。");
        return list;
    }

    private async Task FailAsync(string jobId, string reason, CancellationToken ct)
    {
        var failed = store.Update(jobId, j =>
            JobRules.CanTransition(j.Status, JobStatus.Failed) ? JobRules.Transition(j, JobStatus.Failed, _clock.GetUtcNow(), reason) : j);
        if (failed is not null) await sink.JobChangedAsync(failed, ct);
    }
}
