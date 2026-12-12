using System.Text.Json;
using VBear.Core;
using VBear.Core.Handoff;
using VBear.Core.Jobs;
using VBear.Data.Jobs;

namespace VBear.Agents;

/// <summary>What <see cref="ApprovalService.ApproveAsync"/> decided.</summary>
public enum ApproveOutcome { Approved, NotFound, WrongState, HashMismatch, ContentChanged, NoDraft }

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
