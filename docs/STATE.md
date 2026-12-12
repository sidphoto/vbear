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
- 注意：前端測試用 Node 內建 `node --test`（`npm test`，不加套件），另用 `npm run build`（tsc 型別檢查 + vite build）。

## 董事長決定（2026-12-09 22:57）
1. 舊版封存點維持 6845827（v1-legacy、v1.0-legacy-final）。
2. v2 換成主線的方式，到 Phase 4 再決定。
3. IT 每晚備份帶上 v2-csharp-studio，推到私人備份庫；由 CEO 馬斯克交給 IT 工程師處理，VBear 專案的 bot 不自行 push。
4. Phase 1 先生 8 張小黑熊（B01–B08），畫風定了再生其餘 8 張；生圖用董事長瀏覽器，由 CEO 馬斯克安排（Google Flow 登入目前過期）。
5. 白名單以外的套件（如 Tailwind、MCP SDK）到時逐一提案，附授權、最近更新、維護者、安裝時會執行什麼，交 CEO 馬斯克轉董事長。
6. Editkin（含 GPL 的 FFmpeg）只透過外部 MCP 呼叫，不放程式碼進 VBear。

## Phase 1：進行中（P1-a 已過審；程式線與美術線並行）
- 2026-12-09 任務單 P1-a：寫入董事長決定；修 5248 埠被佔用時的啟動行為。
- 已修：埠被佔用時自動改用 127.0.0.1 空埠並印繁中說明；其他綁定失敗印繁中訊息、結束碼 3（loopback 拒絕仍為 2）。見 docs/ARCHITECTURE.md「Exit codes and port fallback」、docs/evidence/p1a-port-fallback.png。
- 2026-12-09 審查員第 1 輪 PASS（ea30f74、cb35341）；本機 commit，未 push。非阻擋建議（HostStartup 註解位置、HeartbeatService 的 OperationCanceledException 過濾）併入 P1-b。

### P1-b 實作結果（2026-12-12，審查員第 1 輪 PASS）
- Core：`StudioObject`／`StudioLayout`／驗證／預設佈局、`BearDefinition`（B01–B08）、`BearStateMachine` 轉移表與 `BearRoster`；Data：`StudioLayoutStore`（`$VBEAR2_HOME/studio-layout.json`，原子寫入、壞檔改名保留）、`StudioAssetCatalog`（keyed 優先、佔位圖備援）；Host：REST、SignalR `LayoutChanged`／`BearStateChanged`、Development 限定的 dev 狀態端點。
- 契約見 docs/ARCHITECTURE.md「Studio data and REST」與「SignalR events」；前端型別在 `src/VBear.Studio.Web/src/contracts.ts`。
- 佔位圖與 `assets/studio/manifest.json` 已入庫；真圖去背後放進 `assets/studio/builtin/keyed/<id>.png` 即自動替換。
- P1-a 兩項小修已併入。整窗截圖：docs/evidence/p1b-bears.png。
- 已知取捨：熊的初始狀態在「用戶端連線時」逐隻推送（開機當下沒有用戶端可收）；佈局移動不檢查物件重疊（只檢查網格邊界）。

### P1-e 實作結果（2026-12-12，審查員第 1 輪 PASS）
- `tools/VBear.AssetTool`（BCL 自寫 PNG 讀寫）全圖逐像素 RGB 距離去背：<=60 透明、邊緣帶 alpha 漸變＋去藍溢色、底色可設或取四角估計。用法與演算法見 docs/ASSET-PIPELINE.md。
- raw/ 實跑（唯讀，sha256 前後相同，見 docs/evidence/p1e-raw-sha256.txt）：B01、B03–B08 七張＋B02-c2（auto 底色）全部乾淨，沒有藍邊、V 字完整；候選 17 張只有 B06-c1 的 V 字尖端被挖掉 6 px。
- 總覽圖：docs/evidence/p1e-overview-checker.png、p1e-overview-magenta.png、p1e-candidates-magenta.png；摘要 docs/evidence/p1e-report.json。
- B02 結論：可去背（綠底 #0CFA04 用 `@auto`，V 字與毛邊完整），不需為去背重生；是否為統一底色重生由美術線決定。

### P1-c 實作結果（2026-12-12，審查員第 1 輪 PASS）
- 前端：`StudioProvider` 單一 /hubs/studio 連線（useStudio／useHeartbeat 併入）；`OfficeCanvas` 24×14 網格隨視窗等比縮放；編輯模式拖曳 → PUT，失敗退回原位並顯示繁中錯誤，`LayoutChanged` 同步其他視窗；小黑熊由 `BearStateChanged` 驅動（工作中＝坐下＋微彈跳、閒置＝站立、等待審核＝「! 完成」、交接＝「交給X」、接收方 3 秒「收到！」）。純 CSS，沒有新套件。
- 合併審查項：(a) dev endpoint 只收狀態名稱，數字字串（"0"、"1"）回 400，已加測試；(b) REST 快照晚到不覆蓋較新的推播狀態，有測試；(c) KeyRunner 輸出夾檢查改 OrdinalIgnoreCase，已加測試。
- 測試：`npm test`（Node 內建）、`dotnet test`、`npm run build`，結果見交件回報。
- 整窗截圖（docs/evidence/）：p1c-normal.png、p1c-states.png（工作中／等待審核／交接中／前往休息點）、p1c-ack.png（收到！）、p1c-edit.png、p1c-restart-after.png（重開 App 後咖啡機仍在拖曳後位置、第 5 版）。拖曳前後：p1c-drag-before.png、p1c-drag-after.png。
- 誠實註記：Photino 視窗收不到背景合成的拖曳座標（工具限制，未使用前景模式搶游標），所以拖曳是在瀏覽器以派發 PointerEvent 驗證（p1c-drag-*.png、p1c-browser-drag-*.png 為頁面截圖，非整窗）；重開 App 的位置保留則是在真實視窗驗證。
- 已知：P1-c 時伺服器不檢查物件重疊；P1-d 已決定並實作最小限制（見下）。

### P1-d 實作結果（2026-12-12，審查員第 1 輪 PASS）
- 自訂物件：`POST /api/studio/custom-objects`（PNG／WebP，檔頭與副檔名都要對，≤10 MB、1–4096 px、SVG 一律拒絕，Origin 必須是本機），存到 `$VBEAR2_HOME/assets/custom/`，登錄成 StudioObject（行為不是 none 就是互動錨點）；重開 App 仍在（真視窗驗證）。編輯模式有上傳表單。
- Waypoint 由物件自動產生（工位前、錨點前、走廊），Dijkstra 最短路徑；`BearBehaviorEngine`：閒置超過 30 秒（`TimeProvider`，可測）挑最久沒去過的空錨點→`walkingToAnchor`（含 path）→`atAnchor`→走回座位→`idle`；前端依 path 與時間在 CSS 上走動；視窗看不到時前端回報 `ReportVisibility(false)`，後端把輪詢從 1 秒降到 10 秒。
- 頂部 HUD：今日花費、模型配額、KPI 三格；目前沒有任何資料來源，三格都顯示「未知／尚無資料來源」，不編數字。
- **重疊決定（P1-c 審查建議 b）**：工位與互動錨點不能互相重疊（移動與新增都會被拒絕，前端紅色虛框＋退回原位）；裝飾與 HUD 元件可自由重疊；已存的舊佈局仍可載入。理由：小熊站位點在工位／錨點正前方，兩個阻擋物重疊會讓站位點含糊或被蓋住；裝飾沒有站位點，限制它只會讓排版更難。已寫入 docs/ARCHITECTURE.md。
- 審查建議 (a)：編輯模式 `.object-tag` 移到物件左上角，不再壓住佔位圖底部的字（p1d-edit-browser.png）。
- 整窗截圖（docs/evidence/，Photino 視窗，暫存 VBEAR2_HOME）：p1d-normal.png（HUD 三格未知、自製咖啡機在場）、p1d-walk-1-start.png／p1d-walk-2-midway.png／p1d-walk-3-arrived.png（圖文熊走去「自製咖啡機」三個畫格，重開 App 後拍）。範例圖 p1d-sample-coffee-machine.png（Python 自繪的 256×256 PNG）。編輯模式（含上傳表單、物件標籤）p1d-edit-browser.png 是**瀏覽器整頁**截圖，不是 Photino 視窗：背景自動化被另一條工作占用，沒辦法點視窗內的「編輯佈局」。
- 誠實註記：(1) 檔案選擇器無法在 Photino 自動化，上傳用 curl（REST）驗證，瀏覽器表單只驗了拒收 SVG 的訊息；(2) REST 的 bears 快照沒有 path，中途連線的視窗會先把小熊畫在座位，下個事件才修正；(3) 閒置站位與坐下公式差 0.5 格；(4) 小熊圖不翻面（衣服號碼是圖的一部分，翻了會變鏡像字），只做上下晃動；(5) 自訂物件圖沒有文字標籤（內建圖的標籤是圖內的字），名稱只在編輯模式標籤顯示。

### P1-f 實作結果（2026-12-12，審查員第 1 輪 PASS）
- B01～B08 真圖入庫：`assets/studio/builtin/raw/B01–B08.png`（B02 由 `raw/candidates/B02-c2.png` **複製**，候選檔留在原處且不入版控）→ `keyed/B01–B08.png`（全部 1024×1024、各 ≤1 MB，沒有縮圖）。來源、sha256、底色、審查紀錄見 `assets/studio/builtin/SOURCES.md`；美術續作 B09～B16 的規格在 `docs/ART-B09-B16.md`。
- 去背工具新增 `install` 子命令（`dotnet run --project tools/VBear.AssetTool -c Release -- install`）：只寫 `keyed/` 與 `report.json`，絕不寫 `raw/`（`keyed` 與 `raw` 相同、巢狀或經由連結指向 raw 一律拒絕）；B01、B03–B08 底色 `#0047BB`，B02 `@auto`；`--low 60`，≥66 一律拒絕（B06 最小不透明距離 65.7，所以上限訂 65）；`--review` 產生深色 #1E1E2E／淺色 #F5F5F5 總覽與邊緣放大圖。另加去色溢（despill）：只對邊緣帶與半透明像素動手，避免殘留藍／綠邊。
- 驗收圖（docs/evidence/）：p1f-overview-dark.png、p1f-overview-light.png（八張在兩種底色）、p1f-edges-dark.png、p1f-edges-light.png（邊緣 ×4 放大），p1f-report.json（最小距離、封閉區域數、損失的光暈像素=0）。封閉區域：B01 1、B03 1、B07 2，其餘 0。
- 整窗截圖（Photino 視窗，暫存 VBEAR2_HOME）：p1f-normal.png（一般模式）、p1f-states-working-review-handoff.png（工作中、等待審核、交接中）、p1f-states-walking-atanchor.png（前往休息點、休息中）、p1f-sitting-closeup.png（坐姿對位放大，由整窗截圖裁切）。前端 CSS 未改：坐姿小熊落在工位椅子位置、站姿小熊腳底在格線基準，目測對位正常。
- P1-d 審查四項建議已併入，各有測試：(a) `WaypointGraph.ByDistanceThenId` 先把距離固定 6 位小數再比，距離相同才比 Id（具遞移性）；(b) `CustomAssetStore.Resolve` 先檢查 `assets/custom` 與其上層 `assets` 不是連結／reparse point；(c) 上傳端點明確設定 `MaxRequestBodySize`，分塊（chunked）超過 10 MB 一律 413；(d) `BearStateMachine` 保存目前 anchorId／path，`Snapshot()` 與 REST 的 bears 快照都帶出，中途連線的視窗可直接畫在路線上（P1-d 註記 (2) 已解決）。
- 誠實註記：(1) B02 去背後邊緣仍有約 1 px 的淺灰邊與少數綠色小點，放大才看得到，沒有藍／綠光暈；(2) (c) 的測試在改程式前就通過（原本行為已是 413），測試用來固定行為、防止退步，並非先紅後綠；(3) 小熊在整窗截圖裡比桌子小（站姿約桌高一半多），這是圖本身比例，沒有縮放調整；(4) 編輯模式沒有重拍整窗圖（P1-f 沒改編輯模式）；(5) 走路中途畫格沒有重拍（P1-d 的 p1d-walk-*.png 是佔位圖版本）。

### P2-a 實作結果（2026-12-12，審查員第 1 輪 PASS；本機 commit `d56f392`，未 push）
- `VBear.Mcp`：`EditkinLocator`（唯讀：列 bundle、`plutil` 讀版本、讀 agent 合約 JSON）、`IMcpClient`＋`StdioMcpClient`（BCL only，initialize／tools/list／tools/call，逾時，乾淨環境，整個程序樹 kill，結束時回收子程序）、`EditkinPreflight`（Ready／Outdated／NotInstalled／Unknown）＋`EditkinStatusCache`（60 秒）。細節與實機盤點見 `docs/EDITKIN-INTEGRATION.md`。
- `GET /api/integrations/editkin[?refresh=1]`：非 loopback 的 `Origin` 回 403；前端剪輯工位上方有燈號，Unknown 顯示「未知」。
- 測試：假 MCP 伺服器（`tests/VBear.Mcp.FakeServer`）契約測試涵蓋正常／缺工具／逾時／子程序崩潰；`dotnet test` 335 全過（Core 77、Mcp 39、AssetTool 58、Data 52、Host 109），`npm test` 42 全過，`npm run build` 成功。
- 實機唯讀探測（headless Host、暫存 VBEAR2_HOME、真實 /Applications/Editkin.app）：`status: unknown`、`version: 0.30.0`，原因＝Editkin 尚未產生 `agent-runtime-v3` 啟動資料。Editkin 的支援資料夾探測前後檔案清單與 mtime 一致。
- 截圖：`docs/evidence/p2a-lamp-unknown.png`（整窗，剪輯工位上方「剪輯軟體 未知」）。
- SDK 提案：`docs/proposals/MCP-SDK.md`（未核准、未安裝）。
- 併入 P1-f 審查兩項建議：(a) ARCHITECTURE.md 的 bears snapshot 補 `anchorId`、`path`；(b) `keyed/report.json` 每個檔案記錄實際使用的 `low`／`high`（B02 為 high=300），PNG 雜湊不變，有測試。
- 未驗證：經官方 launcher 的 `tools/list`（本機無啟動資料）；state root 預設路徑為推論；沒有做過任何 `tools/call`。探索性直接執行 bundled `node mcp.mjs`（HOME／TMPDIR 指到暫存）回報 16 個工具、含全部 11 個必要工具，但那不是官方路徑，產品沒有採用，是否當備援待負責人決定。
- 決定（2026-12-12，負責人）：**不採用**直接執行 Editkin 自帶 node 的 `mcp.mjs` 當備援；官方啟動資料不在時維持 `unknown`（fail-closed）。

### P2-b 實作結果（2026-12-12 審查員第 1 輪 PASS，request dc32ae33，無必修；本機 commit，未 push）
- 目標：丟影片給剪輯熊 → 熊轉 Working → 完成轉 WaitingReview 並跳「! 完成」→ 點熊開工作台看預覽。整條先用假執行器跑通，不碰真 AI、不花錢。
- 後端：`VBear.Core/Jobs`（`Job`、`Artifact`、`JobRules` 狀態轉移 Queued→Running→WaitingReview→Delivered，Running 可轉 Failed，WaitingReview 可重跑；Delivered／Failed 為終點）；`VBear.Data/Jobs`（`JobStore` 純 JSON 檔放 `$VBEAR2_HOME/jobs/<id>/`、原子寫入；`VideoSniffer` 檢查 magic bytes）；`VBear.Agents`（`IAgentRunner`、`FakeEditorRunner` 只把輸入複製成 `preview.<ext>`、`Orchestrator` 以 `Channel<T>` 排隊，一次一個工作，重啟時 Queued 重排、Running 標失敗）；`VBear.Host`（`/api/jobs*`、`OrchestratorService`、`BearWorkSink` 帶動熊的 Working／WaitingReview、SignalR `JobChanged`）。
- 前端：把影片拖到剪輯工位或剪輯熊 → 串流上傳；工位上有工作狀態標籤；點熊或工位打開工作台（`<video>` 播已登記成品、Esc 關閉、「選擇影片」檔案按鈕、「在 Editkin 精修」在 P2-a 探測非 Ready 時停用並顯示原因、「交付下一位」只呼叫骨架 API）。
- 儲存：依派工單用 JSON 檔，**沒有**引入 SQLite（需另寫提案）；沒有寫 SQLite 提案。
- 併入 P2-a 審查四點：ARCHITECTURE.md 舊句、EDITKIN-INTEGRATION.md ping／-32601 說明、`StdioMcpClient` 共用靜態空物件、`EditkinLocator` 以真實路徑（symlink）做契約路徑前綴檢查（含測試）。
- 測試：`dotnet test VBear.sln` 465 全過（Core 123、Mcp 43、AssetTool 58、Data 90、Host 151）；`npm test` 56 全過（含新增 14 個 jobs 測試）、`npm run build` 成功。
- 整窗截圖（Photino 視窗，暫存 VBEAR2_HOME，自製 4 秒 `testsrc2` .mp4，ffmpeg 只在本機產生樣本、不納入版控）：`docs/evidence/p2b-1-working.png`、`p2b-2-waiting-review.png`、`p2b-3-workbench-playing.png`。
- 誠實註記：(1) 三張整窗圖的上傳是用 `curl` 把檔案 POST 到同一個 `/api/jobs`，沒有在 Photino 視窗裡真的拖檔（背景自動化無法從 Finder 拖進 WKWebView）；拖放手勢用瀏覽器合成的 `drop` 事件驗過（接受 mp4、`.txt` 被擋、落點高亮與提示），不是真人拖檔。(2) 播放用 `<video>` 在 WKWebView 實播到第 2.875 秒。(3) 沒有真的 Editkin 連線：Editkin 為 Ready 時按鈕只回報「還沒接上」。(4) 「交付下一位」回 501，Phase 3 才接走動交接與核准鎖。(5) 熊轉 WaitingReview 後沒有「關閉」動作，會停到下一支影片或 Phase 3。(6) 全域一次只跑一個工作。(7) 假執行器的「預覽」就是輸入檔的複本。(8) 路徑穿越測試沒有另做 mutation 檢查。

### 2026-12-12 首次 push 前的歷史去個資（董事長以卡片核准，只推 `v2-csharp-studio` 一次）
- 原因：docs/INVENTORY-P0.md 第 13～15 行含本機絕對路徑（家目錄下的帳號名），推上公開倉庫前改成 `~/` 開頭：`~/.local/bin/node`、`~/.local/bin/npm`、`~/.hermes/node/bin/pnpm`。其他內容一律不變。
- 做法：從根 commit 起用 `git filter-branch --index-filter` 只改這個檔案的這三行；改寫前後 tree 比對（`git diff backup/pre-scrub-20261212 HEAD --stat`）只有這個檔案、3 行。
- 備份：本機分支 `backup/pre-scrub-20261212`（指向改寫前的 HEAD `4a21fe6`），不推、不刪。filter-branch 另留下本機 `refs/original/refs/heads/v2-csharp-studio`，同樣不推。
- 新舊 commit 對照（舊 → 新）：

| 舊 hash | 新 hash | 訊息 |
| --- | --- | --- |
| `74e3c1b` | `ab6c50b` | feat: VBear 2.0 Phase 0 skeleton (Photino.NET + SignalR + React 19), l |
| `ea30f74` | `63cc71c` | docs(state): record chairman decisions of 2026-12-09 |
| `cb35341` | `8d935ba` | fix(host): fall back to a free loopback port when 5248 is busy |
| `1e084ca` | `31ee7dc` | docs(state): mark P1-a reviewed, add 2026-12-12 plan |
| `c3c2693` | `045863f` | feat(studio): core contracts, layout store, bears state machine, REST  |
| `9bc8c03` | `af66043` | feat(tools): chroma-key asset tool with whole-image RGB distance keyin |
| `8ef5315` | `643cea9` | feat(studio): office canvas, drag-to-place layout editing, bear state  |
| `4a21fe6` | `023aec3` | feat(studio): waypoint graph, idle bear behaviour, custom image upload |

### 2026-12-12 董事長指示：架構先做、趕工；程式與美術分兩條線並行
- 程式線不等小黑熊圖：角色先用佔位圖（B01–B08 同檔名、透明底 PNG），真圖去背後直接替換。
- 美術線（CEO 馬斯克安排、YT 專案負責人在 Flow 生圖）：B01、B03、B06、B07、B08 第一輪通過；B05 換較佳候選；B04 重生中；底色藍幕 #0047BB，畫風照 B02-c2；B02（綠底）要不要重生等去背試驗結果。素材在 assets/studio/builtin/raw/，尚未 commit，程式線不動 assets/ 既有檔案。
- 任務單順序（唯一寫入者依序做，一張過審才開下一張）：

| 單號 | 內容 | 狀態 |
| --- | --- | --- |
| P1-b | 核心契約：角色/狀態機/辦公室物件模型、studio-layout.json 儲存、REST + SignalR 事件、佔位圖與 manifest；P1-a 小修 | 2026-12-12 審查員第 1 輪 PASS |
| P1-e | 去背工具（build 腳本，RGB 距離 ≤60 邊緣填色、整張圖處理）＋試驗報告 | 2026-12-12 審查員第 1 輪 PASS；B02 綠底可去背，不需為去背重生 |
| P1-c | 前端 2D 辦公室：24×14 網格、物件與小黑熊渲染、拖曳擺放並保存、即時狀態 | 2026-12-12 審查員第 1 輪 PASS |
| P1-d | 自訂物件上傳（PNG/WebP，含互動錨點）、Waypoint 尋路與待機行為、頂部 HUD | 2026-12-12 審查員第 1 輪 PASS |
| P1-f | B01～B08 真圖替換佔位圖（去背、入庫、整窗截圖）；併入 P1-d 審查的四項非必修建議 | 2026-12-12 審查員第 1 輪 PASS |
| P2-a | VBear.Mcp：Editkin 探測（路徑/版本/tools/list）與 MCP 用戶端介面、降級 | 2026-12-12 審查員第 1 輪 PASS |
| P2-b | 拖檔投餵管線：Job/Artifact 模型、Orchestrator 骨架、剪輯工作台外框 | 2026-12-12 審查員第 1 輪 PASS |

### Phase 1–2 任務單全數完成（2026-12-12）
P1-a～P1-f、P2-a、P2-b 都已過審查員並本機 commit（P1 系列與 P2-a 已含在已 push 的／本機的歷史中，P2-b 為本機 commit，未 push）。下張單要帶的 5 點（P2-b 審查的非必修建議，這次只記錄、沒有改程式）：
1. `JobEndpoints` 上限小於 1 MB 時，錯誤訊息的 MB 數會被整數除法截成 0 MB。
2. 補一個 416（無效 Range）的測試。
3. `jobs.ts` 遇到 `updatedAt` 同一毫秒的兩個狀態時，加狀態權重排序，避免狀態倒退。
4. `JobStore` 讀到壞掉的 `job.json` 時，記警告或把檔案標成 `.corrupt`。
5. `EditkinLocator` 直接回傳 `realLauncher`（真實路徑），消除檢查與使用之間的 TOCTOU 空窗。

## Phase 3：進行中

### P3-a 實作結果（2026-12-12 審查員第 1 輪 PASS，request 13c1e18d，無必修；本機 commit，未 push）
- 目標：剪輯熊→圖文熊→發布熊→客服熊→歸檔變成有規則、有存檔、fail-closed 的流水線；`POST /api/jobs/{id}/deliver` 從 501 變成真的交接。全部是假執行器、成本 0，沒有任何網路、發文或付費 AI。
- 後端：`VBear.Core/Handoff`（`HandoffGraph` 五條允許邊、`BearRole`、`ApprovalGate`）、`VBear.Data/Guard/SpendGuard`（`$VBEAR2_HOME/ledger/spend-<日>.json`）、`VBear.Agents`（`Orchestrator` 重寫、`ApprovalService`、`FakePassThroughRunner`、`IAgentRunner.EstimateCostNtd`）。`Job` 增 `OwnerBearId`／`Stage`／`History`／`Inherited`／`Approval`，狀態增 `AwaitingApproval`、`Blocked`；舊 `job.json` 讀得進來（有測試）。
- REST：`POST /api/jobs/{id}/deliver`（202／400／403／404／409）、`POST /api/jobs/{id}/approve`（200／400／403／404／409）、`GET /api/guard/spend`。SignalR：`HandoffRequested`、`GuardBlocked`，沿用 `JobChanged`。事件表已與 C# record、`contracts.ts` 對齊。
- 前端：工位標籤依各熊持有的工作顯示（發布熊「等你核准」、核准後「已核准（模擬，未實際發布）」、歸檔「已歸檔」）；工作台「交付下一位」依交接圖列出可交的熊；`approveJob`／`loadSpend` 已寫進 `api.ts` 並有測試，核准按鈕與花費 HUD 留給 P3-c／P3-d。
- P2-b 審查 5 點：(1) 上限 <1 MB 顯示 KB／bytes；(2) 416 無效 Range 測試；(3) `jobs.ts` 同 `updatedAt` 依狀態權重；(4) 壞 `job.json` 警告並改名 `.corrupt-<utc>`；(5) `EditkinLocator` 直接回 `realLauncher`。各有測試。
- 整窗截圖（Photino，暫存 VBEAR2_HOME，用 curl 上傳與呼叫 deliver／approve）：`docs/evidence/p3a-1-editor-waiting-review.png`、`p3a-2-publish-awaiting-approval.png`、`p3a-3-publish-approved-simulated.png`。
- 已知限制／誠實註記：(1) 抵達只是固定延遲（`Studio:Jobs:HandoffDelayMs`），沒有走位動畫，P3-b 才做；延遲在假 `TimeProvider` 下沒有單元測試（沒有可推進計時器的假時鐘，又不能加套件），由整合測試用真時鐘驗證。(2) `Blocked` 目前是終點，被擋下的工作不能重跑。(3) 核准按鈕沒有 UI，截圖是用 curl 呼叫 approve；PublishWorkbench 在 P3-c。(4) HUD「今日花費」仍是「未知」，P3-d 才接帳本。(5) 熊的氣泡在發布熊等核准時仍是通用的「！完成」（熊狀態沿用 WaitingReview），文字以工位標籤為準。(6) 沒有真的 Editkin 連線。(7) 全域一次只跑一個工作。

### P3-b 實作結果（2026-12-12；審查員第 1 輪 PASS，已本機 commit，已派 P3-c；基底 06e0418）
- 後端：新 `HandoffChoreographer`（`VBear.Core/Handoff`）。送件熊 `WalkingHandoff`（`anchorId`＝接棒熊工位物件 id，`path`＝`WaypointGraph` 最短路徑 `desk-送件`→`desk-接棒`），走完後 `HandoffAcknowledged`（`toBearId`、2000 ms；歸檔不送），送件熊 `WalkingToAnchor` 走回自己工位（路徑反向），再回 `Idle`，手上還有等人看的工作就回 `WaitingReview`。轉移表新增 `Idle→WalkingHandoff`、`WalkingHandoff→WalkingToAnchor`、`WalkingToAnchor→WaitingReview`。
- 衝突：接棒熊或送件熊正在 Working、交接走路、或還在走回程時，交接排隊（先到先做，不中斷，最久等 60 秒）；待機中（前往休息點／休息中）的熊被叫去接棒會被拉回 Idle（`TryTransitionIf`，若期間被別的狀態改走就不覆蓋）。
- 前端：沿 `path` 走（`walk.ts`）、手上帶 📁、工位標籤「交給 xx 熊中」、接棒熊「收到！」＋跳一下、回程氣泡「回座位」。中途連線的視窗用快照（`path`／`anchorId`／`stateSince`）畫在正確位置。「交付下一位」沿用 P3-a（依 HandoffGraph 列出、按下後關閉工作台）。
- P3-a 審查四點建議：(a) `ManualTimeProvider`（tests/VBear.Core.Tests，只用 BCL，Host.Tests 以連結檔共用）；延遲、抵達、2 秒「收到！」、回程都不真的等待；(b) `ApprovalService` 重算雜湊也涵蓋 `Inherited` 且有 `Sha256` 的成品；(c) `RegisterArtifacts` 拒絕與 `Inherited` 同名的產出（另外執行器改動上一棒檔案，工作失敗）；(d) 壞帳本測試改用 `SpendGuard.LedgerPath`，不再用 `DateTime.Now`。
- 整窗截圖（Photino，暫存 VBEAR2_HOME，curl 上傳並 deliver）：`docs/evidence/p3b-1-departure.png`、`p3b-2-mid-corridor.png`、`p3b-3-arrival-received.png`。
- 已知限制／誠實註記：(1) 走回程用真實時間，`HandoffDelayMs` 只改「去程」等待；(2) 一次只處理一份工作，所以排隊是佇列順序而非多隻熊並行；(3) 重開 App 後熊都是 Idle，但工作可能仍是 WaitingReview，已用 `Idle→WalkingHandoff` 處理；(4) 「收到！」從視窗收到事件起算 2 秒，中途才連線的視窗看不到；(5) 底部狀態列對回程仍寫「前往休息點」（狀態文字只依狀態）；(6) 回座位氣泡與接棒熊名牌在抵達瞬間會部分重疊；(7) 截圖的上傳與 deliver 用 curl，不是在視窗內點「交付下一位」（按鈕流程由 npm 測試與 P3-a 的整合測試涵蓋，Photino 背景點擊仍不穩）；(8) 核准、HUD 花費是 P3-c／P3-d。

## Phase 4：未開始

## Phase 4 待辦
- sidphoto/vbear 改成私人（private）。董事長 2026-12-09 23:30 決定：先維持公開，等 VBear 2.0 換成主線時再改。到 Phase 4 時由負責人交回 CEO 馬斯克，請董事長再確認；VBear 專案 bot 不自行更改 GitHub 設定。
