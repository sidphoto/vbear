import { useEffect, useState } from "react";
import type { EditkinState } from "./../contracts";
import { editkinLampText, loadEditkin } from "./api";

/** A small lamp on the editor bear's desk: whether the installed Editkin is ready to be driven. 「未知」 when nobody can say. */
export function EditkinLamp() {
  const [state, setState] = useState<EditkinState | null>(null);

  useEffect(() => {
    let disposed = false;
    const read = async () => {
      const s = await loadEditkin();
      if (!disposed) setState(s);
    };
    void read();
    const timer = setInterval(() => {
      if (!document.hidden) void read();
    }, 120000);
    return () => {
      disposed = true;
      clearInterval(timer);
    };
  }, []);

  const t = state ? editkinLampText(state) : { label: "檢查中", tone: "unknown" as const, detail: "正在確認剪輯軟體" };
  return (
    <div className={`lamp lamp-${t.tone}`} data-testid="editkin-lamp" data-status={state?.status ?? "checking"} title={`剪輯軟體：${t.label}。${t.detail}`}>
      <i aria-hidden="true" />
      <span>剪輯軟體 {t.label}</span>
    </div>
  );
}
