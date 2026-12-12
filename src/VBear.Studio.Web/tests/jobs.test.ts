import { test } from "node:test";
import assert from "node:assert/strict";
import type { EditkinState, JobView } from "../src/contracts.ts";
import { applyJob, applyJobsSnapshot, dragHasFiles, editkinButton, jobStatusText, latestJob, previewOf } from "../src/studio/jobs.ts";
import { checkVideoFile, deliverJob, feedBear, loadJobs, MAX_VIDEO_BYTES, type FetchLike } from "../src/studio/api.ts";

const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const job = (over: Partial<JobView> = {}): JobView => ({
  id: "job-000000000001",
  bearId: "editor-bear",
  originalName: "clip.mp4",
  status: "queued",
  createdAt: "2026-12-12T04:00:00.000Z",
  updatedAt: "2026-12-12T04:00:00.000Z",
  error: null,
  artifacts: [],
  ...over,
});

test("applyJob adds, replaces by id, sorts newest first and ignores an older copy", () => {
  const a = job({ id: "job-00000000000a", createdAt: "2026-12-12T04:00:00.000Z" });
  const b = job({ id: "job-00000000000b", createdAt: "2026-12-12T05:00:00.000Z" });
  let list = applyJob(applyJob([], a), b);
  assert.deepEqual(list.map((j) => j.id), [b.id, a.id]);
  const done = { ...a, status: "waitingReview" as const, updatedAt: "2026-12-12T04:05:00.000Z" };
  list = applyJob(list, done);
  assert.equal(list.find((j) => j.id === a.id)!.status, "waitingReview");
  const stale = { ...a, status: "running" as const, updatedAt: "2026-12-12T04:01:00.000Z" };
  assert.equal(applyJob(list, stale), list);
});

test("applyJob keeps at most 20 jobs", () => {
  let list: JobView[] = [];
  for (let i = 0; i < 25; i++) {
    list = applyJob(list, job({ id: `job-${i.toString(16).padStart(12, "0")}`, createdAt: new Date(Date.UTC(2026, 11, 12, 0, i)).toISOString() }));
  }
  assert.equal(list.length, 20);
  assert.equal(list[0]!.id, "job-000000000018");
});

test("applyJobsSnapshot never moves a newer local job backwards", () => {
  const local = job({ status: "waitingReview", updatedAt: "2026-12-12T04:09:00.000Z" });
  const merged = applyJobsSnapshot([local], [job({ status: "running", updatedAt: "2026-12-12T04:02:00.000Z" })]);
  assert.equal(merged[0]!.status, "waitingReview");
});

test("jobStatusText covers every status and treats an unknown one as bad", () => {
  assert.equal(jobStatusText("queued").label, "排隊中");
  assert.equal(jobStatusText("running").label, "剪輯中");
  assert.equal(jobStatusText("waitingReview").tone, "attention");
  assert.equal(jobStatusText("delivered").tone, "ok");
  assert.equal(jobStatusText("failed").tone, "bad");
  assert.equal(jobStatusText("nonsense" as never).label, "未知");
});

test("latestJob picks the newest job of that bear only", () => {
  const mine = job({ id: "job-00000000000a" });
  const other = job({ id: "job-00000000000b", bearId: "other-bear", createdAt: "2026-12-12T09:00:00.000Z" });
  assert.equal(latestJob([other, mine], "editor-bear")!.id, mine.id);
  assert.equal(latestJob([], "editor-bear"), null);
});

test("previewOf only offers a video once the job is waiting for review or delivered", () => {
  const art = [{ name: "preview.mp4", contentType: "video/mp4", bytes: 10, url: "/api/jobs/job-000000000001/artifacts/preview.mp4" }];
  assert.equal(previewOf(job({ status: "running", artifacts: art })), null);
  assert.equal(previewOf(job({ status: "failed", artifacts: art })), null);
  assert.equal(previewOf(job({ status: "waitingReview", artifacts: art }))!.url, art[0]!.url);
  assert.equal(previewOf(job({ status: "delivered", artifacts: art }))!.name, "preview.mp4");
  assert.equal(previewOf(job({ status: "waitingReview", artifacts: [{ ...art[0]!, contentType: "image/png" }] })), null);
  assert.equal(previewOf(null), null);
});

const state = (over: Partial<EditkinState>): EditkinState => ({ status: "unknown", version: null, missingTools: [], reason: null, ...over }) as EditkinState;

test("the Editkin button is on only when Editkin is ready, and every other state gives a reason", () => {
  assert.equal(editkinButton(state({ status: "ready" })).disabled, false);
  const none = editkinButton(null);
  assert.equal(none.disabled, true);
  assert.ok(none.reason);
  assert.match(editkinButton(state({ status: "notInstalled" })).reason, /沒有安裝/);
  const old = editkinButton(state({ status: "outdated", missingTools: ["a", "b"] }));
  assert.equal(old.disabled, true);
  assert.match(old.reason, /a、b/);
  const unk = editkinButton(state({ status: "unknown", reason: "沒有回應" }));
  assert.equal(unk.disabled, true);
  assert.match(unk.reason, /沒有回應/);
  assert.match(editkinButton(state({ status: "unknown" })).reason, /未知/);
});

test("dragHasFiles is true only when the drag carries files", () => {
  assert.equal(dragHasFiles(["Files"]), true);
  assert.equal(dragHasFiles(["text/plain", "Files"]), true);
  assert.equal(dragHasFiles(["text/uri-list"]), false);
  assert.equal(dragHasFiles(null), false);
  assert.equal(dragHasFiles(undefined), false);
});

test("checkVideoFile takes mp4 and mov, refuses other types, empty and oversized files", () => {
  assert.equal(checkVideoFile({ name: "a.MP4", size: 5 }), null);
  assert.equal(checkVideoFile({ name: "a.mov", size: 5 }), null);
  assert.match(checkVideoFile({ name: "a.avi", size: 5 })!, /mp4/);
  assert.match(checkVideoFile({ name: "a.mp4.exe", size: 5 })!, /mp4/);
  assert.match(checkVideoFile({ name: "a.mp4", size: 0 })!, /空/);
  assert.match(checkVideoFile({ name: "a.mp4", size: MAX_VIDEO_BYTES + 1 })!, /2 GB/);
  assert.equal(checkVideoFile({ name: "a.mp4", size: MAX_VIDEO_BYTES }), null);
});

const video = (name = "clip.mp4", size = 16) => Object.assign(new Blob([new Uint8Array(size)]), { name });

test("feedBear streams the file itself as the body with the bear and the name in the URL", async () => {
  let seen: { url: string; init?: RequestInit } | undefined;
  const f: FetchLike = async (url, init) => ((seen = { url, init }), json(202, job()));
  const file = video("我的 影片.mp4");
  const r = await feedBear("editor-bear", file, f);
  assert.equal(r.ok, true);
  assert.equal(seen!.url, `/api/jobs?bear=editor-bear&name=${encodeURIComponent("我的 影片.mp4")}`);
  assert.equal(seen!.init!.method, "POST");
  assert.equal(seen!.init!.body, file);
  assert.equal((seen!.init!.headers as Record<string, string>)["Content-Type"], "application/octet-stream");
});

test("feedBear reports a server refusal in its own words, a network failure and a bad success body, never throws", async () => {
  const refused = await feedBear("editor-bear", video(), async () => json(415, { error: "這不是 mp4 或 mov 影片。" }));
  assert.equal(refused.ok, false);
  if (!refused.ok) assert.equal(refused.message, "這不是 mp4 或 mov 影片。");
  const net = await feedBear("editor-bear", video(), async () => { throw new TypeError("fetch failed"); });
  assert.equal(net.ok, false);
  const html = await feedBear("editor-bear", video(), async () => new Response("<html/>", { status: 502 }));
  assert.equal(html.ok, false);
  if (!html.ok) assert.match(html.message, /502/);
  const broken = await feedBear("editor-bear", video(), async () => new Response("not json", { status: 200 }));
  assert.equal(broken.ok, false);
});

test("a video that fails the quick check never reaches the network", async () => {
  let called = false;
  const r = await feedBear("editor-bear", video("a.txt"), async () => ((called = true), json(200, job())));
  assert.equal(r.ok, false);
  assert.equal(called, false);
});

test("loadJobs returns the list, or null when it cannot be read", async () => {
  let url = "";
  const list = await loadJobs("editor-bear", async (u) => ((url = u), json(200, [job()])));
  assert.equal(list!.length, 1);
  assert.equal(url, "/api/jobs?bear=editor-bear");
  assert.equal(await loadJobs("editor-bear", async () => json(500, {})), null);
  assert.equal(await loadJobs("editor-bear", async () => json(200, { not: "a list" })), null);
  assert.equal(await loadJobs("editor-bear", async () => { throw new Error("x"); }), null);
});

test("deliverJob returns the server's sentence (501 until Phase 3) and never throws", async () => {
  let seen: { url: string; init?: RequestInit } | undefined;
  const r = await deliverJob("job-000000000001", async (url, init) => ((seen = { url, init }), json(501, { error: "交付要等第 3 階段才會接上。" })));
  assert.equal(seen!.url, "/api/jobs/job-000000000001/deliver");
  assert.equal(seen!.init!.method, "POST");
  assert.equal(r.ok, false);
  assert.match(r.message, /第 3 階段/);
  assert.equal((await deliverJob("x", async () => json(200, {}))).ok, true);
  assert.equal((await deliverJob("x", async () => { throw new Error("x"); })).ok, false);
});
