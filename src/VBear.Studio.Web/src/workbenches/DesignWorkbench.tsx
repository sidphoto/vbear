import { useEffect, useState } from "react";
import type { JobView } from "../contracts";
import { saveArtifact } from "../studio/api";
import { isStopped, jobLabel, latestJob } from "../studio/jobs";
import { DeliverControl } from "./DeliverControl";
import { StoppedJob } from "./StoppedJob";
import { WorkbenchFrame } from "./WorkbenchFrame";
import { copyDirty, copyProblem, findArtifact, hashtagsFromText, hashtagsToText, parseCarousel, parseCopy, parseCoverInfo, coverCaption, SIMULATION_NOTICE } from "./data.ts";
import { useArtifactJson } from "./useArtifact";

interface Props {
  bearId: string;
  bearName: string;
  jobs: JobView[];
  nameOf: (bearId: string) => string;
  /** A saved edit comes back as the job with its new content hash. */
  acceptJob: (job: JobView) => void;
  onDelivered: (toBearId: string) => void;
  onClose: () => void;
}

/**
 * The design bear's workbench: a cover (a real video frame when a local ffmpeg can take one, a placeholder otherwise), three carousel cards and the caption, which can be fine-tuned while the
 * job waits for review. Everything here is the fake runner's output and says so.
 */
export function DesignWorkbench({ bearId, bearName, jobs, nameOf, acceptJob, onDelivered, onClose }: Props) {
  const job = latestJob(jobs, bearId);
  const status = job ? jobLabel(job) : null;
  const cover = findArtifact(job, "design-cover.png");
  const carousel = useArtifactJson(job, "design-carousel.json", parseCarousel);
  const copy = useArtifactJson(job, "design-copy.json", parseCopy);
  const coverInfo = useArtifactJson(job, "design-cover.json", parseCoverInfo);
  const coverSaid = coverCaption(coverInfo.state === "ready" ? coverInfo.value : null);
  const saved = copy.state === "ready" ? copy.value : null;

  const [caption, setCaption] = useState("");
  const [tags, setTags] = useState("");
  const [note, setNote] = useState<{ tone: "info" | "error"; text: string } | null>(null);
  const [saving, setSaving] = useState(false);

  // What is saved on the server replaces what is typed whenever the file changes (a new job, or after a save).
  useEffect(() => {
    if (saved) {
      setCaption(saved.caption);
      setTags(hashtagsToText(saved.hashtags));
    }
  }, [saved]);

  const editable = job?.status === "waitingReview" && !!saved;
  const dirty = copyDirty(saved, caption, tags);
  const problem = dirty ? copyProblem(caption, tags) : null;

  async function save() {
    if (!job || !dirty || problem) return;
    setSaving(true);
    const r = await saveArtifact(job.id, "design-copy.json", { caption, hashtags: hashtagsFromText(tags) });
    setSaving(false);
    if (r.ok) {
      acceptJob(r.job);
      setNote({ tone: "info", text: "文案已儲存。" });
    } else {
      setNote({ tone: "error", text: r.message });
    }
  }

  return (
    <WorkbenchFrame title={`${bearName}的圖文工作台`} onClose={onClose}>
      <p className="banner hint sim-banner" data-testid="sim-notice">{SIMULATION_NOTICE}</p>
      {job && status ? (
        <section className="job-main" data-testid="workbench-job" data-status={job.status}>
          <div className="job-line">
            <strong className="job-name" title={job.originalName}>{job.originalName}</strong>
            <span className={`job-chip tone-${status.tone}`} data-testid="workbench-status">{status.label}</span>
          </div>
          {isStopped(job) ? (
            <StoppedJob job={job} lead="這個工作沒有完成" />
          ) : job.status === "queued" || job.status === "running" ? (
            <p className="job-empty" data-testid="workbench-waiting">{bearName}正在處理，完成後這裡會出現封面、圖卡和文案。</p>
          ) : (
            <div className="design-grid">
              <figure className="design-cover" data-testid="design-cover">
                {cover ? <img src={cover.url} alt={coverSaid.alt} /> : <p className="job-empty">讀不到封面。</p>}
                <figcaption data-testid="cover-caption">
                  <span className={`cover-source tone-${coverSaid.tone}`} data-testid="cover-source" data-source={coverSaid.tone}>{coverSaid.label}</span>
                  {coverInfo.state === "loading" ? "讀取封面來源中…" : coverSaid.text}
                  {coverSaid.detail && <small className="cover-detail" data-testid="cover-detail">{coverSaid.detail}</small>}
                </figcaption>
              </figure>
              <div className="design-side">
                <h3>輪播圖卡（模擬）</h3>
                {carousel.state === "ready" ? (
                  <ol className="cards" data-testid="design-cards">
                    {carousel.value.cards.map((c, i) => (
                      <li key={i} className="card">
                        <strong>{c.title}</strong>
                        <span>{c.body}</span>
                      </li>
                    ))}
                  </ol>
                ) : (
                  <p className="job-empty" data-testid="design-cards-missing">{carousel.state === "loading" ? "讀取中…" : "讀不到圖卡資料。"}</p>
                )}
                <div className="design-copy">
                <h3>文案（模擬，可以修改）</h3>
                {saved ? (
                  <>
                    <label className="field">
                      <span>文案</span>
                      <textarea value={caption} rows={4} disabled={!editable || saving} onChange={(e) => setCaption(e.target.value)} data-testid="copy-caption" />
                    </label>
                    <label className="field">
                      <span>標籤（用空白隔開）</span>
                      <input value={tags} disabled={!editable || saving} onChange={(e) => setTags(e.target.value)} data-testid="copy-tags" />
                    </label>
                    <div className="copy-actions">
                      <button type="button" disabled={!editable || !dirty || !!problem || saving} onClick={() => void save()} data-testid="copy-save">
                        儲存文案
                      </button>
                      <small className={`reason${problem ? " bad" : ""}`} data-testid="copy-state">
                        {!editable ? "等你看的時候才能修改。" : problem ?? (dirty ? "有還沒儲存的修改。" : "已儲存。")}
                      </small>
                    </div>
                  </>
                ) : (
                  <p className="job-empty" data-testid="design-copy-missing">{copy.state === "loading" ? "讀取中…" : "讀不到文案。"}</p>
                )}
                </div>
              </div>
            </div>
          )}
        </section>
      ) : (
        <p className="job-empty" data-testid="workbench-empty">還沒有工作。把影片交給{bearName}後，這裡會出現封面、圖卡和文案。</p>
      )}
      <div className="workbench-actions">
        <DeliverControl
          job={job}
          nameOf={nameOf}
          onDelivered={onDelivered}
          disabledReason={dirty ? "先儲存文案再交付。" : undefined}
          readyHint="交給發布熊後，會停在「等你核准」，也不會真的發出去。"
        />
      </div>
      {note && <p className={`banner ${note.tone === "error" ? "error" : "hint"}`} role={note.tone === "error" ? "alert" : "status"} data-testid="workbench-note">{note.text}</p>}
    </WorkbenchFrame>
  );
}
