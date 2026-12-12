// Pure state logic for bears. No React, no runtime imports, so Node's test runner can load it as-is.
import type { BearState, BearStateChanged, BearSummary } from "./../contracts";

/** What a bear is doing right now, as last reported by REST or SignalR. */
export interface BearDynamic {
  state: BearState;
  /** Epoch milliseconds of when the state began (server clock). */
  sinceMs: number;
  sinceIso: string;
  /** Walking states: the anchor object id, or for `walkingHandoff` the receiving bear's id. */
  anchorId: string | null;
  path: string[] | null;
}

/** Fixed facts from GET /api/studio/bears. */
export type BearInfo = Omit<BearSummary, "state" | "stateSince" | "anchorId" | "path">;

export interface BearsModel {
  roster: BearInfo[] | null;
  dynamic: Record<string, BearDynamic>;
  /** bearId of the sender -> bearId of the receiver, while a handoff walk is under way. */
  handoffTarget: Record<string, string>;
  /** receiving bearId -> epoch ms until which "收到！" shows. */
  ackUntil: Record<string, number>;
}

export const ACK_MS = 3000;

export const emptyBearsModel = (): BearsModel => ({ roster: null, dynamic: {}, handoffTarget: {}, ackUntil: {} });

const parseMs = (iso: string): number => {
  const ms = Date.parse(iso);
  return Number.isNaN(ms) ? 0 : ms;
};

/**
 * Apply a BearStateChanged. An event older than what we already know is ignored, so a late-arriving
 * message can never move a bear backwards. Equal times are accepted (same data, or a quick follow-up).
 */
export function applyBearEvent(model: BearsModel, ev: BearStateChanged, nowMs: number): BearsModel {
  const sinceMs = parseMs(ev.utcTime);
  const prev = model.dynamic[ev.bearId];
  if (prev && sinceMs < prev.sinceMs) return model;

  const handoffTarget = { ...model.handoffTarget };
  const ackUntil = { ...model.ackUntil };
  if (ev.state === "walkingHandoff" && ev.anchorId) {
    handoffTarget[ev.bearId] = ev.anchorId;
  } else if (ev.state === "idle" && prev?.state === "walkingHandoff") {
    // The sender arrived: the receiving bear answers "收到！".
    const target = handoffTarget[ev.bearId];
    if (target) ackUntil[target] = nowMs + ACK_MS;
    delete handoffTarget[ev.bearId];
  } else if (ev.state !== "walkingHandoff") {
    delete handoffTarget[ev.bearId];
  }

  return {
    ...model,
    handoffTarget,
    ackUntil,
    dynamic: {
      ...model.dynamic,
      [ev.bearId]: { state: ev.state, sinceMs, sinceIso: ev.utcTime, anchorId: ev.anchorId, path: ev.path },
    },
  };
}

/**
 * Apply a REST snapshot. The roster (names, pictures) always comes from it. A bear's state is taken from it
 * only when it is strictly newer than what a push already told us, so a slow GET never overwrites a newer event.
 */
export function applyBearsSnapshot(model: BearsModel, list: BearSummary[]): BearsModel {
  const dynamic = { ...model.dynamic };
  for (const b of list) {
    const sinceMs = parseMs(b.stateSince);
    const known = dynamic[b.id];
    if (!known || sinceMs > known.sinceMs) {
      dynamic[b.id] = { state: b.state, sinceMs, sinceIso: b.stateSince, anchorId: b.anchorId ?? null, path: b.path ?? null };
      // An older server may not send the route; keep what a pushed event told us for the same state.
      if (known && known.state === b.state && !b.path) dynamic[b.id] = { ...dynamic[b.id], anchorId: known.anchorId, path: known.path };
    }
  }
  const roster: BearInfo[] = list.map(({ state: _s, stateSince: _t, anchorId: _a, path: _p, ...info }) => info);
  return { ...model, roster, dynamic };
}

export interface BearView extends BearInfo {
  state: BearState;
  stateSince: string;
  anchorId: string | null;
  path: string[] | null;
  /** "收到！" is showing for this bear. */
  acknowledging: boolean;
}

/** Roster merged with the dynamic state. A bear nobody reported on yet shows as idle (the boot state), never invented otherwise. */
export function bearViews(model: BearsModel, nowMs: number): BearView[] | null {
  if (!model.roster) return null;
  return model.roster.map((info) => {
    const d = model.dynamic[info.id];
    return {
      ...info,
      state: d?.state ?? "idle",
      stateSince: d?.sinceIso ?? "",
      anchorId: d?.anchorId ?? null,
      path: d?.path ?? null,
      acknowledging: (model.ackUntil[info.id] ?? 0) > nowMs,
    };
  });
}

/** Layout revisions only move forward. */
export function newerLayout<T extends { revision: number }>(current: T | null, incoming: T): T {
  return current && current.revision >= incoming.revision ? current : incoming;
}
