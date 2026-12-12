// Pure placement and grid math. Type-only imports so Node's test runner can load it as-is.
import type { BearState, StudioLayout, StudioObject } from "./../contracts";

/** A bear is drawn this many cells wide and tall. */
export const BEAR_CELLS = 3;

export interface Placement {
  /** Top-left cell, may be fractional to centre a bear on an object. */
  x: number;
  y: number;
  sitting: boolean;
}

const clamp = (v: number, lo: number, hi: number) => Math.max(lo, Math.min(hi, v));

const isSitting = (s: BearState) => s === "working" || s === "waitingReview";

export function deskOf(layout: StudioLayout, bearId: string): StudioObject | undefined {
  return layout.objects.find((o) => o.kind === "workstation" && o.assignedBotId === bearId);
}

/**
 * Where a bear is drawn. Working and waiting bears sit at their desk; idle and walking bears stand in front of it;
 * a bear resting at an anchor stands at that anchor. Walking itself is animated in P1-d, so here a walking bear
 * is shown at its desk with a speech bubble saying where it is going. Returns null if the bear has no desk.
 */
export function placeBear(
  layout: StudioLayout,
  bear: { id: string; state: BearState; anchorId: string | null },
): Placement | null {
  const desk = deskOf(layout, bear.id);
  if (!desk) return null;
  const maxX = layout.columns - BEAR_CELLS;
  const maxY = layout.rows - BEAR_CELLS;

  if (isSitting(bear.state)) {
    return {
      x: clamp(desk.gridX + (desk.widthCells - BEAR_CELLS) / 2, 0, maxX),
      y: clamp(desk.gridY + 1, 0, maxY),
      sitting: true,
    };
  }
  if (bear.state === "atAnchor" && bear.anchorId) {
    const anchor = layout.objects.find((o) => o.id === bear.anchorId);
    if (anchor) {
      return {
        x: clamp(anchor.gridX + (anchor.widthCells - BEAR_CELLS) / 2, 0, maxX),
        y: clamp(anchor.gridY + anchor.heightCells - 1, 0, maxY),
        sitting: false,
      };
    }
  }
  return {
    x: clamp(desk.gridX + (desk.widthCells - BEAR_CELLS) / 2, 0, maxX),
    y: clamp(desk.gridY + desk.heightCells, 0, maxY),
    sitting: false,
  };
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
): Bubble | null {
  if (bear.acknowledging) return { text: "收到！", tone: "ok" };
  switch (bear.state) {
    case "waitingReview":
      return { text: "! 完成", tone: "attention" };
    case "walkingHandoff":
      return { text: `交給${(bear.anchorId && names(bear.anchorId)) || "下一位"}`, tone: "info" };
    case "walkingToAnchor":
      return { text: `前往${(bear.anchorId && names(bear.anchorId)) || "休息點"}`, tone: "info" };
    case "atAnchor":
      return { text: "休息中", tone: "calm" };
    default:
      return null;
  }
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
