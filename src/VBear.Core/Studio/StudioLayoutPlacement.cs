namespace VBear.Core.Studio;

/// <summary>
/// Where things may go. Decision (P1-d): workstations and interactive anchors are the spots a bear stands at, so two
/// of them may not overlap each other; decorations and HUD widgets may overlap anything. The rule is checked only
/// when something is moved or added, so a layout file that already has overlaps still loads.
/// </summary>
public static class StudioLayoutPlacement
{
    public const int MaxCustomObjects = 50;

    public static bool IsBlocking(StudioObject o) => o.Kind is ObjectKind.Workstation or ObjectKind.InteractiveAnchor;

    public static bool Overlaps(int ax, int ay, int aw, int ah, StudioObject b) =>
        ax < b.GridX + b.WidthCells && b.GridX < ax + aw && ay < b.GridY + b.HeightCells && b.GridY < ay + ah;

    /// <summary>The blocking object that a <paramref name="kind"/> object placed here would sit on, or null.</summary>
    public static StudioObject? BlockedBy(StudioLayout layout, string id, ObjectKind kind, int x, int y, int w, int h)
    {
        if (kind is not (ObjectKind.Workstation or ObjectKind.InteractiveAnchor)) return null;
        return layout.Objects.FirstOrDefault(o => o.Id != id && IsBlocking(o) && Overlaps(x, y, w, h, o));
    }

    /// <summary>The first free spot for a new object, looking below the corridor first, then anywhere. Null if the floor is full.</summary>
    public static (int X, int Y)? FindFreeSpot(StudioLayout layout, ObjectKind kind, int w, int h)
    {
        if (w < 1 || h < 1 || w > layout.Columns || h > layout.Rows) return null;
        var corridor = WaypointGraphBuilder.HallRow(layout.Objects, layout.Columns, layout.Rows);
        var startRows = new[] { Math.Min(corridor + 1, layout.Rows - h), 0 };
        foreach (var startY in startRows.Distinct())
            for (var y = startY; y + h <= layout.Rows; y++)
                for (var x = 0; x + w <= layout.Columns; x++)
                {
                    var taken = kind is ObjectKind.Workstation or ObjectKind.InteractiveAnchor
                        ? BlockedBy(layout, "", kind, x, y, w, h) is not null
                        : layout.Objects.Any(o => Overlaps(x, y, w, h, o));
                    if (!taken) return (x, y);
                }
        return null;
    }

    /// <summary>Adds an object whose position was already chosen. Rebuilds the walking graph.</summary>
    public static MoveResult Add(StudioLayout layout, StudioObject obj)
    {
        var errors = new List<string>();
        if (layout.Objects.Any(o => o.Id == obj.Id)) errors.Add($"物件編號 {obj.Id} 已經存在。");
        if (string.IsNullOrWhiteSpace(obj.AssetId)) errors.Add($"物件 {obj.Id} 沒有指定圖片。");
        errors.AddRange(StudioLayoutValidator.BoundsErrors(layout, obj.Id, obj.GridX, obj.GridY, obj.WidthCells, obj.HeightCells));
        if (errors.Count == 0 && BlockedBy(layout, obj.Id, obj.Kind, obj.GridX, obj.GridY, obj.WidthCells, obj.HeightCells) is { } other)
            errors.Add($"放在 ({obj.GridX}, {obj.GridY}) 會壓到「{other.Name}」。");
        if (errors.Count > 0) return MoveResult.Invalid(errors);

        var objects = new List<StudioObject>(layout.Objects) { obj };
        return MoveResult.Ok(layout with
        {
            Objects = objects,
            Waypoints = WaypointGraphBuilder.Build(objects, layout.Columns, layout.Rows),
        });
    }
}
