// Pure placement and grid math. Type-only imports so Node's test runner can load it as-is.
import type { BearState, StudioLayout, StudioObject } from "./../contracts";
import { bearTopLeft, routePoints, walkAlong } from "./walk.ts";

/** A bear is drawn this many cells wide and tall. */
export const BEAR_CELLS = 3;

export interface Placement {
  /** Top-left cell, may be fractional to centre a bear on an object. */
  x: number;
  y: number;
  sitting: boolean;
  /** Set while the bear is walking along a route; "left" mirrors the picture. */
  facing?: "left" | "right";
  walking?: boolean;
}

const clamp = (v: number, lo: number, hi: number) => Math.max(lo, Math.min(hi, v));

const isSitting = (s: BearState) => s === "working" || s === "waitingReview";

export function deskOf(layout: StudioLayout, bearId: string): StudioObject | undefined {
  return layout.objects.find((o) => o.kind === "workstation" && o.assignedBotId === bearId);
}

const deskNode = (id: string) => `desk-${id}`;
const anchorNode = (id: string) => `anchor-${id}`;

/**
 * Where a bear is drawn. Working and waiting bears sit at their desk. An idle bear stands on its desk waypoint and a
 * bear resting at an anchor stands on that anchor's waypoint (the old per-object formulas are the fallback when the
 * layout has no such waypoint). A walking bear is somewhere along its route: `nowMs` and `sinceMs` (epoch ms, when the
 * state began) say how far. Without a usable route it stays at its desk and the bubble says where it is going.
 * Returns null if the bear has no desk.
 */
export function placeBear(
  layout: StudioLayout,
  bear: { id: string; state: BearState; anchorId: string | null; path?: string[] | null },
  clock?: { nowMs: number; sinceMs: number },
): Placement | null {
  const desk = deskOf(layout, bear.id);
  if (!desk) return null;
  const maxX = layout.columns - BEAR_CELLS;
  const maxY = layout.rows - BEAR_CELLS;
  const standAt = (id: string) => {
    const w = layout.waypoints.find((n) => n.id === id);
    if (!w) return null;
    const p = bearTopLeft({ x: w.gridX, y: w.gridY });
    return { x: clamp(p.x, 0, maxX), y: clamp(p.y, 0, maxY) };
  };

  if ((bear.state === "walkingToAnchor" || bear.state === "walkingHandoff") && clock) {
    const route = routePoints(bear.path, layout.waypoints);
    if (route) {
      const pose = walkAlong(route, clock.nowMs - clock.sinceMs);
      const p = bearTopLeft(pose);
      return { x: clamp(p.x, 0, maxX), y: clamp(p.y, 0, maxY), sitting: false, facing: pose.facing, walking: !pose.done };
    }
  }

  if (isSitting(bear.state)) {
    return {
      x: clamp(desk.gridX + (desk.widthCells - BEAR_CELLS) / 2, 0, maxX),
      y: clamp(desk.gridY + 1, 0, maxY),
      sitting: true,
    };
  }
  if (bear.state === "atAnchor" && bear.anchorId) {
    const node = standAt(anchorNode(bear.anchorId));
    if (node) return { ...node, sitting: false };
    const anchor = layout.objects.find((o) => o.id === bear.anchorId);
    if (anchor) {
      return {
        x: clamp(anchor.gridX + (anchor.widthCells - BEAR_CELLS) / 2, 0, maxX),
        y: clamp(anchor.gridY + anchor.heightCells - 1, 0, maxY),
        sitting: false,
      };
    }
  }
  const home = standAt(deskNode(bear.id));
  if (home) return { ...home, sitting: false };
  return {
    x: clamp(desk.gridX + (desk.widthCells - BEAR_CELLS) / 2, 0, maxX),
    y: clamp(desk.gridY + desk.heightCells, 0, maxY),
    sitting: false,
  };
}

/** The shared idle pictures (B09～B11): the same bear drawing for any bear, told apart by the name tag. */
const IDLE_POSE_BY_BEHAVIOR: Partial<Record<StudioObject["behavior"], { assetId: string; label: string }>> = {
  coffee: { assetId: "B09", label: "喝咖啡" },
  lounge: { assetId: "B10", label: "滑手機" },
  charge: { assetId: "B11", label: "充電" },
};

/**
 * The shared idle picture for a bear resting at a coffee, lounge or charge anchor, or null (it then uses its own
 * standing picture). Only a bear that has arrived (`atAnchor`) gets it; a walking bear still walks as itself.
 */
export function idlePoseFor(
  layout: StudioLayout,
  bear: { state: BearState; anchorId: string | null },
): { assetId: string; label: string } | null {
  if (bear.state !== "atAnchor" || !bear.anchorId) return null;
  const anchor = layout.objects.find((o) => o.id === bear.anchorId);
  return (anchor && IDLE_POSE_BY_BEHAVIOR[anchor.behavior]) || null;
}

const isBlocking = (o: { kind: StudioObject["kind"] }) => o.kind === "workstation" || o.kind === "interactiveAnchor";

/**
 * The workstation or anchor an object would land on if put at (gridX, gridY), or undefined. Mirrors the server rule
 * (StudioLayoutPlacement): only workstations and interactive anchors block each other; decorations never do.
 */
export function blockedBy(
  layout: StudioLayout,
  moving: StudioObject,
  gridX: number,
  gridY: number,
): StudioObject | undefined {
  if (!isBlocking(moving)) return undefined;
  return layout.objects.find(
    (o) =>
      o.id !== moving.id &&
      isBlocking(o) &&
      gridX < o.gridX + o.widthCells &&
      o.gridX < gridX + moving.widthCells &&
      gridY < o.gridY + o.heightCells &&
      o.gridY < gridY + moving.heightCells,
  );
}

export type BubbleTone = "attention" | "info" | "calm" | "ok";

export interface Bubble {
  text: string;
  tone: BubbleTone;
}

/** The speech bubble over a bear's head, or null for none. `names` resolves object and bear ids to display names. */
export function bubbleFor(
  bear: { state: BearState; anchorId: string | null; acknowledging: boolean },
  names: (id: string) => string | undefined,
  /** True for a workstation id: a bear walking to its own desk is going back to its seat, not to a rest spot. */
  isDesk: (id: string) => boolean = () => false,
  /** True while this bear's job is stopped at the approval lock: it is not "done", it waits for a person. */
  atApprovalLock = false,
): Bubble | null {
  if (bear.acknowledging) return { text: "收到！", tone: "ok" };
  switch (bear.state) {
    case "waitingReview":
      return atApprovalLock ? { text: "等你核准", tone: "attention" } : { text: "! 完成", tone: "attention" };
    case "walkingHandoff":
      return { text: `交給${(bear.anchorId && names(bear.anchorId)) || "下一位"}`, tone: "info" };
    case "walkingToAnchor":
      if (bear.anchorId && isDesk(bear.anchorId)) return { text: "回座位", tone: "info" };
      return { text: `前往${(bear.anchorId && names(bear.anchorId)) || "休息點"}`, tone: "info" };
    case "atAnchor":
      return { text: "休息中", tone: "calm" };
    default:
      return null;
  }
}

/**
 * The line a sender's desk shows while it is walking a job to someone: 「交給 圖文熊 中」. The receiver is the bear whose
 * desk the sender is walking to (`anchorId` of a `walkingHandoff` bear is that desk's object id). Null when no bear is
 * handing something over from this desk or the receiver cannot be named (then the desk says nothing rather than guess).
 */
export function deskHandoffLine(
  layout: StudioLayout,
  desk: StudioObject,
  bears: ReadonlyArray<{ id: string; name: string; state: BearState; anchorId: string | null }>,
): string | null {
  if (desk.kind !== "workstation" || !desk.assignedBotId) return null;
  const sender = bears.find((b) => b.id === desk.assignedBotId);
  if (!sender || sender.state !== "walkingHandoff" || !sender.anchorId) return null;
  const receiverDesk = layout.objects.find((o) => o.id === sender.anchorId && o.kind === "workstation");
  const receiver = bears.find((b) => b.id === receiverDesk?.assignedBotId);
  return receiver ? `交給${receiver.name}中` : null;
}

/** The cell an object lands on after being dragged by (dxPx, dyPx), given the on-screen size of one cell. */
export function dragTarget(
  origin: { gridX: number; gridY: number },
  dxPx: number,
  dyPx: number,
  cellPx: number,
): { gridX: number; gridY: number } {
  if (!(cellPx > 0)) return { gridX: origin.gridX, gridY: origin.gridY };
  return {
    gridX: origin.gridX + Math.round(dxPx / cellPx),
    gridY: origin.gridY + Math.round(dyPx / cellPx),
  };
}

export function fitsInGrid(
  gridX: number,
  gridY: number,
  obj: { widthCells: number; heightCells: number },
  layout: { columns: number; rows: number },
): boolean {
  return gridX >= 0 && gridY >= 0 && gridX + obj.widthCells <= layout.columns && gridY + obj.heightCells <= layout.rows;
}

/** The words for each bear state, used by the legend chips. */
export const BEAR_STATE_LABEL: Record<BearState, string> = {
  idle: "閒置",
  working: "工作中",
  waitingReview: "等待審核",
  walkingHandoff: "交接中",
  walkingToAnchor: "前往休息點",
  atAnchor: "休息中",
};

/**
 * The label of one bear's state. A bear walking to a workstation (its own desk, after a handoff) is going back to its
 * seat, so it says 「回座位」 and not 「前往休息點」; this is the same rule as the bubble's.
 */
export function stateLabelFor(
  bear: { state: BearState; anchorId: string | null },
  isDesk: (id: string) => boolean,
): string {
  if (bear.state === "walkingToAnchor" && bear.anchorId && isDesk(bear.anchorId)) return "回座位";
  return BEAR_STATE_LABEL[bear.state];
}

/** A test for a workstation's object id, from a layout. */
export function deskTest(layout: StudioLayout): (id: string) => boolean {
  const desks = new Set(layout.objects.filter((o) => o.kind === "workstation").map((o) => o.id));
  return (id) => desks.has(id);
}

/**
 * A desk's job label is centred over the desk and may be up to 130% as wide as it. Next to the left or right edge of the
 * floor that would be cut off, so the label is pinned to that edge of the desk instead.
 */
export function deskLabelEdge(layout: StudioLayout, at: { gridX: number }, o: StudioObject): "left" | "right" | null {
  const spill = o.widthCells * 0.15;
  if (at.gridX + o.widthCells + spill > layout.columns) return "right";
  if (at.gridX - spill < 0) return "left";
  return null;
}
