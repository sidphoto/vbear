import { useEffect, useMemo, useState } from "react";
import type { JobView } from "../contracts";
import { approveJob, revokeJob, saveArtifact } from "../studio/api";
import { canRevoke, isRevoked, isRevokedPlanName, isStopped, jobLabel, latestJob } from "../studio/jobs";
import { DeliverControl } from "./DeliverControl";
import { StoppedJob } from "./StoppedJob";
import { WorkbenchFrame } from "./WorkbenchFrame";
import { approveGate, draftBody, draftDirty, draftProblem, formOfDraft, parseDraft, PLATFORMS, SIMULATION_NOTICE, togglePlatform, type DraftForm } from "./data.ts";
import { useArtifactJson } from "./useArtifact";

interface Props {
  bearId: string;
  bearName: string;
  jobs: JobView[];
  nameOf: (bearId: string) => string;
  acceptJob: (job: JobView) => void;
  onDelivered: (toBearId: string) => void;
  onClose: () => void;
}

/** Minutes the viewer's clock is ahead of UTC (Taiwan: 480). */
const viewerOffset = () => -new Date().getTimezoneOffset();

const EMPTY: DraftForm = { platforms: [], at: "", summary: "" };

/**
 * The publish bear's workbench. The draft (platforms, time, text) can be changed while the job waits at the approval lock;
 * saving changes the content hash, and the red button approves exactly the hash the server last gave. Approving only records
 * 「已核准（模擬）」: nothing is sent anywhere, and the page says so in words.
 */
export function PublishWorkbench({ bearId, bearName, jobs, nameOf, acceptJob, onDelivered, onClose }: Props) {
  const job = latestJob(jobs, bearId);
  const status = job ? jobLabel(job) : null;
  const draft = useArtifactJson(job, "publish-draft.json", parseDraft);
  const saved = draft.state === "ready" ? draft.value : null;
  const offset = useMemo(viewerOffset, []);

  const [form, setForm] = useState<DraftForm>(EMPTY);
  const [note, setNote] = useState<{ tone: "info" | "error"; text: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const [confirmingRevoke, setConfirmingRevoke] = useState(false);

  useEffect(() => {
    if (saved) setForm(formOfDraft(saved, offset));
  }, [saved, offset]);

  const atLock = job?.status === "awaitingApproval";
  const dirty = draftDirty(saved, form, offset);
  const problem = dirty ? draftProblem(form, Date.now(), offset) : null;
  const gate = approveGate(job, dirty);
  const revokable = canRevoke(job);
  const revoked = isRevoked(job);
  const records = job?.artifacts.filter((a) => isRevokedPlanName(a.name)) ?? [];

  async function save() {
    const body = draftBody(form, offset);
    if (!job || !body || problem) return;
    setBusy(true);
    const r = await saveArtifact(job.id, "publish-draft.json", body);
    setBusy(false);
    if (r.ok) {
      acceptJob(r.job);
      setNote({ tone: "info", text: "草稿已儲存。內容變了，核准用的摘要也跟著換新。" });
    } else {
      setNote({ tone: "error", text: r.message });
    }
  }

  async function approve() {
    if (!job || !job.contentHash || !gate.enabled) return;
    setBusy(true);
    const r = await approveJob(job.id, job.contentHash);
    setBusy(false);
    if (r.ok) {
      if (r.job) acceptJob(r.job);
      setNote({ tone: "info", text: "已核准（模擬，未實際發布）。沒有任何東西被發出去。" });
    } else {
      setNote({ tone: "error", text: r.message });
    }
  }

  async function revoke() {
    if (!job || !revokable) return;
    setBusy(true);
    const r = await revokeJob(job.id);
    setBusy(false);
    setConfirmingRevoke(false);
    if (r.ok) {
      if (r.job) acceptJob(r.job);
      setNote({ tone: "info", text: r.message });
    } else {
      setNote({ tone: "error", text: r.message });
    }
  }

  return (
    <WorkbenchFrame title={`${bearName}的發布工作台`} onClose={onClose}>
      <p className="banner hint sim-banner" data-testid="sim-notice">
        {SIMULATION_NOTICE}「核准發布（模擬）」按下去<strong>不會真的發出去</strong>，只會記下一筆模擬的核准。
      </p>
      {job && status ? (
        <section className="job-main" data-testid="workbench-job" data-status={job.status}>
          <div className="job-line">
            <strong className="job-name" title={job.originalName}>{job.originalName}</strong>
            <span className={`job-chip tone-${status.tone}`} data-testid="workbench-status">{status.label}</span>
          </div>
          {isStopped(job) ? (
            <StoppedJob job={job} lead="這個工作沒有完成" />
          ) : job.status === "queued" || job.status === "running" ? (
            <p className="job-empty" data-testid="workbench-waiting">{bearName}正在準備發布草稿。</p>
          ) : saved ? (
            <div className="publish-form" data-testid="publish-form">
              {revoked && (
                <p className="banner hint revoked-notice" role="status" data-testid="revoked-notice">
                  已收回，尚未重新核准。上一次的核准已作廢，這份計畫不會交給客服熊；可以先改草稿，再按「核准發布（模擬）」用新的內容摘要重新核准。
                </p>
              )}
              <fieldset disabled={!atLock || busy}>
                <legend>發布到（模擬）</legend>
                <div className="platforms">
                  {PLATFORMS.map((p) => (
                    <label key={p.id} className="check">
                      <input
                        type="checkbox"
                        checked={form.platforms.includes(p.id)}
                        onChange={() => setForm((f) => ({ ...f, platforms: togglePlatform(f.platforms, p.id) }))}
                        data-testid={`platform-${p.id}`}
                      />
                      {p.label}
                    </label>
                  ))}
                </div>
              </fieldset>
              <label className="field">
                <span>排程時間（你的電腦時區）</span>
                <input type="datetime-local" value={form.at} disabled={!atLock || busy} onChange={(e) => setForm((f) => ({ ...f, at: e.target.value }))} data-testid="publish-time" />
              </label>
              <label className="field">
                <span>文案</span>
                <textarea value={form.summary} rows={4} disabled={!atLock || busy} onChange={(e) => setForm((f) => ({ ...f, summary: e.target.value }))} data-testid="publish-summary" />
              </label>
              <div className="copy-actions">
                <button type="button" disabled={!atLock || !dirty || !!problem || busy} onClick={() => void save()} data-testid="publish-save">
                  儲存草稿
                </button>
                <small className={`reason${problem ? " bad" : ""}`} data-testid="publish-state">
                  {!atLock ? (revokable ? "已核准，要修改請先收回核准。" : "只有停在核准關卡時才能修改。") : problem ?? (dirty ? "有還沒儲存的修改。" : "已儲存。")}
                </small>
              </div>
              {records.length > 0 && (
                <div className="revoked-records" data-testid="revoked-records">
                  <small>作廢的核准紀錄（保留不刪）：</small>
                  <ul>
                    {records.map((a) => (
                      <li key={a.name}><code>{a.name}</code> <span className="job-chip tone-muted">已作廢</span></li>
                    ))}
                  </ul>
                </div>
              )}
            </div>
          ) : (
            <p className="job-empty" data-testid="publish-draft-missing">{draft.state === "loading" ? "讀取中…" : "讀不到發布草稿，所以不能核准。"}</p>
          )}
        </section>
      ) : (
        <p className="job-empty" data-testid="workbench-empty">還沒有工作。把剪輯熊或圖文熊的成品交給{bearName}後，會停在這裡等你核准。</p>
      )}

      <div className="workbench-actions">
        <span className="action-with-reason">
          <button type="button" className="danger" disabled={!gate.enabled || busy} onClick={() => void approve()} data-testid="approve-button">
            核准發布（模擬）
          </button>
          <small className="reason" data-testid="approve-reason">{gate.reason}</small>
        </span>
        {revokable && (
          <span className="action-with-reason">
            {confirmingRevoke ? (
              <span className="revoke-confirm" role="alertdialog" aria-label="確認收回核准" data-testid="revoke-confirm">
                <strong>確定要收回核准嗎？</strong>
                <small className="reason">收回後這個工作回到核准關卡，要重新核准才能交給客服熊。沒有任何東西被發出去，所以不會撤回什麼。</small>
                <span className="revoke-buttons">
                  <button type="button" className="danger" disabled={busy} onClick={() => void revoke()} data-testid="revoke-confirm-yes">確定收回</button>
                  <button type="button" disabled={busy} onClick={() => setConfirmingRevoke(false)} data-testid="revoke-confirm-no">先不要</button>
                </span>
              </span>
            ) : (
              <>
                <button type="button" disabled={busy} onClick={() => setConfirmingRevoke(true)} data-testid="revoke-button">收回核准</button>
                <small className="reason" data-testid="revoke-reason">還沒交給客服熊之前，可以收回核准、改文案後再核准。</small>
              </>
            )}
          </span>
        )}
        <DeliverControl job={job} nameOf={nameOf} onDelivered={onDelivered} readyHint="交給客服熊，整理關鍵字規則和私訊腳本（模擬）。" />
      </div>
      {note && <p className={`banner ${note.tone === "error" ? "error" : "hint"}`} role={note.tone === "error" ? "alert" : "status"} data-testid="workbench-note">{note.text}</p>}
    </WorkbenchFrame>
  );
}
