import { useCallback, useEffect, useMemo, useState } from "react";
import { Hud } from "./studio/Hud";
import { RunnerBadge } from "./studio/RunnerBadge";
import { OfficeCanvas } from "./studio/OfficeCanvas";
import { deskTest, stateLabelFor } from "./studio/placement";
import { UploadPanel } from "./studio/UploadPanel";
import { feedBear } from "./studio/api";
import { EDITOR_BEAR_ID } from "./studio/jobs";
import { WorkbenchHost } from "./workbenches/WorkbenchHost";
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
  const { bears, layout, error, jobs, acceptJob, acceptLayout } = useStudio();
  const [workbenchBear, setWorkbenchBear] = useState<string | null>(null);
  const [feedMessage, setFeedMessage] = useState<{ tone: "info" | "error"; text: string } | null>(null);
  const [feeding, setFeeding] = useState(false);

  // A file dropped outside the editor desk would make the window navigate to it; swallow those drops.
  useEffect(() => {
    const stop = (e: DragEvent) => {
      if (e.dataTransfer && Array.from(e.dataTransfer.types).includes("Files")) e.preventDefault();
    };
    window.addEventListener("dragover", stop);
    window.addEventListener("drop", stop);
    return () => {
      window.removeEventListener("dragover", stop);
      window.removeEventListener("drop", stop);
    };
  }, []);

  const feed = useCallback(
    async (file: File) => {
      if (feeding) {
        setFeedMessage({ tone: "error", text: "上一支影片還在送出，請等它送完再拖下一支。" });
        return;
      }
      setFeeding(true);
      setFeedMessage({ tone: "info", text: `正在送出「${file.name}」…` });
      const r = await feedBear(EDITOR_BEAR_ID, file);
      setFeeding(false);
      if (r.ok) {
        acceptJob(r.job);
        setFeedMessage(null);
      } else {
        setFeedMessage({ tone: "error", text: r.message });
      }
    },
    [feeding, acceptJob],
  );
  const closeWorkbench = useCallback(() => setWorkbenchBear(null), []);
  const nameOf = useCallback((id: string) => bears?.find((b) => b.id === id)?.name ?? id, [bears]);
  const onDelivered = useCallback(
    (toBearId: string) => {
      setWorkbenchBear(null);
      setFeedMessage({ tone: "info", text: `已交給${toBearId === "archive" ? "歸檔" : nameOf(toBearId)}。` });
    },
    [nameOf],
  );
  const isDesk = useMemo(() => (layout ? deskTest(layout) : () => false), [layout]);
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
          <RunnerBadge />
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

      <Hud refreshKey={jobs.map((j) => `${j.id}:${j.status}`).join(",")} />

      {error && <p className="banner error" role="alert">{error}</p>}
      {moveError && (
        <p className="banner error" role="alert" data-testid="move-error">
          {moveError}
        </p>
      )}
      {editMode && !moveError && <p className="banner hint">編輯模式：拖曳物件到新的格子，放開後就會儲存。工位和互動點不能互相重疊。</p>}
      {editMode && <UploadPanel onLayout={acceptLayout} />}
      {!workbenchBear && feedMessage && (
        <p className={`banner ${feedMessage.tone === "error" ? "error" : "hint"}`} role={feedMessage.tone === "error" ? "alert" : "status"} data-testid="feed-banner">
          {feedMessage.text}
        </p>
      )}

      {layout && bears ? (
        <OfficeCanvas
          layout={layout}
          bears={bears}
          editMode={editMode}
          onLayout={acceptLayout}
          onError={setMoveError}
          jobs={jobs}
          onFeed={(f) => void feed(f)}
          onOpenWorkbench={setWorkbenchBear}
        />
      ) : (
        !error && <p className="muted">讀取辦公室中…</p>
      )}

      <footer className="legend" aria-label="小黑熊狀態">
        {bears?.map((b) => (
          <span key={b.id} className={`chip state-${b.state}`} data-testid={`bear-state-${b.id}`}>
            <i style={{ background: b.vColor }} />
            {b.name}：{stateLabelFor(b, isDesk)}
          </span>
        ))}
        <span className="chip dim" data-testid="layout-summary">
          {layout ? `${layout.columns}×${layout.rows} 格 · 第 ${layout.revision} 版` : "佈局未知"}
        </span>
      </footer>
      {workbenchBear && (
        <WorkbenchHost
          bearId={workbenchBear}
          bearName={nameOf(workbenchBear)}
          jobs={jobs}
          nameOf={nameOf}
          acceptJob={acceptJob}
          onPickFile={(f) => void feed(f)}
          feedMessage={feedMessage}
          onDelivered={onDelivered}
          onClose={closeWorkbench}
        />
      )}
    </main>
  );
}
