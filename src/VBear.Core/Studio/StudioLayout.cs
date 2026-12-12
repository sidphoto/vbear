namespace VBear.Core.Studio;

/// <summary>
/// The whole office. <see cref="Revision"/> increases on every saved change so clients can ignore stale
/// <c>LayoutChanged</c> events.
/// </summary>
public sealed record StudioLayout(
    int SchemaVersion,
    int Columns,
    int Rows,
    long Revision,
    IReadOnlyList<StudioObject> Objects,
    IReadOnlyList<Waypoint> Waypoints)
{
    public const int CurrentSchemaVersion = 1;
    public const int DefaultColumns = 24;
    public const int DefaultRows = 14;
}
