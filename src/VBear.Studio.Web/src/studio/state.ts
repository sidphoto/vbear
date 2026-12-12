// Pure state logic for bears. No React, no runtime imports, so Node's test runner can load it as-is.
import type { BearState, BearStateChanged, BearSummary } from "./../contracts";

/** What a bear is doing right now, as last reported by REST or SignalR. */
export interface BearDynamic {
  state: BearState;
  /** Epoch milliseconds of when the state began (server clock). */
  sinceMs: number;
  sinceIso: string;
  /** Walking states: the anchor object id; for `walkingHandoff` it is the receiver's desk (a workstation object id). */
  anchorId: string | null;
  path: string[] | null;
}

/** Fixed facts from GET /api/studio/bears. */
export type BearInfo = Omit<BearSummary, "state" | "stateSince" | "anchorId" | "path">;

export interface BearsModel {
  roster: BearInfo[] | null;
  dynamic: Record<string, BearDynamic>;
  /** bearId of the sender -> the receiver's desk object id, while a handoff walk is under way. */
  handoffTarget: Record<string, string>;
  /** receiving bearId -> epoch ms until which "收到！" shows. */
  ackUntil: Record<string, number>;
}

/** How long 「收到！」 shows when the server did not say (it says 2000 in HandoffAcknowledged). */
export const ACK_MS = 2000;

export const emptyBearsModel = (): BearsModel => ({ roster: null, dynamic: {}, handoffTarget: {}, ackUntil: {} });

const parseMs = (iso: string): number => {
  const ms = Date.parse(iso);
  return Number.isNaN(ms) ? 0 : ms;
};

/**
 * Apply a BearStateChanged. An event older than what we already know is ignored, so a late-arriving
 * message can never move a bear backwards. Equal times are accepted (same data, or a quick follow-up).
 */
export function applyBearEvent(model: BearsModel, ev: BearStateChanged, _nowMs?: number): BearsModel {
  const sinceMs = parseMs(ev.utcTime);
  const prev = model.dynamic[ev.bearId];
  if (prev && sinceMs < prev.sinceMs) return model;

  const handoffTarget = { ...model.handoffTarget };
  if (ev.state === "walkingHandoff" && ev.anchorId) {
    handoffTarget[ev.bearId] = ev.anchorId;
  } else if (ev.state !== "walkingHandoff") {
    delete handoffTarget[ev.bearId];
  }

  return {
    ...model,
    handoffTarget,
    dynamic: {
      ...model.dynamic,
      [ev.bearId]: { state: ev.state, sinceMs, sinceIso: ev.utcTime, anchorId: ev.anchorId, path: ev.path },
    },
  };
}

/**
 * The server says the job reached the receiver: its bear shows 「收到！」 until `durationMs` from now. The bubble is timed
 * from when this window got the message (a window that connects later simply never sees it), and a later ack for the same
 * bear only ever extends it.
 */
export function applyHandoffAck(model: BearsModel, ack: { toBearId: string; durationMs: number }, nowMs: number): BearsModel {
  const ms = Number.isFinite(ack.durationMs) && ack.durationMs > 0 ? ack.durationMs : ACK_MS;
  const until = Math.max(model.ackUntil[ack.toBearId] ?? 0, nowMs + ms);
  return { ...model, ackUntil: { ...model.ackUntil, [ack.toBearId]: until } };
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
