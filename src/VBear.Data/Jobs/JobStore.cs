using System.Security.Cryptography;
using System.Text.Json;
using VBear.Core;
using VBear.Core.Jobs;

namespace VBear.Data.Jobs;

/// <summary>An upload in progress: the job's folder is made, but there is no <c>job.json</c> yet, so no job exists.</summary>
public sealed record PendingUpload(string Id, string TempPath);

/// <summary>A registered artifact resolved to a real file inside the job's <c>output/</c> folder.</summary>
public sealed record ResolvedArtifact(string Path, string ContentType, long Bytes);

/// <summary>
/// Jobs kept as JSON files: <c>$VBEAR2_HOME/jobs/&lt;id&gt;/job.json</c>, the upload in <c>input/</c> and what the
/// runner made in <c>output/</c>. Ids are generated here. A job exists only once its upload is complete and checked.
/// SQLite is not used: the package is not approved yet (see docs/proposals).
/// </summary>
public sealed class JobStore(string home, TimeProvider? clock = null, Action<string>? warn = null)
{
    public const string JobFile = "job.json";
    public const string InputFolder = "input";
    public const string OutputFolder = "output";

    private static readonly JsonSerializerOptions Json = StudioJson.Create(indented: true);
    private readonly object _gate = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public string Root { get; } = Path.Combine(home, "jobs");

    public string OutputDirectory(string jobId) => Path.Combine(Root, jobId, OutputFolder);

    /// <summary>Makes the folders for a new upload. Call <see cref="Commit"/> when the bytes are in, <see cref="Abort"/> if not.</summary>
    public PendingUpload BeginUpload()
    {
        if (!RootIsReal(create: true)) throw new IOException("jobs 資料夾是連結，拒絕使用。");
        var id = "job-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        var folder = Path.Combine(Root, id);
        Directory.CreateDirectory(Path.Combine(folder, InputFolder));
        Directory.CreateDirectory(Path.Combine(folder, OutputFolder));
        return new PendingUpload(id, Path.Combine(folder, InputFolder, ".upload.tmp"));
    }

    /// <summary>Turns a finished, checked upload into a queued job. <paramref name="extension"/> is ".mp4" or ".mov".</summary>
    public Job Commit(PendingUpload upload, string bearId, string displayName, string extension)
    {
        if (extension is not (VideoSniffer.Mp4 or VideoSniffer.Mov)) throw new ArgumentException("extension", nameof(extension));
        var inputFile = "source" + extension;
        File.Move(upload.TempPath, Path.Combine(Root, upload.Id, InputFolder, inputFile));
        var now = _clock.GetUtcNow();
        var job = new Job(upload.Id, bearId, JobRules.DisplayName(displayName), inputFile, JobStatus.Queued, now, now, null, []);
        lock (_gate) Write(job);
        return job;
    }

    /// <summary>Removes a failed upload's folder, but only while it has no <c>job.json</c> (it never became a job).</summary>
    public void Abort(PendingUpload upload)
    {
        if (!JobRules.IsJobId(upload.Id)) return;
        var folder = Path.Combine(Root, upload.Id);
        if (File.Exists(Path.Combine(folder, JobFile)) || new DirectoryInfo(folder).LinkTarget is not null) return;
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public Job? Get(string id)
    {
        if (!JobRules.IsJobId(id) || !RootIsReal(create: false)) return null;
        lock (_gate) return Read(id);
    }

    /// <summary>All jobs, newest first. Folders without a readable <c>job.json</c> are skipped.</summary>
    public IReadOnlyList<Job> List()
    {
        if (!RootIsReal(create: false)) return [];
        lock (_gate)
            return [.. Directory.EnumerateDirectories(Root)
                .Select(d => System.IO.Path.GetFileName(d))
                .Where(JobRules.IsJobId)
                .Select(Read).OfType<Job>()
                .OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id, StringComparer.Ordinal)];
    }

    /// <summary>Applies <paramref name="change"/> to the stored job and saves it. Null when the job does not exist.</summary>
    public Job? Update(string id, Func<Job, Job> change)
    {
        if (!JobRules.IsJobId(id) || !RootIsReal(create: false)) return null;
        lock (_gate)
        {
            var job = Read(id);
            if (job is null) return null;
            var next = change(job);
            Write(next);
            return next;
        }
    }

    /// <summary>The upload's path, or null if the job is gone or the file is missing or a link.</summary>
    public string? InputPath(Job job)
    {
        if (!JobRules.IsJobId(job.Id) || job.InputFile is not ("source.mp4" or "source.mov")) return null;
        var path = Path.Combine(Root, job.Id, InputFolder, job.InputFile);
        var file = new FileInfo(path);
        return file.Exists && file.LinkTarget is null && FolderChainIsReal(Path.Combine(Root, job.Id, InputFolder)) ? path : null;
    }

    /// <summary>
    /// A registered artifact as a real file. Null when the id or name is malformed, the name is not on the job, or the
    /// file is missing, a link, bigger than registered, or reached through a linked folder.
    /// </summary>
    public ResolvedArtifact? ResolveArtifact(string jobId, string name)
    {
        if (!JobRules.IsJobId(jobId) || !JobRules.IsArtifactName(name)) return null;
        var job = Get(jobId);
        // The job's own files first, then the earlier bears' files it references. Both live in this job's output folder.
        var artifact = job?.Artifacts.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal))
            ?? job?.Inherited.Where(i => i.SourceJobId == jobId).Select(i => i.Artifact)
                .FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal));
        if (artifact is null || !JobRules.IsArtifactName(artifact.Name)) return null;

        var outputFolder = Path.Combine(Root, jobId, OutputFolder);
        if (!FolderChainIsReal(outputFolder)) return null;
        var path = Path.GetFullPath(Path.Combine(outputFolder, artifact.Name));
        // The name is already restricted to one path segment; the prefix check is a second, independent guard.
        if (!path.StartsWith(Path.GetFullPath(outputFolder) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return null;
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget is not null || (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
        // The registered size is what the runner reported; a file that grew or shrank since is not what was reviewed.
        if (file.Length != artifact.Bytes) return null;
        return new ResolvedArtifact(path, artifact.ContentType, artifact.Bytes);
    }

    /// <summary>True when the home folder's <c>jobs</c> directory is a real directory (created when asked) and not a link.</summary>
    private bool RootIsReal(bool create)
    {
        if (create) Directory.CreateDirectory(Root);
        return FolderChainIsReal(Root);
    }

    /// <summary>
    /// False when <paramref name="folder"/>, or any folder between it and <c>jobs</c>, is missing, a link or a reparse
    /// point. A file below a linked folder looks like a plain file but lives somewhere else.
    /// </summary>
    private bool FolderChainIsReal(string folder)
    {
        var rootPath = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar);
        for (var dir = new DirectoryInfo(Path.GetFullPath(folder)); dir is not null; dir = dir.Parent)
        {
            if (!dir.Exists || dir.LinkTarget is not null || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            if (string.Equals(dir.FullName.TrimEnd(Path.DirectorySeparatorChar), rootPath, StringComparison.Ordinal)) return true;
        }
        return false; // never reached <root>: the folder is not below the jobs folder
    }

    private Job? Read(string id)
    {
        var path = Path.Combine(Root, id, JobFile);
        try
        {
            // A job folder that is a link is somewhere else; it is not a job of ours.
            if (!FolderChainIsReal(Path.Combine(Root, id))) return null;
            var file = new FileInfo(path);
            if (!file.Exists || file.LinkTarget is not null) return null;
            if (file.Length > 1_000_000) return SetAside(path, id, "太大");
            var job = JsonSerializer.Deserialize<Job>(File.ReadAllText(path), Json);
            // The folder name is the identity: a job.json that claims another id is not trusted.
            if (job is null || job.Id != id || job.InputFile is not ("source.mp4" or "source.mov")) return SetAside(path, id, "內容不合法");
            // A file written by an older build, or by hand, may hold nulls where the model expects lists.
            return job with
            {
                History = job.History ?? [],
                Inherited = job.Inherited ?? [],
                Artifacts = job.Artifacts ?? [],
                Log = job.Log ?? [],
            };
        }
        catch (JsonException)
        {
            return SetAside(path, id, "不是正確的 JSON");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// A job.json that cannot be trusted is never overwritten: it is renamed to <c>job.json.corrupt-&lt;utc&gt;</c> so a
    /// person can look at it, a warning says so, and the job is treated as gone.
    /// </summary>
    private Job? SetAside(string path, string id, string why)
    {
        var aside = $"{path}.corrupt-{_clock.GetUtcNow().UtcDateTime:yyyyMMddTHHmmssfffZ}";
        try
        {
            File.Move(path, aside);
            warn?.Invoke($"工作 {id} 的 job.json {why}，已改名為 {Path.GetFileName(aside)}，這個工作不再列出。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"工作 {id} 的 job.json {why}，而且無法改名保存。");
        }
        return null;
    }

    private void Write(Job job)
    {
        var path = Path.Combine(Root, job.Id, JobFile);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(job, Json));
        File.Move(temp, path, overwrite: true);
    }
}
