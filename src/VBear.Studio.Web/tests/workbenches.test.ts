import { test } from "node:test";
import assert from "node:assert/strict";
import {
  PLATFORMS, approveGate, artifactKey, copyDirty, copyProblem, draftBody, draftDirty, draftProblem, findArtifact,
  formOfDraft, fromLocalInput, hashtagsFromText, hashtagsToText, parseBrief, parseCarousel, parseCopy, parseCoverInfo, coverCaption, parseDraft,
  platformLabel, scriptFor, toLocalInput, togglePlatform,
} from "../src/workbenches/data.ts";
import { hasWorkbench, workbenchTitle } from "../src/workbenches/registry.ts";
import { approveJob, loadArtifactJson, saveArtifact, type FetchLike } from "../src/studio/api.ts";
import { deskTest, stateLabelFor } from "../src/studio/placement.ts";
import type { JobView, StudioLayout } from "../src/contracts.ts";

const TW = 480;
const job = (o: Partial<JobView> = {}): JobView => ({
  id: "j1", bearId: "publish-bear", originalName: "clip.mp4", status: "awaitingApproval",
  createdAt: "2026-12-12T00:00:00Z", updatedAt: "2026-12-12T00:00:00Z", error: null,
  artifacts: [{ name: "publish-draft.json", contentType: "application/json", bytes: 100, url: "/api/jobs/j1/artifacts/publish-draft.json" }],
  stage: "publish", history: [],
  inherited: [{ fromBearId: "design-bear", name: "design-copy.json", contentType: "application/json", bytes: 50, url: "/api/jobs/j1/inherited/design-copy.json" }],
  approval: null, contentHash: "abc", log: [], ...o,
});
const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

test("parsers accept the files the bears write and refuse anything that does not look right", () => {
  assert.deepEqual(parseCarousel({ simulated: true, cards: [{ title: "a", body: "b" }], note: "n" }), { simulated: true, cards: [{ title: "a", body: "b" }], note: "n" });
  assert.equal(parseCarousel({ cards: [{ title: 1, body: "b" }] }), null);
  assert.equal(parseCarousel(null), null);
  assert.deepEqual(parseCopy({ caption: "hi", hashtags: ["#a"] }), { simulated: false, caption: "hi", hashtags: ["#a"] });
  assert.equal(parseCopy({ caption: "hi", hashtags: [1] }), null);
  assert.equal(parseDraft({ platforms: ["instagram"], suggestedAtUtc: "not a time", copySummary: "x" }), null);
  assert.equal(parseDraft({ platforms: ["instagram"], suggestedAtUtc: "2026-12-13T01:00:00Z", copySummary: "x" })!.platforms[0], "instagram");
  assert.equal(parseBrief({ platforms: [], rules: [{ keyword: "k" }], scripts: [] }), null);
  const brief = parseBrief({ platforms: ["instagram"], rules: [{ keyword: "價格", scriptId: "s1" }], scripts: [{ id: "s1", title: "T", steps: ["a"] }] })!;
  assert.equal(scriptFor(brief, "s1")!.title, "T");
  assert.equal(scriptFor(brief, "zzz"), null, "a missing script is null, never invented");
});

test("hashtags: split, one leading #, no duplicates; dirty and problem checks", () => {
  assert.deepEqual(hashtagsFromText("a, #b  ##c\n a、d"), ["#a", "#b", "#c", "#d"]);
  assert.equal(hashtagsToText(["#a", "#b"]), "#a #b");
  const saved = { simulated: true, caption: "hello", hashtags: ["#a"] };
  assert.equal(copyDirty(saved, "hello ", "a"), false, "same text, same tags: not dirty");
  assert.equal(copyDirty(saved, "hello!", "#a"), true);
  assert.equal(copyDirty(saved, "hello", "#a #b"), true);
  assert.equal(copyDirty(null, "x", "y"), false);
  assert.match(copyProblem("  ", "")!, /空的/);
  assert.match(copyProblem("x".repeat(2201), "")!, /2200/);
  assert.match(copyProblem("x", Array.from({ length: 31 }, (_, i) => `t${i}`).join(" "))!, /30/);
  assert.equal(copyProblem("ok", "#a"), null);
});

test("togglePlatform keeps the catalogue's order and names are known", () => {
  assert.deepEqual(togglePlatform(["youtube"], "instagram"), ["instagram", "youtube"]);
  assert.deepEqual(togglePlatform(["instagram", "youtube"], "instagram"), ["youtube"]);
  assert.deepEqual(PLATFORMS.map((p) => p.id), ["instagram", "youtube", "tiktok", "threads"]);
  assert.equal(platformLabel("tiktok"), "TikTok");
  assert.equal(platformLabel("zzz"), "zzz");
});

test("local time conversion round-trips for Taiwan and refuses impossible dates", () => {
  assert.equal(toLocalInput("2026-12-13T01:00:00Z", TW), "2026-12-13T09:00");
  assert.equal(fromLocalInput("2026-12-13T09:00", TW), "2026-12-13T01:00:00.000Z");
  assert.equal(fromLocalInput("2026-02-30T09:00", TW), null);
  assert.equal(fromLocalInput("nonsense", TW), null);
  assert.equal(toLocalInput("bad", TW), "");
  assert.equal(toLocalInput("2026-12-31T20:30:00Z", TW), "2027-01-01T04:30", "crossing midnight carries into the next year");
});

test("draft form: dirty, problems and request body", () => {
  const saved = { simulated: true, platforms: ["instagram", "youtube"], suggestedAtUtc: "2026-12-13T01:00:00Z", copySummary: "文案" };
  const form = formOfDraft(saved, TW);
  assert.equal(draftDirty(saved, form, TW), false);
  assert.equal(draftDirty(saved, { ...form, platforms: ["instagram"] }, TW), true);
  assert.equal(draftDirty(saved, { ...form, at: "2026-12-13T10:00" }, TW), true);
  const now = Date.parse("2026-12-12T05:00:00Z");
  assert.equal(draftProblem(form, now, TW), null);
  assert.match(draftProblem({ ...form, platforms: [] }, now, TW)!, /平台/);
  assert.match(draftProblem({ ...form, at: "" }, now, TW)!, /排程時間/);
  assert.match(draftProblem({ ...form, at: "2026-12-12T08:00" }, now, TW)!, /之後/);
  assert.match(draftProblem({ ...form, at: "2028-01-01T08:00" }, now, TW)!, /一年/);
  assert.match(draftProblem({ ...form, summary: " " }, now, TW)!, /空的/);
  assert.deepEqual(draftBody(form, TW), { platforms: ["instagram", "youtube"], suggestedAtUtc: "2026-12-13T01:00:00.000Z", copySummary: "文案" });
  assert.equal(draftBody({ ...form, at: "x" }, TW), null);
});

test("the approve button is only on for a job at the lock with a hash and no unsaved edits", () => {
  assert.equal(approveGate(job(), false).enabled, true);
  assert.match(approveGate(job(), false).reason, /不會真的發出去/);
  assert.equal(approveGate(job(), true).enabled, false, "unsaved edits block it");
  assert.equal(approveGate(job({ contentHash: null }), false).enabled, false);
  assert.equal(approveGate(null, false).enabled, false);
  assert.equal(approveGate(job({ status: "running", contentHash: null }), false).enabled, false);
  assert.equal(approveGate(job({ status: "failed", error: "壞了" }), false).reason, "壞了");
  const done = approveGate(job({ status: "waitingReview", approval: { utc: "x", approvedBy: "human", simulated: true, label: "已核准（模擬，未實際發布）" } }), false);
  assert.equal(done.enabled, false);
  assert.doesNotMatch(done.reason, /已發布/);
});

test("after a revoke the approve button is on again and says it is a new approval (已收回，尚未重新核准)", () => {
  const log = [{ kind: "approved", utc: "2026-12-12T05:00:00Z", detail: null }, { kind: "revoked", utc: "2026-12-12T05:01:00Z", detail: "x" }];
  const g = approveGate(job({ log }), false);
  assert.equal(g.enabled, true);
  assert.match(g.reason, /已收回，尚未重新核准/);
  assert.match(g.reason, /新的內容摘要/);
  assert.doesNotMatch(g.reason, /已發布/);
  assert.equal(approveGate(job({ log }), true).enabled, false, "unsaved edits still block it");
  assert.equal(approveGate(job({ log }), false).enabled && approveGate(job({ log: [] }), false).reason !== g.reason, true);
});

test("findArtifact looks at own and inherited files by exact name; the cache key changes with size", () => {
  assert.equal(findArtifact(job(), "publish-draft.json")!.bytes, 100);
  assert.equal(findArtifact(job(), "design-copy.json")!.bytes, 50);
  assert.equal(findArtifact(job(), "../x"), null);
  assert.equal(findArtifact(null, "a"), null);
  const k1 = artifactKey(job(), "publish-draft.json");
  const k2 = artifactKey(job({ artifacts: [{ name: "publish-draft.json", contentType: "application/json", bytes: 120, url: "/api/jobs/j1/artifacts/publish-draft.json" }] }), "publish-draft.json");
  assert.notEqual(k1, k2);
  assert.equal(artifactKey(job(), "nope"), "");
});

test("the four workbench bears are registered, with their titles", () => {
  for (const id of ["editor-bear", "design-bear", "publish-bear", "support-bear"]) assert.equal(hasWorkbench(id), true);
  assert.equal(hasWorkbench("someone-else"), false);
  assert.equal(workbenchTitle("publish-bear"), "發布工作台");
  assert.equal(workbenchTitle("nobody"), null);
});

test("saveArtifact PUTs the body and returns the job; errors are reported, never thrown", async () => {
  let seen: { url: string; init?: RequestInit } | undefined;
  const ok = await saveArtifact("j 1", "publish-draft.json", { a: 1 }, (async (url, init) => ((seen = { url, init }), json(200, job()))) as FetchLike);
  assert.equal(ok.ok, true);
  assert.equal(seen!.url, "/api/jobs/j%201/artifacts/publish-draft.json");
  assert.equal(seen!.init!.method, "PUT");
  assert.deepEqual(JSON.parse(seen!.init!.body as string), { a: 1 });
  const bad = await saveArtifact("j1", "x.json", {}, async () => json(409, { error: "現在不能改。" }));
  assert.equal(bad.ok, false);
  if (!bad.ok) assert.match(bad.message, /現在不能改/);
  const net = await saveArtifact("j1", "x.json", {}, async () => { throw new TypeError("fetch failed"); });
  assert.equal(net.ok, false);
  if (!net.ok) assert.match(net.message, /沒有儲存/);
});

test("loadArtifactJson gives the parsed file or null", async () => {
  assert.deepEqual(await loadArtifactJson("/x", async () => json(200, { a: 1 })), { a: 1 });
  assert.equal(await loadArtifactJson("/x", async () => json(404, {})), null);
  assert.equal(await loadArtifactJson("/x", async () => new Response("nope", { status: 200 })), null);
  assert.equal(await loadArtifactJson("/x", async () => { throw new Error("x"); }), null);
});

test("approveJob sends confirm and the hash, returns the new job, and says 「模擬」 not 「已發布」", async () => {
  let body: unknown;
  const r = await approveJob("j1", "abc", async (_u, init) => ((body = JSON.parse(init!.body as string)), json(200, job({ status: "waitingReview", contentHash: null }))));
  assert.deepEqual(body, { confirm: true, contentHash: "abc" });
  assert.equal(r.ok, true);
  assert.equal(r.job!.status, "waitingReview");
  assert.match(r.message, /模擬/);
  assert.doesNotMatch(r.message, /已發布/);
  const stale = await approveJob("j1", "abc", async () => json(409, { error: "內容在核准後變了。" }));
  assert.equal(stale.ok, false);
  assert.match(stale.message, /內容/);
});

test("a bear walking to a desk says 「回座位」; walking to the coffee machine keeps 「前往休息點」", () => {
  const layout = {
    schemaVersion: 1, columns: 24, rows: 14, revision: 1, waypoints: [],
    objects: [
      { id: "ws-editor-bear", name: "x", kind: "workstation", behavior: "none", assetId: "desk", gridX: 0, gridY: 0, widthCells: 2, heightCells: 2, zIndex: 0, assignedBotId: "editor-bear" },
      { id: "coffee-1", name: "c", kind: "interactiveAnchor", behavior: "coffee", assetId: "c", gridX: 5, gridY: 5, widthCells: 2, heightCells: 2, zIndex: 0, assignedBotId: null },
    ],
  } as unknown as StudioLayout;
  const isDesk = deskTest(layout);
  assert.equal(stateLabelFor({ state: "walkingToAnchor", anchorId: "ws-editor-bear" }, isDesk), "回座位");
  assert.equal(stateLabelFor({ state: "walkingToAnchor", anchorId: "coffee-1" }, isDesk), "前往休息點");
  assert.equal(stateLabelFor({ state: "walkingToAnchor", anchorId: null }, isDesk), "前往休息點");
  assert.equal(stateLabelFor({ state: "working", anchorId: null }, isDesk), "工作中");
  assert.equal(stateLabelFor({ state: "walkingHandoff", anchorId: "ws-editor-bear" }, isDesk), "交接中");
});

test("design-cover.json: only a recorded ffmpeg frame may be called the video's picture", () => {
  const real = parseCoverInfo({ frameSource: "ffmpeg", ffmpegVersion: "ffmpeg version 8.1.2", atSeconds: 1 });
  assert.deepEqual(real, { frameSource: "ffmpeg", ffmpegVersion: "ffmpeg version 8.1.2", atSeconds: 1, reason: null });
  const said = coverCaption(real);
  assert.equal(said.tone, "real");
  assert.match(said.text, /真實畫面/);
  assert.doesNotMatch(said.text, /不是影片的畫面/);
  assert.equal(said.detail, "ffmpeg version 8.1.2");
  assert.match(said.alt, /第 1 秒/);

  const holder = coverCaption(parseCoverInfo({ frameSource: "placeholder", reason: "找不到 ffmpeg" }));
  assert.equal(holder.tone, "placeholder");
  assert.match(holder.text, /不是影片的畫面/);
  assert.equal(holder.detail, "找不到 ffmpeg");
  assert.equal(coverCaption(parseCoverInfo({ frameSource: "placeholder" })).detail, "沒有記錄原因");

  const unknown = coverCaption(null);
  assert.equal(unknown.tone, "unknown");
  assert.doesNotMatch(unknown.text, /真實畫面/);
  assert.equal(unknown.label, "來源未知");
});

test("design-cover.json that does not look right is unreadable, not a guess", () => {
  assert.equal(parseCoverInfo(null), null);
  assert.equal(parseCoverInfo([]), null);
  assert.equal(parseCoverInfo({}), null);
  assert.equal(parseCoverInfo({ frameSource: "camera" }), null);
  assert.deepEqual(parseCoverInfo({ frameSource: "ffmpeg", atSeconds: "1", ffmpegVersion: 3, reason: "  " }),
    { frameSource: "ffmpeg", ffmpegVersion: null, atSeconds: null, reason: null });
  assert.equal(coverCaption(parseCoverInfo({ frameSource: "ffmpeg", atSeconds: 0.5 })).alt, "封面（影片第 0.5 秒的畫面）");
});
