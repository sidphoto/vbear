namespace VBear.Core.Studio;

/// <summary>Checks a layout and returns user-facing zh-TW messages; an empty list means valid.</summary>
public static class StudioLayoutValidator
{
    public const int MaxGridSize = 64;

    public static IReadOnlyList<string> Validate(StudioLayout? layout)
    {
        var errors = new List<string>();
        if (layout is null) return ["佈局是空的。"];

        if (layout.SchemaVersion != StudioLayout.CurrentSchemaVersion)
            errors.Add($"不支援的佈局版本 {layout.SchemaVersion}（目前只支援 {StudioLayout.CurrentSchemaVersion}）。");
        if (layout.Columns < 1 || layout.Columns > MaxGridSize || layout.Rows < 1 || layout.Rows > MaxGridSize)
            errors.Add($"網格大小 {layout.Columns}×{layout.Rows} 不合理（每邊須在 1 到 {MaxGridSize} 之間）。");
        if (layout.Objects is null || layout.Waypoints is null)
            return [.. errors, "佈局缺少物件或走道節點清單。"];
        if (errors.Count > 0) return errors;

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var bots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var o in layout.Objects)
        {
            if (string.IsNullOrWhiteSpace(o.Id)) { errors.Add("有物件沒有編號。"); continue; }
            if (!ids.Add(o.Id)) errors.Add($"物件編號 {o.Id} 重複。");
            if (string.IsNullOrWhiteSpace(o.AssetId)) errors.Add($"物件 {o.Id} 沒有指定圖片。");
            if (!Enum.IsDefined(o.Kind)) errors.Add($"物件 {o.Id} 的種類不正確。");
            if (!Enum.IsDefined(o.Behavior)) errors.Add($"物件 {o.Id} 的互動行為不正確。");
            errors.AddRange(BoundsErrors(layout, o.Id, o.GridX, o.GridY, o.WidthCells, o.HeightCells));
            if (o.Kind == ObjectKind.Workstation)
            {
                if (string.IsNullOrWhiteSpace(o.AssignedBotId))
                    errors.Add($"工位 {o.Id} 必須綁定一隻熊。");
                else if (!bots.Add(o.AssignedBotId))
                    errors.Add($"熊 {o.AssignedBotId} 被綁在多個工位。");
            }
        }

        var waypointIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var w in layout.Waypoints)
        {
            if (string.IsNullOrWhiteSpace(w.Id)) { errors.Add("有走道節點沒有編號。"); continue; }
            if (!waypointIds.Add(w.Id)) errors.Add($"走道節點編號 {w.Id} 重複。");
            if (w.GridX < 0 || w.GridY < 0 || w.GridX >= layout.Columns || w.GridY >= layout.Rows)
                errors.Add($"走道節點 {w.Id} 超出網格。");
        }
        foreach (var w in layout.Waypoints.Where(w => !string.IsNullOrWhiteSpace(w.Id)))
            foreach (var link in w.Links ?? [])
                if (!waypointIds.Contains(link))
                    errors.Add($"走道節點 {w.Id} 連到不存在的節點 {link}。");

        return errors;
    }

    /// <summary>Errors for putting a <paramref name="width"/>×<paramref name="height"/> object with its corner at (x, y).</summary>
    public static IReadOnlyList<string> BoundsErrors(StudioLayout layout, string id, int x, int y, int width, int height)
    {
        var errors = new List<string>();
        if (width < 1 || height < 1)
            errors.Add($"物件 {id} 的寬高必須至少 1 格。");
        else if (x < 0 || y < 0 || x + width > layout.Columns || y + height > layout.Rows)
            errors.Add($"物件 {id} 放在 ({x}, {y}) 會超出 {layout.Columns}×{layout.Rows} 的網格。");
        return errors;
    }

    /// <summary>Returns the moved layout, or the reasons it cannot be moved.</summary>
    public static MoveResult Move(StudioLayout layout, string objectId, int gridX, int gridY)
    {
        var target = layout.Objects.FirstOrDefault(o => o.Id == objectId);
        if (target is null) return MoveResult.NotFound($"找不到物件 {objectId}。");

        var errors = BoundsErrors(layout, target.Id, gridX, gridY, target.WidthCells, target.HeightCells);
        if (errors.Count > 0) return MoveResult.Invalid(errors);

        if (StudioLayoutPlacement.BlockedBy(layout, target.Id, target.Kind, gridX, gridY, target.WidthCells, target.HeightCells) is { } other)
            return MoveResult.Invalid([$"放在 ({gridX}, {gridY}) 會壓到「{other.Name}」，工位和互動點不能互相重疊。"]);

        var objects = layout.Objects.Select(o => o.Id == objectId ? o with { GridX = gridX, GridY = gridY } : o).ToList();
        return MoveResult.Ok(layout with
        {
            Objects = objects,
            Waypoints = WaypointGraphBuilder.Build(objects, layout.Columns, layout.Rows),
        });
    }
}

public sealed record MoveResult(StudioLayout? Layout, IReadOnlyList<string> Errors, bool IsNotFound)
{
    public bool Succeeded => Layout is not null;
    public static MoveResult Ok(StudioLayout layout) => new(layout, [], false);
    public static MoveResult Invalid(IReadOnlyList<string> errors) => new(null, errors, false);
    public static MoveResult NotFound(string message) => new(null, [message], true);
}
