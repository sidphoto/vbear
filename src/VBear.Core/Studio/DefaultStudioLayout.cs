namespace VBear.Core.Studio;

/// <summary>The "自媒體創作軍團" starting office: four workstations plus coffee, charger, sofa and plant.</summary>
public static class DefaultStudioLayout
{
    public static StudioLayout Create()
    {
        StudioObject Desk(string bearId, string name, int x) =>
            new($"ws-{bearId}", name, ObjectKind.Workstation, AnchorBehavior.None, "desk", x, 2, 4, 3, 1, bearId);

        // Coffee and charger sit one row higher than the sofa so a bear standing two rows below them (feet on row 12, name tag
        // inside the floor) leaves the whole object visible.
        List<StudioObject> objects =
        [
            Desk("editor-bear", "剪輯工位", 2),
            Desk("design-bear", "圖文工位", 8),
            Desk("publish-bear", "發布工位", 14),
            Desk("support-bear", "客服工位", 20),
            new("coffee-1", "咖啡機", ObjectKind.InteractiveAnchor, AnchorBehavior.Coffee, "coffee", 1, 8, 2, 2, 1, null),
            new("charger-1", "充電座", ObjectKind.InteractiveAnchor, AnchorBehavior.Charge, "charger", 5, 8, 2, 2, 1, null),
            new("sofa-1", "沙發", ObjectKind.InteractiveAnchor, AnchorBehavior.Lounge, "sofa", 10, 9, 4, 3, 1, null),
            new("plant-1", "盆栽", ObjectKind.Decoration, AnchorBehavior.None, "plant", 21, 9, 2, 2, 1, null),
        ];

        // The walking graph is derived from where the objects are (see WaypointGraphBuilder).
        return new StudioLayout(
            StudioLayout.CurrentSchemaVersion, StudioLayout.DefaultColumns, StudioLayout.DefaultRows,
            Revision: 1, objects,
            WaypointGraphBuilder.Build(objects, StudioLayout.DefaultColumns, StudioLayout.DefaultRows));
    }
}
