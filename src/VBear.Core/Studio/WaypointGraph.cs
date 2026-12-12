namespace VBear.Core.Studio;

/// <summary>A shortest route on the waypoint graph: node ids from start to end, and its length in grid cells.</summary>
public sealed record GraphPath(IReadOnlyList<string> Ids, double Length);

/// <summary>
/// The walking graph of the office. Links are treated as two-way. The shortest route is found with Dijkstra
/// (edge length = straight-line distance between two nodes in cells); ties are broken by node id so the same
/// layout always gives the same route.
/// </summary>
public sealed class WaypointGraph
{
    private readonly Dictionary<string, Waypoint> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SortedSet<string>> _edges = new(StringComparer.Ordinal);

    public WaypointGraph(IEnumerable<Waypoint> waypoints)
    {
        foreach (var w in waypoints)
        {
            _nodes[w.Id] = w;
            _edges.TryAdd(w.Id, new SortedSet<string>(StringComparer.Ordinal));
        }
        foreach (var w in _nodes.Values)
            foreach (var link in w.Links ?? [])
                if (_nodes.ContainsKey(link) && link != w.Id)
                {
                    _edges[w.Id].Add(link);
                    _edges[link].Add(w.Id);
                }
    }

    public bool Contains(string id) => _nodes.ContainsKey(id);

    public Waypoint? Find(string id) => _nodes.GetValueOrDefault(id);

    /// <summary>The shortest route, or null when either node is unknown or they are not connected.</summary>
    public GraphPath? ShortestPath(string from, string to)
    {
        if (!_nodes.ContainsKey(from) || !_nodes.ContainsKey(to)) return null;
        if (from == to) return new GraphPath([from], 0);

        var dist = new Dictionary<string, double>(StringComparer.Ordinal) { [from] = 0 };
        var previous = new Dictionary<string, string>(StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        var queue = new PriorityQueue<string, (double Distance, string Id)>(new ByDistanceThenId());
        queue.Enqueue(from, (0, from));

        while (queue.TryDequeue(out var node, out _))
        {
            if (!done.Add(node)) continue;
            if (node == to) break;
            foreach (var next in _edges[node])
            {
                if (done.Contains(next)) continue;
                var candidate = dist[node] + Distance(node, next);
                if (!dist.TryGetValue(next, out var known) || candidate < known - 1e-9)
                {
                    dist[next] = candidate;
                    previous[next] = node;
                    queue.Enqueue(next, (candidate, next));
                }
            }
        }

        if (!dist.ContainsKey(to) || !done.Contains(to)) return null;
        var ids = new List<string> { to };
        for (var at = to; previous.TryGetValue(at, out var before); at = before) ids.Add(before);
        ids.Reverse();
        return new GraphPath(ids, dist[to]);
    }

    private double Distance(string a, string b)
    {
        var (p, q) = (_nodes[a], _nodes[b]);
        var (dx, dy) = (p.GridX - q.GridX, p.GridY - q.GridY);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// Distances are compared at a fixed precision (micro-cell), and only then by id. A tolerance-based "nearly equal"
    /// test is not transitive, so a queue ordered by it could pick different routes for the same layout.
    /// </summary>
    public sealed class ByDistanceThenId : IComparer<(double Distance, string Id)>
    {
        public const int Decimals = 6;

        public int Compare((double Distance, string Id) x, (double Distance, string Id) y)
        {
            var d = Math.Round(x.Distance, Decimals).CompareTo(Math.Round(y.Distance, Decimals));
            return d != 0 ? d : string.CompareOrdinal(x.Id, y.Id);
        }
    }
}
