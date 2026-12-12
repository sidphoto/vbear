// Pure walking math. Type-only imports so Node's test runner can load it as-is.
import type { Waypoint } from "./../contracts";

/** Cells per second. Must equal BehaviorOptions.WalkCellsPerSecond in src/VBear.Core/Bears/BearBehaviorEngine.cs. */
export const WALK_CELLS_PER_SECOND = 3;

export interface Point {
  x: number;
  y: number;
}

export interface WalkPose extends Point {
  /** Which way the bear is heading; it keeps the last direction when standing still. */
  facing: "left" | "right";
  done: boolean;
}

/** Waypoint ids to coordinates. Null if the list is empty or any id is not in the layout (then the caller falls back). */
export function routePoints(path: readonly string[] | null | undefined, waypoints: readonly Waypoint[]): Point[] | null {
  if (!path || path.length === 0) return null;
  const byId = new Map(waypoints.map((w) => [w.id, w] as const));
  const points: Point[] = [];
  for (const id of path) {
    const w = byId.get(id);
    if (!w) return null;
    points.push({ x: w.gridX, y: w.gridY });
  }
  return points;
}

/** A waypoint is the cell under a bear's feet; a bear is 3 cells wide and tall, so its top-left is one cell left and two up. */
export function bearTopLeft(feet: Point): Point {
  return { x: feet.x - 1, y: feet.y - 2 };
}

export function routeLength(points: readonly Point[]): number {
  let total = 0;
  for (let i = 1; i < points.length; i++) total += Math.hypot(points[i].x - points[i - 1].x, points[i].y - points[i - 1].y);
  return total;
}

/** Where a bear is after walking `elapsedMs` along the route at constant speed. Before the start it is at the start. */
export function walkAlong(points: readonly Point[], elapsedMs: number, speed = WALK_CELLS_PER_SECOND): WalkPose {
  let facing: "left" | "right" = "right";
  if (points.length === 0) return { x: 0, y: 0, facing, done: true };
  let remaining = Math.max(0, elapsedMs) / 1000 * speed;
  for (let i = 1; i < points.length; i++) {
    const a = points[i - 1];
    const b = points[i];
    const len = Math.hypot(b.x - a.x, b.y - a.y);
    if (b.x < a.x) facing = "left";
    else if (b.x > a.x) facing = "right";
    if (remaining < len && len > 0) {
      const t = remaining / len;
      return { x: a.x + (b.x - a.x) * t, y: a.y + (b.y - a.y) * t, facing, done: false };
    }
    remaining -= len;
  }
  const last = points[points.length - 1];
  return { x: last.x, y: last.y, facing, done: true };
}
