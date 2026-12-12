using VBear.Core.Studio;

namespace VBear.Core.Tests;

public class StudioPlacementTests
{
    private static StudioLayout Default() => DefaultStudioLayout.Create();

    [Fact]
    public void A_furniture_anchor_cannot_be_moved_onto_a_workstation()
    {
        var r = StudioLayoutValidator.Move(Default(), "sofa-1", 8, 3);
        Assert.False(r.Succeeded);
        Assert.Contains("圖文工位", r.Errors[0]);
    }

    [Fact]
    public void A_workstation_cannot_be_moved_onto_an_anchor()
    {
        Assert.False(StudioLayoutValidator.Move(Default(), "ws-editor-bear", 1, 8).Succeeded);
    }

    [Fact]
    public void Anchors_may_touch_edge_to_edge_but_not_overlap()
    {
        Assert.True(StudioLayoutValidator.Move(Default(), "coffee-1", 3, 9).Succeeded);    // x 3..4, charger starts at 5
        Assert.False(StudioLayoutValidator.Move(Default(), "coffee-1", 4, 9).Succeeded);   // x 4..5 hits the charger
    }

    [Fact]
    public void A_decoration_may_sit_on_anything_and_anything_may_sit_on_it()
    {
        Assert.True(StudioLayoutValidator.Move(Default(), "plant-1", 10, 9).Succeeded);    // on the sofa
        Assert.True(StudioLayoutValidator.Move(Default(), "sofa-1", 20, 9).Succeeded);     // over the plant
    }

    [Fact]
    public void An_object_is_never_blocked_by_itself()
    {
        Assert.True(StudioLayoutValidator.Move(Default(), "sofa-1", 10, 9).Succeeded);
        Assert.True(StudioLayoutValidator.Move(Default(), "sofa-1", 11, 9).Succeeded);
    }

    [Fact]
    public void A_stored_layout_that_already_overlaps_is_still_valid_so_old_files_load()
    {
        var d = Default();
        var overlapping = d with { Objects = [.. d.Objects.Select(o => o.Id == "coffee-1" ? o with { GridX = 5 } : o)] };
        Assert.Empty(StudioLayoutValidator.Validate(overlapping));
    }

    [Fact]
    public void A_rejected_move_changes_nothing()
    {
        var d = Default();
        var r = StudioLayoutValidator.Move(d, "sofa-1", 8, 3);
        Assert.Null(r.Layout);
        Assert.Equal(10, d.Objects.Single(o => o.Id == "sofa-1").GridX);
    }

    [Fact]
    public void Free_spot_is_below_the_corridor_and_next_to_the_existing_furniture()
    {
        var spot = StudioLayoutPlacement.FindFreeSpot(Default(), ObjectKind.InteractiveAnchor, 2, 2);
        Assert.Equal((3, 9), spot);
    }

    [Fact]
    public void Free_spot_skips_blocking_objects_but_a_decoration_looks_for_a_clear_floor()
    {
        var spot = StudioLayoutPlacement.FindFreeSpot(Default(), ObjectKind.Decoration, 2, 2)!.Value;
        var objects = Default().Objects;
        Assert.DoesNotContain(objects, o => StudioLayoutPlacement.Overlaps(spot.X, spot.Y, 2, 2, o));
    }

    [Fact]
    public void A_full_office_has_no_free_spot()
    {
        Assert.Null(StudioLayoutPlacement.FindFreeSpot(Default(), ObjectKind.InteractiveAnchor, 24, 14));
    }

    [Fact]
    public void Adding_an_object_rebuilds_the_walking_graph_and_rejects_duplicates_and_overlaps()
    {
        var d = Default();
        var machine = new StudioObject("obj-1", "咖啡機", ObjectKind.InteractiveAnchor, AnchorBehavior.Coffee, "custom-000000000001", 3, 9, 2, 2, 1, null);
        var ok = StudioLayoutPlacement.Add(d, machine);
        Assert.True(ok.Succeeded);
        Assert.Contains(ok.Layout!.Waypoints, w => w.Id == "anchor-obj-1");
        Assert.Empty(StudioLayoutValidator.Validate(ok.Layout));

        Assert.False(StudioLayoutPlacement.Add(ok.Layout, machine).Succeeded);                      // same id
        Assert.False(StudioLayoutPlacement.Add(d, machine with { Id = "obj-2", GridX = 1 }).Succeeded); // sits on coffee-1
        Assert.False(StudioLayoutPlacement.Add(d, machine with { Id = "obj-3", GridX = 23 }).Succeeded); // off the grid
    }
}
