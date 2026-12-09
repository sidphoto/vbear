# Dependencies (P0)

Rule: only the approved whitelist. Adding a package needs a proposal first. npm is always installed with `--ignore-scripts`; versions are pinned by `package-lock.json`. Dates are the publish dates reported by the registries on 2026-12-09.

## NuGet

| Package | Version | License | Maintainer | Published | Install scripts |
| --- | --- | --- | --- | --- | --- |
| Photino.NET | 4.0.16 | Apache-2.0 | TryPhotino | 2025-01-23 | none (no tools/*.ps1/sh in the package) |
| Microsoft.AspNetCore.Mvc.Testing | 10.0.16 | MIT | Microsoft | 2026-12-08 | none |
| Microsoft.AspNetCore.SignalR.Client | 10.0.16 | MIT | Microsoft | 2026-12-08 | none |
| Microsoft.NET.Test.Sdk | 17.14.1 | MIT | Microsoft | 2025-06-03 | none (MSBuild props only) |
| xunit | 2.9.3 | Apache-2.0 | jnewkirk, bradwilson | 2025-01-08 | none |
| xunit.runner.visualstudio | 3.1.4 | Apache-2.0 | jnewkirk, bradwilson | 2025-08-16 | none |
| coverlet.collector | 6.0.4 | MIT | tonerdo | 2025-01-19 | none |

Notes: the first three Microsoft packages and `Microsoft.NET.Test.Sdk`, xunit, xunit.runner.visualstudio and coverlet.collector are the `dotnet new xunit` template defaults. Photino.NET is the only third-party runtime package. The SignalR server (`Microsoft.AspNetCore.SignalR`) ships inside the ASP.NET Core shared framework, no extra package.

## npm (src/VBear.Studio.Web)

| Package | Version | License | Maintainer (npm) | Published | Install script |
| --- | --- | --- | --- | --- | --- |
| react | 19.3.1 | MIT | fb, react-bot | 2026-12-08 | none |
| react-dom | 19.3.1 | MIT | fb, react-bot | 2026-12-08 | none |
| @microsoft/signalr | 11.0.0 | MIT | microsoft1es, microsoft-oss-releases | 2026-11-10 | none |
| typescript (dev) | 7.0.2 | Apache-2.0 | microsoft1es, typescript-bot | 2026-12-09 | none |
| vite (dev) | 8.4.2 | MIT | vitebot, yyx990803, sapphi-red | 2026-12-08 | none |
| @vitejs/plugin-react (dev) | 6.3.1 | MIT | vitebot, yyx990803, sapphi-red | 2026-12-02 | none |
| @types/react (dev) | 19.3.3 | MIT | types | 2026-11-25 | none |
| @types/react-dom (dev) | 19.3.0 | MIT | types | 2026-10-04 | none |

The lockfile has exactly one transitive package with an install script: `fsevents` (optional macOS file-watcher binding pulled in by Vite). It was not run because of `--ignore-scripts`; the build does not need it.
`npm audit` at install time: 0 vulnerabilities.

## Not used (needs a proposal)

Tailwind (Phase 1), any MCP SDK (Phase 2), vitest/jest (no npm test yet), any state or UI library.
