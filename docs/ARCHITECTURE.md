# VBear 2.0 architecture (Phase 1: core contracts)

```
 Photino native window (WKWebView)
          |  loads http://127.0.0.1:<free port>/
          v
 VBear.Host  --  ASP.NET Core Minimal API + SignalR
   GET /api/health, /api/studio/*        (REST, see below)
   hub /hubs/studio  --Heartbeat / LayoutChanged / BearStateChanged-->  VBear.Studio.Web (React 19)
   static files: Studio.Web build output (src/VBear.Studio.Web/dist, or wwwroot next to the binary)
```

| Project | Role |
| --- | --- |
| `src/VBear.Core` | Shared contracts and pure logic: `Heartbeat`; `Studio/` (`StudioObject`, `StudioLayout`, validator, default layout, events); `Bears/` (`BearDefinition`, `BearState`, `BearStateMachine`, `BearRoster`) |
| `src/VBear.Mcp` | External MCP client side (Editkin etc.). Placeholder; Phase 2 |
| `src/VBear.Agents` | Agent orchestration. Placeholder |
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
| `GET /api/studio/bears` | `BearSummary[]` (id, name, vColor, sittingAssetId, standingAssetId, state, stateSince) |
| `GET /api/studio/assets/{assetId}` | The picture for a manifest-registered asset id, 404 otherwise. Id must match `[A-Za-z0-9_-]{1,64}`; files must stay inside `assets/studio` (symlinks resolved); PNG magic bytes are checked; `nosniff` and a restrictive CSP are sent; `Cache-Control: no-cache` |
| `POST /api/dev/bears/{id}/state` body `{state, anchorId?, path?}` | **Development only** (not mapped, so 404, in any other environment). 200 with the `BearStateChanged`; 400 unknown state; 404 unknown bear; 409 illegal transition (message lists the legal next states) |

### Assets

`assets/studio/manifest.json` registers each asset id with candidate files in priority order. Every id lists `builtin/keyed/<id>.png` (cut-out art) first and `placeholder/<id>.svg` second, so dropping real art into `builtin/keyed/` replaces the placeholder on the next request, with no code change. `builtin/raw/` (unprocessed generations) is never served. Asset ids: bears `B01`–`B08` (sitting/standing pairs, see below), furniture `desk`, `sofa`, `coffee`, `charger`, `plant`. The folder is found through `Studio:AssetsRoot` or by walking up from the binary to the nearest `assets/studio/manifest.json`.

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
| `idle` | `working`, `walkingToAnchor` |
| `working` | `waitingReview`, `idle` |
| `waitingReview` | `walkingHandoff`, `working`, `idle` |
| `walkingHandoff` | `idle` |
| `walkingToAnchor` | `atAnchor`, `idle`, `working` |
| `atAnchor` | `idle`, `working`, `walkingToAnchor` |

### SignalR events

Hub `/hubs/studio`, server to client only (there are no client-to-server methods yet). C# records live in `src/VBear.Core`; the TypeScript mirror is `src/VBear.Studio.Web/src/contracts.ts`. Field names must match.

| Event | Payload (C# record) | When |
| --- | --- | --- |
| `Heartbeat` | `Heartbeat { sequence, utcTime }` | every `Studio:HeartbeatIntervalMs` (1 s) |
| `LayoutChanged` | `LayoutChanged { revision, layout }` (whole `StudioLayout`) | after a saved layout change. Ignore an event whose `revision` is not newer than yours |
| `BearStateChanged` | `BearStateChanged { bearId, state, fromState, anchorId, path, utcTime }` | a bear changed state; also sent to one client right after it connects, once per bear, with `fromState: null` (this is how every client learns the boot state, all `idle`). `anchorId` and `path` (waypoint ids) are set only for walking states and `atAnchor` |

### Front end (P1-c)

`src/VBear.Studio.Web/src`: `main.tsx` wraps `App` in `StudioProvider`, which owns the **single** `/hubs/studio` connection (`useStudio` and `useHeartbeat` are thin readers of its context). Pure logic lives in `studio/` and is covered by `npm test` (Node built-in `node --test`, no extra packages):

| File | Role |
| --- | --- |
| `studio/state.ts` | reducers for bear state and layout: `applyBearEvent`, `applyBearsSnapshot`, `newerLayout`, handoff ack ("收到！" for 3 s after the sender leaves `walkingHandoff`) |
| `studio/placement.ts` | where a bear stands for each state, bubble text, drag target cell, grid bounds |
| `studio/api.ts` | `moveObject` (`PUT /api/studio/objects/{id}/position`, never throws, zh-TW error and revert) and `loadStudio` |
| `studio/OfficeCanvas.tsx` | the 24x14 floor: percentage-positioned elements inside a container-query box, so it scales with the window; pointer-event drag in edit mode |

Race rule: a `BearStateChanged` event applies when its `utcTime` is not older than the current state; the REST snapshot (loaded after connect and after every reconnect) only replaces a bear's state when it is strictly newer, so a snapshot that arrives late never overwrites a newer pushed event. A layout replaces the current one only when its `revision` is newer. All object and bear images come from `/api/studio/assets/{assetId}`. For `walkingHandoff` the front end reads `anchorId` as the receiving bear id (display only; the server does not enforce it; walking itself is P1-d).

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
