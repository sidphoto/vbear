// REST helpers. Pure functions over an injectable fetch so they can be tested without a browser.
import type { AnchorBehavior, ApiError, BearSummary, EditkinState, HudMetric, HudSnapshot, StudioLayout } from "./../contracts";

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
  if (m.value && m.source) return { value: m.value, note: `來源：${m.source}`, known: true };
  return { value: "未知", note: "尚無資料來源", known: false };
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
