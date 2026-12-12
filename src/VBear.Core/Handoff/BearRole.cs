namespace VBear.Core.Handoff;

/// <summary>What kind of thing a bear can be handed.</summary>
public enum InputKind
{
    /// <summary>The video the owner dropped on the editor bear.</summary>
    RawVideo,
    /// <summary>What the editor bear made from it.</summary>
    EditedVideo,
    /// <summary>Cover, carousel cards and copy from the design bear.</summary>
    DesignPackage,
    /// <summary>A publish plan (simulated in Phase 3) from the publish bear.</summary>
    PublishRecord,
    /// <summary>Keyword rules and reply scripts from the support bear.</summary>
    SupportBrief,
}

/// <summary>
/// What one bear does in the pipeline: the stage name, which inputs it accepts, what it hands on, and whether its
/// work must stop at the approval lock. <see cref="HandoffGraph"/> says who may hand to whom; this table is checked
/// against it by a test, so a bear is never offered something it cannot take.
/// </summary>
public sealed record BearRole(
    string BearId,
    string Stage,
    IReadOnlySet<InputKind> Accepts,
    InputKind Produces,
    bool RequiresApproval)
{
    public const string Editing = "editing";
    public const string Design = "design";
    public const string Publish = "publish";
    public const string Support = "support";
    public const string Archived = "archived";

    public static IReadOnlyList<BearRole> All { get; } =
    [
        new("editor-bear", Editing, new HashSet<InputKind> { InputKind.RawVideo }, InputKind.EditedVideo, false),
        new("design-bear", Design, new HashSet<InputKind> { InputKind.EditedVideo }, InputKind.DesignPackage, false),
        // Publish work is the one that would leave the building, so it always stops at the approval lock.
        new("publish-bear", Publish, new HashSet<InputKind> { InputKind.EditedVideo, InputKind.DesignPackage }, InputKind.PublishRecord, true),
        new("support-bear", Support, new HashSet<InputKind> { InputKind.PublishRecord }, InputKind.SupportBrief, false),
    ];

    public static BearRole? Find(string? bearId) => All.FirstOrDefault(r => r.BearId == bearId);

    /// <summary>True only for known bears whose work needs a human's approval. An unknown id is treated as needing it (fail closed).</summary>
    public static bool RequiresApprovalFor(string? bearId) => Find(bearId) is not { } role || role.RequiresApproval;

    public static string StageOf(string? bearId) => Find(bearId)?.Stage ?? "unknown";
}
