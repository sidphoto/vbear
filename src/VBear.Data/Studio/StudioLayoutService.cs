using VBear.Core.Studio;

namespace VBear.Data.Studio;

/// <summary>Holds the current layout in memory, validates changes and saves each accepted change with a new revision.</summary>
public sealed class StudioLayoutService
{
    private readonly object _gate = new();
    private readonly StudioLayoutStore _store;
    private StudioLayout? _current;

    public StudioLayoutService(StudioLayoutStore store) => _store = store;

    public StudioLayout Current
    {
        get { lock (_gate) return Loaded(); }
    }

    // The walking graph is derived from the objects, so a file saved by an older build gets a fresh one on load.
    private StudioLayout Loaded() => _current ??= Rebuilt(_store.Load());

    private static StudioLayout Rebuilt(StudioLayout layout) =>
        layout with { Waypoints = WaypointGraphBuilder.Build(layout.Objects, layout.Columns, layout.Rows) };

    /// <summary>
    /// Adds an uploaded object at the first free spot and saves (revision + 1). <paramref name="behavior"/> decides the
    /// kind: none is a decoration, anything else an interactive anchor.
    /// </summary>
    public MoveResult AddCustomObject(string objectId, string name, AnchorBehavior behavior, string assetId, int widthCells, int heightCells)
    {
        lock (_gate)
        {
            var current = Loaded();
            var kind = behavior == AnchorBehavior.None ? ObjectKind.Decoration : ObjectKind.InteractiveAnchor;
            if (current.Objects.Count(o => o.AssetId.StartsWith("custom-", StringComparison.Ordinal)) >= StudioLayoutPlacement.MaxCustomObjects)
                return MoveResult.Invalid([$"自訂物件最多 {StudioLayoutPlacement.MaxCustomObjects} 個，請先整理再上傳。"]);
            if (StudioLayoutPlacement.FindFreeSpot(current, kind, widthCells, heightCells) is not var (x, y))
                return MoveResult.Invalid(["辦公室已經沒有放得下這個物件的空位。"]);

            var result = StudioLayoutPlacement.Add(current,
                new StudioObject(objectId, name, kind, behavior, assetId, x, y, widthCells, heightCells, 1, null));
            if (!result.Succeeded) return result;

            var saved = result.Layout! with { Revision = current.Revision + 1 };
            _store.Save(saved);
            _current = saved;
            return MoveResult.Ok(saved);
        }
    }

    /// <summary>Moves one object. On success the saved layout (revision + 1) is in <see cref="MoveResult.Layout"/>.</summary>
    public MoveResult Move(string objectId, int gridX, int gridY)
    {
        lock (_gate)
        {
            var current = Loaded();
            var result = StudioLayoutValidator.Move(current, objectId, gridX, gridY);
            if (!result.Succeeded) return result;

            var saved = result.Layout! with { Revision = current.Revision + 1 };
            _store.Save(saved);
            _current = saved;
            return MoveResult.Ok(saved);
        }
    }
}
