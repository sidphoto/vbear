# VBear 2.0 architecture (Phase 0 skeleton)

```
 Photino native window (WKWebView)
          |  loads http://127.0.0.1:<free port>/
          v
 VBear.Host  --  ASP.NET Core Minimal API + SignalR
   GET /api/health
   hub /hubs/studio  --"Heartbeat" {sequence, utcTime}, every 1 s-->  VBear.Studio.Web (React 19)
   static files: Studio.Web build output (src/VBear.Studio.Web/dist, or wwwroot next to the binary)
```

| Project | Role |
| --- | --- |
| `src/VBear.Core` | Shared contracts and pure logic (`Heartbeat`, `HeartbeatSource`) |
| `src/VBear.Mcp` | External MCP client side (Editkin etc.). Placeholder; Phase 2 |
| `src/VBear.Agents` | Agent orchestration. Placeholder |
| `src/VBear.Data` | Persistence. Placeholder |
| `src/VBear.Host` | Entry point: Kestrel, SignalR hub, Photino window. `--headless` or `VBEAR_HEADLESS=1` skips the window |
| `src/VBear.Studio.Web` | TypeScript + React 19 + Vite UI; talks to the hub with `@microsoft/signalr` |
| `tests/*` | xunit: Core, Mcp, and Host (TestServer + real SignalR client) |

## Run

```sh
cd src/VBear.Studio.Web && npm install --ignore-scripts && npm run build   # produces dist/
cd ../.. && dotnet run --project src/VBear.Host                             # opens the window
dotnet test VBear.sln
```

Frontend dev with hot reload: `dotnet run --project src/VBear.Host -- --headless --urls http://127.0.0.1:5080`, then `npm run dev` (Vite proxies `/hubs` and `/api` to 5080).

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
