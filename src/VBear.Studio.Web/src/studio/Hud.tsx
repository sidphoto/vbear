import { useEffect, useState } from "react";
import type { HudMetric } from "./../contracts";
import { hudCellText, loadHud } from "./api";

/** The top bar: today's spend, model quota and KPI. A cell with no data source says 「未知」 instead of a number. */
export function Hud({ refreshKey = "" }: { /** Changes whenever a job changes, so the spend cell reads again right away (it also reads every 30 seconds). */ refreshKey?: string }) {
  const [metrics, setMetrics] = useState<HudMetric[] | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    let disposed = false;
    const read = async () => {
      const r = await loadHud();
      if (disposed) return;
      setMetrics(r.metrics);
      setFailed(r.failed);
    };
    void read();
    const timer = setInterval(() => {
      if (!document.hidden) void read();
    }, 30000);
    return () => {
      disposed = true;
      clearInterval(timer);
    };
  }, [refreshKey]);

  return (
    <section className="hud" aria-label="營運總覽" data-testid="hud">
      {(metrics ?? []).map((m) => {
        const t = hudCellText(m);
        return (
          <div key={m.id} className={`hud-cell${t.known ? "" : " unknown"}`} data-testid={`hud-${m.id}`}>
            <span className="hud-label">{m.label}</span>
            <span className="hud-value">{t.value}</span>
            <span className="hud-note">{failed ? "讀不到資料" : t.note}</span>
          </div>
        );
      })}
    </section>
  );
}
