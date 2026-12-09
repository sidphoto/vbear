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

## Phase 0：骨架與安全封存（完成，commit 74e3c1b）
- 2026-12-09 22:15 任務單 P0 開立，派寫入者。
- 已知：本機 .NET SDK 10.0.301（Homebrew），Editkin.app 在 /Applications。
- v1 封存點：6845827（v0.26.1-agy-1.5.9）→ 分支 v1-legacy、tag v1.0-legacy-final（本機）。
- v2 分支採孤兒分支 v2-csharp-studio，worktree ~/projects/vbear-v2。

- 2026-12-09 審查員第 2 輪 PASS（第 1 輪退回：loopback 綁定、AllowedHosts、STATE 不實，已修）；本機 commit，未 push。內容：VBear.sln 骨架、v1-legacy、v1.0-legacy-final、worktree。細節見 docs/INVENTORY-P0.md、docs/DEPENDENCIES.md、docs/evidence/p0-window.png。
- 已知事項：`dotnet run` 視窗模式用固定埠 5248（launchSettings）；P1-a 之前被佔用會直接失敗，現已自動改用空埠。
- 注意：前端沒有 npm test（白名單不含測試框架），驗收用 `npm run build`（tsc 型別檢查 + vite build）。

## 董事長決定（2026-12-09 22:57）
1. 舊版封存點維持 6845827（v1-legacy、v1.0-legacy-final）。
2. v2 換成主線的方式，到 Phase 4 再決定。
3. IT 每晚備份帶上 v2-csharp-studio，推到私人備份庫；由 CEO 馬斯克交給 IT 工程師處理，VBear 專案的 bot 不自行 push。
4. Phase 1 先生 8 張小黑熊（B01–B08），畫風定了再生其餘 8 張；生圖用董事長瀏覽器，由 CEO 馬斯克安排（Google Flow 登入目前過期）。
5. 白名單以外的套件（如 Tailwind、MCP SDK）到時逐一提案，附授權、最近更新、維護者、安裝時會執行什麼，交 CEO 馬斯克轉董事長。
6. Editkin（含 GPL 的 FFmpeg）只透過外部 MCP 呼叫，不放程式碼進 VBear。

## Phase 1：進行中（P1-a：埠修正）
- 2026-12-09 任務單 P1-a：寫入董事長決定；修 5248 埠被佔用時的啟動行為。
- 已修：埠被佔用時自動改用 127.0.0.1 空埠並印繁中說明；其他綁定失敗印繁中訊息、結束碼 3（loopback 拒絕仍為 2）。見 docs/ARCHITECTURE.md「Exit codes and port fallback」、docs/evidence/p1a-port-fallback.png。待審查。

## Phase 2～4：未開始
