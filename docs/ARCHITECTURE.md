# VBear 2.0 architecture (Phase 1: core contracts)

```
 Photino native window (WKWebView)
          |  loads http://127.0.0.1:<free port>/
          v
 VBear.Host  --  ASP.NET Core Minimal API + SignalR
   GET /api/health, /api/studio/*        (REST, see below)
   hub /hubs/studio  --Heartbeat / LayoutChanged / BearStateChanged / JobChanged / HandoffRequested / HandoffAcknowledged / GuardBlocked-->  VBear.Studio.Web (React 19)
   static files: Studio.Web build output (src/VBear.Studio.Web/dist, or wwwroot next to the binary)
```

| Project | Role |
| --- | --- |
| `src/VBear.Core` | Shared contracts and pure logic: `Heartbeat`; `Studio/` (`StudioObject`, `StudioLayout`, validator, default layout, events); `Bears/` (`BearDefinition`, `BearState`, `BearStateMachine`, `BearRoster`) |
| `src/VBear.Mcp` | External MCP client side (Editkin etc.). Placeholder; Phase 2 |
| `src/VBear.Agents` | Job orchestration: `Orchestrator` (a `Channel<T>` queue, one job at a time), `IAgentRunner`, `FakeEditorRunner` (copies the input to the preview; no AI, no cost) |
| `src/VBear.Data` | Persistence: `StudioLayoutStore` (`$VBEAR2_HOME/studio-layout.json`), `StudioLayoutService`, `StudioAssetCatalog` (asset id to file) |
| `src/VBear.Host` | Entry point: Kestrel, SignalR hub, Photino window. `--headless` or `VBEAR_HEADLESS=1` skips the window |
| `src/VBear.Studio.Web` | TypeScript + React 19 + Vite UI; talks to the hub with `@microsoft/signalr` |
| `tests/*` | xunit: Core, Data, Mcp, and Host (TestServer + real SignalR client) |

## Run

```sh
cd src/VBear.Studio.Web && npm install --ignore-scripts && npm run build   # produces dist/
cd ../.. && dotnet run --project src/VBear.Host                             # opens the window
dotnet test VBear.sln
```

Frontend dev with hot reload: `dotnet run --project src/VBear.Host -- --headless --urls http://127.0.0.1:5080`, then `npm run dev` (Vite proxies `/hubs` and `/api` to 5080).

## Studio data and REST

User data lives in `$VBEAR2_HOME` (default `~/.vbear2`, never the v1 `~/.vbear`). Tests always point it at a temp folder.

- `studio-layout.json`: the office layout (24x14 grid, objects, waypoints, `revision`). Missing file: the built-in "自媒體創作軍團" layout (4 workstations, coffee, charger, sofa, plant). Writes go to a temp file and are renamed over the target. A file that cannot be parsed or fails validation is renamed `studio-layout.json.corrupt-<utc time>` (kept, never overwritten), a zh-TW warning is logged, and the default is used.
- JSON everywhere (file, REST, SignalR): camelCase, enums as camelCase strings (`"workstation"`, `"waitingReview"`).

| Method and path | Result |
| --- | --- |
| `GET /api/studio/layout` | `StudioLayout` |
| `PUT /api/studio/objects/{id}/position` body `{gridX, gridY}` | 200 with the new `StudioLayout` (revision + 1, saved, `LayoutChanged` pushed). 400 `ApiError` (zh-TW) for a bad body or a position outside the grid; 404 for an unknown object |
| `POST /api/studio/custom-objects` multipart `file`, `name?`, `behavior` (`coffee`/`charge`/`lounge`/`none`), `widthCells`, `heightCells` (1–8) | 201 with the new `StudioLayout` (revision + 1, saved, `LayoutChanged` pushed). Only PNG or WebP, at most 10 MB, 1–4096 px: the extension must be `.png`/`.webp` **and** the bytes must be that format (magic bytes, IHDR/IEND or RIFF/WEBP chunks); SVG and anything else is 400 (zh-TW). 403 when `Origin` is not loopback; 413 over the limit; 415 not multipart; 409 when the layout refuses (the stored file is discarded). The file is kept as `$VBEAR2_HOME/assets/custom/custom-<12 hex>.png|webp` |
| `GET /api/studio/hud` | `HudSnapshot { metrics: [{id,label,value,source,asOf,note}] }` for 今日花費, 模型配額, KPI. A value is shown only when it also has a `source`. Only 今日花費 has one (P3-d, `SpendHudSource`: value `NT$<total>`, source 「本機帳本」, `note` = `上限 NT$<cap>` or `上限未設定`, plus `・N 項被擋`); 模型配額 and KPI have no source and stay 「未知」 |
| `POST /api/jobs?bear=editor-bear&name=<file>` raw body = the file (`application/octet-stream`) | 201 with a `JobView` (status `queued`). Streamed to `$VBEAR2_HOME/jobs/<id>/input/source.mp4|mov` (the client's file name is only shown, never used as a path). Only `.mp4`/`.mov`, and the first bytes must be an MP4/MOV (`ftyp`, or classic QuickTime atoms for `.mov`): 415 otherwise. Size limit `Studio:Jobs:MaxUploadBytes` (default 2 GiB) checked on `Content-Length` and while streaming: 413. 400 for an empty body or a bear that takes no videos; 404 unknown bear; 403 when `Origin` is not loopback |
| `GET /api/jobs[?bear=]` | The 20 newest `JobView`s, newest first |
| `GET /api/jobs/{id}` | `JobView { id, bearId, originalName, status, createdAt, updatedAt, error, artifacts: [{name, contentType, bytes, url}], stage, history: [{from, to, utc, approvedBy}], inherited: [{fromBearId, name, contentType, bytes, url}], approval: {utc, approvedBy, simulated, label} \| null, contentHash \| null }`; `bearId` is the bear that holds the job now; `contentHash` is set only while `awaitingApproval`; 404 for an unknown or malformed id |
| `GET /api/jobs/{id}/artifacts/{name}` | The file of an artifact **registered on that job** (name `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`, no `..`; size must still equal the registered size; real-path and symlink checks on every folder level). Range requests supported; `nosniff` and a restrictive CSP. 404 for anything else |
| `POST /api/jobs/{id}/deliver` body `{toBearId}` | Hands a reviewed job to the next bear along the handoff graph. 202 with the `JobView` (status `queued`, held by the receiver; the receiver starts after `Studio:Jobs:HandoffDelayMs`); 400 for a missing body/`toBearId` or a target that is not an edge of the graph; 403 for a non-loopback `Origin`; 404 unknown job; 409 unless the job is `waitingReview` (so: not while it waits at the approval lock, not once blocked/failed/delivered) |
| `POST /api/jobs/{id}/approve` body `{confirm: true, contentHash}` | The approval lock. 200 with the `JobView` (back to `waitingReview`, `approval.simulated = true`, one new file `publish-plan.json`); 400 unless `confirm` is exactly `true`; 403 non-loopback `Origin`; 404 unknown job; 409 when the job is not `awaitingApproval`, the hash is missing/different, a registered file changed on disk since, or there is no draft. A refused hash also sends `GuardBlocked(approval)` |
| `POST /api/jobs/{id}/revoke` body `{confirm: true}` | Takes back an approval that has not been handed on yet (P4-b). 200 with the `JobView` (back to `awaitingApproval`, `approval` null, `publish-plan.json` renamed to `publish-plan.revoked-<utc>.json`, log entry `revoked`). 400 without `confirm`; 403 foreign Origin; 404; 409 when the job is not an approved publish job still held by the publish bear (handed on, archived, never approved) or the plan file is not what was registered |
| `GET /api/guard/spend` | `SpendSnapshot { date, totalNtd, capNtd, source, status }`. `totalNtd` null + `status: "unknown"` = damaged ledger; `capNtd` null = `Studio:Guard:DailySpendCap` not set (show 「未設定」). `source` is 「本機帳本」 |
| `GET /api/studio/bears` | `BearSummary[]` (id, name, vColor, sittingAssetId, standingAssetId, state, stateSince, anchorId, path). `anchorId` and `path` are set only while a bear is walking or at an anchor, so a late-connecting window can place it; otherwise null |
| `GET /api/integrations/editkin[?refresh=1]` | `{ status: ready\|outdated\|notInstalled\|unknown, version, missingTools[], toolCount, reason, checkedAt }`. Read-only probe of the installed Editkin, cached 60 s; non-loopback `Origin` gets 403. See `docs/EDITKIN-INTEGRATION.md` |
| `GET /api/studio/assets/{assetId}` | The picture for a manifest-registered asset id, 404 otherwise. Id must match `[A-Za-z0-9_-]{1,64}`; files must stay inside `assets/studio` (symlinks resolved); PNG magic bytes are checked; `nosniff` and a restrictive CSP are sent; `Cache-Control: no-cache` |
| `POST /api/dev/bears/{id}/state` body `{state, anchorId?, path?}` | **Development only** (not mapped, so 404, in any other environment). 200 with the `BearStateChanged`; 400 unknown state; 404 unknown bear; 409 illegal transition (message lists the legal next states) |

### Assets

`assets/studio/manifest.json` registers each asset id with candidate files in priority order. Every id lists `builtin/keyed/<id>.png` (cut-out art) first and `placeholder/<id>.svg` second, so dropping real art into `builtin/keyed/` replaces the placeholder on the next request, with no code change. `builtin/raw/` (unprocessed generations) is never served. Asset ids: bears `B01`–`B08` (sitting/standing pairs, see below), furniture `desk`, `sofa`, `coffee`, `charger`, `plant`. The folder is found through `Studio:AssetsRoot` or by walking up from the binary to the nearest `assets/studio/manifest.json`.

`builtin/keyed/B01–B08.png` are produced from `builtin/raw/` by `dotnet run --project tools/VBear.AssetTool -c Release -- install` (provenance and sha256 in `builtin/SOURCES.md`). The `install` command writes only `keyed/` and `report.json`, refuses any keyed folder that is, contains or links into `raw/`, rejects `--low` above 65, and removes screen-colour spill from edge pixels.

| Bear | id | sitting | standing |
| --- | --- | --- | --- |
| 剪輯熊 | `editor-bear` | `B01` | `B02` |
| 圖文熊 | `design-bear` | `B03` | `B04` |
| 發布熊 | `publish-bear` | `B05` | `B06` |
| 客服熊 | `support-bear` | `B07` | `B08` |

### Bear state machine

States: `idle`, `working`, `waitingReview`, `walkingHandoff`, `walkingToAnchor`, `atAnchor`. Every bear starts `idle`. An illegal move throws (`InvalidBearTransitionException`); the dev endpoint reports it as 409.

| From | May go to |
| --- | --- |
| `idle` | `working`, `walkingToAnchor`, `walkingHandoff` |
| `working` | `waitingReview`, `idle` |
| `waitingReview` | `walkingHandoff`, `working`, `idle` |
| `walkingHandoff` | `idle`, `walkingToAnchor` |
| `walkingToAnchor` | `atAnchor`, `idle`, `working`, `waitingReview` |
| `atAnchor` | `idle`, `working`, `walkingToAnchor` |

### SignalR events

Hub `/hubs/studio`. Server to client events below; the only client-to-server method is `ReportVisibility(bool)` (is this page on screen; see Idle behaviour). C# records live in `src/VBear.Core`; the TypeScript mirror is `src/VBear.Studio.Web/src/contracts.ts`. Field names must match.

| Event | Payload (C# record) | When |
| --- | --- | --- |
| `Heartbeat` | `Heartbeat { sequence, utcTime }` | every `Studio:HeartbeatIntervalMs` (1 s) |
| `LayoutChanged` | `LayoutChanged { revision, layout }` (whole `StudioLayout`) | after a saved layout change. Ignore an event whose `revision` is not newer than yours |
| `BearStateChanged` | `BearStateChanged { bearId, state, fromState, anchorId, path, utcTime }` | a bear changed state; also sent to one client right after it connects, once per bear, with `fromState: null` (this is how every client learns the boot state, all `idle`). `anchorId` and `path` (waypoint ids) are set only for walking states and `atAnchor` |
| `JobChanged` | `JobView` | a job was created or changed state (queued, running, awaitingApproval, waitingReview, delivered, failed, blocked, cancelled). The client keeps the copy with the newer `updatedAt` (same instant: the one further along); after (re)connecting it reads `GET /api/jobs` once |
| `HandoffRequested` | `HandoffRequested { jobId, fromBearId, toBearId, utc }` (`VBear.Core.Handoff`) | a human pressed 交付 and the server accepted it. Only announces the request; the walk starts when the job reaches the front of the queue (see below) |
| `HandoffAcknowledged` | `HandoffAcknowledged { jobId, fromBearId, toBearId, utc, durationMs }` (`VBear.Core.Handoff`) | the job reached the receiver's desk: the receiver shows 「收到！」 for `durationMs` (2000). Not sent for an archive. The window hides the bubble itself after `durationMs` from when it received the event; a window that connects during the 2 s simply does not show it |
| `GuardBlocked` | `GuardBlocked { jobId, reason, kind }`, `kind` = `approval` \| `spend` | `approval`: a publish job reached the lock, or an approval was refused (wrong hash, changed content). `spend`: the spend stop blocked a run (the job is `blocked`, `reason` is in zh-TW) |

### Handoff, approval lock and spend stop (P3-a)

One job moves along the line editor → design → publish → support → archive; it is the same job id all the way, so `bearId` in a `JobView` is the *holder*. C# lives in `VBear.Core/Handoff` (rules), `VBear.Data/Guard` (ledger), `VBear.Agents` (`Orchestrator`, `ApprovalService`, `FakePassThroughRunner`). Nothing here talks to a network, a platform or a paid AI: every runner is a `Fake*Runner` that costs NT$ 0.

- **HandoffGraph** (`HandoffGraph.cs`): the only edges are editor→design, editor→publish, design→publish, publish→support, support→archive. Everything else (including back, to itself, or from the archive) is refused: `IsAllowed` is false, the endpoint answers 400. `BearRole` says what each bear accepts and produces, and which bear needs approval (only publish; an unknown bear counts as needing it).
- **Handoff** (`JobRules.Handoff`): only from `waitingReview`. The previous bear's artifacts become `inherited` references (the files stay in the same job folder, nothing is copied), `artifacts` is emptied for the receiver's own output, and a `HandoffEntry(from, to, utc, "human")` is appended. A handoff to `archive` makes the job `delivered`, stage `archived`. The receiver starts after `Studio:Jobs:HandoffDelayMs` (default 1500, a `TimeProvider` delay; P3-b replaces it with the real walk). `job.json` written before P3-a still loads (missing fields default: holder = `bearId`, no history, no approval).
- **Approval lock** (`ApprovalGate`, `ApprovalService`): a publish-bear job ends in `awaitingApproval`, never in `waitingReview`; the state table (`JobRules.Transition`) refuses Running→WaitingReview for it and AwaitingApproval→WaitingReview unless an `ApprovalRecord` by `"human"` is attached. The only way through is `POST /api/jobs/{id}/approve` with `confirm: true` and the `contentHash` (SHA-256 over job id, holder, original name and every inherited/own artifact's name, size and hash) the page was shown; the service recomputes it and also re-hashes the files on disk. After approval exactly one file is written, `publish-plan.json` (platforms, time, copy summary; `simulated: true`), and the job says 「已核准（模擬，未實際發布）」 (`ApprovalGate.SimulatedLabel`). No window may say 「已發布」. There is no automatic or bulk approval.
- **SpendGuard** (`SpendGuard.cs`): before every run the orchestrator asks the runner for `EstimateCostNtd` and the guard decides, in this order: estimate null or negative → block; ledger unreadable → block anything above 0; estimate 0 → allow and record 0; `Studio:Guard:DailySpendCap` not set → block; running total + estimate above the cap → block; otherwise allow and record. A blocked job is `blocked` with a zh-TW reason and `GuardBlocked(spend)`; since P4-a a human can retry or cancel it (see below). The ledger is `$VBEAR2_HOME/ledger/spend-<yyyy-MM-dd>.json` (local calendar day), written atomically; a file that cannot be parsed or makes no sense is renamed `.corrupt-<utc>` (kept), that day becomes "unknown" and everything above 0 is blocked.
- Settings: `Studio:Guard:DailySpendCap` (NT$, default not set), `Studio:Jobs:HandoffDelayMs` (default 1500).

### Waypoints, idle behaviour, custom objects, HUD (P1-d)

- **Waypoint graph** (`VBear.Core/Studio/WaypointGraphBuilder`, `WaypointGraph`): a waypoint is the cell under a bear's feet. The graph is derived from the objects, not hand-edited: one `desk-<bearId>` node in front of each desk, one `anchor-<objectId>` node in front of each interactive anchor, and `hall-<x>` nodes along one corridor row; desk and anchor nodes join the corridor. It is rebuilt on every move or add, and on load (older files get a fresh graph). Shortest path is **Dijkstra** on this graph (no grid A*), ties broken by node id so a path is deterministic.
- **Idle behaviour** (`BearBehaviorEngine` in Core, `BearBehaviorService` in Host): a bear that has been `idle` for more than `Studio:IdleWanderSeconds` (30 s, measured with `TimeProvider`) picks the interactive anchor it visited least recently (then nearest, then id), never one another bear holds, and the server pushes `BearStateChanged` `walkingToAnchor` with `anchorId` and `path`, then `atAnchor` after the walk time, then (after `Studio:AnchorDwellSeconds`, 20 s) a walk back to the desk and `idle`. Walk time is path length / 3 cells per second (`BehaviorOptions.WalkCellsPerSecond`; `walk.ts` `WALK_CELLS_PER_SECOND` must equal it). A plan is dropped if anything else changed the bear's state. No anchor: try again after the same wait. `Studio:WanderEnabled=false` turns it off.
- **Front end motion**: `studio/walk.ts` turns `path` plus the time since `stateSince` into a position, so every window computes the same spot; `OfficeCanvas` runs an animation frame only while a bear is walking (the browser pauses frames for a hidden page). A client that connects mid-walk is sent the bear's current anchor and path in its first snapshot (`Snapshot()` carries `anchorId` and `path`), so it places the bear on its route at once. The bear picture is never mirrored (the shirt number is in the picture and would read backwards).
- **Visibility**: `StudioProvider` calls `ReportVisibility` after connecting, after a reconnect and on `visibilitychange`. `ClientVisibility` keeps it per connection; with no visible client the behaviour loop ticks every `Studio:HiddenTickMs` (10 s) instead of `Studio:VisibleTickMs` (1 s). A newly visible client wakes the loop at once.
- **Custom objects** (`VBear.Data/Studio/CustomImage`, `CustomAssetStore`, `StudioLayoutService.AddCustomObject`): ids are server-made (`custom-<12 hex>` asset, `obj-<12 hex>` object), the name only labels the object, files are re-verified on every read and symlinks refused, at most 50 custom objects. Behaviour `none` becomes a decoration; any other behaviour becomes an `interactiveAnchor` with that `AnchorBehavior`. It is put on the first free spot below the corridor row and can then be dragged like any object. `GET /api/studio/assets/{id}` serves `custom-*` ids from this store with the same headers as built-in assets.
- **Overlap rule (decision)**: workstations and interactive anchors are *blocking* and cannot overlap each other (move and add are refused with a zh-TW 400; the front end shows the red ghost and reverts). Decorations and HUD widgets overlap freely. Reasons: a bear's stand point is the cell in front of its desk or anchor, so two overlapping blocking objects would make that point ambiguous or hidden under the other object; decorations carry no stand point, and forbidding them would only make a crowded office harder to arrange. Layout files that already contain overlaps still load (validation does not check overlap), so nothing a user saved is lost.
- **HUD** (`Host/Hud.cs`): `IHudMetricSource` is the extension point; with none registered every cell is 「未知」/「尚無資料來源」. Since P3-d `SpendHudSource` (registered first) reads the SpendGuard ledger for 今日花費 (see the P3-d section); an unreadable ledger gives value null, no source and a note 「帳本讀不到或曾損毀，今天的累計未知」, never 0. The front end also shows 「未知」 when the request fails and polls every 30 s.

### Front end (P1-c)

`src/VBear.Studio.Web/src`: `main.tsx` wraps `App` in `StudioProvider`, which owns the **single** `/hubs/studio` connection (`useStudio` and `useHeartbeat` are thin readers of its context). Pure logic lives in `studio/` and is covered by `npm test` (Node built-in `node --test`, no extra packages):

| File | Role |
| --- | --- |
| `studio/state.ts` | reducers for bear state and layout: `applyBearEvent`, `applyBearsSnapshot`, `newerLayout`, handoff ack (`applyHandoffAck`: 「收到！」 for the 2 s the server names) |
| `studio/placement.ts` | where a bear stands for each state (waypoint based, walking along `path`), bubble text, drag target cell, grid bounds, `blockedBy` (mirror of the server overlap rule) |
| `studio/walk.ts` | route points and walking position by elapsed time at 3 cells/s |
| `studio/Hud.tsx`, `studio/UploadPanel.tsx` | top HUD (3 cells) and the edit-mode upload form |
| `studio/api.ts` | `moveObject` (`PUT /api/studio/objects/{id}/position`, never throws, zh-TW error and revert), `loadStudio`, `uploadCustomObject` / `checkUploadFile` and `loadHud` / `hudCellText` |
| `studio/OfficeCanvas.tsx` | the 24x14 floor: percentage-positioned elements inside a container-query box, so it scales with the window; pointer-event drag in edit mode |

Race rule: a `BearStateChanged` event applies when its `utcTime` is not older than the current state; the REST snapshot (loaded after connect and after every reconnect; it carries `anchorId` and `path` as well, so a bear that is mid-walk can be placed) only replaces a bear's state when it is strictly newer, so a snapshot that arrives late never overwrites a newer pushed event. A layout replaces the current one only when its `revision` is newer. All object and bear images come from `/api/studio/assets/{assetId}`. For `walkingHandoff` `anchorId` is the receiver's desk (a workstation object id) and `path` the route of waypoint ids; the front end names the receiver from the bear assigned to that desk (display only).

## Exit codes and port fallback

`VBear.Host` (`HostStartup`) returns a fixed exit code; failures print one zh-TW line to stderr, never a stack trace.

| Code | Meaning |
| --- | --- |
| 0 | Normal exit |
| 2 | A listen address would expose the Host beyond `127.0.0.1` (fail closed; nothing was bound) |
| 3 | Could not bind a loopback address: the port is busy and the fallback failed too, or another bind error (e.g. permission) |

If the configured port is busy (`dotnet run` uses 5248 from `launchSettings.json`), the Host retries once on `http://127.0.0.1:0` (a free port chosen by the OS), prints `5248 埠已被佔用，改用 127.0.0.1:<實際埠>` to stdout, and the window loads the real URL. The fallback is checked by `LoopbackPolicy` before and after binding. To pick a port yourself: `--urls http://127.0.0.1:<port>`.

## Rules

- The Host listens on `127.0.0.1` only (`LoopbackPolicy`). `ASPNETCORE_URLS`, `--urls`, settings, `http_ports`/`https_ports` or a Kestrel endpoint on any other host make it refuse to start (exit code 2, see Exit codes above). `AllowedHosts` is `127.0.0.1;localhost`.
- Editkin is reached only through its external MCP server; its source is never embedded (GPL).
- No OpenMausBot `enterprise/` code, trademarks or mascots.
- Packages follow `docs/DEPENDENCIES.md`; adding one needs approval first.

### The handoff walk (P3-b)

`HandoffChoreographer` (`VBear.Core/Handoff`) moves the two bears through the state table; the orchestrator (one sequential queue, so first come first served) calls it through `IOrchestratorSink`:

1. `HandoffDepartedAsync` (when the job reaches the front of the queue): waits (on the `TimeProvider`, at most 60 s) while the receiver or the sender is `working`, in `walkingHandoff` or still walking home from an earlier handoff, so nobody is ever interrupted. A bear that is wandering (`walkingToAnchor` / `atAnchor`) is called back to `idle` with `TryTransitionIf`. Then the sender goes `walkingHandoff` with `anchorId` = the receiver's desk and `path` = the shortest route of the `WaypointGraph` from `desk-<sender>` to `desk-<receiver>`; the walk lasts route length ÷ 3 cells/s (same constant as `walk.ts`). No desk or no route: no walk, the handoff just arrives.
2. The orchestrator waits that long on the clock (`Studio:Jobs:HandoffDelayMs`, when set, replaces the route time; tests use 0).
3. `HandoffArrivedAsync`: `HandoffAcknowledged` is published (not for the archive), the sender turns to `walkingToAnchor` (`anchorId` = its own desk, the route reversed) and, after the walk home on its own timer, goes `waitingReview` if it still holds finished work and `idle` otherwise. The receiver starts working at once, it does not wait for the sender to be back.

Front end: the bear is drawn from `path` and `stateSince` (`walkAlong`), carries a 📁 while `walkingHandoff`, the sender's desk label reads 「交給圖文熊中」, the receiver jumps and says 「收到！」, the walk home says 「回座位」. A window that connects mid-walk gets `path`, `anchorId` and `stateSince` from the snapshot and draws the bear at the right place.

### Fake runners, text edits and the four workbenches (P3-c)

Every bear now has its own fake runner (`VBear.Agents`). All of them are offline, cost 0 and mark their output `simulated: true`; none calls an AI, a social platform or ffmpeg.

| Bear | Runner | Writes (in the job's `output/`) |
| --- | --- | --- |
| editor | `FakeEditorRunner` (unchanged) | `preview.mp4` |
| design | `FakeDesignRunner` | `design-cover.png` (a real frame of the video when a local ffmpeg can take one, otherwise the generated placeholder captioned 「模擬封面：佔位圖，不是影片的畫面」), `design-carousel.json` (3 cards), `design-copy.json` (caption + hashtags, the file name is only text), `design-cover.json` (where the cover came from, P4-c) |
| publish | `FakePublishRunner` | `publish-draft.json` (platforms, suggested time, copy summary taken from the design copy when there is one); then stops at `awaitingApproval`. After a human approval the only extra file is `publish-plan.json` |
| support | `FakeSupportRunner` | `support-brief.json` (keyword rules + reply scripts); the job ends `waitingReview`, and the human 「歸檔」 click archives it |

`FakePassThroughRunner` is no longer registered (a few tests still use it). File names written by a runner are constants or fixed templates; `RunnerFiles` refuses anything that is not a plain file name, so an upload's name can never choose a path.

**`PUT /api/jobs/{id}/artifacts/{name}`** (`ArtifactEditService`): the only way to change a bear's text. Same-origin only (403), body at most 64 KB (413), unreadable or invalid text 400, unknown job 404, wrong state 409 (`design-copy.json` only while the design bear's job is `waitingReview`; `publish-draft.json` only while it is `awaitingApproval`; any other name is refused). It rewrites the file atomically, re-registers its size and sha256 on the job, and answers with the `JobView`, so the **`contentHash` changes with the text** and an approval always covers exactly what was saved. Text rules live in `TextRules` (`VBear.Core/Handoff/BearPackages.cs`) and are mirrored in `workbenches/data.ts` for a quick check before sending; the server has the last word.

Front end, `src/workbenches/` (the editor workbench moved here from `studio/`):

| File | Role |
| --- | --- |
| `registry.ts`, `WorkbenchHost.tsx` | which bears have a workbench and its title; the host picks the component by bear id. A click on a bear calls `onOpenWorkbench(bearId)`; file drop stays editor-only |
| `WorkbenchFrame.tsx`, `DeliverControl.tsx`, `useArtifact.ts` | shared modal frame (Escape, focus), the 「交付下一位」 control (edges from `HandoffGraph`, mirrored in `jobs.ts`), and a small hook that loads one JSON artifact |
| `EditorWorkbench.tsx`, `DesignWorkbench.tsx`, `PublishWorkbench.tsx`, `SupportWorkbench.tsx` | the four workbenches. Design: cover, cards, editable caption and hashtags (save disabled while unchanged or invalid). Publish: platform checkboxes, schedule time (the viewer's time zone), editable summary, the red 「核准發布（模擬）」 button, and the sentence 「不會真的發出去」. Support: rules list and script preview |
| `data.ts` | pure transforms (parsers, hashtags, time conversion, dirty/problem checks, `approveGate`), tested by `tests/workbenches.test.ts` |

The approve button is on only when the job is at the lock, has a `contentHash`, and has no unsaved edits. It sends `POST /api/jobs/{id}/approve` with `confirm: true` and that hash; a stale hash gets 409 and the window says so. Everything fake is labelled 「模擬」; the result text is 「已核准（模擬，未實際發布）」, never 「已發布」.

### End to end, spend HUD and the whole REST surface (P3-d)

Phase 3 acceptance: the self-media line runs from an uploaded mp4 to the archive and stops at the human approval lock before anything is "published" (a simulated plan file only). `tests/VBear.Host.Tests/EndToEndTests.cs` runs it through `WebApplicationFactory` plus a real SignalR client and checks the order of events:

| Step (human action) | Events seen, in this order |
| --- | --- |
| upload mp4 to the editor bear | `JobChanged editor running` → `JobChanged editor waitingReview` |
| 交付 → design | `HandoffRequested editor>design` → `HandoffAcknowledged design` → `JobChanged design running` → `waitingReview` |
| (optional) `PUT` the copy | no event; the artifact is re-registered, so `contentHash` changes |
| 交付 → publish | `HandoffRequested design>publish` → `HandoffAcknowledged publish` → `running` → `awaitingApproval` → `GuardBlocked kind=approval`. At this point there is **no** `publish-plan.json`; deliver to support is 409; a wrong hash is 409 |
| `approve` with the current hash | `JobChanged publish waitingReview` (approval attached, `simulated: true`); only now `publish-plan.json` exists |
| 交付 → support | `HandoffRequested publish>support` → `HandoffAcknowledged support` → `running` → `waitingReview` |
| 交付 → archive | `HandoffRequested support>archive` → `JobChanged delivered` (stage `archived`; no acknowledgement for an archive). History holds four `human` entries; the ledger holds four entries, all NT$0 |

Spend stop end to end: with `Studio:Guard:DailySpendCap = 0` and a test runner that estimates NT$5, the design handoff ends `JobChanged design blocked` → `GuardBlocked kind=spend`, the runner never runs, the next deliver is 409 and the HUD says 上限 NT$0・1 項被擋. A damaged ledger makes the HUD say 「未知」 (not 0) and blocks every costly run.

**`SpendHudSource`** (`VBear.Host`, an `IHudMetricSource`, metric id `spendToday`): reads the same `SpendGuard` snapshot as `GET /api/guard/spend`, so the HUD and the guard cannot disagree. The front end (`Hud.tsx`) reloads when any job's status changes (`refreshKey`) as well as every 30 s, and `hudCellText` appends the `note`.

Small P3-c follow-ups made in P3-d: `DeliverControl` takes a `disabledReason` (the design bench says 「先儲存文案再交付」 while the copy has unsaved edits); `ArtifactEditService` refuses to write when `JobStore.ResolveArtifact` cannot vouch for the file (missing, swapped for a link, or different from the registered size/hash) and the endpoint answers 409; a desk label that would run past the left or right edge of the floor is pinned to that edge (`deskLabelEdge` in `placement.ts`); the publish bear's bubble reads 「等你核准」 at the lock.

REST summary (everything is loopback only; state-changing calls also refuse a foreign `Origin` with 403):

| Method and path | Success | Errors |
| --- | --- | --- |
| `GET /api/jobs`, `GET /api/jobs/{id}` | 200 `JobView` | 404 |
| `POST /api/jobs?bear=&name=` | 201 | 400, 413, 415 |
| `GET /api/jobs/{id}/artifacts/{name}` | 200/206 file | 400, 404, 416 |
| `PUT /api/jobs/{id}/artifacts/{name}` | 200 `JobView` | 400, 403, 404, 409 (wrong state or file not trusted), 413 |
| `POST /api/jobs/{id}/deliver` | 202 `JobView` | 400 (edge not allowed), 403, 404, 409 (not `waitingReview`) |
| `POST /api/jobs/{id}/approve` | 200 `JobView` | 400, 403, 404, 409 (wrong hash, wrong state) |
| `POST /api/jobs/{id}/retry` | 202 `JobView` (back to `queued`) | 403, 404, 409 (not `blocked`) |
| `POST /api/jobs/{id}/cancel` | 200 `JobView` (`cancelled`) | 403, 404, 409 (not `blocked`) |
| `GET /api/guard/spend` | 200 `SpendSnapshot` | none |
| `GET /api/studio/hud` | 200 `HudSnapshot` | none (the cells say 「未知」 instead) |

Known limits after Phase 3 (the first and last were lifted in P4-a, see below): one job runs at a time across the whole app; every runner is fake and costs 0, so a real `Blocked` can only be seen in tests; 模型配額 and KPI have no source; the cover is a generated placeholder, not a frame of the video; Editkin is not connected from the Studio yet; a `Blocked` job is final.

### Parallel bears, retry and cancel (P4-a)

**Lanes.** The `Orchestrator` keeps one lane per bear: an unbounded `Channel<WorkItem>` (`WorkItem` = job id plus `ArrivedFrom`, the sending bear when the job came by handoff, else null) and one worker task that takes the next item, runs the bear's runner and moves on. So different bears work on different jobs at the same time, a bear never does two things at once (a second job for the same bear waits in its lane, first in first out), and one job still follows `HandoffGraph` one step at a time (it sits in exactly one lane at a time). A handoff puts the job id in the receiver's lane. Lanes are created on first use; nothing in them is persisted, the job files are the truth.

**Start-up order.** `RunAsync` first runs `RecoverAsync` and only then starts the lane workers, so a job that is handed in while the app is starting waits in its lane and is never mistaken for one a crash left `running`. A job already waiting in a lane is not queued a second time (`Enqueue` answers false), and recovery never fails a job that one of this orchestrator's workers is running.

**A bear that is walking a handoff.** Before a worker reserves any money or starts a run it asks the sink `WaitUntilBearCanWorkAsync`; the host answers with `HandoffChoreographer.WaitUntilCanWorkAsync`, which waits (polling on the `TimeProvider`) while the bear is `WalkingHandoff`, the only walking state that cannot go to `Working` (a bear walking home may start at once). Waiting longer than `MaxBusyWait` (60 s) fails the job with a zh-TW reason and **nothing has been charged**, because the wait comes before `SpendGuard.Check`.

**Parallel limit.** `Studio:Jobs:MaxParallel` (default 4 = one per bear, clamped to 1–64) is a `SemaphoreSlim`: a worker takes a slot before it starts a run and gives it back when the run ends, so at most that many runs are in flight. With 1 the app behaves as it did before P4-a (one job at a time).

**Handoff walk under parallel work.** `HandoffChoreographer` keys trips by job id and has a `_departGate`, so two handoffs in flight at once do not overwrite each other. A sender that is itself `Working` on another job does not walk (the job simply arrives); a receiver that is busy is waited for (`WaitUntilFreeAsync`) before the walk starts.

**SpendGuard under concurrency.** `SpendGuard.Check` is atomic: it reads the day's ledger, decides and appends the entry inside one lock, and returns only after the entry is written. The entry *is* the reservation, so two runs estimated at NT$ 3 each against a cap of NT$ 5 cannot both pass (race test in `SpendGuardTests`: 64 checks of NT$ 1 on 16 threads against a cap of NT$ 20 allow exactly 20 and the ledger holds exactly 20 entries). Nothing is ever given back: a run that fails or is stopped after its check still counts. Because the runners are fake and cost 0 this has no visible effect today; real runners (P4-d) must report their actual cost the same way (reserve, then at most correct upwards), which is why refunds are not offered.

**Blocked is no longer final.** `JobStatus.Cancelled` is new and final. The state table now reads Blocked → {Queued, Cancelled}; Cancelled → nothing.
- 重跑 (`POST /api/jobs/{id}/retry`): Blocked → Queued, a `retried` log entry, and the job goes back into its holder's lane. It runs through the **same** spend stop and approval lock again, so it only passes if the cap was raised (restart with a new `Studio:Guard:DailySpendCap`) or the estimate dropped; otherwise it is `blocked` again with a new `blocked` log entry. Not Blocked → 409.
- 解除 (`POST /api/jobs/{id}/cancel`): Blocked → Cancelled, a `cancelled` log entry with the reason; the job, its files and its history stay on disk and in the list; it is never run again. Not Blocked → 409.
- `Job.Log` (`JobLogEntry { kind: blocked|retried|cancelled, utc, detail }`) is what the workbench shows under 「這個工作的紀錄」. Old `job.json` has no `log` and loads as empty.
- Both endpoints refuse a foreign `Origin` with 403 and publish `JobChanged` like every other change. There is no new SignalR event type.
- Front end: `StoppedJob.tsx` is shared by the four workbenches and shows the reason, the log and the two buttons for a Blocked job, or 「已解除…」 for a Cancelled one. The desk label reads 「已解除 · name」.

**After a restart** (`Orchestrator.RecoverAsync`): `queued` jobs are put back in their lane; `running` jobs become `failed` (the process died mid-run); `blocked`, `cancelled`, `awaitingApproval`, `waitingReview`, `delivered` stay as they are, so a Blocked job still offers 重跑/解除 and a Cancelled one stays cancelled (both covered by `JobEndpointTests`).

**Demo/test knob.** `Studio:Jobs:FakeEstimateNtd:<bearId>` (NT$, absent = the runner's own estimate, i.e. 0) wraps that bear's runner in `FakeEstimateRunner`, which only changes `EstimateCostNtd`. It exists so a real window can show a Blocked job; nothing is really spent. Do not set it in normal use.

Known limits (P4-a): a retry does not replay the handoff walk; a Working sender does not walk when it hands off; Blocked and Cancelled apply to one job, there is no bulk retry or cancel; a Running job cannot be cancelled (only Blocked ones can).

### Revoking an approval (P4-b)

`POST /api/jobs/{id}/revoke` (body `{confirm:true}`) undoes the approval of a publish job **before** it is handed to the support bear. `ApprovalService.RevokeAsync` does everything inside one `JobStore.Update`, the same lock `deliver` and `approve` use to check state, so a revoke and a deliver sent together have exactly one winner (the loser gets 409; covered by `RevokeApprovalTests`).

- Allowed only when the job is `WaitingReview`, its owner needs approval (`BearRole.RequiresApprovalFor`, i.e. the publish bear) and `Approval` is set. `JobRules.Revoke` throws `InvalidJobTransitionException` otherwise; it is a separate method, the transition table is unchanged.
- The registered `publish-plan.json` must still exist and match its recorded sha-256 (fail closed: `FileNotTrusted`, 409). It is then **renamed**, never deleted, to `publish-plan.revoked-<yyyyMMdd'T'HHmmssfff'Z'>.json` (`-n` suffix on a name clash) and registered in the artifact list; `ApprovalGate.IsRevokedPlan` recognises these names. If `Update` fails after the rename the file is moved back.
- The job becomes `AwaitingApproval`, `Approval` null, `Error` null, and `Job.Log` gets `revoked` (detail: the first 12 chars of the revoked hash and the new file name). The approve transition now also writes an `approved` log entry (`Job.LogFor`), so the log reads approved, revoked, approved.
- Re-approval: `ApprovalGate.ContentHash` covers every artifact, the revoked record included, so the hash after a revoke is always new. The old hash gets 409 (hash mismatch); the front end reads the new one from the job.
- A job that was handed on (support bear, or archived) or never approved is 409. A foreign `Origin` is 403. Events: `JobChanged` only, no new event type.
- Front end: `PublishWorkbench` shows 「收回核准」 (`canRevoke`) with an inline confirm; `isRevoked(job)` (awaitingApproval and the last approved/revoked log kind is revoked) drives the label 「已收回，尚未重新核准」 and the notice; revoked plan files are listed under 「作廢的核准紀錄（保留不刪）」.

Known limits (P4-b): only an approved job still held by the publish bear can be revoked; the revoked record stays in the artifact list and is inherited as a file by later bears; a revoke always changes the hash because of that record.

### Cover from a real video frame (P4-c)

The design bear's cover is a frame of the uploaded video when this machine already has `ffmpeg`, and the generated placeholder otherwise. Nothing is installed, downloaded or bundled; `VBear.Agents/Cover/` only *looks*.

- `FfmpegLocator`: the configured `Studio:Cover:FfmpegPath` wins (a wrong one is reported, not replaced); otherwise `PATH`, `/opt/homebrew/bin`, `/usr/local/bin`, `/usr/bin`, taking the first regular file that is executable. `ICoverFrameSource.ExtractAsync(input, outputDirectory, outputName)` answers a `CoverFrameResult(Ok, FfmpegVersion, AtSeconds, Reason)`; `NoCoverFrameSource(reason)` is the switched-off form.
- `FfmpegCoverFrameSource` is the **only** place in `VBear.Agents` that starts a program (a test checks that). It refuses unless the input is an absolute, real (not linked) file, the output name is a plain `*.png` and the output folder exists; runs `ffmpeg -version` (the first line must start with `ffmpeg version`, and is recorded); then `ffmpeg -hide_banner -nostdin -loglevel error -protocol_whitelist file -ss <1.0|0.0> -i <input> -frames:v 1 -vf scale=… -fs <max> -update 1 -y <output>/design-cover.partial.png` through `ArgumentList` (no shell). It stops at `Studio:Cover:TimeoutMs` (kills the process tree), reads stdout/stderr only up to a small cap, and accepts the partial file only if it is within `Studio:Cover:MaxOutputBytes` and starts with the PNG signature; then renames it to `design-cover.png`. Every failure deletes the partial file and returns a zh-TW reason.
- `FakeDesignRunner` falls back to `PlaceholderPng.Cover()` on any failure and writes `design-cover.json` = `DesignCoverInfo { frameSource: "ffmpeg"|"placeholder", ffmpegVersion, atSeconds, reason }` as its fourth artifact.
- Settings (`CoverOptions`): `Studio:Cover:Enabled` (default true), `FfmpegPath`, `TimeoutMs` (default 20000, clamped 1–120 s), `MaxOutputBytes` (default 8 MB, clamped 64 KB–64 MB). The test fixture sets `Enabled=false`, so tests never depend on the machine's ffmpeg (the ffmpeg tests use fake shell scripts in a temp folder).
- Front end: `parseCoverInfo` and `coverCaption` (`workbenches/data.ts`). Only a recorded `ffmpeg` source may say the picture is the video's; a placeholder keeps 「不是影片的畫面」 and shows its reason; a job with no (or unreadable) `design-cover.json` shows 「來源未知」. The workbench shows the source chip, the caption and the ffmpeg version or the reason.

Known limits (P4-c): detection only (no ffmpeg = placeholder forever); one frame at 1 s (0 s for very short clips), scaled to at most 720 px wide; one ffmpeg start per design job; Windows search paths are untested; the process-tree kill was not tested with grandchildren.

### The real-runner seam (P4-d)

Nothing real runs by default. `Studio:Runners:Mode` is `fake` (default; also what an empty or unknown value means, with the problem shown in the status), `dryrun` or `real`. No AI, social platform, paid API, credential or package was added.

- `VBear.Agents/Real/`: `IRealRunner : IAgentRunner` (`Title`, `NotReadyReason()`, `DescribePlan(request)`); `RealModeRunner(inner, configuredEstimate)` is the gate: its `RefuseReason` lists every reason (inner not ready, estimate missing, estimate ≤ 0) and `RunAsync` throws if called around it; its `EstimateCostNtd` is the configured `Studio:Runners:EstimateNtd:<bearId>` (text, read with the invariant culture; unreadable = missing, reported in the status). `DryRunRunner(inner, clock)` costs 0, writes only `dry-run-plan.json` (`DryRunPlan`: steps, `notReady`, `externalCalls: 0`, `simulated: true`) and never touches the inner runner's tool.
- `IAgentRunner.RefuseReason(request)` (default interface member, null): the orchestrator asks it **before** the cost estimate. A non-null answer (or a throw) blocks the job (`Blocked`, reason in `Error` and the log, `GuardBlockedAsync` with `GuardKind.Spend`) without a spend reservation and without starting anything. After it, the P4-a path is unchanged: estimate (null/exception = unknown = no) → `SpendGuard.Check` reservation → `ApprovalGate`. Retry and cancel work from that `Blocked` state.
- `VBear.Host/RunnerSetup` picks each bear's runner. Only the editor bear has a real runner; design, publish and support always keep their fakes and the status line says so. `GET /api/runners` (read-only, a foreign `Origin` is 403) returns `RunnerStatusReport { mode, label, realEnabled, bears[{bearId, kind, note}], problem }`. Labels: 「真實執行器：停用」 (fake), 「真實執行器：dry-run（只產生計畫，不呼叫外部）」, 「真實執行器：啟用」 (some real bear would run) or 「…已設為真實，但目前全部拒絕執行」.
- Editkin: `EditkinEditorRunner` goes only through `IEditkinLocator` and `IEditkinPreflight` (which uses `IMcpClient`); no Editkin source is in VBear. Chosen behaviour when Editkin is missing: **refuse with a reason, never fall back to the fake editor** (「這台電腦找不到 Editkin，不會改用假執行器假裝剪完」). When Editkin is found it is still not ready, because the real editing flow is not built (`NotReadyReason`: 還沒做). Its `RunAsync`, if ever reached, does only the read-only handshake (`initialize` + `tools/list`, never `tools/call`) and throws 「尚未實作」.
- Front end: `RunnerBadge` in the top bar (`loadRunners`, `runnerBadgeText`; unreadable answer = 「真實執行器：未知」, never 「停用」). The editor workbench says a job with only `dry-run-plan.json` is a plan, not a preview.

#### Downstream rule for the approval file (from the P4-b review)

Anything downstream decides "approved" **only** by the exact file name `publish-plan.json`. It must not read the `status` field inside the file, and every `publish-plan.revoked-*` file is void (a revoked record), whatever it contains.

Known limits (P4-d): no real runner can run yet (the Editkin flow is not built, so `real` mode always refuses for the editor bear); the cost estimate is a configured number, not measured; `real` mode for design/publish/support is not offered; the cover-frame output folder is not checked for a symlinked parent (a P4-c review suggestion, left because temp folders on macOS sit behind symlinks).
