# Editkin integration (P2-a)

VBear 2.0 drives Editkin only **from outside**, through its own MCP server over stdio. No Editkin source or binary is
copied, linked, vendored or embedded (Editkin is GPL; the macOS build we inspected is a community, ad-hoc-signed build with GPL FFmpeg).

## What this machine has (read-only inventory, 2026-12-12)

| Fact | Value | How it was read |
| --- | --- | --- |
| App | `/Applications/Editkin.app`, bundle id `studio.hao.editkin`, version `0.30.0` | `/usr/bin/plutil -convert json -o - Info.plist` |
| Bundled Node | `Contents/Resources/runtime/node` | directory listing |
| MCP entry point | `Contents/Resources/runtime/mcp.mjs` | directory listing |
| Official launcher | `<state root>/agent-runtime-v3/launcher.mjs`, described by `Contents/Resources/agent-runtime-v3/agent-setup-contract.json` | the contract file (small JSON, read only) |
| State root | `~/Library/Application Support/studio.hao.editkin/agent-runtime-v3` — **absent** on this machine | stat only |

The official way to run Editkin's MCP is its own launcher, which exists only after Editkin's agent setup has been run
inside the Editkin app. VBear never runs that setup: it would write into Editkin's settings, which is out of scope.
So on this machine `GET /api/integrations/editkin` answers **Unknown**, with a reason saying why. That is deliberate (fail closed).

The default state-root path is an **inference** from the bundle id (the usual per-app folder on macOS), not verified on a machine where the agent setup was done. Override with `Studio:Editkin:StateRoot`.

## Code

| Piece | Where |
| --- | --- |
| `EditkinLocator` | `src/VBear.Mcp/EditkinLocator.cs`. Lists the bundle, reads Info.plist through plutil, reads the contract, checks the launcher stays inside the app. Writes nothing. |
| `IMcpClient`, `StdioMcpClient` | `src/VBear.Mcp/`. Newline-delimited JSON-RPC 2.0, BCL only. `initialize` → `notifications/initialized` → `tools/list` (cursor pages) → `tools/call`. Request timeout, clean child environment (allow-list), whole-process-tree kill, child reaped on dispose. Answers a server `ping` with `{}`; every other request the server sends gets error `-32601` (method not found). |
| `EditkinPreflight` | Four results: `ready`, `outdated` (lists missing tools), `notInstalled`, `unknown` (any probe failure; never a guess). |
| `EditkinStatusCache` | One probe at a time, answer cached 60 s. |
| `GET /api/integrations/editkin[?refresh=1]` | `src/VBear.Host/StudioEndpoints.cs`. A request carrying a non-loopback `Origin` gets 403, so a web page cannot make this computer start Editkin's server. |
| Lamp | `src/VBear.Studio.Web/src/studio/EditkinLamp.tsx`, on the editor bear's desk. 「未知」 when nobody can say. |

Wire shape: `{ status: "ready"|"outdated"|"notInstalled"|"unknown", version, missingTools[], toolCount, reason, checkedAt }`.

Settings (`Studio:Editkin:*`): `AppPath`, `StateRoot`, `RequiredTools` (default: the 11 tools of Editkin's agent API that VBear's flow uses), `ProbeTimeoutSeconds` (default 20).

## Exploratory finding (NOT used by the product)

Running Editkin's bundled `runtime/node runtime/mcp.mjs` directly, with `HOME` and `TMPDIR` pointed at an empty temp folder and a 6 s limit, did answer: server `editkin` 0.30.0, protocol 2025-06-18, 16 tools — `job, preview_frames, preview_range, draft_apply, seal, project, material_prepare, material_view, catalog, render, review, make_video, knowledge, script_plan, get_editkin_status, describe_tool_input_schema` — which includes all 11 required tools. Editkin's own support folder was compared before and after (file list + mtimes): unchanged.
This is **not** the official launch path, so the product does not use it. Whether to allow it as a fallback is the owner's call.

## Not verified

- `tools/list` through the official launcher (state root absent here).
- The default state-root location.
- Any `tools/call` — P2-a only lists tools.
