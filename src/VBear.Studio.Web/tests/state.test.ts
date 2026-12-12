import { test } from "node:test";
import assert from "node:assert/strict";
import {
  ACK_MS,
  applyBearEvent,
  applyBearsSnapshot,
  applyHandoffAck,
  bearViews,
  emptyBearsModel,
  newerLayout,
} from "../src/studio/state.ts";
import type { BearStateChanged, BearSummary } from "../src/contracts.ts";

const T0 = Date.parse("2026-12-12T10:00:00Z");
const iso = (offsetSec: number) => new Date(T0 + offsetSec * 1000).toISOString();

const summary = (id: string, state: BearSummary["state"], offsetSec: number): BearSummary => ({
  id,
  name: id,
  vColor: "#fff",
  sittingAssetId: "B01",
  standingAssetId: "B02",
  state,
  stateSince: iso(offsetSec),
  anchorId: null,
  path: null,
});

const ev = (
  bearId: string,
  state: BearStateChanged["state"],
  offsetSec: number,
  anchorId: string | null = null,
): BearStateChanged => ({ bearId, state, fromState: null, anchorId, path: null, utcTime: iso(offsetSec) });

test("a REST snapshot that arrives after a newer BearStateChanged does not overwrite it", () => {
  let m = emptyBearsModel();
  m = applyBearsSnapshot(m, [summary("a", "idle", 0)]);
  m = applyBearEvent(m, ev("a", "working", 5), T0);
  // A slow GET answers with the state from before the event.
  m = applyBearsSnapshot(m, [summary("a", "idle", 0)]);
  assert.equal(bearViews(m, T0)![0].state, "working");
});

test("a REST snapshot that is strictly newer than the pushed state wins", () => {
  let m = applyBearEvent(emptyBearsModel(), ev("a", "working", 5), T0);
  m = applyBearsSnapshot(m, [summary("a", "waitingReview", 9)]);
  assert.equal(m.dynamic["a"].state, "waitingReview");
});

test("a snapshot with the same time as a push keeps the pushed walking details", () => {
  let m = applyBearEvent(emptyBearsModel(), ev("a", "walkingToAnchor", 5, "coffee-1"), T0);
  m = applyBearsSnapshot(m, [summary("a", "walkingToAnchor", 5)]);
  assert.equal(m.dynamic["a"].anchorId, "coffee-1");
});

test("the roster comes from the snapshot even when events came first", () => {
  let m = applyBearEvent(emptyBearsModel(), ev("a", "working", 5), T0);
  assert.equal(bearViews(m, T0), null, "no roster yet means nothing to draw, not invented bears");
  m = applyBearsSnapshot(m, [summary("a", "idle", 0), summary("b", "idle", 0)]);
  const views = bearViews(m, T0)!;
  assert.deepEqual(views.map((v) => [v.id, v.state]), [["a", "working"], ["b", "idle"]]);
});

test("an older event never moves a bear backwards", () => {
  let m = applyBearEvent(emptyBearsModel(), ev("a", "working", 10), T0);
  m = applyBearEvent(m, ev("a", "idle", 3), T0);
  assert.equal(m.dynamic["a"].state, "working");
});

test("a bear nobody reported on shows as idle, the boot state", () => {
  const m = applyBearsSnapshot(emptyBearsModel(), [summary("a", "idle", 0)]);
  const m2 = { ...m, dynamic: {} };
  assert.equal(bearViews(m2, T0)![0].state, "idle");
});

test("the receiving bear says 收到！ only when the server says so, for exactly the time it names", () => {
  let m = applyBearsSnapshot(emptyBearsModel(), [summary("a", "idle", 0), summary("b", "idle", 0)]);
  m = applyBearEvent(m, ev("a", "working", 1), T0);
  m = applyBearEvent(m, ev("a", "waitingReview", 2), T0);
  m = applyBearEvent(m, ev("a", "walkingHandoff", 3, "ws-b"), T0);
  assert.equal(m.handoffTarget["a"], "ws-b");
  assert.equal(bearViews(m, T0)!.find((v) => v.id === "b")!.acknowledging, false, "not before the server says arrived");
  const arrival = T0 + 10_000;
  // the sender turning around is not an acknowledgement by itself
  m = applyBearEvent(m, ev("a", "walkingToAnchor", 4, "ws-a"), arrival);
  assert.deepEqual(m.ackUntil, {});
  m = applyHandoffAck(m, { toBearId: "b", durationMs: 2000 }, arrival);
  assert.equal(bearViews(m, arrival + 1999)!.find((v) => v.id === "b")!.acknowledging, true);
  assert.equal(bearViews(m, arrival + 2000)!.find((v) => v.id === "b")!.acknowledging, false);
  assert.equal(bearViews(m, arrival + 100)!.find((v) => v.id === "a")!.acknowledging, false, "only the receiver");
  assert.equal(m.handoffTarget["a"], undefined);
});

test("a missing or silly duration falls back to ACK_MS (2 s), and a repeat only ever extends the bubble", () => {
  assert.equal(ACK_MS, 2000);
  let m = applyHandoffAck(emptyBearsModel(), { toBearId: "b", durationMs: 0 }, T0);
  assert.equal(m.ackUntil["b"], T0 + ACK_MS);
  m = applyHandoffAck(m, { toBearId: "b", durationMs: 500 }, T0 + 100);
  assert.equal(m.ackUntil["b"], T0 + ACK_MS, "a shorter later ack does not cut the bubble short");
  m = applyHandoffAck(m, { toBearId: "b", durationMs: Number.NaN }, T0 + 3000);
  assert.equal(m.ackUntil["b"], T0 + 3000 + ACK_MS);
});

test("leaving a handoff by any other route forgets the target and shows no acknowledgement", () => {
  let m = applyBearsSnapshot(emptyBearsModel(), [summary("a", "idle", 0), summary("b", "idle", 0)]);
  m = applyBearEvent(m, ev("a", "walkingHandoff", 3, "ws-b"), T0);
  m = applyBearEvent(m, ev("a", "working", 4), T0);
  assert.deepEqual(m.ackUntil, {});
  assert.deepEqual(m.handoffTarget, {});
});

test("layout revisions only move forward", () => {
  const a = { revision: 3, id: "a" };
  assert.equal(newerLayout(null, a), a);
  assert.equal(newerLayout(a, { revision: 3, id: "same" }), a);
  assert.equal(newerLayout(a, { revision: 2, id: "old" }), a);
  const b = { revision: 4, id: "b" };
  assert.equal(newerLayout(a, b), b);
});

test("a window that connects mid-walk gets the route from the REST snapshot, not a bear at its desk", () => {
  const walking: BearSummary = {
    ...summary("a", "walkingToAnchor", -2),
    anchorId: "coffee-1",
    path: ["desk-a", "hall-6", "anchor-coffee-1"],
  };
  const m = applyBearsSnapshot(emptyBearsModel(), [walking]);
  const view = bearViews(m, T0)![0];
  assert.equal(view.state, "walkingToAnchor");
  assert.equal(view.anchorId, "coffee-1");
  assert.deepEqual(view.path, ["desk-a", "hall-6", "anchor-coffee-1"]);
});

test("a snapshot without a route (older server) keeps the route a pushed event already gave for the same state", () => {
  let m = emptyBearsModel();
  m = applyBearEvent(m, { ...ev("a", "walkingToAnchor", 1, "coffee-1"), path: ["x", "y"] }, T0);
  m = applyBearsSnapshot(m, [summary("a", "walkingToAnchor", 1)]);
  assert.deepEqual(bearViews(m, T0)![0].path, ["x", "y"]);
});
