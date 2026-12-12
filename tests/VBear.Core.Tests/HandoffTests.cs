using VBear.Core.Bears;
using VBear.Core.Handoff;
using VBear.Core.Jobs;

namespace VBear.Core.Tests;

public class HandoffTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    private static readonly string[] Everyone = ["editor-bear", "design-bear", "publish-bear", "support-bear", HandoffGraph.Archive, "nobody", "", "../x"];

    private static readonly HashSet<(string, string)> Allowed =
    [
        ("editor-bear", "design-bear"),
        ("editor-bear", "publish-bear"),
        ("design-bear", "publish-bear"),
        ("publish-bear", "support-bear"),
        ("support-bear", "archive"),
    ];

    [Fact]
    public void Graph_allows_exactly_the_five_edges_and_refuses_every_other_pair()
    {
        var pairs = 0;
        foreach (var from in Everyone)
            foreach (var to in Everyone)
            {
                Assert.Equal(Allowed.Contains((from, to)), HandoffGraph.IsAllowed(from, to));
                pairs++;
            }
        Assert.Equal(64, pairs);
        Assert.False(HandoffGraph.IsAllowed(null, "design-bear"));
        Assert.False(HandoffGraph.IsAllowed("editor-bear", null));
        Assert.Equal(5, HandoffGraph.Edges.Count);
    }

    [Fact]
    public void Nothing_leaves_the_archive_and_no_bear_hands_to_itself_or_back()
    {
        Assert.Empty(HandoffGraph.TargetsFrom(HandoffGraph.Archive));
        Assert.All(BearCatalog.All, b => Assert.False(HandoffGraph.IsAllowed(b.Id, b.Id)));
        Assert.False(HandoffGraph.IsAllowed("design-bear", "editor-bear"));
        Assert.Equal(["design-bear", "publish-bear"], HandoffGraph.TargetsFrom("editor-bear"));
    }

    [Fact]
    public void Every_edge_hands_over_something_the_receiver_accepts_and_every_bear_has_a_role()
    {
        Assert.Equal(BearCatalog.All.Select(b => b.Id).Order(), BearRole.All.Select(r => r.BearId).Order());
        foreach (var (from, to) in HandoffGraph.Edges.Where(e => e.To != HandoffGraph.Archive))
            Assert.Contains(BearRole.Find(from)!.Produces, BearRole.Find(to)!.Accepts);
    }

    [Fact]
    public void Only_the_publish_bear_needs_approval_and_an_unknown_bear_is_treated_as_needing_it()
    {
        Assert.Equal(["publish-bear"], BearRole.All.Where(r => r.RequiresApproval).Select(r => r.BearId));
        Assert.True(BearRole.RequiresApprovalFor("nobody"));
        Assert.True(BearRole.RequiresApprovalFor(null));
        Assert.False(BearRole.RequiresApprovalFor("design-bear"));
    }

    private static Job Reviewed(string bear = "editor-bear", params Artifact[] artifacts) =>
        new("job-0123456789ab", "editor-bear", "clip.mp4", "source.mp4", JobStatus.WaitingReview, T0, T0, null, artifacts) { OwnerBearId = bear };

    [Fact]
    public void Handoff_moves_ownership_keeps_the_old_files_by_reference_and_records_who_pressed_the_button()
    {
        var job = Reviewed(artifacts: new Artifact("preview.mp4", "video/mp4", 9, "ab"));
        var next = JobRules.Handoff(job, "design-bear", T0.AddMinutes(1));

        Assert.Equal((JobStatus.Queued, "design-bear", "design"), (next.Status, next.Owner, next.CurrentStage));
        Assert.Equal("editor-bear", next.BearId); // who first took the upload does not change
        Assert.Empty(next.Artifacts);
        var carried = Assert.Single(next.Inherited);
        Assert.Equal(("job-0123456789ab", "editor-bear", "preview.mp4", "ab"), (carried.SourceJobId, carried.FromBearId, carried.Artifact.Name, carried.Artifact.Sha256));
        var entry = Assert.Single(next.History);
        Assert.Equal(("editor-bear", "design-bear", "human", T0.AddMinutes(1)), (entry.From, entry.To, entry.ApprovedBy, entry.Utc));
    }

    [Fact]
    public void Handoff_refuses_a_pair_outside_the_graph_and_a_job_that_is_not_waiting_for_review()
    {
        Assert.Throws<ArgumentException>(() => JobRules.Handoff(Reviewed(), "support-bear", T0));
        Assert.Throws<ArgumentException>(() => JobRules.Handoff(Reviewed(), "archive", T0));
        foreach (var status in Enum.GetValues<JobStatus>().Where(s => s != JobStatus.WaitingReview))
            Assert.Throws<InvalidJobTransitionException>(() => JobRules.Handoff(Reviewed() with { Status = status }, "design-bear", T0));
    }

    [Fact]
    public void Publish_work_cannot_be_handed_on_before_a_human_approved_it()
    {
        var unapproved = Reviewed("publish-bear");
        Assert.Throws<InvalidJobTransitionException>(() => JobRules.Handoff(unapproved, "support-bear", T0));
        var approved = unapproved with { Approval = new ApprovalRecord(T0, "human", "h", true) };
        Assert.Equal("support-bear", JobRules.Handoff(approved, "support-bear", T0).Owner);
    }

    [Fact]
    public void Handing_to_the_archive_closes_the_job()
    {
        var closed = JobRules.Handoff(Reviewed("support-bear", new Artifact("support-result.json", "application/json", 3)), "archive", T0);
        Assert.Equal((JobStatus.Delivered, "archived"), (closed.Status, closed.CurrentStage));
        Assert.Single(closed.Artifacts); // nothing is dropped when closing
    }

    [Fact]
    public void The_approval_lock_is_in_the_state_table_not_only_in_the_orchestrator()
    {
        var running = Reviewed("publish-bear") with { Status = JobStatus.Running };
        Assert.Throws<InvalidJobTransitionException>(() => JobRules.Transition(running, JobStatus.WaitingReview, T0, artifacts: []));
        var held = JobRules.Transition(running, JobStatus.AwaitingApproval, T0, artifacts: [new Artifact("publish-draft.json", "application/json", 5)]);
        Assert.Equal(JobStatus.AwaitingApproval, held.Status);
        Assert.Single(held.Artifacts);
        // release needs a human's approval record
        Assert.Throws<InvalidJobTransitionException>(() => JobRules.Transition(held, JobStatus.WaitingReview, T0, artifacts: held.Artifacts));
        Assert.Throws<InvalidJobTransitionException>(() => JobRules.Transition(held, JobStatus.WaitingReview, T0, artifacts: held.Artifacts,
            approval: new ApprovalRecord(T0, "auto", "h", true)));
        var released = JobRules.Transition(held, JobStatus.WaitingReview, T0, artifacts: held.Artifacts, approval: new ApprovalRecord(T0, "human", "h", true));
        Assert.Equal("human", released.Approval!.ApprovedBy);
        // and the other bears never use the lock
        Assert.Throws<InvalidJobTransitionException>(() =>
            JobRules.Transition(Reviewed("design-bear") with { Status = JobStatus.Running }, JobStatus.AwaitingApproval, T0, artifacts: []));
    }

    [Fact]
    public void Blocked_keeps_its_reason_and_the_content_hash_changes_with_the_content_and_not_with_the_clock()
    {
        var blocked = JobRules.Transition(Reviewed() with { Status = JobStatus.Queued }, JobStatus.Blocked, T0, "超過上限");
        Assert.Equal("超過上限", blocked.Error);

        var a = Reviewed("publish-bear", new Artifact("publish-draft.json", "application/json", 5, "aa"));
        var h = ApprovalGate.ContentHash(a);
        Assert.Equal(h, ApprovalGate.ContentHash(a with { UpdatedAt = T0.AddHours(3) }));
        Assert.NotEqual(h, ApprovalGate.ContentHash(Reviewed("publish-bear", new Artifact("publish-draft.json", "application/json", 5, "bb"))));
        Assert.NotEqual(h, ApprovalGate.ContentHash(Reviewed("publish-bear", new Artifact("publish-draft.json", "application/json", 6, "aa"))));
        Assert.True(ApprovalGate.Matches(a, h));
        Assert.True(ApprovalGate.Matches(a, h.ToUpperInvariant()));
        Assert.False(ApprovalGate.Matches(a, null));
        Assert.False(ApprovalGate.Matches(a, ""));
        Assert.False(ApprovalGate.Matches(a, h[..^1] + (h[^1] == '0' ? "1" : "0")));
    }

    [Fact]
    public void Json_is_a_known_artifact_type_and_pages_still_are_not()
    {
        Assert.Equal("application/json", JobRules.ContentTypeFor("publish-plan.json"));
        Assert.Null(JobRules.ContentTypeFor("page.html"));
        Assert.Null(JobRules.ContentTypeFor("x.js"));
    }
}
