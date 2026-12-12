// Pure helpers for the video-feeding pipeline: the job list, what to say about a job, and the workbench buttons.
import type { EditkinState, JobLogEntry, JobStatus, JobView } from "./../contracts";

/** The only bear that takes videos in this phase. */
export const EDITOR_BEAR_ID = "editor-bear";

const MAX_KEPT_JOBS = 20;

const byNewest = (a: JobView, b: JobView) =>
  Date.parse(b.createdAt) - Date.parse(a.createdAt) || (a.id < b.id ? 1 : a.id > b.id ? -1 : 0);

/**
 * Put one job (pushed by the server or returned by an upload) into the list. An older copy of a job already in the
 * list is ignored, so a late event cannot move a finished job back to "running".
 */
export function applyJob(list: JobView[], job: JobView): JobView[] {
  const known = list.find((j) => j.id === job.id);
  if (known) {
    const knownAt = Date.parse(known.updatedAt);
    const incomingAt = Date.parse(job.updatedAt);
    if (knownAt > incomingAt) return list;
    // Same instant: the server clock only has so many digits, so a later step of the same run can carry the same
    // updatedAt. Never let the earlier step (lower weight) replace the later one.
    // A job that was run again carries a longer log: that is the newer copy even though its status weighs less.
    const knownLog = known.log?.length ?? 0;
    const incomingLog = job.log?.length ?? 0;
    if (knownAt === incomingAt && knownLog > incomingLog) return list;
    if (knownAt === incomingAt && knownLog === incomingLog && STATUS_WEIGHT[known.status] > STATUS_WEIGHT[job.status]) return list;
  }
  return [...list.filter((j) => j.id !== job.id), job].sort(byNewest).slice(0, MAX_KEPT_JOBS);
}

/** Merge a full read (after connecting or reconnecting) into what we have, job by job. */
export function applyJobsSnapshot(list: JobView[], snapshot: JobView[]): JobView[] {
  return snapshot.reduce(applyJob, list);
}

/** How far along a job's run a status is; breaks a tie between two copies with the same `updatedAt`. */
const STATUS_WEIGHT: Record<JobStatus, number> = {
  queued: 0,
  running: 1,
  awaitingApproval: 2,
  waitingReview: 2,
  delivered: 3,
  failed: 3,
  blocked: 3,
  cancelled: 4,
};

export type JobTone = "busy" | "attention" | "ok" | "bad" | "muted";

const STATUS_TEXT: Record<JobStatus, { label: string; tone: JobTone }> = {
  queued: { label: "排隊中", tone: "busy" },
  running: { label: "剪輯中", tone: "busy" },
  awaitingApproval: { label: "等你核准", tone: "attention" },
  waitingReview: { label: "完成，等你看", tone: "attention" },
  delivered: { label: "已交付", tone: "ok" },
  failed: { label: "失敗", tone: "bad" },
  blocked: { label: "已擋下", tone: "bad" },
  cancelled: { label: "已解除", tone: "muted" },
};

const RUNNING_TEXT: Record<string, string> = {
  editing: "剪輯中",
  design: "製作圖文中",
  publish: "準備發布草稿中",
  support: "整理客服腳本中",
};

export function jobStatusText(status: JobStatus): { label: string; tone: JobTone } {
  return STATUS_TEXT[status] ?? { label: "未知", tone: "bad" };
}

/**
 * What a desk or workbench says about a job. The stage matters (a running design job is not 「剪輯中」), and an approved
 * publish job says exactly the server's sentence: it was approved in a simulation, nothing was published.
 */
export function jobLabel(job: JobView): { label: string; tone: JobTone } {
  if (job.status === "running") return { label: RUNNING_TEXT[job.stage] ?? "處理中", tone: "busy" };
  if (job.status === "delivered" && job.stage === "archived") return { label: "已歸檔", tone: "ok" };
  if (job.status === "waitingReview" && job.approval) return { label: job.approval.label, tone: "ok" };
  if (isRevoked(job)) return { label: REVOKED_LABEL, tone: "attention" };
  return jobStatusText(job.status);
}

/** A job the bear stopped working on: it failed, the guard blocked it, or the person gave it up. */
export const isStopped = (job: JobView): boolean => job.status === "failed" || job.status === "blocked" || job.status === "cancelled";

/** Only a blocked job has 「重跑」 and 「解除」; a failed one was a crash and a cancelled one is final. */
export const canRecover = (job: JobView | null): boolean => job?.status === "blocked";

const LOG_TEXT: Record<string, string> = {
  blocked: "被擋下", retried: "按了重跑", cancelled: "按了解除", approved: "核准了（模擬，未實際發布）", revoked: "收回了核准",
};

/** The words every window uses for a publish job whose approval was taken back and not given again yet. */
export const REVOKED_LABEL = "已收回，尚未重新核准";

/** True for a publish job at the lock whose latest approval event is a revoke: it was approved once and taken back. */
export function isRevoked(job: JobView | null): boolean {
  if (!job || job.status !== "awaitingApproval") return false;
  const last = [...(job.log ?? [])].reverse().find((e) => e.kind === "approved" || e.kind === "revoked");
  return last?.kind === "revoked";
}

/** 「收回核准」 is offered while an approved publish job still sits with the publish bear. The server has the last word (409 otherwise). */
export const canRevoke = (job: JobView | null): boolean =>
  !!job && job.status === "waitingReview" && job.bearId === "publish-bear" && !!job.approval;

/** An approved plan that was taken back is kept as a record under this name; it is not a result to hand on. */
export const isRevokedPlanName = (name: string): boolean => name.startsWith("publish-plan.revoked-");

/** One line of a job's log for people: what happened, and the server's own words when it gave any. */
export function logLine(entry: JobLogEntry): string {
  const what = LOG_TEXT[entry.kind] ?? "發生了一件事";
  return entry.detail ? `${what}：${entry.detail}` : what;
}

/** Mirror of the server's handoff graph (HandoffGraph.cs), only to offer the buttons; the server refuses anything else. */
const HANDOFF_EDGES: Record<string, string[]> = {
  "editor-bear": ["design-bear", "publish-bear"],
  "design-bear": ["publish-bear"],
  "publish-bear": ["support-bear"],
  "support-bear": ["archive"],
};

export function deliverTargets(fromBearId: string): string[] {
  return HANDOFF_EDGES[fromBearId] ?? [];
}

/** The newest job of a bear, or null. */
export function latestJob(jobs: JobView[], bearId: string): JobView | null {
  return jobs.filter((j) => j.bearId === bearId).sort(byNewest)[0] ?? null;
}

/** The preview to play: the first video artifact of a job that is waiting for review (or already delivered). */
export function previewOf(job: JobView | null): { url: string; name: string } | null {
  if (!job || (job.status !== "waitingReview" && job.status !== "delivered")) return null;
  const video = [...job.artifacts, ...job.inherited].find((a) => a.contentType.startsWith("video/"));
  return video ? { url: video.url, name: video.name } : null;
}

/**
 * The 「在 Editkin 精修」 button. Only a ready Editkin enables it; every other answer, and not having an answer yet,
 * keeps it off and says why. Even when ready the button only reports that the connection is not built yet.
 */
export function editkinButton(state: EditkinState | null): { disabled: boolean; reason: string } {
  if (!state) return { disabled: true, reason: "還在確認剪輯軟體的狀態。" };
  switch (state.status) {
    case "ready":
      return { disabled: false, reason: "" };
    case "outdated":
      return { disabled: true, reason: state.missingTools.length ? `Editkin 版本過舊，缺少：${state.missingTools.join("、")}。` : "Editkin 版本過舊。" };
    case "notInstalled":
      return { disabled: true, reason: "這台電腦沒有安裝 Editkin。" };
    default:
      return { disabled: true, reason: state.reason ? `無法確認 Editkin 是否可用：${state.reason}` : "無法確認 Editkin 是否可用（未知）。" };
  }
}

/** Whether a drag carries files (so the drop zone lights up for files only, not for dragged text or links). */
export function dragHasFiles(types: ArrayLike<string> | null | undefined): boolean {
  return !!types && Array.from(types).includes("Files");
}
