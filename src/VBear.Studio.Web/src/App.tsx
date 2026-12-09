import { useHeartbeat, type ConnectionStatus } from "./useHeartbeat";

const STATUS_LABEL: Record<ConnectionStatus, string> = {
  connecting: "連線中…",
  connected: "已連線",
  reconnecting: "重新連線中…",
  disconnected: "已中斷",
};

export function App() {
  const { beat, status } = useHeartbeat();

  return (
    <main className="studio">
      <h1>VBear Studio</h1>
      <p className="subtitle">VBear 2.0 · Phase 0 骨架</p>

      <section className="card" aria-live="polite">
        <div className={`status status-${status}`}>{STATUS_LABEL[status]}</div>
        <div className="label">心跳序號</div>
        <div className="seq" data-testid="heartbeat-seq">
          {beat ? beat.sequence : "—"}
        </div>
        <div className="label">伺服器時間 (UTC)</div>
        <div className="time" data-testid="heartbeat-time">
          {beat ? beat.utcTime : "尚未收到心跳"}
        </div>
      </section>
    </main>
  );
}
