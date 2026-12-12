using VBear.Core.Jobs;

namespace VBear.Core.Tests;

public class JobRulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = T0.AddMinutes(1);

    private static Job NewJob(JobStatus status = JobStatus.Queued, string? error = null, IReadOnlyList<Artifact>? artifacts = null) =>
        new("job-0123456789ab", "editor-bear", "clip.mp4", "source.mp4", status, T0, T0, error, artifacts ?? []);

    [Theory]
    [InlineData(JobStatus.Queued, JobStatus.Running)]
    [InlineData(JobStatus.Queued, JobStatus.Failed)]
    [InlineData(JobStatus.Running, JobStatus.WaitingReview)]
    [InlineData(JobStatus.Running, JobStatus.Failed)]
    [InlineData(JobStatus.WaitingReview, JobStatus.Delivered)]
    [InlineData(JobStatus.WaitingReview, JobStatus.Running)]
    public void Allowed_moves_succeed(JobStatus from, JobStatus to)
    {
        Assert.True(JobRules.CanTransition(from, to));
        var next = JobRules.Transition(NewJob(from), to, T1, error: to == JobStatus.Failed ? "boom" : null,
            artifacts: to == JobStatus.WaitingReview ? [new Artifact("preview.mp4", "video/mp4", 10)] : null);
        Assert.Equal(to, next.Status);
        Assert.Equal(T1, next.UpdatedAt);
        Assert.Equal(T0, next.CreatedAt);
    }

    [Fact]
    public void Every_move_not_in_the_table_throws()
    {
        var all = Enum.GetValues<JobStatus>();
        var checkedPairs = 0;
        foreach (var from in all)
            foreach (var to in all)
            {
                if (JobRules.NextStates(from).Contains(to)) continue;
                var ex = Assert.Throws<InvalidJobTransitionException>(() => JobRules.Transition(NewJob(from), to, T1));
                Assert.Equal(from, ex.From);
                Assert.Equal(to, ex.To);
                checkedPairs++;
            }
        // 8 states x 8 targets = 64 pairs, 13 allowed.
        Assert.Equal(51, checkedPairs);
    }

    [Theory]
    [InlineData(JobStatus.Delivered)]
    [InlineData(JobStatus.Failed)]
    [InlineData(JobStatus.Cancelled)]
    public void Finished_states_have_no_way_out(JobStatus end) => Assert.Empty(JobRules.NextStates(end));

    [Fact]
    public void A_blocked_job_can_only_be_run_again_or_given_up()
    {
        Assert.Equal([JobStatus.Queued, JobStatus.Cancelled], JobRules.NextStates(JobStatus.Blocked));
    }

    [Fact]
    public void Blocking_retrying_and_cancelling_are_all_written_to_the_job_log_and_nothing_is_lost()
    {
        var blocked = JobRules.Transition(NewJob(JobStatus.Queued), JobStatus.Blocked, T1, "超過上限");
        Assert.Equal("超過上限", blocked.Error);
        var retried = JobRules.Transition(blocked, JobStatus.Queued, T1.AddMinutes(1));
        Assert.Null(retried.Error);
        var blockedAgain = JobRules.Transition(retried, JobStatus.Blocked, T1.AddMinutes(2), "還是超過");
        var cancelled = JobRules.Transition(blockedAgain, JobStatus.Cancelled, T1.AddMinutes(3), blockedAgain.Error);
        Assert.Equal("還是超過", cancelled.Error);
        Assert.Equal(["blocked", "retried", "blocked", "cancelled"], cancelled.Log.Select(l => l.Kind));
        Assert.Equal(["超過上限", null, "還是超過", "還是超過"], cancelled.Log.Select(l => l.Detail));
    }

    [Fact]
    public void A_job_file_from_before_the_log_existed_still_reads()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<Job>(
            "{\"id\":\"job-0123456789ab\",\"bearId\":\"editor-bear\",\"originalName\":\"a.mp4\",\"inputFile\":\"source.mp4\",\"status\":0,\"createdAt\":\"2026-12-12T09:00:00+00:00\",\"updatedAt\":\"2026-12-12T09:00:00+00:00\",\"error\":null,\"artifacts\":[]}");
        Assert.NotNull(old);
        Assert.Empty(old.Log);
    }

    [Fact]
    public void Queued_cannot_jump_to_review_without_running()
    {
        Assert.False(JobRules.CanTransition(JobStatus.Queued, JobStatus.WaitingReview));
        Assert.False(JobRules.CanTransition(JobStatus.Queued, JobStatus.Delivered));
    }

    [Fact]
    public void Error_is_kept_only_for_failed_and_artifacts_only_for_review()
    {
        var running = JobRules.Transition(NewJob(), JobStatus.Running, T1, error: "ignored");
        Assert.Null(running.Error);
        Assert.Empty(running.Artifacts);

        var review = JobRules.Transition(running, JobStatus.WaitingReview, T1, artifacts: [new Artifact("preview.mp4", "video/mp4", 5)]);
        Assert.Single(review.Artifacts);

        // A redo clears the old result: the artifact list never describes a pass that is no longer the current one.
        var redo = JobRules.Transition(review, JobStatus.Running, T1);
        Assert.Empty(redo.Artifacts);

        var failed = JobRules.Transition(NewJob(JobStatus.Running), JobStatus.Failed, T1, error: "壞了");
        Assert.Equal("壞了", failed.Error);
    }

    [Theory]
    [InlineData("job-0123456789ab", true)]
    [InlineData("job-0123456789AB", false)]
    [InlineData("job-0123456789a", false)]
    [InlineData("job-0123456789abc", false)]
    [InlineData("../job-0123456789ab", false)]
    [InlineData("job-0123456789ab/..", false)]
    [InlineData("", false)]
    public void Job_ids_are_exactly_job_dash_12_lowercase_hex(string id, bool ok) => Assert.Equal(ok, JobRules.IsJobId(id));

    [Theory]
    [InlineData("preview.mp4", true)]
    [InlineData("Preview_1-final.mov", true)]
    [InlineData("a", true)]
    [InlineData("..", false)]
    [InlineData("a..b.mp4", false)]
    [InlineData(".hidden.mp4", false)]
    [InlineData("../preview.mp4", false)]
    [InlineData("sub/preview.mp4", false)]
    [InlineData("sub\\preview.mp4", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("preview.mp4\0.png", false)]
    [InlineData("preview.mp4 ", false)]
    [InlineData("%2e%2e", false)]
    [InlineData("", false)]
    public void Artifact_names_are_one_plain_path_segment(string name, bool ok) => Assert.Equal(ok, JobRules.IsArtifactName(name));

    [Fact]
    public void Artifact_name_longer_than_64_is_refused() => Assert.False(JobRules.IsArtifactName(new string('a', 65)));

    [Theory]
    [InlineData("preview.mp4", "video/mp4")]
    [InlineData("preview.MOV", "video/quicktime")]
    [InlineData("cover.png", "image/png")]
    [InlineData("page.html", null)]
    [InlineData("image.svg", null)]
    [InlineData("noext", null)]
    public void Only_known_artifact_types_have_a_content_type(string name, string? expected) =>
        Assert.Equal(expected, JobRules.ContentTypeFor(name));

    [Theory]
    [InlineData("clip.mp4", "clip.mp4")]
    [InlineData("C:\\Users\\x\\clip.mp4", "clip.mp4")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("  ", "未命名")]
    [InlineData(null, "未命名")]
    [InlineData("a\u0007b\nc.mp4", "abc.mp4")]
    public void Display_name_has_no_path_and_no_control_characters(string? raw, string expected) =>
        Assert.Equal(expected, JobRules.DisplayName(raw));

    [Fact]
    public void Display_name_is_cut_at_80_characters() => Assert.Equal(80, JobRules.DisplayName(new string('x', 200)).Length);

    // ---- P4-b: taking an approval back ----

    private static Job ApprovedPublishJob(JobStatus status = JobStatus.WaitingReview, string owner = "publish-bear", bool approved = true) =>
        NewJob(status) with
        {
            OwnerBearId = owner,
            Approval = approved ? new ApprovalRecord(T0, "human", "abc123abc123abc123", Simulated: true) : null,
            Artifacts = [new Artifact("publish-plan.json", "application/json", 10, "ff")],
        };

    [Fact]
    public void Revoking_returns_the_job_to_the_lock_with_no_approval_and_one_log_entry()
    {
        var record = new Artifact("publish-plan.revoked-x.json", "application/json", 10, "ff");
        var next = JobRules.Revoke(ApprovedPublishJob(), T1, [record], "收回了");
        Assert.Equal(JobStatus.AwaitingApproval, next.Status);
        Assert.Null(next.Approval);
        Assert.Equal(T1, next.UpdatedAt);
        Assert.Equal([record], next.Artifacts);
        var entry = Assert.Single(next.Log);
        Assert.Equal(("revoked", T1, "收回了"), (entry.Kind, entry.Utc, entry.Detail));
    }

    [Theory]
    [InlineData(JobStatus.Queued, "publish-bear", true)]
    [InlineData(JobStatus.Running, "publish-bear", true)]
    [InlineData(JobStatus.AwaitingApproval, "publish-bear", true)]   // not approved yet
    [InlineData(JobStatus.WaitingReview, "publish-bear", false)]     // waiting for review but no approval on it
    [InlineData(JobStatus.WaitingReview, "support-bear", true)]      // already with the next bear
    [InlineData(JobStatus.Queued, "support-bear", true)]             // handed on, not yet picked up
    [InlineData(JobStatus.Delivered, "publish-bear", true)]          // archived
    [InlineData(JobStatus.Failed, "publish-bear", true)]
    public void Only_approved_publish_work_that_has_not_been_handed_on_can_be_revoked(JobStatus status, string owner, bool approved)
    {
        var job = ApprovedPublishJob(status, owner, approved);
        Assert.Throws<InvalidJobTransitionException>(() => JobRules.Revoke(job, T1, [], null));
    }

    [Fact]
    public void Approving_writes_an_approved_entry_in_the_log_and_the_approval_history_grows_with_each_round()
    {
        var held = NewJob(JobStatus.AwaitingApproval) with { OwnerBearId = "publish-bear" };
        var approval = new ApprovalRecord(T1, "human", "h", Simulated: true);
        var approved = JobRules.Transition(held, JobStatus.WaitingReview, T1, approval: approval);
        Assert.Equal(["approved"], approved.Log.Select(l => l.Kind));
        var revoked = JobRules.Revoke(approved, T1.AddMinutes(1), [], null);
        var again = JobRules.Transition(revoked, JobStatus.WaitingReview, T1.AddMinutes(2), approval: approval);
        Assert.Equal(["approved", "revoked", "approved"], again.Log.Select(l => l.Kind));
    }
}
