# P0 inventory (read-only, 2026-12-09)

Nothing was installed or reconfigured to produce this list.

## Toolchain

| Item | Result |
| --- | --- |
| Machine | macOS 27.0, arm64 (RID `osx-arm64`) |
| .NET SDK | 10.0.301 at `/opt/homebrew/Cellar/dotnet/10.0.301/libexec/sdk` (Homebrew), `/opt/homebrew/bin/dotnet` |
| .NET runtimes | Microsoft.NETCore.App 10.0.9, Microsoft.AspNetCore.App 10.0.9 |
| .NET workloads | none installed (none needed: Photino.NET is a plain NuGet package, macOS uses the system WKWebView) |
| node | v22.22.3, `~/.local/bin/node` |
| npm | 10.9.8, `~/.local/bin/npm` |
| pnpm | 11.9.0, `~/.hermes/node/bin/pnpm` (not used; npm + package-lock.json is the standard here) |

## Editkin (external, GPL: used only through MCP, never embedded)

- App: `/Applications/Editkin.app`, bundle id `studio.hao.editkin`
- `CFBundleShortVersionString` = `0.30.0`, `CFBundleVersion` = `0.30.0`
- Signature: ad-hoc, no Developer ID; `Contents/Resources/runtime/COMMUNITY-BUILD-NOTICE.txt` says it is a community macOS build, not an official release. FFmpeg inside is built with `--enable-gpl`.
- MCP entry point: stdio server, `Contents/Resources/runtime/mcp.mjs`, run with the bundled `Contents/Resources/runtime/node`. A stable launcher also exists at `Contents/Resources/agent-runtime-v3/launcher.mjs` (contract: `agent-setup-contract.json`, `editkin.agent-setup/v2`, `serverId: editkin`).
- How it was probed: bundled `node mcp.mjs` over stdio with `HOME` pointed at an empty temp directory, sent only `initialize`, `notifications/initialized`, `tools/list`, then killed the process. GUI never opened, no tool was called, the temp HOME stayed empty, no leftover process.
- `initialize` result: protocol `2025-06-18`, `serverInfo` = `editkin` 0.30.0, capabilities `tools`/`resources`/`prompts` (all `listChanged`). The server reported `workspace=/private/tmp/ek-probe` (its working directory is the workspace root).

### tools/list (16 tools; names and required inputs)

| Tool | Required input | Notes |
| --- | --- | --- |
| `make_video` | `brief` | Fast path: media + one sentence produces a draft and a contact sheet (20 properties) |
| `project` | `op`, `path` | Project file (`.editkin.json`) create / open / etc. (writes) |
| `draft_apply` | none | Edit a draft, never the saved file (writes draft) |
| `seal` | `draftId` | Commit a draft to the saved project (writes) |
| `render` | `path`, `out` | Async render job (writes files) |
| `job` | `op` | Status of long jobs (render, analysis) |
| `material_prepare` | `op` | Analyze media: keyframes, speech, cuts (job) |
| `material_view` | none | Frames, transcript context, notes for a material |
| `preview_frames` | `times` | Frames of a project/draft |
| `preview_range` | `start`, `end` | Low-res MP4 preview, at most 10 s |
| `catalog` | `kind` | Templates, transitions, etc. |
| `review` | `kind`, `body` | Records a review; does not edit the project |
| `knowledge` | `action` | Editing knowledge packs: list / read |
| `script_plan` | `action` | Scripts and copy |
| `get_editkin_status` | none | Read-only status, at most 2 KB |
| `describe_tool_input_schema` | `toolName` | Full schema for any tool (`pointer`, `commandType`, `maxBytes`) |

Read-only candidates for later contract tests: `get_editkin_status`, `describe_tool_input_schema`, `catalog`, `knowledge`. Everything that creates or edits a project (`project`, `draft_apply`, `seal`, `render`, `make_video`, `material_prepare`) writes files and must only run against a throw-away workspace.

Note: the server's own text says the bundled MCP hides one of `audit_autopilot_plan` / `apply_autopilot_plan` and exposes `apply_edit_commands` via `describe_tool_input_schema`, so the real surface is larger than the 16 listed names.

### Findings that matter for Phase 2

1. The stdio server runs standalone (no GUI needed) and treats its current directory as the workspace.
2. Launch with an explicit working directory and a clean environment; do not inherit the user's HOME.
3. No source code from Editkin is, or will be, copied into this repository.
