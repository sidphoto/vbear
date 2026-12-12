using VBear.Core.Bears;
using VBear.Core.Studio;

namespace VBear.Core.Tests;

public class BearBehaviorEngineTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private sealed class Rig
    {
        public TestClock Clock = new(Start);
        public BearRoster Roster;
        public BearBehaviorEngine Engine;
        public StudioLayout Layout = DefaultStudioLayout.Create();

        public Rig(StudioLayout? layout = null, double idleSeconds = 30, double dwellSeconds = 20)
        {
            Roster = new BearRoster(Clock);
            if (layout is not null) Layout = layout;
            Engine = new BearBehaviorEngine(Roster, Clock, new BehaviorOptions
            {
                IdleBeforeWander = TimeSpan.FromSeconds(idleSeconds),
                AnchorDwell = TimeSpan.FromSeconds(dwellSeconds),
            });
        }

        public IReadOnlyList<BearStateChanged> TickAfter(double seconds)
        {
            Clock.Advance(TimeSpan.FromSeconds(seconds));
            return Engine.Tick(Layout);
        }

        /// <summary>Puts every bear except <paramref name="bearId"/> to work so they stay out of the way.</summary>
        public Rig OnlyIdle(string bearId)
        {
            foreach (var b in BearCatalog.All.Where(b => b.Id != bearId)) Roster.Transition(b.Id, BearState.Working);
            return this;
        }

        public BearState StateOf(string bear) => Roster.Summaries().Single(b => b.Id == bear).State;
    }

    [Fact]
    public void A_bear_idle_for_29_seconds_stays_put_and_at_30_seconds_starts_walking()
    {
        var rig = new Rig();
        Assert.Empty(rig.TickAfter(29));
        Assert.Empty(rig.TickAfter(0.9));       // 29.9 s
        var changes = rig.TickAfter(0.1);       // 30.0 s
        Assert.NotEmpty(changes);
        Assert.All(changes, c => Assert.Equal(BearState.WalkingToAnchor, c.State));
        Assert.Equal(BearState.Idle, changes[0].FromState);
    }

    [Fact]
    public void The_walk_goes_from_the_desk_to_the_anchor_along_waypoints_that_exist()
    {
        var rig = new Rig();
        var walk = rig.TickAfter(30).Single(c => c.BearId == "editor-bear");

        Assert.Equal("desk-editor-bear", walk.Path![0]);
        Assert.Equal($"anchor-{walk.AnchorId}", walk.Path[^1]);
        var known = rig.Layout.Waypoints.Select(w => w.Id).ToHashSet();
        Assert.All(walk.Path, id => Assert.Contains(id, known));
        Assert.Equal(
            new WaypointGraph(rig.Layout.Waypoints).ShortestPath(walk.Path[0], walk.Path[^1])!.Ids, walk.Path);
    }

    [Fact]
    public void A_bear_arrives_rests_then_walks_home_and_becomes_idle_again()
    {
        var rig = new Rig();
        var walk = rig.TickAfter(30).Single(c => c.BearId == "editor-bear");
        var route = new WaypointGraph(rig.Layout.Waypoints).ShortestPath(walk.Path![0], walk.Path[^1])!;
        var walkSeconds = route.Length / BehaviorOptions.WalkCellsPerSecond;

        Assert.DoesNotContain(rig.TickAfter(walkSeconds - 0.5), c => c.BearId == "editor-bear");   // not there yet
        var arrive = rig.TickAfter(0.5).Single(c => c.BearId == "editor-bear");
        Assert.Equal(BearState.AtAnchor, arrive.State);
        Assert.Equal(walk.AnchorId, arrive.AnchorId);

        Assert.DoesNotContain(rig.TickAfter(19), c => c.BearId == "editor-bear");
        var home = rig.TickAfter(1).Single(c => c.BearId == "editor-bear");
        Assert.Equal(BearState.WalkingToAnchor, home.State);
        Assert.Equal("ws-editor-bear", home.AnchorId);
        Assert.Equal($"anchor-{walk.AnchorId}", home.Path![0]);
        Assert.Equal("desk-editor-bear", home.Path[^1]);

        var back = rig.TickAfter(walkSeconds + 0.1).Single(c => c.BearId == "editor-bear");
        Assert.Equal(BearState.Idle, back.State);
    }

    [Fact]
    public void Work_arriving_mid_walk_cancels_the_plan()
    {
        var rig = new Rig();
        rig.TickAfter(30);
        rig.Roster.Transition("editor-bear", BearState.Working);

        Assert.DoesNotContain(rig.TickAfter(60), c => c.BearId == "editor-bear");
        Assert.Equal(BearState.Working, rig.StateOf("editor-bear"));
    }

    [Fact]
    public void A_working_bear_never_wanders_and_the_idle_clock_restarts_when_it_finishes()
    {
        var rig = new Rig().OnlyIdle("editor-bear");
        rig.Roster.Transition("editor-bear", BearState.Working);
        Assert.Empty(rig.TickAfter(300));

        rig.Roster.Transition("editor-bear", BearState.Idle);
        Assert.Empty(rig.TickAfter(29));
        Assert.Single(rig.TickAfter(1));
    }

    [Fact]
    public void Bears_never_share_an_anchor_and_a_bear_without_a_free_anchor_stays_at_its_desk()
    {
        var rig = new Rig();
        var walks = rig.TickAfter(30);
        Assert.Equal(3, walks.Count);                                            // three anchors, four bears
        Assert.Equal(3, walks.Select(c => c.AnchorId).Distinct().Count());
        Assert.Equal(BearState.Idle, rig.StateOf("support-bear"));               // the fourth waits
    }

    [Fact]
    public void The_next_wander_visits_a_different_anchor_before_repeating()
    {
        var rig = new Rig().OnlyIdle("editor-bear");
        var visited = new List<string>();
        for (var i = 0; i < 1000 && visited.Count < 3; i++)
            if (rig.TickAfter(1).FirstOrDefault(c => c.State == BearState.WalkingToAnchor && c.AnchorId != "ws-editor-bear") is { } walk)
                visited.Add(walk.AnchorId!);
        Assert.Equal(3, visited.Distinct().Count());
    }

    [Fact]
    public void A_layout_without_any_anchor_gives_nothing_to_do()
    {
        var bare = DefaultStudioLayout.Create();
        var objects = bare.Objects.Where(o => o.Kind != ObjectKind.InteractiveAnchor).ToList();
        var layout = bare with { Objects = objects, Waypoints = WaypointGraphBuilder.Build(objects, 24, 14) };
        var rig = new Rig(layout);
        Assert.Empty(rig.TickAfter(100));
        Assert.Empty(rig.TickAfter(100));
    }

    [Fact]
    public void An_anchor_with_no_behaviour_is_not_a_place_to_rest()
    {
        var layout = DefaultStudioLayout.Create();
        var objects = layout.Objects
            .Select(o => o.Kind == ObjectKind.InteractiveAnchor ? o with { Behavior = AnchorBehavior.InboxDropZone } : o).ToList();
        var rig = new Rig(layout with { Objects = objects });
        Assert.Empty(rig.TickAfter(100));
    }

    [Fact]
    public void A_newly_added_custom_anchor_is_visited_before_ones_already_used()
    {
        var layout = DefaultStudioLayout.Create();
        var coffee = new StudioObject("obj-custom", "自製咖啡機", ObjectKind.InteractiveAnchor, AnchorBehavior.Coffee, "custom-000000000001", 3, 9, 2, 2, 1, null);
        var added = StudioLayoutPlacement.Add(layout, coffee).Layout!;
        var rig = new Rig(added);
        var walk = rig.TickAfter(30).Single(c => c.BearId == "editor-bear");
        Assert.Equal("obj-custom", walk.AnchorId);   // never visited and the closest to the editor desk
    }

    [Fact]
    public void Ticking_often_does_not_repeat_or_skip_steps()
    {
        var rig = new Rig();
        var seen = new List<string>();
        for (var i = 0; i < 400; i++)
            foreach (var c in rig.TickAfter(0.25).Where(c => c.BearId == "design-bear"))
                seen.Add(c.State.ToString());
        Assert.Equal(["WalkingToAnchor", "AtAnchor", "WalkingToAnchor", "Idle"], seen.Take(4));
    }
}
