using VBear.Core.Bears;

namespace VBear.Core.Tests;

public class BearStateMachineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 2, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_new_bear_is_idle_since_creation_time()
    {
        var m = new BearStateMachine("editor-bear", new TestClock(T0));
        Assert.Equal(BearState.Idle, m.State);
        Assert.Equal(T0, m.Since);
        var snap = m.Snapshot();
        Assert.Null(snap.FromState);
        Assert.Equal(BearState.Idle, snap.State);
    }

    [Theory]
    [InlineData(BearState.Idle, BearState.Working)]
    [InlineData(BearState.Idle, BearState.WalkingToAnchor)]
    [InlineData(BearState.Idle, BearState.WalkingHandoff)]         // a sender whose state was lost in a restart
    [InlineData(BearState.Working, BearState.WaitingReview)]
    [InlineData(BearState.Working, BearState.Idle)]
    [InlineData(BearState.WaitingReview, BearState.WalkingHandoff)]
    [InlineData(BearState.WaitingReview, BearState.Working)]
    [InlineData(BearState.WaitingReview, BearState.Idle)]
    [InlineData(BearState.WalkingHandoff, BearState.Idle)]
    [InlineData(BearState.WalkingHandoff, BearState.WalkingToAnchor)]   // the sender walks home
    [InlineData(BearState.WalkingToAnchor, BearState.WaitingReview)]    // home again, with finished work still waiting
    [InlineData(BearState.WalkingToAnchor, BearState.AtAnchor)]
    [InlineData(BearState.WalkingToAnchor, BearState.Idle)]
    [InlineData(BearState.WalkingToAnchor, BearState.Working)]
    [InlineData(BearState.AtAnchor, BearState.Idle)]
    [InlineData(BearState.AtAnchor, BearState.Working)]
    [InlineData(BearState.AtAnchor, BearState.WalkingToAnchor)]
    public void Legal_transitions_are_allowed(BearState from, BearState to) =>
        Assert.True(BearStateMachine.CanTransition(from, to));

    [Fact]
    public void Every_pair_not_in_the_table_is_illegal_and_throws_without_changing_state()
    {
        var legal = new HashSet<(BearState, BearState)>
        {
            (BearState.Idle, BearState.Working), (BearState.Idle, BearState.WalkingToAnchor), (BearState.Idle, BearState.WalkingHandoff),
            (BearState.Working, BearState.WaitingReview), (BearState.Working, BearState.Idle),
            (BearState.WaitingReview, BearState.WalkingHandoff), (BearState.WaitingReview, BearState.Working),
            (BearState.WaitingReview, BearState.Idle), (BearState.WalkingHandoff, BearState.Idle), (BearState.WalkingHandoff, BearState.WalkingToAnchor),
            (BearState.WalkingToAnchor, BearState.WaitingReview),
            (BearState.WalkingToAnchor, BearState.AtAnchor), (BearState.WalkingToAnchor, BearState.Idle),
            (BearState.WalkingToAnchor, BearState.Working), (BearState.AtAnchor, BearState.Idle),
            (BearState.AtAnchor, BearState.Working), (BearState.AtAnchor, BearState.WalkingToAnchor),
        };
        var all = Enum.GetValues<BearState>();
        var checkedPairs = 0;
        foreach (var from in all)
            foreach (var to in all)
            {
                Assert.Equal(legal.Contains((from, to)), BearStateMachine.CanTransition(from, to));
                if (legal.Contains((from, to))) continue;
                checkedPairs++;
                var m = MachineIn(from);
                var ex = Assert.Throws<InvalidBearTransitionException>(() => m.Transition(to));
                Assert.Equal(from, ex.From);
                Assert.Equal(to, ex.To);
                Assert.Equal(from, m.State);
            }
        Assert.Equal(all.Length * all.Length - legal.Count, checkedPairs);
    }

    [Fact]
    public void Transition_reports_from_to_and_uses_the_clock()
    {
        var clock = new TestClock(T0);
        var m = new BearStateMachine("design-bear", clock);
        clock.Advance(TimeSpan.FromSeconds(31));
        var change = m.Transition(BearState.Working);
        Assert.Equal("design-bear", change.BearId);
        Assert.Equal(BearState.Working, change.State);
        Assert.Equal(BearState.Idle, change.FromState);
        Assert.Equal(T0.AddSeconds(31), change.UtcTime);
        Assert.Equal(T0.AddSeconds(31), m.Since);
    }

    [Fact]
    public void Anchor_and_path_are_kept_for_walking_states_and_dropped_otherwise()
    {
        var m = new BearStateMachine("publish-bear", new TestClock(T0));
        var walk = m.Transition(BearState.WalkingToAnchor, "coffee-1", ["hall-1", "anchor-coffee-1"]);
        Assert.Equal("coffee-1", walk.AnchorId);
        Assert.Equal(["hall-1", "anchor-coffee-1"], walk.Path);

        var back = m.Transition(BearState.Idle, "coffee-1", ["x"]);
        Assert.Null(back.AnchorId);
        Assert.Null(back.Path);
    }

    [Fact]
    public void The_review_loop_works_end_to_end()
    {
        var m = new BearStateMachine("editor-bear", new TestClock(T0));
        m.Transition(BearState.Working);
        m.Transition(BearState.WaitingReview);
        m.Transition(BearState.WalkingHandoff);
        m.Transition(BearState.Idle);
        Assert.Equal(BearState.Idle, m.State);
    }

    [Fact]
    public void Roster_has_the_four_bears_idle_and_rejects_unknown_bears_and_illegal_moves()
    {
        var roster = new BearRoster(new TestClock(T0));
        Assert.Equal(["editor-bear", "design-bear", "publish-bear", "support-bear"], roster.Summaries().Select(s => s.Id));
        Assert.All(roster.Summaries(), s => Assert.Equal(BearState.Idle, s.State));
        Assert.All(roster.Snapshots(), s => Assert.Null(s.FromState));

        Assert.Throws<KeyNotFoundException>(() => roster.Transition("nobody-bear", BearState.Working));
        Assert.Throws<InvalidBearTransitionException>(() => roster.Transition("editor-bear", BearState.WaitingReview));
        roster.Transition("editor-bear", BearState.Working);
        Assert.Equal(BearState.Working, roster.Summaries()[0].State);
    }

    [Fact]
    public void Catalog_pairs_each_bear_with_its_sitting_and_standing_art()
    {
        var expected = new[]
        {
            ("editor-bear", "剪輯熊", "B01", "B02"), ("design-bear", "圖文熊", "B03", "B04"),
            ("publish-bear", "發布熊", "B05", "B06"), ("support-bear", "客服熊", "B07", "B08"),
        };
        Assert.Equal(expected, BearCatalog.All.Select(b => (b.Id, b.Name, b.SittingAssetId, b.StandingAssetId)));
        Assert.All(BearCatalog.All, b => Assert.Matches("^#[0-9A-F]{6}$", b.VColor));
    }

    private static BearStateMachine MachineIn(BearState target)
    {
        var m = new BearStateMachine("editor-bear", new TestClock(T0));
        BearState[] route = target switch
        {
            BearState.Idle => [],
            BearState.Working => [BearState.Working],
            BearState.WaitingReview => [BearState.Working, BearState.WaitingReview],
            BearState.WalkingHandoff => [BearState.Working, BearState.WaitingReview, BearState.WalkingHandoff],
            BearState.WalkingToAnchor => [BearState.WalkingToAnchor],
            BearState.AtAnchor => [BearState.WalkingToAnchor, BearState.AtAnchor],
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };
        foreach (var s in route) m.Transition(s);
        return m;
    }

    [Fact]
    public void A_snapshot_taken_mid_walk_carries_the_target_and_the_route()
    {
        var roster = new BearRoster(new TestClock(T0));
        string[] route = ["desk-editor-bear", "hall-6", "anchor-coffee-1"];
        roster.Transition("editor-bear", BearState.WalkingToAnchor, "coffee-1", route);

        var snap = roster.Snapshots().Single(s => s.BearId == "editor-bear");
        Assert.Equal(BearState.WalkingToAnchor, snap.State);
        Assert.Equal("coffee-1", snap.AnchorId);
        Assert.Equal(route, snap.Path);
        Assert.Null(snap.FromState);

        var summary = roster.Summaries().Single(s => s.Id == "editor-bear");
        Assert.Equal("coffee-1", summary.AnchorId);
        Assert.Equal(route, summary.Path);

        // The other bears are untouched.
        Assert.All(roster.Summaries().Where(s => s.Id != "editor-bear"), s => { Assert.Null(s.AnchorId); Assert.Null(s.Path); });
    }

    [Fact]
    public void The_route_is_kept_at_the_anchor_and_cleared_when_the_walk_is_over()
    {
        var roster = new BearRoster(new TestClock(T0));
        roster.Transition("editor-bear", BearState.WalkingToAnchor, "coffee-1", ["a", "b"]);
        roster.Transition("editor-bear", BearState.AtAnchor, "coffee-1", ["a", "b"]);
        Assert.Equal("coffee-1", roster.Summaries()[0].AnchorId);

        roster.Transition("editor-bear", BearState.Idle);
        Assert.Null(roster.Summaries()[0].AnchorId);
        Assert.Null(roster.Summaries()[0].Path);
        Assert.Null(roster.Snapshots()[0].AnchorId);
    }

    [Fact]
    public void A_later_change_to_the_callers_list_does_not_alter_the_stored_route()
    {
        var roster = new BearRoster(new TestClock(T0));
        var route = new List<string> { "a", "b" };
        roster.Transition("editor-bear", BearState.WalkingToAnchor, "coffee-1", route);
        route.Add("c");
        Assert.Equal(["a", "b"], roster.Summaries()[0].Path);
    }
}
