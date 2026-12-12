import { test } from "node:test";
import assert from "node:assert/strict";
import { BEAR_CELLS, bubbleFor, deskHandoffLine, deskLabelEdge, dragTarget, fitsInGrid, idlePoseFor, placeBear } from "../src/studio/placement.ts";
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
    obj({ id: "coffee-1", kind: "interactiveAnchor", behavior: "coffee", gridX: 1, gridY: 9, widthCells: 2, heightCells: 2 }),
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

// ---- P3-b: the handoff walk across the office ----

const twoDesks: StudioLayout = {
  ...layout,
  waypoints: [
    { id: "desk-editor-bear", gridX: 4, gridY: 6 },
    { id: "hall-1", gridX: 4, gridY: 8 },
    { id: "hall-2", gridX: 16, gridY: 8 },
    { id: "desk-design-bear", gridX: 16, gridY: 6 },
  ] as StudioLayout["waypoints"],
  objects: [
    ...layout.objects,
    obj({ id: "ws-design-bear", kind: "workstation", gridX: 14, gridY: 2, widthCells: 4, heightCells: 3, assignedBotId: "design-bear" }),
  ],
};
const handoffRoute = ["desk-editor-bear", "hall-1", "hall-2", "desk-design-bear"];
const walker = { id: "editor-bear", state: "walkingHandoff" as const, anchorId: "ws-design-bear", path: handoffRoute };

test("the handoff walk: starts at the sender's desk, is in the corridor half way, and ends at the receiver's desk", () => {
  const length = 2 + 12 + 2; // cells
  const start = placeBear(twoDesks, walker, { nowMs: 5000, sinceMs: 5000 })!;
  assert.deepEqual([start.x, start.y, start.walking], [3, 4, true]);
  const mid = placeBear(twoDesks, walker, { nowMs: 5000 + (length / 2 / 3) * 1000, sinceMs: 5000 })!;
  assert.equal(mid.walking, true);
  assert.equal(mid.y, 6, "half way (8 cells) is in the corridor row, feet at y=8");
  assert.ok(mid.x > 3 && mid.x < 15, `in the corridor, got ${mid.x}`);
  assert.equal(mid.facing, "right");
  const end = placeBear(twoDesks, walker, { nowMs: 5000 + (length / 3) * 1000 + 1, sinceMs: 5000 })!;
  assert.deepEqual([end.x, end.y, end.walking], [15, 4, false]);
});

test("a window that connects mid-walk draws the bear where the server's clock says it is", () => {
  // the state began 4 s ago on the server; this window only just opened
  const since = Date.parse("2026-12-12T10:00:00Z");
  const now = since + 4000; // 12 cells: 2 down, then 10 along the corridor
  const p = placeBear(twoDesks, walker, { nowMs: now, sinceMs: since })!;
  assert.equal(p.walking, true);
  assert.deepEqual([p.x, p.y], [13, 6]);
});

test("the sender's desk says who it is handing over to while the sender walks, and nothing before or after", () => {
  const bears = [
    { id: "editor-bear", name: "剪輯熊", state: "walkingHandoff" as const, anchorId: "ws-design-bear" },
    { id: "design-bear", name: "圖文熊", state: "idle" as const, anchorId: null },
  ];
  const senderDesk = twoDesks.objects.find((o) => o.id === "ws-editor-bear")!;
  const receiverDesk = twoDesks.objects.find((o) => o.id === "ws-design-bear")!;
  assert.equal(deskHandoffLine(twoDesks, senderDesk, bears), "交給圖文熊中");
  assert.equal(deskHandoffLine(twoDesks, receiverDesk, bears), null, "the receiver's desk says nothing");
  assert.equal(deskHandoffLine(twoDesks, senderDesk, [{ ...bears[0], state: "walkingToAnchor" as const }, bears[1]]), null, "walking home: no longer handing over");
  assert.equal(deskHandoffLine(twoDesks, senderDesk, [{ ...bears[0], anchorId: "gone" }, bears[1]]), null, "unknown receiver: say nothing rather than guess");
  assert.equal(deskHandoffLine(twoDesks, twoDesks.objects.find((o) => o.id === "coffee-1")!, bears), null);
});

test("a bear walking back to its own desk says 回座位, not the name of a rest spot", () => {
  const names = (id: string) => ({ "ws-editor-bear": "剪輯熊", "coffee-1": "咖啡機" })[id];
  const isDesk = (id: string) => id.startsWith("ws-");
  assert.equal(bubbleFor({ state: "walkingToAnchor", anchorId: "ws-editor-bear", acknowledging: false }, names, isDesk)!.text, "回座位");
  assert.equal(bubbleFor({ state: "walkingToAnchor", anchorId: "coffee-1", acknowledging: false }, names, isDesk)!.text, "前往咖啡機");
});

test("bubbles: a publish bear stopped at the approval lock says 等你核准, not 完成", () => {
  const names = () => undefined;
  const waiting = { state: "waitingReview" as const, anchorId: null, acknowledging: false };
  assert.deepEqual(bubbleFor(waiting, names, () => false, true), { text: "等你核准", tone: "attention" });
  assert.equal(bubbleFor(waiting, names, () => false, false)!.text, "! 完成");
  // the lock only changes the waiting bubble: a bear that is acknowledging still says 收到！
  assert.equal(bubbleFor({ ...waiting, acknowledging: true }, names, () => false, true)!.text, "收到！");
});

test("a desk's job label is pinned to the floor edge it would otherwise spill over", () => {
  const floor = { ...layout, columns: 24 } as StudioLayout;
  const desk = (gridX: number) => obj({ id: "ws", kind: "workstation", gridX, gridY: 0, widthCells: 3 });
  assert.equal(deskLabelEdge(floor, { gridX: 21 }, desk(21)), "right");
  assert.equal(deskLabelEdge(floor, { gridX: 0 }, desk(0)), "left");
  assert.equal(deskLabelEdge(floor, { gridX: 10 }, desk(10)), null);
  assert.equal(deskLabelEdge(floor, { gridX: 20 }, desk(20)), null); // 20 + 3 + 0.45 still fits in 24
});

const idleLayout: StudioLayout = {
  ...layout,
  objects: [
    ...layout.objects,
    obj({ id: "sofa-1", kind: "interactiveAnchor", behavior: "lounge", gridX: 10, gridY: 9, widthCells: 4, heightCells: 3 }),
    obj({ id: "charger-1", kind: "interactiveAnchor", behavior: "charge", gridX: 5, gridY: 9, widthCells: 2, heightCells: 2 }),
    obj({ id: "drop-1", kind: "interactiveAnchor", behavior: "inboxDropZone", gridX: 18, gridY: 9, widthCells: 2, heightCells: 2 }),
  ],
};

test("a bear resting at coffee, lounge or charge gets the shared idle picture B09, B10 or B11", () => {
  const at = (anchorId: string | null, state: "atAnchor" | "idle" | "walkingToAnchor" = "atAnchor") =>
    idlePoseFor(idleLayout, { state, anchorId });
  assert.equal(at("coffee-1")?.assetId, "B09");
  assert.equal(at("sofa-1")?.assetId, "B10");
  assert.equal(at("charger-1")?.assetId, "B11");
});

test("no shared idle picture when the bear is not resting at a coffee, lounge or charge anchor", () => {
  assert.equal(idlePoseFor(idleLayout, { state: "atAnchor", anchorId: "drop-1" }), null); // a drop zone is not a rest spot
  assert.equal(idlePoseFor(idleLayout, { state: "atAnchor", anchorId: "gone" }), null);
  assert.equal(idlePoseFor(idleLayout, { state: "atAnchor", anchorId: null }), null);
  assert.equal(idlePoseFor(idleLayout, { state: "idle", anchorId: "coffee-1" }), null);
  assert.equal(idlePoseFor(idleLayout, { state: "walkingToAnchor", anchorId: "coffee-1" }), null);
  assert.equal(idlePoseFor(idleLayout, { state: "working", anchorId: "coffee-1" }), null);
});
