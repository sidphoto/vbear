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
  handoffRequested: "HandoffRequested",
  handoffAcknowledged: "HandoffAcknowledged",
  guardBlocked: "GuardBlocked",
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
  /** One short extra line: for spend, the cap and how many runs were blocked; with no value, why it is unknown. */
  note?: string | null;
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

// ---- Runners: which kind of runner each bear uses (GET /api/runners) ----

export type RunnerKind = "fake" | "dryrun" | "real";

export interface RunnerBearLine {
  bearId: string;
  kind: RunnerKind;
  note: string;
}

export interface RunnerStatus {
  mode: RunnerKind;
  /** The sentence the server wants shown, e.g. 「真實執行器：停用」. */
  label: string;
  realEnabled: boolean;
  bears: RunnerBearLine[];
  /** A setting that could not be read, in one zh-TW sentence; null when all is fine. */
  problem: string | null;
}

// ---- Jobs: feeding a video to a bear (GET/POST /api/jobs, SignalR JobChanged) ----

export type JobStatus = "queued" | "running" | "awaitingApproval" | "waitingReview" | "delivered" | "failed" | "blocked" | "cancelled";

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
  /** editing | design | publish | support | archived. */
  stage: string;
  /** One entry per handoff, oldest first. `approvedBy` is always "human". */
  history: HandoffEntry[];
  /** Files of earlier bears the job still carries (same URL shape as artifacts). */
  inherited: InheritedArtifact[];
  /** Set once a human opened the approval lock. Always simulated: nothing is published. */
  approval: JobApproval | null;
  /** Only while `status` is awaitingApproval: send it back to POST /api/jobs/{id}/approve. */
  contentHash: string | null;
  /** What happened when the job was stopped, run again or given up (oldest first). Empty for a job that never was. */
  log: JobLogEntry[];
}

/**
 * `blocked` (the spend stop or approval lock said no), `retried` (重跑), `cancelled` (解除), `approved` (the lock was opened,
 * simulated) or `revoked` (收回核准). `detail` is the server's sentence.
 */
export interface JobLogEntry {
  kind: "blocked" | "retried" | "cancelled" | "approved" | "revoked" | string;
  utc: string;
  detail: string | null;
}

export interface HandoffEntry {
  from: string;
  to: string;
  utc: string;
  approvedBy: string;
}

export interface InheritedArtifact {
  fromBearId: string;
  name: string;
  contentType: string;
  bytes: number;
  url: string;
}

export interface JobApproval {
  utc: string;
  approvedBy: string;
  simulated: boolean;
  /** The one sentence every window uses: 「已核准（模擬，未實際發布）」. Never say 「已發布」. */
  label: string;
}

/** SignalR HandoffRequested: the sender has pressed 交付 and the receiver will start after the walk. */
export interface HandoffRequested {
  jobId: string;
  fromBearId: string;
  toBearId: string;
  utc: string;
}

/** SignalR HandoffAcknowledged: the job reached the receiver's desk; the receiver shows 「收到！」 for `durationMs`. Not sent for an archive. */
export interface HandoffAcknowledged {
  jobId: string;
  fromBearId: string;
  toBearId: string;
  utc: string;
  durationMs: number;
}

/** SignalR GuardBlocked: an approval lock closed or refused something (kind approval), or the spend stop blocked a run (kind spend). */
export interface GuardBlocked {
  jobId: string;
  reason: string;
  kind: "approval" | "spend";
}

/** GET /api/guard/spend. `totalNtd` null = unknown (damaged ledger); `capNtd` null = no cap set (show 「未設定」). */
export interface SpendSnapshot {
  date: string;
  totalNtd: number | null;
  capNtd: number | null;
  source: string;
  status: "ok" | "unknown";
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

// ---- Phase 3 (P3-c): what the design, publish and support bears write. Every one is simulated. ----

export type PublishPlatformId = "instagram" | "youtube" | "tiktok" | "threads";

export interface CarouselCard {
  title: string;
  body: string;
}

/** design-carousel.json */
export interface DesignCarousel {
  simulated: boolean;
  cards: CarouselCard[];
  note: string;
}

/** design-copy.json (editable while the design job waits for review). */
export interface DesignCopy {
  simulated: boolean;
  caption: string;
  hashtags: string[];
}

/** design-cover.json: where the cover picture came from. `placeholder` always comes with a reason. */
export interface DesignCoverInfo {
  frameSource: "ffmpeg" | "placeholder";
  ffmpegVersion: string | null;
  atSeconds: number | null;
  reason: string | null;
}

/** publish-draft.json (editable while the publish job waits at the approval lock). */
export interface PublishDraft {
  simulated: boolean;
  platforms: string[];
  suggestedAtUtc: string;
  copySummary: string;
}

export interface KeywordRule {
  keyword: string;
  scriptId: string;
}

export interface ReplyScript {
  id: string;
  title: string;
  steps: string[];
}

/** support-brief.json */
export interface SupportBrief {
  simulated: boolean;
  platforms: string[];
  rules: KeywordRule[];
  scripts: ReplyScript[];
  note: string;
}
