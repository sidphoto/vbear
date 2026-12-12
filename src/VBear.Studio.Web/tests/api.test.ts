import { test } from "node:test";
import assert from "node:assert/strict";
import { moveObject, type FetchLike } from "../src/studio/api.ts";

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
