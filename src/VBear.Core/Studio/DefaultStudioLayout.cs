namespace VBear.Core.Studio;

/// <summary>The "自媒體創作軍團" starting office: four workstations plus coffee, charger, sofa and plant.</summary>
public static class DefaultStudioLayout
{
    public static StudioLayout Create()
    {
        StudioObject Desk(string bearId, string name, int x) =>
            new($"ws-{bearId}", name, ObjectKind.Workstation, AnchorBehavior.None, "desk", x, 2, 4, 3, 1, bearId);

        List<StudioObject> objects =
        [
            Desk("editor-bear", "剪輯工位", 2),
            Desk("design-bear", "圖文工位", 8),
            Desk("publish-bear", "發布工位", 14),
            Desk("support-bear", "客服工位", 20),
            new("coffee-1", "咖啡機", ObjectKind.InteractiveAnchor, AnchorBehavior.Coffee, "coffee", 1, 9, 2, 2, 1, null),
            new("charger-1", "充電座", ObjectKind.InteractiveAnchor, AnchorBehavior.Charge, "charger", 5, 9, 2, 2, 1, null),
            new("sofa-1", "沙發", ObjectKind.InteractiveAnchor, AnchorBehavior.Lounge, "sofa", 10, 9, 4, 3, 1, null),
            new("plant-1", "盆栽", ObjectKind.Decoration, AnchorBehavior.None, "plant", 21, 9, 2, 2, 1, null),
        ];

        // A corridor along row 7 with one node in front of each desk and one in front of each anchor.
        var hall = new[] { ("hall-1", 3), ("hall-2", 9), ("hall-3", 15), ("hall-4", 21) };
        var edges = new List<(string, string)>();
        List<Waypoint> Build()
        {
            var nodes = new Dictionary<string, (int X, int Y)>();
            foreach (var (id, x) in hall) nodes[id] = (x, 7);
            nodes["desk-editor-bear"] = (3, 5);
            nodes["desk-design-bear"] = (9, 5);
            nodes["desk-publish-bear"] = (15, 5);
            nodes["desk-support-bear"] = (21, 5);
            nodes["anchor-coffee-1"] = (2, 8);
            nodes["anchor-charger-1"] = (6, 8);
            nodes["anchor-sofa-1"] = (12, 8);
            nodes["anchor-plant-1"] = (22, 8);

            for (var i = 0; i < hall.Length - 1; i++) edges.Add((hall[i].Item1, hall[i + 1].Item1));
            edges.Add(("hall-1", "desk-editor-bear"));
            edges.Add(("hall-2", "desk-design-bear"));
            edges.Add(("hall-3", "desk-publish-bear"));
            edges.Add(("hall-4", "desk-support-bear"));
            edges.Add(("hall-1", "anchor-coffee-1"));
            edges.Add(("hall-1", "anchor-charger-1"));
            edges.Add(("hall-2", "anchor-sofa-1"));
            edges.Add(("hall-4", "anchor-plant-1"));

            return [.. nodes.Select(n => new Waypoint(
                n.Key, n.Value.X, n.Value.Y,
                [.. edges.Where(e => e.Item1 == n.Key).Select(e => e.Item2)
                    .Concat(edges.Where(e => e.Item2 == n.Key).Select(e => e.Item1))
                    .Distinct().OrderBy(s => s, StringComparer.Ordinal)]))];
        }

        return new StudioLayout(
            StudioLayout.CurrentSchemaVersion, StudioLayout.DefaultColumns, StudioLayout.DefaultRows,
            Revision: 1, objects, Build());
    }
}
