using System.Text.Json;
using VBear.Core;
using VBear.Core.Handoff;
using VBear.Core.Jobs;
using VBear.Data.Jobs;

namespace VBear.Agents;

/// <summary>What <see cref="ApprovalService.ApproveAsync"/> decided.</summary>
public enum ApproveOutcome { Approved, NotFound, WrongState, HashMismatch, ContentChanged, NoDraft }

/// <summary>What <see cref="ApprovalService.RevokeAsync"/> decided.</summary>
public enum RevokeOutcome { Revoked, NotFound, WrongState, FileNotTrusted }

/// <summary>
/// Opens the approval lock for one job, once a human asks. It checks that the job is waiting at the lock, that the hash
/// they send is the hash of what is on disk right now, and then writes <c>publish-plan.json</c>, the only result, marked
/// simulated. It sends nothing anywhere: this class has no network code, and a test checks that.
/// </summary>
public sealed class ApprovalService(JobStore store, IOrchestratorSink sink, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions Json = StudioJson.Create(indented: true);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<(ApproveOutcome Outcome, Job? Job)> ApproveAsync(string jobId, string? contentHash, CancellationToken ct)
    {
        var outcome = ApproveOutcome.Approved;
        var updated = store.Update(jobId, job =>
        {
            if (job.Status != JobStatus.AwaitingApproval || !BearRole.RequiresApprovalFor(job.Owner))
            {
                outcome = ApproveOutcome.WrongState;
                return job;
            }
            if (!ApprovalGate.Matches(job, contentHash))
            {
                outcome = ApproveOutcome.HashMismatch;
                return job;
            }
            // The hash covers what was registered; the files themselves must still be what was registered.
            // That includes the files earlier bears handed on (the cover and the clip are what a human actually looked at).
            foreach (var a in job.Artifacts.Concat(job.Inherited.Select(i => i.Artifact)).Where(a => a.Sha256 is not null))
            {
                var file = store.ResolveArtifact(job.Id, a.Name);
                if (file is null || Orchestrator.Sha256Of(file.Path, file.Bytes) != a.Sha256)
                {
                    outcome = ApproveOutcome.ContentChanged;
                    return job;
                }
            }
            var draft = ReadDraft(job);
            if (draft is null)
            {
                outcome = ApproveOutcome.NoDraft;
                return job;
            }

            var now = _clock.GetUtcNow();
            var plan = ApprovalGate.Plan(draft, ApprovalGate.ContentHash(job), now);
            var planPath = Path.Combine(store.OutputDirectory(job.Id), ApprovalGate.PlanName);
            var temp = planPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(plan, Json));
            File.Move(temp, planPath, overwrite: true);
            var info = new FileInfo(planPath);
            var registered = new Artifact(ApprovalGate.PlanName, "application/json", info.Length, Orchestrator.Sha256Of(planPath, info.Length));
            var approval = new ApprovalRecord(now, ApprovalGate.ApprovedBy, plan.ContentHash, Simulated: true);
            return JobRules.Transition(job, JobStatus.WaitingReview, now,
                artifacts: [.. job.Artifacts.Where(a => a.Name != ApprovalGate.PlanName), registered], approval: approval);
        });
        if (updated is null) return (ApproveOutcome.NotFound, null);
        if (outcome == ApproveOutcome.Approved) await sink.JobChangedAsync(updated, ct);
        else if (outcome is ApproveOutcome.HashMismatch or ApproveOutcome.ContentChanged)
            await sink.GuardBlockedAsync(updated, "內容和你核准時看到的不一樣，鎖沒有打開。請重新檢視再核准。", GuardKind.Approval, ct);
        return (outcome, updated);
    }

    /// <summary>
    /// Takes an approval back, as long as the job still sits with the publish bear (not handed to the next bear, not archived).
    /// The approved <c>publish-plan.json</c> is not deleted: it is renamed to <c>publish-plan.revoked-&lt;time&gt;.json</c> and stays
    /// in the job's file list as a record. The job goes back to the approval lock; approving again needs the new content hash.
    /// The check and the change happen inside one store update, so a handoff and a revoke that arrive together cannot both win.
    /// </summary>
    public async Task<(RevokeOutcome Outcome, Job? Job)> RevokeAsync(string jobId, CancellationToken ct)
    {
        var outcome = RevokeOutcome.Revoked;
        string? movedFrom = null, movedTo = null;
        Job? updated;
        try
        {
            updated = store.Update(jobId, job =>
            {
                if (job.Status != JobStatus.WaitingReview || !BearRole.RequiresApprovalFor(job.Owner) || job.Approval is null)
                {
                    outcome = RevokeOutcome.WrongState;
                    return job;
                }
                var plan = store.ResolveArtifact(job.Id, ApprovalGate.PlanName);
                var registeredPlan = job.Artifacts.FirstOrDefault(a => a.Name == ApprovalGate.PlanName);
                if (plan is null || registeredPlan is null
                    || (registeredPlan.Sha256 is not null && Orchestrator.Sha256Of(plan.Path, plan.Bytes) != registeredPlan.Sha256))
                {
                    outcome = RevokeOutcome.FileNotTrusted;
                    return job;
                }
                var now = _clock.GetUtcNow();
                var dir = store.OutputDirectory(job.Id);
                var stamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff'Z'", System.Globalization.CultureInfo.InvariantCulture);
                var name = $"{ApprovalGate.RevokedPlanPrefix}{stamp}.json";
                for (var n = 2; File.Exists(Path.Combine(dir, name)) || job.Artifacts.Any(a => a.Name == name); n++)
                    name = $"{ApprovalGate.RevokedPlanPrefix}{stamp}-{n}.json";
                var target = Path.Combine(dir, name);
                File.Move(plan.Path, target, overwrite: false);
                movedFrom = plan.Path;
                movedTo = target;
                var info = new FileInfo(target);
                var record = new Artifact(name, "application/json", info.Length, Orchestrator.Sha256Of(target, info.Length));
                var hash = job.Approval.ContentHash;
                var detail = $"收回了對內容摘要 {(hash.Length > 12 ? hash[..12] : hash)} 的核准；原來的發布計畫改存成 {name}。";
                return JobRules.Revoke(job, now, [.. job.Artifacts.Where(a => a.Name != ApprovalGate.PlanName), record], detail);
            });
        }
        catch
        {
            // The job file could not be written after the plan was renamed: put the plan back so nothing is half done.
            if (movedFrom is not null && movedTo is not null && File.Exists(movedTo) && !File.Exists(movedFrom))
                File.Move(movedTo, movedFrom);
            throw;
        }
        if (updated is null) return (RevokeOutcome.NotFound, null);
        if (outcome == RevokeOutcome.Revoked) await sink.JobChangedAsync(updated, ct);
        return (outcome, updated);
    }

    private PublishDraft? ReadDraft(Job job)
    {
        if (job.Artifacts.All(a => a.Name != ApprovalGate.DraftName)) return null;
        var file = store.ResolveArtifact(job.Id, ApprovalGate.DraftName);
        if (file is null || file.Bytes > 100_000) return null;
        try
        {
            var draft = JsonSerializer.Deserialize<PublishDraft>(File.ReadAllText(file.Path), Json);
            return draft is { Platforms.Count: > 0, CopySummary: not null } ? draft : null;
        }
        catch (JsonException) { return null; }
    }
}
