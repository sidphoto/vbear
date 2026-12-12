using System.Globalization;
using VBear.Core.Jobs;
using VBear.Core.Studio;
using VBear.Data.Guard;
using VBear.Data.Jobs;

namespace VBear.Host;

/// <summary>
/// The 「今日花費」 cell, read from the spend stop's own ledger (<c>$VBEAR2_HOME/ledger</c>), so the number on screen is the
/// number the guard counts. The fake runners write zero, so it reads NT$0 until a real runner costs money. The note says
/// whether a cap is set and how many jobs the stop is holding back. A damaged or unreadable ledger is unknown, never zero.
/// </summary>
public sealed class SpendHudSource(SpendGuard guard, JobStore jobs, TimeProvider clock) : IHudMetricSource
{
    public string MetricId => "spendToday";

    public HudMetric? Read()
    {
        var today = guard.Today();
        var now = clock.GetUtcNow();
        if (today.TotalNtd is not { } total)
            return new HudMetric(MetricId, "", null, null, now, "帳本讀不到或曾損毀，今天的累計未知");

        var parts = new List<string> { today.CapNtd is { } cap ? $"上限 NT${Fmt(cap)}" : "上限未設定" };
        var blocked = jobs.List().Count(j => j.Status == JobStatus.Blocked);
        if (blocked > 0) parts.Add($"{blocked} 項被擋");
        return new HudMetric(MetricId, "", $"NT${Fmt(total)}", today.Source, now, string.Join("・", parts));
    }

    private static string Fmt(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
