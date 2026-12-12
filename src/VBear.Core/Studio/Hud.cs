namespace VBear.Core.Studio;

/// <summary>
/// One cell of the top bar. <see cref="Value"/> is null when no data source can say: the UI then shows 「未知」.
/// <see cref="Source"/> names where a value came from; it is never set without a value.
/// <see cref="Note"/> is one short extra line (for the spend cell: the cap, and how many runs the stop blocked); with no
/// value it says why the value is unknown.
/// </summary>
public sealed record HudMetric(string Id, string Label, string? Value, string? Source, DateTimeOffset? AsOf, string? Note = null);

/// <summary>Body of <c>GET /api/studio/hud</c>: always the three cells spend, quota and KPI, in that order.</summary>
public sealed record HudSnapshot(IReadOnlyList<HudMetric> Metrics)
{
    public static readonly (string Id, string Label)[] Cells =
    [
        ("spendToday", "今日花費"),
        ("modelQuota", "模型配額"),
        ("kpi", "KPI"),
    ];
}
