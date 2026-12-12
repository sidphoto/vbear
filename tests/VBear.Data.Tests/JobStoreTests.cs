using VBear.Core.Jobs;
using VBear.Data.Jobs;

namespace VBear.Data.Tests;

public sealed class JobStoreTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "vbear2-jobs-" + Guid.NewGuid().ToString("N"));
    private JobStore Store => new(_home);

    public void Dispose()
    {
        if (Directory.Exists(_home)) Directory.Delete(_home, recursive: true);
    }

    public static byte[] Mp4(int extra = 100)
    {
        var bytes = new byte[24 + extra];
        new byte[] { 0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'m', (byte)'p', (byte)'4', (byte)'2' }.CopyTo(bytes, 0);
        return bytes;
    }

    private Job NewJob(JobStore store, string name = "clip.mp4")
    {
        var upload = store.BeginUpload();
        File.WriteAllBytes(upload.TempPath, Mp4());
        return store.Commit(upload, "editor-bear", name, ".mp4");
    }

    /// <summary>A job that finished with one registered artifact (the file is written here, the way a runner would).</summary>
    private Job Reviewed(JobStore store, string name = "preview.mp4", byte[]? bytes = null)
    {
        var job = NewJob(store);
        bytes ??= Mp4();
        File.WriteAllBytes(Path.Combine(store.OutputDirectory(job.Id), name), bytes);
        store.Update(job.Id, j => JobRules.Transition(j, JobStatus.Running, DateTimeOffset.UtcNow));
        return store.Update(job.Id, j => JobRules.Transition(j, JobStatus.WaitingReview, DateTimeOffset.UtcNow,
            artifacts: [new Artifact(name, "video/mp4", bytes.Length)]))!;
    }

    [Fact]
    public void An_upload_becomes_a_queued_job_with_its_own_file_name()
    {
        var store = Store;
        var job = NewJob(store, "../../evil name.mp4");
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Equal("evil name.mp4", job.OriginalName);
        Assert.Equal("source.mp4", job.InputFile);
        Assert.True(File.Exists(Path.Combine(_home, "jobs", job.Id, "input", "source.mp4")));
        Assert.True(File.Exists(Path.Combine(_home, "jobs", job.Id, "job.json")));
        var again = store.Get(job.Id)!;
        Assert.Equal((job.Id, job.BearId, job.OriginalName, job.InputFile, job.Status), (again.Id, again.BearId, again.OriginalName, again.InputFile, again.Status));
        Assert.NotNull(store.InputPath(job));
    }

    [Fact]
    public void Nothing_is_a_job_until_the_upload_is_committed()
    {
        var store = Store;
        var upload = store.BeginUpload();
        File.WriteAllBytes(upload.TempPath, Mp4());
        Assert.Null(store.Get(upload.Id));
        Assert.Empty(store.List());

        store.Abort(upload);
        Assert.False(Directory.Exists(Path.Combine(_home, "jobs", upload.Id)));
    }

    [Fact]
    public void Abort_never_removes_a_folder_that_became_a_job()
    {
        var store = Store;
        var job = NewJob(store);
        store.Abort(new PendingUpload(job.Id, "x"));
        Assert.True(Directory.Exists(Path.Combine(_home, "jobs", job.Id)));
        Assert.NotNull(store.Get(job.Id));
    }

    [Fact]
    public void Update_writes_through_and_list_is_newest_first()
    {
        var store = Store;
        var first = NewJob(store);
        Thread.Sleep(20);
        var second = NewJob(store);
        Assert.Equal([second.Id, first.Id], store.List().Select(j => j.Id));

        var running = store.Update(first.Id, j => JobRules.Transition(j, JobStatus.Running, DateTimeOffset.UtcNow));
        Assert.Equal(JobStatus.Running, running!.Status);
        Assert.Equal(JobStatus.Running, new JobStore(_home).Get(first.Id)!.Status); // a fresh store reads the file
        Assert.Null(store.Update("job-ffffffffffff", j => j));
    }

    [Fact]
    public void A_corrupt_or_lying_job_file_is_skipped_not_trusted()
    {
        var store = Store;
        var good = NewJob(store);
        var bad = NewJob(store);
        File.WriteAllText(Path.Combine(_home, "jobs", bad.Id, "job.json"), "{ not json");
        Assert.Null(store.Get(bad.Id));
        Assert.Equal([good.Id], store.List().Select(j => j.Id));

        // A job.json that claims some other id (copied from elsewhere) is refused.
        var other = NewJob(store);
        File.Copy(Path.Combine(_home, "jobs", good.Id, "job.json"), Path.Combine(_home, "jobs", other.Id, "job.json"), overwrite: true);
        Assert.Null(store.Get(other.Id));
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("job-0123456789ab/../../x")]
    [InlineData("JOB-0123456789ab")]
    public void Malformed_ids_are_never_looked_up(string id)
    {
        var store = Store;
        NewJob(store);
        Assert.Null(store.Get(id));
        Assert.Null(store.Update(id, j => j));
        Assert.Null(store.ResolveArtifact(id, "preview.mp4"));
    }

    [Fact]
    public void A_registered_artifact_resolves_to_its_file()
    {
        var store = Store;
        var job = Reviewed(store);
        var resolved = store.ResolveArtifact(job.Id, "preview.mp4");
        Assert.NotNull(resolved);
        Assert.Equal("video/mp4", resolved!.ContentType);
        Assert.Equal(Path.Combine(_home, "jobs", job.Id, "output", "preview.mp4"), resolved.Path);
    }

    [Theory]
    [InlineData("../input/source.mp4")]
    [InlineData("..%2Finput%2Fsource.mp4")]
    [InlineData("..")]
    [InlineData("../job.json")]
    [InlineData("/etc/passwd")]
    [InlineData("input/source.mp4")]
    [InlineData("preview.mp4/../../job.json")]
    [InlineData("secret.mp4")]
    public void Names_that_are_not_registered_or_try_to_climb_out_resolve_to_nothing(string name)
    {
        var store = Store;
        var job = Reviewed(store);
        // A real file sits next to the registered one: it exists, but it was never registered.
        File.WriteAllBytes(Path.Combine(store.OutputDirectory(job.Id), "secret.mp4"), Mp4());
        Assert.Null(store.ResolveArtifact(job.Id, name));
    }

    [Fact]
    public void An_unregistered_file_in_output_is_not_served_and_neither_is_another_jobs_artifact()
    {
        var store = Store;
        var a = Reviewed(store);
        var b = Reviewed(store, "other.mp4");
        Assert.Null(store.ResolveArtifact(a.Id, "other.mp4"));
        Assert.Null(store.ResolveArtifact(b.Id, "preview.mp4"));
        Assert.NotNull(store.ResolveArtifact(b.Id, "other.mp4"));
    }

    [Fact]
    public void A_registered_artifact_that_is_a_symlink_is_not_served()
    {
        var store = Store;
        var job = Reviewed(store);
        var secret = Path.Combine(_home, "secret.mp4");
        File.WriteAllBytes(secret, Mp4(100)); // same length as the registered file, so only the link check can refuse it
        var path = Path.Combine(store.OutputDirectory(job.Id), "preview.mp4");
        File.Delete(path);
        File.CreateSymbolicLink(path, secret);
        Assert.Null(store.ResolveArtifact(job.Id, "preview.mp4"));
    }

    [Fact]
    public void An_output_folder_that_became_a_symlink_serves_nothing()
    {
        var store = Store;
        var job = Reviewed(store);
        var real = store.OutputDirectory(job.Id);
        var elsewhere = Path.Combine(_home, "elsewhere");
        Directory.Move(real, elsewhere);
        Directory.CreateSymbolicLink(real, elsewhere);
        Assert.Null(store.ResolveArtifact(job.Id, "preview.mp4"));
    }

    [Fact]
    public void A_job_folder_that_became_a_symlink_serves_nothing()
    {
        var store = Store;
        var job = Reviewed(store);
        var folder = Path.Combine(_home, "jobs", job.Id);
        var elsewhere = Path.Combine(_home, "elsewhere");
        Directory.Move(folder, elsewhere);
        Directory.CreateSymbolicLink(folder, elsewhere);
        Assert.Null(store.ResolveArtifact(job.Id, "preview.mp4"));
        Assert.Null(store.Get(job.Id));
    }

    [Fact]
    public void The_jobs_folder_itself_being_a_symlink_is_refused()
    {
        var elsewhere = Path.Combine(_home, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Directory.CreateSymbolicLink(Path.Combine(_home, "jobs"), elsewhere);
        Assert.Throws<IOException>(() => Store.BeginUpload());
        Assert.Empty(Store.List());
    }

    [Fact]
    public void An_artifact_whose_size_changed_after_registration_is_not_served()
    {
        var store = Store;
        var job = Reviewed(store);
        File.AppendAllText(Path.Combine(store.OutputDirectory(job.Id), "preview.mp4"), "more");
        Assert.Null(store.ResolveArtifact(job.Id, "preview.mp4"));
    }

    [Fact]
    public void The_input_file_is_never_an_artifact()
    {
        var store = Store;
        var job = Reviewed(store);
        Assert.Null(store.ResolveArtifact(job.Id, "source.mp4"));
    }

    // ---- Phase 3 (P3-a) ----

    private const string OldJobJson = """
        {"id":"JOBID","bearId":"editor-bear","originalName":"old.mp4","inputFile":"source.mp4","status":"waitingReview",
         "createdAt":"2026-12-01T00:00:00+00:00","updatedAt":"2026-12-01T00:01:00+00:00","error":null,
         "artifacts":[{"name":"preview.mp4","contentType":"video/mp4","bytes":124}]}
        """;

    [Fact]
    public void A_job_json_written_before_phase_3_still_loads_with_defaults()
    {
        var job = NewJob(Store);
        File.WriteAllText(Path.Combine(_home, "jobs", job.Id, "job.json"), OldJobJson.Replace("JOBID", job.Id));

        var loaded = Store.Get(job.Id)!;
        Assert.Equal(JobStatus.WaitingReview, loaded.Status);
        Assert.Equal("editor-bear", loaded.Owner);
        Assert.Equal("editing", loaded.CurrentStage);
        Assert.Empty(loaded.History);
        Assert.Empty(loaded.Inherited);
        Assert.Null(loaded.Approval);
        Assert.Null(Assert.Single(loaded.Artifacts).Sha256);
        Assert.Single(Store.List()); // and it lists
    }

    [Fact]
    public void A_job_json_with_nulls_where_lists_belong_is_repaired_on_read()
    {
        var job = NewJob(Store);
        File.WriteAllText(Path.Combine(_home, "jobs", job.Id, "job.json"),
            OldJobJson.Replace("JOBID", job.Id).Replace("\"error\":null,", "\"error\":null,\"history\":null,\"inherited\":null,\"log\":null,"));
        var loaded = Store.Get(job.Id)!;
        Assert.Empty(loaded.History);
        Assert.Empty(loaded.Inherited);
        Assert.Empty(loaded.Log);
    }

    [Fact]
    public void The_new_fields_round_trip_through_the_file()
    {
        var store = Store;
        var job = Reviewed(store);
        var handed = store.Update(job.Id, j => JobRules.Handoff(j, "design-bear", DateTimeOffset.UtcNow))!;
        var loaded = new JobStore(_home).Get(job.Id)!;
        Assert.Equal(("design-bear", "design", JobStatus.Queued), (loaded.Owner, loaded.CurrentStage, loaded.Status));
        Assert.Equal(handed.History.Single().To, loaded.History.Single().To);
        Assert.Equal("preview.mp4", loaded.Inherited.Single().Artifact.Name);
    }

    [Fact]
    public void An_artifact_a_previous_bear_made_is_still_served_after_the_handoff()
    {
        var store = Store;
        var job = Reviewed(store);
        store.Update(job.Id, j => JobRules.Handoff(j, "design-bear", DateTimeOffset.UtcNow));
        Assert.NotNull(store.ResolveArtifact(job.Id, "preview.mp4"));
        Assert.Null(store.ResolveArtifact(job.Id, "other.mp4"));
    }

    [Fact]
    public void A_corrupt_job_json_is_renamed_with_a_warning_and_never_overwritten()
    {
        var warnings = new List<string>();
        var store = new JobStore(_home, warn: warnings.Add);
        var job = NewJob(store);
        var path = Path.Combine(_home, "jobs", job.Id, "job.json");
        File.WriteAllText(path, "{ broken");

        Assert.Null(store.Get(job.Id));
        Assert.False(File.Exists(path));
        var aside = Assert.Single(Directory.GetFiles(Path.Combine(_home, "jobs", job.Id), "job.json.corrupt-*"));
        Assert.Equal("{ broken", File.ReadAllText(aside));
        Assert.Contains(warnings, w => w.Contains(job.Id) && w.Contains("corrupt-"));
        Assert.Empty(store.List());
        // an update of the vanished job does nothing (it cannot recreate the file over the evidence)
        Assert.Null(store.Update(job.Id, j => j));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void A_job_json_that_claims_another_id_is_set_aside_too()
    {
        var warnings = new List<string>();
        var store = new JobStore(_home, warn: warnings.Add);
        var job = NewJob(store);
        File.WriteAllText(Path.Combine(_home, "jobs", job.Id, "job.json"), OldJobJson.Replace("JOBID", "job-ffffffffffff"));
        Assert.Null(store.Get(job.Id));
        Assert.Single(Directory.GetFiles(Path.Combine(_home, "jobs", job.Id), "job.json.corrupt-*"));
        Assert.Single(warnings);
    }
}
