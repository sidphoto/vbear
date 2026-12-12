import { useState } from "react";
import type { JobView } from "../contracts";
import { jobLabel, latestJob } from "../studio/jobs";
import { DeliverControl } from "./DeliverControl";
import { WorkbenchFrame } from "./WorkbenchFrame";
import { parseBrief, platformLabel, scriptFor, SIMULATION_NOTICE } from "./data.ts";
import { useArtifactJson } from "./useArtifact";

interface Props {
  bearId: string;
  bearName: string;
  jobs: JobView[];
  nameOf: (bearId: string) => string;
  onDelivered: (toBearId: string) => void;
  onClose: () => void;
}

/** The support bear's workbench: keyword rules and the reply scripts they point at (simulated; no inbox is connected). Then 「歸檔」. */
export function SupportWorkbench({ bearId, bearName, jobs, nameOf, onDelivered, onClose }: Props) {
  const job = latestJob(jobs, bearId);
  const status = job ? jobLabel(job) : null;
  const brief = useArtifactJson(job, "support-brief.json", parseBrief);
  const [pick, setPick] = useState<string | null>(null);
  const value = brief.state === "ready" ? brief.value : null;
  const picked = value ? (value.rules.find((r) => r.keyword === pick) ?? value.rules[0] ?? null) : null;
  const script = value && picked ? scriptFor(value, picked.scriptId) : null;

  return (
    <WorkbenchFrame title={`${bearName}的客服工作台`} onClose={onClose}>
      <p className="banner hint sim-banner" data-testid="sim-notice">{SIMULATION_NOTICE}沒有連到任何收件匣或留言區。</p>
      {job && status ? (
        <section className="job-main" data-testid="workbench-job" data-status={job.status}>
          <div className="job-line">
            <strong className="job-name" title={job.originalName}>{job.originalName}</strong>
            <span className={`job-chip tone-${status.tone}`} data-testid="workbench-status">{status.label}</span>
          </div>
          {job.status === "failed" || job.status === "blocked" ? (
            <p className="job-empty bad" data-testid="workbench-failed">這個工作沒有完成：{job.error ?? "原因未知"}</p>
          ) : job.status === "queued" || job.status === "running" ? (
            <p className="job-empty" data-testid="workbench-waiting">{bearName}正在整理客服規則。</p>
          ) : value ? (
            <div className="support-grid" data-testid="support-brief">
              <div>
                <h3>關鍵字規則（模擬）</h3>
                <p className="reason">適用平台：{value.platforms.map(platformLabel).join("、") || "未知"}</p>
                <ul className="rules" data-testid="support-rules">
                  {value.rules.map((r) => (
                    <li key={r.keyword}>
                      <button type="button" className={r.keyword === picked?.keyword ? "on" : ""} onClick={() => setPick(r.keyword)} data-testid={`rule-${r.keyword}`}>
                        留言出現「{r.keyword}」
                      </button>
                    </li>
                  ))}
                </ul>
              </div>
              <div>
                <h3>私訊回覆腳本預覽（模擬）</h3>
                {script ? (
                  <div className="script" data-testid="support-script">
                    <strong>{script.title}</strong>
                    <ol>
                      {script.steps.map((s, i) => (
                        <li key={i}>{s}</li>
                      ))}
                    </ol>
                  </div>
                ) : (
                  <p className="job-empty" data-testid="support-script-missing">這條規則指向的腳本不存在。</p>
                )}
              </div>
            </div>
          ) : (
            <p className="job-empty" data-testid="support-brief-missing">{brief.state === "loading" ? "讀取中…" : "讀不到客服規則。"}</p>
          )}
        </section>
      ) : (
        <p className="job-empty" data-testid="workbench-empty">還沒有工作。發布熊的成品核准並交給{bearName}後，這裡會出現客服規則。</p>
      )}
      <div className="workbench-actions">
        <DeliverControl job={job} nameOf={nameOf} onDelivered={onDelivered} readyHint="歸檔後這個工作就結束了，不能再往下交。" />
      </div>
    </WorkbenchFrame>
  );
}
