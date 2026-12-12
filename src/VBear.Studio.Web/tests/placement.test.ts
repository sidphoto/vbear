import { test } from "node:test";
import assert from "node:assert/strict";
import { BEAR_CELLS, bubbleFor, dragTarget, fitsInGrid, placeBear } from "../src/studio/placement.ts";
import type { StudioLayout, StudioObject } from "../src/contracts.ts";

const obj = (o: Partial<StudioObject> & Pick<StudioObject, "id" | "gridX" | "gridY">): StudioObject => ({
  name: o.id,
  kind: "decoration",
  behavior: "none",
  assetId: "desk",
  widthCells: 2,
  heightCells: 2,
  zIndex: 0,
  assignedBotId: null,
  ...o,
});

const layout: StudioLayout = {
  schemaVersion: 1,
  columns: 24,
  rows: 14,
  revision: 1,
  waypoints: [],
  objects: [
    obj({ id: "ws-editor-bear", kind: "workstation", gridX: 2, gridY: 2, widthCells: 4, heightCells: 3, assignedBotId: "editor-bear" }),
    obj({ id: "coffee-1", kind: "interactiveAnchor", gridX: 1, gridY: 9, widthCells: 2, heightCells: 2 }),
  ],
};

test("working and waiting bears sit on their desk, idle bears stand in front of it", () => {
  const sit = placeBear(layout, { id: "editor-bear", state: "working", anchorId: null })!;
  assert.equal(sit.sitting, true);
  assert.equal(sit.y, 3);
  const wait = placeBear(layout, { id: "editor-bear", state: "waitingReview", anchorId: null })!;
  assert.equal(wait.sitting, true);
  const stand = placeBear(layout, { id: "editor-bear", state: "idle", anchorId: null })!;
  assert.equal(stand.sitting, false);
  assert.equal(stand.y, 5);
  assert.equal(stand.x, sit.x, "a standing bear is centred on the same desk");
});

test("a bear at an anchor stands at that anchor; with no known anchor it falls back to its desk", () => {
  const at = placeBear(layout, { id: "editor-bear", state: "atAnchor", anchorId: "coffee-1" })!;
  assert.equal(at.sitting, false);
  assert.ok(at.y > 5);
  const lost = placeBear(layout, { id: "editor-bear", state: "atAnchor", anchorId: "gone" })!;
  assert.equal(lost.y, 5);
});

test("a bear with no desk is not drawn", () => {
  assert.equal(placeBear(layout, { id: "ghost-bear", state: "idle", anchorId: null }), null);
});

test("a bear always stays inside the grid even when its desk is pushed to the edge", () => {
  const edge: StudioLayout = { ...layout, objects: [obj({ id: "ws", kind: "workstation", assignedBotId: "x", gridX: 22, gridY: 12, widthCells: 2, heightCells: 2 })] };
  const p = placeBear(edge, { id: "x", state: "idle", anchorId: null })!;
  assert.ok(p.x + BEAR_CELLS <= 24 && p.y + BEAR_CELLS <= 14 && p.x >= 0 && p.y >= 0);
});

test("bubbles: waitingReview shows ! 完成, a handoff names the receiver, acknowledging shows 收到！", () => {
  const names = (id: string) => ({ "design-bear": "圖文熊", "coffee-1": "咖啡機" })[id];
  assert.deepEqual(bubbleFor({ state: "waitingReview", anchorId: null, acknowledging: false }, names), { text: "! 完成", tone: "attention" });
  assert.equal(bubbleFor({ state: "walkingHandoff", anchorId: "design-bear", acknowledging: false }, names)!.text, "交給圖文熊");
  assert.equal(bubbleFor({ state: "walkingToAnchor", anchorId: "coffee-1", acknowledging: false }, names)!.text, "前往咖啡機");
  assert.equal(bubbleFor({ state: "idle", anchorId: null, acknowledging: true }, names)!.text, "收到！");
  assert.equal(bubbleFor({ state: "working", anchorId: null, acknowledging: false }, names), null);
  assert.equal(bubbleFor({ state: "idle", anchorId: null, acknowledging: false }, names), null);
});

test("dragTarget rounds a pixel movement to whole cells and survives a zero cell size", () => {
  const origin = { gridX: 5, gridY: 9 };
  assert.deepEqual(dragTarget(origin, 100, -41, 40), { gridX: 8, gridY: 8 });
  assert.deepEqual(dragTarget(origin, 19, 19, 40), { gridX: 5, gridY: 9 });
  assert.deepEqual(dragTarget(origin, 100, 100, 0), origin);
});

test("fitsInGrid checks all four edges", () => {
  const o = { widthCells: 4, heightCells: 3 };
  const g = { columns: 24, rows: 14 };
  assert.equal(fitsInGrid(20, 11, o, g), true);
  assert.equal(fitsInGrid(21, 11, o, g), false);
  assert.equal(fitsInGrid(20, 12, o, g), false);
  assert.equal(fitsInGrid(-1, 0, o, g), false);
});

// ---- P1-d: waypoint stands, walking, overlap rule ----
import { blockedBy } from "../src/studio/placement.ts";

const withNodes: StudioLayout = {
  ...layout,
  waypoints: [
    { id: "desk-editor-bear", gridX: 4, gridY: 8 },
    { id: "anchor-coffee-1", gridX: 2, gridY: 12 },
    { id: "hall-3", gridX: 3, gridY: 8 },
  ] as StudioLayout["waypoints"],
};

test("an idle bear and a resting bear stand on their waypoints (feet cell → top-left one left, two up)", () => {
  const idle = placeBear(withNodes, { id: "editor-bear", state: "idle", anchorId: null })!;
  assert.deepEqual([idle.x, idle.y, idle.sitting], [3, 6, false]);
  const rest = placeBear(withNodes, { id: "editor-bear", state: "atAnchor", anchorId: "coffee-1" })!;
  assert.deepEqual([rest.x, rest.y], [1, 10]);
});

test("a walking bear is on its path by elapsed time, faces its way, and is marked walking", () => {
  const bear = { id: "editor-bear", state: "walkingToAnchor" as const, anchorId: "coffee-1", path: ["desk-editor-bear", "anchor-coffee-1"] };
  const start = placeBear(withNodes, bear, { nowMs: 1000, sinceMs: 1000 })!;
  assert.deepEqual([start.x, start.y, start.walking], [3, 6, true]);
  const later = placeBear(withNodes, bear, { nowMs: 2000, sinceMs: 1000 })!;
  assert.equal(later.walking, true);
  assert.equal(later.facing, "left");
  assert.ok(later.x < 3 && later.y > 6);
  const arrived = placeBear(withNodes, bear, { nowMs: 60000, sinceMs: 1000 })!;
  assert.deepEqual([arrived.x, arrived.y, arrived.walking], [1, 10, false]);
});

test("a walking bear with no usable path stays at its desk instead of jumping around", () => {
  const p = placeBear(withNodes, { id: "editor-bear", state: "walkingToAnchor", anchorId: "coffee-1", path: null }, { nowMs: 5000, sinceMs: 0 })!;
  assert.equal(p.walking, undefined);
  assert.deepEqual([p.x, p.y], [3, 6]);
});

test("blockedBy: workstations and anchors cannot overlap each other, decorations may overlap anything", () => {
  const sofa = obj({ id: "sofa", kind: "decoration", gridX: 8, gridY: 8 });
  const lay: StudioLayout = { ...layout, objects: [...layout.objects, sofa] };
  const coffee = lay.objects.find((o) => o.id === "coffee-1")!;
  assert.equal(blockedBy(lay, coffee, 2, 2)?.id, "ws-editor-bear");
  assert.equal(blockedBy(lay, coffee, 1, 9), undefined, "its own spot is fine");
  assert.equal(blockedBy(lay, coffee, 10, 10), undefined);
  assert.equal(blockedBy(lay, sofa, 2, 2), undefined, "a decoration never blocks");
  assert.equal(blockedBy(lay, coffee, 8, 8), undefined, "a decoration is not an obstacle");
});
