using System.Text.RegularExpressions;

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
    /// <summary>Handed to the next bear (Phase 3; nothing sets this yet).</summary>
    Delivered,
    /// <summary>The runner failed, or the app stopped while the job was running.</summary>
    Failed,
}

/// <summary>A file a runner produced. Only artifacts listed on the job can be fetched over HTTP.</summary>
public sealed record Artifact(string Name, string ContentType, long Bytes);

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
    IReadOnlyList<Artifact> Artifacts);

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

    private static readonly IReadOnlyDictionary<JobStatus, JobStatus[]> Allowed = new Dictionary<JobStatus, JobStatus[]>
    {
        [JobStatus.Queued] = [JobStatus.Running, JobStatus.Failed],
        [JobStatus.Running] = [JobStatus.WaitingReview, JobStatus.Failed],
        // WaitingReview -> Running is a redo of the same job (the owner asked for another pass).
        [JobStatus.WaitingReview] = [JobStatus.Delivered, JobStatus.Running],
        [JobStatus.Delivered] = [],
        [JobStatus.Failed] = [],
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
    /// The job in its new state. <paramref name="error"/> is kept only for <see cref="JobStatus.Failed"/>; artifacts
    /// can only be set when the job reaches <see cref="JobStatus.WaitingReview"/>. Throws
    /// <see cref="InvalidJobTransitionException"/> for an illegal move.
    /// </summary>
    public static Job Transition(Job job, JobStatus to, DateTimeOffset now, string? error = null, IReadOnlyList<Artifact>? artifacts = null)
    {
        if (!CanTransition(job.Status, to)) throw new InvalidJobTransitionException(job.Id, job.Status, to);
        return job with
        {
            Status = to,
            UpdatedAt = now,
            Error = to == JobStatus.Failed ? error : null,
            Artifacts = to == JobStatus.WaitingReview ? [.. artifacts ?? []] : to == JobStatus.Running ? [] : job.Artifacts,
        };
    }

    /// <summary>The content type for an artifact file name, or null when the extension is not one a runner may produce.</summary>
    public static string? ContentTypeFor(string artifactName) => Path.GetExtension(artifactName).ToLowerInvariant() switch
    {
        ".mp4" => "video/mp4",
        ".mov" => "video/quicktime",
        ".png" => "image/png",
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

    /// <summary>The bear is done: <c>WaitingReview</c> after success, <c>Idle</c> after a failure.</summary>
    Task BearFinishedAsync(string bearId, bool success, CancellationToken ct);

    Task JobChangedAsync(Job job, CancellationToken ct);
}
