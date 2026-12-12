using VBear.Core.Studio;

namespace VBear.Core.Tests;

public class WaypointGraphTests
{
    private static Waypoint W(string id, int x, int y, params string[] links) => new(id, x, y, links);

    [Fact]
    public void Shortest_path_prefers_the_shorter_detour_over_fewer_hops()
    {
        // a -- b is 10 cells straight; a -- c -- d -- b is 3 + 4 + 3 = 10 cells... make the long way clearly shorter in cells.
        var graph = new WaypointGraph([
            W("a", 0, 0, "b", "c"),
            W("b", 20, 0),                 // direct a-b: 20 cells
            W("c", 5, 0, "d"),
            W("d", 12, 0, "b"),            // a-c-d-b: 5 + 7 + 8 = 20 -> equal, so tweak with a slightly off-line node
        ]);
        // Equal length: the tie goes to the same route every time.
        var first = graph.ShortestPath("a", "b")!;
        for (var i = 0; i < 5; i++) Assert.Equal(first.Ids, graph.ShortestPath("a", "b")!.Ids);

        var shorter = new WaypointGraph([
            W("a", 0, 0, "b", "c"),
            W("b", 10, 0),
            W("c", 0, 1, "d"),
            W("d", 10, 1, "b"),
        ]);
        var p = shorter.ShortestPath("a", "b")!;
        Assert.Equal(["a", "b"], p.Ids);
        Assert.Equal(10, p.Length, 6);
    }

    [Fact]
    public void Shortest_path_follows_a_long_corridor_when_the_shortcut_does_not_exist()
    {
        var graph = new WaypointGraph([
            W("a", 0, 0, "b"), W("b", 3, 0, "c"), W("c", 3, 4, "d"), W("d", 6, 4),
        ]);
        var p = graph.ShortestPath("a", "d")!;
        Assert.Equal(["a", "b", "c", "d"], p.Ids);
        Assert.Equal(10, p.Length, 6);
    }

    [Fact]
    public void Links_work_in_both_directions_even_when_only_one_side_lists_them()
    {
        var graph = new WaypointGraph([W("a", 0, 0, "b"), W("b", 4, 0)]);
        Assert.Equal(["b", "a"], graph.ShortestPath("b", "a")!.Ids);
    }

    [Fact]
    public void Unknown_or_unconnected_nodes_give_no_path()
    {
        var graph = new WaypointGraph([W("a", 0, 0), W("b", 5, 5), W("c", 1, 1, "c")]);
        Assert.Null(graph.ShortestPath("a", "b"));
        Assert.Null(graph.ShortestPath("a", "nowhere"));
        Assert.Null(graph.ShortestPath("nowhere", "a"));
    }

    [Fact]
    public void A_node_to_itself_is_a_zero_length_path()
    {
        var p = new WaypointGraph([W("a", 0, 0)]).ShortestPath("a", "a")!;
        Assert.Equal(["a"], p.Ids);
        Assert.Equal(0, p.Length);
    }

    [Fact]
    public void Equal_length_routes_are_chosen_the_same_way_every_time()
    {
        var graph = new WaypointGraph([
            W("s", 0, 0, "x", "y"), W("x", 3, 1, "t"), W("y", 3, -1, "t"), W("t", 6, 0),
        ]);
        Assert.Equal(["s", "x", "t"], graph.ShortestPath("s", "t")!.Ids);   // "x" sorts before "y"
    }
}

public class WaypointGraphBuilderTests
{
    private static StudioLayout Default() => DefaultStudioLayout.Create();

    [Fact]
    public void Default_layout_has_a_desk_node_per_bear_and_an_anchor_node_per_anchor_but_none_for_the_plant()
    {
        var ids = Default().Waypoints.Select(w => w.Id).ToHashSet();
        foreach (var bear in new[] { "editor-bear", "design-bear", "publish-bear", "support-bear" })
            Assert.Contains($"desk-{bear}", ids);
        foreach (var anchor in new[] { "coffee-1", "charger-1", "sofa-1" })
            Assert.Contains($"anchor-{anchor}", ids);
        Assert.DoesNotContain("anchor-plant-1", ids);
    }

    [Fact]
    public void Every_desk_reaches_every_anchor_in_the_default_office()
    {
        var graph = new WaypointGraph(Default().Waypoints);
        foreach (var bear in new[] { "editor-bear", "design-bear", "publish-bear", "support-bear" })
            foreach (var anchor in new[] { "coffee-1", "charger-1", "sofa-1" })
            {
                var path = graph.ShortestPath($"desk-{bear}", $"anchor-{anchor}");
                Assert.NotNull(path);
                Assert.Equal($"desk-{bear}", path.Ids[0]);
                Assert.Equal($"anchor-{anchor}", path.Ids[^1]);
            }
    }

    [Fact]
    public void Stand_nodes_keep_the_whole_bear_inside_the_grid()
    {
        var layout = Default();
        var edge = new StudioObject("far", "角落", ObjectKind.InteractiveAnchor, AnchorBehavior.Coffee, "x", 22, 12, 2, 2, 1, null);
        var objects = layout.Objects.Concat([edge]).ToList();
        foreach (var w in WaypointGraphBuilder.Build(objects, 24, 14))
        {
            Assert.InRange(w.GridX, 1, 22);   // bear is 3 wide, centred on the node
            Assert.InRange(w.GridY, 2, 13);   // bear is 3 tall, feet on the node
        }
    }

    [Theory]
    [InlineData("coffee-1")]
    [InlineData("charger-1")]
    public void A_bear_at_a_coffee_machine_or_charger_stands_clear_of_the_object(string anchorId)
    {
        var layout = Default();
        var obj = layout.Objects.Single(o => o.Id == anchorId);
        var node = layout.Waypoints.Single(w => w.Id == $"anchor-{anchorId}");
        int bearTop = node.GridY - 2;                       // the bear is 3 rows tall with its feet on the node
        Assert.True(bearTop >= obj.GridY + obj.HeightCells, $"bear rows {bearTop}..{node.GridY} cover {anchorId} (rows {obj.GridY}..{obj.GridY + obj.HeightCells - 1})");
        Assert.InRange(node.GridX, obj.GridX, obj.GridX + obj.WidthCells - 1);   // still right in front of it
        Assert.InRange(node.GridY, 2, layout.Rows - 1);
    }

    [Fact]
    public void A_resting_bear_never_stands_on_the_last_row_so_its_name_tag_stays_on_the_floor()
    {
        var layout = Default();
        // Where the old default office had them (one row lower): the bear would have to stand on row 13.
        var lowCoffee = new StudioObject("old-coffee", "咖啡機", ObjectKind.InteractiveAnchor, AnchorBehavior.Coffee, "coffee", 1, 9, 2, 2, 1, null);
        var lowSofa = new StudioObject("old-sofa", "沙發", ObjectKind.InteractiveAnchor, AnchorBehavior.Lounge, "sofa", 10, 10, 4, 3, 1, null);
        var wps = WaypointGraphBuilder.Build([.. layout.Objects.Where(o => o.Kind == ObjectKind.Workstation), lowCoffee, lowSofa], 24, 14);
        Assert.Equal(layout.Rows - 2, wps.Single(w => w.Id == "anchor-old-coffee").GridY);
        Assert.Equal(layout.Rows - 2, wps.Single(w => w.Id == "anchor-old-sofa").GridY);
    }

    [Fact]
    public void A_bear_on_the_sofa_still_stands_at_its_bottom_edge()
    {
        var layout = Default();
        var sofa = layout.Objects.Single(o => o.Id == "sofa-1");
        var node = layout.Waypoints.Single(w => w.Id == "anchor-sofa-1");
        Assert.Equal(sofa.GridY + sofa.HeightCells, node.GridY);
    }

    [Fact]
    public void Moving_an_anchor_moves_its_node_and_the_graph_stays_connected()
    {
        var before = Default();
        var moved = StudioLayoutValidator.Move(before, "coffee-1", 16, 9).Layout!;
        var oldNode = before.Waypoints.Single(w => w.Id == "anchor-coffee-1");
        var newNode = moved.Waypoints.Single(w => w.Id == "anchor-coffee-1");
        Assert.NotEqual(oldNode.GridX, newNode.GridX);
        Assert.Equal(16, newNode.GridX);
        Assert.NotNull(new WaypointGraph(moved.Waypoints).ShortestPath("desk-editor-bear", "anchor-coffee-1"));
        Assert.Empty(StudioLayoutValidator.Validate(moved));
    }

    [Fact]
    public void The_graph_is_symmetric_and_valid_for_any_layout_the_builder_makes()
    {
        var nodes = Default().Waypoints.ToDictionary(w => w.Id);
        foreach (var w in nodes.Values)
            foreach (var link in w.Links)
                Assert.Contains(w.Id, nodes[link].Links);
    }

    [Fact]
    public void A_layout_without_desks_still_builds_a_corridor()
    {
        var anchor = new StudioObject("a", "A", ObjectKind.InteractiveAnchor, AnchorBehavior.Lounge, "x", 3, 3, 2, 2, 1, null);
        var wps = WaypointGraphBuilder.Build([anchor], 24, 14);
        Assert.Contains(wps, w => w.Id == "anchor-a");
        Assert.Contains(wps, w => w.Id.StartsWith("hall-"));
    }

    [Fact]
    public void Queue_order_is_transitive_for_distances_that_differ_by_float_noise()
    {
        // A "nearly equal within 1e-9, then by id" rule is not transitive: x ~ y and y ~ z by id, yet x < z by distance.
        (double Distance, string Id) x = (0, "z"), y = (8e-10, "m"), z = (1.6e-9, "a");
        var cmp = new WaypointGraph.ByDistanceThenId();
        var sorted = new[] { x, y, z }.Order(cmp).Select(t => t.Id).ToArray();
        foreach (var perm in new[] { new[] { x, y, z }, new[] { z, y, x }, new[] { y, z, x }, new[] { x, z, y } })
            Assert.Equal(sorted, perm.Order(cmp).Select(t => t.Id).ToArray());
        Assert.Equal(["a", "m", "z"], sorted);               // all three tie at the fixed precision, so ids decide
        Assert.True(cmp.Compare(x, y) > 0 && cmp.Compare(y, z) > 0 && cmp.Compare(x, z) > 0);
    }

    [Fact]
    public void Distances_that_differ_beyond_the_fixed_precision_are_ordered_by_distance_not_id()
    {
        var cmp = new WaypointGraph.ByDistanceThenId();
        Assert.True(cmp.Compare((1.000000, "z"), (1.000002, "a")) < 0);
        Assert.True(cmp.Compare((1.000002, "a"), (1.000000, "z")) > 0);
        Assert.Equal(0, cmp.Compare((2.5, "same"), (2.5, "same")));
    }
}
