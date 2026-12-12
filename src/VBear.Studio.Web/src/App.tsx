import { assetUrl, type BearState } from "./contracts";
import { useHeartbeat, type ConnectionStatus } from "./useHeartbeat";
import { useStudio } from "./useStudio";

const STATUS_LABEL: Record<ConnectionStatus, string> = {
  connecting: "連線中…",
  connected: "已連線",
  reconnecting: "重新連線中…",
  disconnected: "已中斷",
};

const BEAR_STATE_LABEL: Record<BearState, string> = {
  idle: "閒置",
  working: "工作中",
  waitingReview: "等待審核",
  walkingHandoff: "交接中",
  walkingToAnchor: "前往休息點",
  atAnchor: "休息中",
};

// Working and waiting bears sit at their desk; the others stand.
const SITTING: ReadonlySet<BearState> = new Set(["working", "waitingReview"]);

export function App() {
  const { beat, status } = useHeartbeat();
  const { bears, layout, error } = useStudio();

  return (
    <main className="studio">
      <h1>VBear Studio</h1>
      <p className="subtitle">VBear 2.0 · P1-b 核心契約接線驗證</p>

      <section className="card heart" aria-live="polite">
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

      <section className="card bears" aria-label="小黑熊">
        <h2>小黑熊</h2>
        {error && <p className="error">{error}</p>}
        {!bears && !error && <p className="muted">讀取中…</p>}
        <ul className="bear-list">
          {bears?.map((b) => (
            <li key={b.id} className="bear" data-testid={`bear-${b.id}`}>
              <img
                src={assetUrl(SITTING.has(b.state) ? b.sittingAssetId : b.standingAssetId)}
                alt={`${b.name}（${SITTING.has(b.state) ? "坐" : "站"}）`}
                width={72}
                height={72}
              />
              <div>
                <div className="bear-name" style={{ borderColor: b.vColor }}>
                  {b.name}
                </div>
                <div className={`bear-state state-${b.state}`} data-testid={`bear-state-${b.id}`}>
                  {BEAR_STATE_LABEL[b.state]}
                </div>
              </div>
            </li>
          ))}
        </ul>
        <div className="label">辦公室佈局</div>
        <div data-testid="layout-summary">
          {layout
            ? `${layout.columns}×${layout.rows} 格 · ${layout.objects.length} 件物件 · 第 ${layout.revision} 版`
            : "尚未讀取"}
        </div>
      </section>
    </main>
  );
}
