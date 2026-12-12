import { useState } from "react";
import type { JobView } from "../contracts";
import { cancelJob, retryJob } from "../studio/api";
import { canRecover, logLine } from "../studio/jobs";

interface Props {
  job: JobView;
  /** Opens the sentence when the job failed or was blocked, for example 「這個工作沒有完成」. */
  lead: string;
}

/**
 * What a workbench says about a job that stopped: why, the 「重跑」 and 「解除」 buttons (blocked jobs only; the server has the
 * last word), and the job's log. Failed jobs only get the reason; a cancelled job is final.
 */
export function StoppedJob({ job, lead }: Props) {
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState<string | null>(null);

  async function act(run: typeof retryJob) {
    setBusy(true);
    const r = await run(job.id);
    setBusy(false);
    setNote(r.message);
  }

  const reasonText = (job.error ?? "原因未記錄").replace(/[。.\s]+$/, ""); // the sentence below ends with its own 。

  return (
    <div className="stopped-job" data-testid="stopped-job" data-status={job.status}>
      {job.status === "cancelled" ? (
        <p className="job-empty" data-testid="workbench-cancelled">已解除：{reasonText}。這個工作不會再執行，歷史還留著。</p>
      ) : (
        <p className="job-empty bad" data-testid="workbench-failed">{lead}：{job.error ?? "原因未知"}</p>
      )}
      {canRecover(job) && (
        <div className="recovery" data-testid="recovery">
          <button type="button" disabled={busy} onClick={() => void act(retryJob)} data-testid="job-retry">重跑</button>
          <button type="button" disabled={busy} onClick={() => void act(cancelJob)} data-testid="job-cancel">解除</button>
          <small className="reason">重跑會重新檢查花費停損（上限調高或成本降下才會過）；解除是放棄這個工作，歷史會留著。</small>
        </div>
      )}
      {note && <small className="reason" role="status" data-testid="recovery-note">{note}</small>}
      {job.log?.length > 0 && (
        <ul className="job-log" data-testid="job-log" aria-label="這個工作的紀錄">
          {job.log.map((entry, i) => (
            <li key={`${entry.utc}-${i}`} data-kind={entry.kind}>
              <span>{logLine(entry)}</span>
              <time dateTime={entry.utc}>{new Date(entry.utc).toLocaleTimeString("zh-TW", { hour: "2-digit", minute: "2-digit", second: "2-digit" })}</time>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
