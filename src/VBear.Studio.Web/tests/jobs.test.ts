import { test } from "node:test";
import assert from "node:assert/strict";
import type { EditkinState, JobView } from "../src/contracts.ts";
import { REVOKED_LABEL, applyJob, applyJobsSnapshot, canRecover, canRevoke, isRevoked, isRevokedPlanName, deliverTargets, dragHasFiles, editkinButton, isStopped, jobLabel, jobStatusText, latestJob, logLine, previewOf } from "../src/studio/jobs.ts";
import { approveJob, revokeJob, cancelJob, checkVideoFile, deliverJob, retryJob, feedBear, loadJobs, loadSpend, MAX_VIDEO_BYTES, type FetchLike } from "../src/studio/api.ts";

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
  stage: "editing",
  history: [],
  inherited: [],
  approval: null,
  contentHash: null,
  log: [],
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
  assert.equal(jobStatusText("awaitingApproval").label, "等你核准");
  assert.equal(jobStatusText("awaitingApproval").tone, "attention");
  assert.equal(jobStatusText("blocked").label, "已擋下");
  assert.equal(jobStatusText("blocked").tone, "bad");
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

test("deliverJob posts the target as JSON, accepts 202 and returns the server's own sentence when refused", async () => {
  let seen: { url: string; init?: RequestInit } | undefined;
  const ok = await deliverJob("job-000000000001", "publish-bear", async (url, init) => ((seen = { url, init }), json(202, job())));
  assert.equal(seen!.url, "/api/jobs/job-000000000001/deliver");
  assert.equal(seen!.init!.method, "POST");
  assert.deepEqual(JSON.parse(seen!.init!.body as string), { toBearId: "publish-bear" });
  assert.equal(ok.ok, true);
  const refused = await deliverJob("x", "support-bear", async () => json(400, { error: "不能把這個工作交給 support-bear。" }));
  assert.equal(refused.ok, false);
  assert.match(refused.message, /不能把這個工作交給/);
  assert.equal((await deliverJob("x", "design-bear", async () => json(409, {}))).ok, false);
  assert.equal((await deliverJob("x", "design-bear", async () => { throw new Error("x"); })).ok, false);
});

test("approveJob sends confirm and the hash it was shown, and says 模擬 on success, never 已發布", async () => {
  let seen: { url: string; init?: RequestInit } | undefined;
  const r = await approveJob("job-000000000001", "abc123", async (url, init) => ((seen = { url, init }), json(200, job())));
  assert.equal(seen!.url, "/api/jobs/job-000000000001/approve");
  assert.deepEqual(JSON.parse(seen!.init!.body as string), { confirm: true, contentHash: "abc123" });
  assert.equal(r.ok, true);
  assert.match(r.message, /模擬/);
  assert.doesNotMatch(r.message, /已發布/);
  const changed = await approveJob("x", "old", async () => json(409, { error: "內容和你核准時看到的不一樣，鎖沒有打開。請重新檢視再核准。" }));
  assert.equal(changed.ok, false);
  assert.match(changed.message, /鎖沒有打開/);
  assert.equal((await approveJob("x", "h", async () => { throw new Error("x"); })).ok, false);
});

test("loadSpend returns the snapshot as is (null cap stays null) and null when unreadable", async () => {
  const snap = { date: "2026-12-12", totalNtd: 0, capNtd: null, source: "本機帳本", status: "ok" };
  const got = await loadSpend(async () => json(200, snap));
  assert.deepEqual(got, snap);
  assert.equal(got!.capNtd, null);
  assert.equal(await loadSpend(async () => json(500, {})), null);
  assert.equal(await loadSpend(async () => json(200, { nope: 1 })), null);
  assert.equal(await loadSpend(async () => { throw new Error("x"); }), null);
});

test("applyJob: two copies with the same updatedAt never go backwards in status (P2-b review point 3)", () => {
  const at = "2026-12-12T04:05:00.000Z";
  const running = job({ status: "running", updatedAt: at });
  const done = job({ status: "waitingReview", updatedAt: at });
  const late = applyJob(applyJob([], done), running); // the older step arrives last
  assert.equal(late[0]!.status, "waitingReview");
  const inOrder = applyJob(applyJob([], running), done);
  assert.equal(inOrder[0]!.status, "waitingReview");
  // approval opens the lock at the same instant: AwaitingApproval -> WaitingReview is forward, accepted
  const held = job({ status: "awaitingApproval", updatedAt: at });
  assert.equal(applyJob([held], done)[0]!.status, "waitingReview");
  // a finished job is not pulled back by a stale blocked/queued copy with the same time
  const closed = job({ status: "delivered", updatedAt: at });
  assert.equal(applyJob([closed], job({ status: "queued", updatedAt: at }))[0]!.status, "delivered");
});

test("jobLabel follows the stage, says 已歸檔 for archived and uses the server's simulated sentence after approval", () => {
  assert.equal(jobLabel(job({ status: "running", stage: "editing" })).label, "剪輯中");
  assert.equal(jobLabel(job({ status: "running", stage: "design" })).label, "製作圖文中");
  assert.equal(jobLabel(job({ status: "running", stage: "mystery" })).label, "處理中");
  assert.equal(jobLabel(job({ status: "awaitingApproval", stage: "publish" })).label, "等你核准");
  assert.equal(jobLabel(job({ status: "delivered", stage: "archived" })).label, "已歸檔");
  const approved = jobLabel(job({
    status: "waitingReview",
    stage: "publish",
    approval: { utc: "2026-12-12T04:00:00.000Z", approvedBy: "human", simulated: true, label: "已核准（模擬，未實際發布）" },
  }));
  assert.equal(approved.label, "已核准（模擬，未實際發布）");
  assert.doesNotMatch(approved.label, /已發布/);
  assert.equal(jobLabel(job({ status: "blocked" })).label, "已擋下");
});

test("deliverTargets mirrors the handoff graph and offers nothing from the archive or to a stranger", () => {
  assert.deepEqual(deliverTargets("editor-bear"), ["design-bear", "publish-bear"]);
  assert.deepEqual(deliverTargets("design-bear"), ["publish-bear"]);
  assert.deepEqual(deliverTargets("publish-bear"), ["support-bear"]);
  assert.deepEqual(deliverTargets("support-bear"), ["archive"]);
  assert.deepEqual(deliverTargets("archive"), []);
  assert.deepEqual(deliverTargets("nobody"), []);
});

test("previewOf also finds a video the job inherited from an earlier bear", () => {
  const inherited = [{ fromBearId: "editor-bear", name: "preview.mp4", contentType: "video/mp4", bytes: 9, url: "/api/jobs/job-000000000001/artifacts/preview.mp4" }];
  const design = job({ status: "waitingReview", bearId: "design-bear", stage: "design", inherited });
  assert.equal(previewOf(design)!.name, "preview.mp4");
});

test("loadJobs without a bear asks for every job", async () => {
  let url = "";
  await loadJobs(undefined, async (u) => ((url = u), json(200, [])));
  assert.equal(url, "/api/jobs");
});

// ---- P4-a: blocked jobs can be run again or given up ----

test("a cancelled job reads 已解除 (muted, not an error) and is stopped but cannot be recovered", () => {
  assert.equal(jobStatusText("cancelled").label, "已解除");
  assert.equal(jobStatusText("cancelled").tone, "muted");
  const cancelled = job({ status: "cancelled", error: "超過上限" });
  assert.equal(jobLabel(cancelled).label, "已解除");
  assert.equal(isStopped(cancelled), true);
  assert.equal(canRecover(cancelled), false);
});

test("only a blocked job offers 重跑 and 解除; a failed one is stopped but a crash, a running one is not stopped at all", () => {
  assert.equal(canRecover(job({ status: "blocked" })), true);
  for (const status of ["queued", "running", "awaitingApproval", "waitingReview", "delivered", "failed", "cancelled"] as const)
    assert.equal(canRecover(job({ status })), false, status);
  assert.equal(canRecover(null), false);
  assert.equal(isStopped(job({ status: "failed" })), true);
  assert.equal(isStopped(job({ status: "blocked" })), true);
  assert.equal(isStopped(job({ status: "running" })), false);
  assert.equal(isStopped(job({ status: "waitingReview" })), false);
});

test("logLine says what happened in plain words and keeps the server's sentence", () => {
  assert.equal(logLine({ kind: "blocked", utc: "2026-12-12T04:00:00Z", detail: "今天已超過上限" }), "被擋下：今天已超過上限");
  assert.equal(logLine({ kind: "retried", utc: "2026-12-12T04:00:00Z", detail: null }), "按了重跑");
  assert.equal(logLine({ kind: "cancelled", utc: "2026-12-12T04:00:00Z", detail: "x" }), "按了解除：x");
  assert.equal(logLine({ kind: "something-new", utc: "2026-12-12T04:00:00Z", detail: null }), "發生了一件事");
});

test("applyJob: a retried job (longer log) replaces the blocked copy even at the same instant, and a stale blocked copy never wins back", () => {
  const entry = (kind: string) => ({ kind, utc: "2026-12-12T04:00:00.000Z", detail: null });
  const blocked = job({ status: "blocked", updatedAt: "2026-12-12T04:00:01.000Z", log: [entry("blocked")] });
  const retried = job({ status: "queued", updatedAt: "2026-12-12T04:00:01.000Z", log: [entry("blocked"), entry("retried")] });
  assert.equal(applyJob([blocked], retried)[0]!.status, "queued");
  assert.equal(applyJob([retried], blocked)[0]!.status, "queued");
  const later = job({ status: "blocked", updatedAt: "2026-12-12T04:00:05.000Z", log: [entry("blocked"), entry("retried"), entry("blocked")] });
  assert.equal(applyJob([retried], later)[0]!.status, "blocked");
});

test("retryJob and cancelJob post to the job, say what the server said on a refusal, and never throw", async () => {
  let seen: { url: string; method?: string } | undefined;
  const ok: FetchLike = async (u, init) => ((seen = { url: String(u), method: init?.method }), json(202, job({ status: "queued" })));
  const r = await retryJob("job-000000000001", ok);
  assert.deepEqual(seen, { url: "/api/jobs/job-000000000001/retry", method: "POST" });
  assert.equal(r.ok, true);
  assert.equal(r.job?.status, "queued");
  const c = await cancelJob("job-000000000001", async (u, init) => ((seen = { url: String(u), method: init?.method }), json(200, job({ status: "cancelled" }))));
  assert.equal(seen!.url, "/api/jobs/job-000000000001/cancel");
  assert.equal(c.job?.status, "cancelled");

  const refused = await retryJob("job-000000000001", async () => json(409, { error: "只有被花費停損擋下的工作可以重跑。" }));
  assert.deepEqual([refused.ok, refused.message], [false, "只有被花費停損擋下的工作可以重跑。"]);
  const bare = await cancelJob("x", async () => new Response("nope", { status: 500 }));
  assert.equal(bare.ok, false);
  assert.match(bare.message, /HTTP 500/);
  const down = await retryJob("x", async () => { throw new TypeError("fetch failed"); });
  assert.equal(down.ok, false);
  assert.match(down.message, /連不上/);
  const noBody = await retryJob("x", async () => new Response(null, { status: 202 }));
  assert.equal(noBody.ok, true);
  assert.equal(noBody.job, undefined);
});

// ---- P4-b: taking an approval back ----

const approval = { utc: "2026-12-12T05:00:00Z", approvedBy: "human", simulated: true, label: "已核准（模擬，未實際發布）" };
const publishJob = (over: Partial<JobView> = {}) => job({ bearId: "publish-bear", stage: "publish", status: "awaitingApproval", contentHash: "abc", ...over });

test("canRevoke is true only for an approved publish job that still waits with the publish bear", () => {
  assert.equal(canRevoke(publishJob({ status: "waitingReview", approval })), true);
  assert.equal(canRevoke(publishJob({ status: "waitingReview", approval: null })), false);
  assert.equal(canRevoke(publishJob()), false, "not approved yet");
  assert.equal(canRevoke(publishJob({ status: "waitingReview", approval, bearId: "support-bear" })), false, "already with support");
  assert.equal(canRevoke(publishJob({ status: "delivered", approval, stage: "archived" })), false);
  assert.equal(canRevoke(null), false);
});

test("a publish job whose latest approval event is a revoke says 已收回，尚未重新核准; approving again clears it", () => {
  const log = (...kinds: string[]) => kinds.map((kind, i) => ({ kind, utc: `2026-12-12T05:0${i}:00Z`, detail: null }));
  assert.equal(isRevoked(publishJob({ log: log("approved", "revoked") })), true);
  assert.deepEqual(jobLabel(publishJob({ log: log("approved", "revoked") })), { label: REVOKED_LABEL, tone: "attention" });
  assert.equal(isRevoked(publishJob({ log: log("approved", "revoked", "approved"), status: "waitingReview", approval })), false);
  assert.equal(isRevoked(publishJob({ log: [] })), false, "never approved is just 等你核准");
  assert.equal(jobLabel(publishJob()).label, "等你核准");
  assert.equal(isRevoked(publishJob({ log: log("approved", "revoked"), status: "waitingReview" })), false, "only at the lock");
  assert.match(logLine(log("revoked")[0]), /收回/);
  assert.doesNotMatch(logLine(log("approved")[0]), /已發布/);
});

test("revoked plan records are recognised by name", () => {
  assert.equal(isRevokedPlanName("publish-plan.revoked-20261212T050000000Z.json"), true);
  assert.equal(isRevokedPlanName("publish-plan.json"), false);
});

test("revokeJob posts confirm, returns the job, and reports a refusal in the server's words, never throwing", async () => {
  let seen: { url: string; init?: RequestInit } | undefined;
  const r = await revokeJob("job-000000000001", async (url, init) => ((seen = { url, init }), json(200, publishJob())));
  assert.equal(seen!.url, "/api/jobs/job-000000000001/revoke");
  assert.equal(seen!.init!.method, "POST");
  assert.deepEqual(JSON.parse(seen!.init!.body as string), { confirm: true });
  assert.equal(r.ok, true);
  assert.equal(r.job!.status, "awaitingApproval");
  const late = await revokeJob("x", async () => json(409, { error: "只有已核准、還沒交給客服熊的發布工作可以收回核准。" }));
  assert.equal(late.ok, false);
  assert.match(late.message, /還沒交給客服熊/);
  assert.equal((await revokeJob("x", async () => json(403, { error: "只接受本機辦公室畫面的收回。" }))).ok, false);
  assert.equal((await revokeJob("x", async () => { throw new Error("x"); })).ok, false);
});

test("applyJob takes the revoked copy over the approved one even when both carry the same updatedAt", () => {
  const approved = publishJob({ status: "waitingReview", approval, log: [{ kind: "approved", utc: "2026-12-12T05:00:00Z", detail: null }] });
  const revoked = publishJob({ log: [{ kind: "approved", utc: "2026-12-12T05:00:00Z", detail: null }, { kind: "revoked", utc: "2026-12-12T05:00:00Z", detail: "x" }] });
  assert.equal(applyJob([approved], revoked)[0].status, "awaitingApproval");
  assert.equal(applyJob([revoked], approved)[0].status, "awaitingApproval", "a late copy of the approved state cannot undo the revoke");
});
