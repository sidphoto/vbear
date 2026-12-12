// Pure helpers for the video-feeding pipeline: the job list, what to say about a job, and the workbench buttons.
import type { EditkinState, JobStatus, JobView } from "./../contracts";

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
  if (known && Date.parse(known.updatedAt) > Date.parse(job.updatedAt)) return list;
  return [...list.filter((j) => j.id !== job.id), job].sort(byNewest).slice(0, MAX_KEPT_JOBS);
}

/** Merge a full read (after connecting or reconnecting) into what we have, job by job. */
export function applyJobsSnapshot(list: JobView[], snapshot: JobView[]): JobView[] {
  return snapshot.reduce(applyJob, list);
}

export type JobTone = "busy" | "attention" | "ok" | "bad";

const STATUS_TEXT: Record<JobStatus, { label: string; tone: JobTone }> = {
  queued: { label: "排隊中", tone: "busy" },
  running: { label: "剪輯中", tone: "busy" },
  waitingReview: { label: "完成，等你看", tone: "attention" },
  delivered: { label: "已交付", tone: "ok" },
  failed: { label: "失敗", tone: "bad" },
};

export function jobStatusText(status: JobStatus): { label: string; tone: JobTone } {
  return STATUS_TEXT[status] ?? { label: "未知", tone: "bad" };
}

/** The newest job of a bear, or null. */
export function latestJob(jobs: JobView[], bearId: string): JobView | null {
  return jobs.filter((j) => j.bearId === bearId).sort(byNewest)[0] ?? null;
}

/** The preview to play: the first video artifact of a job that is waiting for review (or already delivered). */
export function previewOf(job: JobView | null): { url: string; name: string } | null {
  if (!job || (job.status !== "waitingReview" && job.status !== "delivered")) return null;
  const video = job.artifacts.find((a) => a.contentType.startsWith("video/"));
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
