using System.Text.Json;
using VBear.Core;
using VBear.Core.Handoff;
using VBear.Core.Jobs;
using VBear.Data.Jobs;

namespace VBear.Agents;

/// <summary>What <see cref="ArtifactEditService.EditAsync"/> decided.</summary>
public enum EditOutcome { Saved, NotFound, WrongState, NotEditable, Invalid, FileNotTrusted }

/// <summary>
/// Lets a person fine-tune the two texts the workbenches show: the design bear's caption (<c>design-copy.json</c>, while it
/// waits for review) and the publish bear's draft (<c>publish-draft.json</c>, while it waits at the approval lock). Nothing
/// else can be edited. The server validates the text, writes the file again, and registers the new size and hash on the job,
/// so the content hash the approval lock asks for changes with the text: an approval always covers exactly what was saved.
/// </summary>
public sealed class ArtifactEditService(JobStore store, IOrchestratorSink sink, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<(EditOutcome Outcome, Job? Job, string Problem)> EditAsync(string jobId, string name, JsonElement body, CancellationToken ct)
    {
        var outcome = EditOutcome.Saved;
        var problem = "";
        var updated = store.Update(jobId, job =>
        {
            var isCopy = name == FakeDesignRunner.CopyName;
            var isDraft = name == ApprovalGate.DraftName;
            if (!isCopy && !isDraft)
            {
                outcome = EditOutcome.NotEditable;
                return job;
            }
            var holder = isCopy ? "design-bear" : "publish-bear";
            var status = isCopy ? JobStatus.WaitingReview : JobStatus.AwaitingApproval;
            if (job.Owner != holder || job.Status != status || job.Artifacts.All(a => a.Name != name))
            {
                outcome = EditOutcome.WrongState;
                return job;
            }

            // The file must still be exactly what was registered: a real file in a real output folder, not a link, not changed
            // in size. Otherwise the write below could land somewhere else (the output folder or the file swapped for a link).
            if (store.ResolveArtifact(job.Id, name) is null)
            {
                outcome = EditOutcome.FileNotTrusted;
                return job;
            }

            object? clean;
            try
            {
                clean = isCopy
                    ? TextRules.CleanCopy(body.Deserialize<DesignCopyEdit>(RunnerFiles.Json), out problem)
                    : TextRules.CleanDraft(body.Deserialize<PublishDraftEdit>(RunnerFiles.Json), _clock.GetUtcNow(), out problem);
            }
            catch (JsonException)
            {
                clean = null;
                problem = "送來的內容格式不對。";
            }
            if (clean is null)
            {
                outcome = EditOutcome.Invalid;
                return job;
            }

            var path = Path.Combine(store.OutputDirectory(job.Id), name);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(clean, RunnerFiles.Json));
            File.Move(temp, path, overwrite: true);
            var info = new FileInfo(path);
            var registered = new Artifact(name, "application/json", info.Length, Orchestrator.Sha256Of(path, info.Length));
            return job with
            {
                UpdatedAt = _clock.GetUtcNow(),
                Artifacts = [.. job.Artifacts.Select(a => a.Name == name ? registered : a)],
            };
        });
        if (updated is null) return (EditOutcome.NotFound, null, "");
        if (outcome == EditOutcome.Saved) await sink.JobChangedAsync(updated, ct);
        return (outcome, updated, problem);
    }
}
