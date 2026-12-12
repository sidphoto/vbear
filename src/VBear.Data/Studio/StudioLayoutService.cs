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
        get { lock (_gate) return _current ??= _store.Load(); }
    }

    /// <summary>Moves one object. On success the saved layout (revision + 1) is in <see cref="MoveResult.Layout"/>.</summary>
    public MoveResult Move(string objectId, int gridX, int gridY)
    {
        lock (_gate)
        {
            var current = _current ??= _store.Load();
            var result = StudioLayoutValidator.Move(current, objectId, gridX, gridY);
            if (!result.Succeeded) return result;

            var saved = result.Layout! with { Revision = current.Revision + 1 };
            _store.Save(saved);
            _current = saved;
            return MoveResult.Ok(saved);
        }
    }
}
