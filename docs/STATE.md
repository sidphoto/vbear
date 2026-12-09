# VBear 2.0（Studio Floor）進度

由 VBear 2.0 負責人維護。董事長 2026-12-09 核准規劃書 Phase 0～4。

## 角色
- 負責人：VBear 2.0 負責人（拆單、派工、驗收、回報 CEO 馬斯克）
- 唯一寫入者：VBear 2.0 寫入者
- 審查：審查員（Gemini 4 Hydrogen high）；備援：備援審查員。最多退回兩輪，第二輪沒過交回 CEO 馬斯克。

## 規矩
- 只在本機；不 push、不 force-push、不發版。
- Editkin 只走外部 MCP，不嵌原始碼（GPL）。
- 不用 OpenMausBot enterprise/、商標、吉祥物。
- 第三方套件依 docs/DEPENDENCIES.md 白名單；新增要先提議。

## Phase 0：骨架與安全封存（進行中）
- 2026-12-09 22:15 任務單 P0 開立，派寫入者。
- 已知：本機 .NET SDK 10.0.301（Homebrew），Editkin.app 在 /Applications。
- v1 封存點：6845827（v0.26.1-agy-1.5.9）→ 分支 v1-legacy、tag v1.0-legacy-final（本機）。
- v2 分支採孤兒分支 v2-csharp-studio，worktree ~/projects/vbear-v2。

- 2026-12-09 審查員第 2 輪 PASS（第 1 輪退回：loopback 綁定、AllowedHosts、STATE 不實，已修）；本機 commit，未 push。內容：VBear.sln 骨架、v1-legacy、v1.0-legacy-final、worktree。細節見 docs/INVENTORY-P0.md、docs/DEPENDENCIES.md、docs/evidence/p0-window.png。
- 已知事項：`dotnet run` 視窗模式用固定埠 5248（launchSettings），被佔用時改用 `--no-launch-profile`。
- 注意：前端沒有 npm test（白名單不含測試框架），驗收用 `npm run build`（tsc 型別檢查 + vite build）。

## Phase 1～4：未開始
