namespace VBear.Core.Studio;

/// <summary>
/// Derives the walking graph from where things are, so moving or adding an object never leaves the graph stale.
/// A waypoint is the cell under a bear's feet; a bear is drawn 3 cells wide and tall around it.
/// <list type="bullet">
/// <item><c>desk-{bearId}</c>: in front of each workstation (two rows below its bottom edge).</item>
/// <item><c>anchor-{objectId}</c>: in front of each <see cref="ObjectKind.InteractiveAnchor"/>. A coffee machine or a charger is small,
/// so its bear stands two rows below its bottom edge and the whole object stays visible (like a desk). A lounge
/// anchor (the sofa) has the bear right at its bottom edge, sitting on it.</item>
/// <item><c>hall-{x}</c>: one corridor node per distinct stand column, on a single row just below the desk nodes, chained left to right.</item>
/// </list>
/// Every stand node is linked to the corridor node of its column, so any two nodes are connected.
/// </summary>
public static class WaypointGraphBuilder
{
    public const string DeskPrefix = "desk-";
    public const string AnchorPrefix = "anchor-";
    public const string HallPrefix = "hall-";

    public static string DeskNodeId(string bearId) => DeskPrefix + bearId;
    public static string AnchorNodeId(string objectId) => AnchorPrefix + objectId;

    /// <summary>The row of the corridor: just below the desk nodes (the middle row when there are no desks).</summary>
    public static int HallRow(IReadOnlyList<StudioObject> objects, int columns, int rows)
    {
        var desks = objects.Where(IsDesk).ToList();
        if (desks.Count == 0) return rows / 2;
        return Math.Clamp(desks.Max(d => DeskStand(d, columns, rows).Y) + 1, 0, rows - 1);
    }

    public static IReadOnlyList<Waypoint> Build(IReadOnlyList<StudioObject> objects, int columns, int rows)
    {
        var stands = new List<(string Id, int X, int Y)>();
        foreach (var o in objects.Where(IsDesk))
        {
            var (x, y) = DeskStand(o, columns, rows);
            stands.Add((DeskNodeId(o.AssignedBotId!), x, y));
        }
        foreach (var o in objects.Where(o => o.Kind == ObjectKind.InteractiveAnchor))
        {
            var (x, y) = AnchorStand(o, columns, rows);
            stands.Add((AnchorNodeId(o.Id), x, y));
        }

        var hallY = HallRow(objects, columns, rows);
        var hallXs = stands.Select(s => s.X).Distinct().Order().ToList();
        var links = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        void Link(string a, string b)
        {
            if (a == b) return;
            if (!links.TryGetValue(a, out var la)) links[a] = la = new SortedSet<string>(StringComparer.Ordinal);
            if (!links.TryGetValue(b, out var lb)) links[b] = lb = new SortedSet<string>(StringComparer.Ordinal);
            la.Add(b);
            lb.Add(a);
        }

        for (var i = 0; i < hallXs.Count - 1; i++) Link(HallId(hallXs[i]), HallId(hallXs[i + 1]));
        foreach (var s in stands) Link(s.Id, HallId(s.X));

        var all = new List<Waypoint>();
        foreach (var x in hallXs) all.Add(Node(HallId(x), x, hallY));
        foreach (var s in stands.OrderBy(s => s.Id, StringComparer.Ordinal)) all.Add(Node(s.Id, s.X, s.Y));
        return all;

        Waypoint Node(string id, int x, int y) =>
            new(id, x, y, links.TryGetValue(id, out var set) ? [.. set] : []);
    }

    public static (int X, int Y) DeskStand(StudioObject desk, int columns, int rows) =>
        Stand(desk.GridX + (desk.WidthCells - 1) / 2, desk.GridY + desk.HeightCells + 2, columns, rows);

    /// <summary>Where a resting bear's feet go. Never below the second-to-last row: its name tag hangs under its feet and must stay on the floor.</summary>
    public static (int X, int Y) AnchorStand(StudioObject anchor, int columns, int rows) =>
        Stand(anchor.GridX + (anchor.WidthCells - 1) / 2,
            Math.Min(anchor.GridY + anchor.HeightCells + AnchorStandGap(anchor), Math.Max(rows - 2, 0)), columns, rows);

    /// <summary>Rows between an anchor's bottom edge and the bear's feet: 2 keeps a small object clear of the bear, 0 sits on it.</summary>
    private static int AnchorStandGap(StudioObject anchor) =>
        anchor.Behavior is AnchorBehavior.Coffee or AnchorBehavior.Charge ? 2 : 0;

    /// <summary>Keeps the whole 3×3 bear inside the grid: one cell in from the sides, two rows from the top.</summary>
    private static (int X, int Y) Stand(int x, int y, int columns, int rows) =>
        (Math.Clamp(x, Math.Min(1, columns - 1), Math.Max(columns - 2, 0)), Math.Clamp(y, Math.Min(2, rows - 1), rows - 1));

    private static bool IsDesk(StudioObject o) => o.Kind == ObjectKind.Workstation && !string.IsNullOrWhiteSpace(o.AssignedBotId);

    private static string HallId(int x) => HallPrefix + x;
}
