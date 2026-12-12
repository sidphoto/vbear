using VBear.Core.Studio;

namespace VBear.Host;

/// <summary>
/// Something that really knows a HUD value (a billing log, a quota API, a KPI file). P1-d registers none, so every cell
/// reads 「未知」; later phases add sources without changing the UI.
/// </summary>
public interface IHudMetricSource
{
    /// <summary>The cell id this source fills (see <see cref="HudSnapshot.Cells"/>).</summary>
    string MetricId { get; }

    /// <summary>The value and where it came from, or null if it cannot be known right now.</summary>
    HudMetric? Read();
}

/// <summary>Builds the HUD from the registered sources. A cell without a working source is unknown, never a guess.</summary>
public sealed class HudProvider(IEnumerable<IHudMetricSource> sources, ILogger<HudProvider> log)
{
    public HudSnapshot Snapshot() => new([.. HudSnapshot.Cells.Select(cell => ReadCell(cell.Id, cell.Label))]);

    private HudMetric ReadCell(string id, string label)
    {
        foreach (var source in sources.Where(s => s.MetricId == id))
        {
            try
            {
                if (source.Read() is { Value: not null, Source: not null } metric) return metric with { Id = id, Label = label };
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "HUD source for {Metric} failed", id);
            }
        }
        return new HudMetric(id, label, null, null, null);
    }
}
