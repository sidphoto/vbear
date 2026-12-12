// REST helpers. Pure functions over an injectable fetch so they can be tested without a browser.
import type { AnchorBehavior, ApiError, BearSummary, EditkinState, HudMetric, HudSnapshot, JobView, RunnerStatus, SpendSnapshot, StudioLayout } from "./../contracts";

export type FetchLike = (input: string, init?: RequestInit) => Promise<Response>;

export type MoveResult = { ok: true; layout: StudioLayout } | { ok: false; message: string };

/** PUT /api/studio/objects/{id}/position. Never throws: a failure comes back as a zh-TW message. */
export async function moveObject(
  id: string,
  gridX: number,
  gridY: number,
  fetchImpl: FetchLike = (i, o) => fetch(i, o),
): Promise<MoveResult> {
  let res: Response;
  try {
    res = await fetchImpl(`/api/studio/objects/${encodeURIComponent(id)}/position`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ gridX, gridY }),
    });
  } catch {
    return { ok: false, message: "連不上辦公室服務，位置沒有儲存，已退回原位。" };
  }
  if (res.ok) {
    try {
      return { ok: true, layout: (await res.json()) as StudioLayout };
    } catch {
      return { ok: false, message: "伺服器回應看不懂，位置可能沒有儲存，已退回原位。" };
    }
  }
  let message = `位置沒有儲存（HTTP ${res.status}），已退回原位。`;
  try {
    const body = (await res.json()) as Partial<ApiError>;
    if (typeof body.error === "string" && body.error) message = `${body.error}已退回原位。`;
  } catch {
    /* keep the generic message */
  }
  return { ok: false, message };
}

export async function loadStudio(
  fetchImpl: FetchLike = (i, o) => fetch(i, o),
): Promise<{ bears: BearSummary[]; layout: StudioLayout }> {
  const [b, l] = await Promise.all([fetchImpl("/api/studio/bears"), fetchImpl("/api/studio/layout")]);
  if (!b.ok || !l.ok) throw new Error(`HTTP ${b.status}/${l.status}`);
  return { bears: (await b.json()) as BearSummary[], layout: (await l.json()) as StudioLayout };
}

export const MAX_UPLOAD_BYTES = 10 * 1024 * 1024;

export interface UploadRequest {
  file: Blob & { name?: string };
  name: string;
  behavior: AnchorBehavior;
  widthCells: number;
  heightCells: number;
}

export type UploadResult = { ok: true; layout: StudioLayout } | { ok: false; message: string };

/** Quick checks before sending, so an obvious mistake is told at once. The server checks again and has the last word. */
export function checkUploadFile(file: { name?: string; size: number }): string | null {
  const name = (file.name ?? "").toLowerCase();
  if (!name.endsWith(".png") && !name.endsWith(".webp")) return "只收 PNG 或 WebP 圖片（SVG 不接受）。";
  if (file.size > MAX_UPLOAD_BYTES) return "檔案超過 10 MB。";
  if (file.size === 0) return "檔案是空的。";
  return null;
}

/** POST /api/studio/custom-objects. Never throws: a failure comes back as a zh-TW message. */
export async function uploadCustomObject(
  req: UploadRequest,
  fetchImpl: FetchLike = (i, o) => fetch(i, o),
): Promise<UploadResult> {
  const problem = checkUploadFile({ name: req.file.name, size: req.file.size });
  if (problem) return { ok: false, message: problem };

  const form = new FormData();
  form.append("file", req.file, req.file.name ?? "upload");
  form.append("name", req.name);
  form.append("behavior", req.behavior);
  form.append("widthCells", String(req.widthCells));
  form.append("heightCells", String(req.heightCells));

  let res: Response;
  try {
    res = await fetchImpl("/api/studio/custom-objects", { method: "POST", body: form });
  } catch {
    return { ok: false, message: "連不上辦公室服務，圖片沒有上傳。" };
  }
  if (res.ok) {
    try {
      return { ok: true, layout: (await res.json()) as StudioLayout };
    } catch {
      return { ok: false, message: "伺服器回應看不懂，圖片可能已上傳，請重新整理看看。" };
    }
  }
  let message = `上傳失敗（HTTP ${res.status}）。`;
  try {
    const body = (await res.json()) as Partial<ApiError>;
    if (typeof body.error === "string" && body.error) message = body.error;
  } catch {
    /* keep the generic message */
  }
  return { ok: false, message };
}

/** The three HUD cells. A failed read gives all three as unknown with a note, never invented numbers. */
export async function loadHud(
  fetchImpl: FetchLike = (i, o) => fetch(i, o),
): Promise<{ metrics: HudMetric[]; failed: boolean }> {
  try {
    const res = await fetchImpl("/api/studio/hud");
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const body = (await res.json()) as HudSnapshot;
    if (!Array.isArray(body.metrics)) throw new Error("bad body");
    return { metrics: body.metrics, failed: false };
  } catch {
    return { metrics: FALLBACK_HUD, failed: true };
  }
}

const FALLBACK_HUD: HudMetric[] = [
  { id: "spendToday", label: "今日花費", value: null, source: null, asOf: null },
  { id: "modelQuota", label: "模型配額", value: null, source: null, asOf: null },
  { id: "kpi", label: "KPI", value: null, source: null, asOf: null },
];

/** What a HUD cell shows: the value only when it has a source; otherwise 「未知」. */
export function hudCellText(m: HudMetric): { value: string; note: string; known: boolean } {
  if (m.value && m.source) return { value: m.value, note: m.note ? `來源：${m.source}・${m.note}` : `來源：${m.source}`, known: true };
  return { value: "未知", note: m.note || "尚無資料來源", known: false };
}

const EDITKIN_STATUSES = ["ready", "outdated", "notInstalled", "unknown"];

/** GET /api/integrations/editkin. Never throws: anything that cannot be read becomes `unknown` with a reason. */
export async function loadEditkin(
  fetchImpl: FetchLike = (i, o) => fetch(i, o),
  refresh = false,
): Promise<EditkinState> {
  const unknown = (reason: string): EditkinState => ({
    status: "unknown",
    version: null,
    missingTools: [],
    toolCount: null,
    reason,
    checkedAt: new Date().toISOString(),
  });
  try {
    const res = await fetchImpl(`/api/integrations/editkin${refresh ? "?refresh=1" : ""}`);
    if (!res.ok) return unknown("讀不到剪輯軟體的狀態。");
    const body = (await res.json()) as Partial<EditkinState>;
    if (typeof body.status !== "string" || !EDITKIN_STATUSES.includes(body.status)) return unknown("剪輯軟體狀態的回應看不懂。");
    return {
      status: body.status as EditkinState["status"],
      version: body.version ?? null,
      missingTools: Array.isArray(body.missingTools) ? body.missingTools : [],
      toolCount: body.toolCount ?? null,
      reason: typeof body.reason === "string" ? body.reason : "",
      checkedAt: typeof body.checkedAt === "string" ? body.checkedAt : new Date().toISOString(),
    };
  } catch {
    return unknown("連不上辦公室服務，不知道剪輯軟體的狀態。");
  }
}

export type LampTone = "ok" | "warn" | "off" | "unknown";

/** What the lamp on the editor's desk shows. Unknown is 「未知」, not red and not green. */
export function editkinLampText(s: EditkinState): { label: string; tone: LampTone; detail: string } {
  switch (s.status) {
    case "ready":
      return { label: "就緒", tone: "ok", detail: s.version ? `Editkin ${s.version}` : "Editkin" };
    case "outdated":
      return { label: "版本過舊", tone: "warn", detail: s.missingTools.length ? `缺少：${s.missingTools.join("、")}` : s.reason };
    case "notInstalled":
      return { label: "未安裝", tone: "off", detail: s.reason || "這台電腦沒有 Editkin" };
    default:
      return { label: "未知", tone: "unknown", detail: s.reason || "尚未能確認" };
  }
}

// ---- Which runners are in use ----

const RUNNER_MODES = ["fake", "dryrun", "real"];

/** GET /api/runners. Returns null when it cannot be read: the badge then says 「未知」, never 「停用」. */
export async function loadRunners(fetchImpl: FetchLike = (i, o) => fetch(i, o)): Promise<RunnerStatus | null> {
  try {
    const res = await fetchImpl("/api/runners");
    if (!res.ok) return null;
    const body = (await res.json()) as Partial<RunnerStatus>;
    if (typeof body.mode !== "string" || !RUNNER_MODES.includes(body.mode) || typeof body.label !== "string") return null;
    return {
      mode: body.mode as RunnerStatus["mode"],
      label: body.label,
      realEnabled: body.realEnabled === true,
      bears: Array.isArray(body.bears) ? body.bears : [],
      problem: typeof body.problem === "string" ? body.problem : null,
    };
  } catch {
    return null;
  }
}

/** The badge in the top bar. Fake = real runner off (grey); dry-run = plan only (yellow); real = on (green only if some bear can run). */
export function runnerBadgeText(s: RunnerStatus | null): { label: string; tone: LampTone; detail: string } {
  if (!s) return { label: "真實執行器：未知", tone: "unknown", detail: "讀不到執行器狀態，不能當作停用。" };
  const lines = s.bears.map((b) => `${b.bearId}：${b.note}`).join("\n");
  const detail = [s.problem, lines].filter(Boolean).join("\n");
  const tone: LampTone = s.mode === "fake" ? "off" : s.mode === "dryrun" ? "warn" : s.label.endsWith("啟用") ? "ok" : "warn";
  return { label: s.label, tone: s.problem && s.mode === "fake" ? "warn" : tone, detail };
}

// ---- Feeding a video to a bear ----

/** Advisory only: the server's own limit (Studio:Jobs:MaxUploadBytes) has the last word. */
export const MAX_VIDEO_BYTES = 2 * 1024 * 1024 * 1024;

/** Quick checks before sending a video. The server also looks at the file's first bytes. */
export function checkVideoFile(file: { name?: string; size: number }): string | null {
  const name = (file.name ?? "").toLowerCase();
  if (!name.endsWith(".mp4") && !name.endsWith(".mov")) return "剪輯熊只收 .mp4 和 .mov 影片。";
  if (file.size === 0) return "檔案是空的。";
  if (file.size > MAX_VIDEO_BYTES) return "影片超過 2 GB。";
  return null;
}

async function errorMessage(res: Response, fallback: string): Promise<string> {
  try {
    const body = (await res.json()) as Partial<ApiError>;
    if (typeof body.error === "string" && body.error) return body.error;
  } catch {
    /* keep the generic message */
  }
  return fallback;
}

export type FeedResult = { ok: true; job: JobView } | { ok: false; message: string };

/**
 * POST /api/jobs: the file itself is the request body, so the browser streams it from disk and the server streams it
 * to disk; neither holds the whole video in memory. Never throws: a failure comes back as a zh-TW message.
 */
export async function feedBear(
  bearId: string,
  file: Blob & { name?: string },
  fetchImpl: FetchLike = (i, o) => fetch(i, o),
): Promise<FeedResult> {
  const problem = checkVideoFile({ name: file.name, size: file.size });
  if (problem) return { ok: false, message: problem };
  let res: Response;
  try {
    res = await fetchImpl(`/api/jobs?bear=${encodeURIComponent(bearId)}&name=${encodeURIComponent(file.name ?? "")}`, {
      method: "POST",
      headers: { "Content-Type": "application/octet-stream" },
      body: file,
    });
  } catch {
    return { ok: false, message: "連不上辦公室服務，影片沒有送出。" };
  }
  if (res.ok) {
    try {
      return { ok: true, job: (await res.json()) as JobView };
    } catch {
      return { ok: false, message: "伺服器回應看不懂，影片可能已送出，請看工作台。" };
    }
  }
  return { ok: false, message: await errorMessage(res, `影片沒有送出（HTTP ${res.status}）。`) };
}

/** GET /api/jobs?bear=… Null when it cannot be read (the caller keeps what it has). */
export async function loadJobs(
  bearId?: string,
  fetchImpl: FetchLike = (i, o) => fetch(i, o),
): Promise<JobView[] | null> {
  try {
    const res = await fetchImpl(bearId ? `/api/jobs?bear=${encodeURIComponent(bearId)}` : "/api/jobs");
    if (!res.ok) return null;
    const body = (await res.json()) as unknown;
    return Array.isArray(body) ? (body as JobView[]) : null;
  } catch {
    return null;
  }
}

/** POST /api/jobs/{id}/deliver: hand a reviewed job to the next bear. 202 = accepted; the server's own sentence on any refusal. */
export async function deliverJob(
  id: string,
  toBearId: string,
  fetchImpl: FetchLike = (i, o) => fetch(i, o),
): Promise<{ ok: boolean; message: string }> {
  try {
    const res = await fetchImpl(`/api/jobs/${encodeURIComponent(id)}/deliver`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ toBearId }),
    });
    if (res.ok) return { ok: true, message: "已交出去，對方收到後才會開始。" };
    return { ok: false, message: await errorMessage(res, `交付失敗（HTTP ${res.status}）。`) };
  } catch {
    return { ok: false, message: "連不上辦公室服務，沒有交付。" };
  }
}

async function postJobAction(
  id: string,
  action: "retry" | "cancel",
  okMessage: string,
  fallback: string,
  fetchImpl: FetchLike,
): Promise<{ ok: boolean; message: string; job?: JobView }> {
  try {
    const res = await fetchImpl(`/api/jobs/${encodeURIComponent(id)}/${action}`, { method: "POST" });
    if (res.ok) {
      let job: JobView | undefined;
      try {
        job = (await res.json()) as JobView;
      } catch {
        job = undefined; // the same news arrives over SignalR
      }
      return { ok: true, message: okMessage, job };
    }
    return { ok: false, message: await errorMessage(res, `${fallback}（HTTP ${res.status}）。`) };
  } catch {
    return { ok: false, message: "連不上辦公室服務，沒有動作。" };
  }
}

/** POST /api/jobs/{id}/retry (重跑): a blocked job goes through the spend stop and approval lock again. 202 = queued again. */
export const retryJob = (id: string, fetchImpl: FetchLike = (i, o) => fetch(i, o)) =>
  postJobAction(id, "retry", "已重跑，會重新檢查花費停損；上限沒調高或成本沒降，還是會被擋下。", "重跑失敗", fetchImpl);

/** POST /api/jobs/{id}/cancel (解除): a blocked job is given up for good; its history stays. */
export const cancelJob = (id: string, fetchImpl: FetchLike = (i, o) => fetch(i, o)) =>
  postJobAction(id, "cancel", "已解除，這個工作不會再執行，歷史還留著。", "解除失敗", fetchImpl);

/** POST /api/jobs/{id}/revoke (收回核准): an approved publish job that was not handed on goes back to the lock. Body: confirm. */
export async function revokeJob(
  id: string,
  fetchImpl: FetchLike = (i, o) => fetch(i, o),
): Promise<{ ok: boolean; message: string; job?: JobView }> {
  try {
    const res = await fetchImpl(`/api/jobs/${encodeURIComponent(id)}/revoke`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ confirm: true }),
    });
    if (res.ok) {
      let job: JobView | undefined;
      try {
        job = (await res.json()) as JobView;
      } catch {
        job = undefined; // the same news arrives over SignalR
      }
      return { ok: true, message: "已收回核准。這個工作回到核准關卡，要重新核准才能交給客服熊。", job };
    }
    return { ok: false, message: await errorMessage(res, `收回失敗（HTTP ${res.status}）。`) };
  } catch {
    return { ok: false, message: "連不上辦公室服務，沒有收回。" };
  }
}

/**
 * POST /api/jobs/{id}/approve: opens the approval lock for exactly the content the person saw (`contentHash`).
 * The server refuses (409) when the content changed since. Approving is a simulation: nothing is published.
 */
export async function approveJob(
  id: string,
  contentHash: string,
  fetchImpl: FetchLike = (i, o) => fetch(i, o),
): Promise<{ ok: boolean; message: string; job?: JobView }> {
  try {
    const res = await fetchImpl(`/api/jobs/${encodeURIComponent(id)}/approve`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ confirm: true, contentHash }),
    });
    if (res.ok) {
      // The answer is the job in its new state; a window that cannot read it still hears the same thing over SignalR.
      let job: JobView | undefined;
      try {
        job = (await res.json()) as JobView;
      } catch {
        job = undefined;
      }
      return { ok: true, message: "已核准（模擬，未實際發布）。", job };
    }
    return { ok: false, message: await errorMessage(res, `核准失敗（HTTP ${res.status}）。`) };
  } catch {
    return { ok: false, message: "連不上辦公室服務，沒有核准。" };
  }
}

/** GET /api/guard/spend. Null when it cannot be read; the HUD then keeps 「未知」. */
export async function loadSpend(fetchImpl: FetchLike = (i, o) => fetch(i, o)): Promise<SpendSnapshot | null> {
  try {
    const res = await fetchImpl("/api/guard/spend");
    if (!res.ok) return null;
    const body = (await res.json()) as Partial<SpendSnapshot> | null;
    return body && typeof body.date === "string" && typeof body.status === "string" ? (body as SpendSnapshot) : null;
  } catch {
    return null;
  }
}

/** GET one artifact file as JSON (a same-origin URL the server listed). Null when it cannot be read; the caller says 「讀不到」. */
export async function loadArtifactJson(url: string, fetchImpl: FetchLike = (i, o) => fetch(i, o)): Promise<unknown | null> {
  try {
    const res = await fetchImpl(url, { cache: "no-store" });
    if (!res.ok) return null;
    return (await res.json()) as unknown;
  } catch {
    return null;
  }
}

export type SaveResult = { ok: true; job: JobView } | { ok: false; message: string };

/**
 * PUT /api/jobs/{id}/artifacts/{name}: save an edited caption or publish draft. The server checks the text again, writes
 * the file and answers with the job, whose content hash has changed with the text. Never throws.
 */
export async function saveArtifact(
  id: string,
  name: string,
  body: unknown,
  fetchImpl: FetchLike = (i, o) => fetch(i, o),
): Promise<SaveResult> {
  let res: Response;
  try {
    res = await fetchImpl(`/api/jobs/${encodeURIComponent(id)}/artifacts/${encodeURIComponent(name)}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    });
  } catch {
    return { ok: false, message: "連不上辦公室服務，修改沒有儲存。" };
  }
  if (res.ok) {
    try {
      return { ok: true, job: (await res.json()) as JobView };
    } catch {
      return { ok: false, message: "伺服器回應看不懂，修改可能已儲存，請重新打開工作台。" };
    }
  }
  return { ok: false, message: await errorMessage(res, `修改沒有儲存（HTTP ${res.status}）。`) };
}
