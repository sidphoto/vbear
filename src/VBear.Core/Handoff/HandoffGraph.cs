namespace VBear.Core.Handoff;

/// <summary>
/// Who may hand work to whom. Only the edges listed here exist; every other pair is refused, including a bear to
/// itself and anything out of the archive. <see cref="Archive"/> is not a bear: handing to it closes the job.
/// </summary>
public static class HandoffGraph
{
    public const string Archive = "archive";

    public static IReadOnlyList<(string From, string To)> Edges { get; } =
    [
        ("editor-bear", "design-bear"),
        ("editor-bear", "publish-bear"),
        ("design-bear", "publish-bear"),
        ("publish-bear", "support-bear"),
        ("support-bear", Archive),
    ];

    public static bool IsAllowed(string? from, string? to) => Edges.Any(e => e.From == from && e.To == to);

    public static IReadOnlyList<string> TargetsFrom(string? from) => [.. Edges.Where(e => e.From == from).Select(e => e.To)];
}

/// <summary>Pushed when a job is handed on (the sender starts walking). <see cref="ToBearId"/> may be <c>archive</c>.</summary>
public sealed record HandoffRequested(string JobId, string FromBearId, string ToBearId, DateTimeOffset Utc);

/// <summary>
/// Pushed when the job reached the receiver's desk: that bear shows 「收到！」 for <see cref="DurationMs"/> (2 seconds).
/// <see cref="ToBearId"/> is never <c>archive</c> (nobody receives an archive).
/// </summary>
public sealed record HandoffAcknowledged(string JobId, string FromBearId, string ToBearId, DateTimeOffset Utc, int DurationMs);

/// <summary>Which lock stopped something.</summary>
public enum GuardKind
{
    /// <summary>The approval lock: a human has to say yes first.</summary>
    Approval,
    /// <summary>The spend stop: the money check said no.</summary>
    Spend,
}

/// <summary>Pushed when a guard stops a job. <see cref="Reason"/> is zh-TW and meant to be shown.</summary>
public sealed record GuardBlocked(string JobId, string Reason, GuardKind Kind);
