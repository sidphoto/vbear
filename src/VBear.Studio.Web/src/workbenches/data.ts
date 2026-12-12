// Pure data transforms for the design, publish and support workbenches. Type-only imports, so Node's test runner can load it as-is.
import type {
  DesignCarousel,
  DesignCopy,
  DesignCoverInfo,
  InheritedArtifact,
  JobArtifact,
  JobView,
  PublishDraft,
  SupportBrief,
} from "../contracts";

/** The four places a draft may name, in the order the server keeps them. */
export const PLATFORMS: ReadonlyArray<{ id: string; label: string }> = [
  { id: "instagram", label: "Instagram" },
  { id: "youtube", label: "YouTube" },
  { id: "tiktok", label: "TikTok" },
  { id: "threads", label: "Threads" },
];

export const platformLabel = (id: string): string => PLATFORMS.find((p) => p.id === id)?.label ?? id;

/** Said wherever a fake result is shown. */
export const SIMULATION_NOTICE = "這是模擬輸出：沒有呼叫任何 AI，也沒有連到任何社群平台。";

// ---- reading the files the bears wrote (anything that does not look right is null, and the UI says 「讀不到」) ----

const isRecord = (v: unknown): v is Record<string, unknown> => typeof v === "object" && v !== null && !Array.isArray(v);
const isStringList = (v: unknown): v is string[] => Array.isArray(v) && v.every((s) => typeof s === "string");

export function parseCarousel(raw: unknown): DesignCarousel | null {
  if (!isRecord(raw) || !Array.isArray(raw.cards)) return null;
  const cards = raw.cards;
  if (!cards.every((c) => isRecord(c) && typeof c.title === "string" && typeof c.body === "string")) return null;
  return {
    simulated: raw.simulated === true,
    cards: cards.map((c) => ({ title: (c as { title: string }).title, body: (c as { body: string }).body })),
    note: typeof raw.note === "string" ? raw.note : "",
  };
}

export function parseCopy(raw: unknown): DesignCopy | null {
  if (!isRecord(raw) || typeof raw.caption !== "string" || !isStringList(raw.hashtags)) return null;
  return { simulated: raw.simulated === true, caption: raw.caption, hashtags: raw.hashtags };
}

/** design-cover.json. An unknown source name is 「讀不到」, never guessed to be a real frame. */
export function parseCoverInfo(raw: unknown): DesignCoverInfo | null {
  if (!isRecord(raw) || (raw.frameSource !== "ffmpeg" && raw.frameSource !== "placeholder")) return null;
  const text = (v: unknown): string | null => (typeof v === "string" && v.trim() !== "" ? v : null);
  return {
    frameSource: raw.frameSource,
    ffmpegVersion: text(raw.ffmpegVersion),
    atSeconds: typeof raw.atSeconds === "number" && Number.isFinite(raw.atSeconds) ? raw.atSeconds : null,
    reason: text(raw.reason),
  };
}

export interface CoverCaption {
  tone: "real" | "placeholder" | "unknown";
  /** The short source label shown as a chip. */
  label: string;
  /** The caption under the picture. Only a recorded ffmpeg frame may say it is the video's picture. */
  text: string;
  alt: string;
  /** Version or reason, when there is one. */
  detail: string | null;
}

/** What to say about the cover. `null` means the job has no record of where the cover came from (an older job, or an unreadable file). */
export function coverCaption(info: DesignCoverInfo | null): CoverCaption {
  if (info === null)
    return { tone: "unknown", label: "來源未知", text: "封面：沒有記錄來源，不確定是不是影片的畫面", alt: "封面（來源未知）", detail: null };
  if (info.frameSource === "ffmpeg") {
    const at = info.atSeconds === null ? "" : `第 ${Number.isInteger(info.atSeconds) ? info.atSeconds : info.atSeconds.toFixed(1)} 秒`;
    return {
      tone: "real",
      label: "影片畫面（ffmpeg）",
      text: `封面：影片${at}的真實畫面，用本機 ffmpeg 取出`,
      alt: `封面（影片${at}的畫面）`,
      detail: info.ffmpegVersion,
    };
  }
  return {
    tone: "placeholder",
    label: "佔位圖",
    text: "模擬封面：佔位圖，不是影片的畫面",
    alt: "模擬封面（佔位圖）",
    detail: info.reason ?? "沒有記錄原因",
  };
}

export function parseDraft(raw: unknown): PublishDraft | null {
  if (!isRecord(raw) || !isStringList(raw.platforms) || typeof raw.suggestedAtUtc !== "string" || typeof raw.copySummary !== "string") return null;
  if (Number.isNaN(Date.parse(raw.suggestedAtUtc))) return null;
  return { simulated: raw.simulated === true, platforms: raw.platforms, suggestedAtUtc: raw.suggestedAtUtc, copySummary: raw.copySummary };
}

export function parseBrief(raw: unknown): SupportBrief | null {
  if (!isRecord(raw) || !isStringList(raw.platforms) || !Array.isArray(raw.rules) || !Array.isArray(raw.scripts)) return null;
  if (!raw.rules.every((r) => isRecord(r) && typeof r.keyword === "string" && typeof r.scriptId === "string")) return null;
  if (!raw.scripts.every((s) => isRecord(s) && typeof s.id === "string" && typeof s.title === "string" && isStringList(s.steps))) return null;
  return {
    simulated: raw.simulated === true,
    platforms: raw.platforms,
    rules: raw.rules.map((r) => ({ keyword: (r as { keyword: string }).keyword, scriptId: (r as { scriptId: string }).scriptId })),
    scripts: raw.scripts.map((s) => {
      const x = s as { id: string; title: string; steps: string[] };
      return { id: x.id, title: x.title, steps: x.steps };
    }),
    note: typeof raw.note === "string" ? raw.note : "",
  };
}

/** The script a rule points at, or null (the preview then says the script is missing instead of inventing one). */
export const scriptFor = (brief: SupportBrief, scriptId: string) => brief.scripts.find((s) => s.id === scriptId) ?? null;

// ---- the design bear's copy ----

/** Hashtags typed in one box: split on spaces, commas and line breaks, one leading '#', no duplicates. */
export function hashtagsFromText(text: string): string[] {
  const out: string[] = [];
  for (const piece of text.split(/[\s,，、]+/)) {
    const tag = piece.replace(/^#+/, "");
    if (!tag) continue;
    const withHash = `#${tag}`;
    if (!out.includes(withHash)) out.push(withHash);
  }
  return out;
}

export const hashtagsToText = (tags: string[]): string => tags.join(" ");

/** True when what is typed differs from what the server has saved. */
export function copyDirty(saved: DesignCopy | null, caption: string, hashtagText: string): boolean {
  if (!saved) return false;
  const a = hashtagsFromText(hashtagText);
  return caption.trim() !== saved.caption.trim() || a.length !== saved.hashtags.length || a.some((t, i) => t !== saved.hashtags[i]);
}

/** A quick check before sending; the server checks again and has the last word. */
export function copyProblem(caption: string, hashtagText: string): string | null {
  if (caption.trim().length === 0) return "文案不能是空的。";
  if (caption.trim().length > 2200) return "文案不能超過 2200 字。";
  const tags = hashtagsFromText(hashtagText);
  if (tags.length > 30) return "標籤最多 30 個。";
  if (tags.some((t) => t.length > 51)) return "每個標籤不能超過 50 字。";
  return null;
}

// ---- the publish bear's draft ----

/** Platforms with one id flipped, always in the catalogue's order. */
export function togglePlatform(list: string[], id: string): string[] {
  const set = new Set(list);
  if (set.has(id)) set.delete(id);
  else set.add(id);
  return PLATFORMS.map((p) => p.id).filter((p) => set.has(p));
}

export interface DraftForm {
  platforms: string[];
  /** `YYYY-MM-DDTHH:mm`, the value of a datetime-local input, in the viewer's own time zone. */
  at: string;
  summary: string;
}

const pad = (n: number, width = 2) => String(n).padStart(width, "0");

/** UTC instant -> datetime-local text, for a viewer `offsetMinutes` ahead of UTC (Taiwan: +480). */
export function toLocalInput(iso: string, offsetMinutes: number): string {
  const ms = Date.parse(iso);
  if (Number.isNaN(ms)) return "";
  const d = new Date(ms + offsetMinutes * 60_000);
  return `${pad(d.getUTCFullYear(), 4)}-${pad(d.getUTCMonth() + 1)}-${pad(d.getUTCDate())}T${pad(d.getUTCHours())}:${pad(d.getUTCMinutes())}`;
}

/** datetime-local text -> UTC ISO string, or null when it is not a time. */
export function fromLocalInput(text: string, offsetMinutes: number): string | null {
  const m = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})$/.exec(text.trim());
  if (!m) return null;
  const [y, mo, d, h, mi] = m.slice(1).map(Number);
  const ms = Date.UTC(y, mo - 1, d, h, mi) - offsetMinutes * 60_000;
  const check = new Date(Date.UTC(y, mo - 1, d, h, mi));
  if (Number.isNaN(ms) || check.getUTCMonth() !== mo - 1 || check.getUTCDate() !== d || h > 23 || mi > 59) return null;
  return new Date(ms).toISOString();
}

export const formOfDraft = (d: PublishDraft, offsetMinutes: number): DraftForm => ({
  platforms: PLATFORMS.map((p) => p.id).filter((p) => d.platforms.includes(p)),
  at: toLocalInput(d.suggestedAtUtc, offsetMinutes),
  summary: d.copySummary,
});

export function draftDirty(saved: PublishDraft | null, form: DraftForm, offsetMinutes: number): boolean {
  if (!saved) return false;
  const base = formOfDraft(saved, offsetMinutes);
  return (
    form.summary.trim() !== base.summary.trim() ||
    form.at !== base.at ||
    form.platforms.length !== base.platforms.length ||
    form.platforms.some((p, i) => p !== base.platforms[i])
  );
}

/** The sentence to show before sending, or null when the form can be sent. Mirrors the server's rules. */
export function draftProblem(form: DraftForm, nowMs: number, offsetMinutes: number): string | null {
  if (form.platforms.length === 0) return "至少要選一個平台。";
  const iso = fromLocalInput(form.at, offsetMinutes);
  if (!iso) return "請填排程時間。";
  const at = Date.parse(iso);
  if (at <= nowMs) return "排程時間要在現在之後。";
  if (at > nowMs + 365 * 24 * 3600_000) return "排程時間不能超過一年後。";
  if (form.summary.trim().length === 0) return "文案不能是空的。";
  if (form.summary.trim().length > 2200) return "文案不能超過 2200 字。";
  return null;
}

/** The request body for PUT .../publish-draft.json, or null when the time is not valid. */
export function draftBody(form: DraftForm, offsetMinutes: number): { platforms: string[]; suggestedAtUtc: string; copySummary: string } | null {
  const iso = fromLocalInput(form.at, offsetMinutes);
  return iso ? { platforms: form.platforms, suggestedAtUtc: iso, copySummary: form.summary.trim() } : null;
}

// ---- the approval button ----

/**
 * Whether the red 「核准發布（模擬）」 button may be pressed, and the sentence under it when it may not. It is on only for
 * a job that waits at the lock, has a content hash to send, and has no unsaved edits (an approval must cover exactly what was saved).
 */
export function approveGate(job: JobView | null, dirty: boolean): { enabled: boolean; reason: string } {
  if (!job) return { enabled: false, reason: "還沒有等你核准的發布草稿。" };
  if (job.approval) return { enabled: false, reason: `${job.approval.label}。這一步沒有真的發出去。` };
  if (job.status === "running" || job.status === "queued") return { enabled: false, reason: "發布熊還在準備草稿。" };
  if (job.status === "failed" || job.status === "blocked") return { enabled: false, reason: job.error ?? "這個工作沒有成功，不能核准。" };
  if (job.status !== "awaitingApproval") return { enabled: false, reason: "這個工作現在不在核准關卡。" };
  if (!job.contentHash) return { enabled: false, reason: "讀不到內容摘要，不能核准。" };
  if (dirty) return { enabled: false, reason: "有還沒儲存的修改，先按「儲存草稿」再核准。" };
  const last = [...(job.log ?? [])].reverse().find((e) => e.kind === "approved" || e.kind === "revoked");
  if (last?.kind === "revoked")
    return { enabled: true, reason: "已收回，尚未重新核准。可以先改草稿；按下去會用新的內容摘要重新記下「已核准（模擬）」，不會真的發出去。" };
  return { enabled: true, reason: "按下去只會記下「已核准（模擬）」，不會真的發出去。" };
}

/** An artifact of the job (its own or one it carries from an earlier bear) by exact name. */
export function findArtifact(job: JobView | null, name: string): JobArtifact | InheritedArtifact | null {
  if (!job) return null;
  return job.artifacts.find((a) => a.name === name) ?? job.inherited.find((a) => a.name === name) ?? null;
}

/** A cache key that changes whenever the file's content does (a saved edit changes the size or the job's update time). */
export const artifactKey = (job: JobView | null, name: string): string => {
  const a = findArtifact(job, name);
  return a ? `${a.url}|${a.bytes}|${job?.updatedAt ?? ""}` : "";
};
