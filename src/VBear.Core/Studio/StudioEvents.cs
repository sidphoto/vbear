namespace VBear.Core.Studio;

/// <summary>Pushed to clients after the layout was saved. Carries the whole layout; compare <see cref="Revision"/>.</summary>
public sealed record LayoutChanged(long Revision, StudioLayout Layout);

/// <summary>Body of <c>PUT /api/studio/objects/{id}/position</c>.</summary>
public sealed record MoveObjectRequest(int? GridX, int? GridY);

/// <summary>Body of the Development-only <c>POST /api/dev/bears/{id}/state</c>.</summary>
public sealed record DevBearStateRequest(string? State, string? AnchorId, IReadOnlyList<string>? Path);

/// <summary>Error body of every failed <c>/api/studio</c> and <c>/api/dev</c> call: a zh-TW message plus optional details.</summary>
public sealed record ApiError(string Error, IReadOnlyList<string>? Details = null);
