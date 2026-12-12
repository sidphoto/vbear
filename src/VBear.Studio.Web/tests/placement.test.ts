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
