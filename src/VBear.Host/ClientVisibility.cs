namespace VBear.Host;

/// <summary>
/// Which connected windows are on screen. Each client reports it over the hub when it connects and whenever its page
/// becomes visible or hidden; the behaviour service ticks less often when nobody is looking.
/// </summary>
public sealed class ClientVisibility
{
    private readonly object _gate = new();
    private readonly Dictionary<string, bool> _clients = [];
    private readonly SemaphoreSlim _changed = new(0, 1);

    public int ConnectedCount { get { lock (_gate) return _clients.Count; } }

    public bool AnyVisible { get { lock (_gate) return _clients.ContainsValue(true); } }

    public void Set(string connectionId, bool visible)
    {
        bool before, after;
        lock (_gate)
        {
            before = _clients.ContainsValue(true);
            _clients[connectionId] = visible;
            after = _clients.ContainsValue(true);
        }
        if (before != after) Wake();
    }

    public void Remove(string connectionId)
    {
        bool before, after;
        lock (_gate)
        {
            before = _clients.ContainsValue(true);
            _clients.Remove(connectionId);
            after = _clients.ContainsValue(true);
        }
        if (before != after) Wake();
    }

    /// <summary>Waits up to <paramref name="timeout"/>, or until a window turns visible or the last visible one goes away.</summary>
    public Task<bool> WaitForChangeAsync(TimeSpan timeout, CancellationToken ct) => _changed.WaitAsync(timeout, ct);

    private void Wake()
    {
        try { _changed.Release(); } catch (SemaphoreFullException) { }
    }
}
