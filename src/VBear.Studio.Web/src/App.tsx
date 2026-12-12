import { useState } from "react";
import { Hud } from "./studio/Hud";
import { OfficeCanvas, BEAR_STATE_LABEL } from "./studio/OfficeCanvas";
import { UploadPanel } from "./studio/UploadPanel";
import { useHeartbeat, type ConnectionStatus } from "./useHeartbeat";
import { useStudio } from "./useStudio";

const STATUS_LABEL: Record<ConnectionStatus, string> = {
  connecting: "連線中…",
  connected: "已連線",
  reconnecting: "重新連線中…",
  disconnected: "已中斷",
};

export function App() {
  const { beat, status } = useHeartbeat();
  const { bears, layout, error, acceptLayout } = useStudio();
  const [editMode, setEditMode] = useState(false);
  const [moveError, setMoveError] = useState<string | null>(null);

  return (
    <main className="studio">
      <header className="topbar">
        <div className="title">
          <h1>VBear Studio</h1>
          <span className="subtitle">小黑熊辦公室</span>
        </div>
        <div className="topbar-right">
          <span className={`status status-${status}`} aria-live="polite">
            {STATUS_LABEL[status]}
          </span>
          <span className="beat" data-testid="heartbeat-seq" title={beat ? `伺服器時間 ${beat.utcTime}` : "尚未收到心跳"}>
            心跳 {beat ? beat.sequence : "—"}
          </span>
          <button
            type="button"
            className={`edit-toggle${editMode ? " on" : ""}`}
            aria-pressed={editMode}
            onClick={() => {
              setEditMode((v) => !v);
              setMoveError(null);
            }}
            data-testid="edit-toggle"
          >
            {editMode ? "完成編輯" : "編輯佈局"}
          </button>
        </div>
      </header>

      <Hud />

      {error && <p className="banner error" role="alert">{error}</p>}
      {moveError && (
        <p className="banner error" role="alert" data-testid="move-error">
          {moveError}
        </p>
      )}
      {editMode && !moveError && <p className="banner hint">編輯模式：拖曳物件到新的格子，放開後就會儲存。工位和互動點不能互相重疊。</p>}
      {editMode && <UploadPanel onLayout={acceptLayout} />}

      {layout && bears ? (
        <OfficeCanvas layout={layout} bears={bears} editMode={editMode} onLayout={acceptLayout} onError={setMoveError} />
      ) : (
        !error && <p className="muted">讀取辦公室中…</p>
      )}

      <footer className="legend" aria-label="小黑熊狀態">
        {bears?.map((b) => (
          <span key={b.id} className={`chip state-${b.state}`} data-testid={`bear-state-${b.id}`}>
            <i style={{ background: b.vColor }} />
            {b.name}：{BEAR_STATE_LABEL[b.state]}
          </span>
        ))}
        <span className="chip dim" data-testid="layout-summary">
          {layout ? `${layout.columns}×${layout.rows} 格 · 第 ${layout.revision} 版` : "佈局未知"}
        </span>
      </footer>
    </main>
  );
}
