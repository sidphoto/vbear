import { test } from "node:test";
import assert from "node:assert/strict";
import { WALK_CELLS_PER_SECOND, bearTopLeft, routeLength, routePoints, walkAlong } from "../src/studio/walk.ts";
import type { Waypoint } from "../src/contracts.ts";

const wp = (id: string, gridX: number, gridY: number): Waypoint => ({ id, gridX, gridY } as Waypoint);
const waypoints = [wp("a", 0, 0), wp("b", 6, 0), wp("c", 6, 3)];

test("the front-end speed matches the server's 3 cells per second", () => {
  assert.equal(WALK_CELLS_PER_SECOND, 3);
});

test("routePoints maps ids to cells and gives null for an empty or unknown route", () => {
  assert.deepEqual(routePoints(["a", "b"], waypoints), [{ x: 0, y: 0 }, { x: 6, y: 0 }]);
  assert.equal(routePoints([], waypoints), null);
  assert.equal(routePoints(null, waypoints), null);
  assert.equal(routePoints(["a", "nope"], waypoints), null);
});

test("a bear's top-left is one cell left and two cells above its feet", () => {
  assert.deepEqual(bearTopLeft({ x: 5, y: 8 }), { x: 4, y: 6 });
});

test("routeLength adds up the straight segments", () => {
  assert.equal(routeLength([{ x: 0, y: 0 }, { x: 6, y: 0 }, { x: 6, y: 3 }]), 9);
});

test("walkAlong starts at the start, moves at constant speed, turns the corner and ends at the end", () => {
  const route = routePoints(["a", "b", "c"], waypoints)!;
  const start = walkAlong(route, 0);
  assert.deepEqual([start.x, start.y, start.done], [0, 0, false]);
  const one = walkAlong(route, 1000); // 3 cells
  assert.deepEqual([one.x, one.y, one.facing], [3, 0, "right"]);
  const corner = walkAlong(route, 3000); // 9 cells = whole route
  assert.equal(corner.done, true);
  const mid = walkAlong(route, 2500); // 7.5 cells: 1.5 down the second leg
  assert.deepEqual([mid.x, mid.y, mid.done], [6, 1.5, false]);
  assert.deepEqual([walkAlong(route, 60000).x, walkAlong(route, 60000).y], [6, 3]);
});

test("walkAlong faces left when the route goes left, and a negative elapsed time is the start", () => {
  const pose = walkAlong([{ x: 6, y: 0 }, { x: 0, y: 0 }], 1000);
  assert.equal(pose.facing, "left");
  assert.equal(pose.x, 3);
  assert.equal(walkAlong([{ x: 6, y: 0 }, { x: 0, y: 0 }], -500).x, 6);
});

test("a one-point or empty route is already done", () => {
  assert.equal(walkAlong([{ x: 2, y: 2 }], 0).done, true);
  assert.equal(walkAlong([], 0).done, true);
});
