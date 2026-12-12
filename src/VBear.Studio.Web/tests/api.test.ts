import { test } from "node:test";
import assert from "node:assert/strict";
import { editkinLampText, loadEditkin, loadRunners, moveObject, runnerBadgeText, type FetchLike } from "../src/studio/api.ts";

const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

test("a successful move returns the layout the server sent back", async () => {
  let seen: { url: string; init?: RequestInit } | undefined;
  const f: FetchLike = async (url, init) => {
    seen = { url, init };
    return json(200, { revision: 7, columns: 24, rows: 14, schemaVersion: 1, objects: [], waypoints: [] });
  };
  const r = await moveObject("coffee-1", 3, 4, f);
  assert.equal(r.ok, true);
  assert.equal(seen!.url, "/api/studio/objects/coffee-1/position");
  assert.equal(seen!.init!.method, "PUT");
  assert.deepEqual(JSON.parse(seen!.init!.body as string), { gridX: 3, gridY: 4 });
  if (r.ok) assert.equal(r.layout.revision, 7);
});

test("the object id is URL-encoded", async () => {
  let url = "";
  await moveObject("a/b c", 0, 0, async (u) => ((url = u), json(404, { error: "找不到物件。" })));
  assert.equal(url, "/api/studio/objects/a%2Fb%20c/position");
});

test("a 400 from the server becomes its zh-TW message plus a note that the object went back", async () => {
  const r = await moveObject("sofa-1", 30, 0, async () => json(400, { error: "物件超出辦公室範圍。", details: [] }));
  assert.equal(r.ok, false);
  if (!r.ok) assert.match(r.message, /物件超出辦公室範圍。.*退回原位/);
});

test("a network failure, a non-JSON error body and a broken success body are all reported, never thrown", async () => {
  const net = await moveObject("x", 1, 1, async () => { throw new TypeError("fetch failed"); });
  assert.equal(net.ok, false);
  const html = await moveObject("x", 1, 1, async () => new Response("<html>oops</html>", { status: 502 }));
  assert.equal(html.ok, false);
  if (!html.ok) assert.match(html.message, /502/);
  const broken = await moveObject("x", 1, 1, async () => new Response("not json", { status: 200 }));
  assert.equal(broken.ok, false);
});

// ---- P1-d: upload and HUD ----
import { MAX_UPLOAD_BYTES, checkUploadFile, hudCellText, loadHud, uploadCustomObject } from "../src/studio/api.ts";

const png = (name = "coffee.png", size = 20) => Object.assign(new Blob([new Uint8Array(size)]), { name });
const request = (file: Blob & { name?: string }) => ({ file, name: "咖啡機", behavior: "coffee" as const, widthCells: 2, heightCells: 2 });

test("checkUploadFile accepts png and webp, refuses svg, other extensions, empty and oversized files", () => {
  assert.equal(checkUploadFile({ name: "a.PNG", size: 10 }), null);
  assert.equal(checkUploadFile({ name: "a.webp", size: 10 }), null);
  assert.match(checkUploadFile({ name: "a.svg", size: 10 })!, /SVG/);
  assert.match(checkUploadFile({ name: "a.gif", size: 10 })!, /PNG/);
  assert.match(checkUploadFile({ name: "a.png", size: MAX_UPLOAD_BYTES + 1 })!, /10 MB/);
  assert.equal(checkUploadFile({ name: "a.png", size: MAX_UPLOAD_BYTES }), null);
  assert.match(checkUploadFile({ name: "a.png", size: 0 })!, /空/);
});

test("a rejected file never reaches the network", async () => {
  let called = false;
  const r = await uploadCustomObject(request(png("evil.svg")), async () => ((called = true), json(201, {})));
  assert.equal(r.ok, false);
  assert.equal(called, false);
});

test("a successful upload posts multipart fields and returns the new layout", async () => {
  let seen: { url: string; init?: RequestInit } | undefined;
  const r = await uploadCustomObject(request(png()), async (url, init) => {
    seen = { url, init };
    return json(201, { revision: 9, columns: 24, rows: 14, schemaVersion: 1, objects: [], waypoints: [] });
  });
  assert.equal(r.ok, true);
  assert.equal(seen!.url, "/api/studio/custom-objects");
  assert.equal(seen!.init!.method, "POST");
  const form = seen!.init!.body as FormData;
  assert.equal(form.get("name"), "咖啡機");
  assert.equal(form.get("behavior"), "coffee");
  assert.equal(form.get("widthCells"), "2");
  assert.ok(form.get("file") instanceof Blob);
});

test("server errors come back as their zh-TW message; a dead server gives a plain message", async () => {
  const bad = await uploadCustomObject(request(png()), async () => json(400, { error: "圖片內容不是 PNG 或 WebP。" }));
  assert.deepEqual(bad, { ok: false, message: "圖片內容不是 PNG 或 WebP。" });
  const noBody = await uploadCustomObject(request(png()), async () => new Response("oops", { status: 502 }));
  assert.equal(noBody.ok, false);
  if (!noBody.ok) assert.match(noBody.message, /502/);
  const down = await uploadCustomObject(request(png()), async () => { throw new TypeError("fetch failed"); });
  assert.equal(down.ok, false);
  if (!down.ok) assert.match(down.message, /連不上/);
});

test("HUD: a failed read gives three unknown cells; a value without a source still shows 未知", async () => {
  const failed = await loadHud(async () => { throw new Error("down"); });
  assert.equal(failed.failed, true);
  assert.equal(failed.metrics.length, 3);
  assert.ok(failed.metrics.every((m) => !hudCellText(m).known));
  const http = await loadHud(async () => json(500, {}));
  assert.equal(http.failed, true);
  const ok = await loadHud(async () => json(200, { metrics: [{ id: "kpi", label: "KPI", value: "3/5", source: "ledger", asOf: null }] }));
  assert.equal(ok.failed, false);
  assert.deepEqual(hudCellText(ok.metrics[0]), { value: "3/5", note: "來源：ledger", known: true });
  assert.equal(hudCellText({ id: "x", label: "x", value: "9", source: null, asOf: null }).value, "未知");
  // a note rides along: next to the source when known, as the reason when not
  assert.deepEqual(
    hudCellText({ id: "spendToday", label: "今日花費", value: "NT$0", source: "本機帳本", asOf: null, note: "上限未設定" }),
    { value: "NT$0", note: "來源：本機帳本・上限未設定", known: true },
  );
  assert.deepEqual(
    hudCellText({ id: "spendToday", label: "今日花費", value: null, source: null, asOf: null, note: "帳本讀不到或曾損毀，今天的累計未知" }),
    { value: "未知", note: "帳本讀不到或曾損毀，今天的累計未知", known: false },
  );
});

const editkinBody = (over: object = {}) => ({
  status: "ready", version: "0.30.0", missingTools: [], toolCount: 11, reason: "ok", checkedAt: "2026-12-12T00:00:00Z", ...over,
});

test("editkin: the four server answers each map to their own lamp", async () => {
  const cases: [string, object, string, string][] = [
    ["ready", {}, "就緒", "ok"],
    ["outdated", { missingTools: ["render", "seal"] }, "版本過舊", "warn"],
    ["notInstalled", { version: null }, "未安裝", "off"],
    ["unknown", { version: null, reason: "尚未產生 Agent 啟動資料。" }, "未知", "unknown"],
  ];
  for (const [status, over, label, tone] of cases) {
    const s = await loadEditkin(async () => json(200, editkinBody({ status, ...over })));
    const lamp = editkinLampText(s);
    assert.equal(lamp.label, label, status);
    assert.equal(lamp.tone, tone, status);
  }
});

test("editkin: an outdated lamp names the missing tools", async () => {
  const s = await loadEditkin(async () => json(200, editkinBody({ status: "outdated", missingTools: ["render", "seal"] })));
  assert.match(editkinLampText(s).detail, /render、seal/);
});

test("editkin: a failed read, a bad status and a network error are all 「未知」, never green", async () => {
  const bad: FetchLike[] = [
    async () => json(500, { error: "x" }),
    async () => json(200, { status: "fine" }),
    async () => new Response("not json", { status: 200 }),
    async () => { throw new TypeError("offline"); },
  ];
  for (const f of bad) {
    const s = await loadEditkin(f);
    assert.equal(s.status, "unknown");
    assert.equal(editkinLampText(s).label, "未知");
  }
});

test("editkin: refresh adds the query", async () => {
  let url = "";
  await loadEditkin(async (u) => ((url = u), json(200, editkinBody())), true);
  assert.equal(url, "/api/integrations/editkin?refresh=1");
});

// ---- P4-d: which runners are in use ----

const runnerBody = (over: Record<string, unknown> = {}) => ({
  mode: "fake",
  label: "真實執行器：停用",
  realEnabled: false,
  bears: [{ bearId: "editor-bear", kind: "fake", note: "假執行器，不花錢。" }],
  problem: null,
  ...over,
});

test("runners: the default shows 「真實執行器：停用」 in the grey tone", async () => {
  const s = await loadRunners(async () => json(200, runnerBody()));
  const badge = runnerBadgeText(s);
  assert.equal(badge.label, "真實執行器：停用");
  assert.equal(badge.tone, "off");
  assert.match(badge.detail, /editor-bear：假執行器/);
});

test("runners: dry-run is yellow and says it only makes a plan", async () => {
  const s = await loadRunners(async () => json(200, runnerBody({ mode: "dryrun", label: "真實執行器：dry-run（只產生計畫，不呼叫外部）" })));
  const badge = runnerBadgeText(s);
  assert.equal(badge.tone, "warn");
  assert.match(badge.label, /dry-run/);
});

test("runners: real mode is green only when some bear can run, yellow when everything refuses", async () => {
  const on = runnerBadgeText(await loadRunners(async () => json(200, runnerBody({ mode: "real", label: "真實執行器：啟用", realEnabled: true }))));
  assert.equal(on.tone, "ok");
  const refusing = runnerBadgeText(
    await loadRunners(async () => json(200, runnerBody({ mode: "real", label: "真實執行器：已設為真實，但目前全部拒絕執行", realEnabled: true }))),
  );
  assert.equal(refusing.tone, "warn");
});

test("runners: a setting problem is shown in the detail and keeps the badge from looking calm", async () => {
  const s = await loadRunners(async () => json(200, runnerBody({ problem: "Studio:Runners:Mode 的值看不懂，已改用假執行器（fake）。" })));
  const badge = runnerBadgeText(s);
  assert.equal(badge.tone, "warn");
  assert.match(badge.detail, /看不懂/);
});

test("runners: a failed read, a bad body and a network error are 「未知」, never 「停用」", async () => {
  const bad: FetchLike[] = [
    async () => json(500, { error: "x" }),
    async () => json(200, { mode: "turbo", label: "x" }),
    async () => new Response("not json", { status: 200 }),
    async () => { throw new TypeError("offline"); },
  ];
  for (const f of bad) {
    const badge = runnerBadgeText(await loadRunners(f));
    assert.equal(badge.label, "真實執行器：未知");
    assert.equal(badge.tone, "unknown");
  }
});
