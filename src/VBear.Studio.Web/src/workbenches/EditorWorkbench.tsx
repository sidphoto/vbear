import { useEffect, useRef, useState } from "react";
import type { EditkinState, JobView } from "../contracts";
import { deliverJob, loadEditkin } from "../studio/api";
import { deliverTargets, editkinButton, isStopped, jobLabel, latestJob, previewOf } from "../studio/jobs";
import { StoppedJob } from "./StoppedJob";
import { WorkbenchFrame } from "./WorkbenchFrame";

interface Props {
  bearId: string;
  bearName: string;
  jobs: JobView[];
  /** Hand a chosen file to the same feeding path as a drop. */
  onPickFile: (file: File) => void;
  /** Text about the upload in flight or the last upload problem. */
  feedMessage: { tone: "info" | "error"; text: string } | null;
  /** The display name of a bear, for the 「交付給」 choices. */
  nameOf: (bearId: string) => string;
  /** The server accepted a handoff: the page closes the workbench and says where the job went. */
  onDelivered: (toBearId: string) => void;
  onClose: () => void;
}

const timeText = (iso: string) => {
  const t = Date.parse(iso);
  return Number.isNaN(t) ? "時間未知" : new Date(t).toLocaleTimeString("zh-TW", { hour12: false });
};

/**
 * The editor bear's workbench: the newest job, a player for its preview, and the buttons. 「在 Editkin 精修」 stays off
 * unless the P2-a probe says Editkin is ready, and says why. 「交付下一位」 offers the bears the handoff graph allows and asks the server; the server has the last word.
 */
export function EditorWorkbench({ bearId, bearName, jobs, onPickFile, feedMessage, nameOf, onDelivered, onClose }: Props) {
  const [editkin, setEditkin] = useState<EditkinState | null>(null);
  const [note, setNote] = useState<string | null>(null);
  const [target, setTarget] = useState<string>("");
  const fileRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    let disposed = false;
    void loadEditkin().then((s) => {
      if (!disposed) setEditkin(s);
    });
    return () => {
      disposed = true;
    };
  }, []);

  const job = latestJob(jobs, bearId);
  const preview = previewOf(job);
  const status = job ? jobLabel(job) : null;
  const refine = editkinButton(editkin);
  const history = jobs.filter((j) => j.bearId === bearId && j.id !== job?.id).slice(0, 4);

  const targets = job ? deliverTargets(job.bearId) : [];
  const chosen = targets.includes(target) ? target : (targets[0] ?? "");

  async function deliver() {
    if (!job || !chosen) return;
    const r = await deliverJob(job.id, chosen);
    if (r.ok) onDelivered(chosen);
    else setNote(r.message);
  }

  return (
    <WorkbenchFrame title={`${bearName}的剪輯工作台`} onClose={onClose}>
        {feedMessage && (
          <p className={`banner ${feedMessage.tone === "error" ? "error" : "hint"}`} role={feedMessage.tone === "error" ? "alert" : "status"} data-testid="feed-message">
            {feedMessage.text}
          </p>
        )}

        {job && status ? (
          <section className="job-main" data-testid="workbench-job" data-status={job.status}>
            <div className="job-line">
              <strong className="job-name" title={job.originalName}>{job.originalName}</strong>
              <span className={`job-chip tone-${status.tone}`} data-testid="workbench-status">{status.label}</span>
              <span className="job-time">{timeText(job.updatedAt)}</span>
            </div>
            {preview ? (
              <video
                className="preview-video"
                src={preview.url}
                controls
                preload="metadata"
                playsInline
                data-testid="workbench-video"
                aria-label={`成品預覽：${preview.name}`}
              />
            ) : isStopped(job) ? (
              <StoppedJob job={job} lead="這支影片沒有剪成" />
            ) : job.artifacts.some((a) => a.name === "dry-run-plan.json") ? (
              <p className="job-empty" data-testid="workbench-dryrun">
                這是 dry-run：只產生了計畫檔，沒有真的剪，所以沒有預覽。{" "}
                <a href={job.artifacts.find((a) => a.name === "dry-run-plan.json")!.url} target="_blank" rel="noreferrer">看計畫檔</a>
              </p>
            ) : (
              <p className="job-empty" data-testid="workbench-waiting">{bearName}正在處理，完成後這裡會出現預覽。</p>
            )}
          </section>
        ) : (
          <p className="job-empty" data-testid="workbench-empty">還沒有影片。把 .mp4 或 .mov 拖到剪輯工位，或按下面的「選擇影片」。</p>
        )}

        <div className="workbench-actions">
          <input
            ref={fileRef}
            type="file"
            accept=".mp4,.mov,video/mp4,video/quicktime"
            hidden
            data-testid="workbench-file"
            onChange={(e) => {
              const f = e.target.files?.[0];
              e.target.value = "";
              if (f) onPickFile(f);
            }}
          />
          <button type="button" onClick={() => fileRef.current?.click()} data-testid="workbench-pick">選擇影片</button>
          <span className="action-with-reason">
            <button
              type="button"
              disabled={refine.disabled}
              aria-describedby="refine-reason"
              onClick={() => setNote("「在 Editkin 精修」還沒接上，之後的階段才會做。")}
              data-testid="workbench-refine"
            >
              在 Editkin 精修
            </button>
            <small id="refine-reason" className="reason" data-testid="workbench-refine-reason">
              {refine.disabled ? refine.reason : `Editkin ${editkin?.version ?? ""} 就緒`}
            </small>
          </span>
          <span className="action-with-reason">
            <span className="deliver-line">
              <select
                value={chosen}
                disabled={job?.status !== "waitingReview" || targets.length === 0}
                onChange={(e) => setTarget(e.target.value)}
                aria-label="交付給"
                data-testid="workbench-target"
              >
                {targets.map((t) => (
                  <option key={t} value={t}>{t === "archive" ? "歸檔" : nameOf(t)}</option>
                ))}
              </select>
              <button type="button" disabled={job?.status !== "waitingReview" || !chosen} onClick={() => void deliver()} data-testid="workbench-deliver">
                交付下一位
              </button>
            </span>
            <small className="reason">
              {job?.status === "waitingReview" ? "發布熊的工作要等你核准才會往下走，也不會真的發出去。" : "要有等你看的成品才能交付。"}
            </small>
          </span>
        </div>
        {note && <p className="banner hint" role="status" data-testid="workbench-note">{note}</p>}

        {history.length > 0 && (
          <ul className="job-history" data-testid="workbench-history" aria-label="先前的影片">
            {history.map((j) => (
              <li key={j.id}>
                <span title={j.originalName}>{j.originalName}</span>
                <span className={`job-chip tone-${jobLabel(j).tone}`}>{jobLabel(j).label}</span>
              </li>
            ))}
          </ul>
        )}
    </WorkbenchFrame>
  );
}
