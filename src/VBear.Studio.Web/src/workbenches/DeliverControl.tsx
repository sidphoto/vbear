import { useState } from "react";
import type { JobView } from "../contracts";
import { deliverJob } from "../studio/api";
import { deliverTargets } from "../studio/jobs";

interface Props {
  job: JobView | null;
  nameOf: (bearId: string) => string;
  /** The server accepted the handoff. */
  onDelivered: (toBearId: string) => void;
  /** Said under the button while the job can be handed on. */
  readyHint: string;
  /** When set, the button is off and this is why (for example unsaved edits); it replaces the other lines. */
  disabledReason?: string;
}

/** 「交付下一位」: the bears the handoff graph allows from the job's holder, and a button. The server has the last word. */
export function DeliverControl({ job, nameOf, onDelivered, readyHint, disabledReason }: Props) {
  const [target, setTarget] = useState("");
  const [note, setNote] = useState<string | null>(null);
  const targets = job ? deliverTargets(job.bearId) : [];
  const chosen = targets.includes(target) ? target : (targets[0] ?? "");
  const ready = job?.status === "waitingReview" && !!chosen && !disabledReason;

  async function deliver() {
    if (!job || !chosen) return;
    const r = await deliverJob(job.id, chosen);
    if (r.ok) onDelivered(chosen);
    else setNote(r.message);
  }

  return (
    <span className="action-with-reason">
      <span className="deliver-line">
        <select value={chosen} disabled={!ready} onChange={(e) => setTarget(e.target.value)} aria-label="交付給" data-testid="workbench-target">
          {targets.map((t) => (
            <option key={t} value={t}>{t === "archive" ? "歸檔" : nameOf(t)}</option>
          ))}
        </select>
        <button type="button" disabled={!ready} onClick={() => void deliver()} data-testid="workbench-deliver">
          {chosen === "archive" ? "歸檔" : "交付下一位"}
        </button>
      </span>
      <small className="reason" data-testid="workbench-deliver-reason">
        {disabledReason ?? (job?.status === "waitingReview" ? readyHint : job?.status === "awaitingApproval" ? "要先核准才能交付。" : "要有等你看的成品才能交付。")}
      </small>
      {note && <small className="reason bad" role="alert" data-testid="workbench-deliver-note">{note}</small>}
    </span>
  );
}
