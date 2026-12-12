using VBear.Core.Bears;
using VBear.Core.Handoff;
using VBear.Core.Studio;
using VBear.Testing;

namespace VBear.Core.Tests;

public class HandoffChoreographerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private sealed class Events : IHandoffEvents
    {
        public List<BearStateChanged> Changes { get; } = [];
        public List<HandoffAcknowledged> Acks { get; } = [];
        public List<string> Order { get; } = [];
        public Task BearChangedAsync(BearStateChanged c, CancellationToken ct) { lock (Order) { Changes.Add(c); Order.Add($"{c.BearId}:{c.State}"); } return Task.CompletedTask; }
        public Task AcknowledgedAsync(HandoffAcknowledged a, CancellationToken ct) { lock (Order) { Acks.Add(a); Order.Add($"ack:{a.ToBearId}"); } return Task.CompletedTask; }
    }

    private sealed class Rig : IAsyncDisposable
    {
        public ManualTimeProvider Clock = new(Start);
        public BearRoster Roster;
        public Events Events = new();
        public StudioLayout Layout = DefaultStudioLayout.Create();
        public HashSet<string> HoldsWork = [];
        public HandoffChoreographer Walk;

        public Rig()
        {
            Roster = new BearRoster(Clock);
            Walk = new HandoffChoreographer(Roster, () => Layout, Clock, Events, bear => HoldsWork.Contains(bear));
        }

        public BearSummary Bear(string id) => Roster.Summaries().Single(b => b.Id == id);

        /// <summary>The bear has finished a job and waits for a human, as a delivered job's sender does.</summary>
        public Rig Reviewing(string id)
        {
            Roster.Transition(id, BearState.Working);
            Roster.Transition(id, BearState.WaitingReview);
            return this;
        }

        public GraphPath Route(string from, string to) =>
            new WaypointGraph(Layout.Waypoints).ShortestPath(WaypointGraphBuilder.DeskNodeId(from), WaypointGraphBuilder.DeskNodeId(to))!;

        public string DeskId(string bear) => Layout.Objects.Single(o => o.Kind == ObjectKind.Workstation && o.AssignedBotId == bear).Id;

        public ValueTask DisposeAsync() => Walk.DisposeAsync();
    }

    [Fact]
    public async Task The_sender_walks_the_shortest_route_from_its_desk_to_the_receivers_desk()
    {
        await using var rig = new Rig().Reviewing("editor-bear");
        var route = rig.Route("editor-bear", "design-bear");

        var walk = await rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None);

        Assert.Equal(TimeSpan.FromSeconds(route.Length / BehaviorOptions.WalkCellsPerSecond), walk);
        var change = Assert.Single(rig.Events.Changes);
        Assert.Equal(("editor-bear", BearState.WalkingHandoff, BearState.WaitingReview), (change.BearId, change.State, change.FromState));
        Assert.Equal(rig.DeskId("design-bear"), change.AnchorId);   // the receiver's desk, not the bear
        Assert.Equal(route.Ids, change.Path);
        Assert.Equal("desk-editor-bear", change.Path![0]);
        Assert.Equal("desk-design-bear", change.Path![^1]);
        Assert.True(route.Ids.Count >= 3, "the route goes along the corridor, not straight through the desks");
        // a window that connects now gets the same walk in its snapshot
        var snapshot = rig.Roster.Snapshots().Single(s => s.BearId == "editor-bear");
        Assert.Equal((BearState.WalkingHandoff, rig.DeskId("design-bear")), (snapshot.State, snapshot.AnchorId));
        Assert.Equal(route.Ids, snapshot.Path);
    }

    [Fact]
    public async Task Arrival_makes_the_receiver_say_received_for_two_seconds_and_sends_the_sender_home_on_the_clock()
    {
        await using var rig = new Rig().Reviewing("editor-bear");
        var route = rig.Route("editor-bear", "design-bear");
        var walk = (await rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None))!.Value;
        rig.Clock.Advance(walk);
        rig.Events.Changes.Clear();

        await rig.Walk.ArriveAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None);

        var ack = Assert.Single(rig.Events.Acks);
        Assert.Equal(("job-aaaaaaaaaaaa", "editor-bear", "design-bear", 2000), (ack.JobId, ack.FromBearId, ack.ToBearId, ack.DurationMs));
        Assert.Equal(Start + walk, ack.Utc);
        var home = Assert.Single(rig.Events.Changes);
        Assert.Equal((BearState.WalkingToAnchor, rig.DeskId("editor-bear")), (home.State, home.AnchorId));
        Assert.Equal(route.Ids.Reverse(), home.Path);
        Assert.True(rig.Walk.IsReturning("editor-bear"));

        await rig.Clock.WaitForTimersAsync();
        rig.Clock.Advance(walk - TimeSpan.FromMilliseconds(1));
        Assert.Equal(BearState.WalkingToAnchor, rig.Bear("editor-bear").State);   // one millisecond short: still walking
        rig.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await rig.Walk.WhenIdleAsync();
        Assert.Equal(BearState.Idle, rig.Bear("editor-bear").State);
        Assert.False(rig.Walk.IsReturning("editor-bear"));
        Assert.Equal(["editor-bear:WalkingHandoff", "ack:design-bear", "editor-bear:WalkingToAnchor", "editor-bear:Idle"], rig.Events.Order);
    }

    [Fact]
    public async Task A_sender_that_still_holds_finished_work_sits_down_again_instead_of_going_idle()
    {
        await using var rig = new Rig().Reviewing("editor-bear");
        rig.HoldsWork.Add("editor-bear");
        var walk = (await rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None))!.Value;
        await rig.Walk.ArriveAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None);
        await rig.Clock.WaitForTimersAsync();
        rig.Clock.Advance(walk);
        await rig.Walk.WhenIdleAsync();

        Assert.Equal(BearState.WaitingReview, rig.Bear("editor-bear").State);
    }

    [Fact]
    public async Task The_walk_home_does_not_touch_a_bear_that_something_else_already_moved()
    {
        await using var rig = new Rig().Reviewing("editor-bear");
        var walk = (await rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None))!.Value;
        await rig.Walk.ArriveAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None);
        rig.Roster.Transition("editor-bear", BearState.Working);   // a new upload sent it to work on the way home
        await rig.Clock.WaitForTimersAsync();
        rig.Clock.Advance(walk);
        await rig.Walk.WhenIdleAsync();

        Assert.Equal(BearState.Working, rig.Bear("editor-bear").State);
        Assert.False(rig.Walk.IsReturning("editor-bear"));
    }

    [Theory]
    [InlineData(BearState.WalkingToAnchor)]
    [InlineData(BearState.AtAnchor)]
    public async Task A_receiver_that_is_wandering_is_called_back_to_its_desk_before_the_sender_leaves(BearState wandering)
    {
        await using var rig = new Rig().Reviewing("editor-bear");
        rig.Roster.Transition("design-bear", BearState.WalkingToAnchor, "anchor-coffee", ["desk-design-bear", "hall-1"]);
        if (wandering == BearState.AtAnchor) rig.Roster.Transition("design-bear", BearState.AtAnchor, "anchor-coffee");

        await rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None);

        Assert.Equal(BearState.Idle, rig.Bear("design-bear").State);
        Assert.Equal(["design-bear:Idle", "editor-bear:WalkingHandoff"], rig.Events.Order);
        Assert.Equal(wandering, rig.Events.Changes[0].FromState);
    }

    [Fact]
    public async Task A_receiver_that_is_working_is_not_interrupted_the_handoff_waits_until_it_is_free()
    {
        await using var rig = new Rig().Reviewing("editor-bear");
        rig.Roster.Transition("design-bear", BearState.Working);

        var departing = rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None);
        await rig.Clock.WaitForTimersAsync();
        rig.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.False(departing.IsCompleted);
        Assert.Equal(BearState.WaitingReview, rig.Bear("editor-bear").State);   // the sender has not left
        Assert.Equal(BearState.Working, rig.Bear("design-bear").State);          // and the receiver was left alone
        Assert.Empty(rig.Events.Changes);

        rig.Roster.Transition("design-bear", BearState.WaitingReview);
        await rig.Clock.WaitForTimersAsync();
        rig.Clock.Advance(HandoffChoreographer.BusyPoll);
        Assert.NotNull(await departing);
        Assert.Equal(BearState.WalkingHandoff, rig.Bear("editor-bear").State);
    }

    [Fact]
    public async Task A_receiver_that_stays_busy_for_a_minute_ends_the_wait_with_a_busy_error_and_nobody_moves()
    {
        await using var rig = new Rig().Reviewing("editor-bear");
        rig.Roster.Transition("design-bear", BearState.Working);

        var departing = rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None);
        for (var waited = TimeSpan.Zero; waited < HandoffChoreographer.MaxBusyWait && !departing.IsCompleted; waited += HandoffChoreographer.BusyPoll)
        {
            await rig.Clock.WaitForTimersAsync();
            rig.Clock.Advance(HandoffChoreographer.BusyPoll);
        }

        var ex = await Assert.ThrowsAsync<HandoffBusyException>(() => departing);
        Assert.Equal("design-bear", ex.BearId);
        Assert.Contains("60 秒", ex.Message);
        Assert.Equal(BearState.WaitingReview, rig.Bear("editor-bear").State);
        Assert.Equal(BearState.Working, rig.Bear("design-bear").State);
        Assert.Empty(rig.Events.Changes);
    }

    [Fact]
    public async Task A_receiver_that_is_still_walking_home_from_an_earlier_handoff_is_waited_for()
    {
        // design hands to publish, and while it walks home a job for design arrives from the editor.
        await using var rig = new Rig().Reviewing("design-bear").Reviewing("editor-bear");
        var first = (await rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "design-bear", "publish-bear", CancellationToken.None))!.Value;
        await rig.Walk.ArriveAsync("job-aaaaaaaaaaaa", "design-bear", "publish-bear", CancellationToken.None);
        Assert.True(rig.Walk.IsReturning("design-bear"));

        var second = rig.Walk.DepartAsync("job-bbbbbbbbbbbb", "editor-bear", "design-bear", CancellationToken.None);
        await Task.Delay(30);
        Assert.False(second.IsCompleted);
        Assert.Equal(BearState.WaitingReview, rig.Bear("editor-bear").State);

        await rig.Clock.WaitForTimersAsync();
        rig.Clock.Advance(first);   // design is home
        Assert.NotNull(await second);
        Assert.Equal(BearState.WalkingHandoff, rig.Bear("editor-bear").State);
        Assert.Equal(BearState.Idle, rig.Bear("design-bear").State);
    }

    [Fact]
    public async Task A_sender_that_is_still_walking_home_waits_before_it_walks_again()
    {
        await using var rig = new Rig().Reviewing("editor-bear");
        rig.HoldsWork.Add("editor-bear");   // a second finished job is waiting on the editor
        var first = (await rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None))!.Value;
        await rig.Walk.ArriveAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None);

        var second = rig.Walk.DepartAsync("job-bbbbbbbbbbbb", "editor-bear", "publish-bear", CancellationToken.None);
        await Task.Delay(30);
        Assert.False(second.IsCompleted);

        await rig.Clock.WaitForTimersAsync();
        rig.Clock.Advance(first);   // home, and sitting down again with the second job
        Assert.NotNull(await second);
        Assert.Equal(BearState.WalkingHandoff, rig.Bear("editor-bear").State);
    }

    [Fact]
    public async Task A_sender_that_lost_its_state_after_a_restart_still_walks_from_idle()
    {
        await using var rig = new Rig();   // bears start Idle; the job on disk says WaitingReview
        var walk = await rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None);
        Assert.NotNull(walk);
        Assert.Equal(BearState.WalkingHandoff, rig.Bear("editor-bear").State);
    }

    [Fact]
    public async Task No_route_or_no_desk_means_no_walk_and_nothing_changes()
    {
        await using var rig = new Rig().Reviewing("editor-bear");
        Assert.Null(await rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "editor-bear", "nobody-bear", CancellationToken.None));
        Assert.Null(await rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "nobody-bear", "design-bear", CancellationToken.None));
        rig.Layout = rig.Layout with { Waypoints = [] };   // the graph is gone
        Assert.Null(await rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None));
        Assert.Empty(rig.Events.Changes);
        Assert.Equal(BearState.WaitingReview, rig.Bear("editor-bear").State);
    }

    [Fact]
    public async Task A_sender_that_never_walked_is_released_on_arrival_but_a_walking_bear_state_is_never_forced()
    {
        await using var rig = new Rig().Reviewing("editor-bear");
        // no departure: the sender is still WaitingReview when the job "arrives"
        await rig.Walk.ArriveAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None);
        Assert.Equal(BearState.Idle, rig.Bear("editor-bear").State);
        Assert.Single(rig.Events.Acks);   // the receiver still answers
    }

    [Fact]
    public async Task Handing_to_the_archive_has_no_receiver_so_no_received_bubble_and_the_sender_is_just_released()
    {
        await using var rig = new Rig().Reviewing("support-bear");
        await rig.Walk.ArriveAsync("job-aaaaaaaaaaaa", "support-bear", HandoffGraph.Archive, CancellationToken.None);
        Assert.Empty(rig.Events.Acks);
        Assert.Equal(BearState.Idle, rig.Bear("support-bear").State);

        await using var busy = new Rig().Reviewing("support-bear");
        busy.HoldsWork.Add("support-bear");
        await busy.Walk.ArriveAsync("job-bbbbbbbbbbbb", "support-bear", HandoffGraph.Archive, CancellationToken.None);
        Assert.Equal(BearState.WaitingReview, busy.Bear("support-bear").State);   // still has another finished job
    }

    [Fact]
    public async Task Shutting_down_while_a_bear_walks_home_ends_cleanly()
    {
        var rig = new Rig().Reviewing("editor-bear");
        await rig.Walk.DepartAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None);
        await rig.Walk.ArriveAsync("job-aaaaaaaaaaaa", "editor-bear", "design-bear", CancellationToken.None);
        await rig.Clock.WaitForTimersAsync();
        await rig.DisposeAsync();   // must neither hang nor throw
        Assert.False(rig.Walk.IsReturning("editor-bear"));
    }
}
