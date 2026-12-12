using System.Text.Json;
using VBear.Core.Studio;

namespace VBear.Core.Tests;

public class StudioLayoutTests
{
    private static StudioLayout Default() => DefaultStudioLayout.Create();

    [Fact]
    public void Default_layout_is_valid_24_by_14_with_four_bound_workstations_and_four_furniture_pieces()
    {
        var layout = Default();
        Assert.Empty(StudioLayoutValidator.Validate(layout));
        Assert.Equal((24, 14), (layout.Columns, layout.Rows));

        var desks = layout.Objects.Where(o => o.Kind == ObjectKind.Workstation).ToList();
        Assert.Equal(["editor-bear", "design-bear", "publish-bear", "support-bear"], desks.Select(d => d.AssignedBotId));
        Assert.Equal(["coffee", "charger", "sofa", "plant"],
            layout.Objects.Where(o => o.Kind != ObjectKind.Workstation).Select(o => o.AssetId));
        Assert.Contains(layout.Objects, o => o.Behavior == AnchorBehavior.Coffee);
        Assert.Contains(layout.Objects, o => o.Behavior == AnchorBehavior.Charge);
        Assert.Contains(layout.Objects, o => o.Behavior == AnchorBehavior.Lounge);
    }

    [Fact]
    public void Default_waypoint_graph_is_symmetric_and_connected()
    {
        var wps = Default().Waypoints.ToDictionary(w => w.Id);
        foreach (var w in wps.Values)
            foreach (var link in w.Links)
                Assert.Contains(w.Id, wps[link].Links);

        var seen = new HashSet<string>();
        var queue = new Queue<string>([wps.Keys.First()]);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!seen.Add(id)) continue;
            foreach (var n in wps[id].Links) queue.Enqueue(n);
        }
        Assert.Equal(wps.Count, seen.Count);
    }

    [Fact]
    public void Layout_round_trips_through_json_with_string_enums()
    {
        var options = StudioJson.Create();
        var json = JsonSerializer.Serialize(Default(), options);
        Assert.Contains("\"kind\":\"workstation\"", json);
        Assert.Contains("\"behavior\":\"coffee\"", json);
        var back = JsonSerializer.Deserialize<StudioLayout>(json, options)!;
        Assert.Equal(Default().Objects, back.Objects);
        Assert.Equal(Default().Waypoints.Select(w => (w.Id, w.GridX, w.GridY, string.Join(",", w.Links))),
            back.Waypoints.Select(w => (w.Id, w.GridX, w.GridY, string.Join(",", w.Links))));
    }

    [Fact]
    public void Object_outside_the_grid_is_rejected()
    {
        var bad = Default() with
        {
            Objects = [.. Default().Objects.Select(o => o.Id == "coffee-1" ? o with { GridX = 23 } : o)]
        };
        Assert.Contains(StudioLayoutValidator.Validate(bad), e => e.Contains("coffee-1") && e.Contains("超出"));
    }

    [Fact]
    public void Duplicate_object_ids_are_rejected()
    {
        var d = Default();
        var bad = d with { Objects = [.. d.Objects, d.Objects[0]] };
        Assert.Contains(StudioLayoutValidator.Validate(bad), e => e.Contains("重複"));
    }

    [Fact]
    public void Workstation_without_a_bear_is_rejected()
    {
        var d = Default();
        var bad = d with { Objects = [.. d.Objects.Select(o => o.Id == "ws-editor-bear" ? o with { AssignedBotId = null } : o)] };
        Assert.Contains(StudioLayoutValidator.Validate(bad), e => e.Contains("必須綁定"));
    }

    [Fact]
    public void One_bear_bound_to_two_workstations_is_rejected()
    {
        var d = Default();
        var bad = d with { Objects = [.. d.Objects.Select(o => o.Id == "ws-design-bear" ? o with { AssignedBotId = "editor-bear" } : o)] };
        Assert.Contains(StudioLayoutValidator.Validate(bad), e => e.Contains("多個工位"));
    }

    [Fact]
    public void Zero_size_and_unknown_waypoint_links_are_rejected()
    {
        var d = Default();
        var zero = d with { Objects = [.. d.Objects.Select(o => o.Id == "plant-1" ? o with { WidthCells = 0 } : o)] };
        Assert.NotEmpty(StudioLayoutValidator.Validate(zero));

        var dangling = d with { Waypoints = [.. d.Waypoints.Select((w, i) => i == 0 ? w with { Links = ["nowhere"] } : w)] };
        Assert.Contains(StudioLayoutValidator.Validate(dangling), e => e.Contains("nowhere"));
    }

    [Fact]
    public void Unsupported_schema_version_and_null_are_rejected()
    {
        Assert.NotEmpty(StudioLayoutValidator.Validate(Default() with { SchemaVersion = 99 }));
        Assert.NotEmpty(StudioLayoutValidator.Validate(null));
    }

    [Fact]
    public void Move_inside_the_grid_changes_only_that_object()
    {
        var d = Default();
        var r = StudioLayoutValidator.Move(d, "sofa-1", 12, 10);
        Assert.True(r.Succeeded);
        var sofa = r.Layout!.Objects.Single(o => o.Id == "sofa-1");
        Assert.Equal((12, 10), (sofa.GridX, sofa.GridY));
        Assert.Equal(d.Objects.Where(o => o.Id != "sofa-1"), r.Layout.Objects.Where(o => o.Id != "sofa-1"));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    [InlineData(21, 0)]   // 4 cells wide at x=21 -> 25 > 24
    [InlineData(0, 12)]   // 3 cells tall at y=12 -> 15 > 14
    public void Move_that_would_leave_the_grid_is_rejected(int x, int y)
    {
        var r = StudioLayoutValidator.Move(Default(), "sofa-1", x, y);
        Assert.False(r.Succeeded);
        Assert.False(r.IsNotFound);
        Assert.Contains("超出", r.Errors[0]);
    }

    [Fact]
    public void Move_of_an_unknown_object_is_not_found()
    {
        var r = StudioLayoutValidator.Move(Default(), "ghost", 1, 1);
        Assert.True(r.IsNotFound);
    }
}
