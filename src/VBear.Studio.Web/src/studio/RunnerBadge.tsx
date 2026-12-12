import { useEffect, useState } from "react";
import type { RunnerStatus } from "./../contracts";
import { loadRunners, runnerBadgeText } from "./api";

/**
 * Top-bar badge: which kind of runner the studio uses. 「真實執行器：停用」 is the default and is shown as such; when the server cannot
 * be asked the badge says 「未知」 rather than claiming it is off.
 */
export function RunnerBadge() {
  const [state, setState] = useState<RunnerStatus | null | undefined>(undefined);

  useEffect(() => {
    let disposed = false;
    const read = async () => {
      const s = await loadRunners();
      if (!disposed) setState(s);
    };
    void read();
    const timer = setInterval(() => {
      if (!document.hidden) void read();
    }, 60000);
    return () => {
      disposed = true;
      clearInterval(timer);
    };
  }, []);

  const t = state === undefined ? { label: "真實執行器：檢查中", tone: "unknown" as const, detail: "正在確認執行器狀態" } : runnerBadgeText(state);
  return (
    <span className={`runner-badge runner-badge-${t.tone}`} data-testid="runner-badge" data-mode={state?.mode ?? "unknown"} title={t.detail}>
      <i aria-hidden="true" />
      {t.label}
    </span>
  );
}
