// Wire contracts shared with the C# Host. Keep field names and enum strings identical to
// src/VBear.Core (BearState, BearStateChanged, LayoutChanged, StudioLayout, ...) and to the
// "SignalR events" / "REST" tables in docs/ARCHITECTURE.md. JSON is camelCase; enums are camelCase strings.

export type BearState =
  | "idle"
  | "working"
  | "waitingReview"
  | "walkingHandoff"
  | "walkingToAnchor"
  | "atAnchor";

export type ObjectKind = "workstation" | "decoration" | "interactiveAnchor" | "hudWidget";
export type AnchorBehavior = "none" | "coffee" | "charge" | "lounge" | "inboxDropZone";

export interface StudioObject {
  id: string;
  name: string;
  kind: ObjectKind;
  behavior: AnchorBehavior;
  assetId: string;
  gridX: number;
  gridY: number;
  widthCells: number;
  heightCells: number;
  zIndex: number;
  assignedBotId: string | null;
}

export interface Waypoint {
  id: string;
  gridX: number;
  gridY: number;
  links: string[];
}

export interface StudioLayout {
  schemaVersion: number;
  columns: number;
  rows: number;
  revision: number;
  objects: StudioObject[];
  waypoints: Waypoint[];
}

/** GET /api/studio/bears (one entry per bear). */
export interface BearSummary {
  id: string;
  name: string;
  vColor: string;
  sittingAssetId: string;
  standingAssetId: string;
  state: BearState;
  stateSince: string; // ISO-8601 UTC
  /** Walking states only: where the bear is heading and the waypoint route, so a late-connecting window can place it. */
  anchorId: string | null;
  path: string[] | null;
}

// ---- SignalR (hub /hubs/studio, server -> client) ----

/** Client -> server hub calls. */
export const HubMethods = {
  /** `ReportVisibility(visible: boolean)`: whether this page is on screen. The server idles its timers when none is. */
  reportVisibility: "ReportVisibility",
} as const;

export const HubEvents = {
  heartbeat: "Heartbeat",
  layoutChanged: "LayoutChanged",
  bearStateChanged: "BearStateChanged",
  jobChanged: "JobChanged",
} as const;

export interface Heartbeat {
  sequence: number;
  utcTime: string;
}

/** `fromState` is null for the first report of a bear (a new client connecting). */
export interface BearStateChanged {
  bearId: string;
  state: BearState;
  fromState: BearState | null;
  anchorId: string | null;
  path: string[] | null; // waypoint ids, only for walking states
  utcTime: string;
}

/** Whole layout plus its revision; ignore an event whose revision is not newer than yours. */
export interface LayoutChanged {
  revision: number;
  layout: StudioLayout;
}

// ---- REST bodies ----

/** PUT /api/studio/objects/{id}/position */
export interface MoveObjectRequest {
  gridX: number;
  gridY: number;
}

/** One cell of GET /api/studio/hud. `value` is null when nothing can say; then show 「未知」. */
export interface HudMetric {
  id: string;
  label: string;
  value: string | null;
  source: string | null;
  asOf: string | null;
}

export interface HudSnapshot {
  metrics: HudMetric[];
}

/** GET /api/integrations/editkin. `unknown` means the probe could not finish; the UI says 「未知」, never a guess. */
export type EditkinStatus = "ready" | "outdated" | "notInstalled" | "unknown";

export interface EditkinState {
  status: EditkinStatus;
  version: string | null;
  missingTools: string[];
  toolCount: number | null;
  /** One plain zh-TW sentence from the server (no paths, no server output). */
  reason: string;
  checkedAt: string;
}

// ---- Jobs: feeding a video to a bear (GET/POST /api/jobs, SignalR JobChanged) ----

export type JobStatus = "queued" | "running" | "waitingReview" | "delivered" | "failed";

export interface JobArtifact {
  name: string;
  contentType: string;
  bytes: number;
  /** Same-origin URL a <video> can play (Range supported). Only artifacts the server registered are listed. */
  url: string;
}

export interface JobView {
  id: string;
  bearId: string;
  /** The upload's own file name. Shown as text only. */
  originalName: string;
  status: JobStatus;
  createdAt: string;
  updatedAt: string;
  error: string | null;
  artifacts: JobArtifact[];
}

/** Valid `behavior` values for POST /api/studio/custom-objects ("none" makes a decoration). */
export const UPLOAD_BEHAVIORS: { value: AnchorBehavior; label: string }[] = [
  { value: "coffee", label: "咖啡機（小熊會來喝咖啡）" },
  { value: "charge", label: "充電座（小熊會來充電）" },
  { value: "lounge", label: "休息區（小熊會來坐坐）" },
  { value: "none", label: "只是裝飾（不互動）" },
];

/** Every failed /api/studio and /api/dev call: a zh-TW message plus optional details. */
export interface ApiError {
  error: string;
  details?: string[] | null;
}

/** POST /api/dev/bears/{id}/state (Development only). */
export interface DevBearStateRequest {
  state: BearState;
  anchorId?: string | null;
  path?: string[] | null;
}

export const assetUrl = (assetId: string) => `/api/studio/assets/${encodeURIComponent(assetId)}`;
