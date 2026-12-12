// REST helpers. Pure functions over an injectable fetch so they can be tested without a browser.
import type { ApiError, BearSummary, StudioLayout } from "./../contracts";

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
