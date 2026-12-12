using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using VBear.Core.Handoff;

namespace VBear.Core.Jobs;

/// <summary>Where a job is. Moves go through <see cref="JobRules.Transition"/> only.</summary>
public enum JobStatus
{
    /// <summary>The upload is stored and the job waits for the bear to pick it up.</summary>
    Queued,
    /// <summary>The runner is working on it.</summary>
    Running,
    /// <summary>The runner finished; the owner has not looked at the result yet.</summary>
    WaitingReview,
    /// <summary>Handed on for good: the last bear passed it to the archive.</summary>
    Delivered,
    /// <summary>The runner failed, or the app stopped while the job was running.</summary>
    Failed,
    /// <summary>Publish work is ready and stopped at the approval lock. Only a human's approval moves it on.</summary>
    AwaitingApproval,
    /// <summary>A guard (the spend stop) refused to start the work. The reason is in <see cref="Job.Error"/>.</summary>
    Blocked,
    /// <summary>A human gave up a blocked job (解除). Final; the reason it was blocked stays in <see cref="Job.Error"/> and the <see cref="Job.Log"/>.</summary>
    Cancelled,
}

/// <summary>One thing that happened to a job outside the handoff line: <c>blocked</c>, <c>retried</c>, <c>cancelled</c>, <c>approved</c> or <c>revoked</c>. Kept for good.</summary>
public sealed record JobLogEntry(string Kind, DateTimeOffset Utc, string? Detail);

/// <summary>A file a runner produced. Only artifacts listed on the job can be fetched over HTTP.</summary>
/// <param name="Sha256">Lower-case hex of the content, set for files up to <see cref="JobRules.HashLimitBytes"/>; null when too big to hash.</param>
public sealed record Artifact(string Name, string ContentType, long Bytes, string? Sha256 = null);

/// <summary>One handoff: who gave the job to whom, when, and that a human pressed the button.</summary>
public sealed record HandoffEntry(string From, string To, DateTimeOffset Utc, string ApprovedBy);

/// <summary>
/// A file the previous bear made, referenced by the next one. The file stays where it is (in the job's output folder);
/// only this entry is added, so a big video is never copied.
/// </summary>
public sealed record InheritedArtifact(string SourceJobId, string FromBearId, Artifact Artifact);

/// <summary>Recorded when a human approved publish work. <see cref="Simulated"/> is always true in Phase 3.</summary>
public sealed record ApprovalRecord(DateTimeOffset Utc, string ApprovedBy, string ContentHash, bool Simulated);

/// <summary>
/// One piece of work for one bear. <see cref="OriginalName"/> is only for display; the file on disk is always
/// <see cref="InputFile"/>, a name this app chose, so an upload's own name never reaches the file system.
/// </summary>
public sealed record Job(
    string Id,
    string BearId,
    string OriginalName,
    string InputFile,
    JobStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? Error,
    IReadOnlyList<Artifact> Artifacts)
{
    // Added in Phase 3 as init properties with defaults, so a job.json written by an older build still loads.

    /// <summary>The bear that holds the job now. Null in an old file: it then means <see cref="BearId"/>.</summary>
    public string? OwnerBearId { get; init; }

    /// <summary>Pipeline stage of the holder (<see cref="BearRole.Stage"/>), or "archived". Null in an old file.</summary>
    public string? Stage { get; init; }

    /// <summary>One entry per handoff, oldest first.</summary>
    public IReadOnlyList<HandoffEntry> History { get; init; } = [];

    /// <summary>The files of earlier bears, by reference.</summary>
    public IReadOnlyList<InheritedArtifact> Inherited { get; init; } = [];

    /// <summary>Set once a human approved publish work.</summary>
    public ApprovalRecord? Approval { get; init; }

    /// <summary>Spend stops, retries and cancellations, oldest first (P4-a). Empty in an older file.</summary>
    public IReadOnlyList<JobLogEntry> Log { get; init; } = [];

    [JsonIgnore] public string Owner => OwnerBearId ?? BearId;
    [JsonIgnore] public string CurrentStage => Stage ?? BearRole.StageOf(Owner);
}

public sealed class InvalidJobTransitionException(string jobId, JobStatus from, JobStatus to)
    : InvalidOperationException($"工作 {jobId} 不能從 {from} 直接變成 {to}。")
{
    public string JobId { get; } = jobId;
    public JobStatus From { get; } = from;
    public JobStatus To { get; } = to;
}

public static partial class JobRules
{
    public const string BearIdForEditing = "editor-bear";

    /// <summary>Files up to this size get a content hash when registered (the approval lock compares them again later).</summary>
    public const long HashLimitBytes = 16L * 1024 * 1024;

    private static readonly IReadOnlyDictionary<JobStatus, JobStatus[]> Allowed = new Dictionary<JobStatus, JobStatus[]>
    {
        // Blocked: the spend stop said no before the runner started.
        [JobStatus.Queued] = [JobStatus.Running, JobStatus.Failed, JobStatus.Blocked],
        // A publish bear ends in AwaitingApproval, every other bear in WaitingReview (Transition enforces which).
        [JobStatus.Running] = [JobStatus.WaitingReview, JobStatus.AwaitingApproval, JobStatus.Failed],
        // Only an approval gets a job out of the lock.
        [JobStatus.AwaitingApproval] = [JobStatus.WaitingReview, JobStatus.Failed],
        // WaitingReview -> Running is a redo of the same job (the owner asked for another pass).
        // WaitingReview -> Queued is a handoff to the next bear (<see cref="Handoff"/>); -> Delivered closes it in the archive.
        [JobStatus.WaitingReview] = [JobStatus.Delivered, JobStatus.Running, JobStatus.Queued],
        [JobStatus.Delivered] = [],
        [JobStatus.Failed] = [],
        // A human may run a blocked job again (it goes back to the queue and meets the guards again) or give it up.
        [JobStatus.Blocked] = [JobStatus.Queued, JobStatus.Cancelled],
        [JobStatus.Cancelled] = [],
    };

    [GeneratedRegex("^job-[0-9a-f]{12}$")]
    private static partial Regex IdPattern();

    // No leading dot, no slash, no backslash; 64 characters at most. ".." is excluded separately.
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex ArtifactNamePattern();

    public static bool IsJobId(string id) => IdPattern().IsMatch(id);

    public static bool IsArtifactName(string name) => ArtifactNamePattern().IsMatch(name) && !name.Contains("..", StringComparison.Ordinal);

    public static bool CanTransition(JobStatus from, JobStatus to) => Allowed[from].Contains(to);

    public static IReadOnlyList<JobStatus> NextStates(JobStatus from) => Allowed[from];

    /// <summary>
    /// The job in its new state. <paramref name="error"/> is kept only for <see cref="JobStatus.Failed"/> and
    /// <see cref="JobStatus.Blocked"/> and <see cref="JobStatus.Cancelled"/>; artifacts can only be set when the job reaches <see cref="JobStatus.WaitingReview"/>
    /// or <see cref="JobStatus.AwaitingApproval"/>. Throws <see cref="InvalidJobTransitionException"/> for an illegal move,
    /// and for the two moves the approval lock forbids: a publish job going straight to review, and anything leaving
    /// <see cref="JobStatus.AwaitingApproval"/> for review without an <paramref name="approval"/> by a human.
    /// </summary>
    public static Job Transition(
        Job job, JobStatus to, DateTimeOffset now, string? error = null, IReadOnlyList<Artifact>? artifacts = null, ApprovalRecord? approval = null)
    {
        if (!CanTransition(job.Status, to)) throw new InvalidJobTransitionException(job.Id, job.Status, to);
        var needsApproval = BearRole.RequiresApprovalFor(job.Owner);
        if (job.Status == JobStatus.Running && to == JobStatus.WaitingReview && needsApproval) throw new InvalidJobTransitionException(job.Id, job.Status, to);
        if (to == JobStatus.AwaitingApproval && !needsApproval) throw new InvalidJobTransitionException(job.Id, job.Status, to);
        if (job.Status == JobStatus.AwaitingApproval && to == JobStatus.WaitingReview
            && (approval is null || approval.ApprovedBy != ApprovalGate.ApprovedBy))
            throw new InvalidJobTransitionException(job.Id, job.Status, to);
        return job with
        {
            Status = to,
            UpdatedAt = now,
            Error = to is JobStatus.Failed or JobStatus.Blocked or JobStatus.Cancelled ? error : null,
            Artifacts = to is JobStatus.WaitingReview or JobStatus.AwaitingApproval ? [.. artifacts ?? []] : to == JobStatus.Running ? [] : job.Artifacts,
            Approval = approval ?? job.Approval,
            Log = LogFor(job, to, now, error),
        };
    }

    private static IReadOnlyList<JobLogEntry> LogFor(Job job, JobStatus to, DateTimeOffset now, string? error) => to switch
    {
        JobStatus.Blocked => [.. job.Log, new JobLogEntry("blocked", now, error)],
        JobStatus.Queued when job.Status == JobStatus.Blocked => [.. job.Log, new JobLogEntry("retried", now, null)],
        JobStatus.Cancelled => [.. job.Log, new JobLogEntry("cancelled", now, error)],
        JobStatus.WaitingReview when job.Status == JobStatus.AwaitingApproval => [.. job.Log, new JobLogEntry("approved", now, null)],
        _ => job.Log,
    };

    /// <summary>
    /// Takes an approval back (P4-b). Only publish work that was approved and has not been handed on can be taken back: it
    /// returns to <see cref="JobStatus.AwaitingApproval"/> with no approval, <paramref name="artifacts"/> as its new file list
    /// (the approved plan renamed to a revoked record) and a <c>revoked</c> entry in the log. Throws
    /// <see cref="InvalidJobTransitionException"/> for anything else (a job already handed to the next bear or archived is no
    /// longer <see cref="JobStatus.WaitingReview"/> with this holder, so it can never be taken back).
    /// </summary>
    public static Job Revoke(Job job, DateTimeOffset now, IReadOnlyList<Artifact> artifacts, string? detail)
    {
        if (job.Status != JobStatus.WaitingReview || !BearRole.RequiresApprovalFor(job.Owner) || job.Approval is null)
            throw new InvalidJobTransitionException(job.Id, job.Status, JobStatus.AwaitingApproval);
        return job with
        {
            Status = JobStatus.AwaitingApproval,
            UpdatedAt = now,
            Error = null,
            Artifacts = [.. artifacts],
            Approval = null,
            Log = [.. job.Log, new JobLogEntry("revoked", now, detail)],
        };
    }

    /// <summary>
    /// Hands a reviewed job to the next bear: it becomes <see cref="JobStatus.Queued"/> for <paramref name="toBearId"/>,
    /// the files made so far move to <see cref="Job.Inherited"/> (by reference, nothing is copied) and one history entry
    /// is added. Throws for a job that is not waiting for review, a pair the graph does not allow, or publish work that
    /// was never approved. Handing to <see cref="HandoffGraph.Archive"/> closes the job as <see cref="JobStatus.Delivered"/>.
    /// </summary>
    public static Job Handoff(Job job, string toBearId, DateTimeOffset now)
    {
        if (job.Status != JobStatus.WaitingReview) throw new InvalidJobTransitionException(job.Id, job.Status, JobStatus.Queued);
        if (!HandoffGraph.IsAllowed(job.Owner, toBearId)) throw new ArgumentException($"{job.Owner} 不能交給 {toBearId}。", nameof(toBearId));
        if (BearRole.RequiresApprovalFor(job.Owner) && job.Approval is null)
            throw new InvalidJobTransitionException(job.Id, job.Status, JobStatus.Queued);

        var entry = new HandoffEntry(job.Owner, toBearId, now, ApprovalGate.ApprovedBy);
        var archive = toBearId == HandoffGraph.Archive;
        var carried = job.Artifacts.Select(a => new InheritedArtifact(job.Id, job.Owner, a));
        return job with
        {
            Status = archive ? JobStatus.Delivered : JobStatus.Queued,
            UpdatedAt = now,
            Error = null,
            OwnerBearId = archive ? job.Owner : toBearId,
            Stage = archive ? BearRole.Archived : BearRole.StageOf(toBearId),
            History = [.. job.History, entry],
            Inherited = [.. job.Inherited, .. carried],
            Artifacts = archive ? job.Artifacts : [],
        };
    }

    /// <summary>The content type for an artifact file name, or null when the extension is not one a runner may produce.</summary>
    public static string? ContentTypeFor(string artifactName) => Path.GetExtension(artifactName).ToLowerInvariant() switch
    {
        ".mp4" => "video/mp4",
        ".mov" => "video/quicktime",
        ".png" => "image/png",
        ".json" => "application/json",
        _ => null,
    };

    /// <summary>A file name made safe to show: no path, no control characters, at most 80 characters. Never used as a path.</summary>
    public static string DisplayName(string? raw)
    {
        var name = (raw ?? "").Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        var cleaned = new string([.. name.Where(c => !char.IsControl(c))]).Trim();
        if (cleaned.Length > 80) cleaned = cleaned[..80];
        return cleaned.Length == 0 ? "未命名" : cleaned;
    }
}

/// <summary>
/// What the orchestrator tells the rest of the app. The host moves the bear and pushes events to the windows;
/// the orchestrator itself knows nothing about SignalR or the bear roster.
/// </summary>
public interface IOrchestratorSink
{
    /// <summary>The bear starts working. False if the bear is in a state that cannot start work (the job then fails).</summary>
    Task<bool> BearStartedAsync(string bearId, CancellationToken ct);

    /// <summary>
    /// Returns when the bear can start work: a bear that is walking a handoff finishes its walk first (it is never
    /// interrupted, and nothing is charged meanwhile). May throw <c>HandoffBusyException</c> when the wait is too long.
    /// </summary>
    Task WaitUntilBearCanWorkAsync(string bearId, CancellationToken ct) => Task.CompletedTask;

    /// <summary>The bear is done: <c>WaitingReview</c> after success, <c>Idle</c> after a failure.</summary>
    Task BearFinishedAsync(string bearId, bool success, CancellationToken ct);

    Task JobChangedAsync(Job job, CancellationToken ct);

    /// <summary>A job was accepted for handoff and put in the queue. Nobody moves yet: the sender walks when the job reaches the front of the queue. <paramref name="toBearId"/> may be <c>archive</c>.</summary>
    Task HandoffRequestedAsync(Job job, string fromBearId, string toBearId, CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// The job reached the front of the queue: wait until both bears are free, then the sender walks. Returns how long the
    /// walk takes, or null when there is no walk (no route, or the sender cannot walk), in which case the job arrives at once.
    /// </summary>
    Task<TimeSpan?> HandoffDepartedAsync(Job job, string fromBearId, string toBearId, CancellationToken ct) => Task.FromResult<TimeSpan?>(null);

    /// <summary>The job reached the receiver: it answers 「收到！」 and the sender walks back (or, for an archive, is simply free again).</summary>
    Task HandoffArrivedAsync(Job job, string fromBearId, string toBearId, CancellationToken ct) => Task.CompletedTask;

    /// <summary>A guard stopped the job (approval lock or spend stop).</summary>
    Task GuardBlockedAsync(Job job, string reason, GuardKind kind, CancellationToken ct) => Task.CompletedTask;
}
