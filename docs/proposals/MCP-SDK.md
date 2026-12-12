# Proposal: official MCP C# SDK (NOT approved, NOT installed)

Status: **proposal only.** Nothing in this repository depends on it. P2-a ships a small BCL-only stdio client
(`src/VBear.Mcp/StdioMcpClient.cs`) instead. This file is for the owner and 董事長 to decide.

## What it is

| Item | Value (read from the package `.nuspec` metadata only; the package was not downloaded or installed) |
| --- | --- |
| Packages | `ModelContextProtocol` 2.4.1 (hosting + DI extensions) and its dependency `ModelContextProtocol.Core` 2.4.1 |
| License | Apache-2.0 (copyright "Model Context Protocol a Series of LF Projects, LLC.") |
| Maintainer | author id `ModelContextProtocol`; repository https://github.com/modelcontextprotocol/csharp-sdk (nuspec pins commit `668a3f81…`) |
| Project site | https://csharp.sdk.modelcontextprotocol.io/ |
| Target frameworks | net10.0, net9.0, net8.0, netstandard2.0 |

## Dependencies it would pull in (net10.0 group)

- `ModelContextProtocol` → `ModelContextProtocol.Core` (exactly 2.4.1), `Microsoft.Extensions.Caching.Abstractions` 10.0.14, `Microsoft.Extensions.Hosting.Abstractions` 10.0.14.
- `ModelContextProtocol.Core` → `Microsoft.Extensions.AI.Abstractions` 10.11.0, `Microsoft.Extensions.Logging.Abstractions` 10.0.14.
- Everything except the two `ModelContextProtocol*` packages is published by Microsoft. If only the client is needed, `ModelContextProtocol.Core` alone is enough (no hosting packages).

## What runs at install

- NuGet restore of a package does not execute package code. The risk is at **build** time: a package may ship `build/*.props|targets` that MSBuild imports. Whether these two packages ship any was **not checked** (the `.nupkg` file lists were not downloaded). Before approving, list `build/`, `buildTransitive/` and `tools/` of the downloaded packages.
- At run time the SDK would start the child process we tell it to (Editkin's MCP server) — the same thing our own client does.

## Recommendation

Do **not** add it for P2-a. What VBear needs is `initialize`, `tools/list`, `tools/call` over stdio with timeouts and reliable child cleanup; that is about 400 lines and is fully covered by contract tests against a fake server. Revisit if VBear later needs: HTTP/SSE transports, OAuth, server-to-client sampling, progress/cancellation notifications, resource subscriptions.

If approved later: pin the exact version, run `dotnet restore --locked-mode` with a lock file, inspect the two packages' `build/` and `tools/` folders first, and put both packages in `docs/DEPENDENCIES.md`. The `IMcpClient` interface is the seam: swapping the implementation does not touch `EditkinPreflight` or the Host.
