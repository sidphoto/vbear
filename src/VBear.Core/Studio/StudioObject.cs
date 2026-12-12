namespace VBear.Core.Studio;

/// <summary>
/// One thing placed on the 24x14 office grid. <see cref="AssetId"/> is resolved to a picture by the Host
/// (builtin keyed art first, then a placeholder), so the layout file never contains file paths.
/// </summary>
/// <param name="AssignedBotId">Required for <see cref="ObjectKind.Workstation"/>: the bear that sits here.</param>
public sealed record StudioObject(
    string Id,
    string Name,
    ObjectKind Kind,
    AnchorBehavior Behavior,
    string AssetId,
    int GridX,
    int GridY,
    int WidthCells,
    int HeightCells,
    int ZIndex,
    string? AssignedBotId);

/// <summary>A node of the walking graph. <see cref="Links"/> are ids of directly connected waypoints.</summary>
public sealed record Waypoint(string Id, int GridX, int GridY, IReadOnlyList<string> Links);
